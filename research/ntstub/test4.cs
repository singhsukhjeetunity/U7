using System; using System.Linq; using NinjaTrader.NinjaScript.AddOns;
public static class T4 {
  static void Case(string name, PXFirm f, double eq, bool flat, params double[] days) {
    var a = new PXAccount { Account = "A" + name, Firm = f.Firm, SizeK = 25, State = "Eval", StartBalance = 25000 };
    var r = new PXRuntime { Account = a.Account };
    for (int i = 0; i < days.Length; i++) r.DayPnl["2026-12-" + (10 + i)] = days[i];
    string why; bool ok = PXEngine.I.EvalPassed(r, a, f, eq, flat, out why);
    Console.WriteLine(name.PadRight(42) + (ok ? "PASS " : "no   ") + "| " + r.EvalInfo + " | target used " + PXStore.TargetFor(a, f) + " | " + why);
  }
  public static void Main() {
    NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud10"; PXStore.LoadOnce();
    PXFirm lf = PXStore.FindFirm("Lucid Flex 25K"), ts = PXStore.FindFirm("Tradeify Select Flex 25K"), tg = PXStore.FindFirm("Tradeify Growth Gauntlet 25K");
    Console.WriteLine("Lucid Flex eval rule " + lf.EvalConsistencyPct + "% min days " + lf.EvalMinDays + "; Tradeify Select " + ts.EvalConsistencyPct + "%/" + ts.EvalMinDays);
    Case("Lucid 1 day +1400 (like Sim102)", lf, 26400, true, 1400);
    Case("Lucid 3 days 450/450/400", lf, 26300, true, 450, 450, 400);
    Case("Lucid 3 days ok but position open", lf, 26300, false, 450, 450, 400);
    Case("Lucid best 600 of 1300", lf, 26300, true, 600, 400, 300);
    Case("Lucid best 600, total 1500", lf, 26500, true, 600, 500, 400);
    Case("Tradeify Select 2 days 600/700", ts, 26300, true, 600, 700);
    Case("Tradeify Select 4 days 500/400/300/400", ts, 26600, true, 500, 400, 300, 400);
    Case("Tradeify Growth 1 day +1600 (no rule)", tg, 26600, true, 1600);
  }
}
