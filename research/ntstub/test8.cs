using System; using NinjaTrader.NinjaScript.AddOns;
// v14: last-contract room (stalled low-buffer accounts) and Noise area's own stop / RR
public static class T8 { public static void Main() {
  NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud14"; System.IO.Directory.CreateDirectory("/tmp/stub/ud14"); PXStore.LoadOnce();
  var lf = PXStore.FindFirm("Lucid Flex 25K");
  var a = new PXAccount{Account="E",Firm=lf.Firm,SizeK=25,State="Eval",StartBalance=25000};
  foreach (double buf in new[]{ 400.0, 150.0, 100.0, 85.0, 60.0 }) {
    var p = PXRisk.Plan(a, lf, 24000 + buf, 24000, 24000 + buf, 2, 0);
    Console.WriteLine("Eval buffer $" + buf + ": stage " + p.Stage + " stop " + p.StopPts + " qty " + p.Qty + " | " + p.Note);
  }
  var n = PXRisk.Plan(a, lf, 25000, 24000, 25000, 2, 52.5, 2.5);
  Console.WriteLine("Noise plan, buffer $1000: stop " + n.StopPts + " target " + n.TgtPts + " RR " + n.Rr + " qty " + n.Qty + " | " + n.Note);
}}
