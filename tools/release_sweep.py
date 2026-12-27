"""Release sweeps (docs/RELEASE.md section 5, check 13): does everything a player of the last release has still work?

  python tools/release_sweep.py join    --tools <new Tools dir> --data <server game data> --host-imports <new import>
                                        --imports <last release's import> --log <dir> [--jobs 2] [--only TEXT]
      two joiners + two bots in a served match on every arena in served-arenas.txt (modes in turn), then the six Echoes
      multiplayer arenas in Bounty, Nodes and Defender (Shooting Gallery has no Bounty). The match host has the new build's arena import, the joiners the
      last release's.
  python tools/release_sweep.py replays --old <last release's Tools dir> --tools <new Tools dir> --imports <last release's
                                        import> --new-imports <new import> --log <dir> [--only TEXT]
      the last release records a bot match per line of REPLAYS; the new build must play each one exactly, on both imports.

An import is a folder made by "-importcheck arenas". Exit code 0 = every line passed. PC only, loopback only.
"""
import argparse, concurrent.futures, os, re, shutil, subprocess, sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
DOTNET = os.environ.get("DOTNET_EXE") or str(Path.home() / ".dotnet" / "dotnet.exe")
MODES = ["Battle", "Survival", "PrimeHunter", "BattleTeams", "SurvivalTeams"]
ECHOES = ["SIDEHOPPER STATION", "SPIRES", "CROSSFIRE CHAOS", "PIPELINE", "SPIDER COMPLEX", "SHOOTING GALLERY"]
# arena, mode, hunter: only modes the last release showed on that arena
REPLAYS = [
    ("Combat Hall", "Battle", "Samus"), ("Head Shot", "Defender", "Trace"),
    ("Sidehopper Station", "Survival", "Trace"), ("Spires", "Survival", "Kanden"), ("Crossfire Chaos", "Battle", "Noxus"),
    ("Pipeline", "PrimeHunter", "Spire"), ("Spider Complex", "Battle", "Samus"), ("Shooting Gallery", "Battle", "Sylux"),
    ("Mining Plaza", "Nodes", "Weavel"), ("Main Gyro Chamber", "Capture", "Sylux"), ("Main Quarry", "Bounty", "Trace"),
    ("Monitor Station", "Nodes", "Samus"), ("Phendrana Shorelines", "Battle", "Spire"),
]


def tool(folder, args, env=None, timeout=200):
    p = subprocess.run([DOTNET, "MphRead.Tools.dll", *args], cwd=folder, env={**os.environ, **(env or {})},
                       stdout=subprocess.PIPE, stderr=subprocess.STDOUT, text=True, encoding="utf-8", errors="replace", timeout=timeout)
    return p.stdout


def join(a):
    env = {"SECONDHUNT_MATCHHOST_DATA": a.data, "SECONDHUNT_HOST_IMPORTS": a.host_imports, "SECONDHUNT_IMPORTS": a.imports}
    listed = (REPO / "src/SecondHunt.Server/deploy/served-arenas.txt").read_text(encoding="utf-8").splitlines()
    arenas = [l.strip() for l in listed if l.strip() and not l.startswith(("#", "SHMAP"))]
    jobs = [(n, MODES[i % 5], ["chars=1"] if i % 2 else []) for i, n in enumerate(arenas)]
    jobs += [("ECHOES " + n, m, ["chars=1"]) for n in ECHOES for m in ("Bounty", "Nodes", "Defender")
             if n != "SHOOTING GALLERY" or m != "Bounty"]  # (no drop-off there: MatchArenas.Supports, not offered)

    def one(job):
        name, mode, extra = job
        try:
            out = tool(a.tools, ["-onlinetest", "served=hub", f"arena={name}", f"mode={mode}", "players=2", "bots=2", "time=12", "replays=0", *extra], env)
        except subprocess.TimeoutExpired:
            out = "FAIL timed out"
        (Path(a.log) / f"join_{re.sub(r'[^A-Za-z0-9]', '', name)}_{mode}.txt").write_text(out, encoding="utf-8")
        verdict = ([l for l in out.splitlines() if l.startswith(("PASS", "FAIL"))] or ["FAIL no verdict"])[-1]
        return name, mode, verdict
    jobs = [j for j in jobs if not a.only or a.only.lower() in j[0].lower()]
    with concurrent.futures.ThreadPoolExecutor(a.jobs) as pool:
        for name, mode, verdict in pool.map(one, jobs):
            yield verdict.startswith("PASS"), f"{name} {mode}: {verdict[:160]}"


def replays(a):
    made = Path(a.old).resolve().parents[4] / "extract_out" / "replay" / "replaytest_a.mphreplay"
    for i, (name, mode, hunter) in enumerate(REPLAYS):
        if a.only and a.only.lower() not in name.lower():
            continue
        made.unlink(missing_ok=True)
        out = tool(a.old, ["-replaytest", f"arena={name}", f"mode={mode}", f"hunter={hunter}", "time=45", f"seed={200 + i}", f"fhroot={a.imports}"])
        if not made.exists():
            yield False, f"{name} {mode}: the last release recorded nothing: {out.strip().splitlines()[-1][:160]}"
            continue
        kept = Path(a.log) / f"replay_{name.replace(' ', '')}.mphreplay"
        shutil.copy(made, kept)
        for label, root in (("last release's import", a.imports), ("new import", a.new_imports)):
            last = tool(a.tools, ["-replayplay", str(kept.resolve()), f"fhroot={root}"]).strip().splitlines()[-1]
            yield last.startswith("exact"), f"{name} {mode} {hunter}, {label}: {last[:160]}"


p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
p.add_argument("what", choices=["join", "replays"])
for k in ("tools", "imports", "log"):
    p.add_argument("--" + k, required=True)
for k in ("data", "host-imports", "old", "new-imports", "only"):
    p.add_argument("--" + k)
p.add_argument("--jobs", type=int, default=2)
a = p.parse_args()
need = ["data", "host_imports"] if a.what == "join" else ["old", "new_imports"]
if any(not getattr(a, k) for k in need):
    p.error(f"{a.what} needs " + ", ".join("--" + k.replace("_", "-") for k in need))
os.makedirs(a.log, exist_ok=True)
good = bad = 0
for ok, line in (join if a.what == "join" else replays)(a):
    good, bad = good + ok, bad + (not ok)
    print(("ok    " if ok else "FAIL  ") + line, flush=True)
print(f"SWEEP {a.what}: {good} passed, {bad} failed" + ("" if good else " (nothing ran)"))
sys.exit(0 if good and not bad else 1)
