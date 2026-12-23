using System; using NinjaTrader.NinjaScript.AddOns;
public static class T5 { public static void Main() {
  NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud11"; PXStore.LoadOnce();
  string[] ts = { "2026-12-23 10:00", "2026-12-24 12:00", "2026-12-24 13:20", "2026-12-25 10:00", "2026-12-27 18:30", "2026-12-28 10:00", "2026-12-31 16:30", "2026-12-31 19:00", "2027-01-01 10:00", "2027-01-03 18:30", "2027-01-18 14:00", "2027-01-18 19:00" };
  foreach (string t in ts) { var d = DateTime.ParseExact(t, "yyyy-MM-dd HH:mm", null); Console.WriteLine(t + " " + d.DayOfWeek.ToString().Substring(0,3) + "  open=" + PXEngine.MarketOpen(d) + "  earlyClose=" + PXCal.EarlyClose(d)); }
  Console.WriteLine("Dec 24 practice end " + PXCal.Minus(PXCal.EarlyClose(new DateTime(2026,12,24)), 20) + " flatten " + PXCal.Minus(131500, 5));
}}
