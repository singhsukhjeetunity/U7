// Tests of the v15 and v16 logic without NinjaTrader. Run with research/ntstub/v15/run.sh
using System; using System.IO; using System.Linq; using System.Collections.Generic; using NinjaTrader.Cbi; using NinjaTrader.Data; using NinjaTrader.NinjaScript.AddOns;
public static class T {
  static int bad, n;
  static void Ok(string what, bool ok, object got = null) { n++; if (!ok) bad++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what + (got == null ? "" : "   [" + got + "]")); }
  static void Set(string k, string v) { var s = PXStore.Settings.FirstOrDefault(x => x.Key == k); if (s == null) PXStore.Settings.Add(new PXSetting { Key = k, Value = v }); else s.Value = v; }
  static Account Acc(string name, double eq) { var a = new Account { Name = name, Equity = eq, ConnectionStatus = ConnectionStatus.Connected }; Account.All.Add(a); return a; }
  static PXAccount Row(string name, string firm, int k, string state, int pri) { var a = new PXAccount { Account = name, Firm = firm, SizeK = k, State = state, StartBalance = k * 1000, Enabled = true, Priority = pri }; PXStore.Accounts.Add(a); return a; }
  // a filled entry the way NinjaTrader reports it
  static void Fill(Account a, double px) { Order o = a.Sent.Last(x => x.Name == "PB-entry"); a.Positions.Add(new Position { Instrument = o.Instrument, Quantity = o.Quantity, AveragePrice = px, MarketPosition = o.OrderAction == OrderAction.Buy ? MarketPosition.Long : MarketPosition.Short }); o.OrderState = OrderState.Filled; o.Filled = o.Quantity; o.AverageFillPrice = px; a.Fire(o); }

  static void Engine() {
    PXStore.Accounts.Clear();
    var ap = Acc("SimApex", 50000); var lu = Acc("SimLucid", 25000); var tp = Acc("SimTpt", 25000); Acc("SimBanned", 25000);
    Row("SimApex", "Apex EOD 50K", 50, "Eval", 1); Row("SimLucid", "Lucid Flex 25K", 25, "Eval", 2); Row("SimTpt", "TPT Intraday 25K", 25, "Eval", 3); Row("SimBanned", "TestBan", 25, "Eval", 4);
    PXStore.Firms.Add(new PXFirm { Firm = "TestBan", Company = "X", SizeK = 25, MaxDrawdown = 1000, Automation = "Banned" });
    Set("FlattenTime", "235959"); Set("MarketClosures", ""); Set("ManualClickGapSec", "0");
    var e = PXEngine.I;
    Ok("stopped: nothing can be sent", e.Next().Block.StartsWith("Press Start"));
    e.Start(); Ok("engine starts in manual mode", e.Running && !PXEngine.IsAuto, e.Status);
    Ok("no live price yet: blocked", e.Next().Block.StartsWith("No live price"));
    BarsRequest.Last.Bars.Count = 3; BarsRequest.Last.Tick(); System.Threading.Thread.Sleep(3300);   // one engine check reads the balances
    PXNext x = e.Next();
    Ok("next up is priority 1", x.Account == "SimApex" && x.Block == "", x.Account + " " + x.Qty + " " + x.Block);
    Ok("panel shows 50K eval start: 8 MNQ, stop 25, target 37.5, risk $400", x.Qty == 8 && x.StopPts == 25 && x.TgtPts == 37.5 && x.Risk == 400, x.Qty + "/" + x.StopPts + "/" + x.TgtPts + "/" + x.Risk);
    Ok("banned firm is never in line", x.Ready == 3 && x.Others.Contains("1 halted"), x.Ready + "; " + x.Others);
    e.SkipNext("SimApex"); Ok("skip moves on", e.Next().Account == "SimLucid", e.Next().Account);
    e.SkipNext("SimLucid"); e.SkipNext("SimTpt"); Ok("skipping everyone starts over", e.Next().Account == "SimApex");
    Ok("pick an account", e.Pick("SimTpt").Contains("next up") && e.Next().Account == "SimTpt" && e.Next().Picked);
    Ok("picking a banned account is refused", e.Pick("SimBanned").Contains("cannot trade") && e.Next().Account == "SimApex", e.Next().Account);
    // stale panel
    var stale = e.Next(); stale.Qty = 3; string m = e.ManualTrade(1, stale); Ok("changed trade: nothing sent", m.StartsWith("Nothing sent") && ap.Sent.Count == 0, m);
    // a click
    Set("ManualClickGapSec", "2"); m = e.ManualTrade(1, e.Next()); Ok("BUY sends one order on one account", ap.Sent.Count == 1 && lu.Sent.Count == 0 && tp.Sent.Count == 0 && ap.Sent[0].OrderAction == OrderAction.Buy && ap.Sent[0].Quantity == 8, m);
    m = e.ManualTrade(1, e.Next()); Ok("double click is ignored", m.Contains("too soon") && lu.Sent.Count == 0, m);
    Set("ManualClickGapSec", "0"); Fill(ap, 25000);
    Order st = ap.Sent.FirstOrDefault(o => o.Name == "PB-stop"), tg = ap.Sent.FirstOrDefault(o => o.Name == "PB-tgt");
    Ok("stop and target placed after the fill", st != null && tg != null && st.StopPrice == 24975 && tg.LimitPrice == 25037.5, st == null ? "none" : st.StopPrice + " / " + tg.LimitPrice);
    x = e.Next(); Ok("next account after the trade", x.Account == "SimLucid", x.Account);
    Ok("SELL off for Lucid while Apex is long (Lucid bans hedging across firms), BUY fine", x.SellBlock.Length > 0 && x.BuyBlock == "", x.SellBlock);
    m = e.ManualTrade(-1, x); Ok("SELL is refused as a hedge", m.Contains("hedge") && lu.Sent.Count == 0);
    e.SkipNext("SimLucid"); x = e.Next(); Ok("TPT may sell (rule is per company there)", x.Account == "SimTpt" && x.SellBlock == "", x.Account);
    // close the Apex trade at the target
    ap.Positions.Clear(); ap.Equity = 50600; ap.Realized = 600; tg.OrderState = OrderState.Filled; ap.Fire(tg);
    var tr = PXStore.Trades.LastOrDefault(); Ok("trade is logged as Manual with +1.5R", tr != null && tr.Strategy == "Manual" && Math.Abs(tr.R - 1.5) < 0.01, tr == null ? "none" : tr.Strategy + " " + tr.R);
    Ok("max trades a day takes the account out of line", !e.Next().After.Contains("SimApex") && e.Next().Others.Contains("max trades"), e.Next().Others);
    PXStore.Accounts.First(a => a.Account == "SimApex").MaxTradesPerDay = 0; Ok("0 = no limit", e.Next().Account == "SimApex", e.Next().Account);
    // daily close
    Set("FlattenTime", "0"); m = e.Next().Block; Ok("after the daily close time clicks are blocked", m.Contains("daily close"), m); Set("FlattenTime", "235959");
    // edge check counts manual trades
    int cnt; double z; for (int i = 0; i < 40; i++) PXStore.Trades.Add(new PXTrade { Strategy = "Manual", R = i % 2 == 0 ? -1 : 0.2, Pnl = i % 2 == 0 ? -100 : 20, ExpR = 0.1, Account = "SimX", Time = "2026-12-01 10:00:00" });
    PXStats.Decay(out cnt, out z); Ok("edge check counts manual trades and sees a bad run", cnt == 41 && z < -2.5, cnt + " z " + z.ToString("F1"));
    Ok("one line of manual stats", PXStats.ManualLine().StartsWith("Your trades: 41"), PXStats.ManualLine());
    e.Kill(); Ok("KILL blocks clicks", e.Next().Block.Contains("KILL") || e.Next().Block.Contains("paused"), e.Next().Block); e.Stop();
    int left = lu.Sent.Count + tp.Sent.Count; Ok("no order was ever sent without a click", left == 0, left);
  }

  // signals: U7 tells you to press, and never sends anything by itself
  static void Alerts() {
    PXStore.Accounts.Clear(); PXStore.Trades.Clear(); Account.All.Clear();
    var a1 = Acc("A1", 25000); var a2 = Acc("A2", 25000);
    var r1 = Row("A1", "FundedNext Rapid Pro 25K", 25, "Eval", 1); var r2 = Row("A2", "TPT Intraday 25K", 25, "Eval", 2); r1.MaxTradesPerDay = 0; r2.MaxTradesPerDay = 0;
    Set("FlattenTime", "235959"); Set("SignalHours", "00:00-23:59"); Set("SignalValidSec", "120"); Set("ManualClickGapSec", "0");
    string sig = Path.Combine(PXStore.Dir, "Signals.csv");
    var e = PXEngine.I; e.Start(); var b = BarsRequest.Last.Bars; var px = new List<double>(); for (int i = 0; i < 100; i++) px.Add(25000 - i);
    b.C = i => px[Math.Min(i, px.Count - 1)]; b.Count = px.Count; BarsRequest.Last.Tick(); System.Threading.Thread.Sleep(3300);
    Action<double> bar = v => { px.Insert(px.Count - 1, v); b.Count = px.Count; BarsRequest.Last.Tick(); };
    Action<int> cross = d => { int g = 0; int id = PXEngine.I.AlertsToday; while (PXEngine.I.AlertsToday == id && g++ < 80) bar(px[px.Count - 2] + 3 * d); };
    Ok("falling market: no signal yet", e.Running && e.Alert == null, e.Status);
    cross(1); PXAlert s = e.Alert; Ok("averages cross up: BUY signal waits, nothing sent", s != null && s.Dir == 1 && s.SecondsLeft > 100 && a1.Sent.Count + a2.Sent.Count == 0, s == null ? "none" : s.Side + " " + s.SecondsLeft);
    string m = e.ManualTrade(-1, e.Next()); Ok("SELL is refused while the signal says BUY", m.StartsWith("Nothing sent") && a1.Sent.Count == 0, m);
    m = e.ManualTrade(1, e.Next(), s.Id + 5); Ok("a button of another signal sends nothing", m.Contains("ended") && a1.Sent.Count == 0, m);
    m = e.ManualTrade(1, e.Next(), s.Id); Ok("the click takes it, on one account", a1.Sent.Count == 1 && a2.Sent.Count == 0 && e.Alert == null && e.AlertsTaken == 1, m);
    m = e.ManualTrade(1, e.Next(), s.Id); Ok("the same signal cannot be used twice", m.Contains("ended") && a2.Sent.Count == 0, m);
    Fill(a1, px[px.Count - 1]); var a3 = Acc("A3", 25000); var r3 = Row("A3", "FundedNext Rapid Pro 25K", 25, "Eval", 1); r3.MaxTradesPerDay = 0; e.Reload(); System.Threading.Thread.Sleep(3300);
    Ok("A3 (same firm as A1) is next, and may only buy while A1 is long", e.Next().Account == "A3" && e.Next().SellBlock.Length > 0, e.Next().Account);
    cross(-1); s = e.Alert; Ok("SELL signal: A3 would hedge, so U7 brings up A2", s != null && s.Dir == -1 && e.Next().Account == "A2" && e.Next().SellBlock == "", e.Next().Account);
    // close A1: placeholder trades stay out of the statistics
    a1.Positions.Clear(); a1.Realized = -50; var st = a1.Sent.First(o => o.Name == "PB-stop"); st.OrderState = OrderState.Filled; a1.Fire(st);
    var tr = PXStore.Trades.LastOrDefault(); Ok("placeholder trade is labelled and not in your statistics", tr != null && tr.Strategy == "Placeholder" && PXStats.ManualLine().Contains("none"), tr == null ? "none" : tr.Strategy);
    if (e.Alert == null) cross(1); s = e.Alert; e.DismissAlert(s.Id); Ok("not this one: gone, normal clicking is back", e.Alert == null && e.Next().Block == "", e.Next().Block);
    Set("SignalValidSec", "5"); int c0 = e.AlertsToday, ms = e.AlertsMissed; while (e.AlertsToday == c0) { cross(1); if (e.AlertsToday == c0) cross(-1); } s = e.Alert; System.Threading.Thread.Sleep(8500);
    Ok("not clicked in time: counts as missed", s != null && e.Alert == null && e.AlertsMissed == ms + 1, e.AlertLine());
    m = e.ManualTrade(s.Dir, e.Next(), s.Id); Ok("late click on an old signal sends nothing", m.Contains("ended"), m);
    Set("SignalHours", "18:00-18:01"); int c1 = e.AlertsToday; for (int i = 0; i < 40; i++) bar(px[px.Count - 2] + 4); for (int i = 0; i < 40; i++) bar(px[px.Count - 2] - 4); Ok("outside SignalHours: silent", e.AlertsToday == c1);
    Set("SignalHours", "junk"); int lv; Ok("unreadable SignalHours gives a warning", e.Health(out lv).Any(x => x.StartsWith("WARN") && x.Contains("SignalHours")));
    Set("SignalHours", "00:00-23:59"); Set("SignalRule", "Off"); for (int i = 0; i < 40; i++) bar(px[px.Count - 2] + 4); for (int i = 0; i < 40; i++) bar(px[px.Count - 2] - 4); Ok("rule Off: silent", e.AlertsToday == c1);
    // many bars at once after a data gap
    Set("SignalRule", "Placeholder"); for (int i = 0; i < 60; i++) px.Insert(px.Count - 1, px[px.Count - 2] + 4); b.Count = px.Count; BarsRequest.Last.Tick(); Ok("old bars after a data gap give no signal", e.AlertsToday == c1, e.AlertsToday - c1);
    e.Stop(); var log = File.ReadAllLines(sig); Ok("every signal is in Signals.csv with its result", log.Length == 1 + c1 && log.Any(x => x.Contains(",taken,")) && log.Any(x => x.Contains(",missed,")) && log.Any(x => x.Contains("passed by you")) && log.All(x => x.Split(',').Length == 9), log.Length - 1 + " lines, " + c1 + " signals");
    int entries = a1.Sent.Concat(a2.Sent).Concat(a3.Sent).Count(o => o.Name == "PB-entry"); Ok("orders sent = clicks", entries == 1, entries);

    // the FairValue rule as an alert: 9:30 fair price, first candle up, then a strong break upwards
    Set("SignalRule", "FairValue"); Set("SignalValidSec", "120"); TimeZoneInfo keep = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
    try { NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time"); } catch { }
    e.Start(); b = BarsRequest.Last.Bars; var t0 = new DateTime(2026, 12, 21, 9, 0, 0); var q = new List<double>(); for (int i = 0; i < 30; i++) q.Add(25000 + i % 2); q.Add(25000); q.Add(25003);
    b.T = i => t0.AddMinutes(i); b.C = i => q[Math.Min(i, q.Count - 1)]; b.O = i => i == 0 ? 25000 : q[Math.Min(i, q.Count) - 1]; b.Count = q.Count + 1; 
    int sent0 = a1.Sent.Count + a2.Sent.Count; BarsRequest.Last.Tick(); bool quiet = e.Alert == null; q.Add(25040); b.Count = q.Count + 1; BarsRequest.Last.Tick();
    Ok("FairValue rule: BUY signal, nothing sent", quiet && e.Alert != null && e.Alert.Dir == 1 && e.Alert.Note.StartsWith("NY") && a1.Sent.Count + a2.Sent.Count == sent0, e.LastSignal);
    m = e.ManualTrade(1, e.Next(), e.Alert == null ? 1 : e.Alert.Id); Ok("its click counts as a trade of yours", m.StartsWith("BUY sent"), m);
    e.Stop(); NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo = keep;
  }

  static void Rules() {
    var f = PXStore.FindFirm("Apex Intraday 50K"); var a = new PXAccount { Account = "R", Firm = f.Firm, SizeK = 50, State = "Eval", StartBalance = 50000 };
    Ok("Apex eval floor climbs past start (locks at the target)", PXRisk.Floor(a, f, 52900) == 50900 && PXRisk.Floor(a, f, 56000) == 53000, PXRisk.Floor(a, f, 52900));
    a.State = "Funded"; Ok("Apex funded floor stops at start + 100", PXRisk.Floor(a, f, 56000) == 50100);
    Ok("payout ladder 1500, 2000, ... 3000", PXRisk.CapFor(f, 0) == 1500 && PXRisk.CapFor(f, 1) == 2000 && PXRisk.CapFor(f, 5) == 3000 && PXRisk.CapFor(f, 9) == 3000);
    var days = new Dictionary<string, double>(); for (int i = 0; i < 5; i++) days["2026-12-0" + (i + 1)] = 560; string info; double mx;
    Ok("Apex payout: 5 days, 50%, buffer", PXPayout.Check(a, f, 52800, out info, out mx, days) && Math.Abs(mx - 700) < 1, info);
    days["2026-12-05"] = 200; Ok("Apex: 4 qualifying days are fine only if 5 reach $200", PXPayout.Check(a, f, 52800, out info, out mx, days), info);
    days["2026-12-05"] = 199; Ok("Apex: a $199 day does not count", !PXPayout.Check(a, f, 52800, out info, out mx, days) && info.Contains("4/5"), info);
    a.PayoutsTaken = 6; Ok("Apex: no seventh payout", !PXPayout.Check(a, f, 60000, out info, out mx, days) && info.Contains("closes"), info);
    var r = PXStore.FindFirm("FundedNext Rapid Pro 25K"); var b = new PXAccount { Account = "R2", Firm = r.Firm, SizeK = 25, State = "Funded", StartBalance = 25000 };
    var d2 = new Dictionary<string, double> { { "2026-12-01", 150 }, { "2026-12-02", 150 }, { "2026-12-03", 150 } };
    Ok("FundedNext Rapid Pro: $450 is under the $500 cycle minimum", !PXPayout.Check(b, r, 25450, out info, out mx, d2) && info.Contains("cycle min"), info);
    // firm rows win over general rows
    PXStore.Rules.Add(new PXRiskRule { Stage = "EVAL_START", Firm = "Lucid Flex 25K", SizeK = 25, RiskValue = 0.4, StopPts = 25, Rr = 3 });
    Ok("a firm row wins over an any-firm row", PXRisk.FindRule("EVAL_START", 25, "Lucid Flex 25K").Rr == 3 && PXRisk.FindRule("EVAL_START", 25, "Lucid Pro 25K").Rr == 1.25);
    PXStore.Rules.RemoveAt(PXStore.Rules.Count - 1);
    var lx = PXStore.FindFirm("TPT EOD 25K"); var ev = new PXAccount { Account = "R3", Firm = lx.Firm, SizeK = 25, State = "Eval", StartBalance = 25000 };
    var p = PXRisk.Plan(ev, lx, 26600, 25600, 26600, 2); Ok("target reached but days missing: 1 contract", p.Qty == 1, p.Qty + " " + p.Note);
    foreach (PXFirm q in PXStore.Firms) if (q.Firm != "TestBan" && (q.MaxDrawdown <= 0 || q.ProfitTarget <= 0 || q.MaxContracts <= 0 || q.SplitPct <= 0)) Ok("row complete: " + q.Firm, false);
    Ok("firm rows", PXStore.Firms.Count(q => q.Automation == "Manual only") > 20 && !PXStore.Firms.Any(q => q.Company == "Topstep" || q.Company == "Alpha" || q.Company == "E8"), PXStore.Firms.Count);
  }

  // the optimizer sizes exactly like the engine
  static void Parity() {
    var rng = new Random(5); int diff = 0, cnt = 0; string first = "";
    foreach (PXFirm f in PXStore.Firms.Where(x => x.Firm != "TestBan")) {
      var o = new PXOpt(f, 2, 0.1, 1); var cur = o.Current();
      for (int i = 0; i < 300; i++) {
        bool fu = rng.Next(2) == 0; double init = f.SizeK * 1000;
        var a = new PXAccount { Account = "P", Firm = f.Firm, SizeK = f.SizeK, State = fu ? "Funded" : "Eval", StartBalance = init, PayoutsTaken = rng.Next(4) };
        double peak = init + rng.NextDouble() * 1.4 * f.ProfitTarget, floor = PXRisk.Floor(a, f, peak), eq = floor + 10 + rng.NextDouble() * (peak - floor), day = eq + (rng.NextDouble() - 0.4) * 400;
        PXPlan p = PXRisk.Plan(a, f, eq, floor, day, 2);
        int st = Array.IndexOf(PXRisk.Stages, p.Stage); string w; double rem; PXRisk.Stage(a, f, eq, floor, out w, out rem);
        int q = o.Qty(ref cur[st], fu, eq, floor, day, rem, !fu && rem <= 0); cnt++;
        if (q != p.Qty) { diff++; if (first == "") first = f.Firm + " " + p.Stage + " engine " + p.Qty + " sim " + q + " | " + p.Note; }
      }
    }
    Ok("optimizer and engine give the same size in " + cnt + " random situations", diff == 0, diff + " differ " + first);
  }

  static void Optimize(string firm, double edge, bool perTrade) {
    var sw = System.Diagnostics.Stopwatch.StartNew(); var o = new PXOpt(PXStore.FindFirm(firm), 2, edge, 2); var r = o.Run(perTrade); 
    Console.WriteLine("\n" + firm + " edge " + edge + (perTrade ? " per trade" : " per eval") + "  " + sw.Elapsed.TotalSeconds.ToString("F1") + "s  better=" + r.Better + " " + r.Error);
    foreach (var s in new[] { r.Now, r.Best }) Console.WriteLine("   pass " + (s.Pass * 100).ToString("F1") + "%  paid " + (s.PaidShare * 100).ToString("F1") + "%  payouts " + s.Payouts.ToString("F2") + "  $" + s.PayoutUsd.ToString("F0") + "  net " + s.Net.ToString("F0") + " +-" + s.NetSe.ToString("F0") + "  trades " + s.Trades.ToString("F0") + "  per trade " + s.PerTrade.ToString("F2"));
    foreach (var x in r.Rows) Console.WriteLine("   " + x.Stage.PadRight(22) + x.NowRisk.PadRight(7) + x.NowRr + "  ->  " + x.BestRisk.PadRight(7) + x.BestRr + "   " + x.Example);
    Ok(firm + ": suggestion is not worse than now", r.Error == "" && (perTrade ? r.Best.PerTrade >= r.Now.PerTrade - 1 : r.Best.Net >= r.Now.Net - 2 * (r.Best.NetSe + r.Now.NetSe)));
  }

  public static void Main(string[] a) {
    NinjaTrader.Core.Globals.UserDataDir = a[1]; NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo = TimeZoneInfo.Local; PXStore.LoadOnce();
    if (a[0] == "logic") { Engine(); Alerts(); Rules(); Parity(); }
    if (a[0] == "opt") Optimize(a[2], double.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture), a.Length > 4);
    if (a[0] == "migrate") {
      Ok("old data copied first", File.Exists(Path.Combine(a[1], "U7-before-v15", "Settings.csv")));
      Ok("strategy is Manual, practice settings gone, flatten time kept", PXStore.S("Strategy", "") == "Manual" && !PXStore.Settings.Any(x => x.Key.StartsWith("Practice")) && PXStore.S("FlattenTime", "") == "154500", PXStore.S("FlattenTime", ""));
      Ok("accounts kept with their firm", PXStore.Accounts.Count == 3 && PXStore.Accounts[0].Firm == "Lucid Flex 25K" && PXStore.Accounts[0].Enabled);
      Ok("your own edit of a firm row kept", PXStore.FindFirm("Lucid Flex 25K").EvalFee == 47.5);
      Ok("used dropped row stays, unused ones go", PXStore.FindFirm("Tradeify Growth 25K") != null && PXStore.FindFirm("Topstep Combine 50K") == null && PXStore.FindFirm("E8 Signature 50K") == null);
      Ok("Tradeify is Manual only, Apex filled in", PXStore.FindFirm("Tradeify Select Flex 25K").Automation == "Manual only" && PXStore.FindFirm("Tradeify Growth 25K").Automation == "Manual only" && PXStore.FindFirm("Apex EOD 50K").PayoutCaps.StartsWith("1500"), PXStore.FindFirm("Tradeify Growth 25K").Automation);
      Ok("no firm twice", PXStore.Firms.GroupBy(x => x.Firm).All(g => g.Count() == 1), PXStore.Firms.Count);
      Ok("old risk rows still count for any firm", PXStore.Rules.All(x => x.Firm == "") && PXRisk.FindRule("EVAL_START", 25, "Lucid Flex 25K").RiskValue == 0.33);
      PXStore.SaveAll();
    }
    Console.WriteLine("\n" + (bad == 0 ? "ALL " + n + " PASS" : bad + " of " + n + " FAILED"));
    Environment.Exit(bad == 0 ? 0 : 1);
  }
}
