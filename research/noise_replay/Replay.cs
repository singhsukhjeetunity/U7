// Acceptance check for the Noise area source: feeds 1-minute MNQ bars through the add-on's own PXNoise class
// (copied out of addon/U7AddOn.cs by run.sh) and compares the signals with research/phase3/noise_signals.csv.
// bars.csv: "yyyy-MM-dd HH:mm:ss" New York bar-END time, contract, open, high, low, close, volume - the most-traded
// contract each trading day (as research/phase3 prepares it from NinjaTrader's "MNQ HIS" export).
using System; using System.IO; using System.Linq; using System.Collections.Generic; using System.Globalization;
namespace NinjaTrader.NinjaScript.AddOns {
public static class Replay { public static int Main(string[] a) {
  var ci = CultureInfo.InvariantCulture; var nz = new PXNoise();
  var lines = File.ReadAllLines(a[0]);
  // research rule for half days = a day with no 9:31 or 16:00 bar (the add-on uses the holiday calendar for today instead)
  var have = new HashSet<string>();
  foreach (var l in lines) { var p = l.Split(','); var t = DateTime.ParseExact(p[0], "yyyy-MM-dd HH:mm:ss", ci); int m = t.Hour * 60 + t.Minute;
    if (t.Hour < 18 && (m == 571 || m == 960)) have.Add(PXNoise.TradingDate(t).ToString("yyyyMMdd") + "_" + m); }
  nz.IsHalfDay = d => !(have.Contains(d.ToString("yyyyMMdd") + "_571") && have.Contains(d.ToString("yyyyMMdd") + "_960"));
  var mine = new Dictionary<string, double>();
  foreach (var l in lines) { var p = l.Split(','); bool el, es;
    var s = nz.OnBar(DateTime.ParseExact(p[0], "yyyy-MM-dd HH:mm:ss", ci), p[1], double.Parse(p[2], ci), double.Parse(p[3], ci), double.Parse(p[4], ci), double.Parse(p[5], ci), double.Parse(p[6], ci), out el, out es);
    if (s != null) mine[s.Time.ToString("yyyy-MM-dd HH:mm") + "," + (s.Dir > 0 ? "LONG" : "SHORT")] = s.StopPts; }
  // research file: signal_bar_et, contract, side, signal_close, vwap, stop_points, ...
  var refs = File.ReadAllLines(a[1]).Skip(1).Select(l => l.Split(',')).ToDictionary(p => p[0].Substring(0, 16) + "," + p[2], p => double.Parse(p[5], ci));
  int both = 0, onlyRef = 0, onlyMine = 0, stopOff = 0; double worst = 0;
  foreach (var kv in refs) { double v; if (mine.TryGetValue(kv.Key, out v)) { both++; double d = Math.Abs(v - kv.Value); worst = Math.Max(worst, d); if (d > 0.5) stopOff++; } else { onlyRef++; if (onlyRef <= 10) Console.WriteLine("missing " + kv.Key); } }
  foreach (var k in mine.Keys) if (!refs.ContainsKey(k)) { onlyMine++; if (onlyMine <= 10) Console.WriteLine("extra   " + k); }
  Console.WriteLine("research signals " + refs.Count + ", add-on signals " + mine.Count + ": same time+side " + both + ", missing " + onlyRef + ", extra " + onlyMine +
    ", stop off by > 0.5 pt " + stopOff + " (largest difference " + worst.ToString("F2", ci) + " pt)");
  return onlyRef + onlyMine + stopOff == 0 ? 0 : 1;
}}}
