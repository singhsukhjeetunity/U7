using System; using System.IO; using NinjaTrader.NinjaScript.AddOns;
public static class T2 {
  public static void Main() {
    NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud6";
    PXStore.LoadOnce();
    PXStore.Accounts.Add(new PXAccount { Account="Sim-Lucid25K-01", Firm="Lucid 25K", SizeK=25, State="Eval", StartBalance=25000, Enabled=true });
    PXStore.Ledger.Add(new PXLedger { Type="Eval fee", Firm="Lucid 25K", Amount=99, Note="first, with comma, test" });
    PXStore.Ledger.Add(new PXLedger { Type="Payout", Firm="Lucid 25K", Amount=500 });
    PXStore.Ledger.Add(new PXLedger { Type="Refund", Firm="Lucid 25K", Amount=20 });
    PXStore.SaveAll();
    Console.WriteLine(File.ReadAllText("/tmp/stub/ud6/PropBot/Settings.csv").Split('\n')[0]);
    Console.WriteLine(File.ReadAllText("/tmp/stub/ud6/PropBot/Ledger.csv"));
    Console.WriteLine("net 30d: " + PXStats.LedgerNet(30));
    string b = PXStore.ResetData(false);
    Console.WriteLine("backup " + b + " accounts kept: " + PXStore.Accounts.Count + " ledger: " + PXStore.Ledger.Count + " firm of acct: " + PXStore.Accounts[0].Firm);
    b = PXStore.ResetData(true);
    Console.WriteLine("everything reset: accounts " + PXStore.Accounts.Count + " firms " + PXStore.Firms.Count + " rules " + PXStore.Rules.Count);
  }
}
