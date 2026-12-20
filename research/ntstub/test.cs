using System; using NinjaTrader.NinjaScript.AddOns;
public static class T {
  static void Show(string label, PXAccount a, double eq, double floor) {
    PXFirm f = PXStore.FindFirm(a.Firm);
    PXPlan p = PXRisk.Plan(a, f, eq, floor, eq, 2.0, 0);
    Console.WriteLine(label.PadRight(34) + p.Stage.PadRight(22) + " | " + p.Short() + " | " + p.Why + (p.Note.Length>0? " | "+p.Note:""));
  }
  public static void Main() {
    NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud4";
    PXStore.LoadOnce();
    var ev = new PXAccount { Account="Sim-Lucid25-01", Firm="Lucid 25K", SizeK=25, State="Eval", StartBalance=25000, ProfitTarget=1500, Enabled=true };
    Show("eval fresh", ev, 25000, 24000);
    Show("eval +1200 (80%)", ev, 26200, 25000);
    Show("eval -700 (low buffer)", ev, 24300, 24000);
    var fd = new PXAccount { Account="Sim-Lucid25-02", Firm="Lucid 25K", SizeK=25, State="Funded", StartBalance=25000, Enabled=true };
    Show("funded fresh", fd, 25000, 24000);
    Show("funded +800", fd, 25800, 24800);
    fd.PayoutsTaken=1; Show("funded after payout1 +100", fd, 25100, 25000);
    fd.PayoutsTaken=2; Show("funded after payout2 +300", fd, 25300, 25000);
    var big = new PXAccount { Account="Sim-T150", Firm="Tradeify 150K", SizeK=150, State="Eval", StartBalance=150000, ProfitTarget=9000, Enabled=true };
    Show("150K eval fresh", big, 150000, 145500);
    big.ForceStage="FUNDED_LOW_BUFFER"; Show("150K forced FUNDED_LOW_BUFFER", big, 150000, 145500);
    PXPlanner.Build(); Console.WriteLine(PXPlanner.LastSummary);
    foreach (var t in PXStore.Todos) if (t.Action=="PLAN") Console.WriteLine("  PLAN: "+t.Detail);
    string txt; int d = PXEngine.DaysToRoll(out txt); Console.WriteLine("roll: "+d+" "+txt);
  }
}
