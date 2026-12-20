using System; using System.Linq; using NinjaTrader.NinjaScript.AddOns;
public static class T3 { public static void Main() {
  NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud9"; PXStore.LoadOnce();
  foreach (var a in PXStore.Accounts) { var f = PXStore.FindFirm(a.Firm); Console.WriteLine(a.Account+" -> "+a.Firm+" own target "+a.ProfitTarget+" used target "+PXStore.TargetFor(a,f)+" firm found "+(f!=null)); }
  Console.WriteLine("firms: "+PXStore.Firms.Count+" ; "+string.Join(", ", PXStore.Firms.Take(6).Select(x=>x.Firm+"("+x.Plan+")")));
  PXStore.SaveAll(); Console.WriteLine(System.IO.File.ReadAllLines("/tmp/stub/ud9/PropBot/Firms.csv")[0]);
}}
