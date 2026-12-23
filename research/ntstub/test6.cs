using System; using System.Linq; using NinjaTrader.NinjaScript.AddOns;
public static class T6 { public static void Main() {
  NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud12"; PXStore.LoadOnce();
  foreach (string n in new[]{"MFFU Rapid 25K","FTMO Growth 100K","Tradeify Select Flex 25K","Lucid Pro 25K","Lucid Flex 25K","MFFU Rapid EOD 25K","Tradeify Growth Gauntlet 50K"}) {
    var f = PXStore.FindFirm(n); if (f==null){Console.WriteLine(n+" MISSING");continue;}
    Console.WriteLine(n.PadRight(28)+" DD "+f.MaxDrawdown+" micros "+f.MaxContracts+" buf "+f.BufferAbove+" fee "+f.EvalFee+" auto "+f.Automation+" evalCons "+f.EvalConsistencyPct+"/"+f.EvalMinDays+" lock+"+f.LockAbove+" payLock "+f.PayoutLocksFloor+" fDD '"+f.FundedDrawdownType+"' scale '"+f.FundedScaling+"' | "+f.RulesVerified.Substring(0,Math.Min(30,f.RulesVerified.Length)));
  }
  var lf = PXStore.FindFirm("Lucid Flex 25K");
  var ev = new PXAccount{Account="E",Firm=lf.Firm,SizeK=25,State="Eval",StartBalance=25000};
  Console.WriteLine("Lucid floor, peak 25500: "+PXRisk.Floor(ev,lf,25500)+"  peak 26500: "+PXRisk.Floor(ev,lf,26500)+" (locks at 25100)");
  var fu = new PXAccount{Account="F",Firm=lf.Firm,SizeK=25,State="Funded",StartBalance=25400,PayoutsTaken=1};
  Console.WriteLine("Lucid Flex funded after payout 1, peak 25700: floor "+PXRisk.Floor(fu,lf,25700));
  var ft = PXStore.FindFirm("FTMO Pro 50K"); var fa = new PXAccount{Account="G",Firm=ft.Firm,SizeK=50,State="Eval",StartBalance=50000};
  Console.WriteLine("FTMO Pro 50K peak 54000 floor "+PXRisk.Floor(fa,ft,54000)+" (locks at 50000)");
  Console.WriteLine("Lucid Flex 25K scaling: eod +500 -> "+PXRisk.ScaledMax(lf,500)+", +1000 -> "+PXRisk.ScaledMax(lf,1000));
  var p0 = PXRisk.Plan(new PXAccount{Account="H",Firm=lf.Firm,SizeK=25,State="Funded",StartBalance=25000}, lf, 25000, 24000, 25000, 2, 0);
  Console.WriteLine("Funded fresh plan: "+p0.Qty+" | "+p0.Note);
  var mr = PXStore.FindFirm("MFFU Rapid 25K");
  var fm = new PXAccount{Account="M",Firm=mr.Firm,SizeK=25,State="Funded",StartBalance=25000};
  Console.WriteLine("MFFU Rapid funded dd type "+PXRisk.DdType(fm,mr)+"; payout goal fresh "+PXRisk.PayoutGoal(fm,mr));
  string info; double mx;
  fm.StartBalance = 25600; fm.PayoutsTaken = 1;
  var days = new System.Collections.Generic.Dictionary<string,double>{{"2026-12-21",300},{"2026-12-22",400}};
  bool ok = PXPayout.Check(fm, mr, 26300, out info, out mx, days);
  Console.WriteLine("MFFU Rapid after payout 1, balance 26300: ok="+ok+" max $"+mx+" "+info+" (old rule would demand profit >= 1100 since 25600)");
}}
