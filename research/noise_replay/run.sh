#!/bin/sh
# usage: research/noise_replay/run.sh bars.csv [noise_signals.csv]   (needs mono / mcs)
set -e
here=$(dirname "$0"); root="$here/../.."
out=$(mktemp -d)
{ echo "using System; using System.Collections.Generic; namespace NinjaTrader.NinjaScript.AddOns {"
  awk '/#region Noise area/{on=1;next} /#endregion/{if(on){exit}} on' "$root/addon/U7AddOn.cs"
  echo "}"; } > "$out/noise.cs"
mcs -langversion:5 -out:"$out/replay.exe" "$out/noise.cs" "$here/Replay.cs"
mono "$out/replay.exe" "$1" "${2:-$root/research/phase3/noise_signals.csv}"
