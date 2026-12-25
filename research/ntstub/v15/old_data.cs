// Writes a data folder with the v13.5 add-on (run.sh compiles this against the old source), to test the move to v15.
using System; using System.Linq; using NinjaTrader.NinjaScript.AddOns;
public static class Old { public static void Main(string[] a) {
  NinjaTrader.Core.Globals.UserDataDir = a[0]; PXStore.LoadOnce();
  PXStore.Accounts.Add(new PXAccount { Account = "Sim102", Firm = "Lucid Flex 25K", SizeK = 25, StartBalance = 25000, Enabled = true });
  PXStore.Accounts.Add(new PXAccount { Account = "Sim103", Firm = "Tradeify Growth 25K", SizeK = 25, StartBalance = 25000, Enabled = true });
  PXStore.Accounts.Add(new PXAccount { Account = "Sim104", Firm = "MFFU Rapid 25K", SizeK = 25, StartBalance = 25000, State = "Funded" });
  PXStore.FindFirm("Lucid Flex 25K").EvalFee = 47.5;
  PXStore.FindFirm("MFFU Rapid 25K").MaxContracts = 15;
  PXStore.FindFirm("MFFU Pro 50K").RulesVerified = "2026-12-24 checked by me";
  PXStore.Settings.First(x => x.Key == "PracticeFlatten").Value = "154500";
  PXStore.Rules.First(x => x.Stage == "EVAL_START" && x.SizeK == 25).RiskValue = 0.33;
  PXStore.SaveAll(); Console.WriteLine("old data written: " + PXStore.Firms.Count + " firms");
} }
