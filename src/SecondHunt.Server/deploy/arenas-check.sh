#!/bin/sh
# arenas-check.sh: after any match host or imports deploy, check that the server serves every arena it should.
# Run on the server as root: sh arenas-check.sh [expected-list] [gamedata] [match host]
#
# Why (2026-12-10, release errors sweep): the 12-07 deploy logged "Find Game in 32 arenas" when 27 retail + 11 imports
# = 38. The match host (built from source/v0.6.0-beta, no SameImport) called six imports stale and left them out, so
# games there were phone-hosted for three days. The 12-09 redeploy only checked the list matched the old one. This
# compares against the list of what SHOULD be served, and fails on any missing or extra arena.
#
# served-arenas.txt (next to this file) is that list, one arena name a line as `--arenas` prints them (no SHMAP_ lines;
# custom maps are a separate switch). Change it in the same step as any change to the server's imports.
set -u
here=$(dirname "$0")
want_file=${1:-$here/served-arenas.txt}
data=${2:-/var/lib/secondhunt/gamedata}
mh=${3:-/opt/secondhunt/SecondHuntMatchHost}
[ -f "$want_file" ] || { echo "FAIL: no expected list at $want_file"; exit 2; }
tmp=$(mktemp -d) || exit 2
trap 'rm -rf "$tmp"' EXIT
grep -v '^[[:space:]]*$' "$want_file" | grep -v '^#' | sed 's/[[:space:]]*$//' | sort -u > "$tmp/want"
if ! "$mh" --arenas --data "$data" > "$tmp/raw" 2> "$tmp/err"; then
    echo "FAIL: $mh --arenas exited non-zero"; cat "$tmp/err"; exit 1
fi
tr -d '\r' < "$tmp/raw" | sed 's/[[:space:]]*$//' | grep -v '^$' | grep -v '^SHMAP_' | sort -u > "$tmp/have"
want=$(wc -l < "$tmp/want" | tr -d ' ')
have=$(wc -l < "$tmp/have" | tr -d ' ')
fail=0
missing=$(comm -23 "$tmp/want" "$tmp/have")
extra=$(comm -13 "$tmp/want" "$tmp/have")
[ -n "$missing" ] && { echo "MISSING (expected, not served):"; echo "$missing" | sed 's/^/  /'; fail=1; }
[ -n "$extra" ] && { echo "EXTRA (served, not in the list; add it there if it's meant to be served):"; echo "$extra" | sed 's/^/  /'; fail=1; }
echo "match host lists $have arenas, expected $want"
# the hub reads the list once when it starts; its last start must agree (it doesn't count the custom maps line)
if command -v journalctl > /dev/null 2>&1; then
    # read from the hub's current start (a fixed -n window loses that line after a few busy days of request logging)
    started=$(systemctl show -p ActiveEnterTimestamp --value secondhunt 2>/dev/null)
    started=${started#* }  # "Fri 2026-12-11 02:06:33 UTC" -> "2026-12-11 02:06:33 UTC"
    if [ -n "$started" ]; then
        hub=$(journalctl -u secondhunt --no-pager -o cat --since "$started" 2>/dev/null | grep -o 'Find Game in [0-9]* arenas' | tail -1 | grep -o '[0-9][0-9]*')
    else
        hub=$(journalctl -u secondhunt --no-pager -o cat -n 5000 2>/dev/null | grep -o 'Find Game in [0-9]* arenas' | tail -1 | grep -o '[0-9][0-9]*')
    fi
    if [ -z "$hub" ]; then
        echo "hub: no 'Find Game in N arenas' line in the journal (restart the hub after a match host or imports change)"; fail=1
    elif [ "$hub" != "$want" ]; then
        echo "hub: last start says Find Game in $hub arenas, expected $want (restart the hub through drain.sh)"; fail=1
    else
        echo "hub: Find Game in $hub arenas"
    fi
fi
[ $fail -eq 0 ] && echo "PASS" || echo "FAIL"
exit $fail
