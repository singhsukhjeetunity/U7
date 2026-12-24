#!/bin/bash
# Type-checks the engine part of the add-on and tests the v15 logic with stand-in NinjaTrader classes (needs mono-mcs).
#   research/ntstub/v15/run.sh                                  logic, sizing parity and data-migration tests
#   research/ntstub/v15/run.sh opt "Apex EOD 50K" 0.10 [trade]  one optimizer run
set -e
here=$(cd "$(dirname "$0")" && pwd); root=$here/../../..; w=$(mktemp -d); trap 'rm -rf "$w"' EXIT
core() { python3 - "$1" "$2" <<'P'
import sys
t = open(sys.argv[1], encoding='utf-8').read(); s = t[:t.index('    #region AddOn + window')] + '}\n'
for u in ('System.Windows', 'System.Windows.Controls', 'System.Windows.Threading', 'System.Xml.Linq'): s = s.replace('using %s;\n' % u, '')
open(sys.argv[2], 'w', encoding='utf-8').write(s)
P
}
core "$root/addon/U7AddOn.cs" "$w/new.cs"
mcs -langversion:5 -out:"$w/t.exe" "$here/../nt.cs" "$w/new.cs" "$here/test.cs"
if [ "$1" = opt ]; then mkdir -p "$w/o"; mono "$w/t.exe" opt "$w/o" "${@:2}"; exit; fi
mkdir -p "$w/a" "$w/b" "$w/c" "$w/m"
# the tests need a clock between 0:00 and 18:00: this time zone makes it noon
n=$((10#$(date -u +%H) - 12)); [ $n -ge 0 ] && n=+$n; export TZ=Etc/GMT$n
# three groups side by side, each with its own data folder
mono "$w/t.exe" logic "$w/a" > "$w/1" & p1=$!; mono "$w/t.exe" alerts "$w/b" > "$w/2" & p2=$!; mono "$w/t.exe" screen "$w/c" > "$w/3" & p3=$!
bad=0; for p in $p1 $p2 $p3; do wait $p || bad=1; done; cat "$w/1" "$w/2" "$w/3"; [ $bad = 0 ]
git -C "$root" show 354fd59:addon/U7AddOn.cs > "$w/old_full.cs"; core "$w/old_full.cs" "$w/old.cs"
mcs -langversion:5 -out:"$w/old.exe" "$here/../nt.cs" "$w/old.cs" "$here/old_data.cs"
mono "$w/old.exe" "$w/m"; mono "$w/t.exe" migrate "$w/m"
