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
  int fails = onlyRef + onlyMine + stopOff;

  // Exits: trade every signal the way the add-on runs it live - market entry on the next bar's open, stop / target bracket
  // (stop first when one bar touches both, a gap through the stop fills at the open), the half-hour trailing exit flagged
  // by PXNoise closes at the next bar's open, anything still open is closed at the 16:00 bar's close.
  // Costs as research/phase2/core.py: 0.25 pt slippage on market entry, stop and market exits; $1.24 round trip = 0.62 pt.
  const double SLIP = 0.25, COMM = 0.62; const double RR = 2.5;
  var nz2 = new PXNoise(); nz2.IsHalfDay = nz.IsHalfDay;
  var open = new List<double[]>();            // dir, entry, stop, target, stopPts, pendingExit(0/1), sigIndex
  var flagBar = new Dictionary<int, string>(); // research labels a trailing exit with the half-hour bar that triggered it (fill = next open)
  var pend = new List<double[]>();            // dir, stopPts, sigIndex
  var sigTime = new List<string>(); var got = new Dictionary<string, string>();   // key -> exitBar,points
  var ci2 = ci;
  foreach (var l in lines) { var p = l.Split(','); bool el, es;
    var t = DateTime.ParseExact(p[0], "yyyy-MM-dd HH:mm:ss", ci2); double o = double.Parse(p[2], ci2), h = double.Parse(p[3], ci2), lo = double.Parse(p[4], ci2), c = double.Parse(p[5], ci2);
    string ts = t.ToString("yyyy-MM-dd HH:mm"); int m = t.Hour * 60 + t.Minute;
    foreach (var q in pend) { double x = q[0], e = o + x * SLIP; open.Add(new[] { x, e, e - x * q[1], e + x * q[1] * RR, q[1], 0, q[2] }); }
    pend.Clear();
    var keep = new List<double[]>();
    foreach (var tr in open) { double x = tr[0]; double ex = double.NaN;
      if (tr[5] > 0) ex = o - x * SLIP;
      else if (x > 0 ? lo <= tr[2] : h >= tr[2]) ex = (x > 0 ? Math.Min(tr[2], o) : Math.Max(tr[2], o)) - x * SLIP;
      else if (x > 0 ? h >= tr[3] : lo <= tr[3]) ex = tr[3];
      else if (m == 960 && t.Hour < 18) ex = c - x * SLIP;
      if (double.IsNaN(ex)) keep.Add(tr);
      else got[sigTime[(int)tr[6]]] = (tr[5] > 0 ? flagBar[(int)tr[6]] : ts) + "," + (x * (ex - tr[1]) - COMM).ToString("F2", ci2); }
    open = keep;
    var s = nz2.OnBar(t, p[1], o, h, lo, c, double.Parse(p[6], ci2), out el, out es);
    foreach (var tr in open) if ((tr[0] > 0 && el) || (tr[0] < 0 && es)) { tr[5] = 1; flagBar[(int)tr[6]] = ts; }
    if (s != null) { sigTime.Add(ts + "," + (s.Dir > 0 ? "LONG" : "SHORT")); pend.Add(new[] { (double)s.Dir, s.StopPts, sigTime.Count - 1 }); }
  }
  // research: signal_bar_et(0) contract side(2) close vwap stop exit_bar_et(6) points_after_costs(7) R
  int exSame = 0, exDiff = 0, ptDiff = 0; double ptSum = 0, refSum = 0;
  foreach (var pr in File.ReadAllLines(a[1]).Skip(1).Select(l => l.Split(','))) {
    string k = pr[0].Substring(0, 16) + "," + pr[2]; string g; if (!got.TryGetValue(k, out g)) { exDiff++; continue; }
    var gp = g.Split(','); double rp = double.Parse(pr[7], ci2), mp = double.Parse(gp[1], ci2); refSum += rp; ptSum += mp;
    if (gp[0] == pr[6].Substring(0, 16)) exSame++; else { exDiff++; if (exDiff <= 10) Console.WriteLine("exit differs " + k + ": research " + pr[6] + " add-on " + gp[0]); }
    if (Math.Abs(rp - mp) > 0.01) { ptDiff++; if (ptDiff <= 10) Console.WriteLine("points differ " + k + ": research " + rp + " add-on " + mp); } }
  Console.WriteLine("exits: same exit bar " + exSame + ", different " + exDiff + ", points off by > 0.01 " + ptDiff +
    "; total points research " + refSum.ToString("F2", ci2) + " add-on " + ptSum.ToString("F2", ci2));
  fails += exDiff + ptDiff;
  return fails == 0 ? 0 : 1;
}}}
