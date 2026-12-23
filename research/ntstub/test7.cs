using System; using NinjaTrader.NinjaScript.AddOns;
public static class T7 { public static void Main() {
  foreach (string s in new[]{"MNQ 03-27","MNQ MAR27","MNQ Mar27","MNQ Mar 27","MNQ 06-2027","MNQ","MNQ XYZ27"}) { string r; int m,y; bool ok=PXEngine.ParseContract(s,out r,out m,out y); Console.WriteLine(s.PadRight(12)+ok+" "+r+" "+m+" "+y); }
  Console.WriteLine("same MAR27 vs 03-27: "+PXEngine.SameContract("MNQ MAR27","MNQ 03-27")+"; MAR27 vs 06-27: "+PXEngine.SameContract("MNQ MAR27","MNQ 06-27"));
  NinjaTrader.Core.Globals.UserDataDir = "/tmp/stub/ud13"; PXStore.LoadOnce();
  PXStore.Settings.Find(x=>x.Key=="Instrument").Value="MNQ MAR27"; string t; int d=PXEngine.DaysToRoll(out t); Console.WriteLine(d+" "+t);
}}
