#!/usr/bin/env python3
# Second Hunt capacity watch (owner 2026-11-28: "i dont want daily notifications only notification when its really
# recommended based on data"). Runs once a day from capacity-watch.timer, reads the live hub's log for the last 7 days
# and pushes ONE ntfy message only when the numbers say the server should move up a plan. No message otherwise, and
# no repeat while the same recommendation stands (at most one every 7 days). Nothing else on the box is touched.
#
# Upgrade is recommended when any of these hold over the window:
#   A. games fell back to a player host because the served cap was full ("player-hosted (full: ..." lines, server
#      0.11.2+) on at least --min-days different days (default 3), or at least --min-count times (default 10);
#   B. the kernel killed something for lack of memory (OOM) in the window;
#   C. swap in use right now is over --swap-mb (default 600 MB): matches have been pushed out of memory.
#
#   python3 capacity-watch.py [--dry-run] [--days 7] [--min-days 3] [--min-count 10] [--swap-mb 600] [--input <log file>]
# --dry-run prints the report and never sends. --input reads journal lines (short-iso) from a file instead (tests).
# The ntfy topic is REPORT_ALERT_URL from /etc/secondhunt/turn.env (the report alerts' topic, HubAlerts.cs).
import argparse, collections, datetime, json, os, re, socket, subprocess, sys, urllib.request

ENV = "/etc/secondhunt/turn.env"
STATE = "/var/lib/secondhunt-capacity/last_sent.json"
PLANS = [(1024, "1 GB", 5), (2048, "2 GB", 12), (4096, "4 GB (2 CPU)", 24), (8192, "8 GB (4 CPU)", 48), (16384, "16 GB (6 CPU)", 96)]

def journal(days, path):
    if path:
        with open(path, encoding="utf-8", errors="replace") as f:
            return f.read().splitlines()
    out = subprocess.run(["journalctl", "-u", "secondhunt", "--no-pager", "-o", "short-iso", "--since", f"{days} days ago"],
                         capture_output=True, text=True, errors="replace")
    return out.stdout.splitlines()

def oom_kills(days, path):
    if path:
        return 0
    out = subprocess.run(["journalctl", "-k", "--no-pager", "--since", f"{days} days ago"], capture_output=True, text=True, errors="replace")
    return sum(1 for l in out.stdout.splitlines() if re.search(r"out of memory|oom-kill", l, re.I))

def meminfo():
    m = {}
    with open("/proc/meminfo") as f:
        for l in f:
            k, v = l.split(":", 1)
            m[k] = int(v.split()[0]) // 1024
    return m

def post(req):
    # IPv4 first: ntfy.sh counts its daily message limit per address, and on 2026-12-15 this box's IPv6 range was at the
    # limit (HTTP 429 with nothing sent from here that day) while its IPv4 address had all 250 left. Then any address.
    # Raises the last error when both fail, so the run is marked failed in systemd and the push is tried again next run.
    real = socket.getaddrinfo
    err = None
    for v4 in (True, False):
        socket.getaddrinfo = (lambda *x, **k: [i for i in real(*x, **k) if i[0] == socket.AF_INET]) if v4 else real
        try:
            urllib.request.urlopen(req, timeout=20).read()
            return
        except OSError as ex:  # URLError and HTTPError are OSErrors
            err = ex
        finally:
            socket.getaddrinfo = real
    raise err


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--dry-run", action="store_true")
    a.add_argument("--days", type=int, default=7)
    a.add_argument("--min-days", type=int, default=3)
    a.add_argument("--min-count", type=int, default=10)
    a.add_argument("--swap-mb", type=int, default=600)
    a.add_argument("--input")
    o = a.parse_args()

    lines = journal(o.days, o.input)
    full_by_day = collections.Counter()
    match_peaks = []
    cap = None
    starts = []  # (start, end) of app connections, for players online at once
    for l in lines:
        day = l[:10]
        if "player-hosted (full:" in l:
            full_by_day[day] += 1
        m = re.search(r"match over: .*memory \d+ MB \(peak (\d+) MB", l)
        if m:
            match_peaks.append(int(m.group(1)))
        m = re.search(r"match host pid \d+ \(\d+/(\d+)\)", l)
        if m:
            cap = int(m.group(1))
        m = re.match(r"(\S+) .*Request finished HTTP/[0-9.]+ GET \S+/v1/ws .* ([0-9.]+)ms\s*$", l)
        if m:
            try:
                end = datetime.datetime.fromisoformat(m.group(1))
                secs = float(m.group(2)) / 1000
                if secs >= 20:
                    starts.append((end - datetime.timedelta(seconds=secs), 1))
                    starts.append((end, -1))
            except ValueError:
                pass
    starts.sort()
    online = peak_online = 0
    for _, d in starts:
        online += d
        peak_online = max(peak_online, online)

    if not o.input:  # the cap the hub runs with now (the log's last "n/m" can be from before a cap change)
        try:
            h = urllib.request.urlopen("http://127.0.0.1:8080/v1/health", timeout=5).read().decode()
            m = re.search(r" served \d+/(\d+)", h)
            if m:
                cap = int(m.group(1))
        except OSError:
            pass
    full_days, full_count = len(full_by_day), sum(full_by_day.values())
    ooms = oom_kills(o.days, o.input)
    mem = meminfo()
    swap_used = mem.get("SwapTotal", 0) - mem.get("SwapFree", 0)
    total = mem.get("MemTotal", 0)
    avg_peak = sum(match_peaks) / len(match_peaks) if match_peaks else 0

    why = []  # (code, text)
    if full_days >= o.min_days or full_count >= o.min_count:
        why.append(("full", f"the server was full {full_count} times on {full_days} of the last {o.days} days, so those games ran on a player's device instead"))
    if ooms:
        why.append(("oom", f"the server ran out of memory {ooms} times"))
    if swap_used > o.swap_mb:
        why.append(("swap", f"{swap_used} MB of matches are pushed out to swap right now"))

    now_plan = next((p for p in PLANS if total <= p[0] * 1.05), PLANS[-1])
    nxt = next((p for p in PLANS if p[0] > now_plan[0]), None)
    report = (f"last {o.days} days: cap {cap}, full {full_count}x on {full_days} days, players online at once peak {peak_online}, "
              f"match memory avg peak {avg_peak:.0f} MB over {len(match_peaks)} matches, OOM {ooms}, swap used {swap_used} MB, "
              f"memory {total} MB ({now_plan[1]} plan)")
    print(report)
    if not why:
        print("no upgrade needed: nothing sent")
        return 0

    msg = "Upgrade recommended: " + "; ".join(t for _, t in why) + ".\n"
    if nxt:
        msg += f"Next plan: Linode {nxt[1]}, about ${nxt[2]}/month (now {now_plan[1]}, about ${now_plan[2]}). "
        msg += f"After resizing, raise the match cap (now {cap}).\n"
    msg += f"Peak players online at once: {peak_online}. Average match memory peak: {avg_peak:.0f} MB."
    print(msg)

    key = "|".join(sorted(c for c, _ in why)) + f"|{total}"
    last = {}
    try:
        with open(STATE) as f:
            last = json.load(f)
    except (OSError, ValueError):
        pass
    if last.get("key") == key and datetime.datetime.now().timestamp() - last.get("at", 0) < 7 * 86400:
        print("already sent this recommendation in the last 7 days: not sent again")
        return 0
    if o.dry_run:
        print("dry run: not sent")
        return 0

    url = ""
    try:
        with open(ENV) as f:
            for l in f:
                if l.startswith("REPORT_ALERT_URL="):
                    url = l.split("=", 1)[1].strip().strip('"')
    except OSError:
        pass
    if not url:
        print("no REPORT_ALERT_URL in " + ENV + ": not sent", file=sys.stderr)
        return 1
    req = urllib.request.Request(url, data=msg.encode("utf-8"), method="POST",
                                 headers={"Title": "Second Hunt: server upgrade recommended", "Tags": "chart_with_upwards_trend"})
    post(req)
    os.makedirs(os.path.dirname(STATE), exist_ok=True)
    with open(STATE, "w") as f:
        json.dump({"key": key, "at": datetime.datetime.now().timestamp()}, f)
    print("sent")
    return 0

if __name__ == "__main__":
    sys.exit(main())
