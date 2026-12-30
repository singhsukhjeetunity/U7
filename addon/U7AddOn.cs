#region Using declarations
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Xml.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.Data;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
using NinjaTrader.NinjaScript;
#endregion

// =====================================================================================
// U7 AddOn (NinjaTrader 8, formerly PropBot)  -  Control Center > New > U7
// One engine runs every prop account from a single MNQ 1-minute feed. No per-account strategy
// instances. All settings/rules/accounts are edited in the window; CSV files are only storage.
//
// v26 (trade history): tab with every closed trade from Trades.csv, with filters and totals. Display only: nothing in signals, sizing or orders changed.
// v25 (5 a day): U7's own signal rule is now the tested 5-a-day strategy (class PXFive): side from last week's range, a clean last hour or the
// 9:30 open, checked every 5 minutes from 9:35 to 13:00 New York, with catch-up trades on slow days and a stop for the day after 3 blown accounts.
// Every number is on the Settings tab. The older rules (test rule, NY open rule, automatic trading) are gone.
// v24 (real commission): U7 reads the commission of every fill and sizes targets with it, so rounding or a wrong guess never costs an extra
// trade. If the last eval win must match the first one, the target is split over two prices a tick apart. "Done for today" instead of "paused".
// v23 (losses end the account): when a trade risks everything above the drawdown floor, its stop sits on the first tick past the floor, costs
// not counted, so one full loss breaches the account instead of leaving a few dollars. Targets use the account's real commission once known.
// v22 (automatic ledger): U7 suggests ledger entries for evals bought, evals passed and funded, payouts and monthly costs; you
// confirm each one with a tick. Your own prices per plan, export to Excel, tab Results: real results against the plan, bankroll levels.
// v20 (screen): a trade taken back after a restart shows its real stop, target and risk; an account that used up its trades says "done for today".
// v19 (late accounts): an account NinjaTrader had not loaded yet at Start is connected by itself as soon as it shows up, with its open trade.
// v18 (firm rules): every firm row rechecked on the firms' own sites on 2026-12-25; saved rows get the new values except where you edited them.
// v17 (screen): list of open trades with live profit and a Close button, the account that is next stands out in the table,
// "Eval passed" and "Payout taken" fill in the rows and the ledger, signal bar and small view on the Dashboard.
// v16 (signal alerts): U7 reads the signal itself from the 1-minute bars and tells you to press: sound, lit button, pop-up on top of
// your other windows, countdown. It still sends nothing until you click.
// v15 (button-press trading): U7 never trades by itself. You press BUY or SELL on the
// Dashboard; U7 picks the next account in line and places one trade with the size, stop and target of its stage.
//   * one click = one trade on one account, never the same signal on several accounts
//   * the "Next up" panel shows account, size, stop, target and dollar risk before the click; Skip moves on
//   * firms whose rules ban bots are "Manual only": your clicks work there, a bot would not be allowed
//   * risk and RR depend on the account's STAGE; the optimizer (Risk & RR tab) simulates a firm's own rules and
//     suggests risk and RR for every stage, saved as rows for that firm plan
// v13.1: hedge guard. Before every entry, skip any account whose entry would be the opposite side of a position
//     or working entry in the same product group on another account at the same company (and, for companies in
//     HedgeCrossFirm such as Lucid, at any firm). See PXHedge and the HedgeGuard / HedgeCrossFirm settings.
// =====================================================================================
namespace NinjaTrader.NinjaScript.AddOns
{
    #region Models
    public class PXFirm
    {
        public string Firm { get; set; }
        public string Company { get; set; }          // e.g. Lucid
        public string Plan { get; set; }             // e.g. Flex, Pro
        public int SizeK { get; set; }               // account size in thousands
        public double ProfitTarget { get; set; }     // eval profit target $ (accounts use this unless they set their own)
        public double EvalFee { get; set; }          // price of one eval $, informational (pre-fills the Ledger)
        public double ActivationFee { get; set; }    // activation fee $ when funded, informational
        public string DrawdownType { get; set; }     // Trailing | EOD | Static
        public double MaxDrawdown { get; set; }
        public double DailyLossLimit { get; set; }   // 0 = none
        public int MaxContracts { get; set; }        // in MNQ micros
        public double PayoutCap { get; set; }        // 0 = none
        public int WinDaysNeeded { get; set; }       // winning days required per payout cycle (0 = rule not used)
        public double WinDayMin { get; set; }        // a day counts as winning if its profit >= this
        public double ConsistencyPct { get; set; }   // best day must be <= this % of cycle profit (0 = none)
        public double PayoutMin { get; set; }        // minimum payout request
        public double PayoutMaxPct { get; set; }     // max request as % of profit (0 = 100), see PayoutPctOfTotal
        public double BufferAbove { get; set; }      // balance must exceed INITIAL balance by this before a payout (0 = none)
        public double SplitPct { get; set; }         // trader share, informational
        public string PayoutCaps { get; set; }       // cap per payout number, last one repeats: "1500;1500;2000" (blank = PayoutCap every time)
        public int MaxPayouts { get; set; }          // the firm closes the account after this many payouts (0 = no limit)
        public double MinCycleProfit { get; set; }   // profit a payout cycle must make before a request (0 = no rule)
        public double EvalLockAbove { get; set; }    // eval floor stops at InitialBalance + this when it differs from funded (0 = same as LockAbove)
        public string Automation { get; set; }       // Allowed | Manual only (your clicks only, the firm bans bots) | Banned (never traded)
        public string RulesVerified { get; set; }    // date you last checked the firm's rules
        public double EvalConsistencyPct { get; set; } // eval: best day must be <= this % of total eval profit (0 = no rule)
        public int EvalMinDays { get; set; }         // eval: minimum trading days before it can pass (0 = no rule)
        public double LockAbove { get; set; }        // trailing floor stops at InitialBalance + this (100 at Lucid/Tradeify/MFFU/FundedNext, 0 at FTMO)
        public bool PayoutPctOfTotal { get; set; }   // PayoutMaxPct counts all profit in the account, also what the last payout left (false = this cycle only)
        public bool PayoutLocksFloor { get; set; }   // funded: after the first payout the floor sits at the lock level
        public string FundedDrawdownType { get; set; } // funded drawdown type when it differs from the eval's (blank = same)
        public string FundedScaling { get; set; }    // funded contract limit by end-of-day profit: "10;1000:20" = 10 micros, 20 from $1,000 profit
        public bool PriceMine { get; set; }          // EvalFee and ActivationFee are what you really pay (Ledger tab, "Your prices")
        public string AllIn { get { return PXRisk.AllInNote(Company); } }   // what the firm says about all-in trading (not saved)
        public bool IsBanned { get { return "Banned".Equals((Automation ?? "").Trim(), StringComparison.OrdinalIgnoreCase); } }
        public bool AutoAllowed { get { return "Allowed".Equals((Automation ?? "").Trim(), StringComparison.OrdinalIgnoreCase); } }
        public PXFirm() { Firm = "NewFirm"; Company = ""; Plan = ""; DrawdownType = "EOD"; MaxContracts = 50; RulesVerified = ""; Automation = "Manual only"; PayoutCaps = ""; FundedDrawdownType = ""; FundedScaling = ""; }
    }

    public class PXAccount
    {
        public string Account { get; set; }          // exact NinjaTrader account name
        public string Firm { get; set; }
        public int SizeK { get; set; }
        public string State { get; set; }            // Eval | Funded
        public double StartBalance { get; set; }     // balance when this State began / after last payout
        public double ProfitTarget { get; set; }     // Eval only; 0 = use the firm's profit target
        public double PayoutThreshold { get; set; }  // Funded only, 0 = firm PayoutCap
        public int MaxTradesPerDay { get; set; }      // total per trading day (18:00 ET to 18:00 ET), 0 = no limit
        public string CycleStart { get; set; }       // yyyy-MM-dd: trades from this day count toward the current payout cycle (set it after each payout)
        public int PayoutsTaken { get; set; }        // informational
        public bool Enabled { get; set; }
        public int Priority { get; set; }             // 1 gets the first signal, then 2, ... ; 0 = after numbered accounts
        public double InitialBalance { get; set; }    // account size at purchase; the trailing drawdown locks here (0 = SizeK x 1000)
        public string ForceStage { get; set; }        // testing only: force a risk stage (blank = automatic)
        public PXAccount() { State = "Eval"; SizeK = 50; MaxTradesPerDay = 1; }
    }

    // One row per account STAGE. The engine picks the row for the account's current stage (a row for its firm plan first, else a row for
    // any firm) and works out size, stop and target from the dollars in it. See PXSizer for how the stage is chosen.
    public class PXRiskRule
    {
        public string Stage { get; set; }            // EVAL | FUNDED_BUILD | FUNDED_WIN_DAYS | FUNDED_REBUILD
        public string Firm { get; set; }             // firm row this applies to (blank = any firm)
        public int SizeK { get; set; }
        public string RiskMode { get; set; }         // AllRoom = everything above the drawdown floor | Usd = fixed dollars | PctBuffer = share of the room
        public double RiskValue { get; set; }        // dollars (Usd) or share such as 0.2 (PctBuffer); not used with AllRoom
        public double StopPts { get; set; }          // stop distance to aim for; it gets wider when the size limit allows fewer contracts
        public double TargetUsd { get; set; }        // what one win makes, after costs (0 = use UpToUsd, Rr, or all that is missing)
        public double UpToUsd { get; set; }          // funded: build until total profit is this much (0 = until the payout goal)
        public double Rr { get; set; }               // only when TargetUsd and UpToUsd are 0: target = risk x Rr
        public int MaxQty { get; set; }              // 0 = firm limit only
        public string Notes { get; set; }
        public string AsTrade                        // a typical trade of this row, for the table (not saved)
        {
            get
            {
                int i = Array.IndexOf(PXRisk.Stages, Stage); string miss;
                PXFirm f = string.IsNullOrWhiteSpace(Firm) ? null : PXStore.FindFirm(Firm.Trim());
                if (i < 0 || f == null) return "";
                try { PXCell[] c = PXRisk.Cells(SizeK, Firm, out miss); if (miss != null) return ""; c[i] = PXRisk.Cell(this); return PXRisk.Example(f, c, i); } catch { return ""; }
            }
        }
        public PXRiskRule() { Stage = "EVAL"; SizeK = 50; RiskMode = "AllRoom"; StopPts = 50; Rr = 1; Notes = ""; Firm = ""; }
    }

    public class PXGoal
    {
        public string Month { get; set; }            // yyyy-MM
        public double PayoutUsd { get; set; }        // payouts you want to receive this month ($)
        public int PayoutCount { get; set; }         // number of payouts
        public int FundedTarget { get; set; }        // funded accounts you want running by month end
        public int ActiveAccounts { get; set; }      // accounts (evals + funded) to keep running at all times
        public double FeeBudget { get; set; }        // max spend on evals / activations this month ($)
        public double AvgEvalCost { get; set; }      // what one eval costs you all-in ($)
        public string Notes { get; set; }
        public PXGoal() { Month = DateTime.Now.ToString("yyyy-MM"); ActiveAccounts = 25; FundedTarget = 5; PayoutCount = 3; PayoutUsd = 1500; FeeBudget = 2500; AvgEvalCost = 100; Notes = ""; }
    }

    public class PXSetting
    {
        public string Key { get; set; }
        public string Value { get; set; }
        public string Group { get { return PXStore.SettingMeta(Key, 0); } }   // read-only: shown in the grid, not saved
        public string Info { get { return PXStore.SettingMeta(Key, 1); } }
    }

    public class PXLedger
    {
        public string Date { get; set; }             // yyyy-MM-dd
        public string Type { get; set; }             // Eval fee | Activation fee | Reset fee | Data / platform fee | Payout | Refund | Other cost  (old files: Fee)
        public string Firm { get; set; }
        public string Account { get; set; }
        public int SizeK { get; set; }
        public double Amount { get; set; }           // always a positive number; Type decides money in or out
        public string Note { get; set; }
        public string Source { get; set; }           // blank = typed by you | button | U7 = suggested by U7, confirmed by you
        public PXLedger() { Source = ""; Date = DateTime.Now.ToString("yyyy-MM-dd"); Type = "Eval fee"; Note = ""; Account = ""; }
        public static readonly string[] Types = { "Eval fee", "Activation fee", "Reset fee", "Data / platform fee", "Payout", "Refund", "Other cost" };
        public bool IsPayout { get { return "Payout".Equals(Type, StringComparison.OrdinalIgnoreCase); } }
        public bool IsRefund { get { return "Refund".Equals(Type, StringComparison.OrdinalIgnoreCase); } }
        public double FeeAmount { get { return IsPayout ? 0 : IsRefund ? -Amount : Amount; } }   // what it adds to fees
        public double PayoutAmount { get { return IsPayout ? Amount : 0; } }
    }

    public class PXTodo
    {
        public string Time { get; set; }
        public string Message { get; set; }          // legacy / plain text
        public bool Done { get; set; }
        public int Priority { get; set; }            // 1 high, 2 medium, 3 low
        public string Action { get; set; }           // REQUEST PAYOUT | ACTIVATE FUNDED | BUY REPLACEMENT | CHECK ACCOUNT | FIX | CHECK STRATEGY | SETUP | INFO
        public string Account { get; set; }
        public string Firm { get; set; }
        public string Detail { get; set; }           // what to do, in steps
    }

    public class PXTodoRow
    {
        public string Priority { get; set; }
        public string Action { get; set; }
        public string Account { get; set; }
        public string Firm { get; set; }
        public string What { get; set; }
        public string Time { get; set; }
        public string Done { get; set; }
        public PXTodo Src;                           // field, so the grid does not show it
    }

    public class PXTrade
    {
        public string Time { get; set; }
        public string Account { get; set; }
        public string Session { get; set; }
        public string Firm { get; set; }
        public string State { get; set; }
        public int SizeK { get; set; }
        public string Side { get; set; }
        public int Qty { get; set; }
        public double Pnl { get; set; }
        public double R { get; set; }                // pnl / planned risk
        public double ExpR { get; set; }             // expected R at entry (from ExpectedWinRate and RR)
        public string Stage { get; set; }            // risk stage used for this trade
        public double RiskUsd { get; set; }          // planned risk ($)
        public double StopPts { get; set; }
        public double TgtPts { get; set; }
        public double Rr { get; set; }
        public double Entry { get; set; }
        public string Strategy { get; set; }
        public double Cost { get; set; }             // commission and fees of one contract for the whole trade, as charged (-1 = not known)
        public PXTrade() { Cost = -1; }
    }

    public class PXDash
    {
        public string Account { get; set; }
        public string Firm { get; set; }
        public string State { get; set; }
        public int SizeK { get; set; }
        public double Equity { get; set; }
        public double DrawdownFloor { get; set; }
        public double Buffer { get; set; }
        public double Profit { get; set; }
        public double DayPnl { get; set; }
        public string Stage { get; set; }
        public string Progress { get; set; }
        public double ProgressPct { get; set; }
        public string DayPnlColor { get; set; }
        public string NextTrade { get; set; }
        public string Trades { get; set; }
        public string Payout { get; set; }
        public string Status { get; set; }
        public string Line { get; set; }             // place in the line for the next trade: NEXT, 2, 3 ... (set by the window)
        public bool IsNext { get; set; }
    }

    public class PXPreview
    {
        public string Account { get; set; }
        public string Firm { get; set; }
        public string State { get; set; }
        public string Stage { get; set; }
        public string Why { get; set; }
        public double Equity { get; set; }
        public double Buffer { get; set; }
        public string Rule { get; set; }
        public double RiskUsd { get; set; }
        public int Qty { get; set; }
        public double StopPts { get; set; }
        public double TgtPts { get; set; }
        public double Rr { get; set; }
        public double WinUsd { get; set; }
        public double LossUsd { get; set; }
        public string Note { get; set; }
    }

    // What the Next up panel shows: the trade your next click sends.
    public class PXNext
    {
        public string Account = "", Firm = "", State = "", Stage = "", Why = "", Rule = "", Note = "", Others = "";
        public string Block = "", BuyBlock = "", SellBlock = "";   // why nothing / BUY / SELL can be sent (blank = fine)
        public int Qty, Ready;
        public double StopPts, TgtPts, Rr, Risk, Win, Buffer;
        public bool Picked;
        public List<string> After = new List<string>(), Line = new List<string>();   // Line = every ready account, in order
        public bool SameTrade(PXNext o) { return o != null && o.Account == Account && o.Qty == Qty && o.StopPts == StopPts && o.TgtPts == TgtPts; }
    }

    // One open trade, for the list on the Dashboard.
    public class PXOpen
    {
        public string Account = "", Firm = "", Side = "";
        public int Qty;
        public double Entry, Stop, Target, Pnl;
        public bool Filled, HasPnl, Closing;
    }

    // A signal U7 found, waiting for your click.
    public class PXAlert
    {
        public int Id, Dir;
        public string Rule = "", Note = "";
        public double Price;
        public DateTime At, Until;
        public string Side { get { return Dir > 0 ? "BUY" : "SELL"; } }
        public int SecondsLeft { get { return Math.Max(0, (int)Math.Ceiling((Until - DateTime.Now).TotalSeconds)); } }
    }

    public class PXFirmStat
    {
        public string Firm { get; set; }
        public double Fees { get; set; }
        public double Payouts { get; set; }
        public double Net { get; set; }
        public int Trades { get; set; }
        public string WinRate { get; set; }
    }
    #endregion

    #region CSV + store
    public static class PXCsv
    {
        static string[] Split(string l)
        {
            string[] p = l.Split(',');
            for (int i = 0; i < p.Length; i++) p[i] = p[i].Trim();
            return p;
        }

        public static List<T> Load<T>(string file) where T : new()
        {
            var list = new List<T>();
            string path = Path.Combine(PXStore.Dir, file);
            if (!File.Exists(path)) return list;
            var lines = new List<string>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var sr = new StreamReader(fs))
            {
                string s;
                while ((s = sr.ReadLine()) != null) lines.Add(s);
            }
            if (lines.Count < 2) return list;
            string[] h = Split(lines[0]);
            PropertyInfo[] props = typeof(T).GetProperties().Where(x => x.CanWrite).ToArray();
            for (int i = 1; i < lines.Count; i++)
            {
                string l = lines[i].Trim();
                if (l.Length == 0 || l.StartsWith("#")) continue;
                string[] c = Split(l);
                T o = new T();
                for (int j = 0; j < h.Length && j < c.Length; j++)
                {
                    PropertyInfo pi = props.FirstOrDefault(p => p.Name == h[j]);
                    if (pi == null) continue;
                    try
                    {
                        if (pi.PropertyType == typeof(bool))
                            pi.SetValue(o, c[j].Equals("true", StringComparison.OrdinalIgnoreCase) || c[j] == "1", null);
                        else
                            pi.SetValue(o, Convert.ChangeType(c[j], pi.PropertyType, CultureInfo.InvariantCulture), null);
                    }
                    catch { }
                }
                list.Add(o);
            }
            return list;
        }

        public static void Save<T>(string file, IEnumerable<T> items)
        {
            try
            {
                string path = Path.Combine(PXStore.Dir, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                PropertyInfo[] props = typeof(T).GetProperties().Where(x => x.CanWrite).ToArray();
                var sb = new System.Text.StringBuilder();
                sb.AppendLine(string.Join(",", props.Select(p => p.Name).ToArray()));
                foreach (T it in items)
                {
                    var cells = new List<string>();
                    foreach (PropertyInfo p in props)
                    {
                        object v = p.GetValue(it, null);
                        string s = v == null ? "" : Convert.ToString(v, CultureInfo.InvariantCulture);
                        cells.Add(s.Replace(",", ";").Replace("\r", " ").Replace("\n", " "));
                    }
                    sb.AppendLine(string.Join(",", cells.ToArray()));
                }
                // write to a temp file first, then swap, so a crash mid-save never leaves a half-written file
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, sb.ToString());
                if (File.Exists(path)) File.Replace(tmp, path, path + ".bak");
                else File.Move(tmp, path);
            }
            catch (Exception ex)
            {
                try { File.AppendAllText(Path.Combine(PXStore.Dir, "save-errors.log"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + file + ": " + ex.Message + Environment.NewLine); } catch { }
            }
        }
    }

    public static class PXStore
    {
        public static readonly object Gate = new object();
        public static List<PXFirm> Firms = new List<PXFirm>();
        public static List<PXAccount> Accounts = new List<PXAccount>();
        public static List<PXRiskRule> Rules = new List<PXRiskRule>();
        public static List<PXGoal> Goals = new List<PXGoal>();
        public static List<PXSetting> Settings = new List<PXSetting>();
        public static List<PXLedger> Ledger = new List<PXLedger>();
        public static List<PXTrade> Trades = new List<PXTrade>();
        public static List<PXTodo> Todos = new List<PXTodo>();
        public static int TodoVersion;
        static bool loaded;

        public static string Dir { get { return Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "U7"); } }

        static readonly string[][] DefaultSettings = new string[][]
        {
            new[] { "Instrument", "MNQ 03-27" },       // update at each contract roll (the status light warns you before the roll)
            new[] { "SignalRule", "FiveADay" },        // FiveADay | Off: the rule U7 watches for you; you still press the button
            // the 5-a-day strategy (see PXFive); these are the tested values
            new[] { "EntryHours", "09:35-13:00" },     // first and last check for an entry, New York time
            new[] { "CheckEveryMin", "5" },
            new[] { "LastWeekRule", "true" },
            new[] { "LastHourRule", "true" },
            new[] { "CleanMovePct", "0.4" },
            new[] { "CleanMoveMin", "60" },
            new[] { "OpenSideRule", "true" },
            new[] { "StopRangePct", "0.15" },
            new[] { "StopRangeDays", "14" },
            new[] { "CatchUpTimes", "09:35;10:25;11:15;12:05;13:00" },
            new[] { "MaxOpenTrades", "5" },
            new[] { "StopAfterBlown", "3" },
            new[] { "SignalValidSec", "120" },         // a signal not clicked within this many seconds counts as missed
            new[] { "SignalSound", "true" },
            new[] { "SignalPopup", "true" },
            new[] { "FlattenTime", "155500" },         // open trades are closed at this New York time (HHmmss)
            new[] { "ManualClickGapSec", "2" },        // a second click within this many seconds is ignored (double-click guard)
            new[] { "CostPerMicro", "2.24" },          // commission and slippage of one MNQ for a whole trade; sizes, stops and targets include it
            new[] { "MaxStopPts", "100" },             // widest stop U7 uses when few contracts are allowed
            new[] { "MaxTargetPts", "150" },           // farthest target
            new[] { "HeartbeatMinutes", "3" },         // status turns red if no new bar for this long while the market is open
            // CME equity futures holiday closures and early closes, New York time "start>end" (Globex, from CME's holiday calendar
            // via third-party summaries, Dec 2026). Add next year's when CME publishes them.
            new[] { "MarketClosures", PXCal.DefaultClosures },
            new[] { "MaxTotalContracts", "0" },        // 0 = off; cap on total open contracts across accounts
            new[] { "HedgeGuard", "Firm" },            // v13.1: Firm = no opposite sides at one company (+ HedgeCrossFirm); All = none across any accounts; Off
            new[] { "HedgeCrossFirm", "Lucid;FTMO" },       // v13.1: companies whose rules also ban hedging against accounts at other firms (; separated)
            new[] { "EvalConsistencyGuard", "true" },  // evals: stop new entries for the day when today's profit nears the consistency limit
            new[] { "EvalDayCapPct", "0.9" },          // ... at this share of (consistency % x target)
            new[] { "DailyLossGuardPct", "0.95" },     // stop an account at this share of the firm's daily loss limit
            new[] { "ExpectedWinRate", "auto" },       // auto = from each trade's RR and ExpectedEdgeR; or a fixed win rate such as 0.31
            new[] { "ExpectedEdgeR", "0" },            // auto mode: expected average result per trade in R (0 = coin flip)
            new[] { "DecayWindow", "100" },
            new[] { "DecayZ", "2.5" },                 // pause when live edge is this many standard errors below expected
            new[] { "AutoPause", "true" },
            new[] { "CircuitBreakerLoss", "0" },       // 0 = off; pause if ledger net over the window is below -this
            new[] { "CircuitBreakerDays", "30" },
            new[] { "LedgerWatch", "true" },           // suggest ledger entries from what your accounts do
            new[] { "BankrollStart", "5000" },         // money set aside for this at the start (Results tab)
            new[] { "OptEvalDays", "20" },             // optimizer: trading days an eval may take
            new[] { "OptFundedDays", "100" }            // optimizer: trading days a funded account is followed
        };

        // Settings that newer versions no longer have.
        static readonly string[] Obsolete = { "PracticeEveryMin", "PracticeStart", "PracticeEnd", "PracticeFlatten", "UseStrategyStop", "TradeMode",
            "MaxEntriesPerBar", "AllowTestOnNonSim", "MaxUnrecoveredPerFirm",
            "EvalNearTargetPct", "FundedNearPayoutPct", "LowBufferPct", "MaxRiskPctOfBuffer", "RaiseToWinDayMin", "MinOneContract",   // these six: v21
            "Strategy", "SignalHours", "MinBodyAtr", "BosLookback", "MinExtensionPoints", "SignalCooldownBars", "OneReversionPerSession" };   // v25

        // First start of v15 on an existing data folder: a full copy is kept, so the older version can be put back.
        static void BackupBeforeV15()
        {
            string copy = Dir + "-before-v15";
            if (!File.Exists(Path.Combine(Dir, "Settings.csv")) || Directory.Exists(copy)) return;
            string tmp = copy + ".tmp";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);   // left by a copy that did not finish
            Directory.CreateDirectory(tmp);
            foreach (string d in Directory.GetDirectories(Dir, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(tmp + d.Substring(Dir.Length));
            foreach (string f in Directory.GetFiles(Dir, "*", SearchOption.AllDirectories)) File.Copy(f, tmp + f.Substring(Dir.Length), true);
            Directory.Move(tmp, copy);
        }

        // Moves v13 / v14 data to v15: no Practice signals, new firm list, "Manual only" firms.
        static void MigrateV15()
        {
            PXSetting pf = Settings.FirstOrDefault(x => x.Key == "PracticeFlatten");
            if (pf != null && !Settings.Any(x => x.Key == "FlattenTime")) Settings.Add(new PXSetting { Key = "FlattenTime", Value = pf.Value });
            Settings.RemoveAll(x => Obsolete.Contains(x.Key));

            // firms you cannot reach from NinjaTrader, or that are no longer sold: the row goes unless an account still uses it
            foreach (string n in DroppedFirms)
            {
                if (!Accounts.Any(a => string.Equals(a.Firm, n, StringComparison.OrdinalIgnoreCase))) { Firms.RemoveAll(f => f.Firm == n); continue; }
                AddAction(2, "CHECK ACCOUNT", "", n, n + " is no longer in the built-in firm list (not on NinjaTrader, or no longer sold). Its row was kept because an account uses it.");
            }
            foreach (PXFirm d in DefaultFirms())
            {
                PXFirm ex = Firms.FirstOrDefault(x => x.Firm == d.Firm);
                if (ex == null) continue;   // added by LoadOnce
                if (d.Company == "Apex") { Firms[Firms.IndexOf(ex)] = d; continue; }   // was an empty placeholder row
                if (string.IsNullOrEmpty(ex.PayoutCaps)) ex.PayoutCaps = d.PayoutCaps;
                if (ex.MaxPayouts == 0) ex.MaxPayouts = d.MaxPayouts;
                if (ex.MinCycleProfit == 0) ex.MinCycleProfit = d.MinCycleProfit;
                if (ex.EvalLockAbove == 0) ex.EvalLockAbove = d.EvalLockAbove;
            }
            foreach (PXFirm f in Firms)
            {
                if (f.Company == "Tradeify" && f.IsBanned)
                {
                    f.Automation = "Manual only";   // was the built-in value because of its bot rule; clicks are fine there
                    f.RulesVerified = (f.RulesVerified ?? "").Replace("BOT ONLY IF USED AT TRADEIFY ALONE", "clicks are fine; a bot only if you use it at Tradeify alone");
                }
                if (!f.AutoAllowed && !f.IsBanned) f.Automation = "Manual only";
            }
        }

        // v18: what the firms' own sites say on 2026-12-25. { plan, column, "size=built-in value of v17" }: a saved row gets the new
        // built-in value only where it still holds the old one, so everything you changed yourself stays.
        static readonly string[,] V18Old =
        {
            { "Lucid Flex", "MaxPayouts", "25K=0;50K=0;100K=0;150K=0" },
            { "Tradeify Select Flex", "PayoutLocksFloor", "25K=False;50K=False;100K=False;150K=False" },
            { "Tradeify Select Flex", "FundedScaling", "100K=;150K=" },
            { "Tradeify Growth Gauntlet", "MaxPayouts", "25K=0;50K=0;100K=0;150K=0" },
            { "Tradeify Growth Gauntlet", "PayoutLocksFloor", "25K=False;50K=False;100K=False;150K=False" },
            { "MFFU Rapid", "EvalFee", "25K=0;50K=0;100K=0;150K=0" },
            { "MFFU Rapid", "MaxContracts", "25K=20;50K=30;100K=60;150K=80" },
            { "MFFU Rapid EOD", "EvalFee", "25K=0;50K=0" },
            { "MFFU Pro", "EvalFee", "50K=0;100K=0" },
            { "MFFU Pro", "FundedScaling", "50K=;100K=;150K=" },
            { "MFFU Builder", "EvalFee", "25K=0;50K=0;100K=0;150K=0" },
            { "FTMO Pro", "FundedScaling", "50K=;100K=;150K=" },
            { "FTMO Growth", "FundedScaling", "50K=;100K=;150K=" },
            { "FTMO Growth", "WinDayMin", "100K=250;150K=300" },
            { "TPT Intraday", "EvalLockAbove", "25K=1500;50K=3000;150K=9000" },
            { "TPT Classic", "EvalLockAbove", "25K=1500;50K=3000;150K=9000" },
            { "TPT EOD", "EvalLockAbove", "25K=1500;50K=3000;150K=9000" },
            { "TradeDay Fast Pass", "EvalFee", "50K=85;100K=149;150K=225" },
            { "TradeDay Fast Pass", "MaxPayouts", "50K=0;100K=0;150K=0" },
            { "TradeDay Fast Pass", "EvalLockAbove", "50K=3000;100K=6000;150K=9000" },
            { "TradeDay Fast Pass", "FundedScaling", "50K=20;100K=30;150K=40" },
            { "TradeDay Quick Pay", "EvalFee", "50K=59;100K=108;150K=162" },
            { "TradeDay Quick Pay", "EvalLockAbove", "50K=3000;100K=6000;150K=9000" },
            { "BluSky Orbit", "PayoutMin", "50K=500;100K=500;150K=500" },
            { "BluSky Orbit", "BufferAbove", "50K=0;100K=0;150K=0" },
            { "BluSky Orbit", "LockAbove", "50K=100;100K=100;150K=100" }
        };

        // Fingerprints (NoteHash) of the notes older versions wrote (the CSV turns , into ;), to tell them from notes you typed.
        static readonly uint[] V18OldNotes =
        {
            0x02E7406A, 0x075344C3, 0x162649CF, 0x195BA599, 0x1CA94D54, 0x26596A4F, 0x2D238890, 0x30DB4CC8,
            0x3DD4BC98, 0x3F38058D, 0x4872891C, 0x5A23F9BB, 0x5CAB307A, 0x6A87C116, 0x6C783AC8, 0x80C255F3,
            0x8938042F, 0x946FFF99, 0x9857B3A0, 0xA785C58C, 0xB23DCDF9, 0xBE95E703, 0xCF4902F2, 0xE4997EC4,
            0xF59C3497, 0xF8398121, 0xF858D146, 0xFB0A199B, 0xFB74EBFA
        };

        static uint NoteHash(string s)
        {
            uint h = 2166136261;
            unchecked { foreach (char c in (s ?? "").Replace(',', ';')) h = (h ^ c) * 16777619; }
            return h;
        }

        // v21: the Lucid rows are the versions the all-in plan buys (no daily loss limit; Flex with the 50% consistency add-on).
        static readonly string[,] V21Old =
        {
            { "Lucid Flex", "DailyLossLimit", "25K=600;50K=1200;100K=1800;150K=2700" },
            { "Lucid Flex", "EvalConsistencyPct", "25K=40;50K=40;100K=40;150K=40" },
            { "Lucid Flex", "EvalFee", "25K=54.2;50K=89.9;100K=155.02;150K=232.88" },
            { "Lucid Pro", "DailyLossLimit", "25K=600;50K=1200;100K=1800;150K=2700" },
            { "Lucid Pro", "EvalFee", "25K=82.2;50K=127;100K=196.11;150K=263.17" },
            { "Lucid Flex", "PayoutPctOfTotal", "25K=False;50K=False;100K=False;150K=False" },
            { "Tradeify Select Flex", "PayoutPctOfTotal", "25K=False;50K=False;100K=False;150K=False" },
            { "TradeDay Fast Pass", "PayoutPctOfTotal", "25K=False;50K=False;100K=False;150K=False" }
        };
        static readonly uint[] V21OldNotes = { 0x1E1E0D15, 0xCEBEA2D7 };

        // v21: the all-in plan's stages and rows replace the old ones. The old table is kept next to the new one.
        static void MigrateV21()
        {
            string now = Path.Combine(Dir, "RiskRules.csv"), copy = Path.Combine(Dir, "RiskRules-before-v21.csv");
            if (File.Exists(now) && !File.Exists(copy)) File.Copy(now, copy);
            Rules = PXRisk.DefaultRules();
            foreach (PXAccount a in Accounts) a.ForceStage = PXRisk.NewStage(a.ForceStage);
            UpdateFirms(V21Old, V21OldNotes);
            foreach (string[] x in new[] { new[] { "DailyLossGuardPct", "0.8", "0.95" }, new[] { "ExpectedEdgeR", "0.10", "0" }, new[] { "OptFundedDays", "60", "100" } })
                foreach (PXSetting s in Settings) if (s.Key == x[0] && (s.Value ?? "").Trim() == x[1]) s.Value = x[2];
            Settings.RemoveAll(x => Obsolete.Contains(x.Key));
        }

        // v25: the 5-a-day strategy replaces the test rule, the NY open rule and automatic trading. Off stays off.
        static void MigrateV25()
        {
            string now = Path.Combine(Dir, "Settings.csv"), copy = Path.Combine(Dir, "Settings-before-v25.csv");
            if (File.Exists(now) && !File.Exists(copy)) File.Copy(now, copy);
            foreach (PXSetting s in Settings) if (s.Key == "SignalRule" && !"Off".Equals((s.Value ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) s.Value = "FiveADay";
            Settings.RemoveAll(x => Obsolete.Contains(x.Key));
        }

        static void UpdateFirmsV18()
        {
            UpdateFirms(V18Old, V18OldNotes);
            PXSetting hedge = Settings.FirstOrDefault(x => x.Key == "HedgeCrossFirm");
            if (hedge != null && (hedge.Value ?? "").Trim() == "Lucid") hedge.Value = "Lucid;FTMO";   // FTMO's ban counts other firms too
        }

        // Moves saved firm rows to the built-in values of today, only where they still hold the old built-in value.
        static void UpdateFirms(string[,] old, uint[] oldNotes)
        {
            Dictionary<string, PXFirm> now = DefaultFirms().ToDictionary(x => x.Firm);
            for (int i = 0; i < old.GetLength(0); i++)
            {
                PropertyInfo p = typeof(PXFirm).GetProperty(old[i, 1]);
                foreach (string part in old[i, 2].Split(';'))
                {
                    int eq = part.IndexOf('=');
                    string name = old[i, 0] + " " + part.Substring(0, eq);
                    foreach (PXFirm ex in Firms)
                        if (ex.Firm == name && Convert.ToString(p.GetValue(ex, null), CultureInfo.InvariantCulture) == part.Substring(eq + 1))
                            p.SetValue(ex, p.GetValue(now[name], null), null);
                }
            }
            foreach (PXFirm ex in Firms)
            {
                PXFirm d;
                if (now.TryGetValue(ex.Firm ?? "", out d) && oldNotes.Contains(NoteHash(ex.RulesVerified))) ex.RulesVerified = d.RulesVerified;
            }
        }

        public static void LoadOnce()
        {
            lock (Gate)
            {
                if (loaded) return;
                try { BackupBeforeV15(); }
                catch (Exception ex) { throw new IOException("U7 could not make its safety copy of the data folder, so nothing was changed: " + ex.Message, ex); }
                Firms = PXCsv.Load<PXFirm>("Firms.csv");
                Accounts = PXCsv.Load<PXAccount>("Accounts.csv");
                Rules = PXCsv.Load<PXRiskRule>("RiskRules.csv");
                if (Rules.Count == 0) Rules = PXRisk.DefaultRules();
                foreach (PXRiskRule r in Rules) if (r.Firm == null) r.Firm = "";
                Goals = PXCsv.Load<PXGoal>("Goals.csv");
                if (Goals.Count == 0) Goals.Add(new PXGoal());
                Settings = PXCsv.Load<PXSetting>("Settings.csv");
                Ledger = PXCsv.Load<PXLedger>("Ledger.csv");
                foreach (PXLedger l in Ledger) { if (l.Type == "Fee") l.Type = "Other cost"; if (l.Note == null) l.Note = ""; if (l.Account == null) l.Account = ""; }
                PXBooks.Load();
                Trades = PXCsv.Load<PXTrade>("Trades.csv");
                Todos = PXCsv.Load<PXTodo>("Todo.csv");
                Firms.RemoveAll(f => f.Firm == "ExampleFirm");
                foreach (PXFirm f in Firms) { if (f.Company == null) f.Company = ""; if (f.Plan == null) f.Plan = ""; }
                foreach (PXFirm f in Firms) { if (f.FundedDrawdownType == null) f.FundedDrawdownType = ""; if (f.FundedScaling == null) f.FundedScaling = ""; if (f.PayoutCaps == null) f.PayoutCaps = ""; }
                bool moved = !Settings.Any(x => x.Key == "MigratedV15");
                if (moved)
                {
                    MigrateV15();
                    Settings.Add(new PXSetting { Key = "MigratedV15", Value = "1" });
                }
                if (!Settings.Any(x => x.Key == "MigratedV18"))
                {
                    UpdateFirmsV18();
                    Settings.Add(new PXSetting { Key = "MigratedV18", Value = "1" });
                    moved = true;
                }
                if (!Settings.Any(x => x.Key == "MigratedV21"))
                {
                    MigrateV21();
                    Settings.Add(new PXSetting { Key = "MigratedV21", Value = "1" });
                    moved = true;
                }
                if (!Settings.Any(x => x.Key == "MigratedV25"))
                {
                    MigrateV25();
                    Settings.Add(new PXSetting { Key = "MigratedV25", Value = "1" });
                    moved = true;
                }
                foreach (PXFirm d in DefaultFirms())
                    if (!Firms.Any(x => x.Firm == d.Firm)) Firms.Add(d);
                foreach (string[] d in DefaultSettings)
                    if (!Settings.Any(s => s.Key == d[0])) Settings.Add(new PXSetting { Key = d[0], Value = d[1] });
                if (Todos.Count == 0 && !Settings.Any(x => x.Key == "SeededTodo"))
                {
                    Settings.Add(new PXSetting { Key = "SeededTodo", Value = "1" });
                    AddTodo("SETUP: Settings tab - set Instrument to the current MNQ contract (e.g. MNQ 03-27)");
                    AddTodo("SETUP: connect prop accounts in NinjaTrader, then Accounts tab > Import from NinjaTrader; pick Firm from the dropdown, set State, tick Enabled, Save & apply");
                    AddTodo("SETUP: confirm each firm's rules on its own help center (Firms tab) and update RulesVerified");
                    AddTodo("SETUP: Apex, Take Profit Trader and Tradeify are Manual only: your clicks trade there, a bot is not allowed. Ask Apex and Take Profit Trader in writing whether an order button that attaches the stop and target is fine");
                    AddTodo("FIRST SIM RUN: press BUY on the Dashboard with a sim account next up, then confirm in NinjaTrader's Orders tab that the entry gets a linked stop and target");
                }
                loaded = true;
                if (moved) SaveAll();
            }
        }

        // F(company, plan, sizeK, automation, target, maxDD, dailyLoss, micros, payoutCap, winDays, winDayMin, consistency%,
        //   payoutMin, maxPctOfProfit, bufferAbove, split%, evalFee, note). Contracts are MNQ micros (1 mini = 10).
        static PXFirm F(string co, string plan, int k, string auto, double target, double dd, double dll, int micros, double cap,
                        int days, double dayMin, double cons, double payMin, double maxPct, double buf, double split, double fee, string note)
        {
            return new PXFirm { Firm = co + " " + plan + " " + k + "K", Company = co, Plan = plan, SizeK = k, ProfitTarget = target,
                EvalFee = fee, DrawdownType = "EOD", MaxDrawdown = dd, DailyLossLimit = dll, MaxContracts = micros, PayoutCap = cap,
                WinDaysNeeded = days, WinDayMin = dayMin, ConsistencyPct = cons, PayoutMin = payMin, PayoutMaxPct = maxPct,
                BufferAbove = buf, SplitPct = split, Automation = auto, RulesVerified = note, FundedDrawdownType = "", FundedScaling = "", PayoutCaps = "" };
        }

        // Firm rules by company, plan and size. Only firms that connect to NinjaTrader. Each note starts with the date and
        // the kind of source: "firm site" = the firm's own pages, "third-party" = review sites. CONFIRM before buying.
        // Automation: Allowed = the firm lets you run your own bot; Manual only = your clicks only.
        // Left out: Topstep, Alpha Futures (not on NinjaTrader), E8 (bans semi-automated tools too), Earn2Trade (bans copiers, bot
        // policy unclear), Funded Futures Network (no exact published limits), Tradeify Growth (no longer sold).
        static List<PXFirm> DefaultFirms()
        {
            string ok = "Allowed", man = "Manual only";
            string fs = "2026-12-25 firm site; ";
            string lf = fs + "LucidFlex bought WITHOUT the daily loss limit and WITH the 50% consistency add-on, as the all-in plan needs (standard: DLL on, 40%: then set Daily loss limit 600 / 1200 / 1800 / 2700 and consistency 40, and run the optimizer); payout 5 winning days, 50% of all profit in the account; moves to a live account after 5 payouts; price is the sum of two third-party prices with a 30% code (2026-12-29), check at checkout";
            string lp = fs + "LucidPro bought WITHOUT the daily loss limit, as the all-in plan needs (with it: set Daily loss limit 600 / 1200 / 1800 / 2700 and run the optimizer); no eval consistency; payout after clearing buffer; price third-party with a 30% code (2026-12-29)";
            string ty = "; clicks are fine, a bot only if you use it at Tradeify alone; needs a trade every week";
            string tsf = fs + "Select Flex; eval 40% consistency, min 3 days; funded no DLL; a payout request locks the floor" + ty;
            string tgg = fs + "Growth Gauntlet; no eval consistency; soft DLL; funded 40% consistency; payout needs balance of initial + buffer; a payout request locks the floor; closes after 5 payouts" + ty;
            string mre = fs + "Rapid EOD; EOD drawdown in eval AND funded; eval 30% consistency, min 4 days; no Tier 1 news trading when funded; a trade every 7 days";
            string mr = fs + "Rapid; eval 50% consistency, none when funded; funded drawdown is intraday trailing; no Tier 1 news trading when funded; daily payouts; a trade every 7 days";
            string mp = fs + "Pro; eval 50% consistency; FUNDED LIMIT IS 3 / 6 / 9 MICROS (same number as minis); drawdown fixed after first payout; first payout 14 days after first funded trade; no Tier 1 news trading when funded";
            string mb = fs + "Builder; no eval consistency, 1 day; soft daily pause; funded 2+ trading days per cycle, best day <= 50%; closes after 5 payouts; a trade every 7 days";
            string nf = fs + "Flex; 40% consistency in challenge only; account closes after 5 payouts";
            string nr = fs + "Rapid Pro; no eval consistency; 40% when funded; payout every 3 days; account closes after 5 payouts; no buying many challenges to sacrifice some";
            string nd = fs + "Rapid Daily; no consistency rule; payout daily once balance clears buffer; account closes after 5 payouts";
            string fp = fs + "Pro; monthly subscription; eval best day <= 50%; hard DLL; half of each payout must be new profit; hedging ban counts accounts at other firms";
            string fg = fs + "Growth; monthly subscription; eval best day <= 40%; funded soft DLL $1,000 / $2,000 / $3,000 not enforced by U7; half of each payout must be new profit; hedging ban counts accounts at other firms";
            string ab = "bots and algorithms banned, every trade must be your own click; no buying discounted evals to cycle through; no eval consistency, no min days, 30 days to pass; price third-party, changes often; " +
                        "funded: 5 qualifying days, best day under 50%, closes after 6 payouts; on Tradovate the eval floor never stops trailing; max 20 funded";
            string ax = fs + "EOD; " + ab;
            string ai = "2026-12-25 firm site + third-party; Intraday; payout days and caps are third-party (page would not open); " + ab;
            string tt = fs + "bots banned, tools that help place or manage your own trades allowed; test 50% consistency, 3 days, monthly price; PRO has no consistency and no winning days; " +
                        "no open trade or order within 1 minute of FOMC, NFP and CPI; payout minimum $500 is U7's own choice";
            string td = fs + "no third-party bots, no hedging across accounts; at most 50 micros on any size; ";
            string tdf = td + "Fast Pass; eval 45% consistency, 3 days; moves to a live account at the 5th payout";
            string tdq = td + "Quick Pay Intraday; eval 30% consistency, 5 days; funded no consistency, no cap; split 50% below $4,000 profit, 80% above; live review at $10,000 profit";
            string bo = fs + "Orbit; no eval consistency, 30 days to pass; funded best day <= 40%, payout every 3 trading days, cap counts per 7 days; max 3 funded; price and bot rule third-party";
            string bx = "2026-12-25 firm site (eval) + third-party (payouts, bot rule, max 5 accounts); Momentum EOD; Rithmic only (NinjaTrader runs one Rithmic login at a time); no eval consistency; funded best day <= 35%";
            var all = new List<PXFirm>
            {
                F("Lucid", "Flex", 25, ok, 1250, 1000, 0, 20, 1000, 5, 100, 0, 500, 50, 0, 90, 73.80, lf),
                F("Lucid", "Flex", 50, ok, 3000, 2000, 0, 40, 2000, 5, 150, 0, 500, 50, 0, 90, 132.60, lf),
                F("Lucid", "Flex", 100, ok, 6000, 3000, 0, 60, 2500, 5, 200, 0, 500, 50, 0, 90, 221.34, lf),
                F("Lucid", "Flex", 150, ok, 9000, 4500, 0, 100, 3000, 5, 250, 0, 500, 50, 0, 90, 298.49, lf),
                F("Lucid", "Pro", 25, ok, 1250, 1000, 0, 20, 1000, 0, 0, 40, 500, 0, 1100, 90, 96.90, lp),
                F("Lucid", "Pro", 50, ok, 3000, 2000, 0, 40, 2000, 0, 0, 40, 500, 0, 2100, 90, 157.10, lp),
                F("Lucid", "Pro", 100, ok, 6000, 3000, 0, 60, 2500, 0, 0, 40, 500, 0, 3100, 90, 232.16, lp),
                F("Lucid", "Pro", 150, ok, 9000, 4500, 0, 100, 3000, 0, 0, 40, 500, 0, 4600, 90, 309.31, lp),
                F("Tradeify", "Select Flex", 25, man, 1500, 1000, 0, 10, 1250, 5, 100, 0, 250, 50, 0, 90, 109, tsf),
                F("Tradeify", "Select Flex", 50, man, 3000, 2000, 0, 40, 2500, 5, 150, 0, 250, 50, 0, 90, 174, tsf),
                F("Tradeify", "Select Flex", 100, man, 6000, 3000, 0, 80, 3500, 5, 200, 0, 250, 50, 0, 90, 265, tsf),
                F("Tradeify", "Select Flex", 150, man, 9000, 4500, 0, 120, 4500, 5, 250, 0, 250, 50, 0, 90, 369, tsf),
                F("Tradeify", "Growth Gauntlet", 25, man, 1500, 1000, 600, 10, 1000, 0, 0, 40, 250, 0, 1500, 90, 62, tgg),
                F("Tradeify", "Growth Gauntlet", 50, man, 3000, 2000, 1250, 40, 1500, 0, 0, 40, 500, 0, 3000, 90, 95, tgg),
                F("Tradeify", "Growth Gauntlet", 100, man, 6000, 3500, 2500, 80, 2000, 0, 0, 40, 1000, 0, 4500, 90, 170, tgg),
                F("Tradeify", "Growth Gauntlet", 150, man, 9000, 5000, 3750, 120, 2500, 0, 0, 40, 1500, 0, 6500, 90, 269, tgg),
                F("MFFU", "Rapid", 25, ok, 1500, 1000, 0, 30, 0, 0, 0, 0, 500, 0, 1100, 90, 87, mr),
                F("MFFU", "Rapid", 50, ok, 3000, 2000, 0, 40, 0, 0, 0, 0, 500, 0, 2100, 90, 125, mr),
                F("MFFU", "Rapid", 100, ok, 6000, 3000, 0, 80, 0, 0, 0, 0, 500, 0, 3100, 90, 214, mr),
                F("MFFU", "Rapid", 150, ok, 9000, 4500, 0, 100, 0, 0, 0, 0, 500, 0, 4600, 90, 278, mr),
                F("MFFU", "Rapid EOD", 25, ok, 1500, 1000, 0, 20, 0, 0, 0, 0, 500, 0, 1100, 90, 97, mre),
                F("MFFU", "Rapid EOD", 50, ok, 3000, 2000, 0, 30, 0, 0, 0, 0, 500, 0, 2100, 90, 165, mre),
                F("MFFU", "Pro", 50, ok, 3000, 2000, 0, 30, 0, 0, 0, 0, 1000, 0, 2100, 80, 159, mp),
                F("MFFU", "Pro", 100, ok, 6000, 3000, 0, 60, 0, 0, 0, 0, 1000, 0, 3100, 80, 241, mp),
                F("MFFU", "Pro", 150, ok, 9000, 4500, 0, 90, 0, 0, 0, 0, 1000, 0, 4600, 80, 0, mp),
                F("MFFU", "Builder", 25, ok, 1500, 1000, 600, 20, 1000, 2, 0, 50, 250, 0, 1100, 80, 63, mb),
                F("MFFU", "Builder", 50, ok, 3000, 2000, 1000, 40, 2000, 2, 0, 50, 500, 0, 2100, 80, 92, mb),
                F("MFFU", "Builder", 100, ok, 6000, 3000, 1750, 60, 3000, 2, 0, 50, 1000, 0, 3100, 80, 169, mb),
                F("MFFU", "Builder", 150, ok, 9000, 4500, 2500, 90, 3500, 2, 0, 50, 1500, 0, 4600, 80, 239, mb),
                F("FundedNext", "Flex", 50, ok, 2500, 1500, 0, 30, 1500, 5, 200, 0, 250, 50, 0, 95, 74.99, nf),
                F("FundedNext", "Flex", 100, ok, 5000, 2500, 0, 50, 2500, 5, 200, 0, 250, 50, 0, 95, 144.99, nf),
                F("FundedNext", "Flex", 150, ok, 8000, 4000, 0, 80, 4000, 5, 250, 0, 250, 50, 0, 95, 259.99, nf),
                F("FundedNext", "Rapid Pro", 25, ok, 1500, 1000, 0, 20, 600, 0, 0, 40, 250, 0, 0, 90, 64.99, nr),
                F("FundedNext", "Rapid Pro", 50, ok, 3000, 2000, 0, 40, 1000, 0, 0, 40, 250, 0, 0, 90, 149.99, nr),
                F("FundedNext", "Rapid Pro", 100, ok, 5000, 2500, 0, 60, 2000, 0, 0, 40, 250, 0, 0, 90, 249.99, nr),
                F("FundedNext", "Rapid Daily", 25, ok, 1500, 1000, 500, 20, 600, 0, 0, 0, 250, 0, 1100, 90, 64.99, nd),
                F("FundedNext", "Rapid Daily", 50, ok, 3000, 2000, 1000, 40, 1000, 0, 0, 0, 250, 0, 2100, 90, 149.99, nd),
                F("FundedNext", "Rapid Daily", 100, ok, 5000, 2500, 1250, 60, 2000, 0, 0, 0, 250, 0, 2600, 90, 249.99, nd),
                F("FTMO", "Pro", 50, ok, 3000, 3000, 1000, 50, 5000, 5, 200, 0, 20, 0, 0, 90, 139, fp),
                F("FTMO", "Pro", 100, ok, 6000, 4500, 1500, 100, 6000, 5, 300, 0, 20, 0, 0, 90, 199, fp),
                F("FTMO", "Pro", 150, ok, 9000, 6000, 2000, 150, 8000, 5, 500, 0, 20, 0, 0, 90, 269, fp),
                F("FTMO", "Growth", 50, ok, 3000, 2000, 0, 50, 2500, 4, 150, 0, 20, 50, 0, 90, 119, fg),
                F("FTMO", "Growth", 100, ok, 6000, 3000, 0, 100, 3000, 4, 300, 0, 20, 50, 0, 90, 169, fg),
                F("FTMO", "Growth", 150, ok, 9000, 4500, 0, 150, 4000, 4, 450, 0, 20, 50, 0, 90, 229, fg),
                F("Apex", "EOD", 25, man, 1500, 1000, 500, 40, 1000, 5, 100, 50, 500, 0, 1100, 100, 109, ax),
                F("Apex", "EOD", 50, man, 3000, 2000, 1000, 60, 1500, 5, 250, 50, 500, 0, 2100, 100, 119, ax),
                F("Apex", "EOD", 100, man, 6000, 3000, 1500, 80, 2000, 5, 300, 50, 500, 0, 3100, 100, 149, ax),
                F("Apex", "EOD", 150, man, 9000, 4000, 2000, 120, 2500, 5, 350, 50, 500, 0, 4100, 100, 279, ax),
                F("Apex", "Intraday", 25, man, 1500, 1000, 0, 40, 1000, 5, 100, 50, 500, 0, 1100, 100, 69, ai),
                F("Apex", "Intraday", 50, man, 3000, 2000, 0, 60, 1500, 5, 200, 50, 500, 0, 2100, 100, 89, ai),
                F("Apex", "Intraday", 100, man, 6000, 3000, 0, 80, 2000, 5, 250, 50, 500, 0, 3100, 100, 129, ai),
                F("Apex", "Intraday", 150, man, 9000, 4000, 0, 120, 2500, 5, 300, 50, 500, 0, 4100, 100, 189, ai),
                F("TPT", "Intraday", 25, man, 1500, 1000, 0, 30, 0, 0, 0, 0, 500, 0, 1000, 80, 110, tt),
                F("TPT", "Intraday", 50, man, 3000, 2000, 0, 60, 0, 0, 0, 0, 500, 0, 2000, 80, 150, tt),
                F("TPT", "Intraday", 150, man, 9000, 4500, 0, 120, 0, 0, 0, 0, 500, 0, 4500, 80, 360, tt),
                F("TPT", "Classic", 25, man, 1500, 1000, 0, 30, 0, 0, 0, 0, 500, 0, 1000, 80, 150, tt),
                F("TPT", "Classic", 50, man, 3000, 2000, 0, 60, 0, 0, 0, 0, 500, 0, 2000, 80, 170, tt),
                F("TPT", "Classic", 150, man, 9000, 4500, 0, 120, 0, 0, 0, 0, 500, 0, 4500, 80, 465, tt),
                F("TPT", "EOD", 25, man, 1500, 1000, 500, 30, 0, 0, 0, 0, 500, 0, 1000, 80, 160, tt),
                F("TPT", "EOD", 50, man, 3000, 2000, 1000, 60, 0, 0, 0, 0, 500, 0, 2000, 80, 209, tt),
                F("TPT", "EOD", 150, man, 9000, 4500, 2500, 120, 0, 0, 0, 0, 500, 0, 4500, 80, 499, tt),
                F("TradeDay", "Fast Pass", 25, man, 1500, 1000, 0, 20, 750, 5, 100, 45, 250, 50, 0, 80, 69, tdf),
                F("TradeDay", "Fast Pass", 50, man, 3000, 2000, 0, 50, 1500, 5, 150, 45, 250, 50, 0, 80, 99, tdf),
                F("TradeDay", "Fast Pass", 100, man, 6000, 3000, 0, 50, 1875, 5, 200, 45, 250, 50, 0, 80, 199, tdf),
                F("TradeDay", "Fast Pass", 150, man, 9000, 4500, 0, 50, 2250, 5, 250, 45, 250, 50, 0, 80, 290, tdf),
                F("TradeDay", "Quick Pay", 25, man, 1500, 1000, 0, 20, 0, 0, 0, 0, 250, 0, 0, 50, 39, tdq),
                F("TradeDay", "Quick Pay", 50, man, 3000, 2000, 0, 50, 0, 0, 0, 0, 250, 0, 0, 50, 49, tdq),
                F("TradeDay", "Quick Pay", 100, man, 6000, 3000, 0, 50, 0, 0, 0, 0, 250, 0, 0, 50, 99, tdq),
                F("TradeDay", "Quick Pay", 150, man, 9000, 4500, 0, 50, 0, 0, 0, 0, 250, 0, 0, 50, 159, tdq),
                F("BluSky", "Orbit", 50, ok, 3000, 2000, 0, 50, 2000, 0, 0, 40, 250, 0, 2000, 90, 199, bo),
                F("BluSky", "Orbit", 100, ok, 6000, 3000, 0, 100, 2500, 0, 0, 40, 250, 0, 3000, 90, 299, bo),
                F("BluSky", "Orbit", 150, ok, 9000, 4500, 0, 150, 3000, 0, 0, 40, 250, 0, 4500, 90, 419, bo),
                F("Bulenox", "Momentum", 25, ok, 1500, 1000, 600, 20, 1000, 5, 100, 35, 500, 0, 1000, 90, 94, bx),
                F("Bulenox", "Momentum", 100, ok, 6000, 3000, 2500, 80, 2000, 5, 200, 35, 1000, 0, 3500, 90, 248, bx)
            };
            foreach (PXFirm x in all) { SetEvalRules(x); SetEngineRules(x); SetPayoutLadder(x); }
            return all;
        }

        // Eval consistency and minimum days by plan.
        static void SetEvalRules(PXFirm x)
        {
            double c = 0; int d = 0;
            switch ((x.Company + " " + x.Plan).Trim())
            {
                case "Lucid Flex": c = 50; break;
                case "MFFU Rapid EOD": c = 30; d = 4; break;
                case "Tradeify Select Flex": c = 40; d = 3; break;
                case "MFFU Rapid": c = 50; d = 2; break;
                case "MFFU Pro": c = 50; d = 2; break;
                case "MFFU Builder": d = 1; break;
                case "FundedNext Flex": c = 40; break;
                case "FTMO Pro": c = 50; break;
                case "FTMO Growth": c = 40; break;
                case "TPT Intraday": case "TPT Classic": case "TPT EOD": c = 50; d = 3; break;
                case "TradeDay Fast Pass": c = 45; d = 3; break;
                case "TradeDay Quick Pay": c = 30; d = 5; break;
            }
            x.EvalConsistencyPct = c; x.EvalMinDays = d;
        }

        // Drawdown type, floor lock level, floor after payout and funded contract scaling.
        static void SetEngineRules(PXFirm x)
        {
            string co = x.Company, k = (co + " " + x.Plan).Trim();
            x.LockAbove = co == "FTMO" || co == "TPT" || co == "TradeDay" || co == "BluSky" ? 0 : 100;
            // Apex (Rithmic) stops the eval floor at the target; BluSky does not say, so the target is the careful assumption (a higher floor)
            if (co == "Apex" || co == "BluSky") x.EvalLockAbove = x.ProfitTarget;
            x.PayoutPctOfTotal = k == "Lucid Flex" || k == "Tradeify Select Flex" || k == "TradeDay Fast Pass";   // the others say per cycle, or do not say
            x.PayoutLocksFloor = k == "Lucid Flex" || k == "FundedNext Flex" || k == "MFFU Pro" || k == "MFFU Builder" || k == "TradeDay Fast Pass" || co == "Tradeify";
            if (k == "Apex Intraday" || k == "TPT Intraday" || k == "TradeDay Quick Pay") x.DrawdownType = "Trailing";
            x.FundedDrawdownType = k == "MFFU Rapid" || k == "TPT Classic" ? "Trailing" : "";
            string sc = "";
            switch (k + " " + x.SizeK)
            {
                case "Lucid Flex 25": sc = "10;1000:20"; break;
                case "Lucid Flex 50": sc = "20;1000:30;2000:40"; break;
                case "Lucid Flex 100": sc = "30;1000:40;2000:50;3000:60"; break;
                case "Lucid Flex 150": sc = "40;1000:50;2000:60;3000:80;4500:100"; break;
                case "Tradeify Select Flex 25": sc = "10;1500:20"; break;
                case "Tradeify Select Flex 50": sc = "20;1500:30;2000:40"; break;
                case "Tradeify Select Flex 100": sc = "30;1500:40;2000:50;3000:80"; break;
                case "Tradeify Select Flex 150": sc = "30;1500:40;2000:50;3000:80;4500:120"; break;
                // funded MFFU Pro counts a micro like a mini: 3 micros on a 50K, not 30
                case "MFFU Pro 50": sc = "3"; break;
                case "MFFU Pro 100": sc = "6"; break;
                case "MFFU Pro 150": sc = "9"; break;
                case "FTMO Pro 50": case "FTMO Growth 50": sc = "20;1000:30;2000:50"; break;
                case "FTMO Pro 100": case "FTMO Growth 100": sc = "40;1000:50;2000:80;3000:100"; break;
                case "FTMO Pro 150": case "FTMO Growth 150": sc = "60;1000:80;2000:100;3000:120;4500:150"; break;
                case "Apex EOD 25": case "Apex Intraday 25": sc = "10;1000:20"; break;
                case "Apex EOD 50": case "Apex Intraday 50": sc = "20;1500:30;3000:40"; break;
                case "Apex EOD 100": case "Apex Intraday 100": sc = "30;2000:40;3000:50;5000:60"; break;
                case "Apex EOD 150": case "Apex Intraday 150": sc = "40;2000:50;3000:70;5000:100"; break;
                // Fast Pass: 1 / 2 / 3 / 4 minis to start, one more for every $2,000 of profit, 50 micros at most
                case "TradeDay Fast Pass 25": sc = "10;2000:20"; break;
                case "TradeDay Fast Pass 50": sc = "20;2000:30;4000:40;6000:50"; break;
                case "TradeDay Fast Pass 100": sc = "30;2000:40;4000:50"; break;
                case "TradeDay Fast Pass 150": sc = "40;2000:50"; break;
                case "BluSky Orbit 50": sc = "20"; break;
                case "BluSky Orbit 100": sc = "30"; break;
                case "BluSky Orbit 150": sc = "50"; break;
            }
            x.FundedScaling = sc;
        }

        // Payout caps that change with the payout number, how many payouts an account can have, minimum profit per cycle, activation fee.
        static void SetPayoutLadder(PXFirm x)
        {
            string k = (x.Company + " " + x.Plan).Trim(), ks = k + " " + x.SizeK;
            switch (ks)
            {
                case "Lucid Pro 25": x.PayoutCaps = "1000;1500"; x.MinCycleProfit = 250; break;
                case "Lucid Pro 50": x.PayoutCaps = "2000;2500"; x.MinCycleProfit = 500; break;
                case "Lucid Pro 100": x.PayoutCaps = "2500;3000"; x.MinCycleProfit = 750; break;
                case "Lucid Pro 150": x.PayoutCaps = "3000;3500"; x.MinCycleProfit = 1000; break;
                case "FundedNext Rapid Pro 25": case "FundedNext Rapid Daily 25": x.PayoutCaps = "600;600;600;850"; break;
                case "FundedNext Rapid Pro 50": case "FundedNext Rapid Daily 50": x.PayoutCaps = "1000;1000;1000;1250"; break;
                case "FundedNext Rapid Pro 100": case "FundedNext Rapid Daily 100": x.PayoutCaps = "2000;2000;2000;2500"; break;
                case "Apex EOD 50": x.PayoutCaps = "1500;1500;2000;2500;2500;3000"; break;
                case "Apex EOD 100": x.PayoutCaps = "2000;2500;2500;3000;4000;4000"; break;
                case "Apex EOD 150": x.PayoutCaps = "2500;3000;3000;3000;4000;5000"; break;
                case "Apex Intraday 50": x.PayoutCaps = "1500;2000;2500;2500;3000;3000"; break;
                case "Apex Intraday 100": x.PayoutCaps = "2000;2500;3000;3000;4000;4000"; break;
                case "Apex Intraday 150": x.PayoutCaps = "2500;3000;3000;4000;4000;5000"; break;
                case "Bulenox Momentum 100": x.PayoutCaps = "2000;2500;3000;4000"; break;
            }
            if (k.StartsWith("FundedNext Rapid")) x.MinCycleProfit = 500;
            x.MaxPayouts = x.Company == "Apex" ? 6 : x.Company == "FundedNext" || k == "MFFU Builder" || k == "Lucid Flex" || k == "Tradeify Growth Gauntlet" || k == "TradeDay Fast Pass" ? 5 : 0;
            if (x.Company == "TPT") x.ActivationFee = 130;
        }

        // Built-in rows of older versions that v15 leaves out.
        static readonly string[] DroppedFirms =
        {
            "E8 Signature 50K", "E8 Signature 150K", "FFF Prime 150K", "TradeDay EOD 150K", "Topstep Combine 50K", "Topstep Combine 150K",
            "TPT Standard 50K", "TPT Standard 150K", "Alpha Standard 50K", "Alpha Standard 150K", "Earn2Trade Gauntlet 150K",
            "Tradeify Growth 25K", "Tradeify Growth 50K", "Tradeify Growth 100K", "Tradeify Growth 150K"
        };

        // Profit target used for an eval: the account's own value, else the firm's, else 6% of size.
        public static double BaseTarget(PXAccount a, PXFirm f)
        {
            if (a.ProfitTarget > 0) return a.ProfitTarget;
            if (f != null && f.ProfitTarget > 0) return f.ProfitTarget;
            return a.SizeK * 60.0;
        }

        // Set by the engine: total eval profit needed so the best day is within the consistency rule (best day / pct).
        public static readonly Dictionary<string, double> ConsistencyTarget = new Dictionary<string, double>();

        // Profit target actually needed: the base target, raised if one big day means the consistency rule needs more.
        public static double TargetFor(PXAccount a, PXFirm f)
        {
            double t = BaseTarget(a, f), c;
            lock (ConsistencyTarget) { if (ConsistencyTarget.TryGetValue(a.Account ?? "", out c) && c > t) t = c; }
            return t;
        }

        public static void SaveAll()
        {
            lock (Gate)
            {
                PXCsv.Save("Firms.csv", Firms);
                PXCsv.Save("Accounts.csv", Accounts);
                PXCsv.Save("RiskRules.csv", Rules);
                PXCsv.Save("Goals.csv", Goals);
                PXCsv.Save("Settings.csv", Settings);
                PXCsv.Save("Ledger.csv", Ledger);
                PXBooks.SaveUser();
                PXCsv.Save("Todo.csv", Todos);
            }
        }

        // Group and one-line description for every setting (shown on the Settings tab).
        const string Five = "2 Strategy: 5 a day";
        static readonly Dictionary<string, string[]> Meta = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Instrument", new[] { "1 Market", "Contract to trade, e.g. MNQ 03-27. Change it at each roll (the status light warns you)." } },
            { "SignalRule", new[] { Five, "FiveADay = U7 watches the 5-a-day strategy and tells you when to press. Off = no signals, you decide when to click. Also on the Dashboard." } },
            { "EntryHours", new[] { Five, "New York time of the first and the last check for an entry. Tested: 09:35-13:00. 13:00 is still a check." } },
            { "CheckEveryMin", new[] { Five, "Minutes between two checks. Tested: 5." } },
            { "LastWeekRule", new[] { Five, "true = first choice: above last week's high buy, below last week's low sell (last week's 9:30-16:00 range)." } },
            { "LastHourRule", new[] { Five, "true = second choice, inside last week's range: follow the last hour if it moved cleanly (from 10:30 on)." } },
            { "CleanMovePct", new[] { Five, "How clean the last hour must be: its net move as a share of the distance travelled, on 5-minute closes. Tested: 0.4 (more than 40%)." } },
            { "CleanMoveMin", new[] { Five, "Length of that last hour in minutes, a multiple of 5. Tested: 60." } },
            { "OpenSideRule", new[] { Five, "true = backup when the two above have no side: above today's 9:30 open buy, below it sell. About half of all trades come from it. false = fewer than 5 trades on many days." } },
            { "StopRangePct", new[] { Five, "Stop to aim for, as a share of the average 9:30-16:00 range of the last days. Tested: 0.15. U7 picks the contracts for it, then moves the stop out so that a full loss still ends the account. 0 = use the Stop column on Risk & RR." } },
            { "StopRangeDays", new[] { Five, "Full trading days in that average, 2 to 20. Tested: 14." } },
            { "CatchUpTimes", new[] { Five, "The schedule, New York time: by the first time trade 1 must have started, by the second time trade 2, and so on. Behind it, U7 tells you to open the next trade next to the open one, on the same side. Blank = never two at once." } },
            { "MaxOpenTrades", new[] { Five, "Most trades open at the same time through catching up. Tested: 5. StopAfterBlown counts open trades too, so with 3 there are never more than 3 open." } },
            { "StopAfterBlown", new[] { Five, "Stop for the day after this many blown accounts. Trades still open count as if they will lose, so the number can never be passed. Holds for your own clicks too. 0 = no limit." } },
            { "SignalValidSec", new[] { "2 Trading", "How long a signal waits for your click before it counts as missed." } },
            { "SignalSound", new[] { "2 Trading", "true = a rising sound for BUY, a falling one for SELL." } },
            { "SignalPopup", new[] { "2 Trading", "true = a small window on top of your other windows with the button in it. The U7 window must be open (it may be minimised)." } },
            { "FlattenTime", new[] { "2 Trading", "Trades still open are closed at this time, New York HHmmss. BUY and SELL are off from then until 18:00." } },
            { "ManualClickGapSec", new[] { "2 Trading", "A second click within this many seconds is ignored, so a double-click cannot place two trades." } },
            { "EvalConsistencyGuard", new[] { "4 Safety", "Evals with a consistency rule: no new entries for the day once today's profit nears the biggest day the rule allows." } },
            { "EvalDayCapPct", new[] { "4 Safety", "How close to that biggest allowed day to stop (0.9 = 90%)." } },
            { "CostPerMicro", new[] { "3 Risk stages", "First guess of commission and slippage of one MNQ for a whole trade, in dollars. Once U7 has seen what an account is really charged, it uses that for the targets." } },
            { "MaxStopPts", new[] { "3 Risk stages", "Widest stop in points. When the firm allows few contracts, U7 widens the stop to use the whole risk, up to this." } },
            { "MaxTargetPts", new[] { "3 Risk stages", "Farthest target in points. A bigger dollar target then takes more than one win." } },
            { "MaxTotalContracts", new[] { "4 Safety", "Cap on open contracts across all accounts (0 = off)." } },
            { "HedgeGuard", new[] { "4 Safety", "Firm = skip an entry that is opposite to a position or working entry in the same product group on another account at the same company. All = at any firm. Off = no check." } },
            { "HedgeCrossFirm", new[] { "4 Safety", "With HedgeGuard=Firm: companies whose rules also ban hedging against your accounts at other firms, ; separated (Lucid and FTMO do)." } },
            { "DailyLossGuardPct", new[] { "4 Safety", "Stop an account for the day at this share of the firm's daily loss limit. A trade risks 5% less than this, so its own stop is hit first." } },
            { "MarketClosures", new[] { "5 Monitoring", "Holiday closures / early closes, New York time, format yyyy-MM-dd HH:mm>yyyy-MM-dd HH:mm; separated by ;. Trades are closed 5 min before an early close; the status light knows the market is shut." } },
            { "HeartbeatMinutes", new[] { "4 Safety", "Status turns red if no new bar arrives for this long while the market is open." } },
            { "ExpectedWinRate", new[] { "5 Monitoring", "Win rate the edge-decay alarm expects. auto = worked out from each trade's RR so the expected result is ExpectedEdgeR; or a fixed number such as 0.31." } },
            { "ExpectedEdgeR", new[] { "5 Monitoring", "Expected average result per trade in R after costs, used when ExpectedWinRate is auto. 0 = coin flip, 0.10 = you make 10% of your risk per trade on average." } },
            { "DecayWindow", new[] { "5 Monitoring", "Number of recent trades the edge-decay alarm looks at." } },
            { "DecayZ", new[] { "5 Monitoring", "Pause when live results are this many standard errors below expected." } },
            { "AutoPause", new[] { "5 Monitoring", "true = the edge-decay alarm pauses new entries." } },
            { "CircuitBreakerLoss", new[] { "5 Monitoring", "Pause if ledger net over CircuitBreakerDays is below minus this (0 = off)." } },
            { "CircuitBreakerDays", new[] { "5 Monitoring", "Days the circuit breaker looks back." } },
            { "LedgerWatch", new[] { "5 Monitoring", "true = U7 suggests ledger entries when an account appears, passes or pays out, and for monthly costs. Nothing counts until you confirm it on the Ledger tab. Sim accounts are left out." } },
            { "BankrollStart", new[] { "5 Monitoring", "Money you set aside for this at the start. Also on the Results tab: bankroll now = this + payouts - all costs in the ledger." } },
            { "OptEvalDays", new[] { "3 Risk stages", "Optimizer: trading days one eval may take before it counts as failed." } },
            { "OptFundedDays", new[] { "3 Risk stages", "Optimizer: trading days a funded account is followed." } }
        };
        // The strategy's settings in the order of the list above, the others by name.
        public static int SettingOrder(string key)
        {
            return SettingMeta(key, 0) == Five ? Array.FindIndex(DefaultSettings, x => x[0] == key) : 0;
        }
        public static string SettingMeta(string key, int i)
        {
            string[] m;
            if (key != null && Meta.TryGetValue(key, out m)) return m[i];
            return i == 0 ? "9 Internal" : "";
        }

        // Moves the whole U7 data folder to a dated backup folder, then starts fresh.
        // everything = false keeps your setup (accounts, firms, risk rules, goals, settings) and clears history only.
        public static string ResetData(bool everything)
        {
            lock (Gate)
            {
                string dir = Dir;
                string backup = dir + "-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
                int bn = 2; string b0 = backup; while (Directory.Exists(backup)) backup = b0 + "-" + (bn++);
                if (Directory.Exists(dir)) Directory.Move(dir, backup);
                Directory.CreateDirectory(dir);
                if (!everything)
                {
                    foreach (string f in new[] { "Accounts.csv", "Firms.csv", "RiskRules.csv", "Goals.csv", "Settings.csv", "MonthlyCosts.csv", "Bankroll.csv" })
                    {
                        string src = Path.Combine(backup, f);
                        if (File.Exists(src)) File.Copy(src, Path.Combine(dir, f));
                    }
                }
                Firms = new List<PXFirm>(); Accounts = new List<PXAccount>(); Rules = new List<PXRiskRule>();
                Goals = new List<PXGoal>(); Settings = new List<PXSetting>(); Ledger = new List<PXLedger>();
                Trades = new List<PXTrade>(); Todos = new List<PXTodo>();
                loaded = false;
                LoadOnce();
                SaveAll();
                TodoVersion++;
                return backup;
            }
        }

        public static string S(string key, string def)
        {
            lock (Gate) { PXSetting s = Settings.FirstOrDefault(x => x.Key == key); return s == null ? def : s.Value; }
        }
        public static double D(string key, double def)
        {
            double v; return double.TryParse(S(key, ""), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : def;
        }
        public static int I(string key, int def) { return (int)Math.Round(D(key, def)); }
        public static bool B(string key, bool def)
        {
            string s = S(key, def ? "true" : "false");
            return s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1";
        }

        public static PXFirm FindFirm(string name)
        {
            lock (Gate) { return Firms.FirstOrDefault(f => string.Equals(f.Firm, name, StringComparison.OrdinalIgnoreCase)); }
        }

        // Plain-text item. The action type and priority are guessed from the text.
        public static void AddTodo(string msg)
        {
            string u = msg.ToUpperInvariant();
            int pri = 2; string act = "INFO";
            if (u.StartsWith("SETUP") || u.StartsWith("FIRST SIM RUN")) { pri = 3; act = "SETUP"; }
            else if (u.Contains("ALARM") || u.Contains("CIRCUIT")) { pri = 1; act = "CHECK STRATEGY"; }
            else if (u.StartsWith("KILL")) { pri = 1; act = "CHECK ACCOUNT"; }
            AddAction(pri, act, "", "", msg);
        }

        // Account action item. Skips it if the same action for the same account is already open.
        public static void AddAction(int pri, string action, string account, string firm, string detail)
        {
            lock (Gate)
            {
                if (!string.IsNullOrEmpty(account) && Todos.Any(t => !t.Done && t.Action == action && t.Account == account)) return;
                if (string.IsNullOrEmpty(firm) && !string.IsNullOrEmpty(account))
                {
                    PXAccount a = Accounts.FirstOrDefault(x => string.Equals(x.Account, account, StringComparison.OrdinalIgnoreCase));
                    if (a != null) firm = a.Firm;
                }
                Todos.Add(new PXTodo
                {
                    Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm"), Priority = pri, Action = action, Account = account ?? "",
                    Firm = firm ?? "", Detail = detail, Message = (account ?? "") + " " + detail, Done = false
                });
                TodoVersion++;
                PXCsv.Save("Todo.csv", Todos);
            }
        }

        public static void AddTrade(PXTrade t)
        {
            lock (Gate) { Trades.Add(t); PXCsv.Save("Trades.csv", Trades); }
        }

        public static void Log(string account, string msg)
        {
            try
            {
                lock (Gate)
                {
                    string path = Path.Combine(Dir, "logs", account + ".log");
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | " + msg + Environment.NewLine);
                }
            }
            catch { }
        }

        // One line per signal: what became of it and how fast you were.
        public static void LogSignal(PXAlert a, string result, string account, double priceNow)
        {
            try
            {
                lock (Gate)
                {
                    string path = Path.Combine(Dir, "Signals.csv");
                    if (!File.Exists(path)) File.WriteAllText(path, "Time,Rule,Note,Side,Price,Result,Seconds,PriceThen,Account" + Environment.NewLine);
                    var x = new[] { a.At.ToString("yyyy-MM-dd HH:mm:ss"), a.Rule, a.Note, a.Side, a.Price.ToString(CultureInfo.InvariantCulture), result,
                        (DateTime.Now - a.At).TotalSeconds.ToString("F0", CultureInfo.InvariantCulture), priceNow.ToString(CultureInfo.InvariantCulture), account };
                    File.AppendAllText(path, string.Join(",", x.Select(v => (v ?? "").Replace(',', ';')).ToArray()) + Environment.NewLine);
                }
            }
            catch { }
        }
    }
    #endregion

    #region Stats (edge decay, circuit breaker, firm exposure)
    // "Eval passed" and "Payout taken": fill in the account rows and the ledger. The error text is empty when it worked.
    public static class PXPhase
    {
        static string Today { get { return DateTime.Now.ToString("yyyy-MM-dd"); } }

        // The funded account often has a new name in NinjaTrader: then it gets its own row and the eval's row is switched off.
        public static string Passed(IList<PXAccount> rows, IList<PXLedger> ledger, PXAccount a, string name, double start, double fee)
        {
            name = (name ?? "").Trim();
            if (a == null || "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase)) return "Pick an account in the Eval phase.";
            if (name.Length == 0) return "Pick the funded account's name.";
            if (start <= 0) return "Enter the funded account's balance.";
            if (fee < 0) return "The fee cannot be below 0.";
            PXAccount to = a;
            if (!name.Equals(a.Account, StringComparison.OrdinalIgnoreCase))
            {
                to = rows.FirstOrDefault(x => name.Equals(x.Account, StringComparison.OrdinalIgnoreCase));
                if (to != null && to.Enabled) return name + " is already in use as another account. Pick the new funded account.";
                if (to == null) { to = new PXAccount { Account = name }; rows.Insert(rows.IndexOf(a) + 1, to); }
                to.Firm = a.Firm; to.SizeK = a.SizeK; to.InitialBalance = a.InitialBalance; to.Priority = a.Priority; to.MaxTradesPerDay = a.MaxTradesPerDay;
                a.Enabled = false;
            }
            to.State = "Funded"; to.StartBalance = start; to.CycleStart = Today; to.PayoutsTaken = 0; to.ProfitTarget = 0; to.PayoutThreshold = 0; to.ForceStage = ""; to.Enabled = true;
            if (fee > 0) ledger.Insert(0, new PXLedger { Date = Today, Type = "Activation fee", Firm = a.Firm, Account = name, SizeK = a.SizeK, Amount = Math.Round(fee, 2), Source = "button" });
            PXBooks.OnPassed(a.Account, name, to, start);
            return "";
        }

        // received = your share; balance = what the account holds after the payout.
        public static string Paid(IList<PXLedger> ledger, PXAccount a, PXFirm f, double received, double balance)
        {
            if (a == null || !"Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase)) return "Pick an account in the Funded phase.";
            if (received <= 0) return "Enter what you received.";
            if (balance <= 0) return "Enter the balance after the payout.";
            a.PayoutsTaken++; a.StartBalance = balance; a.CycleStart = Today;
            a.Enabled = f == null || f.MaxPayouts <= 0 || a.PayoutsTaken < f.MaxPayouts;   // the last payout closes the account
            ledger.Insert(0, new PXLedger { Date = Today, Type = "Payout", Firm = a.Firm, Account = a.Account, SizeK = a.SizeK, Amount = Math.Round(received, 2), Note = "payout " + a.PayoutsTaken, Source = "button" });
            PXBooks.OnPaid(a, balance);
            return "";
        }

        // Ticks off the to-do this step belongs to. A step taken before U7 asked for it is noted too, because Goals counts passes there.
        public static void TickOff(string action, string account, string firm)
        {
            lock (PXStore.Gate)
            {
                if (action == "ACTIVATE FUNDED" && !PXStore.Todos.Any(t => t.Action == action && t.Account == account)) PXStore.AddAction(1, action, account, firm, "Entered by you.");
                foreach (PXTodo t in PXStore.Todos) if (!t.Done && t.Action == action && t.Account == account) t.Done = true;
                PXStore.TodoVersion++;
                PXCsv.Save("Todo.csv", PXStore.Todos);
            }
        }
    }

    public static class PXStats
    {
        // z-score of live mean R versus expected mean R, over your clicks only (never old Practice / Test trades or adopted positions). Negative = live edge worse than expected.
        public static void Decay(out int n, out double z)
        {
            List<PXTrade> tr;
            int window = PXStore.I("DecayWindow", 100);
            lock (PXStore.Gate) { tr = PXStore.Trades.Where(t => t.Strategy == "Manual").ToList(); }
            tr = tr.Skip(Math.Max(0, tr.Count - window)).ToList();
            n = tr.Count; z = 0;
            if (n < 30) return;
            double meanDiff = tr.Average(t => t.R - t.ExpR);
            double meanR = tr.Average(t => t.R);
            double var = tr.Sum(t => (t.R - meanR) * (t.R - meanR)) / (n - 1);
            double sd = Math.Sqrt(var);
            if (sd <= 0) return;
            z = meanDiff / (sd / Math.Sqrt(n));
        }

        // One line on your own trades: how many, win rate, average result in R, profit factor, total.
        public static string ManualLine()
        {
            List<PXTrade> tr;
            lock (PXStore.Gate) { tr = PXStore.Trades.Where(t => t.Strategy == "Manual").ToList(); }
            if (tr.Count == 0) return "Your trades: none yet";
            double won = tr.Where(t => t.Pnl > 0).Sum(t => t.Pnl), lost = -tr.Where(t => t.Pnl < 0).Sum(t => t.Pnl), avg = tr.Average(t => t.R);
            return "Your trades: " + tr.Count + ", " + (100.0 * tr.Count(t => t.Pnl > 0) / tr.Count).ToString("F0") + "% won, average " + (avg >= 0 ? "+" : "") + avg.ToString("F2") + "R" +
                (lost > 0 ? ", profit factor " + (won / lost).ToString("F2") : "") + ", total " + (won - lost >= 0 ? "+$" : "-$") + Math.Abs(won - lost).ToString("N0");
        }

        public static double LedgerNet(int days)
        {
            double net = 0; DateTime cut = DateTime.Now.Date.AddDays(-days);
            lock (PXStore.Gate)
            {
                foreach (PXLedger l in PXStore.Ledger)
                {
                    DateTime d;
                    if (!DateTime.TryParse(l.Date, out d) || d < cut) continue;
                    net += l.PayoutAmount - l.FeeAmount;
                }
            }
            return net;
        }

        public static List<PXFirmStat> PerFirm()
        {
            var res = new Dictionary<string, PXFirmStat>(StringComparer.OrdinalIgnoreCase);
            lock (PXStore.Gate)
            {
                foreach (PXFirm f in PXStore.Firms) res[f.Firm] = new PXFirmStat { Firm = f.Firm };
                foreach (PXLedger l in PXStore.Ledger)
                {
                    PXFirmStat s;
                    if (!res.TryGetValue(l.Firm ?? "", out s)) { s = new PXFirmStat { Firm = l.Firm }; res[l.Firm ?? ""] = s; }
                    s.Payouts += l.PayoutAmount; s.Fees += l.FeeAmount;
                }
                foreach (var g in PXStore.Trades.GroupBy(t => t.Firm ?? ""))
                {
                    PXFirmStat s;
                    if (!res.TryGetValue(g.Key, out s)) { s = new PXFirmStat { Firm = g.Key }; res[g.Key] = s; }
                    s.Trades = g.Count();
                    s.WinRate = (100.0 * g.Count(t => t.Pnl > 0) / g.Count()).ToString("F0") + "%";
                }
            }
            foreach (PXFirmStat s in res.Values) s.Net = s.Payouts - s.Fees;
            return res.Values.OrderBy(s => s.Firm).ToList();
        }
    }
    #endregion

    #region Trade history
    // One closed trade as the Trade history tab shows it. Read from Trades.csv; writes nothing.
    public class PXPast
    {
        public DateTime When { get; private set; }      // closing time, this PC's clock
        public string Account { get; private set; }
        public string Firm { get; private set; }
        public string Stage { get; private set; }
        public string Side { get; private set; }
        public int Qty { get; private set; }
        public double Entry { get; private set; }
        public double? Exit { get; private set; }       // worked out from the result; empty when the commission is not known
        public double? StopPts { get; private set; }
        public double? TgtPts { get; private set; }
        public double? Risk { get; private set; }
        public double? Fees { get; private set; }
        public double Pnl { get; private set; }
        public double? R { get; private set; }
        public string Ended { get; private set; }       // Target | Stop | Closed early
        public string From { get; private set; }
        public bool Sim { get; private set; }

        public PXPast(PXTrade t)
        {
            DateTime d; When = DateTime.TryParse(t.Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
            Account = t.Account ?? ""; Firm = t.Firm ?? ""; Stage = string.IsNullOrEmpty(t.Stage) ? t.State ?? "" : t.Stage; Side = t.Side ?? ""; Qty = t.Qty; Entry = t.Entry; Pnl = t.Pnl;
            StopPts = Some(t.StopPts); TgtPts = Some(t.TgtPts); Risk = Some(t.RiskUsd); R = t.RiskUsd > 0 ? (double?)t.R : null;
            Sim = PXBooks.IsSim(Account); Ended = "";
            From = t.Strategy == "Manual" ? "Your click" : t.Strategy == "adopted" ? "Taken over (e.g. restart)" : t.Strategy == "Test" ? "Test trade" : "Older version";
            if (t.Cost >= 0) Fees = Math.Round(t.Cost * Qty, 2);
            if (Qty <= 0 || Entry <= 0) return;
            // dollars per point: 20 on NQ, 2 on MNQ
            double pv = t.RiskUsd > 0 && t.StopPts > 0 && t.RiskUsd / (Qty * t.StopPts) > 10 ? 20 : 2;
            double pts = (Pnl + (Fees ?? 0)) / (Qty * pv), near = Fees.HasValue ? 0.5 : 3;
            if (Fees.HasValue) Exit = Math.Round(Entry + (Side == "Short" ? -pts : pts), 2);
            if (t.TgtPts > 0 && pts >= t.TgtPts - near) Ended = "Target";
            else if (t.StopPts > 0 && pts <= near - t.StopPts) Ended = "Stop";
            else if (t.TgtPts > 0 && t.StopPts > 0) Ended = "Closed early";
        }
        static double? Some(double v) { return v > 0 ? (double?)Math.Round(v, 2) : null; }

        public static List<PXPast> All() { lock (PXStore.Gate) return PXStore.Trades.Select(t => new PXPast(t)).OrderByDescending(x => x.When).ToList(); }

        // The choices of the two filters. who: one of Groups or an account name.
        public static readonly string[] Spans = { "All days", "Today", "This week", "This month", "Last month" }, Groups = { "All accounts", "Real accounts", "Sim accounts" };
        public bool Fits(int span, string who, DateTime today)
        {
            DateTime week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), month = new DateTime(today.Year, today.Month, 1);   // weeks start on Monday
            if (span == 1 && When.Date != today || span == 2 && When < week || span == 3 && When < month || span == 4 && (When < month.AddMonths(-1) || When >= month)) return false;
            return string.IsNullOrEmpty(who) || who == Groups[0] || (who == Groups[1] ? !Sim : who == Groups[2] ? Sim : who.Equals(Account, StringComparison.OrdinalIgnoreCase));
        }
    }
    #endregion

    #region Automatic ledger
    // Watches the balances NinjaTrader shows for your real accounts (never sim) and suggests ledger entries: eval bought, eval passed
    // and funded, payout, monthly costs. A suggestion waits in the "To confirm" list and counts nowhere until you press the tick.
    public class PXSuggest
    {
        public string Id { get; set; }
        public string Date { get; set; }
        public string Kind { get; set; }             // Eval | Funded | Payout | Monthly
        public string Type { get; set; }             // ledger type of the entry
        public string Firm { get; set; }
        public string Account { get; set; }
        public string FromEval { get; set; }         // Funded: the eval that passed
        public int SizeK { get; set; }
        public double Amount { get; set; }
        public double Balance { get; set; }          // Funded: its start balance; Payout: the balance after it
        public double Gross { get; set; }            // Payout: how much left the account
        public string Why { get; set; }
        public PXSuggest() { Id = Guid.NewGuid().ToString("N"); Date = ""; Kind = ""; Type = ""; Firm = ""; Account = ""; FromEval = ""; Why = ""; }
    }

    // What U7 remembers about one real account. Kept after the account is gone, so its cost and result stay visible.
    public class PXRecord
    {
        public string Account { get; set; }
        public string Firm { get; set; }
        public int SizeK { get; set; }
        public string FirstSeen { get; set; }
        public string Phase { get; set; }            // Eval | Funded | blank = not a prop account
        public string Status { get; set; }           // Running | Passed | Failed | Paid out
        public string PassedOn { get; set; }
        public string ClosedOn { get; set; }
        public string FundedAs { get; set; }         // on the eval: name of its funded account
        public string FromEval { get; set; }         // on the funded account: name of its eval
        public bool Asked { get; set; }              // its purchase was suggested, entered or refused already
        public double Balance { get; set; }          // last settled balance while flat
        public double Realized { get; set; }
        public string SeenAt { get; set; }
        public double Expect { get; set; }           // you entered a payout before the balance fell: this drop is already in the ledger
        public string ExpectOn { get; set; }
        public PXRecord() { Account = ""; Firm = ""; FirstSeen = ""; Phase = ""; Status = "Running"; PassedOn = ""; ClosedOn = ""; FundedAs = ""; FromEval = ""; SeenAt = ""; ExpectOn = ""; }
    }

    public class PXMonthly
    {
        public bool On { get; set; }
        public string Name { get; set; }
        public string Type { get; set; }
        public string Firm { get; set; }
        public double Amount { get; set; }
        public int Day { get; set; }                 // day of the month; 31 = the last day
        public string LastMonth { get; set; }        // yyyy-MM of the newest suggestion
        public PXMonthly() { On = true; Name = ""; Type = "Data / platform fee"; Firm = ""; Day = 1; LastMonth = ""; }
    }

    public class PXStep
    {
        public string Level { get; set; }
        public double Needed { get; set; }           // yours to change
        public double Ruin5 { get; set; }            // suggested, from the simulation of 2026-12-29
        public double Ruin1 { get; set; }
        public PXStep() { Level = "New level"; }
        public string Now                            // not saved
        {
            get { double have = PXBooks.Bankroll(); return Needed <= 0 ? "" : have >= Needed ? "\u2713 you have it" : "$" + (Needed - have).ToString("N0") + " short"; }
        }
        public static List<PXStep> Defaults()
        {
            return new List<PXStep>
            {
                new PXStep { Level = "1 a day on 25K", Needed = 4000, Ruin5 = 4000, Ruin1 = 5000 }, new PXStep { Level = "2 a day on 25K", Needed = 5000, Ruin5 = 5000, Ruin1 = 7000 },
                new PXStep { Level = "5 a day on 25K", Needed = 6000, Ruin5 = 6000, Ruin1 = 8000 }, new PXStep { Level = "10 a day on 25K", Needed = 6000, Ruin5 = 6000, Ruin1 = 9000 },
                new PXStep { Level = "10 a day on 50K", Needed = 10000, Ruin5 = 10000, Ruin1 = 16000 }
            };
        }
    }

    public class PXLine                              // one eval and the funded account it became
    {
        public string Account { get; set; }
        public string Funded { get; set; }
        public string Firm { get; set; }
        public int SizeK { get; set; }
        public string Bought { get; set; }
        public string Result { get; set; }
        public string Closed { get; set; }
        public double Fees { get; set; }
        public int PayoutCount { get; set; }
        public double Payouts { get; set; }
        public double Net { get { return Payouts - Fees; } }
    }

    public class PXMonth
    {
        public string Month { get; set; }
        public int Bought { get; set; }
        public int Passed { get; set; }
        public int Failed { get; set; }
        public double EvalFees { get; set; }
        public double OtherFees { get; set; }
        public int PayoutCount { get; set; }
        public double Payouts { get; set; }
        public double Net { get { return Payouts - EvalFees - OtherFees; } }
    }

    // One account as NinjaTrader shows it now.
    public class PXReading { public string Name = ""; public bool Online, Flat, Sim; public double Eq, Realized; }

    public static class PXBooks
    {
        public static List<PXSuggest> Open = new List<PXSuggest>();
        public static List<PXRecord> Records = new List<PXRecord>();
        public static List<PXMonthly> Monthly = new List<PXMonthly>();
        public static List<PXStep> Steps = new List<PXStep>();
        public static int Version;                   // goes up when the To confirm list changes
        public static double SettleSec = 60;         // a balance must stand still this long, without a position, before U7 believes it
        class Still { public double Eq, Realized; public bool Flat; public DateTime Since; }
        static readonly Dictionary<string, Still> still = new Dictionary<string, Still>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> sims = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static DateTime lastTick = DateTime.MinValue, lastSave = DateTime.MinValue;
        static readonly CultureInfo inv = CultureInfo.InvariantCulture;

        // ---------------- storage (the caller holds PXStore.Gate)
        public static void Load()
        {
            Open = PXCsv.Load<PXSuggest>("LedgerToConfirm.csv");
            Records = PXCsv.Load<PXRecord>("LedgerAccounts.csv");
            Monthly = PXCsv.Load<PXMonthly>("MonthlyCosts.csv");
            Steps = File.Exists(Path.Combine(PXStore.Dir, "Bankroll.csv")) ? PXCsv.Load<PXStep>("Bankroll.csv") : PXStep.Defaults();
            still.Clear(); Version++;
        }
        public static void SaveUser() { PXCsv.Save("MonthlyCosts.csv", Monthly); PXCsv.Save("Bankroll.csv", Steps); }
        static void SaveOpen() { Version++; PXCsv.Save("LedgerToConfirm.csv", Open); }
        static void SaveRecords() { PXCsv.Save("LedgerAccounts.csv", Records); lastSave = DateTime.Now; }

        static bool Eq(string a, string b) { return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase); }
        static string Day(DateTime t) { return t.ToString("yyyy-MM-dd", inv); }
        static PXRecord Find(string name) { return Records.FirstOrDefault(x => Eq(x.Account, name)); }
        static PXRecord Get(string name, DateTime t)
        {
            PXRecord r = Find(name);
            if (r == null) { r = new PXRecord { Account = name, FirstSeen = Day(t) }; Records.Add(r); }
            return r;
        }
        static PXAccount Row(string name) { return PXStore.Accounts.FirstOrDefault(x => Eq(x.Account, name)); }
        static bool Funded(PXAccount a) { return a != null && Eq(a.State, "Funded"); }

        public static bool IsSim(string name)
        {
            string n = (name ?? "").Trim();
            foreach (string p in new[] { "Sim", "Playback", "Backtest", "DEMO" }) if (n.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return true;
            return n.Length == 0 || sims.Contains(n);
        }

        // ---------------- reading NinjaTrader
        static PXReading ReadOne(Account a)
        {
            var r = new PXReading { Name = a.Name, Online = a.ConnectionStatus == ConnectionStatus.Connected, Flat = true };
            r.Eq = a.Get(AccountItem.NetLiquidation, Currency.UsDollar); r.Realized = a.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
            lock (a.Positions) foreach (Position p in a.Positions) if (p.MarketPosition != MarketPosition.Flat) r.Flat = false;
            object pv = null;
            try { PropertyInfo pi = a.GetType().GetProperty("Provider"); if (pi != null) pv = pi.GetValue(a, null); } catch { }
            r.Sim = IsSim(a.Name) || (pv != null && (pv.ToString() == "Simulator" || pv.ToString() == "Playback"));
            return r;
        }

        static PXReading ReadNow(string name)
        {
            try
            {
                Account x = null;
                lock (Account.All) foreach (Account a in Account.All) if (Eq(a.Name, name)) x = a;
                return x == null ? null : ReadOne(x);
            }
            catch { return null; }
        }

        // Called by the window every 2 seconds; also works while the engine is stopped.
        public static void Tick()
        {
            if ((DateTime.Now - lastTick).TotalSeconds < 5) return;
            lastTick = DateTime.Now;
            if (!PXStore.B("LedgerWatch", true)) return;
            var all = new List<Account>(); var now = new List<PXReading>();
            lock (Account.All) foreach (Account a in Account.All) all.Add(a);
            foreach (Account a in all) try { now.Add(ReadOne(a)); } catch { }
            Scan(now, DateTime.Now);
        }

        // ---------------- finding things to suggest
        public static void Scan(List<PXReading> now, DateTime t)
        {
            lock (PXStore.Gate)
            {
                bool changed = false; int open = Open.Count;
                Due(t);
                foreach (PXReading r in now)
                {
                    if (r.Sim) { sims.Add(r.Name); continue; }
                    if (!r.Online || r.Eq <= 0) { still.Remove(r.Name); continue; }
                    Still s;
                    if (!still.TryGetValue(r.Name, out s) || Math.Abs(s.Eq - r.Eq) > 0.005 || Math.Abs(s.Realized - r.Realized) > 0.005 || s.Flat != r.Flat)
                    { still[r.Name] = new Still { Eq = r.Eq, Realized = r.Realized, Flat = r.Flat, Since = t }; continue; }
                    if (!r.Flat || (t - s.Since).TotalSeconds < SettleSec) continue;

                    PXRecord c = Find(r.Name); PXAccount row = Row(r.Name);
                    if (c == null) { c = Get(r.Name, t); changed = true; }
                    if (row != null && !string.IsNullOrEmpty(row.Firm) && (row.Enabled || c.Phase.Length > 0))
                    {
                        string ph = Funded(row) ? "Funded" : "Eval";
                        if (c.Firm != row.Firm || c.SizeK != row.SizeK || c.Phase != ph) { c.Firm = row.Firm; c.SizeK = row.SizeK; c.Phase = ph; changed = true; }
                    }
                    if (!c.Asked) { c.Asked = true; changed = true; NewAccount(c, row, r, t); }
                    if (c.Balance > 0) Moved(c, row, r, t);
                    if (Math.Abs(c.Balance - r.Eq) > 0.005 || Math.Abs(c.Realized - r.Realized) > 0.005) { c.Balance = r.Eq; c.Realized = r.Realized; changed = true; }
                    c.SeenAt = t.ToString("yyyy-MM-dd HH:mm", inv);
                }
                if (Open.Count != open) SaveOpen();      // first the suggestion, then the balance it came from: a crash in between never loses one
                if (changed || (DateTime.Now - lastSave).TotalMinutes > 10) SaveRecords();
            }
        }

        static bool Todo(string action, string account) { return PXStore.Todos.Any(x => x.Action == action && Eq(x.Account, account)); }

        // Evals that passed and have no funded account yet, oldest first.
        public static List<string> Waiting(string except)
        {
            lock (PXStore.Gate)
                return PXStore.Todos.Where(x => x.Action == "ACTIVATE FUNDED").Select(x => Row(x.Account))
                    .Where(a => a != null && a.Enabled && !Funded(a) && !IsSim(a.Account) && !Open.Any(o => o.Id != except && o.Kind == "Funded" && Eq(o.FromEval, a.Account))).Select(a => a.Account).Distinct().ToList();
        }

        static void NewAccount(PXRecord c, PXAccount row, PXReading r, DateTime t)
        {
            if (Funded(row) || PXStore.Ledger.Any(l => Eq(l.Account, r.Name) && (l.Type == "Eval fee" || l.Type == "Activation fee"))) return;
            int size = row != null && row.SizeK > 0 ? row.SizeK : new[] { 25, 50, 100, 150, 300 }.OrderBy(z => Math.Abs(z - r.Eq / 1000)).First();
            string firm = row != null && !string.IsNullOrEmpty(row.Firm) ? row.Firm : GuessFirm(r.Name, size);
            PXFirm f = PXStore.FindFirm(firm);
            var s = new PXSuggest { Date = Day(t), Account = r.Name, SizeK = size, Firm = firm, Balance = r.Eq };
            PXAccount ev = row != null && row.Enabled ? null : Waiting("").Select(Row).FirstOrDefault(a => a.SizeK == size && (f == null || Eq(CompanyOf(a.Firm), f.Company)));
            if (ev != null) AsFunded(s, ev.Account); else AsEval(s);
            Open.Add(s);
        }

        static string CompanyOf(string firm) { PXFirm f = PXStore.FindFirm(firm ?? ""); return f == null ? "" : f.Company; }

        public static void AsEval(PXSuggest s)
        {
            PXFirm f = PXStore.FindFirm(s.Firm ?? "");
            s.Kind = "Eval"; s.Type = "Eval fee"; s.FromEval = ""; s.Amount = f == null ? 0 : f.EvalFee;
            PXLedger twin = Twin(PXStore.Ledger, s);
            if (twin != null) s.Amount = twin.Amount;
            s.Why = twin != null ? "New account. You typed this fee on " + twin.Date + " already: the tick only adds the account name to that entry."
                : "New account in NinjaTrader" + (f == null ? ". Pick the firm plan." : f.PriceMine ? ", at your price for this plan." : ", at U7's price for this plan. Correct it if you paid something else.");
        }

        public static void AsFunded(PXSuggest s, string eval)
        {
            PXAccount a = Row(eval); PXFirm f = PXStore.FindFirm(a == null ? "" : a.Firm);
            s.Kind = "Funded"; s.Type = "Activation fee"; s.FromEval = eval; s.Amount = f == null ? 0 : f.ActivationFee;
            if (a != null) { s.Firm = a.Firm; s.SizeK = a.SizeK; }
            s.Why = "Funded account of " + eval + ", which passed. The tick sets it up as funded and switches it on" + (Eq(eval, s.Account) ? "." : ", and switches the eval off.");
        }

        // Prop firms start their account names the same way: look at your other accounts first, then for the firm's name in it.
        public static string GuessFirm(string name, int size)
        {
            string head = Letters(name); PXFirm best = null;
            if (head.Length >= 3)
                foreach (string x in PXStore.Accounts.Where(a => !Eq(a.Account, name) && Letters(a.Account) == head).Select(a => a.Firm).Concat(Records.Where(c => !Eq(c.Account, name) && Letters(c.Account) == head).Select(c => c.Firm)))
                {
                    PXFirm f = PXStore.FindFirm(x ?? "");
                    if (f == null) continue;
                    PXFirm same = f.SizeK == size ? f : PXStore.Firms.FirstOrDefault(y => y.Company == f.Company && y.Plan == f.Plan && y.SizeK == size);
                    if (same != null) best = same;
                }
            if (best == null) best = PXStore.Firms.FirstOrDefault(f => f.SizeK == size && (f.Company ?? "").Length > 2 && name.IndexOf(f.Company, StringComparison.OrdinalIgnoreCase) >= 0);
            return best == null ? "" : best.Firm;
        }
        static string Letters(string s) { return new string((s ?? "").TakeWhile(char.IsLetter).ToArray()).ToUpperInvariant(); }

        // The balance changed while the account was flat. Trades explain it through the realized profit; what is left over may be a payout.
        static void Moved(PXRecord c, PXAccount row, PXReading r, DateTime t)
        {
            double d = c.Balance - r.Eq;
            if (row == null) return;
            double rd = r.Realized - c.Realized; DateTime was;
            bool seen = DateTime.TryParse(c.SeenAt, out was);
            bool sameDay = seen && PXPayout.TradingDay(c.SeenAt) == PXPayout.TradingDay(t.ToString("yyyy-MM-dd HH:mm", inv));
            // NinjaTrader starts the realized profit at 0 again each day, and when an account is set back
            double drop = Math.Abs(rd) < 0.01 || Math.Abs(r.Realized) < 0.01 ? d : sameDay ? Math.Min(d + rd, d + r.Realized) : d + r.Realized;
            bool traded = Math.Abs(rd) >= 0.01 && Math.Abs(r.Realized) >= 0.01;
            PXFirm f = PXStore.FindFirm(row.Firm ?? "");
            if (c.Expect > 0)
            {
                DateTime on; bool old = DateTime.TryParse(c.ExpectOn, out on) && (t - on).TotalDays > 21;
                if (old || Math.Abs(drop - c.Expect) <= Math.Max(5, 0.03 * c.Expect)) { c.Expect = 0; c.ExpectOn = ""; if (!old) return; }
            }
            double init = PXRisk.InitialBalance(row);
            if (!Funded(row))
            {
                // some firms go on with the same account name: the profit is taken off and the balance is back at the start
                if (row.Enabled && drop > 20 && Math.Abs(r.Eq - init) <= 1 && Waiting("").Any(x => Eq(x, row.Account)))
                { var u = new PXSuggest { Date = Day(t), Account = row.Account, SizeK = row.SizeK, Firm = row.Firm, Balance = r.Eq }; AsFunded(u, row.Account); Open.Add(u); }
                return;
            }
            double least = Math.Max(20, f == null ? 0 : 0.5 * f.PayoutMin) + (traded ? Math.Max(150, 0.2 * Math.Abs(r.Realized)) : 0);
            if (drop < least || drop > c.Balance - init + 1) return;   // a payout never takes more than the profit
            double split = f != null && f.SplitPct > 0 ? f.SplitPct / 100 : 1;
            var s = new PXSuggest { Date = Day(t), Kind = "Payout", Type = "Payout", Account = row.Account, Firm = row.Firm, SizeK = row.SizeK, Gross = Math.Round(drop, 2), Amount = Math.Round(drop * split, 2), Balance = r.Eq };
            PXLedger twin = Twin(PXStore.Ledger, s);
            s.Why = "$" + drop.ToString("N2", inv) + " left the account without a trade; your share is " + (split * 100).ToString("0.#", inv) + "%." +
                (PXStore.Todos.Any(x => !x.Done && x.Action == "REQUEST PAYOUT" && Eq(x.Account, row.Account)) ? "" : " U7 had no payout waiting here, so check it.") +
                (seen && (t - was).TotalMinutes > 15 ? " U7 did not see this account from " + c.SeenAt + " on: a trade made in that time could look the same." : "") +
                (twin != null ? " You typed a payout like this on " + twin.Date + ": the tick replaces that entry, so it counts once." : "");
            Open.Add(s);
        }

        // An entry you typed by hand for the same thing, or null.
        static PXLedger Twin(IEnumerable<PXLedger> ledger, PXSuggest s)
        {
            DateTime at, d; if (!DateTime.TryParse(s.Date, out at)) return null;
            foreach (PXLedger l in ledger)
            {
                if (!string.IsNullOrEmpty(l.Source) || l.Type != s.Type || !DateTime.TryParse(l.Date, out d) || Math.Abs((at - d).TotalDays) > 14) continue;
                if (s.Kind == "Eval" && (Eq(l.Account, s.Account) || (string.IsNullOrEmpty(l.Account) && !string.IsNullOrEmpty(s.Firm) && Eq(l.Firm, s.Firm)))) return l;
                if (s.Kind == "Funded" && (Eq(l.Account, s.Account) || Eq(l.Account, s.FromEval))) return l;
                if (s.Kind == "Payout" && !(l.Note ?? "").StartsWith("payout ") && Math.Abs(l.Amount - s.Amount) <= Math.Max(2, 0.02 * s.Amount) &&
                    (Eq(l.Account, s.Account) || (string.IsNullOrEmpty(l.Account) && Eq(l.Firm, s.Firm)))) return l;
            }
            return null;
        }

        static void Due(DateTime t)
        {
            bool save = false;
            foreach (PXMonthly m in Monthly)
            {
                if (!m.On || m.Amount <= 0) continue;
                DateTime last; int day = Math.Max(1, m.Day);
                Func<DateTime, DateTime> on = x => new DateTime(x.Year, x.Month, Math.Min(day, DateTime.DaysInMonth(x.Year, x.Month)));
                var first = new DateTime(t.Year, t.Month, 1);
                if (!DateTime.TryParseExact(m.LastMonth ?? "", "yyyy-MM", inv, DateTimeStyles.None, out last))
                { last = on(first) < t.Date ? first : first.AddMonths(-1); m.LastMonth = last.ToString("yyyy-MM", inv); save = true; }   // new row: starts at its next day
                if (last < first.AddMonths(-12)) last = first.AddMonths(-12);
                for (DateTime x = last.AddMonths(1); on(x) <= t.Date; x = x.AddMonths(1))
                {
                    Open.Add(new PXSuggest { Date = Day(on(x)), Kind = "Monthly", Type = string.IsNullOrEmpty(m.Type) ? "Data / platform fee" : m.Type, Firm = m.Firm ?? "", Amount = m.Amount, Why = "Monthly cost" + (string.IsNullOrEmpty(m.Name) ? "" : ": " + m.Name) });
                    m.LastMonth = x.ToString("yyyy-MM", inv); save = true;
                }
            }
            if (save) PXCsv.Save("MonthlyCosts.csv", Monthly);
        }

        // ---------------- your answer
        // Puts a suggestion into the ledger, with everything the "Eval passed" and "Payout taken" buttons do. Error text, empty when it worked.
        public static string Confirm(IList<PXAccount> rows, IList<PXLedger> ledger, PXSuggest s, double amount, bool remember)
        {
            if (!Open.Contains(s)) return "This one is already dealt with.";
            if (amount < 0 || (amount == 0 && s.Kind != "Funded")) return "Enter the amount.";
            PXFirm f = PXStore.FindFirm(s.Firm ?? ""); PXAccount a = rows.FirstOrDefault(x => Eq(x.Account, s.Account));
            PXLedger twin = Twin(ledger, s); string err;
            amount = Math.Round(amount, 2);
            if (s.Kind == "Eval")
            {
                if (f == null) return "Pick the firm plan first.";
                if (twin != null) { twin.Account = s.Account; twin.Amount = amount; twin.SizeK = f.SizeK; twin.Source = "you, account by U7"; }
                else ledger.Insert(0, new PXLedger { Date = s.Date, Type = s.Type, Firm = f.Firm, Account = s.Account, SizeK = f.SizeK, Amount = amount, Source = "U7" });
                if (a == null) rows.Add(new PXAccount { Account = s.Account, Firm = f.Firm, SizeK = f.SizeK, StartBalance = f.SizeK * 1000, Enabled = false });
                else if (string.IsNullOrEmpty(a.Firm)) { a.Firm = f.Firm; a.SizeK = f.SizeK; a.StartBalance = f.SizeK * 1000; }
                if (remember) { f.EvalFee = amount; f.PriceMine = true; }
                lock (PXStore.Gate) { PXRecord c = Get(s.Account, DateTime.Now); c.Asked = true; c.Phase = "Eval"; c.Firm = f.Firm; c.SizeK = f.SizeK; c.FirstSeen = s.Date; }
            }
            else if (s.Kind == "Funded")
            {
                int n = ledger.Count; err = PXPhase.Passed(rows, ledger, rows.FirstOrDefault(x => Eq(x.Account, s.FromEval)), s.Account, s.Balance, amount);
                if (err.Length > 0) return err;
                if (ledger.Count > n) { ledger[0].Date = twin != null ? twin.Date : s.Date; ledger[0].Source = "U7"; if (twin != null) ledger.Remove(twin); }
                if (remember && f != null) { f.ActivationFee = amount; f.PriceMine = true; }
            }
            else if (s.Kind == "Payout")
            {
                err = PXPhase.Paid(ledger, a, f, amount, s.Balance);
                if (err.Length > 0) return err;
                ledger[0].Date = twin != null ? twin.Date : s.Date; ledger[0].Source = "U7"; a.CycleStart = s.Date;
                if (twin != null) ledger.Remove(twin);
            }
            else ledger.Insert(0, new PXLedger { Date = s.Date, Type = s.Type, Firm = s.Firm, Amount = amount, Note = s.Why, Source = "U7" });
            lock (PXStore.Gate)
            {
                if (s.Kind == "Funded" || s.Kind == "Payout") { PXRecord c = Find(s.Account); if (c != null) c.Expect = 0; }   // the balance has moved already
                Open.Remove(s); SaveOpen(); SaveRecords();
            }
            return "";
        }

        // Another plan, or "this is the funded account of that eval" / "this is a new eval" (eval blank).
        public static void Change(PXSuggest s, string firm, string eval)
        {
            lock (PXStore.Gate)
            {
                if (!Open.Contains(s)) return;
                if (!string.IsNullOrEmpty(eval)) AsFunded(s, eval);
                else { if (firm != null) s.Firm = firm; PXFirm f = PXStore.FindFirm(s.Firm ?? ""); if (f != null) s.SizeK = f.SizeK; AsEval(s); }
                SaveOpen();
            }
        }

        public static void Dismiss(PXSuggest s) { lock (PXStore.Gate) if (Open.Remove(s)) SaveOpen(); }

        // ---------------- what happened to an account
        // Both are called for the buttons and for confirmed suggestions, so one event is never suggested after you entered it.
        public static void OnPassed(string eval, string funded, PXAccount to, double start)
        {
            if (IsSim(funded)) return;
            PXReading now = ReadNow(funded);
            lock (PXStore.Gate)
            {
                DateTime t = DateTime.Now; PXRecord e = Get(eval, t), c = Get(funded, t);
                e.PassedOn = Day(t); e.Asked = c.Asked = true;
                if (e != c) { e.Status = "Passed"; e.Phase = "Eval"; e.ClosedOn = ""; e.FundedAs = funded; if (e.Firm.Length == 0) { e.Firm = to.Firm; e.SizeK = to.SizeK; } c.FromEval = eval; }
                c.Phase = "Funded"; c.Status = "Running"; c.ClosedOn = ""; c.Firm = to.Firm; c.SizeK = to.SizeK;
                Rebase(c, now, start);
                if (Open.RemoveAll(x => (x.Kind == "Funded" && Eq(x.FromEval, eval)) || (x.Kind == "Eval" && e != c && Eq(x.Account, funded))) > 0) SaveOpen();
                SaveRecords();
            }
        }

        public static void OnPaid(PXAccount a, double balance)
        {
            if (IsSim(a.Account)) return;
            PXReading now = ReadNow(a.Account);
            lock (PXStore.Gate)
            {
                PXRecord c = Get(a.Account, DateTime.Now);
                c.Asked = true; c.Phase = "Funded"; c.Firm = a.Firm; c.SizeK = a.SizeK; c.Status = a.Enabled ? "Running" : "Paid out"; c.ClosedOn = a.Enabled ? "" : Day(DateTime.Now);
                bool seen = Open.RemoveAll(x => x.Kind == "Payout" && Eq(x.Account, a.Account)) > 0;
                Rebase(c, now, seen ? double.MaxValue : balance);
                if (seen) SaveOpen();
                SaveRecords();
            }
        }

        // From here on U7 compares with the balance of now. If NinjaTrader still shows more than you entered, the difference is expected to leave.
        static void Rebase(PXRecord c, PXReading now, double entered)
        {
            c.Expect = 0; c.ExpectOn = "";
            if (now == null || now.Eq <= 0) return;
            c.Balance = now.Eq; c.Realized = now.Realized; c.SeenAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm", inv);
            if (now.Eq - entered > 20) { c.Expect = Math.Round(now.Eq - entered, 2); c.ExpectOn = Day(DateTime.Now); }
        }

        public static void Failed(PXAccount a)
        {
            if (IsSim(a.Account)) return;
            lock (PXStore.Gate)
            {
                PXRecord c = Get(a.Account, DateTime.Now);
                if (c.Status == "Failed") return;
                c.Phase = Funded(a) ? "Funded" : "Eval"; if (c.Firm.Length == 0) { c.Firm = a.Firm ?? ""; c.SizeK = a.SizeK; }
                c.Status = "Failed"; c.ClosedOn = Day(DateTime.Now); SaveRecords();
            }
        }

        public static void Reopened(string account)
        {
            lock (PXStore.Gate) { PXRecord c = Find(account); if (c != null && c.Status == "Failed") { c.Status = "Running"; c.ClosedOn = ""; SaveRecords(); } }
        }

        // Your correction in the table: the last account of that line failed, or is still running.
        public static void Mark(PXLine l, bool failed)
        {
            lock (PXStore.Gate)
            {
                PXRecord c = Find(string.IsNullOrEmpty(l.Funded) ? l.Account : l.Funded);
                if (c == null) { c = Get(l.Account, DateTime.Now); c.Asked = true; c.Firm = l.Firm ?? ""; c.SizeK = l.SizeK; }
                if (c.Phase.Length == 0) c.Phase = Funded(Row(c.Account)) ? "Funded" : "Eval";
                c.Status = failed ? "Failed" : "Running"; c.ClosedOn = failed ? Day(DateTime.Now) : ""; SaveRecords();
            }
        }

        // ---------------- totals
        public static double Bankroll()
        {
            lock (PXStore.Gate) return PXStore.D("BankrollStart", 5000) + PXStore.Ledger.Sum(l => l.PayoutAmount - l.FeeAmount);
        }

        static bool In(string date, DateTime from, DateTime to) { DateTime d; return DateTime.TryParse(date, out d) && d.Date >= from.Date && d.Date <= to.Date; }

        static string ResultOf(PXRecord e, PXRecord f)
        {
            PXRecord c = f ?? e;
            if (c.Phase == "Funded") return c.Status == "Failed" ? "Funded, lost" : c.Status == "Paid out" ? "All payouts taken" : "Funded, running";
            return c.Status == "Failed" ? "Eval failed" : c.Status == "Passed" ? "Eval passed" : "Eval running";
        }

        // One line per eval, together with the funded account it became. Money without a known account comes last, so the lines add up to the ledger.
        public static List<PXLine> Lines(DateTime from, DateTime to)
        {
            lock (PXStore.Gate)
            {
                var res = new List<PXLine>(); var byName = new Dictionary<string, PXLine>(StringComparer.OrdinalIgnoreCase); var keep = new HashSet<PXLine>();
                foreach (PXRecord c in Records.Where(x => x.Phase.Length > 0).OrderBy(x => x.FromEval.Length > 0))
                {
                    if (c.FromEval.Length > 0 && byName.ContainsKey(c.FromEval)) continue;   // on the line of its eval
                    PXRecord f = c.FundedAs.Length > 0 ? Find(c.FundedAs) : null;
                    var l = new PXLine { Account = c.Account, Funded = f != null ? f.Account : "", Firm = c.Firm, SizeK = c.SizeK, Bought = c.FirstSeen, Result = ResultOf(c, f), Closed = (f ?? c).ClosedOn };
                    byName[c.Account] = l; if (f != null) byName[f.Account] = l;
                    res.Add(l); if (In(l.Bought, from, to) || In(l.Closed, from, to)) keep.Add(l);
                }
                var none = new PXLine { Account = "(no account)", Firm = "", Bought = "", Result = "", Funded = "", Closed = "" };
                foreach (PXLedger x in PXStore.Ledger)
                {
                    if (!In(x.Date, from, to)) continue;
                    PXLine l;
                    if (string.IsNullOrEmpty(x.Account)) l = none;
                    else if (!byName.TryGetValue(x.Account.Trim(), out l))
                    {
                        PXAccount a = Row(x.Account);
                        l = byName[x.Account.Trim()] = new PXLine { Account = x.Account.Trim(), Funded = "", Firm = x.Firm, SizeK = x.SizeK, Bought = x.Type == "Eval fee" ? x.Date : "", Closed = "", Result = a == null ? "" : Funded(a) ? "Funded" : "Eval" };
                        res.Add(l);
                    }
                    l.Fees += x.FeeAmount; l.Payouts += x.PayoutAmount; if (x.IsPayout) l.PayoutCount++;
                    keep.Add(l);
                }
                res = res.Where(keep.Contains).OrderByDescending(x => x.Bought).ToList();
                if (keep.Contains(none)) res.Add(none);
                return res;
            }
        }

        // Evals that ended: passed or failed.
        public static void Ended(string firm, out int passed, out int failed)
        {
            lock (PXStore.Gate)
            {
                var r = Records.Where(c => firm == null || Eq(c.Firm, firm)).ToList();
                passed = r.Count(c => c.PassedOn.Length > 0); failed = r.Count(c => c.PassedOn.Length == 0 && c.Phase == "Eval" && c.Status == "Failed");
            }
        }

        public static List<PXMonth> Months(DateTime from, DateTime to)
        {
            lock (PXStore.Gate)
            {
                var res = new SortedDictionary<string, PXMonth>(StringComparer.Ordinal);
                Func<string, PXMonth> at = date => { DateTime d = DateTime.Parse(date); string k = d.ToString("yyyy-MM", inv); PXMonth m; if (!res.TryGetValue(k, out m)) res[k] = m = new PXMonth { Month = k }; return m; };
                foreach (PXLedger l in PXStore.Ledger)
                {
                    if (!In(l.Date, from, to)) continue;
                    PXMonth m = at(l.Date);
                    if (l.Type == "Eval fee") { m.Bought++; m.EvalFees += l.FeeAmount; } else m.OtherFees += l.FeeAmount;
                    m.Payouts += l.PayoutAmount; if (l.IsPayout) m.PayoutCount++;
                }
                foreach (PXRecord c in Records)
                {
                    if (In(c.PassedOn, from, to)) at(c.PassedOn).Passed++;
                    else if (c.PassedOn.Length == 0 && c.Phase == "Eval" && c.Status == "Failed" && In(c.ClosedOn, from, to)) at(c.ClosedOn).Failed++;
                }
                return res.Values.ToList();
            }
        }

        // ---------------- export: one Excel file with three sheets
        public static int Export(string path, DateTime from, DateTime to)
        {
            List<PXLedger> rows; lock (PXStore.Gate) rows = PXStore.Ledger.Where(l => In(l.Date, from, to)).OrderBy(l => l.Date).ToList();
            var a = new PXSheet { Name = "Entries", Heads = new[] { "Date", "Type", "Firm plan", "Account", "Size (K)", "Money in $", "Money out $", "Note", "Entered by" }, Widths = new[] { 12, 20, 24, 26, 9, 13, 13, 40, 26 }, Sum = new[] { 5, 6 } };
            foreach (PXLedger l in rows)
            {
                double plus = l.IsPayout || l.IsRefund ? l.Amount : 0;
                a.Rows.Add(new object[] { DateTime.Parse(l.Date).Date, l.Type, l.Firm, l.Account, l.SizeK > 0 ? (object)l.SizeK : null, plus > 0 ? (object)plus : null, plus > 0 ? null : (object)l.Amount, l.Note, string.IsNullOrEmpty(l.Source) ? "you" : l.Source });
            }
            var b = new PXSheet { Name = "By month", Heads = new[] { "Month", "Evals bought", "Evals passed", "Evals failed", "Payouts", "Payouts $", "Eval fees $", "Other costs $", "Profit $" }, Widths = new[] { 11, 13, 13, 13, 10, 14, 14, 14, 14 }, Sum = new[] { 1, 2, 3, 4, 5, 6, 7, 8 } };
            foreach (PXMonth m in Months(from, to)) b.Rows.Add(new object[] { m.Month, m.Bought, m.Passed, m.Failed, m.PayoutCount, m.Payouts, m.EvalFees, m.OtherFees, m.Net });
            var c = new PXSheet { Name = "By account", Heads = new[] { "Account", "Funded account", "Firm plan", "Size (K)", "Bought", "Result", "Closed", "Payouts", "Payouts $", "Cost $", "Profit $" }, Widths = new[] { 26, 26, 24, 9, 12, 20, 12, 10, 14, 14, 14 }, Sum = new[] { 7, 8, 9, 10 } };
            foreach (PXLine l in Lines(from, to)) c.Rows.Add(new object[] { l.Account, l.Funded, l.Firm, l.SizeK > 0 ? (object)l.SizeK : null, DateOf(l.Bought), l.Result, DateOf(l.Closed), l.PayoutCount, l.Payouts, l.Fees, l.Net });
            PXXlsx.Write(path, new[] { a, b, c });
            return rows.Count;
        }
        static object DateOf(string s) { DateTime d; return DateTime.TryParse(s, out d) ? (object)d.Date : null; }
    }

    public class PXSheet { public string Name; public string[] Heads; public int[] Widths, Sum; public List<object[]> Rows = new List<object[]>(); }

    // Writes a plain .xlsx: a zip file (not compressed) with a few xml files in it. Needs no extra library.
    public static class PXXlsx
    {
        const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships", Ct = "application/vnd.openxmlformats-officedocument.spreadsheetml.";

        static string X(string s)
        {
            var b = new System.Text.StringBuilder();
            foreach (char ch in s ?? "") b.Append(ch == '&' ? "&amp;" : ch == '<' ? "&lt;" : ch == '>' ? "&gt;" : ch == '"' ? "&quot;" : ch < ' ' || ch >= '\uFFFE' ? " " : ch.ToString());
            return b.ToString();
        }

        // ---- the zip part
        static uint Crc(byte[] d)
        {
            uint c = 0xFFFFFFFF;
            foreach (byte x in d) { c ^= x; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0xEDB88320 : c >> 1; }
            return ~c;
        }

        static void Zip(Stream to, IList<KeyValuePair<string, string>> files)
        {
            var w = new BinaryWriter(to); var index = new MemoryStream(); var ix = new BinaryWriter(index); uint at = 0;
            foreach (KeyValuePair<string, string> f in files)
            {
                byte[] name = System.Text.Encoding.ASCII.GetBytes(f.Key), data = new System.Text.UTF8Encoding(false).GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\n" + f.Value);
                var h = new MemoryStream(); var hw = new BinaryWriter(h);       // the fields both headers share; date = 1980-01-01
                hw.Write((ushort)20); hw.Write((ushort)0); hw.Write((ushort)0); hw.Write((ushort)0); hw.Write((ushort)33); hw.Write(Crc(data)); hw.Write((uint)data.Length); hw.Write((uint)data.Length); hw.Write((ushort)name.Length); hw.Write((ushort)0);
                byte[] head = h.ToArray();
                w.Write(0x04034b50u); w.Write(head); w.Write(name); w.Write(data);
                ix.Write(0x02014b50u); ix.Write((ushort)20); ix.Write(head); ix.Write((ushort)0); ix.Write((ushort)0); ix.Write((ushort)0); ix.Write(0u); ix.Write(at); ix.Write(name);
                at += (uint)(4 + head.Length + name.Length + data.Length);
            }
            byte[] list = index.ToArray(); w.Write(list);
            w.Write(0x06054b50u); w.Write((ushort)0); w.Write((ushort)0); w.Write((ushort)files.Count); w.Write((ushort)files.Count); w.Write((uint)list.Length); w.Write(at); w.Write((ushort)0);
            w.Flush();
        }

        static string Cell(int col, int row, object v, bool bold)
        {
            string at = " r=\"" + (char)('A' + col) + row + "\""; CultureInfo inv = CultureInfo.InvariantCulture;
            if (v is DateTime) return "<c" + at + " s=\"2\"><v>" + ((DateTime)v).ToOADate().ToString(inv) + "</v></c>";
            if (v is int) return "<c" + at + " s=\"" + (bold ? 6 : 5) + "\"><v>" + ((int)v).ToString(inv) + "</v></c>";
            if (v is double) return "<c" + at + " s=\"" + (bold ? 4 : 3) + "\"><v>" + ((double)v).ToString("0.00", inv) + "</v></c>";
            string s = v as string;
            return string.IsNullOrEmpty(s) ? "" : "<c" + at + " t=\"inlineStr\"" + (bold ? " s=\"1\"" : "") + "><is><t xml:space=\"preserve\">" + X(s) + "</t></is></c>";
        }

        public static void Write(string path, IList<PXSheet> sheets)
        {
            var files = new List<KeyValuePair<string, string>>(); Action<string, string> part = (name, xml) => files.Add(new KeyValuePair<string, string>(name, xml));
            string list = "", types = "", rels = ""; const string Pk = "http://schemas.openxmlformats.org/package/2006/";
            for (int i = 1; i <= sheets.Count; i++)
            {
                list += "<sheet name=\"" + X(sheets[i - 1].Name) + "\" sheetId=\"" + i + "\" r:id=\"rId" + i + "\"/>";
                types += "<Override PartName=\"/xl/worksheets/sheet" + i + ".xml\" ContentType=\"" + Ct + "worksheet+xml\"/>";
                rels += "<Relationship Id=\"rId" + i + "\" Type=\"" + Rel + "/worksheet\" Target=\"worksheets/sheet" + i + ".xml\"/>";
            }
            part("[Content_Types].xml", "<Types xmlns=\"" + Pk + "content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
                "<Override PartName=\"/xl/workbook.xml\" ContentType=\"" + Ct + "sheet.main+xml\"/><Override PartName=\"/xl/styles.xml\" ContentType=\"" + Ct + "styles+xml\"/>" + types + "</Types>");
            part("_rels/.rels", "<Relationships xmlns=\"" + Pk + "relationships\"><Relationship Id=\"rId1\" Type=\"" + Rel + "/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
            part("xl/workbook.xml", "<workbook xmlns=\"" + Main + "\" xmlns:r=\"" + Rel + "\"><sheets>" + list + "</sheets></workbook>");
            part("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"" + Pk + "relationships\">" + rels + "<Relationship Id=\"rId" + (sheets.Count + 1) + "\" Type=\"" + Rel + "/styles\" Target=\"styles.xml\"/></Relationships>");
            string money = "numFmtId=\"164\"", xf = " xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\"/>";
            part("xl/styles.xml", "<styleSheet xmlns=\"" + Main + "\"><numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"#,##0.00;[Red]\\-#,##0.00\"/><numFmt numFmtId=\"165\" formatCode=\"yyyy\\-mm\\-dd\"/></numFmts>" +
                "<fonts count=\"2\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font><font><b/><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts>" +
                "<fills count=\"3\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFDCE6F1\"/><bgColor indexed=\"64\"/></patternFill></fill></fills>" +
                "<borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>" +
                "<cellXfs count=\"7\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"" + xf + "<xf numFmtId=\"0\" fontId=\"1\" fillId=\"2\" borderId=\"0\"" + xf + "<xf numFmtId=\"165\" fontId=\"0\" fillId=\"0\" borderId=\"0\"" + xf +
                "<xf " + money + " fontId=\"0\" fillId=\"0\" borderId=\"0\"" + xf + "<xf " + money + " fontId=\"1\" fillId=\"2\" borderId=\"0\"" + xf + "<xf numFmtId=\"1\" fontId=\"0\" fillId=\"0\" borderId=\"0\"" + xf + "<xf numFmtId=\"1\" fontId=\"1\" fillId=\"2\" borderId=\"0\"" + xf +
                "</cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
            for (int i = 0; i < sheets.Count; i++)
            {
                PXSheet s = sheets[i]; int n = s.Heads.Length, last = s.Rows.Count + 1; var b = new System.Text.StringBuilder();
                b.Append("<worksheet xmlns=\"" + Main + "\"><sheetViews><sheetView workbookViewId=\"0\"><pane ySplit=\"1\" topLeftCell=\"A2\" activePane=\"bottomLeft\" state=\"frozen\"/></sheetView></sheetViews><cols>");
                for (int c = 0; c < n; c++) b.Append("<col min=\"" + (c + 1) + "\" max=\"" + (c + 1) + "\" width=\"" + s.Widths[c] + "\" customWidth=\"1\"/>");
                b.Append("</cols><sheetData><row r=\"1\">");
                for (int c = 0; c < n; c++) b.Append(Cell(c, 1, s.Heads[c], true));
                b.Append("</row>");
                for (int r = 0; r < s.Rows.Count; r++)
                {
                    b.Append("<row r=\"" + (r + 2) + "\">");
                    for (int c = 0; c < n; c++) b.Append(Cell(c, r + 2, s.Rows[r][c], false));
                    b.Append("</row>");
                }
                if (s.Rows.Count > 0)
                {
                    b.Append("<row r=\"" + (last + 1) + "\">" + Cell(0, last + 1, "Total", true));
                    for (int c = 1; c < n; c++)
                        if (Array.IndexOf(s.Sum, c) >= 0)
                        {
                            bool whole = s.Rows.All(x => x[c] == null || x[c] is int); double v = s.Rows.Sum(x => x[c] == null ? 0 : Convert.ToDouble(x[c]));
                            string col = ((char)('A' + c)).ToString();
                            b.Append(Cell(c, last + 1, whole ? (object)(int)v : v, true).Replace("><v>", "><f>SUM(" + col + "2:" + col + last + ")</f><v>"));
                        }
                    b.Append("</row>");
                }
                b.Append("</sheetData>" + (s.Rows.Count > 0 ? "<autoFilter ref=\"A1:" + (char)('A' + n - 1) + last + "\"/>" : "") + "</worksheet>");
                part("xl/worksheets/sheet" + (i + 1) + ".xml", b.ToString());
            }
            string tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write)) Zip(fs, files);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }
    }

    // Real results next to what the simulation expects of the same plans, prices and Risk & RR rows.
    public class PXRealRow
    {
        public string Plan { get; set; }
        public int Bought { get; set; }
        public string Ended { get; set; }
        public string PassYou { get; set; }
        public string PassPlan { get; set; }
        public string PassCareful { get; set; }
        public string BackYou { get; set; }
        public string BackPlan { get; set; }
        public string BackCareful { get; set; }
        public string Says { get; set; }
    }

    public static class PXReal
    {
        public class Sim { public double Pass, Pass2, Pay, Pay2, Cost, Cost2; }
        public const int Enough = 20;                // finished evals before U7 judges the pass rate

        static readonly Dictionary<string, Sim> done = new Dictionary<string, Sim>();
        static readonly HashSet<string> cannot = new HashSet<string>();
        static volatile bool busy;

        // Simulates the plans that are not known yet, in the background and at low priority.
        public static void Simulate()
        {
            if (busy) return;
            List<PXFirm> todo = Plans().Where(f => Plan(f, false) == null && !Cannot(f)).ToList();
            if (todo.Count == 0) return;
            busy = true;
            var th = new Thread(() =>
            {
                try { foreach (PXFirm f in todo) { Sim s = null; try { s = Plan(f, true); } catch (Exception ex) { PXStore.Log("ledger", "simulating " + f.Firm + ": " + ex.Message); } if (s == null) lock (done) cannot.Add(f.Firm); } }
                finally { busy = false; }
            });
            th.IsBackground = true; th.Priority = ThreadPriority.BelowNormal; th.Start();
        }
        static bool Cannot(PXFirm f) { lock (done) return cannot.Contains(f.Firm); }
        static string Key(PXFirm f, PXCell[] c)
        {
            return string.Join("|", typeof(PXFirm).GetProperties().Where(p => p.CanWrite && p.Name != "RulesVerified" && p.Name != "PriceMine").Select(p => Convert.ToString(p.GetValue(f, null), CultureInfo.InvariantCulture)).ToArray()) + "#" +
                string.Join("|", c.Select(x => x.Mode + ";" + x.Risk + ";" + x.Stop + ";" + x.Target + ";" + x.UpTo + ";" + x.Rr + ";" + x.MaxQty).ToArray()) + "#" + PXStore.S("CostPerMicro", "") + PXStore.S("OptEvalDays", "") + PXStore.S("OptFundedDays", "") + PXStore.S("MaxStopPts", "") + PXStore.S("MaxTargetPts", "") + PXStore.S("DailyLossGuardPct", "");
        }

        // The simulated numbers of one plan. compute = false: only if they are known already. The careful case wins 2 trades in 100 less often and 1 payout in 5 is refused.
        public static Sim Plan(PXFirm f, bool compute)
        {
            string miss; PXCell[] c = PXRisk.Cells(f.SizeK, f.Firm, out miss);
            if (miss != null || f.MaxDrawdown <= 0) return null;
            string k = Key(f, c); Sim s;
            lock (done) if (done.TryGetValue(k, out s)) return s;
            if (!compute) return null;
            PXOptScore a = new PXOpt(f, 2.0, 0).Score(c, 20000, 70000000), b = new PXOpt(f, 2.0, -2).Score(c, 20000, 70000000);
            s = new Sim { Pass = a.Pass, Pass2 = b.Pass, Pay = a.PayoutUsd, Pay2 = 0.8 * b.PayoutUsd, Cost = f.EvalFee + a.Pass * f.ActivationFee, Cost2 = f.EvalFee + b.Pass * f.ActivationFee };
            lock (done) done[k] = s;
            return s;
        }

        // Firm plans you bought evals of; before the first one, the plans of your accounts.
        public static List<PXFirm> Plans()
        {
            lock (PXStore.Gate)
            {
                var n = PXStore.Ledger.Where(l => l.Type == "Eval fee").Select(l => l.Firm).Concat(PXBooks.Records.Where(c => c.Phase == "Eval" || c.PassedOn.Length > 0).Select(c => c.Firm)).Where(x => PXStore.FindFirm(x ?? "") != null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (n.Count == 0) n = PXStore.Accounts.Where(a => a.Enabled && PXStore.FindFirm(a.Firm ?? "") != null).Select(a => a.Firm).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return n.Select(PXStore.FindFirm).ToList();
            }
        }

        // Range the true pass rate is in with 90% confidence.
        public static void Range(int passed, int n, out double lo, out double hi)
        {
            if (n <= 0) { lo = 0; hi = 1; return; }
            double z = 1.645, p = (double)passed / n, d = 1 + z * z / n, m = (p + z * z / (2 * n)) / d, w = z * Math.Sqrt(p * (1 - p) / n + z * z / (4.0 * n * n)) / d;
            lo = Math.Max(0, m - w); hi = Math.Min(1, m + w);
        }

        public static string Verdict(int passed, int failed, double plan, double careful)
        {
            int n = passed + failed; double lo, hi; Range(passed, n, out lo, out hi);
            if (n < Enough) return n == 0 ? "No finished eval yet" : "Too early: " + n + " of " + Enough + " finished evals";
            return hi < careful ? "Below the careful plan: don't scale" : hi < plan ? "Below the plan: don't scale yet" : lo > plan ? "Better than the plan" : "Fits the plan so far";
        }

        static string Pct(double v) { return (v * 100).ToString("0", CultureInfo.InvariantCulture) + "%"; }
        static string Usd(double v) { return "$" + v.ToString("0.00", CultureInfo.InvariantCulture); }

        public static List<PXRealRow> Rows()
        {
            var res = new List<PXRealRow>(); int np = 0, nf = 0, nb = 0; double fees = 0, pays = 0, w = 0, p1 = 0, p2 = 0, a1 = 0, a2 = 0, c1 = 0, c2 = 0; bool all = true;
            foreach (PXFirm f in Plans())
            {
                int pa, fa, bought; double fee, pay; PXBooks.Ended(f.Firm, out pa, out fa);
                lock (PXStore.Gate)
                {
                    var l = PXStore.Ledger.Where(x => string.Equals(x.Firm, f.Firm, StringComparison.OrdinalIgnoreCase) && x.Type != "Data / platform fee" && x.Type != "Other cost").ToList();
                    bought = l.Count(x => x.Type == "Eval fee"); fee = l.Sum(x => x.FeeAmount); pay = l.Sum(x => x.PayoutAmount);
                }
                Sim s = Plan(f, false); double g = Math.Max(bought, pa + fa); if (g == 0) g = 0.0001;   // only the mix of plans matters here
                res.Add(Row(f.Firm, bought, pa, fa, fee, pay, s == null ? -1 : s.Pass, s == null ? 0 : s.Pass2, s == null || s.Cost <= 0 ? -1 : s.Pay / s.Cost, s == null || s.Cost2 <= 0 ? 0 : s.Pay2 / s.Cost2));
                if (s == null && Cannot(f)) res[res.Count - 1].Says = "Cannot be simulated: check its Risk & RR rows";
                if (s == null) all = false; else { w += g; p1 += g * s.Pass; p2 += g * s.Pass2; a1 += g * s.Pay; a2 += g * s.Pay2; c1 += g * s.Cost; c2 += g * s.Cost2; }
                np += pa; nf += fa; nb += bought; fees += fee; pays += pay;
            }
            if (res.Count > 1) res.Insert(0, Row("All plans", nb, np, nf, fees, pays, all && w > 0 ? p1 / w : -1, all && w > 0 ? p2 / w : 0, all && c1 > 0 ? a1 / c1 : -1, all && c2 > 0 ? a2 / c2 : 0));
            return res;
        }

        static PXRealRow Row(string name, int bought, int passed, int failed, double fee, double pay, double p, double p2, double b, double b2)
        {
            int n = passed + failed; double lo, hi; Range(passed, n, out lo, out hi);
            return new PXRealRow
            {
                Plan = name, Bought = bought, Ended = n + " (" + passed + " passed)", PassYou = n == 0 ? "-" : Pct((double)passed / n) + "  (" + Pct(lo) + " to " + Pct(hi) + ")", PassPlan = p < 0 ? "..." : Pct(p), PassCareful = p < 0 ? "..." : Pct(p2),
                BackYou = fee > 0 ? Usd(pay / fee) : "-", BackPlan = b < 0 ? "..." : Usd(b), BackCareful = b < 0 ? "..." : Usd(b2), Says = p < 0 ? "Simulating..." : Verdict(passed, failed, p, p2)
            };
        }
    }
    #endregion

    #region Risk by stage
    public class PXPlan
    {
        public string Stage = "", Why = "", Rule = "", Note = "";
        public int Qty;
        public double RiskUsd, WinUsd, StopPts, TgtPts, Rr, Buffer, PointValue, Aim, Cost;   // Aim = the win wanted, before rounding to ticks; Cost = cost of one contract used for it. RiskUsd, WinUsd and Rr are after costs
        public bool Exact;                                                       // the win must not be bigger than the best day either
        public bool Full;                                                        // a loss ends the account: the stop is past the drawdown floor
        public bool Ok { get { return Qty > 0; } }
        public string Short()
        {
            if (Qty <= 0) return "no trade: " + Note;
            return Qty + " @ stop " + StopPts + " / tgt " + TgtPts + " (risk $" + Math.Round(RiskUsd) + " to make $" + Math.Round(WinUsd) + ", RR " + Rr + ")";
        }
    }

    // What the payout cycle (or eval) of an account looks like so far. The engine fills it from the daily history.
    public class PXCycle { public int Wins; public double Best; }

    // One Risk & RR row as plain numbers.
    public struct PXCell { public int Mode; public double Risk, Stop, Target, UpTo, Rr; public int MaxQty; }   // Mode 0 = AllRoom, 1 = Usd, 2 = PctBuffer

    // The situation of one account. Need = eval profit required in total, consistency rule included. Goal > 0 = your own payout threshold.
    public struct PXSit { public bool Funded; public double Eq, Floor, DayStart, Start, Best, Need, Goal; public int Wins, Payouts; }

    public struct PXSize { public int Stage, Qty, Limit; public double Stop, Tgt, Risk, Win, Left, Aim; public bool Full, Exact; }   // Limit: 0 none, 1 size limit, 2 widest stop, 3 daily loss limit, 4 room used up, 5 waiting for days, 6 farthest target

    // Picks the stage and sizes the trade. The engine and the optimizer both use this one class, so they cannot disagree.
    public class PXSizer
    {
        public const double Tick = 0.25, MinStop = 6;
        public readonly PXFirm F;
        public readonly double Init, Pv, Cost, Dll, MaxStop, MaxTgt, Spent;
        public double WinCost;                       // cost of one contract used for the target: the account's real commission once a win has shown it
        readonly double[] caps, scaleAt; readonly int[] scaleQty;

        public PXSizer(PXFirm f, double init, double pointValue)
        {
            F = f; Init = init; Pv = pointValue;
            Cost = Math.Max(0, PXStore.D("CostPerMicro", 2.24)); MaxStop = Math.Max(MinStop, PXStore.D("MaxStopPts", 100)); MaxTgt = Math.Max(MinStop, PXStore.D("MaxTargetPts", 150));
            Dll = f.DailyLossLimit > 0 ? f.DailyLossLimit * Math.Max(0.1, PXStore.D("DailyLossGuardPct", 0.95) - 0.05) : 0;   // the stop is hit before the guard closes the trade
            WinCost = Cost;
            Spent = PXRisk.Spent(f);
            caps = new double[12]; for (int i = 0; i < caps.Length; i++) caps[i] = PXRisk.CapFor(f, i);
            var at = new List<double> { double.MinValue };
            foreach (string part in (f.FundedScaling ?? "").Split(';'))
            {
                double v; string[] kv = part.Split(':');
                if (kv.Length == 2 && double.TryParse(kv[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) at.Add(v);
            }
            scaleAt = at.OrderBy(x => x).ToArray();
            scaleQty = scaleAt.Select(x => PXRisk.ScaledMax(f, x)).ToArray();
        }

        // Smallest stop whose loss goes past the room, without counting on commission: sims charge none and firms differ.
        public static double StopPast(double room, int qty, double pv) { return (Math.Floor(room / qty / pv / Tick + 1e-6) + 1) * Tick; }

        public double Cap(int payouts) { return caps[Math.Min(Math.Max(0, payouts), caps.Length - 1)]; }
        int Scaled(double eod) { int q = 0; for (int i = 0; i < scaleAt.Length && eod >= scaleAt[i]; i++) q = scaleQty[i]; return q; }

        // Profit this payout cycle must reach before the largest payout can be requested, with the best day so far inside the consistency rule.
        public double CycleGoal(ref PXSit s)
        {
            double cons = F.ConsistencyPct > 0 ? s.Best * 100 / F.ConsistencyPct : 0;
            if (s.Goal > 0) return Math.Max(s.Goal, cons);
            double cap = Cap(s.Payouts), want = cap > 0 ? cap : F.PayoutMin, share = F.PayoutMaxPct > 0 ? F.PayoutMaxPct / 100 : 1;
            double g = F.PayoutPctOfTotal ? Init + want / share - s.Start : want / share;
            g = Math.Max(Math.Max(g, F.MinCycleProfit), Math.Max(Init + F.BufferAbove + want - s.Start, cons));
            return g > 0 ? g : 1;
        }

        // r = the four rows in the order of PXRisk.Stages. forced = a stage to use whatever the situation, or -1.
        public PXSize Size(PXCell[] r, ref PXSit s, int forced = -1)
        {
            var o = new PXSize(); double profit = s.Eq - s.Start, left, room = s.Eq - s.Floor;
            if (!s.Funded) { o.Stage = 0; left = s.Need - profit; }
            else
            {
                int st = s.Payouts > 0 ? 3 : 1;
                left = r[st].UpTo > 0 ? r[st].UpTo - (s.Eq - Init) : CycleGoal(ref s) - profit;
                bool build = left > 0.5 && (st == 3 ? F.WinDaysNeeded <= 0 || s.Wins < F.WinDaysNeeded : r[st].UpTo <= 0 || F.WinDaysNeeded <= 0 || s.Wins == 0);
                o.Stage = build ? st : 2;
            }
            if (forced >= 0) o.Stage = forced;
            o.Left = left;
            PXCell c = r[o.Stage];
            if (room < Spent || room <= 0) { o.Limit = 4; return o; }
            double dayLeft = Dll > 0 ? Dll - Math.Max(0, s.DayStart - s.Eq) : double.MaxValue;

            double risk = c.Mode == 0 ? room : Math.Min(room, c.Mode == 1 ? c.Risk : room * c.Risk), win;
            if (dayLeft < risk) { risk = dayLeft; o.Limit = 3; }
            if (dayLeft < room && room - risk < Spent && room > 3 * Spent) risk = room - 2 * Spent;   // the daily limit forbids losing it all today: leave enough for a last trade, not a few dollars
            if (risk <= 0) return o;
            double stop0 = c.Stop > 0 ? c.Stop : 50;
            if (o.Stage == 0 && left <= 0.5)
            {
                // target reached, the firm still wants trading days: the smallest trade there is
                o.Limit = 5; risk = Math.Min(risk, 15 * Pv + Cost); win = 15 * Pv - Cost; stop0 = 15;
            }
            else
            {
                win = c.Target > 0 ? c.Target : c.Rr > 0 ? risk * c.Rr : left;
                if (o.Stage != 2)
                {
                    if (left < win * 1.1) win = left;                           // no crumbs left for one more trade
                    win = Math.Max(win, Math.Max(20, s.Funded && F.WinDayMin > 0 ? F.WinDayMin + 10 : 0));
                }
                // a repeat of the best day must match it to the dollar: with a 50% consistency rule two equal days are enough, two almost equal ones are not
                if (o.Stage != 2 && s.Best > 0 && (s.Funded ? F.ConsistencyPct : F.EvalConsistencyPct) > 0 && Math.Abs(win - s.Best) < 0.03 * s.Best && left >= s.Best - 0.01) { win = s.Best; o.Exact = true; }
                if (win <= 0) win = 0.1 * F.MaxDrawdown;
                if (c.Mode == 0) risk = Math.Min(risk, 4 * win);              // never more than 4 x the target, so targets stay far enough away to trade
            }

            int max = F.MaxContracts > 0 ? F.MaxContracts : int.MaxValue;
            if (c.MaxQty > 0) max = Math.Min(max, c.MaxQty);
            int sc = s.Funded ? Scaled(s.DayStart - Init) : 0;
            if (sc > 0) max = Math.Min(max, sc);
            int q = (int)Math.Floor(risk / (stop0 * Pv + Cost) + 1e-9);
            if (q > max) { q = max; if (o.Limit == 0) o.Limit = 1; }
            if (q < 1) q = 1;
            double stop = Math.Floor(((risk / q - Cost) / Pv + 1e-9) / Tick) * Tick;   // the whole amount is at risk: fewer contracts = wider stop
            // everything is at risk, or a loss would leave too little for another trade: put the stop past the floor, so that a loss ends the account
            if (o.Limit != 5 && dayLeft >= room && (risk >= room - 0.01 || room - q * (Math.Min(stop, MaxStop) * Pv + 1.5 * Cost) < Spent))
            {
                int n = q; double past = StopPast(room, n, Pv);
                if (past > MaxStop && n < max) past = StopPast(room, ++n, Pv);        // one contract more instead of a stop wider than allowed
                if (past <= MaxStop || room - n * (MaxStop * Pv + 1.5 * Cost) < Spent) { q = n; stop = past; o.Full = true; }
            }
            if (stop > MaxStop && !o.Full) { stop = MaxStop; o.Limit = 2; }
            if (stop < MinStop) return o;
            double tgt = Math.Ceiling(((win / q + WinCost) / Pv - 0.002) / Tick) * Tick;   // 0.002: the real commission is known to the cent only
            o.Aim = win; o.Exact |= o.Stage != 2 && win == left && s.Best > 0 && (s.Funded ? F.ConsistencyPct : F.EvalConsistencyPct) > 0;
            if (tgt > MaxTgt && win > 1.05 * q * (MaxTgt * Pv - 1.5 * Cost)) { tgt = MaxTgt; o.Limit = 6;   // a target only a little too far away stays: a few dollars short would take another trade
                o.Exact = false; o.Aim = q * (tgt * Pv - WinCost); }
            o.Qty = q; o.Stop = stop; o.Tgt = Math.Max(tgt, 1); o.Risk = q * (stop * Pv + Cost); if (o.Full) o.Risk = Math.Min(o.Risk, room); o.Win = q * (o.Tgt * Pv - WinCost);
            return o;
        }
    }

    public static class PXRisk
    {
        public static readonly string[] Stages = { "EVAL", "FUNDED_BUILD", "FUNDED_WIN_DAYS", "FUNDED_REBUILD" };

        // Best rows for the all-in plan: full room at risk, entries like a coin flip after $2.24 per micro, one trade per account a day,
        // first funded target at most 1.5 x the risk (small bankroll). Found with PXOpt on 2026-12-29; the five plans of the Google Sheet
        // hold the sheet's numbers. "plan|eval win|build win,up to|win day risk,win|rebuild win,up to" in $; 0 = not used.
        static readonly string[] AllInRows =
        {
            "Lucid Flex 25K|625|0,1500|330,110|0,2000",
            "Lucid Flex 50K|1500|0,3000|480,160|0,4000",
            "Lucid Flex 100K|3000|0,4500|840,210|0,4500",
            "Lucid Flex 150K|4500|0,6750|1040,260|0,4500",
            "Lucid Pro 25K|1250|840,0|100,50|500,0",
            "Lucid Pro 50K|3000|1640,0|200,100|834,0",
            "Lucid Pro 100K|6000|2400,0|300,150|1000,0",
            "Lucid Pro 150K|9000|3150,0|440,220|1350,0",
            "Tradeify Select Flex 25K|500|0,1500|165,110|0,2500",
            "Tradeify Select Flex 50K|1000|0,3000|480,160|0,4000",
            "Tradeify Select Flex 100K|2000|0,4500|210,210|0,6000",
            "Tradeify Select Flex 150K|3000|0,6750|1040,260|0,6750",
            "Tradeify Growth Gauntlet 25K|1500|800,0|100,50|334,0",
            "Tradeify Growth Gauntlet 50K|3000|1600,0|200,100|600,0",
            "Tradeify Growth Gauntlet 100K|6000|2450,0|360,180|667,0",
            "Tradeify Growth Gauntlet 150K|9000|3500,0|500,250|834,0",
            "MFFU Rapid 25K|750|0,1600|100,50|0,4100",
            "MFFU Rapid 50K|1500|0,3100|200,100|0,8100",
            "MFFU Rapid 100K|3000|0,4600|300,150|0,12100",
            "MFFU Rapid 150K|4500|0,6850|440,220|0,18100",
            "MFFU Rapid EOD 25K|375|0,1600|100,50|0,3600",
            "MFFU Rapid EOD 50K|750|0,3100|200,100|0,8100",
            "MFFU Pro 50K|1500|0,3100|200,100|0,4100",
            "MFFU Pro 100K|3000|0,4600|300,150|0,6100",
            "MFFU Pro 150K|4500|0,6850|440,220|0,9100",
            "MFFU Builder 25K|1500|800,0|200,50|300,0",
            "MFFU Builder 50K|3000|1200,0|400,100|667,0",
            "MFFU Builder 100K|6000|2034,0|600,150|1000,0",
            "MFFU Builder 150K|9000|2700,0|880,220|1350,0",
            "FundedNext Flex 50K|834|0,2250|840,210|0,3750",
            "FundedNext Flex 100K|1667|0,3750|840,210|0,6250",
            "FundedNext Flex 150K|2667|0,6000|1040,260|0,10000",
            "FundedNext Rapid Pro 25K|1500|200,0|100,50|200,0",
            "FundedNext Rapid Pro 50K|3000|400,0|200,100|334,0",
            "FundedNext Rapid Pro 100K|5000|500,0|240,120|500,0",
            "FundedNext Rapid Daily 25K|1500|670,1500|100,50|0,1850",
            "FundedNext Rapid Daily 50K|3000|1350,3000|200,100|0,3100",
            "FundedNext Rapid Daily 100K|5000|1690,3750|240,120|0,4475",
            "FTMO Pro 50K|1500|1350,4500|840,210|0,1500",
            "FTMO Pro 100K|3000|2020,6750|1240,310|0,2250",
            "FTMO Pro 150K|4500|2700,9000|2040,510|0,1500",
            "FTMO Growth 50K|1000|0,3000|640,160|0,6000",
            "FTMO Growth 100K|2000|0,4500|465,310|0,7500",
            "FTMO Growth 150K|3000|0,6750|920,460|0,11250",
            "Apex EOD 25K|1500|600,0|440,110|250,0",
            "Apex EOD 50K|3000|1200,0|780,260|600,0",
            "Apex EOD 100K|6000|1800,0|1240,310|900,0",
            "Apex EOD 150K|9000|2400,0|1080,360|1200,0",
            "Apex Intraday 25K|1500|1050,0|165,110|500,0",
            "Apex Intraday 50K|3000|1600,0|210,210|1000,0",
            "Apex Intraday 100K|6000|2400,0|260,260|1250,0",
            "Apex Intraday 150K|9000|3300,0|465,310|1500,0",
            "TPT Intraday 25K|750|0,1500|100,50|0,4000",
            "TPT Intraday 50K|1500|0,3000|200,100|0,8000",
            "TPT Intraday 150K|4500|0,6750|440,220|0,18000",
            "TPT Classic 25K|750|0,1500|100,50|0,4000",
            "TPT Classic 50K|1500|0,3000|200,100|0,8000",
            "TPT Classic 150K|4500|0,6750|440,220|0,18000",
            "TPT EOD 25K|750|670,1500|100,50|0,2500",
            "TPT EOD 50K|1500|1350,3000|200,100|0,5000",
            "TPT EOD 150K|4500|3380,6750|440,220|0,11250",
            "TradeDay Fast Pass 25K|750|700,0|220,110|250,0",
            "TradeDay Fast Pass 50K|1500|1400,0|160,160|600,0",
            "TradeDay Fast Pass 100K|2000|2100,0|840,210|313,0",
            "TradeDay Fast Pass 150K|3000|2700,0|780,260|375,0",
            "TradeDay Quick Pay 25K|375|0,500|100,50|0,500",
            "TradeDay Quick Pay 50K|750|0,1000|200,100|0,1000",
            "TradeDay Quick Pay 100K|1500|0,1500|300,150|0,1500",
            "TradeDay Quick Pay 150K|2250|0,2250|440,220|0,2250",
            "BluSky Orbit 50K|3000|1600,0|200,100|667,0",
            "BluSky Orbit 100K|6000|2100,0|300,150|500,0",
            "BluSky Orbit 150K|9000|3150,0|440,220|750,0",
            "Bulenox Momentum 25K|1500|700,0|330,110|300,0",
            "Bulenox Momentum 100K|6000|1834,0|840,210|625,0",
        };

        public static List<PXRiskRule> DefaultRules()
        {
            var l = new List<PXRiskRule>();
            foreach (string line in AllInRows)
            {
                string[] p = line.Split('|');
                int k = int.Parse(p[0].Substring(p[0].LastIndexOf(' ') + 1).TrimEnd('K'), CultureInfo.InvariantCulture);
                Func<int, int, double> v = (i, j) => { string[] x = p[i].Split(','); return j < x.Length ? double.Parse(x[j], CultureInfo.InvariantCulture) : 0; };
                l.AddRange(Rows(p[0], k, v(1, 0), v(2, 0), v(2, 1), v(3, 0), v(3, 1), v(4, 0), v(4, 1), 50, "best found 2026-12-29, small bankroll"));
            }
            // any other firm plan, until you run the optimizer for it
            l.Add(new PXRiskRule { Stage = "EVAL", SizeK = 50, RiskMode = "AllRoom", StopPts = 50, Rr = 1, Notes = "any other firm plan: run the optimizer for it" });
            l.Add(new PXRiskRule { Stage = "FUNDED_BUILD", SizeK = 50, RiskMode = "AllRoom", StopPts = 50, Rr = 1.5, Notes = "any other firm plan" });
            l.Add(new PXRiskRule { Stage = "FUNDED_WIN_DAYS", SizeK = 50, RiskMode = "PctBuffer", RiskValue = 0.2, StopPts = 50, Rr = 0.4, Notes = "any other firm plan" });
            l.Add(new PXRiskRule { Stage = "FUNDED_REBUILD", SizeK = 50, RiskMode = "AllRoom", StopPts = 50, Rr = 1, Notes = "any other firm plan" });
            return l;
        }

        // The four rows of one firm plan.
        public static List<PXRiskRule> Rows(string firm, int k, double evalWin, double buildWin, double buildTo, double dayRisk, double dayWin, double reWin, double reTo, double stop, string note)
        {
            return new List<PXRiskRule>
            {
                new PXRiskRule { Stage = Stages[0], Firm = firm, SizeK = k, RiskMode = "AllRoom", StopPts = stop, TargetUsd = evalWin, Rr = 0, Notes = note },
                new PXRiskRule { Stage = Stages[1], Firm = firm, SizeK = k, RiskMode = "AllRoom", StopPts = stop, TargetUsd = buildWin, UpToUsd = buildTo, Rr = 0, Notes = note },
                new PXRiskRule { Stage = Stages[2], Firm = firm, SizeK = k, RiskMode = "Usd", RiskValue = dayRisk, StopPts = stop, TargetUsd = dayWin, Rr = 0, Notes = note },
                new PXRiskRule { Stage = Stages[3], Firm = firm, SizeK = k, RiskMode = "AllRoom", StopPts = stop, TargetUsd = reWin, UpToUsd = reTo, Rr = 0, Notes = note }
            };
        }

        // Stage names of v20 and older -> now.
        public static string NewStage(string s)
        {
            string x = (s ?? "").Trim().ToUpperInvariant();
            if (x.Length == 0 || Stages.Contains(x)) return x;
            if (x.StartsWith("EVAL")) return "EVAL";
            return x.StartsWith("FUNDED_AFTER") || x == "FUNDED_LOW_BUFFER" ? "FUNDED_REBUILD" : x.StartsWith("FUNDED") ? "FUNDED_BUILD" : "";
        }

        // Less room than this to the floor is not worth a trade: what a full-risk loss leaves behind when costs were a little lower than planned.
        public static double Spent(PXFirm f) { return f == null ? 0 : 0.03 * f.MaxDrawdown; }

        // What the firm's own rules say about risking the whole drawdown and buying many evals (read 2026-12-29).
        public static string AllInNote(string company)
        {
            switch ((company ?? "").Trim())
            {
                case "Lucid": return "OK: no rule against it found (Lucid alone decides what is prohibited)";
                case "BluSky": return "ASK FIRST: no rule found on its own pages, but a review site says it bans account cycling";
                case "Bulenox": return "OK: no rule against it found";
                case "MFFU": return "CONFLICT: terms ask for consistent position sizes, payouts can be refused";
                case "Tradeify": return "CONFLICT: funded agreement asks for consistent size, stops and targets";
                case "FundedNext": return "BANNED: no buying multiple challenges to pass by chance";
                case "FTMO": return "BANNED: overleveraging, one-sided bets and account rolling";
                case "TradeDay": return "CONFLICT: acts on gambling-type behavior, large single wins are reviewed";
                case "Apex": return "BANNED: no cycling through discounted evals";
                case "TPT": return "NOT CHECKED: read its rules on all-in trades first";
                default: return "NOT CHECKED";
            }
        }

        public static double InitialBalance(PXAccount a) { return a.InitialBalance > 0 ? a.InitialBalance : a.SizeK * 1000.0; }

        // Drawdown type in force: funded accounts can differ (MFFU Rapid: EOD in eval, intraday trailing when funded).
        public static string DdType(PXAccount a, PXFirm f)
        {
            bool funded = "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase);
            return funded && !string.IsNullOrWhiteSpace(f.FundedDrawdownType) ? f.FundedDrawdownType.Trim() : (f.DrawdownType ?? "EOD");
        }

        // Drawdown floor: trails the peak and stops at InitialBalance + LockAbove; Static = initial - max drawdown.
        // Firms with PayoutLocksFloor put the floor at the lock level from the first payout on.
        public static double Floor(PXAccount a, PXFirm f, double peak)
        {
            bool funded = "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase);
            double init = InitialBalance(a), lockLvl = init + (funded || f.EvalLockAbove <= 0 ? f.LockAbove : f.EvalLockAbove);
            if (DdType(a, f).Equals("Static", StringComparison.OrdinalIgnoreCase)) return init - f.MaxDrawdown;
            double floor = Math.Min(peak - f.MaxDrawdown, lockLvl);
            if (f.PayoutLocksFloor && a.PayoutsTaken >= 1 && funded) floor = Math.Max(floor, lockLvl);
            return floor;
        }

        // Funded contract limit from FundedScaling and end-of-day profit (0 = no limit).
        public static int ScaledMax(PXFirm f, double eodProfit)
        {
            if (f == null || string.IsNullOrWhiteSpace(f.FundedScaling)) return 0;
            int max = 0;
            foreach (string part in f.FundedScaling.Split(';'))
            {
                string[] kv = part.Split(':');
                int q; double at;
                if (kv.Length == 1 && int.TryParse(kv[0].Trim(), out q)) max = q;
                else if (kv.Length == 2 && double.TryParse(kv[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out at) && int.TryParse(kv[1].Trim(), out q) && eodProfit >= at) max = q;
            }
            return max;
        }

        // Largest payout the firm allows for the next payout (0 = no cap). PayoutCaps lists them by payout number, the last one repeats.
        public static double CapFor(PXFirm f, int payoutsTaken)
        {
            if (f == null) return 0;
            if (string.IsNullOrWhiteSpace(f.PayoutCaps)) return f.PayoutCap;
            string[] p = f.PayoutCaps.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            double v;
            return p.Length > 0 && double.TryParse(p[Math.Min(Math.Max(0, payoutsTaken), p.Length - 1)].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) ? v : f.PayoutCap;
        }

        // The eval or payout cycle so far, set by the engine from the daily history.
        static readonly Dictionary<string, PXCycle> cycles = new Dictionary<string, PXCycle>(StringComparer.OrdinalIgnoreCase);
        public static void SetCycle(string account, int wins, double best) { lock (cycles) cycles[account ?? ""] = new PXCycle { Wins = wins, Best = best }; }
        static PXCycle Cycle(string account) { PXCycle c; lock (cycles) return cycles.TryGetValue(account ?? "", out c) ? c : new PXCycle(); }

        // What one contract really costs on this account for a whole trade: as charged on its last trade, else seen in its last wins at the
        // target (trades of older versions), else the most charged lately on your other accounts at the same company. -1 = not known yet.
        public static double RealCost(string account, string firm, double pv)
        {
            double most = -1, other = -1, guess = Math.Max(0, PXStore.D("CostPerMicro", 2.24)); int seen = 0, seenOther = 0; bool sim = PXBooks.IsSim(account);
            PXFirm f = PXStore.FindFirm(firm);
            lock (PXStore.Gate)
                for (int i = PXStore.Trades.Count - 1; i >= 0; i--)
                {
                    PXTrade t = PXStore.Trades[i];
                    if (!string.Equals(t.Account, account, StringComparison.OrdinalIgnoreCase))
                    {
                        if (t.Cost < 0 || seenOther >= 10 || f == null || PXBooks.IsSim(t.Account) != sim) continue;
                        PXFirm g = PXStore.FindFirm(t.Firm);
                        if (g != null && g.Company == f.Company) { seenOther++; other = Math.Max(other, t.Cost); }
                        continue;
                    }
                    if (t.Cost >= 0) return seen > 0 ? Math.Max(most, t.Cost) : t.Cost;
                    if (seen >= 5 || t.Pnl <= 0 || t.Qty <= 0 || t.TgtPts <= 0) continue;
                    double c = t.TgtPts * pv - t.Pnl / t.Qty;
                    if (c < -0.01 || c > Math.Max(4, 2 * guess)) continue;   // closed by hand, or filled better than the target
                    seen++; most = Math.Max(most, Math.Max(0, c));
                }
            return most >= 0 ? most : other;
        }

        // Target prices that bring in the wanted dollars after costs, from the real average fill (which can lie between two ticks).
        // exact = not a tick more than needed: some contracts then get their target one tick further (px2, q2) than the others (px1, q1).
        public static void Targets(int dir, double fill, int qty, double pv, double aim, double cost, bool exact, out double px1, out int q1, out double px2, out int q2)
        {
            const double T = PXSizer.Tick;
            double sum = qty * fill / T + dir * (aim + qty * cost) / (pv * T);           // all target prices added up, in ticks
            sum = dir > 0 ? Math.Ceiling(sum - 0.02) : Math.Floor(sum + 0.02);           // 0.02 = one cent: balances are kept in cents
            double low = Math.Floor(sum / qty + 1e-9); int more = (int)Math.Round(sum - low * qty);
            px1 = low * T; q1 = qty; px2 = 0; q2 = 0;
            if (more <= 0) return;
            if (exact) { q1 = qty - more; px2 = px1 + T; q2 = more; }
            else if (dir > 0) px1 += T;
        }

        // The share of the profit one day may make up when an eval is judged. Lucid adds a cushion to Flex with the 50% add-on: 52% in every
        // example on its page "LucidFlex Consistency Percentage" (read 2026-12-29). U7 still aims for 50%.
        public static double PassPct(PXFirm f) { return f.Company == "Lucid" && f.Plan == "Flex" && f.EvalConsistencyPct == 50 ? 52 : f.EvalConsistencyPct; }

        static bool IsFunded(PXAccount a) { return "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase); }

        static PXSit Sit(PXAccount a, PXFirm f, double eq, double floor, double dayStart)
        {
            PXCycle c = Cycle(a.Account); bool fu = IsFunded(a);
            return new PXSit { Funded = fu, Eq = eq, Floor = floor, DayStart = dayStart, Start = a.StartBalance, Best = c.Best, Wins = c.Wins, Payouts = a.PayoutsTaken,
                Need = fu ? 0 : PXStore.TargetFor(a, f), Goal = a.PayoutThreshold };
        }

        // Profit the account must make before the payout you want (per cycle).
        public static double PayoutGoal(PXAccount a, PXFirm f)
        {
            if (f == null) return a.PayoutThreshold > 0 ? a.PayoutThreshold : 1000;
            PXSit s = Sit(a, f, a.StartBalance, 0, a.StartBalance);
            return new PXSizer(f, InitialBalance(a), 2).CycleGoal(ref s);
        }

        // Best row for a stage: rows for this firm plan first, then rows for any firm, then the nearest size.
        public static PXRiskRule FindRule(string stage, int sizeK, string firm)
        {
            lock (PXStore.Gate)
            {
                PXRiskRule best = null; bool bestOwn = false;
                foreach (PXRiskRule r in PXStore.Rules)
                {
                    if (r.Stage == null || !r.Stage.Trim().Equals(stage, StringComparison.OrdinalIgnoreCase)) continue;
                    bool any = string.IsNullOrWhiteSpace(r.Firm), own = !any && r.Firm.Trim().Equals((firm ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
                    if (!any && !own) continue;
                    if (best == null || (own && !bestOwn) || (own == bestOwn && Math.Abs(r.SizeK - sizeK) < Math.Abs(best.SizeK - sizeK))) { best = r; bestOwn = own; }
                }
                return best;
            }
        }

        public static PXCell Cell(PXRiskRule r)
        {
            string m = (r.RiskMode ?? "").Trim();
            return new PXCell { Mode = m.Equals("Usd", StringComparison.OrdinalIgnoreCase) ? 1 : m.Equals("PctBuffer", StringComparison.OrdinalIgnoreCase) ? 2 : 0,
                Risk = r.RiskValue, Stop = r.StopPts, Target = r.TargetUsd, UpTo = r.UpToUsd, Rr = r.Rr, MaxQty = r.MaxQty };
        }

        // The four rows in force for a firm plan. missing = the stage without a row, or null.
        public static PXCell[] Cells(int sizeK, string firm, out string missing)
        {
            var c = new PXCell[Stages.Length]; missing = null;
            for (int i = 0; i < c.Length; i++)
            {
                PXRiskRule r = FindRule(Stages[i], sizeK, firm);
                if (r == null) missing = Stages[i]; else c[i] = Cell(r);
            }
            return c;
        }

        // The strategy's stop in points (0 = none: the Stop column of the rows). The engine sets it from the last days' ranges.
        public static double StrategyRange;
        public static double StrategyStop()
        {
            double p = PXStore.D("StopRangePct", 0.15);
            if (StrategyRange <= 0 || p <= 0 || PXEngine.AlertRule == "Off") return 0;
            return Math.Max(PXSizer.MinStop, Math.Min(StrategyRange * p, Math.Max(PXSizer.MinStop, PXStore.D("MaxStopPts", 100))));
        }
        static PXCell[] WithStop(PXCell[] c)
        {
            double s = StrategyStop();
            if (s <= 0) return c;
            c = (PXCell[])c.Clone();
            for (int i = 0; i < c.Length; i++) c[i].Stop = s;
            return c;
        }

        // The full decision for one account: stage -> rule -> risk $, target $, size, stop and target. Used by the engine, the Next up panel and Preview.
        public static PXPlan Plan(PXAccount a, PXFirm f, double eq, double floor, double dayStart, double pv)
        {
            var p = new PXPlan { PointValue = pv, Buffer = eq - floor };
            if (pv <= 0) { p.Note = "no point value"; return p; }
            string miss; PXCell[] cells = Cells(a.SizeK, a.Firm, out miss);
            if (miss != null) { p.Stage = miss; p.Note = "no Risk & RR row for " + miss; return p; }
            var z = new PXSizer(f, InitialBalance(a), pv);
            double real = RealCost(a.Account, a.Firm, pv); if (real >= 0) z.WinCost = real;
            PXSit s = Sit(a, f, eq, floor, dayStart);
            int forced = Array.IndexOf(Stages, NewStage(a.ForceStage));
            PXSize o = z.Size(WithStop(cells), ref s, forced);
            p.Stage = Stages[o.Stage];
            PXRiskRule r = FindRule(p.Stage, a.SizeK, a.Firm);
            p.Rule = p.Stage + " " + (string.IsNullOrWhiteSpace(r.Firm) ? "any firm" : r.Firm.Trim());
            double profit = eq - a.StartBalance;
            if (forced >= 0) p.Why = "forced on Accounts tab";
            else if (!s.Funded) p.Why = "eval profit $" + profit.ToString("F0") + " of $" + s.Need.ToString("F0");
            else if (o.Stage == 2) p.Why = "collecting winning days" + (f.WinDaysNeeded > 0 ? ", " + s.Wins + " of " + f.WinDaysNeeded : "") + ", profit $" + (eq - z.Init).ToString("F0");
            else p.Why = (o.Stage == 1 ? "building the first payout" : "rebuilding after payout " + a.PayoutsTaken) + ", $" + Math.Max(0, o.Left).ToString("F0") + " to go";
            switch (o.Limit)
            {
                case 1: p.Note = "the firm's size limit is " + o.Qty + ", so the stop is wider"; break;
                case 2: p.Note = "stop held at MaxStopPts, so not the whole amount is at risk"; break;
                case 3: p.Note = "risk held under the daily loss limit"; break;
                case 4: p.Note = "only $" + p.Buffer.ToString("F0") + " of room left: this account is used up"; break;
                case 5: p.Note = "target reached, waiting for trading days: smallest trade"; break;
                case 6: p.Note = "target held at MaxTargetPts, so it takes more than one win"; break;
            }
            if (o.Qty < 1) { if (p.Note.Length == 0) p.Note = "too little room for one contract"; return p; }
            p.Qty = o.Qty; p.StopPts = o.Stop; p.TgtPts = o.Tgt; p.RiskUsd = o.Risk; p.WinUsd = o.Win; p.Full = o.Full; p.Exact = o.Exact; p.Aim = o.Aim; p.Cost = z.WinCost; p.Rr = Math.Round(o.Win / o.Risk, 2);
            return p;
        }

        // One row as a typical trade, for the table: a fresh account, or for a rebuild the balance the first payout leaves.
        public static string Example(PXFirm f, PXCell[] c, int stage)
        {
            if (f == null || f.MaxDrawdown <= 0) return "";
            var z = new PXSizer(f, f.SizeK * 1000.0, 2);
            var s = new PXSit { Funded = stage > 0, Start = z.Init, Eq = z.Init, Need = f.ProfitTarget > 0 ? f.ProfitTarget : f.SizeK * 60.0 };
            double lockAt = z.Init + f.LockAbove;
            if (stage >= 2)
            {
                double top = c[1].UpTo > 0 ? c[1].UpTo : z.CycleGoal(ref s), share = f.PayoutMaxPct > 0 ? f.PayoutMaxPct / 100 : 1, cap = z.Cap(0);
                double take = Math.Min(top * share, top - f.BufferAbove); if (cap > 0) take = Math.Min(take, cap);
                if (stage == 3) { s.Payouts = 1; s.Eq = s.Start = z.Init + Math.Max(0, top - Math.Max(0, take)); } else s.Eq = z.Init + top;
            }
            s.DayStart = s.Eq; s.Floor = Math.Min(s.Eq - f.MaxDrawdown, lockAt);
            if (stage == 3) s.Floor = f.PayoutLocksFloor ? lockAt : Math.Min(lockAt, z.Init + (c[1].UpTo > 0 ? c[1].UpTo : z.CycleGoal(ref s)) - f.MaxDrawdown);
            PXSize o = z.Size(WithStop(c), ref s, stage);
            return o.Qty < 1 ? (stage == 3 ? "none: the largest payout empties the account, request less to keep trading it" : "") : o.Qty + " MNQ, risk $" + o.Risk.ToString("N0", CultureInfo.InvariantCulture) + " to make $" + o.Win.ToString("N0", CultureInfo.InvariantCulture) + " (RR " + (o.Win / o.Risk).ToString("0.00", CultureInfo.InvariantCulture) + "), stop " + o.Stop.ToString(CultureInfo.InvariantCulture) + ", target " + o.Tgt.ToString(CultureInfo.InvariantCulture);
        }
    }
    #endregion

    #region Risk and RR optimizer
    // Finds the all-in plan's best numbers for ONE firm plan: how much each eval trade should make, how far to push a new funded account,
    // the winning-day trade, and how to rebuild after a payout. Every trade that builds profit risks the whole room to the floor.
    // It plays thousands of accounts under the firm's rules with U7's own sizing (PXSizer), one trade per account a day.
    // Entries are a coin flip after costs, moved by the win-rate points you type.
    public class PXOptRow
    {
        public string Firm { get; set; }
        public string Stage { get; set; }
        public string Now { get; set; }
        public string Best { get; set; }
        public PXRiskRule Rule;                      // what Apply saves (field, so the grid does not show it)
    }

    public class PXOptScore
    {
        public double Pass, PaidShare, Payouts, PayoutUsd, Net, NetSe, Days;   // per eval bought
        public double PerDay { get { return Days > 0 ? Net / Days : 0; } }     // per trading day that an account slot is in use
    }

    public class PXOptResult
    {
        public string Firm = "", Error = "", AllIn = "";
        public PXOptScore Now, Best;
        public bool Better;
        public PXCell[] Cells;
        public List<PXOptRow> Rows = new List<PXOptRow>();
    }

    public class PXOpt
    {
        public static readonly string[] Aims = { "Small bankroll (first funded RR up to 1.5)", "Most $ per eval", "Most $ per account slot a day" };

        // small random number generator: new Random(seed) gives related numbers for neighbouring seeds, this does not
        public struct Rnd
        {
            ulong s;
            public Rnd(int seed) { unchecked { s = ((ulong)seed + 0x1234567UL) * 0xD6E8FEB86659FD93UL; s = (s ^ (s >> 32)) * 0xD6E8FEB86659FD93UL; s ^= s >> 32; } }   // mixed, or seed n + 1 would replay seed n one step later
            public double NextDouble()
            {
                unchecked
                {
                    s += 0x9E3779B97F4A7C15UL; ulong z = s;
                    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL; z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL; z ^= z >> 31;
                    return (z >> 11) * (1.0 / (1UL << 53));
                }
            }
        }

        readonly PXFirm f;
        readonly PXSizer z;
        readonly double init, edge, dd, review;
        readonly bool trailEval, trailFunded, staticEval, staticFunded;
        readonly int evalDays, fundedDays, maxPayouts;
        public volatile bool Cancel;
        public volatile int DonePct;

        // edgePoints: win rate against a coin flip, in percentage points (0 = fair, -2 = wins 2 trades in 100 less often)
        public PXOpt(PXFirm firm, double pointValue, double edgePoints)
        {
            f = firm; init = firm.SizeK * 1000.0; edge = edgePoints / 100; dd = f.MaxDrawdown; z = new PXSizer(f, init, pointValue);
            evalDays = Math.Max(1, PXStore.I("OptEvalDays", 20)); fundedDays = Math.Max(1, PXStore.I("OptFundedDays", 100));
            maxPayouts = f.MaxPayouts > 0 ? f.MaxPayouts : 5;   // no limit: count five, firms tend to step in after that
            review = f.Company == "BluSky" ? (f.SizeK <= 50 ? 10000 : f.SizeK <= 100 ? 12500 : 15000) : f.Company == "TradeDay" && f.Plan == "Quick Pay" ? 10000 : 0;   // total profit at which the firm stops the account for a live review
            var e = new PXAccount { State = "Eval", SizeK = f.SizeK }; var u = new PXAccount { State = "Funded", SizeK = f.SizeK };
            trailEval = PXRisk.DdType(e, f).Equals("Trailing", StringComparison.OrdinalIgnoreCase); staticEval = PXRisk.DdType(e, f).Equals("Static", StringComparison.OrdinalIgnoreCase);
            trailFunded = PXRisk.DdType(u, f).Equals("Trailing", StringComparison.OrdinalIgnoreCase); staticFunded = PXRisk.DdType(u, f).Equals("Static", StringComparison.OrdinalIgnoreCase);
        }

        // One trade on a random walk. False = the account is gone.
        bool Trade(ref PXSize o, double room, double u, bool trailing, double lockAt, ref double eq, ref double peak)
        {
            double pv = z.Pv, cost = o.Qty * z.Cost, L = o.Qty * o.Stop * pv, W = o.Qty * o.Tgt * pv;
            if (o.Full) L = Math.Min(L, Math.Max(pv * PXSizer.Tick, room - cost));   // the firm closes the account at the floor, commission included, before the stop is hit
            if (!trailing)
            {
                eq += u < L / (L + W) + edge ? W - cost : -L - cost;
                return true;
            }
            // intraday trailing: open profit pulls the floor up, so a pullback can end the account before the stop or the target.
            // From 0 to a the stop is the nearest exit, from a to b the floor trails dd behind, after b it is locked.
            double a = Math.Max(peak - eq, dd - L), b = lockAt + dd - eq;
            if (b < a) { a = double.MaxValue; b = double.MaxValue; }
            double h = Math.Log((Math.Min(W, a) + L) / L);
            if (W > a) h += (Math.Min(W, b) - a) / dd;
            if (W > b) h += Math.Log((W - b + dd) / dd);
            double win = Math.Exp(-h), p = Math.Max(0, Math.Min(1, win + edge));
            if (u < p) { eq += W; if (eq > peak) peak = eq; eq -= cost; return true; }
            double t = -Math.Log(win + (u - p) / (1 - p) * (1 - win)), top;   // how far it went into profit first
            double ha = a == double.MaxValue ? double.MaxValue : Math.Log((a + L) / L);
            if (t > ha) return false;                                          // the trailing floor caught it
            top = L * Math.Exp(t) - L;
            if (eq + top > peak) peak = eq + top;
            eq -= L + cost;
            return true;
        }

        double Floor(bool fixedFloor, double peak, double lockAt, bool locked)
        {
            if (fixedFloor) return init - dd;
            double fl = Math.Min(peak - dd, lockAt);
            return locked ? Math.Max(fl, lockAt) : fl;
        }

        bool Eval(PXCell[] r, ref Rnd rng, out int days)
        {
            double eq = init, peak = init, best = 0, target = f.ProfitTarget > 0 ? f.ProfitTarget : f.SizeK * 60.0, lockAt = init + (f.EvalLockAbove > 0 ? f.EvalLockAbove : f.LockAbove), cons = f.EvalConsistencyPct;
            var s = new PXSit { Start = init };
            for (days = 0; days < evalDays; )
            {
                double need = cons > 0 ? Math.Max(target, best * 100 / cons) : target, fl = Floor(staticEval, peak, lockAt, false), day0 = eq;
                s.Eq = s.DayStart = eq; s.Floor = fl; s.Need = need;
                PXSize o = z.Size(r, ref s);
                if (o.Qty < 1) return false;
                days++;
                if (!Trade(ref o, s.Eq - s.Floor, rng.NextDouble(), trailEval, lockAt, ref eq, ref peak)) return false;
                if (eq - Floor(staticEval, peak, lockAt, false) < z.Spent) return false;
                best = Math.Max(best, eq - day0);
                if (!trailEval && eq > peak) peak = eq;
                if (eq - init >= (cons > 0 ? Math.Max(target, best * 100 / cons) : target) - 0.01 && days >= f.EvalMinDays) return true;
            }
            return false;
        }

        // Money paid out to you, after the split.
        double Funded(PXCell[] r, ref Rnd rng, out int days, out int payouts)
        {
            double eq = init, peak = init, start = init, best = 0, paid = 0, gross = 0, lockAt = init + f.LockAbove;
            double split = f.SplitPct > 0 ? f.SplitPct / 100 : 1;
            int wins = 0; payouts = 0;
            var s = new PXSit { Funded = true };
            for (days = 0; days < fundedDays; )
            {
                double day0 = eq; bool locked = f.PayoutLocksFloor && payouts > 0;
                s.Eq = s.DayStart = eq; s.Start = start; s.Floor = Floor(staticFunded, peak, lockAt, locked); s.Best = best; s.Wins = wins; s.Payouts = payouts;
                PXSize o = z.Size(r, ref s);
                if (o.Qty < 1) return paid;
                days++;
                if (!Trade(ref o, s.Eq - s.Floor, rng.NextDouble(), trailFunded, lockAt, ref eq, ref peak)) return paid;
                if (eq - Floor(staticFunded, peak, lockAt, locked) < z.Spent) return paid;
                double pnl = eq - day0;
                if (pnl > best) best = pnl;
                if (pnl > 0 && pnl >= f.WinDayMin) wins++;
                if (!trailFunded && eq > peak) peak = eq;
                if (review > 0 && eq - init + gross >= review) return paid;
                double take;
                if (wins >= f.WinDaysNeeded && PXPayout.Amount(f, z.Cap(payouts), eq - start, eq - init, best, out take))
                {
                    paid += take * split; gross += take; payouts++; eq -= take; start = eq; best = 0; wins = 0;
                    if (payouts >= maxPayouts || eq - Floor(staticFunded, peak, lockAt, f.PayoutLocksFloor) < z.Spent) return paid;
                }
            }
            return paid;
        }

        // average payout minus what the days cost; every candidate sees the same random numbers, so differences are real
        double FundedValue(PXCell[] r, int sims, int seed, double dayCost)
        {
            double sum = 0; int t, p;
            for (int i = 0; i < sims; i++) { var g = new Rnd(seed + i); sum += Funded(r, ref g, out t, out p) - dayCost * t; }
            return sum / sims;
        }

        double EvalValue(PXCell[] r, int sims, int seed, double dayCost, double worth)
        {
            double sum = 0; int t;
            for (int i = 0; i < sims; i++) { var g = new Rnd(seed + i); if (Eval(r, ref g, out t)) sum += worth; sum -= dayCost * t; }
            return sum / sims;
        }

        public PXOptScore Score(PXCell[] r, int sims, int seed)
        {
            var o = new PXOptScore(); int pass = 0, paidN = 0; double pay = 0, pays = 0, tr = 0, net = 0, net2 = 0;
            for (int i = 0; i < sims; i++)
            {
                var g = new Rnd(seed + i); int t, p = 0, t2 = 0; double money = -f.EvalFee;
                if (Eval(r, ref g, out t))
                {
                    pass++; double m = Funded(r, ref g, out t2, out p);
                    if (p > 0) paidN++;
                    pays += p; pay += m; money += m - f.ActivationFee;
                }
                tr += t + t2; net += money; net2 += money * money;
            }
            o.Pass = (double)pass / sims; o.PaidShare = (double)paidN / sims; o.Payouts = pays / sims; o.PayoutUsd = pay / sims;
            o.Net = net / sims; o.Days = tr / sims; o.NetSe = Math.Sqrt(Math.Max(0, net2 / sims - o.Net * o.Net) / sims);
            return o;
        }

        static PXCell C(int mode, double risk, double stop, double target, double upTo) { return new PXCell { Mode = mode, Risk = risk, Stop = stop, Target = target, UpTo = upTo }; }
        static double Nice(double v) { return Math.Round(v / 10) * 10; }

        // aim: 0 = small bankroll (as 2, with the first funded target held at 1.5 x the risk), 1 = most $ per eval, 2 = most $ per slot and day
        public PXOptResult Run(int aim, int sims = 2500, int checkSims = 40000)
        {
            var res = new PXOptResult { Firm = f.Firm, AllIn = PXRisk.AllInNote(f.Company) };
            if (dd <= 0) { res.Error = "this firm row has no Max drawdown"; return res; }
            string miss; PXCell[] now = PXRisk.Cells(f.SizeK, f.Firm, out miss);
            if (miss != null) { res.Error = "there is no Risk & RR row for " + miss; return res; }
            double stop = now[0].Stop > 0 ? now[0].Stop : 50, target = f.ProfitTarget > 0 ? f.ProfitTarget : f.SizeK * 60.0;
            bool cons = f.ConsistencyPct > 0;

            // ---- candidates
            var build = new List<PXCell>(); double firstRisk = z.Dll > 0 ? Math.Min(dd, z.Dll) : dd, most = aim == 0 ? 1.5 * firstRisk + 0.5 : double.MaxValue;
            foreach (double x in new[] { 0.5, 0.75, 1, 1.25, 1.5, 2, 2.5, 3, 3.5 })
            {
                double up = x * dd + (f.BufferAbove > 0 ? f.LockAbove : 0);
                if (up <= most + (f.BufferAbove > 0 ? f.LockAbove : 0) && up >= f.BufferAbove + (f.WinDaysNeeded > 0 ? 0 : f.PayoutMin) && !cons) build.Add(C(0, 0, stop, 0, up));
            }
            if (z.Dll > 0 && !cons && aim == 0) build.Add(C(0, 0, stop, Nice(1.5 * firstRisk), Math.Max(1.5 * dd, f.BufferAbove + f.PayoutMin)));
            foreach (double x in new[] { 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1, 1.25, 1.5, 2 })
                if (cons && x * dd <= most) build.Add(C(0, 0, stop, Nice(x * dd), 0));
            var s0 = new PXSit { Funded = true, Start = init, Eq = init }; double goal1 = z.CycleGoal(ref s0);
            if (cons) for (int n = 2; n <= 5; n++) if (goal1 / n <= most) build.Add(C(0, 0, stop, Math.Ceiling(goal1 / n), 0));
            if (build.Count == 0) build.Add(C(0, 0, stop, Nice(1.5 * firstRisk), 0));

            var day = new List<PXCell>(); double dw = f.WinDayMin > 0 ? f.WinDayMin + 10 : Nice(0.05 * dd);
            foreach (double x in new[] { 1, 1.5, 2, 3, 4 }) day.Add(C(1, x * dw, stop, dw, 0));

            var again = new List<PXCell>();
            foreach (double x in new[] { 0.25, 0.5, 0.75, 1, 1.5, 2, 2.5, 3 }) if (!cons) again.Add(C(0, 0, stop, 0, f.BufferAbove + x * dd));
            double cap2 = z.Cap(1), per = cap2 > 0 ? Math.Max(cap2, f.MinCycleProfit) : f.PayoutMin;
            if (cons) for (int n = 1; n <= 6; n++) again.Add(C(0, 0, stop, Math.Ceiling(per / n), 0));
            if (cons) foreach (double x in new[] { 0.3, 0.5, 0.75, 1, 1.5 }) again.Add(C(0, 0, stop, Nice(x * dd), 0));

            var evals = new List<PXCell>();
            for (int n = 1; n <= 8; n++) evals.Add(C(0, 0, stop, Math.Ceiling(target / n), 0));

            // ---- search: every funded combination, then the best ones again with more accounts, then the eval
            double slotDay = 0; PXCell[] top = null; int rounds = aim != 1 ? 3 : 1, done = 0, total = rounds * (build.Count * day.Count * again.Count + 60);
            bool dayMatters = f.WinDaysNeeded > 0;
            for (int k = 0; k < rounds; k++)
            {
                var all = new List<KeyValuePair<double, PXCell[]>>();
                foreach (PXCell b in build) foreach (PXCell d in day)
                {
                    if (!dayMatters && d.Risk != day[2].Risk) { done += again.Count; continue; }
                    foreach (PXCell a in again)
                    {
                        if (Cancel) { res.Error = "stopped"; return res; }
                        var r = new[] { evals[0], b, d, a };
                        all.Add(new KeyValuePair<double, PXCell[]>(FundedValue(r, sims, 1000, slotDay), r));
                        DonePct = 95 * ++done / total;
                    }
                }
                double bestV = double.MinValue;
                foreach (var x in all.OrderByDescending(q => q.Key).Take(12))
                {
                    if (Cancel) { res.Error = "stopped"; return res; }
                    double v = FundedValue(x.Value, sims * 10, 9000000, slotDay);
                    if (v > bestV) { bestV = v; top = x.Value; }
                    done += 5; DonePct = Math.Min(95, 95 * done / total);
                }
                double worth = Math.Max(1, bestV - f.ActivationFee), bestE = double.MinValue; PXCell e0 = evals[0];
                foreach (PXCell e in evals) { top[0] = e; double v = EvalValue(top, sims * 6, 2000000, slotDay, worth); if (v > bestE) { bestE = v; e0 = e; } }
                top[0] = e0;
                if (aim != 1) slotDay = Math.Max(0, Score(top, sims * 4, 5550000).PerDay);
            }
            // judged on fresh random numbers that the search never saw
            res.Now = Score(now, checkSims, 50000000); res.Best = Score(top, checkSims, 50000000); res.Cells = top;
            double gain = aim != 1 ? res.Best.PerDay - res.Now.PerDay : res.Best.Net - res.Now.Net;
            double noise = 2 * (aim != 1 ? res.Best.NetSe / Math.Max(1, res.Best.Days) + res.Now.NetSe / Math.Max(1, res.Now.Days) : res.Best.NetSe + res.Now.NetSe);
            // with the small bankroll aim, rows that push the first funded account further are not what you asked for, even if they pay more
            var fresh = new PXSit { Funded = true, Eq = init, Start = init, DayStart = init, Floor = init - dd };
            PXSize first = z.Size(now, ref fresh);
            bool tooFar = aim == 0 && first.Win > 1.7 * first.Risk;
            res.Better = gain > noise || tooFar;
            string note = "optimizer " + DateTime.Now.ToString("yyyy-MM-dd") + "; " + (aim == 0 ? "small bankroll" : aim == 1 ? "most $ per eval" : "most $ per slot") + (edge != 0 ? "; win rate " + (edge * 100).ToString("+0.#;-0.#", CultureInfo.InvariantCulture) + " points" : "");
            List<PXRiskRule> rows = PXRisk.Rows(f.Firm, f.SizeK, top[0].Target, top[1].Target, top[1].UpTo, top[2].Risk, top[2].Target, top[3].Target, top[3].UpTo, stop, note);
            for (int i = 0; i < rows.Count; i++)
                res.Rows.Add(new PXOptRow { Firm = f.Firm, Stage = PXRisk.Stages[i], Now = PXRisk.Example(f, now, i), Best = PXRisk.Example(f, top, i), Rule = rows[i] });
            DonePct = 100;
            return res;
        }
    }
    #endregion

    #region Monthly goals -> daily plan
    public static class PXPlanner
    {
        public static string LastSummary = "";
        public static double Active, ActiveGoal, Funded, FundedGoal, Pays, PayGoal, Fees, FeeBudget, MonthGone;

        public static PXGoal CurrentGoal()
        {
            string m = DateTime.Now.ToString("yyyy-MM");
            lock (PXStore.Gate) { return PXStore.Goals.FirstOrDefault(g => g.Month == m) ?? PXStore.Goals.LastOrDefault(); }
        }

        // Replaces yesterday's PLAN items with today's. Safe to call any time.
        public static void Build()
        {
            PXGoal g = CurrentGoal();
            if (g == null) { LastSummary = "No goal for this month. Add a row on the Goals tab."; return; }
            DateTime now = DateTime.Now;
            DateTime m0 = new DateTime(now.Year, now.Month, 1);
            int dim = DateTime.DaysInMonth(now.Year, now.Month);
            double gone = (double)now.Day / dim;
            int evals = 0, funded = 0;
            double fees = 0, pays = 0; int payN = 0, passes = 0, evalBreaches = 0;
            lock (PXStore.Gate)
            {
                foreach (PXAccount a in PXStore.Accounts.Where(x => x.Enabled))
                {
                    if ("Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase)) funded++; else evals++;
                }
                foreach (PXLedger l in PXStore.Ledger)
                {
                    DateTime d;
                    if (!DateTime.TryParse(l.Date, out d) || d < m0) continue;
                    if (l.IsPayout) { pays += l.Amount; payN++; } else fees += l.FeeAmount;
                }
                foreach (PXTodo t in PXStore.Todos)
                {
                    if (t.Action == "ACTIVATE FUNDED") passes++;
                    if (t.Action == "BUY REPLACEMENT" && (t.Detail ?? "").Contains("Eval")) evalBreaches++;
                }
                foreach (PXTodo t in PXStore.Todos.Where(x => !x.Done && x.Action == "PLAN")) t.Done = true;
                PXStore.TodoVersion++;
            }
            double passRate = passes + evalBreaches >= 5 ? (double)passes / (passes + evalBreaches) : 0.30;
            double cost = g.AvgEvalCost > 0 ? g.AvgEvalCost : 100;
            double budgetLeft = Math.Max(0, g.FeeBudget - fees);
            int active = evals + funded;

            // 1) keep the account count at the goal
            int gap = g.ActiveAccounts - active;
            if (gap > 0)
            {
                int afford = (int)Math.Floor(budgetLeft / cost);
                int buy = Math.Min(gap, afford);
                string txt = "Running " + active + " of " + g.ActiveAccounts + " accounts. Buy " + buy + " eval(s) today" +
                    (buy < gap ? " (fee budget only covers " + afford + "; $" + budgetLeft.ToString("F0") + " left)" : "") +
                    ". After buying: connect them, Accounts tab > Import, set Firm/State, tick Enabled, Save & apply.";
                PXStore.AddAction(buy > 0 ? 1 : 2, "PLAN", "", "", "BUY EVALS: " + txt);
            }
            // 2) funded target
            if (funded < g.FundedTarget)
            {
                int need = g.FundedTarget - funded;
                int evalsNeeded = (int)Math.Ceiling(need / Math.Max(0.05, passRate));
                PXStore.AddAction(2, "PLAN", "", "", "FUNDED: " + funded + " of " + g.FundedTarget + " funded accounts. At a " + (passRate * 100).ToString("F0") + "% pass rate" +
                    (passes + evalBreaches >= 5 ? " (your history)" : " (assumed until 5 evals finish)") + " that takes about " + evalsNeeded + " more evals.");
            }
            // 3) payout pace
            double payPace = g.PayoutUsd > 0 ? pays / g.PayoutUsd : 1;
            string paceTxt = payPace + 0.0001 >= gone ? "on track" : "behind";
            PXStore.AddAction(payPace >= gone ? 3 : 2, "PLAN", "", "", "PAYOUTS: $" + pays.ToString("F0") + " of $" + g.PayoutUsd.ToString("F0") + " (" + payN + " of " + g.PayoutCount +
                " payouts), " + (gone * 100).ToString("F0") + "% of the month gone: " + paceTxt + ". Confirm payouts on the Ledger tab so this stays right.");
            // 4) fee budget
            if (g.FeeBudget > 0)
            {
                double feePace = fees / g.FeeBudget;
                PXStore.AddAction(feePace > gone + 0.15 ? 1 : 3, "PLAN", "", "", "FEES: $" + fees.ToString("F0") + " of $" + g.FeeBudget.ToString("F0") + " budget spent" +
                    (feePace > gone + 0.15 ? " - spending faster than the month: slow down purchases." : ".") + " Confirm every fee on the Ledger tab.");
            }
            // 5) daily routine
            PXStore.AddAction(3, "PLAN", "", "", "ROUTINE: before the open check the status light is GREEN and every account shows connected. After the close: do the HIGH items and confirm what waits on the Ledger tab.");
            Active = active; ActiveGoal = g.ActiveAccounts; Funded = funded; FundedGoal = g.FundedTarget;
            Pays = pays; PayGoal = g.PayoutUsd; Fees = fees; FeeBudget = g.FeeBudget; MonthGone = gone;
            LastSummary = "Goal " + g.Month + ": accounts " + active + "/" + g.ActiveAccounts + ", funded " + funded + "/" + g.FundedTarget +
                ", payouts $" + pays.ToString("F0") + "/$" + g.PayoutUsd.ToString("F0") + " (" + payN + "/" + g.PayoutCount + "), fees $" + fees.ToString("F0") + "/$" + g.FeeBudget.ToString("F0") +
                ", month " + (gone * 100).ToString("F0") + "% gone. Plan built " + now.ToString("HH:mm") + ".";
        }
    }
    #endregion

    #region Strategy: 5 a day
    public class PXFiveCfg
    {
        public int Start, End, Every, HourMin, RangeDays, MaxOpen, MaxBlown;   // Start, End, Due: minutes after midnight, New York
        public double Clean;
        public bool LastWeek, LastHour, OpenSide;
        public int[] Due = new int[0];
        public string Error = "";                                              // the first setting that cannot be read
        public bool IsCheck(int m) { return m >= Start && m <= End && (m - Start) % Every == 0; }
    }

    // Last week's high and low and the average day range, both from full days between 9:30 and 16:00 New York.
    public class PXLevels
    {
        public DateTime For; public int Days; public double High, Low, Range; public string Error = "";
        public string Text() { return "last week " + Low.ToString("0.##", CultureInfo.InvariantCulture) + " to " + High.ToString("0.##", CultureInfo.InvariantCulture) + ", average range of " + Days + " days " + Range.ToString("0", CultureInfo.InvariantCulture) + " points"; }
    }

    // THE STRATEGY. Tested on MNQ 2023-2026 (project files: research/five-a-day). Every number comes from the Settings tab.
    //  1. Side: beyond last week's range follow it; else follow a clean last hour; else the side of today's 9:30 open.
    //  2. A new trade when none is open. Behind the schedule: one more next to the open trade, on its side.
    //  3. No new trade when blown accounts + open trades reach the day's limit.
    // Size and target come from Risk & RR; the stop to aim for is a share of the average range (PXRisk.StrategyStop).
    public static class PXFive
    {
        public static string Clock(int m) { return (m / 60) + ":" + (m % 60).ToString("00"); }

        static bool Time(string s, out int m)
        {
            TimeSpan x; bool ok = TimeSpan.TryParseExact((s ?? "").Trim(), @"h\:mm", CultureInfo.InvariantCulture, out x);
            m = (int)x.TotalMinutes; return ok;
        }

        public static PXFiveCfg Read()
        {
            var c = new PXFiveCfg();
            Action<string, string> bad = (key, want) => { if (c.Error.Length == 0) c.Error = "the setting " + key + " cannot be used, write " + want; };
            Func<string, double, double, double, string, double> num = (key, def, lo, hi, want) =>
            {
                double v;
                if (double.TryParse((PXStore.S(key, def.ToString(CultureInfo.InvariantCulture)) ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v >= lo && v <= hi) return v;
                bad(key, want); return def;
            };
            Func<string, bool> yes = key =>
            {
                string v = (PXStore.S(key, "true") ?? "").Trim().ToLowerInvariant();
                if (v != "true" && v != "1" && v != "false" && v != "0") bad(key, "true or false");
                return v == "true" || v == "1";
            };
            string[] h = (PXStore.S("EntryHours", "09:35-13:00") ?? "").Split('-');
            if (h.Length != 2 || !Time(h[0], out c.Start) || !Time(h[1], out c.End) || c.Start < 571 || c.End > 955 || c.End < c.Start) { bad("EntryHours", "two times between 9:31 and 15:55, like 09:35-13:00"); c.Start = 575; c.End = 780; }
            c.Every = (int)num("CheckEveryMin", 5, 1, 60, "minutes from 1 to 60");
            c.HourMin = (int)num("CleanMoveMin", 60, 10, 240, "a multiple of 5 from 10 to 240");
            if (c.HourMin % 5 != 0) bad("CleanMoveMin", "a multiple of 5 from 10 to 240");
            c.Clean = num("CleanMovePct", 0.4, 0, 1, "a share from 0 to 1, like 0.4");
            c.RangeDays = (int)num("StopRangeDays", 14, 2, 20, "days from 2 to 20");
            num("StopRangePct", 0.15, 0, 1, "a share from 0 to 1, like 0.15");
            c.MaxOpen = (int)num("MaxOpenTrades", 5, 1, 50, "a number from 1 on");
            c.MaxBlown = (int)num("StopAfterBlown", 3, 0, 1000, "a number, 0 = no limit");
            c.LastWeek = yes("LastWeekRule"); c.LastHour = yes("LastHourRule"); c.OpenSide = yes("OpenSideRule");
            var due = new List<int>();
            foreach (string x in (PXStore.S("CatchUpTimes", "") ?? "").Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int m;
                if (x.Trim().Length == 0) continue;
                if (Time(x, out m)) due.Add(m); else bad("CatchUpTimes", "times like 09:35;10:25;11:15;12:05;13:00");
            }
            c.Due = due.OrderBy(x => x).ToArray();
            return c;
        }

        // +1 buy, -1 sell, 0 no side. c = today's closes by minute after 9:30 (c[0] = the open), m = minute of the check, New York.
        public static int Side(PXFiveCfg f, double[] c, int m, double weekHigh, double weekLow, out string why)
        {
            why = "";
            int j = m - 570;
            if (j < 1 || j >= c.Length || double.IsNaN(c[0])) return 0;
            double p = c[j];
            if (f.LastWeek && p > weekHigh) { why = "above last week's high"; return 1; }
            if (f.LastWeek && p < weekLow) { why = "below last week's low"; return -1; }
            if (f.LastHour && j >= f.HourMin)
            {
                double net = p - c[j - f.HourMin], path = 0;
                for (int k = j - f.HourMin + 5; k <= j; k += 5) path += Math.Abs(c[k] - c[k - 5]);
                if (Math.Abs(net) > f.Clean * path) { why = "clean " + (net > 0 ? "rise" : "fall") + " over the last " + f.HourMin + " minutes"; return net > 0 ? 1 : -1; }
            }
            if (!f.OpenSide) return 0;
            why = p < c[0] ? "below the 9:30 open" : "above the 9:30 open";
            return p < c[0] ? -1 : 1;
        }

        // What to do at a check: +1 or -1 = tell me to open a trade, 0 = nothing. extra = next to an open trade, because the day is behind schedule.
        public static int Decide(PXFiveCfg f, int m, int side, int started, int open, int openDir, int blownToday, out bool extra)
        {
            extra = false;
            if (f.MaxBlown > 0 && blownToday + open >= f.MaxBlown) return 0;
            if (open == 0) return side;
            if (open >= f.MaxOpen || started >= f.Due.Count(x => x <= m)) return 0;
            extra = openDir != 0;
            return openDir;
        }

        class Day { public double High = double.MinValue, Low = double.MaxValue; public bool Open; public int Late; public bool Full { get { return Open && Late > 20; } } }

        // From 1-minute bars (time = end of the bar, New York). Only days before forDay count, and only full ones: with the first bar and an afternoon.
        // Holidays and half days are known from the MarketClosures setting; any other missing day means a hole in the data.
        public static PXLevels Levels(int count, Func<int, DateTime> et, Func<int, double> high, Func<int, double> low, DateTime forDay, int rangeDays)
        {
            var l = new PXLevels { For = forDay, Days = rangeDays };
            var days = new SortedDictionary<DateTime, Day>();
            for (int i = 0; i < count; i++)
            {
                DateTime t = et(i); int m = t.Hour * 60 + t.Minute;
                if (t.Date >= forDay || m < 571 || m > 960) continue;
                Day d;
                if (!days.TryGetValue(t.Date, out d)) days[t.Date] = d = new Day();
                d.High = Math.Max(d.High, high(i)); d.Low = Math.Min(d.Low, low(i));
                if (m == 571) d.Open = true;
                if (m > 900 && m <= 955) d.Late++;
            }
            var full = days.Where(x => x.Value.Full).ToList();
            Func<DateTime, bool> trades = d => d.DayOfWeek != DayOfWeek.Saturday && d.DayOfWeek != DayOfWeek.Sunday && PXCal.EarlyClose(d) == 0 && !PXCal.InClosure(d.AddHours(12));
            Func<DateTime, bool> have = d => full.Any(x => x.Key == d);
            Func<DateTime, string> hole = d => "NinjaTrader has no complete prices for " + d.ToString("ddd MMM d", CultureInfo.InvariantCulture) + ". Load the MNQ 1-minute history again, or add the day to MarketClosures if it was a holiday";
            DateTime last = forDay.AddDays(-1);
            for (int k = 0; k < 10 && !trades(last); k++) last = last.AddDays(-1);
            if (!have(last)) { l.Error = hole(last); return l; }
            DateTime monday = forDay.AddDays(-(((int)forDay.DayOfWeek + 6) % 7)), from = monday.AddDays(-7);
            for (DateTime d = from; d < from.AddDays(5); d = d.AddDays(1)) if (trades(d) && !have(d)) { l.Error = hole(d); return l; }
            var week = full.Where(x => x.Key >= from && x.Key < monday).ToList();
            if (week.Count == 0) { l.Error = "there was no full trading day last week"; return l; }
            l.High = week.Max(x => x.Value.High); l.Low = week.Min(x => x.Value.Low);
            var lately = full.Skip(Math.Max(0, full.Count - rangeDays)).ToList();
            if (lately.Count < rangeDays || (forDay - lately[0].Key).TotalDays > rangeDays * 1.4 + 9)
            { l.Error = "NinjaTrader has complete prices for only " + full.Count(x => (forDay - x.Key).TotalDays <= rangeDays * 1.4 + 9) + " of the last " + rangeDays + " trading days. Load the MNQ 1-minute history again"; return l; }
            l.Range = lately.Average(x => x.Value.High - x.Value.Low);
            return l;
        }
    }
    #endregion

    #region Engine
    // Market holiday calendar (CME Globex equity index futures). Times are New York time.
    public static class PXCal
    {
        public const string DefaultClosures =
            "2026-12-24 13:15>2026-12-27 18:00;2026-12-31 17:00>2027-01-03 18:00;2027-01-18 13:00>2027-01-18 18:00;" +
            "2027-02-15 13:00>2027-02-15 18:00;2027-03-25 17:00>2027-03-28 18:00;2027-05-31 13:00>2027-05-31 18:00;" +
            "2027-06-18 13:00>2027-06-20 18:00;2027-07-05 13:00>2027-07-05 18:00;2027-09-06 13:00>2027-09-06 18:00;" +
            "2027-11-25 13:00>2027-11-25 18:00;2027-11-26 13:15>2027-11-28 18:00;2027-12-23 17:00>2027-12-26 18:00";

        static string cachedText;
        static List<Tuple<DateTime, DateTime>> cached = new List<Tuple<DateTime, DateTime>>();

        public static List<Tuple<DateTime, DateTime>> Closures()
        {
            string txt = PXStore.S("MarketClosures", DefaultClosures) ?? "";
            if (txt == cachedText) return cached;
            var l = new List<Tuple<DateTime, DateTime>>();
            foreach (string part in txt.Split(';'))
            {
                string[] se = part.Split('>');
                DateTime a, b;
                if (se.Length == 2 && DateTime.TryParseExact(se[0].Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out a)
                    && DateTime.TryParseExact(se[1].Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out b) && b > a)
                    l.Add(Tuple.Create(a, b));
            }
            cached = l; cachedText = txt;
            return l;
        }

        // true while a holiday closure / halt is in force
        public static bool InClosure(DateTime et)
        {
            foreach (var c in Closures()) if (et >= c.Item1 && et < c.Item2) return true;
            return false;
        }

        // Early close or halt during the day session of this New York date: its time as HHmmss, or 0 if none.
        public static int EarlyClose(DateTime etDate)
        {
            foreach (var c in Closures())
                if (c.Item1.Date == etDate.Date && c.Item1.Hour >= 9 && c.Item1.Hour < 17 && c.Item1.TimeOfDay > new TimeSpan(9, 30, 0))
                    return c.Item1.Hour * 10000 + c.Item1.Minute * 100;
            return 0;
        }

        // HHmmss minus some minutes
        public static int Minus(int hhmmss, int minutes)
        {
            int m = (hhmmss / 10000) * 60 + (hhmmss / 100) % 100 - minutes;
            if (m < 0) m = 0;
            return (m / 60) * 10000 + (m % 60) * 100;
        }
    }

    public static class PXPayout
    {
        public static DateTime TradingDay(string localTime)
        {
            DateTime t;
            if (!DateTime.TryParse(localTime, out t)) return DateTime.MinValue;
            try { t = TimeZoneInfo.ConvertTime(t, TimeZoneInfo.Local, TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time")); } catch { }
            return t.AddHours(6).Date;   // the trading day rolls over at 18:00 ET
        }

        // The largest payout the money rules allow now (winning days are not checked here). False = none.
        public static bool Amount(PXFirm f, double cap, double profit, double total, double best, out double take)
        {
            take = 0;
            if (profit <= 0 || profit < f.MinCycleProfit || (f.BufferAbove > 0 && total < f.BufferAbove)) return false;
            if (!f.PayoutPctOfTotal && profit < f.PayoutMin) return false;
            if (f.ConsistencyPct > 0 && best > profit * f.ConsistencyPct / 100 + 0.01) return false;
            take = (f.PayoutPctOfTotal ? total : profit) * (f.PayoutMaxPct > 0 ? f.PayoutMaxPct / 100 : 1);
            if (cap > 0) take = Math.Min(take, cap);
            if (f.BufferAbove > 0) take = Math.Min(take, total - f.BufferAbove);
            return take >= Math.Max(1, f.PayoutMin);
        }

        // Returns true when every payout rule is met. info = short progress text; maxReq = largest request allowed.
        // Only trades placed by this add-on are counted for winning days and consistency. Trades you place by hand are not.
        public static bool Check(PXAccount a, PXFirm f, double equity, out string info, out double maxReq, Dictionary<string, double> dayPnl = null)
        {
            maxReq = 0; info = "";
            if (f.MaxPayouts > 0 && a.PayoutsTaken >= f.MaxPayouts) { info = "all " + f.MaxPayouts + " payouts taken: the firm closes this account"; return false; }
            if (f.WinDaysNeeded <= 0 && f.ConsistencyPct <= 0 && f.PayoutMin <= 0 && f.BufferAbove <= 0) { info = "no payout rules set"; return false; }
            DateTime from = DateTime.MinValue;
            if (!string.IsNullOrEmpty(a.CycleStart)) DateTime.TryParse(a.CycleStart, out from);
            var days = new Dictionary<DateTime, double>();
            lock (PXStore.Gate)
            {
                foreach (PXTrade t in PXStore.Trades)
                {
                    if (!string.Equals(t.Account, a.Account, StringComparison.OrdinalIgnoreCase)) continue;
                    DateTime d = TradingDay(t.Time);
                    if (d < from.Date) continue;
                    double v; days.TryGetValue(d, out v); days[d] = v + t.Pnl;
                }
            }
            // The engine's balance-based daily P&L for this cycle (includes trades it did not place) wins when it has data.
            if (dayPnl != null && dayPnl.Count > 0)
            {
                days.Clear();
                foreach (KeyValuePair<string, double> kv in dayPnl) { DateTime d; if (DateTime.TryParse(kv.Key, out d)) days[d] = kv.Value; }
            }
            double profit = equity - a.StartBalance;
            int win = days.Values.Count(v => v >= f.WinDayMin && v > 0);
            double best = days.Count > 0 ? days.Values.Max() : 0;
            var miss = new List<string>();
            if (f.WinDaysNeeded > 0 && win < f.WinDaysNeeded) miss.Add("win days " + win + "/" + f.WinDaysNeeded);
            if (profit <= 0) miss.Add("profit<=0");
            if (f.PayoutMin > 0 && !f.PayoutPctOfTotal && profit < f.PayoutMin) miss.Add("profit " + profit.ToString("F0") + "<min " + f.PayoutMin.ToString("F0"));
            if (f.MinCycleProfit > 0 && profit >= f.PayoutMin && profit < f.MinCycleProfit) miss.Add("profit " + profit.ToString("F0") + "<cycle min " + f.MinCycleProfit.ToString("F0"));
            double aboveInit = equity - PXRisk.InitialBalance(a), cap = PXRisk.CapFor(f, a.PayoutsTaken);
            if (f.BufferAbove > 0 && aboveInit < f.BufferAbove) miss.Add("buffer: balance $" + equity.ToString("F0") + " < $" + (PXRisk.InitialBalance(a) + f.BufferAbove).ToString("F0"));
            if (f.ConsistencyPct > 0 && profit > 0 && best > profit * f.ConsistencyPct / 100.0 + 0.01)
                miss.Add("best day " + best.ToString("F0") + ">" + f.ConsistencyPct.ToString("F0") + "% of profit");
            if (miss.Count > 0) { info = string.Join("; ", miss); return false; }
            if (!Amount(f, cap, profit, aboveInit, best, out maxReq)) { info = "could withdraw $" + Math.Max(0, maxReq).ToString("F0") + ", below the $" + f.PayoutMin.ToString("F0") + " minimum"; return false; }
            info = "ELIGIBLE up to " + maxReq.ToString("F0") + (f.MaxPayouts > 0 ? " (payout " + (a.PayoutsTaken + 1) + " of " + f.MaxPayouts + ")" : "");
            return true;
        }
    }

    // =====================================================================================
    // HEDGE GUARD (v13.1)
    // Every shortlisted firm bans holding long on one of your accounts and short on another at the same time.
    // Lucid also counts correlated products (equities, metals, energies...) and accounts at other firms.
    // Before an entry the engine lists what every Accounts-tab account holds or is entering (positions,
    // working entry orders, U7 entries not yet filled) and asks Conflict() whether the new entry would be the
    // opposite side in the same product group. If it would, that side is switched off for the account in the Next up panel,
    // and a signal goes to the next account in line.
    // =====================================================================================
    public static class PXHedge
    {
        public class Exposure
        {
            public string Account = "", Company = "", Group = "", What = "";
            public int Dir;   // +1 long, -1 short
        }

        // Products a firm would treat as correlated share a group. Anything not listed is its own group.
        static readonly Dictionary<string, string> groups = BuildGroups();
        static Dictionary<string, string> BuildGroups()
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            Action<string, string> add = (g, list) => { foreach (string x in list.Split(' ')) d[x] = g; };
            add("EQUITY", "NQ MNQ ES MES YM MYM RTY M2K EMD NKD");
            add("METAL", "GC MGC SI SIL HG MHG PL PA");
            add("ENERGY", "CL MCL QM NG QG RB HO BZ");
            add("RATES", "ZB ZN ZF ZT UB TN");
            add("FX", "6E M6E 6B M6B 6J 6A M6A 6C 6S 6N");
            add("CRYPTO", "BTC MBT ETH MET");
            add("GRAIN", "ZC ZS ZW ZM ZL");
            return d;
        }

        public static string Group(string masterName)
        {
            string k = (masterName ?? "").Trim();
            string g;
            return groups.TryGetValue(k, out g) ? g : k.ToUpperInvariant();
        }

        // The firm as the hedging rules see it: the company (Lucid, MFFU...), not the plan or size.
        public static string CompanyOf(PXFirm f, string fallback)
        {
            if (f != null && !string.IsNullOrWhiteSpace(f.Company)) return f.Company.Trim();
            if (f != null && !string.IsNullOrWhiteSpace(f.Firm)) return f.Firm.Trim();
            return (fallback ?? "").Trim();
        }

        static bool InList(string list, string company)
        {
            if (string.IsNullOrWhiteSpace(list) || string.IsNullOrWhiteSpace(company)) return false;
            foreach (string x in list.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                if (x.Trim().Equals(company.Trim(), StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Returns the first exposure the new entry would hedge against, or null when the entry is fine.
        // scope: "Off" = never block; "All" = any account; anything else ("Firm") = same company, plus any pair
        // where either company is in crossFirm.
        public static Exposure Conflict(string company, string group, int dir, IEnumerable<Exposure> held, string scope, string crossFirm)
        {
            if (dir == 0 || held == null) return null;
            string sc = (scope ?? "").Trim();
            if (sc.Equals("Off", StringComparison.OrdinalIgnoreCase)) return null;
            bool all = sc.Equals("All", StringComparison.OrdinalIgnoreCase);
            bool meCross = InList(crossFirm, company);
            foreach (Exposure e in held)
            {
                if (e == null || e.Dir == 0 || Math.Sign(e.Dir) == Math.Sign(dir)) continue;
                if (!string.Equals(e.Group, group, StringComparison.OrdinalIgnoreCase)) continue;
                if (all || meCross || InList(crossFirm, e.Company) || string.Equals(e.Company, company, StringComparison.OrdinalIgnoreCase))
                    return e;
            }
            return null;
        }
    }

    public class PXRuntime
    {
        public string Account;
        public double Peak, DayStart, Equity, Floor, RealizedAtEntry, EntryPrice, PlannedRisk, ExpR;
        public bool DayStartSet, Halted, HaltedToday, InTrade, ExitsPlaced, Offline;
        public string DayNote = "";                              // why no more trades today
        public double Aim, WinCost, Fees, Flow; public bool Exact; public int AimQty, InQty, OutQty;   // the win wanted; commission, cash flow in points and contracts of the open trade's fills
        public readonly HashSet<string> Fills = new HashSet<string>();
        public void NewFills() { Aim = 0; AimQty = 0; WinCost = 0; Exact = false; Fees = 0; Flow = 0; InQty = 0; OutQty = 0; Fills.Clear(); }
        public int FlatChecks;          // v13.5: Tick checks in a row that saw the account flat while U7 thought it was in a trade
        public int TradesToday, Dir, Qty;
        public string SessionName = "";
        public double StopPts, TgtPts;
        public DateTime EntryTime;
        public string HaltReason = "";
        public string PayoutInfo = "";
        public bool PayoutAlerted;
        public string Stage = "", NextPlan = "", Sig = "", StratName = "";
        public double Rr;
        public Dictionary<string, double> DayPnl = new Dictionary<string, double>();   // trading day -> P&L, current State only
        public string DayPnlState = "";
        public DateTime DaySaved = DateTime.MinValue;
        public string EvalInfo = "";
        public DateTime LastGuard = DateTime.MinValue;
        public DateTime ExitsSentAt = DateTime.MinValue;
        public int GuardTries;
        public DateTime FoundAt = DateTime.MinValue;   // v19: when a missing account was first seen connected
        public bool PhaseReset;         // passed or paid: Reload starts the day and the daily history over
    }

    public class PXEngine
    {
        public static readonly PXEngine I = new PXEngine();

        readonly object gate = new object();
        BarsRequest req;
        Instrument inst;
        Timer timer;
        int lastProcessed;
        bool seeded;
        Dictionary<string, PXRuntime> rt = new Dictionary<string, PXRuntime>();
        Dictionary<string, Account> accts = new Dictionary<string, Account>();
        static TimeZoneInfo etZone;

        DateTime curDate = DateTime.MinValue;

        public bool Running;
        public bool Paused;
        public string Status = "Stopped";
        public string PauseReason = "";
        public DateTime LastBarLocal = DateTime.MinValue, LastBarEt = DateTime.MinValue;
        public int SignalsToday, EntriesToday, ErrorsToday;
        public int HedgeSkipsToday;   // v13.1: entries skipped by the hedge guard today
        public string LastSignal = "none yet";
        DateTime planDate = DateTime.MinValue;
        readonly HashSet<string> skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // accounts you skipped in the Next up panel
        // signal alerts
        static int alertIds;
        volatile PXAlert alert;
        public int AlertsToday, AlertsTaken, AlertsMissed;
        double takenSec;                             // total seconds from signal to click today
        // FiveADay or Off
        public static string AlertRule { get { return "Off".Equals(PXStore.S("SignalRule", "FiveADay").Trim(), StringComparison.OrdinalIgnoreCase) ? "Off" : "FiveADay"; } }
        // The signal that waits for your click now, or null.
        public PXAlert Alert { get { PXAlert a = alert; return a != null && DateTime.Now < a.Until ? a : null; } }
        string pinned = "";                          // account you picked by hand for the next trade
        DateTime lastClick = DateTime.MinValue;

        static string AccountSig(PXAccount a)
        {
            return a.Enabled + "|" + a.State + "|" + a.StartBalance + "|" + a.PayoutsTaken + "|" + a.CycleStart + "|" + a.Firm + "|" + a.InitialBalance + "|" + (PXStore.FindFirm(a.Firm) ?? new PXFirm { Automation = "" }).IsBanned;
        }

        // ---------------- lifecycle
        public void Start()
        {
            lock (gate)
            {
                if (Running || req != null) return;
                PXStore.LoadOnce();
                Paused = false; PauseReason = ""; seeded = false; DropLevels();
                inst = Instrument.GetInstrument(PXStore.S("Instrument", "MNQ 03-27"));
                if (inst == null) { Status = "Instrument not found: " + PXStore.S("Instrument", "") + " (edit Settings)"; return; }

                rt = new Dictionary<string, PXRuntime>();
                accts = new Dictionary<string, Account>();
                List<PXAccount> rows;
                lock (PXStore.Gate) { rows = PXStore.Accounts.ToList(); }
                foreach (PXAccount a in rows) AddRuntime(a);
                SignalsToday = 0; EntriesToday = 0; ErrorsToday = 0; LastSignal = "none yet"; skipped.Clear(); pinned = ""; LastPriceTime = DateTime.MinValue; ResetAlerts();

                req = new BarsRequest(inst, 400);
                req.BarsPeriod = new BarsPeriod { BarsPeriodType = BarsPeriodType.Minute, Value = 1 };
                req.TradingHours = inst.MasterInstrument.TradingHours;
                req.Update += OnUpdate;
                Status = "Loading data...";
                req.Request(OnHistory);
                timer = new Timer(delegate { Tick(); }, null, 3000, 3000);
            }
        }

        void OnHistory(BarsRequest r, ErrorCode ec, string msg)
        {
            lock (gate)
            {
                if (ec != ErrorCode.NoError) { Status = "Data error: " + msg; return; }
                if (req == null) return;
                Bars b = r.Bars;
                for (int i = 0; i <= b.Count - 2; i++) ProcessBar(b, i, false);
                lastProcessed = b.Count - 2;
                if (b.Count > 1) { LastBarLocal = DateTime.Now; LastBarEt = ToEt(b.GetTime(b.Count - 2)); }
                foreach (PXRuntime x in rt.Values) RestoreState(x);
                seeded = true; Running = true;
                Status = "Running (" + inst.FullName + ", " + "trades only when you click; signal rule: " + (AlertRule == "Off" ? "off" : "5 a day") + ")";
                LoadBlown();
                LoadLevels();
            }
        }

        // Creates the runtime for one Accounts-tab row and connects it to its NinjaTrader account.
        PXRuntime AddRuntime(PXAccount a)
        {
            var r = new PXRuntime { Account = a.Account, HaltReason = RowHalt(a), Sig = AccountSig(a) };
            r.Halted = r.HaltReason != "";
            if (r.HaltReason == BannedText)
            {
                PXStore.AddAction(2, "CHECK ACCOUNT", a.Account, a.Firm, "Not traded: " + a.Firm + " is marked Banned on the Firms tab. Untick Enabled, or pick another Firm in the Accounts tab.");
            }
            rt[a.Account] = r;
            Account ac = FindAccount(a.Account);
            if (ac == null) { r.Halted = true; r.HaltReason = MissingText; return r; }   // ConnectMissing keeps looking
            Connect(r, a, ac);
            return r;
        }

        const string MissingText = "not in NinjaTrader yet, U7 keeps looking", BannedText = "firm is marked Banned";
        const int SettleSec = 10;

        // Why the row itself keeps the account from trading ("" = nothing does).
        static string RowHalt(PXAccount a)
        {
            if (!a.Enabled) return "disabled";
            PXFirm f = PXStore.FindFirm(a.Firm);
            return f == null ? "no firm picked" : f.IsBanned ? BannedText : "";
        }

        void Connect(PXRuntime r, PXAccount a, Account ac)
        {
            accts[a.Account] = ac;
            // off, then on: exactly once per account object, also when NinjaTrader made a new one under the same name
            ac.ExecutionUpdate -= OnExec; ac.ExecutionUpdate += OnExec;
            ac.OrderUpdate -= OnOrder; ac.OrderUpdate += OnOrder;
            LoadPeak(r, a);
            LoadDays(r, a);
        }

        // v19: accounts that were not in NinjaTrader's list at Start. Looks again on every check and connects them like Start does.
        // It waits SettleSec after the account is connected: NinjaTrader can list an account before its positions and orders,
        // and U7 must not miss an open trade or put a second stop on it.
        void ConnectMissing()
        {
            foreach (PXRuntime r in rt.Values)
            {
                if (accts.ContainsKey(r.Account)) continue;
                PXAccount a = AccountRow(r.Account);
                if (a == null) continue;
                Account ac = FindAccount(r.Account);
                if (ac == null || ac.ConnectionStatus != ConnectionStatus.Connected) { r.FoundAt = DateTime.MinValue; continue; }
                if (r.FoundAt == DateTime.MinValue) r.FoundAt = DateTime.Now;
                if ((DateTime.Now - r.FoundAt).TotalSeconds < SettleSec) continue;
                Connect(r, a, ac);
                if (r.PhaseReset) StartOver(r, a);
                RestoreState(r);
                bool killed = r.HaltReason == "killed";
                if (!killed) { r.HaltReason = RowHalt(a); r.Halted = r.HaltReason != ""; }
                PXStore.Log(r.Account, "CONNECTED: the account showed up in NinjaTrader after Start" + (r.InTrade ? ", with an open trade" : ""));
                if (killed && !IsFlat(ac)) { PXStore.Log(r.Account, "KILL was pressed before the account showed up: closing its trade"); try { FlatAcct(ac); } catch { } }
            }
        }

        // After a restart: trades already taken today, today's start equity, and any open position are restored,
        // so an account never trades twice in a day or doubles a position because the add-on was restarted.
        void RestoreState(PXRuntime r)
        {
            try
            {
                int n = 0;
                lock (PXStore.Gate)
                {
                    foreach (PXTrade t in PXStore.Trades)
                        if (string.Equals(t.Account, r.Account, StringComparison.OrdinalIgnoreCase) && PXPayout.TradingDay(t.Time) == curDate && t.Strategy != "Test") n++;
                }
                r.TradesToday = Math.Max(r.TradesToday, n);
                string dp = DayPath(r);
                if (File.Exists(dp))
                {
                    string[] parts = File.ReadAllText(dp).Trim().Split(';');
                    double ds;
                    if (parts.Length == 2 && parts[0] == curDate.ToString("yyyy-MM-dd") && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ds))
                    { r.DayStart = ds; r.DayStartSet = true; }
                }
                Account ac;
                if (accts.TryGetValue(r.Account, out ac) && !IsFlat(ac) && !r.InTrade)
                {
                    r.InTrade = true; r.ExitsPlaced = true; r.EntryTime = DateTime.Now; r.SessionName = "ADOPTED"; r.StratName = "adopted";
                    r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
                    Position pos = OpenPosition(ac);
                    if (pos != null) { r.Dir = pos.MarketPosition == MarketPosition.Long ? 1 : -1; r.Qty = pos.Quantity; r.EntryPrice = pos.AveragePrice; }
                    r.ExitsSentAt = DateTime.Now;   // give its existing stop/target time to show up before the bracket guard looks
                    if (r.TradesToday < 1) r.TradesToday = 1;
                    PXStore.Log(r.Account, "ADOPTED open position found when connecting");
                    PXStore.AddAction(1, "CHECK ACCOUNT", r.Account, "", "An open position was found when U7 connected to this account. It will not add to it. Check in the Orders tab that it has a stop and a target; if not, close it by hand.");
                }
            }
            catch (Exception ex) { PXStore.Log("engine", "RestoreState " + r.Account + " " + ex.Message); }
        }

        // Save & apply calls this: picks up new, changed and removed account rows without a restart.
        // A halted account is released when you change its row (e.g. State=Funded after passing, new StartBalance after a payout).
        public void Reload()
        {
            lock (gate)
            {
                if (!Running) return;
                List<PXAccount> rows;
                lock (PXStore.Gate) { rows = PXStore.Accounts.ToList(); }
                foreach (PXAccount a in rows)
                {
                    PXRuntime r;
                    if (!rt.TryGetValue(a.Account, out r)) { r = AddRuntime(a); RestoreState(r); PXStore.Log(a.Account, "added by Save & apply"); continue; }
                    string sig = AccountSig(a);
                    if (sig == r.Sig) continue;
                    string old = r.Sig; r.Sig = sig;
                    if (r.HaltReason == "killed") continue;
                    if (r.Halted && r.HaltReason == "breached")
                    {
                        // a breached account that you replaced or reset: start its drawdown peak and daily history fresh
                        r.Peak = 0; DeletePeak(r); r.DayPnl.Clear(); SaveDays(r);
                        if (a.Enabled) PXBooks.Reopened(a.Account);
                        lock (PXStore.ConsistencyTarget) { PXStore.ConsistencyTarget.Remove(a.Account); }
                        r.EvalInfo = "";
                        BlownReplaced(r.Account);
                    }
                    if (!old.Split('|')[1].Equals(a.State) ) { r.Peak = 0; DeletePeak(r); }
                    string no = RowHalt(a);
                    if (no != "") { r.Halted = true; r.HaltReason = no; continue; }
                    if (!accts.ContainsKey(a.Account)) { r.Halted = true; r.HaltReason = MissingText; continue; }   // ConnectMissing takes it from here
                    if (r.PhaseReset) StartOver(r, a);
                    r.Halted = false; r.HaltReason = ""; r.PayoutAlerted = false; r.PayoutInfo = "";
                    PXStore.Log(a.Account, "row changed by Save & apply: account released (" + sig + ")");
                }
                foreach (string name in rt.Keys.ToList())
                    if (!rows.Any(x => x.Account == name) && !rt[name].InTrade) rt.Remove(name);
            }
        }

        // Passed or paid: the daily history of the old phase or payout cycle no longer counts. Call before the row is saved.
        public void NewPhase(string account)
        {
            lock (gate)
            {
                PXRuntime r;
                if (rt.TryGetValue(account, out r)) { r.PhaseReset = true; r.DayPnl.Clear(); }
                foreach (string ext in new[] { ".days", ".day" })
                    try { string p = Path.Combine(PXStore.Dir, "state", account + ext); if (File.Exists(p)) File.Delete(p); } catch { }
            }
        }

        // The payout is not a loss of today, and today's profit before it does not count for the next payout.
        void StartOver(PXRuntime r, PXAccount a)
        {
            r.PhaseReset = false; r.EvalInfo = "";
            double eq = EquityNow(r.Account);
            r.DayStartSet = eq > 0;
            if (eq > 0) { r.Equity = eq; r.DayStart = eq; SaveDay(r); }
            r.DayPnl.Clear(); r.DayPnlState = DayKey(a); SaveDays(r);
        }

        // What NinjaTrader shows as the balance now (0 = unknown).
        public static double EquityNow(string account)
        {
            try { Account ac = FindAccount(account); return ac == null ? 0 : ac.Get(AccountItem.NetLiquidation, Currency.UsDollar); } catch { return 0; }
        }

        // The largest payout the rules allow now (0 = not eligible).
        public double PayoutMax(PXAccount a)
        {
            lock (gate)
            {
                PXRuntime r; PXFirm f = PXStore.FindFirm(a.Firm); string info; double max;
                if (f == null || !rt.TryGetValue(a.Account, out r)) return 0;
                return PXPayout.Check(a, f, r.Equity, out info, out max, r.DayPnl) ? max : 0;
            }
        }

        public bool HasOpenTrade(string account)
        {
            lock (gate) { Account ac = FindAccount(account); return ac != null && OpenPosition(ac) != null; }
        }

        // ---------------- open trades list
        public List<PXOpen> OpenTrades()
        {
            var list = new List<PXOpen>();
            lock (gate)
            {
                if (!Running || inst == null) return list;
                double pv = inst.MasterInstrument.PointValue;
                bool fresh = LastPrice > 0 && (DateTime.Now - LastPriceTime).TotalSeconds < 120;
                foreach (PXRuntime r in rt.Values.Where(x => x.InTrade).OrderBy(x => x.EntryTime))
                {
                    PXAccount a = AccountRow(r.Account);
                    bool filled = r.ExitsPlaced && r.EntryPrice > 0;
                    double stop = 0, target = 0;     // from the orders that are really working
                    Account ac;
                    if (accts.TryGetValue(r.Account, out ac)) WorkingExits(ac, out stop, out target);
                    list.Add(new PXOpen
                    {
                        Account = r.Account, Firm = a == null ? "" : a.Firm, Side = r.Dir > 0 ? "LONG" : "SHORT", Qty = r.Qty, Filled = filled, HasPnl = filled && fresh,
                        Entry = r.EntryPrice, Stop = stop, Target = target,
                        Pnl = filled && fresh ? (LastPrice - r.EntryPrice) * r.Dir * r.Qty * pv : 0, Closing = FlattenedRecently(r.Account)
                    });
                }
            }
            return list;
        }

        // Prices of the stop and target that are working now (0 = none).
        void WorkingExits(Account ac, out double stop, out double target)
        {
            stop = 0; target = 0;
            lock (ac.Orders)
                foreach (Order o in ac.Orders)
                {
                    if (!Ours(o.Instrument) || o.OrderState == OrderState.Filled || o.OrderState == OrderState.Cancelled || o.OrderState == OrderState.Rejected || o.OrderState == OrderState.Unknown) continue;
                    if (o.OrderType == OrderType.StopMarket || o.OrderType == OrderType.StopLimit) stop = o.StopPrice;
                    else if (o.OrderType == OrderType.Limit) target = o.LimitPrice;
                }
        }

        // v20: a trade U7 took back has no plan of its own: read its stop, target and risk from its working orders, once each.
        void ReadAdopted(PXRuntime r, Account ac)
        {
            if (!r.InTrade || r.StratName != "adopted" || r.EntryPrice <= 0 || (r.PlannedRisk > 0 && r.TgtPts > 0)) return;
            double stop, target;
            WorkingExits(ac, out stop, out target);
            double sp = stop > 0 ? (r.EntryPrice - stop) * r.Dir : 0, tp = target > 0 ? (target - r.EntryPrice) * r.Dir : 0;
            if (r.PlannedRisk <= 0 && sp > 0) { r.StopPts = Math.Round(sp, 2); r.PlannedRisk = r.Qty * r.StopPts * inst.MasterInstrument.PointValue; }
            if (r.TgtPts <= 0 && tp > 0) r.TgtPts = tp;
            if (r.StopPts > 0 && r.TgtPts > 0) r.Rr = Math.Round(r.TgtPts / r.StopPts, 2);
        }

        // The Close button of one trade: closes the position and cancels its stop and target.
        public string CloseOne(string account)
        {
            lock (gate)
            {
                PXRuntime r; Account ac;
                if (!Running) return "Press Start first.";
                if (!rt.TryGetValue(account, out r) || !accts.TryGetValue(account, out ac) || (!r.InTrade && IsFlat(ac))) return account + " has no open trade.";
                if (ac.ConnectionStatus != ConnectionStatus.Connected) return account + " is not connected. Close it at the firm.";
                PXStore.Log(account, "CLOSE pressed");
                try { FlatAcct(ac); return account + ": closing the trade."; }
                catch (Exception ex) { ErrorsToday++; lastFlatten.Remove(account); return account + " could not be closed: " + ex.Message; }
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                if (timer != null) { timer.Dispose(); timer = null; }
                if (req != null)
                {
                    req.Update -= OnUpdate;
                    try { req.Dispose(); } catch { }
                    req = null;
                }
                EndAlert("stopped", ""); DropLevels();
                Running = false; seeded = false; Status = "Stopped";
            }
        }

        public void Kill()
        {
            lock (gate)
            {
                Paused = true; PauseReason = "KILL pressed"; EndAlert("killed", "");
                foreach (PXRuntime r in rt.Values) { r.Halted = true; r.HaltReason = "killed"; }
                FlattenAll();
                Status = "KILLED - press Stop, then Start to resume";
                PXStore.AddTodo("KILL pressed: all accounts flattened and halted");
            }
        }

        static Account FindAccount(string name)
        {
            lock (Account.All)
            {
                foreach (Account a in Account.All) if (a.Name == name) return a;
            }
            return null;
        }

        // ---------------- time helpers
        static DateTime ToEt(DateTime t)
        {
            try
            {
                if (etZone == null) etZone = TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
                TimeZoneInfo src = NinjaTrader.Core.Globals.GeneralOptions.TimeZoneInfo;
                return TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(t, DateTimeKind.Unspecified), src, etZone);
            }
            catch { return t; }
        }

        // ---------------- bars
        void OnUpdate(object sender, BarsUpdateEventArgs e)
        {
            lock (gate)
            {
                if (!seeded || req == null) return;
                Bars b = req.Bars;
                if (b.Count > 0) { LastPrice = b.GetClose(b.Count - 1); LastPriceTime = DateTime.Now; }
                int closed = b.Count - 2;
                while (lastProcessed < closed) { lastProcessed++; LastBarLocal = DateTime.Now; LastBarEt = ToEt(b.GetTime(lastProcessed)); ProcessBar(b, lastProcessed, true); }
            }
        }

        static DateTime TradingDate(DateTime et) { return et.Hour >= 18 ? et.Date.AddDays(1) : et.Date; }

        void NewDay(DateTime d)
        {
            curDate = d; skipped.Clear(); day[0] = double.NaN; dayAt = 0; blown.Clear();
            SignalsToday = 0; EntriesToday = 0; ErrorsToday = 0; HedgeSkipsToday = 0;
            AlertsToday = 0; AlertsTaken = 0; AlertsMissed = 0; takenSec = 0;
            foreach (PXRuntime r in rt.Values)
            {
                r.TradesToday = 0;
                r.DayStartSet = false; r.HaltedToday = false; r.DayNote = "";
            }
        }


        void ProcessBar(Bars b, int i, bool live)
        {
            DateTime et = ToEt(b.GetTime(i));
            DateTime td = TradingDate(et);
            if (td != curDate) NewDay(td);
            int t = et.Hour * 10000 + et.Minute * 100 + et.Second;
            double c = b.GetClose(i), o = b.GetOpen(i);

            if (live) CheckAccounts();

            // Early close / holiday halt today: close every open trade 5 minutes before it.
            int early = PXCal.EarlyClose(et);
            if (live && early > 0 && t >= PXCal.Minus(early, 5) && t < 180000) FlattenOpenTrades("early close " + early);
            // Daily close (day session only, so a trade placed in the evening is not closed at once)
            if (live && t >= PXStore.I("FlattenTime", 155500) && t < 180000) FlattenOpenTrades("daily close time");
            int m = et.Hour * 60 + et.Minute;
            TrackDay(m, o, c);
            if (live && i >= b.Count - 2) CheckRule(et, m, c);   // newest bar only: no old signals after a data gap
        }

        // ---------------- the 5-a-day strategy: what U7 follows for it. The rules themselves are in PXFive.
        readonly double[] day = new double[391];     // today's closes by minute after 9:30; [0] = the 9:30 open (NaN = not seen)
        int dayAt;                                   // last minute filled in
        readonly List<string> blown = new List<string>();   // accounts that hit their floor today
        PXLevels levels;                             // last week's high and low and the average range, for curDate
        BarsRequest hist;
        DateTime histAsked = DateTime.MinValue;

        void TrackDay(int m, double open, double close)
        {
            int j = m - 570;
            if (j < 1 || j > 390) return;
            if (j == 1) { day[0] = open; dayAt = 0; }
            if (double.IsNaN(day[0]) || j <= dayAt) return;
            for (int k = dayAt + 1; k < j; k++) day[k] = day[dayAt];   // minutes without a trade
            day[j] = close; dayAt = j;
        }

        void DropLevels()
        {
            BarsRequest h = hist; hist = null; levels = null; histAsked = DateTime.MinValue; PXRisk.StrategyRange = 0; day[0] = double.NaN; dayAt = 0;
            if (h != null) try { h.Dispose(); } catch { }
        }

        // Loads about six weeks of 1-minute bars once per trading day; tries again every 2 minutes while something is missing.
        void LoadLevels()
        {
            if (!Running || inst == null || curDate == DateTime.MinValue || AlertRule == "Off") return;
            int days = PXFive.Read().RangeDays;
            if (levels != null && levels.For == curDate && levels.Days == days && levels.Error.Length == 0) return;
            if (levels == null || levels.For != curDate) PXRisk.StrategyRange = 0;   // never yesterday's stop
            if ((DateTime.Now - histAsked).TotalSeconds < 120 && (hist != null || (levels != null && levels.For == curDate && levels.Days == days))) return;
            if (hist != null) try { hist.Dispose(); } catch { }
            DateTime want = curDate; histAsked = DateTime.Now;
            var q = new BarsRequest(inst, 40000);
            q.BarsPeriod = new BarsPeriod { BarsPeriodType = BarsPeriodType.Minute, Value = 1 };
            q.TradingHours = inst.MasterInstrument.TradingHours;
            q.MergePolicy = MergePolicy.MergeBackAdjusted;   // last week's prices of the old contract, moved to the level of this one
            hist = q;
            q.Request((r, ec, msg) =>
            {
                PXLevels l;
                try { l = ec != ErrorCode.NoError ? new PXLevels { For = want, Days = days, Error = "NinjaTrader could not load the price history (" + msg + ")" } : PXFive.Levels(r.Bars.Count, i => ToEt(r.Bars.GetTime(i)), i => r.Bars.GetHigh(i), i => r.Bars.GetLow(i), want, days); }
                catch (Exception ex) { l = new PXLevels { For = want, Days = days, Error = "the price history could not be read (" + ex.Message + ")" }; }
                lock (gate)
                {
                    if (hist != q) return;           // stopped, or asked again since
                    hist = null;
                    if (want != curDate) return;     // a new day began meanwhile: the next check asks for it
                    levels = l; PXRisk.StrategyRange = l.Error.Length == 0 ? l.Range : 0;
                    PXStore.Log("engine", "LEVELS for " + want.ToString("yyyy-MM-dd") + ": " + (l.Error.Length > 0 ? "NOT USABLE, " + l.Error : l.Text()));
                }
                try { r.Dispose(); } catch { }
            });
        }

        // A setting or price history that keeps the rule from working ("" = fine or still loading).
        public string RuleProblem()
        {
            if (AlertRule == "Off") return "";
            string e = PXFive.Read().Error;
            if (e.Length > 0) return "No signals: " + e;
            lock (gate)
            {
                if (!Running) return "";
                if (levels != null && levels.For == curDate && levels.Error.Length > 0) return "No signals: " + levels.Error + ". U7 tries again every 2 minutes.";
                DateTime et = NowEt(); int m = et.Hour * 60 + et.Minute;
                if (TradingDate(et) == curDate && m >= 573 && m < 960 && MarketOpen(et) && double.IsNaN(day[0])) return "No signals today: the first bar after 9:30 is missing. Press Stop, then Start, to load it again.";
            }
            return "";
        }

        int OpenNow(out int dir)
        {
            int n = 0; dir = 0; bool mixed = false;
            foreach (PXRuntime r in rt.Values)
                if (r.InTrade && !blown.Contains(r.Account)) { n++; if (dir != 0 && r.Dir != dir) mixed = true; dir = r.Dir; }
            if (mixed) dir = 0;
            return n;
        }

        // Trades started today on all accounts together: closed ones from the trade log, plus the open ones.
        int StartedToday()
        {
            int n = rt.Values.Count(r => r.InTrade);
            lock (PXStore.Gate)
                for (int i = PXStore.Trades.Count - 1; i >= 0; i--)
                {
                    DateTime d = PXPayout.TradingDay(PXStore.Trades[i].Time);
                    if (d < curDate) break;
                    if (d == curDate && PXStore.Trades[i].Strategy != "Test") n++;
                }
            return n;
        }

        // Called for every newly closed bar. m = its closing minute, New York.
        void CheckRule(DateTime et, int m, double price)
        {
            if (AlertRule == "Off" || Paused) return;
            PXFiveCfg c = PXFive.Read();
            if (!c.IsCheck(m) || et.Date != curDate || PXCal.EarlyClose(et) > 0 || PXCal.InClosure(et)) return;
            string no = RuleProblem();
            if (no.Length == 0 && (levels == null || levels.For != curDate)) no = "No signals yet: the price history is still loading.";
            if (no.Length > 0) { PXStore.Log("engine", et.ToString("HH:mm") + " " + no); return; }
            string why; int openDir, open = OpenNow(out openDir), started = StartedToday();
            int side = PXFive.Side(c, day, m, levels.High, levels.Low, out why);
            bool extra; int go = PXFive.Decide(c, m, side, started, open, openDir, blown.Count, out extra);
            if (go == 0 || Ready(null).Count == 0) return;
            if (extra) why = "catch-up, trade " + (started + 1) + " was due by " + PXFive.Clock(c.Due[started]) + ", same side as the open trade";
            RaiseAlert(go, "5 a day", why, price);
        }

        // Blown today, kept on disk so that a restart does not forget them.
        static string BlownPath { get { return Path.Combine(PXStore.Dir, "state", "blown-today.txt"); } }
        void SaveBlown()
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(BlownPath)); File.WriteAllText(BlownPath, curDate.ToString("yyyy-MM-dd") + ";" + string.Join(";", blown.ToArray())); }
            catch (Exception ex) { PXStore.Log("engine", "blown-today " + ex.Message); }
        }
        void LoadBlown()
        {
            try
            {
                blown.Clear();
                if (!File.Exists(BlownPath)) return;
                string[] p = File.ReadAllText(BlownPath).Trim().Split(';');
                if (p[0] == curDate.ToString("yyyy-MM-dd")) foreach (string a in p.Skip(1)) if (a.Length > 0 && !blown.Contains(a)) blown.Add(a);
            }
            catch (Exception ex) { PXStore.Log("engine", "blown-today " + ex.Message); }
        }
        void Blew(PXRuntime r, PXFirm f)
        {
            // an account that was already dead when the day began does not count again
            if (blown.Contains(r.Account) || (r.TradesToday == 0 && r.DayStart - r.Floor < PXRisk.Spent(f))) return;
            blown.Add(r.Account); SaveBlown();
            PXStore.Log("engine", "BLOWN today: " + blown.Count + " (" + r.Account + ")");
        }
        // The same name goes on with a new balance: today's loss still counts, and it can blow once more.
        void BlownReplaced(string account)
        {
            int i = blown.IndexOf(account);
            if (i >= 0) { blown[i] = account + " (replaced)"; SaveBlown(); }
        }

        // Why the day's limit on blown accounts allows no new trade now, or null.
        string BlownBlock()
        {
            int max = PXStore.I("StopAfterBlown", 3), dir, open;
            if (max <= 0) return null;
            if (blown.Count >= max) return "Done for today: " + blown.Count + " accounts blew. The limit is StopAfterBlown on the Settings tab.";
            open = OpenNow(out dir);
            return blown.Count + open < max ? null : (blown.Count > 0 ? blown.Count + " blown and " : "") + open + " still open. If every open trade loses, that makes " + max + " blown accounts, the limit for one day. Wait until a trade closes.";
        }

        void ResetAlerts() { alert = null; AlertsToday = 0; AlertsTaken = 0; AlertsMissed = 0; takenSec = 0; }

        // A signal: if an account can take it, it waits for your click. One signal at a time, the newest counts.
        void RaiseAlert(int dir, string rule, string note, double price)
        {
            EndAlert(Alert == null ? "missed" : "replaced by a newer signal", "");
            int sec = Math.Max(5, PXStore.I("SignalValidSec", 120));
            var a = new PXAlert { Id = Interlocked.Increment(ref alertIds), Dir = dir, Rule = rule, Note = note, Price = price, At = DateTime.Now, Until = DateTime.Now.AddSeconds(sec) };
            AlertsToday++; LastSignal = NowEt().ToString("HH:mm") + " " + a.Side + " (" + rule + ")";
            alert = a;                               // set first: Next() then looks for an account that may take this side
            PXNext n = Next();
            string no = n.Block.Length > 0 ? n.Block : dir > 0 ? n.BuyBlock : n.SellBlock;
            if (no.Length == 0) { PXStore.Log("engine", "SIGNAL " + a.Side + " [" + rule + "] at " + price + ", next up " + n.Account); return; }
            alert = null; AlertsMissed++; LastSignal += " (no account could take it)";
            PXStore.LogSignal(a, "no account could take it: " + no, "", LastPrice);
        }

        void EndAlert(string result, string account)
        {
            PXAlert a = alert;
            if (a == null) return;
            alert = null;
            if (result == "taken") { AlertsTaken++; takenSec += (DateTime.Now - a.At).TotalSeconds; } else AlertsMissed++;
            PXStore.LogSignal(a, result, account, LastPrice);
        }

        // Another rule was picked: a signal of the old one no longer counts.
        public void RuleChanged() { lock (gate) { EndAlert("rule changed", ""); } }

        // "Not this one" on the pop-up.
        public void DismissAlert(int id) { lock (gate) { if (alert != null && alert.Id == id) EndAlert("passed by you", ""); } }

        // What the panel shows while no signal is waiting.
        public string AlertLine()
        {
            if (AlertRule == "Off") return "Signal rule: off. You decide when to click.";
            lock (gate)
            {
                if (!Running) return "";
                string no = RuleProblem();
                if (no.Length > 0) return no;
                PXFiveCfg c = PXFive.Read(); DateTime et = NowEt(); int m = et.Hour * 60 + et.Minute, started = StartedToday(), due = c.Due.Count(x => x <= m), dir, max = PXStore.I("StopAfterBlown", 3);
                string s;
                if (TradingDate(et) != et.Date || !MarketOpen(et)) s = "5 a day: starts at " + PXFive.Clock(c.Start) + " New York time on the next trading day.";
                else if (PXCal.EarlyClose(et) > 0) s = "5 a day: no signals today. The market closes early, and the strategy was only tested on full days.";
                else if (levels == null || levels.For != curDate) s = "5 a day: loading the price history...";
                else if (m > c.End) s = "5 a day: done for today, the last entry time is " + PXFive.Clock(c.End) + " New York.";
                else if (m < c.Start) s = "5 a day: the first check is at " + PXFive.Clock(c.Start) + " New York.";
                else s = "5 a day: watching until " + PXFive.Clock(c.End) + " New York." + (OpenNow(out dir) > 0 && started >= due ? " On schedule, so it waits for the open trade." : "");
                return s + "   Trades started: " + started + (c.Due.Length > started ? " (number " + (started + 1) + " is due by " + PXFive.Clock(c.Due[started]) + ")" : "") + "   Blown today: " + blown.Count + (max > 0 ? " of " + max : "") +
                    "   Signals: " + AlertsToday + ", " + AlertsTaken + " taken" + (AlertsTaken > 0 ? " (" + (takenSec / AlertsTaken).ToString("F0") + " s on average)" : "") + ".";
            }
        }

        // Points the price has moved since the signal, in its direction: plus = you would now enter at a worse price.
        public double AlertMove(PXAlert a) { return LastPrice > 0 ? (LastPrice - a.Price) * a.Dir : 0; }

        // ---------------- entries: one signal or click = ONE account
        // Order: Priority column (1, 2, 3 ... then 0 = unnumbered), then fewest trades today, then Funded before Eval, then by name.
        static List<KeyValuePair<PXRuntime, PXAccount>> InLine(IEnumerable<KeyValuePair<PXRuntime, PXAccount>> elig)
        {
            return elig.OrderBy(x => x.Value.Priority > 0 ? x.Value.Priority : int.MaxValue)
                .ThenBy(x => x.Key.TradesToday)
                .ThenBy(x => "Funded".Equals(x.Value.State, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(x => x.Key.Account, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // Accounts that could take a trade now; the reasons why the others cannot are counted in why.
        List<KeyValuePair<PXRuntime, PXAccount>> Ready(Dictionary<string, int> why)
        {
            var elig = new List<KeyValuePair<PXRuntime, PXAccount>>();
            foreach (PXRuntime r in rt.Values)
            {
                PXAccount a = AccountRow(r.Account);
                if (a == null || !a.Enabled) continue;
                Account ac;
                string no = r.Halted ? "halted" : r.Offline || !accts.TryGetValue(r.Account, out ac) ? "offline" : r.HaltedToday && !r.InTrade ? "done for today"
                    : r.InTrade || !IsFlat(ac) ? "in a trade" : a.MaxTradesPerDay > 0 && r.TradesToday >= a.MaxTradesPerDay ? "done for today" : r.Equity <= 0 ? "without a balance yet" : null;
                if (no == null) elig.Add(new KeyValuePair<PXRuntime, PXAccount>(r, a));
                else if (why != null) { int n; why.TryGetValue(no, out n); why[no] = n + 1; }
            }
            return elig;
        }

        int TotalOpen() { int q = 0; foreach (PXRuntime r in rt.Values) if (r.InTrade) q += r.Qty; return q; }

        // ---------------- manual trading: the Next up panel and the BUY / SELL buttons
        // Why no trade may be opened at all right now, or null.
        string EntryBlock()
        {
            if (!Running) return "Press Start first.";
            if (Paused) return "New trades are paused: " + PauseReason + ". Press Stop, then Start, to go on.";
            DateTime et = NowEt();
            int t = et.Hour * 10000 + et.Minute * 100 + et.Second, flat = PXStore.I("FlattenTime", 155500), early = PXCal.EarlyClose(et);
            if (t >= flat && t < 180000) return "After the daily close time (" + (flat / 10000) + ":" + ((flat / 100) % 100).ToString("00") + " ET). Trading opens again at 18:00 ET.";
            if (early > 0 && t >= PXCal.Minus(early, 5) && t < 180000) return "The market closes early today.";
            string limit = BlownBlock();
            if (limit != null) return limit;
            double age = (DateTime.Now - LastPriceTime).TotalSeconds;
            if (age > 60 * Math.Max(1, PXStore.I("HeartbeatMinutes", 3))) return "No live price" + (LastPriceTime == DateTime.MinValue ? " yet." : " for " + (age / 60).ToString("F0") + " minutes.") + " Check the data connection, or the market is closed.";
            return null;
        }

        // The account your next click trades, with everything it would send.
        public PXNext Next()
        {
            lock (gate)
            {
                var n = new PXNext { Block = EntryBlock() ?? "" };
                if (!Running || inst == null) return n;
                var why = new Dictionary<string, int>();
                int maxTotal = PXStore.I("MaxTotalContracts", 0), room = maxTotal > 0 ? maxTotal - TotalOpen() : int.MaxValue;
                double pv = inst.MasterInstrument.PointValue;
                var line = new List<Tuple<PXRuntime, PXAccount, PXFirm, PXPlan>>();
                foreach (var x in InLine(Ready(why)))
                {
                    PXFirm f = PXStore.FindFirm(x.Value.Firm);
                    if (f == null) continue;
                    PXPlan p = PXRisk.Plan(x.Value, f, x.Key.Equity, x.Key.Floor, x.Key.DayStart, pv);
                    if (p.Qty > 0 && p.Qty > room) { int q0 = p.Qty; p.Qty = Math.Max(0, room); p.RiskUsd *= (double)p.Qty / q0; p.WinUsd *= (double)p.Qty / q0; p.Note = "cut by MaxTotalContracts"; }
                    if (p.Qty < 1) { int c; why.TryGetValue("too small to size", out c); why["too small to size"] = c + 1; continue; }
                    line.Add(Tuple.Create(x.Key, x.Value, f, p));
                }
                n.Ready = line.Count;
                n.Others = string.Join(", ", why.Select(k => k.Value + " " + k.Key).ToArray());
                if (line.Count == 0) { if (n.Block.Length == 0) n.Block = "No account can trade now" + (n.Others.Length > 0 ? " (" + n.Others + ")." : ". Enable one on the Accounts tab."); return n; }
                if (line.All(x => skipped.Contains(x.Item1.Account))) skipped.Clear();   // went all the way round
                // skipped accounts go to the back of the line, a picked account to the front
                line = line.OrderBy(x => x.Item1.Account == pinned ? 0 : skipped.Contains(x.Item1.Account) ? 2 : 1).ToList();
                PXAlert al = Alert;
                if (al != null && HedgeBlock(line[0].Item2, line[0].Item3, al.Dir) != null)
                {
                    // the first in line would hedge on this signal: bring up the first account that may take it
                    int free = line.FindIndex(x => HedgeBlock(x.Item2, x.Item3, al.Dir) == null);
                    if (free > 0) { var x = line[free]; line.RemoveAt(free); line.Insert(0, x); }
                }
                var top = line[0];
                PXPlan pl = top.Item4;
                n.Account = top.Item1.Account; n.Firm = top.Item2.Firm; n.State = top.Item2.State; n.Stage = pl.Stage; n.Why = pl.Why; n.Note = pl.Note; n.Rule = pl.Rule;
                n.Qty = pl.Qty; n.StopPts = pl.StopPts; n.TgtPts = Math.Round(pl.TgtPts, 2); n.Rr = pl.Rr; n.Risk = pl.RiskUsd; n.Win = pl.WinUsd; n.Buffer = pl.Buffer;
                n.Picked = n.Account == pinned;
                n.BuyBlock = HedgeBlock(top.Item2, top.Item3, 1) ?? ""; n.SellBlock = HedgeBlock(top.Item2, top.Item3, -1) ?? "";
                n.Line = line.Select(x => x.Item1.Account).ToList();
                n.After = n.Line.Skip(1).Take(3).ToList();
                return n;
            }
        }

        public void SkipNext(string account)
        {
            lock (gate) { if (string.IsNullOrEmpty(account)) return; skipped.Add(account); if (pinned == account) pinned = ""; }
        }

        // Puts one account first in line for the next click.
        public string Pick(string account)
        {
            lock (gate)
            {
                pinned = account ?? ""; skipped.Remove(pinned);
                PXNext n = Next();
                if (n.Account == pinned) return pinned + " is next up.";
                pinned = "";
                return account + " cannot trade now. See its Status below.";
            }
        }

        // BUY (dir 1) or SELL (dir -1). shown = what the panel displayed when you clicked: if anything changed since, nothing is sent.
        // alertId = the signal the clicked button belonged to (0 = none): if that signal has ended, nothing is sent.
        public string ManualTrade(int dir, PXNext shown, int alertId = 0)
        {
            lock (gate)
            {
                string no = "Nothing sent: ", side = dir > 0 ? "BUY" : "SELL";
                if ((DateTime.Now - lastClick).TotalSeconds < PXStore.D("ManualClickGapSec", 2)) return no + "second click too soon after the last one.";
                PXAlert al = Alert;
                if (alertId > 0 && (al == null || al.Id != alertId || al.Dir != dir)) return no + "that signal has ended.";
                if (al != null && al.Dir != dir) return no + "the signal says " + al.Side + ". Pass on it first to trade the other way.";
                PXRuntime r; Account ac = null; PXAccount a = null; PXFirm f = null;
                if (shown == null || string.IsNullOrEmpty(shown.Account)) return no + "no account is next up.";
                if (rt.TryGetValue(shown.Account, out r) && accts.TryGetValue(shown.Account, out ac) && (a = AccountRow(shown.Account)) != null) f = PXStore.FindFirm(a.Firm);
                if (r != null && ac != null && f != null) UpdateOne(r, a, f, ac);   // newest balance first
                PXNext n = Next();
                if (n.Block.Length > 0) return no + n.Block;
                if (!n.SameTrade(shown)) return no + "the next trade changed since the panel was drawn. Check it and click again.";
                string hedge = dir > 0 ? n.BuyBlock : n.SellBlock;
                if (hedge.Length > 0) return no + "it would hedge. " + hedge;
                lastClick = DateTime.Now;
                int q = Enter(r, al == null ? "MANUAL" : "SIGNAL", dir, PXStore.I("MaxTotalContracts", 0), TotalOpen());
                if (q < 1) return no + "see logs\\" + n.Account + ".log for the reason.";
                skipped.Clear(); pinned = "";
                if (al != null) EndAlert("taken", n.Account);
                SignalsToday++; LastSignal = NowEt().ToString("HH:mm") + " your " + side;
                return side + " sent: " + q + " " + inst.MasterInstrument.Name + " on " + n.Account + ", stop " + n.StopPts + " and target " + n.TgtPts + " points from the fill, risk $" + n.Risk.ToString("N0") + ".";
            }
        }

        // ---------------- hedge guard (v13.1)
        // Returns why the entry is blocked, or null when it may go ahead.
        string HedgeBlock(PXAccount a, PXFirm f, int sig)
        {
            string scope = PXStore.S("HedgeGuard", "Firm").Trim();
            if (scope.Equals("Off", StringComparison.OrdinalIgnoreCase)) return null;
            string cross = PXStore.S("HedgeCrossFirm", "Lucid;FTMO");
            string co = PXHedge.CompanyOf(f, a.Firm);
            string grp = PXHedge.Group(inst.MasterInstrument.Name);
            PXHedge.Exposure e = PXHedge.Conflict(co, grp, sig, HedgeExposures(), scope, cross);
            if (e == null) return null;
            return "wants " + (sig > 0 ? "Long " : "Short ") + inst.MasterInstrument.Name + " at " + co + ", but " + e.Account + " (" + e.Company + ") has " +
                e.What + " " + (e.Dir > 0 ? "Long" : "Short") + " [" + e.Group + "]; HedgeGuard=" + scope;
        }

        // What every Accounts-tab account holds or is entering, enabled or not, by product group.
        List<PXHedge.Exposure> HedgeExposures()
        {
            var list = new List<PXHedge.Exposure>();
            List<PXAccount> rows;
            lock (PXStore.Gate) { rows = PXStore.Accounts.ToList(); }
            foreach (PXAccount a in rows)
            {
                if (a == null || string.IsNullOrEmpty(a.Account)) continue;
                string co = PXHedge.CompanyOf(PXStore.FindFirm(a.Firm), a.Firm);
                Account ac;
                if (!accts.TryGetValue(a.Account, out ac)) ac = FindAccount(a.Account);
                var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (ac != null)
                {
                    // open positions, including partly filled entries and partly filled exits
                    lock (ac.Positions)
                    {
                        foreach (Position p in ac.Positions)
                        {
                            if (p.Instrument == null || p.MarketPosition == MarketPosition.Flat) continue;
                            string g = PXHedge.Group(p.Instrument.MasterInstrument.Name);
                            held.Add(g);
                            list.Add(new PXHedge.Exposure { Account = a.Account, Company = co, Group = g,
                                What = "open " + p.Quantity + " " + p.Instrument.MasterInstrument.Name, Dir = p.MarketPosition == MarketPosition.Long ? 1 : -1 });
                        }
                    }
                    // working orders that would open a position (Buy / SellShort) in a group the account is flat in;
                    // in a group it already holds, they are exits or adds and the position above already counts
                    lock (ac.Orders)
                    {
                        foreach (Order o in ac.Orders)
                        {
                            if (o.Instrument == null) continue;
                            if (o.OrderState == OrderState.Filled || o.OrderState == OrderState.Cancelled || o.OrderState == OrderState.Rejected || o.OrderState == OrderState.Unknown) continue;
                            int d = o.OrderAction == OrderAction.Buy ? 1 : o.OrderAction == OrderAction.SellShort ? -1 : 0;
                            if (d == 0) continue;
                            string g = PXHedge.Group(o.Instrument.MasterInstrument.Name);
                            if (held.Contains(g)) continue;
                            list.Add(new PXHedge.Exposure { Account = a.Account, Company = co, Group = g,
                                What = "working order " + o.Name + " " + o.Instrument.MasterInstrument.Name, Dir = d });
                        }
                    }
                }
                // a U7 entry sent but not yet seen as a fill or working order
                PXRuntime r2;
                if (rt.TryGetValue(a.Account, out r2) && r2.InTrade && !r2.ExitsPlaced && r2.Dir != 0)
                    list.Add(new PXHedge.Exposure { Account = a.Account, Company = co, Group = PXHedge.Group(inst.MasterInstrument.Name),
                        What = "U7 entry in progress " + inst.MasterInstrument.Name, Dir = r2.Dir });
            }
            return list;
        }

        PXAccount AccountRow(string name)
        {
            lock (PXStore.Gate) { return PXStore.Accounts.FirstOrDefault(x => x.Account == name); }
        }

        int Enter(PXRuntime r, string from, int sig, int maxTotal, int totalOpen)
        {
            PXAccount a = AccountRow(r.Account);
            if (a == null) return 0;
            PXFirm f = PXStore.FindFirm(a.Firm);
            Account ac; accts.TryGetValue(r.Account, out ac);
            if (f == null || ac == null) { PXStore.Log(r.Account, "SKIP missing firm/account"); return 0; }
            if (ac.ConnectionStatus != ConnectionStatus.Connected) { PXStore.Log(r.Account, "SKIP not connected"); return 0; }

            // v13.1 hedge guard: never take the opposite side of what another account in scope holds or is entering
            string hedge = HedgeBlock(a, f, sig);
            if (hedge != null) { HedgeSkipsToday++; PXStore.Log(r.Account, "SKIP hedge guard: " + hedge); return 0; }

            UpdateOne(r, a, f, ac);
            if (r.Halted || r.HaltedToday) return 0;

            double pv = inst.MasterInstrument.PointValue;
            double buffer = r.Equity - r.Floor;
            PXPlan plan = PXRisk.Plan(a, f, r.Equity, r.Floor, r.DayStart, pv);
            int qty = plan.Qty;
            if (maxTotal > 0) qty = Math.Min(qty, maxTotal - totalOpen);
            if (qty < 1)
            {
                PXStore.Log(r.Account, "SKIP [" + plan.Stage + "] " + plan.Note + " buffer=" + buffer.ToString("F0"));
                return 0;
            }

            // expected win rate: fixed, or (auto) the one that gives ExpectedEdgeR at this RR: p*RR - (1-p) = edge -> p = (1+edge)/(1+RR)
            string ew = (PXStore.S("ExpectedWinRate", "auto") ?? "").Trim();
            double winP;
            if (!double.TryParse(ew, NumberStyles.Float, CultureInfo.InvariantCulture, out winP) || winP <= 0 || winP >= 1)
                winP = Math.Min(0.95, (1 + PXStore.D("ExpectedEdgeR", 0)) / (1 + Math.Max(0.1, plan.Rr)));
            r.Dir = sig; r.Qty = qty; r.StopPts = plan.StopPts; r.TgtPts = plan.TgtPts; r.Rr = plan.Rr; r.Stage = plan.Stage;
            r.StratName = "Manual";
            r.PlannedRisk = plan.RiskUsd * qty / plan.Qty;
            r.NewFills(); r.Aim = plan.Aim * qty / plan.Qty; r.AimQty = qty; r.WinCost = plan.Cost; r.Exact = plan.Exact && qty == plan.Qty;
            r.ExpR = winP * plan.Rr - (1 - winP);
            r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
            r.ExitsPlaced = false; r.InTrade = true; r.EntryTime = DateTime.Now; r.SessionName = from;
            r.TradesToday++;

            try
            {
                Order o = ac.CreateOrder(inst, sig > 0 ? OrderAction.Buy : OrderAction.SellShort, OrderType.Market,
                    OrderEntry.Manual, TimeInForce.Day, qty, 0, 0, "", "PB-entry", Core.Globals.MaxDate, null);
                ac.Submit(new[] { o });
                EntriesToday++;
                PXStore.Log(r.Account, "ENTRY [" + from + "] " + (sig > 0 ? "Long" : "Short") + " stage=" + plan.Stage + " (" + plan.Why + ") qty=" + qty +
                    " stop=" + plan.StopPts + " tgt=" + Math.Round(r.TgtPts, 2) + " RR=" + plan.Rr + " risk=$" + Math.Round(r.PlannedRisk) +
                    (plan.Note.Length > 0 ? " note: " + plan.Note : "") + " buffer=" + buffer.ToString("F0"));
                return qty;
            }
            catch (Exception ex)
            {
                r.InTrade = false;
                r.TradesToday = Math.Max(0, r.TradesToday - 1);
                ErrorsToday++;
                PXStore.Log(r.Account, "ENTRY FAILED " + ex.Message);
                return 0;
            }
        }

        // ---------------- fills -> bracket
        void OnExec(object sender, ExecutionEventArgs e)
        {
            try
            {
                Account ac = sender as Account;
                if (ac == null || e.Execution == null || e.Execution.Order == null) return;
                lock (gate)
                {
                    PXRuntime r;
                    if (!rt.TryGetValue(ac.Name, out r)) return;
                    Order o = e.Execution.Order;
                    CountFill(r, e.Execution);
                    // NinjaTrader can report the execution before the order shows Filled, so also check the filled quantity
                    if (o.Name == "PB-entry" && !r.ExitsPlaced && (o.OrderState == OrderState.Filled || (o.Quantity > 0 && o.Filled >= o.Quantity)))
                        PlaceExits(ac, r, o.AverageFillPrice, o.Filled);
                    else if ((o.Name == "PB-stop" || o.Name == "PB-tgt") && o.OrderState == OrderState.Filled && (o.Quantity >= r.Qty || r.OutQty >= r.Qty || IsFlat(ac)))
                        CloseTrade(ac, r);   // with a split target only once both parts are out
                }
            }
            catch (Exception ex) { PXStore.Log("engine", "OnExec error " + ex.Message); }
        }

        // Adds up what the fills of the open trade cost: NinjaTrader gives the commission with every execution.
        void CountFill(PXRuntime r, Execution x)
        {
            if (!r.InTrade || x.Quantity <= 0 || !Ours(x.Order.Instrument)) return;
            if (!string.IsNullOrEmpty(x.ExecutionId) && !r.Fills.Add(x.ExecutionId)) return;   // the same fill reported again
            bool buy = x.Order.OrderAction == OrderAction.Buy || x.Order.OrderAction == OrderAction.BuyToCover;
            r.Fees += Math.Abs(x.Commission); r.Flow += (buy ? -1 : 1) * x.Price * x.Quantity;
            if (buy == (r.Dir > 0)) r.InQty += x.Quantity; else r.OutQty += x.Quantity;
        }

        // Cost of one contract for the finished trade. The account's own result decides (it includes fees that are not on the fills);
        // the commission on the fills is used when that result is not up to date yet.
        double CostOf(PXRuntime r, double pnl)
        {
            if (r.Qty <= 0 || r.InQty != r.Qty || r.OutQty != r.Qty) return -1;
            double fills = r.Fees / r.Qty, book = (r.Flow * inst.MasterInstrument.PointValue - pnl) / r.Qty;
            bool ok = pnl != 0 && book > -0.01 && book <= 6 && (r.Fees <= 0 || Math.Abs(book - fills) <= 1);
            return Math.Round(Math.Max(0, ok ? book : fills), 4);
        }

        // Order rejections: an entry that is rejected frees the account at once; a rejected stop or target means the
        // position is not protected (OCO cancels the partner), so it is closed at market.
        void OnOrder(object sender, OrderEventArgs e)
        {
            try
            {
                Account ac = sender as Account;
                if (ac == null || e.Order == null) return;
                string n = e.Order.Name ?? "";
                if (!n.StartsWith("PB-")) return;
                lock (gate)
                {
                    PXRuntime r;
                    if (!rt.TryGetValue(ac.Name, out r)) return;
                    if (e.OrderState == OrderState.Rejected) { ErrorsToday++; PXStore.Log(r.Account, "REJECTED " + n + " (" + e.Order.OrderAction + " " + e.Order.OrderType + " " + e.Order.Quantity + ")"); }
                    if (n == "PB-entry" && (e.OrderState == OrderState.Rejected || e.OrderState == OrderState.Cancelled) && e.Order.Filled == 0 && r.InTrade && !r.ExitsPlaced)
                    {
                        r.InTrade = false;
                        r.TradesToday = Math.Max(0, r.TradesToday - 1);
                        PXStore.AddAction(2, "CHECK ACCOUNT", r.Account, "", "An entry order was " + e.OrderState.ToString().ToLowerInvariant() + " (see the NinjaTrader Log tab for the reason). The account is free again.");
                    }
                    else if ((n == "PB-stop" || n == "PB-tgt") && e.OrderState == OrderState.Rejected && inst != null && !IsFlat(ac))
                    {
                        PXStore.Log(r.Account, "exit order rejected, closing the position so it is not left without a stop");
                        PXStore.AddAction(1, "CHECK ACCOUNT", r.Account, "", "A " + (n == "PB-stop" ? "stop" : "target") + " order was rejected (reason in the NinjaTrader Log tab), so U7 closed the position. Check the Orders tab.");
                        try { FlatAcct(ac); } catch { }
                    }
                }
            }
            catch (Exception ex) { PXStore.Log("engine", "OnOrder error " + ex.Message); }
        }

        double LastPrice;            // latest MNQ price from the data feed (forming bar's close)
        DateTime LastPriceTime = DateTime.MinValue;

        void PlaceExits(Account ac, PXRuntime r, double fill, int qty)
        {
            r.EntryPrice = fill; r.ExitsPlaced = true;
            // The average fill can lie between two ticks. Round away from the entry: a stop rounded towards it could leave a few dollars.
            double stopPx = inst.MasterInstrument.RoundToTickSize(r.Dir > 0 ? Math.Floor((fill - r.StopPts) * 4 + 1e-4) / 4 : Math.Ceiling((fill + r.StopPts) * 4 - 1e-4) / 4);
            double tgtPx = inst.MasterInstrument.RoundToTickSize(r.Dir > 0 ? Math.Ceiling((fill + r.TgtPts) * 4 - 1e-4) / 4 : Math.Floor((fill - r.TgtPts) * 4 + 1e-4) / 4), tgtPx2 = 0; int q2 = 0;
            if (r.Aim > 0 && r.AimQty > 0)
            {
                // the entry just showed its commission (a sim is charged exactly that, also when it is nothing); leaving costs the same again
                double pv = inst.MasterInstrument.PointValue, cost = r.InQty == qty && (r.Fees > 0 || PXBooks.IsSim(r.Account)) ? 2 * r.Fees / qty : r.WinCost, p1, p2; int q1;
                PXRisk.Targets(r.Dir, fill, qty, pv, r.Aim * qty / r.AimQty, cost, r.Exact && qty == r.AimQty, out p1, out q1, out p2, out q2);
                tgtPx = inst.MasterInstrument.RoundToTickSize(p1); if (q2 > 0) tgtPx2 = inst.MasterInstrument.RoundToTickSize(p2);
                r.TgtPts = Math.Abs((tgtPx * q1 + tgtPx2 * q2) / qty - fill);
            }
            OrderAction act = r.Dir > 0 ? OrderAction.Sell : OrderAction.BuyToCover;
            // If price is already past the stop or the target (possible when a position is taken over late), a stop or
            // limit there would be rejected by NinjaTrader (and its OCO partner cancelled). Close the trade at market instead.
            double px = LastPrice;
            if (px > 0 && (DateTime.Now - LastPriceTime).TotalSeconds < 120)
            {
                bool pastStop = r.Dir > 0 ? px <= stopPx : px >= stopPx;
                bool pastTgt = r.Dir > 0 ? px >= tgtPx : px <= tgtPx;
                if (pastStop || pastTgt)
                {
                    PXStore.Log(r.Account, "price " + px + " already past the " + (pastStop ? "stop " + stopPx : "target " + tgtPx) + " (entry " + fill + "): closing at market instead of placing exits");
                    try { FlatAcct(ac); } catch { }
                    return;
                }
            }
            string oco = Guid.NewGuid().ToString();
            try
            {
                var send = new List<Order>();
                for (int k = 0; k < (q2 > 0 ? 2 : 1); k++)   // a split target gives each part its own stop
                {
                    int n = q2 <= 0 ? qty : k == 0 ? qty - q2 : q2; string id = k == 0 ? oco : Guid.NewGuid().ToString();
                    send.Add(ac.CreateOrder(inst, act, OrderType.StopMarket, OrderEntry.Manual, TimeInForce.Gtc, n, 0, stopPx, id, "PB-stop", Core.Globals.MaxDate, null));
                    send.Add(ac.CreateOrder(inst, act, OrderType.Limit, OrderEntry.Manual, TimeInForce.Gtc, n, k == 0 ? tgtPx : tgtPx2, 0, id, "PB-tgt", Core.Globals.MaxDate, null));
                }
                ac.Submit(send.ToArray());
                r.ExitsSentAt = DateTime.Now;
                PXStore.Log(r.Account, "FILL entry @" + fill + " stop " + stopPx + " target " + tgtPx + (q2 > 0 ? " (" + q2 + " of " + qty + " at " + tgtPx2 + ")" : ""));
            }
            catch (Exception ex)
            {
                ErrorsToday++;
                PXStore.Log(r.Account, "EXIT ORDERS FAILED, flattening: " + ex.Message);
                PXStore.AddAction(1, "FIX", r.Account, "", "Exit orders failed, position flattened. Check the account in NinjaTrader before re-enabling.");
                try { FlatAcct(ac); } catch { }
            }
        }

        void CloseTrade(Account ac, PXRuntime r)
        {
            if (!r.InTrade) return;
            r.InTrade = false;
            double pnl = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar) - r.RealizedAtEntry;
            PXAccount a = AccountRow(r.Account);
            var tr = new PXTrade
            {
                Time = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), Account = r.Account,
                Firm = a != null ? a.Firm : "", State = a != null ? a.State : "", SizeK = a != null ? a.SizeK : 0,
                Session = r.SessionName, Side = r.Dir > 0 ? "Long" : "Short", Qty = r.Qty, Pnl = Math.Round(pnl, 2),
                R = r.PlannedRisk > 0 ? Math.Round(pnl / r.PlannedRisk, 3) : 0, ExpR = Math.Round(r.ExpR, 3),
                Stage = r.Stage, RiskUsd = Math.Round(r.PlannedRisk, 2), StopPts = r.StopPts, TgtPts = Math.Round(r.TgtPts, 2), Rr = r.Rr,
                Entry = r.EntryPrice, Strategy = r.StratName, Cost = CostOf(r, pnl)
            };
            PXStore.AddTrade(tr);
            PXStore.Log(r.Account, "CLOSED pnl=" + pnl.ToString("F0") + " R=" + tr.R + " stage=" + r.Stage + (tr.Cost >= 0 ? " commission per contract=" + tr.Cost.ToString("F2") : ""));
            r.NewFills();
            if (r.StratName != "adopted") CheckDecay();
        }

        void CheckDecay()
        {
            int n; double z;
            PXStats.Decay(out n, out z);
            if (n >= 30 && z < -PXStore.D("DecayZ", 2.5) && !Paused)
            {
                PXStore.AddTodo("EDGE DECAY ALARM: live results are " + Math.Abs(z).ToString("F1") + " standard errors below expected over last " + n + " trades");
                if (PXStore.B("AutoPause", true)) { Paused = true; PauseReason = "edge decay"; }
            }
        }

        // ---------------- account state checks
        void Tick()
        {
            try
            {
                lock (gate)
                {
                    if (!Running) return;
                    if (alert != null && Alert == null) EndAlert("missed", "");
                    ConnectMissing();
                    LoadLevels();
                    CheckAccounts();
                    GuardBrackets();
                    if (planDate != DateTime.Now.Date) { planDate = DateTime.Now.Date; PXPlanner.Build(); RollCheck(true); }
                    // detect closes that were not ours (flatten, manual)
                    foreach (PXRuntime r in rt.Values)
                    {
                        Account ac;
                        if (r.InTrade && accts.TryGetValue(r.Account, out ac) && !IsFlat(ac)) { r.FlatChecks = 0; ReadAdopted(r, ac); }
                        // v13.5: only after two checks in a row (3 s apart) see it flat and no U7 stop/target is still working
                        // (or 5 checks if one still is), so a missed or late position update cannot end a live trade
                        if (r.InTrade && r.ExitsPlaced && (DateTime.Now - r.EntryTime).TotalSeconds > 10 && accts.TryGetValue(r.Account, out ac) && IsFlat(ac))
                        {
                            r.FlatChecks++;
                            bool exitWorking = HasWorkingExit(ac);
                            if (r.FlatChecks >= 5 || (r.FlatChecks >= 2 && !exitWorking))
                            {
                                PXStore.Log(r.Account, "seen flat on " + r.FlatChecks + " checks" + (exitWorking ? " (a U7 stop/target is still working)" : "") + ": trade closed. Orders: " + OrdersText(ac));
                                r.FlatChecks = 0;
                                CloseTrade(ac, r);
                            }
                        }
                        // entry filled but the fill event was missed: put the stop and target on now
                        else if (r.InTrade && !r.ExitsPlaced && (DateTime.Now - r.EntryTime).TotalSeconds > 5 && accts.TryGetValue(r.Account, out ac) && !IsFlat(ac))
                        {
                            Position p = OpenPosition(ac);
                            if (p != null) { PXStore.Log(r.Account, "fill event missed, placing exits from the position"); PlaceExits(ac, r, p.AveragePrice, p.Quantity); }
                        }
                        // entry never filled (rejected/cancelled): release the account
                        else if (r.InTrade && !r.ExitsPlaced && (DateTime.Now - r.EntryTime).TotalSeconds > 60 && accts.TryGetValue(r.Account, out ac) && IsFlat(ac))
                        {
                            r.InTrade = false;
                            PXStore.Log(r.Account, "ENTRY NOT FILLED after 60s, released");
                            PXStore.AddAction(2, "CHECK ACCOUNT", r.Account, "", "An entry order did not fill within 60 seconds. Check the Orders tab for a rejection.");
                        }
                    }
                    double cb = PXStore.D("CircuitBreakerLoss", 0);
                    if (cb > 0 && !Paused && PXStats.LedgerNet(PXStore.I("CircuitBreakerDays", 30)) < -cb)
                    {
                        Paused = true; PauseReason = "circuit breaker";
                        PXStore.AddTodo("CIRCUIT BREAKER: operation net over the last " + PXStore.I("CircuitBreakerDays", 30) + " days is below -" + cb.ToString("F0") + ". New entries paused.");
                    }
                }
            }
            catch (Exception ex) { PXStore.Log("engine", "Tick error " + ex.Message); }
        }

        Position OpenPosition(Account ac)
        {
            lock (ac.Positions)
            {
                foreach (Position p in ac.Positions)
                    if (Ours(p.Instrument) && p.MarketPosition != MarketPosition.Flat) return p;
            }
            return null;
        }

        bool IsFlat(Account ac)
        {
            lock (ac.Positions)
            {
                foreach (Position p in ac.Positions)
                    if (Ours(p.Instrument) && p.MarketPosition != MarketPosition.Flat) return false;
            }
            return true;
        }

        // v13.5: the traded contract, by contract rather than by name text: NinjaTrader can show the same contract as
        // "MNQ MAR27" or "MNQ 03-27", and an exact name match can miss open positions (U7 then thinks the trade is closed).
        bool Ours(Instrument i)
        {
            if (i == null || inst == null) return false;
            if (i == inst || i.FullName == inst.FullName) return true;
            return i.MasterInstrument != null && i.MasterInstrument.Name == inst.MasterInstrument.Name && SameContract(i.FullName, inst.FullName);
        }

        // a U7 stop or target on the traded contract that is still working
        bool HasWorkingExit(Account ac)
        {
            lock (ac.Orders)
            {
                foreach (Order o in ac.Orders)
                {
                    if (!Ours(o.Instrument) || (o.Name != "PB-stop" && o.Name != "PB-tgt")) continue;
                    if (o.OrderState != OrderState.Filled && o.OrderState != OrderState.Cancelled && o.OrderState != OrderState.Rejected
                        && o.OrderState != OrderState.CancelPending && o.OrderState != OrderState.CancelSubmitted && o.OrderState != OrderState.Unknown) return true;
                }
            }
            return false;
        }

        void CheckAccounts()
        {
            foreach (PXRuntime r in rt.Values)
            {
                PXAccount a = AccountRow(r.Account);
                Account ac;
                if (a == null || !accts.TryGetValue(r.Account, out ac)) continue;
                PXFirm f = PXStore.FindFirm(a.Firm);
                if (f == null) continue;
                UpdateOne(r, a, f, ac);
            }
        }

        void UpdateOne(PXRuntime r, PXAccount a, PXFirm f, Account ac)
        {
            r.Offline = ac.ConnectionStatus != ConnectionStatus.Connected;
            if (r.Offline) return;
            double eq = ac.Get(AccountItem.NetLiquidation, Currency.UsDollar);
            if (eq <= 0) return;
            r.Equity = eq;

            double init = PXRisk.InitialBalance(a);
            if (r.Peak <= 0) { r.Peak = Math.Max(eq, Math.Max(a.StartBalance, init)); SavePeak(r, a); }
            if (!r.DayStartSet)
            {
                // first look at the account this trading day (equity here = yesterday's close for EOD firms)
                r.DayStart = eq; r.DayStartSet = true; SaveDay(r);
                if (PXRisk.DdType(a, f).Equals("EOD", StringComparison.OrdinalIgnoreCase) && eq > r.Peak) { r.Peak = eq; SavePeak(r, a); }
            }

            // Floor: trails the peak (intraday for Trailing, end of day for EOD) and stops at InitialBalance + LockAbove;
            // after the first payout some firms put it at that lock level. StartBalance (moved after payouts) is NOT used.
            if (PXRisk.DdType(a, f).Equals("Trailing", StringComparison.OrdinalIgnoreCase) && eq > r.Peak) { r.Peak = eq; SavePeak(r, a); }
            r.Floor = PXRisk.Floor(a, f, r.Peak);

            TrackDay(r, a, eq);

            PXRisk.SetCycle(a.Account, r.DayPnl.Values.Count(v => v > 0 && v >= f.WinDayMin), r.DayPnl.Count > 0 ? Math.Max(0, r.DayPnl.Values.Max()) : 0);
            if (inst != null)
            {
                PXPlan np = PXRisk.Plan(a, f, eq, r.Floor, r.DayStart, inst.MasterInstrument.PointValue);
                r.Stage = np.Stage; r.NextPlan = np.Short();
            }

            if (r.Halted) return;

            // with a trade open only a balance under the floor counts: closing a few dollars above it would leave the account alive
            bool open = r.InTrade || !IsFlat(ac), gone = open ? eq < r.Floor : eq <= r.Floor;
            if (gone || (eq - r.Floor < PXRisk.Spent(f) && !open))
            {
                PXStore.AddAction(2, "BUY REPLACEMENT", r.Account, a.Firm, a.SizeK + "K " + a.State + (gone ? " breached" : " used up: only $" + (eq - r.Floor).ToString("F0") + " of room left, too little to trade. The firm still counts it as open until you close or reset it there") + ". 1) Buy a replacement at the firm. 2) Connect it in NinjaTrader. 3) Accounts tab: Import, set Firm/State/StartBalance, tick Enabled. 4) Untick Enabled on this breached row.");
                PXBooks.Failed(a); Blew(r, f);
                HaltAccount(r, ac, "breached"); return;
            }
            double profit = eq - a.StartBalance;
            if (a.State.Equals("Eval", StringComparison.OrdinalIgnoreCase))
            {
                string why;
                bool flat = IsFlat(ac);
                if (EvalPassed(r, a, f, eq, flat, out why))
                {
                    PXStore.AddAction(1, "ACTIVATE FUNDED", r.Account, a.Firm, a.SizeK + "K eval passed (" + why + "). 1) Check the firm shows it passed. 2) Activate the funded account at the firm and connect it in NinjaTrader. 3) Select this line and press Fill it in.");
                    HaltAccount(r, ac, "eval passed"); return;
                }
                // target reached with a trade still open, the cost of closing included: close it to lock the pass in; the pass is checked again once flat
                if (!flat && profit >= PXStore.TargetFor(a, f) + (r.InTrade ? r.Qty * PXStore.D("CostPerMicro", 2.24) : 0) && r.EvalInfo.StartsWith("ready"))
                {
                    PXStore.Log(r.Account, "target reached with an open position: flattening to lock it in");
                    try { FlatAcct(ac); } catch { }
                }
                // consistency guard: stop new entries today once today's profit is near the largest day the rule allows
                double cp = f.EvalConsistencyPct;
                if (cp > 0 && PXStore.B("EvalConsistencyGuard", true) && !r.HaltedToday)
                {
                    double dayMax = cp / 100.0 * PXStore.BaseTarget(a, f) * PXStore.D("EvalDayCapPct", 0.9);
                    if (eq - r.DayStart >= dayMax)
                    {
                        r.HaltedToday = true; r.DayNote = "daily profit limit";
                        PXStore.Log(r.Account, "CONSISTENCY GUARD: today +" + (eq - r.DayStart).ToString("F0") + " >= $" + dayMax.ToString("F0") + ", no new entries today");
                    }
                }
            }
            else
            {
                string pinfo; double maxReq;
                bool hasRules = f.MaxPayouts > 0 || f.WinDaysNeeded > 0 || f.ConsistencyPct > 0 || f.PayoutMin > 0 || f.BufferAbove > 0;
                if (hasRules)
                {
                    bool ok = PXPayout.Check(a, f, eq, out pinfo, out maxReq, r.DayPnl);
                    r.PayoutInfo = pinfo;
                    if (ok && !IsFlat(ac)) r.PayoutInfo = "eligible once the open trade closes";
                    if (ok && !r.PayoutAlerted && IsFlat(ac))
                    {
                        r.PayoutAlerted = true;
                        string warn = (f.RulesVerified ?? "").Contains("UNVERIFIED-PAYOUT") ? " (payout rules unverified: check the firm page first)" : "";
                        PXStore.AddAction(1, "REQUEST PAYOUT", r.Account, a.Firm, "Eligible up to $" + maxReq.ToString("F0") + warn + ". 1) Request the payout at the firm. 2) Once it is paid, select this line and press Fill it in.");
                        HaltAccount(r, ac, "payout eligible"); return;
                    }
                }
                else
                {
                    double thr = a.PayoutThreshold;
                    double cap = PXRisk.CapFor(f, a.PayoutsTaken);
                    if (cap > 0 && (thr <= 0 || thr > cap)) thr = cap;
                    if (thr > 0 && profit >= thr)
                    {
                        PXStore.AddAction(1, "REQUEST PAYOUT", r.Account, a.Firm, "Profit $" + profit.ToString("F0") + " reached the payout threshold. 1) Request the payout at the firm. 2) Once it is paid, select this line and press Fill it in.");
                        HaltAccount(r, ac, "payout ready"); return;
                    }
                }
            }
            if (f.DailyLossLimit > 0 && r.DayStart - eq >= f.DailyLossLimit * PXStore.D("DailyLossGuardPct", 0.95) && !r.HaltedToday)
            {
                r.HaltedToday = true; r.DayNote = "daily loss limit";
                PXStore.Log(r.Account, "DAILY LOSS GUARD day P&L=" + (eq - r.DayStart).ToString("F0"));
                if (r.InTrade) try { FlatAcct(ac); } catch { }
            }
        }

        // ---------------- eval pass rules
        // Daily P&L per trading day for the account's current State, kept in state\<account>.days (date;pnl;state).
        static string DaysPath(PXRuntime r) { return Path.Combine(PXStore.Dir, "state", r.Account + ".days"); }

        // Daily history belongs to one phase and one payout cycle: State + StartBalance (StartBalance moves after each payout).
        static string DayKey(PXAccount a) { return (a.State ?? "") + "|" + a.StartBalance.ToString("F0", CultureInfo.InvariantCulture); }

        void LoadDays(PXRuntime r, PXAccount a)
        {
            r.DayPnl.Clear(); r.DayPnlState = DayKey(a);
            try
            {
                if (!File.Exists(DaysPath(r))) return;
                foreach (string line in File.ReadAllLines(DaysPath(r)))
                {
                    string[] p = line.Split(';');
                    double v;
                    if (p.Length == 3 && p[2] == r.DayPnlState && double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) r.DayPnl[p[0]] = v;
                }
            }
            catch { }
        }

        void SaveDays(PXRuntime r)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(DaysPath(r)));
                File.WriteAllLines(DaysPath(r), r.DayPnl.OrderBy(x => x.Key).Select(x => x.Key + ";" + x.Value.ToString("F2", CultureInfo.InvariantCulture) + ";" + r.DayPnlState).ToArray());
                r.DaySaved = DateTime.Now;
            }
            catch { }
        }

        void TrackDay(PXRuntime r, PXAccount a, double eq)
        {
            if (r.DayPnlState != DayKey(a)) { r.DayPnl.Clear(); r.DayPnlState = DayKey(a); SaveDays(r); }   // new phase or payout cycle: start over
            if (!r.DayStartSet || curDate == DateTime.MinValue) return;
            string k = curDate.ToString("yyyy-MM-dd");
            double v = Math.Round(eq - r.DayStart, 2), old;
            bool changed = !r.DayPnl.TryGetValue(k, out old) || Math.Abs(old - v) >= 1;
            r.DayPnl[k] = v;
            if (changed && (DateTime.Now - r.DaySaved).TotalSeconds > 30) SaveDays(r);
        }

        // Passed = flat, profit >= target, enough trading days, and the best day within the consistency rule.
        public bool EvalPassed(PXRuntime r, PXAccount a, PXFirm f, double eq, bool flat, out string why)
        {
            double profit = eq - a.StartBalance, target = PXStore.BaseTarget(a, f);
            int days = r.DayPnl.Values.Count(v => Math.Abs(v) >= 1);
            double best = r.DayPnl.Count > 0 ? r.DayPnl.Values.Max() : 0;
            double need = target;
            if (f.EvalConsistencyPct > 0 && best > 0) need = Math.Max(target, best * 100.0 / f.EvalConsistencyPct);
            lock (PXStore.ConsistencyTarget) { PXStore.ConsistencyTarget[a.Account] = need; }
            why = "profit $" + profit.ToString("F0") + " / $" + target.ToString("F0") + ", " + days + " trading day(s), best day $" + best.ToString("F0");
            if (profit < target - 0.01 || (f.EvalConsistencyPct > 0 && best > profit * PXRisk.PassPct(f) / 100 + 0.01))
            {
                r.EvalInfo = profit >= target ? "target hit but best day $" + best.ToString("F0") + " is over " + PXRisk.PassPct(f) + "%: needs $" + need.ToString("F0") + " total" : "";
                return false;
            }
            if (f.EvalMinDays > 0 && days < f.EvalMinDays) { r.EvalInfo = "target hit, needs " + f.EvalMinDays + " trading days (has " + days + ")"; return false; }
            if (!flat) { r.EvalInfo = "ready: closing the open trade"; return false; }
            r.EvalInfo = "passed";
            return true;
        }

        // Stop for a position U7 did not size itself: the plan's dollars, spread over the contracts that are open, never wider than the plan's stop.
        static double Guarded(PXPlan p, int qty, double pv)
        {
            if (p.Full) return Math.Max(2, Math.Min(p.StopPts, PXSizer.StopPast(p.Buffer, Math.Max(1, qty), pv)));
            double pts = p.RiskUsd / Math.Max(1, qty) / pv - PXStore.D("CostPerMicro", 2.24) / pv;
            return Math.Max(2, Math.Floor(Math.Min(p.StopPts, pts) * 4) / 4);
        }

        // ---------------- bracket guard
        // Every few seconds: an open position in a managed account must have a working stop. If not (fill event
        // missed, add-on restarted, a trade placed by hand), the engine takes it over and attaches a stop and target.
        void GuardBrackets()
        {
            if (inst == null) return;
            foreach (PXRuntime r in rt.Values)
            {
                Account ac;
                if (!accts.TryGetValue(r.Account, out ac) || ac.ConnectionStatus != ConnectionStatus.Connected) continue;
                if ((DateTime.Now - r.LastGuard).TotalSeconds < 5) continue;
                r.LastGuard = DateTime.Now;
                Position p = OpenPosition(ac);
                if (p == null) { r.GuardTries = 0; continue; }
                if (r.Halted || FlattenedRecently(r.Account)) continue;   // being closed (KILL, pass, breach, early close...)
                if (r.InTrade && !r.ExitsPlaced && (DateTime.Now - r.EntryTime).TotalSeconds < 5) continue;   // our entry is just filling
                if (HasWorkingStop(ac))
                {
                    r.GuardTries = 0;
                    // v13.5: an open position with a stop that U7 is not tracking (it lost the trade): take it back as it is,
                    // with no new bracket, so it shows IN TRADE and is closed at FlattenTime like any other trade
                    if (!r.InTrade)
                    {
                        r.NewFills(); r.InTrade = true; r.ExitsPlaced = true; r.FlatChecks = 0; r.StopPts = 0; r.TgtPts = 0; r.Rr = 0; r.PlannedRisk = 0;
                        r.Dir = p.MarketPosition == MarketPosition.Long ? 1 : -1; r.Qty = p.Quantity; r.EntryPrice = p.AveragePrice;
                        r.EntryTime = DateTime.Now; r.ExitsSentAt = DateTime.Now; r.SessionName = "ADOPTED"; r.StratName = "adopted";
                        r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
                        PXStore.Log(r.Account, "TAKEN BACK: open " + p.MarketPosition + " " + p.Quantity + " " + p.Instrument.FullName + " @" + p.AveragePrice +
                            " with its own stop, U7 was not tracking it. No new orders. Orders: " + OrdersText(ac));
                        PXStore.AddAction(2, "CHECK ACCOUNT", r.Account, "", "U7 found an open position with a stop that it was not tracking and took it back (no new orders). It is closed at the daily close time like other trades. Its earlier trade-log row may show it closed too early.");
                    }
                    continue;
                }
                // our own exits were sent less than 15 s ago: give NinjaTrader time to accept them
                if (r.ExitsPlaced && (DateTime.Now - r.ExitsSentAt).TotalSeconds < 15) continue;
                if (r.GuardTries >= 1)
                {
                    // already tried to attach a stop to this position and it still has none: close it rather than retry
                    r.GuardTries = 0;
                    PXStore.Log(r.Account, "BRACKET GUARD: still no working stop after attaching one, closing the position");
                    PXStore.AddAction(1, "CHECK ACCOUNT", r.Account, "", "A position still had no stop after U7 attached one, so U7 closed it. Check the Orders tab and logs\\" + r.Account + ".log.");
                    try { FlatAcct(ac); } catch { }
                    continue;
                }
                r.GuardTries++;
                PXAccount a = AccountRow(r.Account);
                PXFirm f = a != null ? PXStore.FindFirm(a.Firm) : null;
                double stop = 50, tgt = 50;
                if (a != null && f != null)
                {
                    PXPlan pl = PXRisk.Plan(a, f, r.Equity > 0 ? r.Equity : a.StartBalance, r.Floor, r.DayStart, inst.MasterInstrument.PointValue);
                    if (pl.StopPts > 0) { stop = Guarded(pl, p.Quantity, inst.MasterInstrument.PointValue); tgt = pl.TgtPts; }
                }
                bool was = r.InTrade;
                r.InTrade = true; r.Dir = p.MarketPosition == MarketPosition.Long ? 1 : -1; r.Qty = p.Quantity;
                if (!was) { r.NewFills(); r.PlannedRisk = 0; r.EntryTime = DateTime.Now; r.SessionName = "ADOPTED"; r.StratName = "adopted"; r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar); }
                if (r.StopPts <= 0 || !was) { r.StopPts = stop; r.TgtPts = tgt; r.Rr = Math.Round(tgt / stop, 2); }
                r.ExitsPlaced = false;
                PXStore.Log(r.Account, "BRACKET GUARD orders seen: " + OrdersText(ac));
                PXStore.Log(r.Account, "BRACKET GUARD: open " + p.MarketPosition + " " + p.Quantity + " had no stop; attaching stop " + r.StopPts + " / target " + Math.Round(r.TgtPts, 2));
                PXStore.AddAction(2, "CHECK ACCOUNT", r.Account, a != null ? a.Firm : "", "An open position had no stop. U7 attached stop " + r.StopPts + " pts and target " + Math.Round(r.TgtPts, 2) + " pts from the average price. Check the Orders tab.");
                PlaceExits(ac, r, p.AveragePrice, p.Quantity);
            }
        }

        string OrdersText(Account ac)
        {
            var sb = new System.Text.StringBuilder();
            lock (ac.Orders)
            {
                foreach (Order o in ac.Orders)
                    if (Ours(o.Instrument))
                        sb.Append(o.Name + "/" + o.OrderType + "/" + o.OrderState + "; ");
            }
            return sb.Length == 0 ? "none" : sb.ToString();
        }

        bool HasWorkingStop(Account ac)
        {
            lock (ac.Orders)
            {
                foreach (Order o in ac.Orders)
                {
                    if (!Ours(o.Instrument)) continue;
                    if (o.OrderType != OrderType.StopMarket && o.OrderType != OrderType.StopLimit && o.Name != "PB-stop") continue;
                    // anything not finished counts (Initialized, Submitted, Accepted, TriggerPending, Working, Change*, PartFilled)
                    if (o.OrderState != OrderState.Filled && o.OrderState != OrderState.Cancelled && o.OrderState != OrderState.Rejected
                        && o.OrderState != OrderState.CancelPending && o.OrderState != OrderState.CancelSubmitted && o.OrderState != OrderState.Unknown) return true;
                }
            }
            return false;
        }

        void HaltAccount(PXRuntime r, Account ac, string why)
        {
            r.Halted = true; r.HaltReason = why;
            // flatten any open position, also one the engine did not place or lost track of
            if (r.InTrade || (inst != null && !IsFlat(ac))) try { FlatAcct(ac); } catch { }
            PXStore.Log(r.Account, "HALT " + why);
        }

        // Every flatten goes through here so the bracket guard leaves the account alone while it closes.
        readonly Dictionary<string, DateTime> lastFlatten = new Dictionary<string, DateTime>();
        void FlatAcct(Account ac)
        {
            lastFlatten[ac.Name] = DateTime.Now;
            var list = new List<Instrument> { inst };
            lock (ac.Positions)
                foreach (Position p in ac.Positions)
                    if (p.Instrument != null && p.Instrument != inst && Ours(p.Instrument) && !list.Contains(p.Instrument)) list.Add(p.Instrument);
            ac.Flatten(list);
        }
        bool FlattenedRecently(string name) { DateTime t; return lastFlatten.TryGetValue(name, out t) && (DateTime.Now - t).TotalSeconds < 30; }

        void FlattenOpenTrades(string why)
        {
            foreach (KeyValuePair<string, Account> kv in accts)
            {
                PXRuntime r;
                if (!rt.TryGetValue(kv.Key, out r) || (!r.InTrade && IsFlat(kv.Value))) continue;
                PXStore.Log(kv.Key, "FLATTEN " + why);
                try { FlatAcct(kv.Value); } catch { }
            }
        }

        public void FlattenAll()
        {
            foreach (KeyValuePair<string, Account> kv in accts)
            {
                try
                {
                    PXRuntime r;
                    if (rt.TryGetValue(kv.Key, out r) && (r.InTrade || !IsFlat(kv.Value)))
                        FlatAcct(kv.Value);
                }
                catch { }
            }
        }

        // ---------------- persistence of trailing peak
        // state/<account>.txt = "peak;State;InitialBalance". The peak is thrown away when the account changes
        // State (eval -> funded) or InitialBalance, so a new phase never inherits the old phase's peak.
        static string PeakPath(PXRuntime r) { return Path.Combine(PXStore.Dir, "state", r.Account + ".txt"); }
        static string DayPath(PXRuntime r) { return Path.Combine(PXStore.Dir, "state", r.Account + ".day"); }
        static string PeakSig(PXAccount a) { return (a.State ?? "") + ";" + PXRisk.InitialBalance(a).ToString(CultureInfo.InvariantCulture); }
        static void LoadPeak(PXRuntime r, PXAccount a)
        {
            try
            {
                if (!File.Exists(PeakPath(r))) return;
                string txt = File.ReadAllText(PeakPath(r)).Trim();
                int k = txt.IndexOf(';');
                string num = k < 0 ? txt : txt.Substring(0, k), sig = k < 0 ? "" : txt.Substring(k + 1);
                if (k >= 0 && sig != PeakSig(a)) { r.Peak = 0; return; }
                double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out r.Peak);
            }
            catch { }
        }
        static void SavePeak(PXRuntime r, PXAccount a)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(PeakPath(r))); File.WriteAllText(PeakPath(r), r.Peak.ToString(CultureInfo.InvariantCulture) + ";" + PeakSig(a)); }
            catch { }
        }
        static void DeletePeak(PXRuntime r) { try { if (File.Exists(PeakPath(r))) File.Delete(PeakPath(r)); } catch { } }
        void SaveDay(PXRuntime r)
        {
            try { Directory.CreateDirectory(Path.GetDirectoryName(DayPath(r))); File.WriteAllText(DayPath(r), curDate.ToString("yyyy-MM-dd") + ";" + r.DayStart.ToString(CultureInfo.InvariantCulture)); }
            catch { }
        }


        double ProgressPct(PXAccount a, PXRuntime r)
        {
            double profit = r.Equity - a.StartBalance;
            double goal = "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase) ? PXRisk.PayoutGoal(a, PXStore.FindFirm(a.Firm)) : PXStore.TargetFor(a, PXStore.FindFirm(a.Firm));
            if (goal <= 0 || r.Equity <= 0) return 0;
            return Math.Max(0, Math.Min(100, 100 * profit / goal));
        }

        string ProgressText(PXAccount a, PXRuntime r)
        {
            if (r.Equity <= 0 || PXStore.FindFirm(a.Firm) == null) return "no data";
            double profit = r.Equity - a.StartBalance;
            if ("Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase))
            {
                double g = PXRisk.PayoutGoal(a, PXStore.FindFirm(a.Firm));
                return "payout " + (g > 0 ? (100 * profit / g).ToString("F0") : "0") + "% ($" + profit.ToString("F0") + "/" + g.ToString("F0") + ")";
            }
            double t = PXStore.TargetFor(a, PXStore.FindFirm(a.Firm));
            return "target " + (t > 0 ? (100 * profit / t).ToString("F0") : "0") + "% ($" + profit.ToString("F0") + "/" + t.ToString("F0") + ")";
        }

        // ---------------- health / status light
        public static bool MarketOpen(DateTime et)
        {
            // CME Globex equity futures: Sunday 18:00 to Friday 17:00 ET, daily break 17:00-18:00. Holidays are not known here.
            DayOfWeek d = et.DayOfWeek; int hm = et.Hour * 100 + et.Minute;
            if (PXCal.InClosure(et)) return false;    // holiday closure / early close (Settings: MarketClosures)
            if (d == DayOfWeek.Saturday) return false;
            if (d == DayOfWeek.Sunday) return hm >= 1800;
            if (d == DayOfWeek.Friday) return hm < 1700;
            return hm < 1700 || hm >= 1800;
        }

        static DateTime NowEt()
        {
            try { return TimeZoneInfo.ConvertTime(DateTime.Now, TimeZoneInfo.Local, TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time")); }
            catch { return DateTime.Now; }
        }

        // Contract roll: equity index futures expire the 3rd Friday of Mar/Jun/Sep/Dec; volume moves ~8 days earlier.
        // Returns days until the roll date (negative = past it), or int.MinValue if the Instrument setting can't be read.
        // Reads a futures contract name in either form NinjaTrader uses: "MNQ 03-27" or "MNQ MAR27" (also "MNQ Mar 27", "MNQ 03-2027").
        public static bool ParseContract(string name, out string root, out int month, out int year)
        {
            root = ""; month = 0; year = 0;
            if (string.IsNullOrWhiteSpace(name)) return false;
            string[] parts = name.Trim().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) return false;
            root = parts[0].ToUpperInvariant();
            string rest = string.Join("", parts.Skip(1).ToArray()).ToUpperInvariant();
            string[] mons = { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" };
            string ys;
            if (rest.Contains("-"))
            {
                string[] my = rest.Split('-');
                if (my.Length != 2 || !int.TryParse(my[0], out month)) return false;
                ys = my[1];
            }
            else
            {
                if (rest.Length < 4) return false;
                month = Array.IndexOf(mons, rest.Substring(0, 3)) + 1;
                ys = rest.Substring(3);
            }
            if (!int.TryParse(ys, out year)) return false;
            if (year < 100) year += 2000;
            return month >= 1 && month <= 12 && year > 2000;
        }

        public static bool SameContract(string a, string b)
        {
            string ra, rb; int ma, mb, ya, yb;
            if (ParseContract(a, out ra, out ma, out ya) && ParseContract(b, out rb, out mb, out yb)) return ra == rb && ma == mb && ya == yb;
            return string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        }

        public static int DaysToRoll(out string text)
        {
            text = "";
            try
            {
                string ins = PXStore.S("Instrument", "").Trim();
                string root; int mo, yr;
                if (!ParseContract(ins, out root, out mo, out yr)) throw new FormatException();
                DateTime first = new DateTime(yr, mo, 1);
                int add = ((int)DayOfWeek.Friday - (int)first.DayOfWeek + 7) % 7;
                DateTime expiry = first.AddDays(add + 14);
                DateTime roll = expiry.AddDays(-8);
                int days = (int)Math.Floor((roll - DateTime.Now.Date).TotalDays);
                text = ins + " rolls about " + roll.ToString("MMM d") + " (expires " + expiry.ToString("MMM d") + ")";
                return days;
            }
            catch { text = "can't read the Instrument setting \"" + PXStore.S("Instrument", "") + "\" (use e.g. MNQ 03-27 or MNQ MAR27)"; return int.MinValue; }
        }

        void RollCheck(bool addTodo)
        {
            string txt; int d = DaysToRoll(out txt);
            if (d != int.MinValue && d <= 3 && addTodo)
                PXStore.AddAction(1, "FIX", "", "", "CONTRACT ROLL: " + txt + ". Settings tab: set Instrument to the next contract (Mar/Jun/Sep/Dec), Save & apply, then Stop and Start.");
        }

        // Each line starts with OK, WARN or ERROR. The worst one colours the status light.
        public List<string> Health(out int level)
        {
            var l = new List<string>();
            int worst = 0;
            Action<int, string> add = (lv, txt) => { l.Add((lv == 0 ? "OK     " : lv == 1 ? "WARN   " : "ERROR  ") + txt); if (lv > worst) worst = lv; };
            lock (gate)
            {
                DateTime et = NowEt();
                bool open = MarketOpen(et);
                if (!Running) add(2, "Engine is not running (" + Status + "). Press Start.");
                else add(0, "Engine running: " + Status);
                if (Paused) add(2, "New entries paused: " + PauseReason);
                if (Running)
                {
                    double age = LastBarLocal == DateTime.MinValue ? 9999 : (DateTime.Now - LastBarLocal).TotalMinutes;
                    int hb = PXStore.I("HeartbeatMinutes", 3);
                    if (open && age > hb) add(2, "No new MNQ bar for " + (age > 9000 ? "ever" : age.ToString("F0") + " min") + " while the market is open. Check the data connection (or a holiday).");
                    else add(0, "Market data: last bar " + (LastBarEt == DateTime.MinValue ? "-" : LastBarEt.ToString("ddd HH:mm") + " ET") + (open ? "" : PXCal.InClosure(et) ? " (holiday closure now)" : " (market closed now)"));
                    int ec = PXCal.EarlyClose(et);
                    if (ec > 0 && et.Hour * 10000 + et.Minute * 100 < ec) add(1, "Early close today at " + (ec / 10000) + ":" + ((ec / 100) % 100).ToString("00") + " ET: open trades are closed 5 minutes before.");
                }
                if (Running && inst != null && !SameContract(inst.FullName, PXStore.S("Instrument", "")))
                    add(1, "Instrument setting is " + PXStore.S("Instrument", "") + " but U7 is running on " + inst.FullName + ": press Stop, then Start, to switch.");
                string rollTxt; int dr = DaysToRoll(out rollTxt);
                if (dr == int.MinValue) add(1, "Instrument: " + rollTxt);
                else if (dr <= 0) add(2, "Contract roll is due: " + rollTxt + ". Change Instrument on the Settings tab.");
                else if (dr <= 5) add(1, "Contract roll in " + dr + " days: " + rollTxt);
                else add(0, "Contract: " + rollTxt);

                int enabled = 0, connected = 0, halted = 0, inTrade = 0; var offline = new List<string>();
                List<PXAccount> rows; lock (PXStore.Gate) { rows = PXStore.Accounts.Where(x => x.Enabled).ToList(); }
                foreach (PXAccount a in rows)
                {
                    enabled++;
                    PXRuntime r; Account ac;
                    if (!rt.TryGetValue(a.Account, out r)) continue;
                    if (r.InTrade) inTrade++;
                    if (r.Halted) halted++;
                    if (accts.TryGetValue(a.Account, out ac) && ac.ConnectionStatus == ConnectionStatus.Connected) connected++;
                    else offline.Add(a.Account);
                }
                if (enabled == 0) add(2, "No enabled accounts. Accounts tab: Import, pick Firm, tick Enabled, Save & apply.");
                else if (Running && offline.Count == enabled) add(2, "None of the " + enabled + " enabled accounts is connected.");
                else if (Running && offline.Count > 0) add(1, offline.Count + " of " + enabled + " accounts not connected: " + string.Join(", ", offline.Take(6).ToArray()) + (offline.Count > 6 ? "..." : "") +
                    (offline.Any(x => !accts.ContainsKey(x)) ? ". U7 keeps looking and connects them by itself. If one stays missing, its name on the Accounts tab must match NinjaTrader exactly, capitals too." : ""));
                else add(0, "Accounts: " + enabled + " enabled, " + connected + " connected, " + halted + " halted, " + inTrade + " in a trade");
                // account caps (firm sites, 2026-12-25; Bulenox third-party): { company or "company plan", max evals (0 = none), max funded, max evals+funded together }
                string[][] caps = { new[] { "Lucid", "0", "5", "10" }, new[] { "Tradeify", "0", "5", "0" }, new[] { "Tradeify Growth Gauntlet", "0", "5", "0" },
                                    new[] { "MFFU", "10", "5", "0" }, new[] { "MFFU Rapid", "0", "3", "0" }, new[] { "MFFU Rapid EOD", "0", "3", "0" }, new[] { "MFFU Builder", "0", "2", "0" },
                                    new[] { "FundedNext", "0", "5", "0" }, new[] { "FTMO", "0", "3", "0" }, new[] { "Apex", "0", "20", "0" }, new[] { "TradeDay", "10", "5", "0" },
                                    new[] { "TPT", "0", "5", "0" }, new[] { "BluSky", "0", "3", "0" }, new[] { "Bulenox", "0", "5", "0" } };
                foreach (string[] c in caps)
                {
                    int ev = 0, fu = 0;
                    foreach (PXAccount a in rows)
                    {
                        PXFirm fr = PXStore.FindFirm(a.Firm);
                        if (fr == null) continue;
                        string plan = fr.Company + " " + fr.Plan;
                        if (plan != c[0] && (fr.Company != c[0] || plan == "Tradeify Growth Gauntlet")) continue;   // Gauntlets have their own limit
                        if ("Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase)) fu++; else ev++;
                    }
                    int me = int.Parse(c[1]), mf = int.Parse(c[2]), mt = int.Parse(c[3]);
                    if ((me > 0 && ev > me) || (mf > 0 && fu > mf) || (mt > 0 && ev + fu > mt))
                        add(1, c[0] + " account limit: " + ev + " evals, " + fu + " funded enabled (firm allows " + (me > 0 ? me + " evals, " : "") + mf + " funded" + (mt > 0 ? ", " + mt + " in total" : "") + ").");
                }
                var other = new List<string>();
                if (inst != null)
                    foreach (KeyValuePair<string, Account> kv in accts)
                        lock (kv.Value.Positions)
                            foreach (Position p in kv.Value.Positions)
                                if (p.Instrument != null && p.MarketPosition != MarketPosition.Flat && !Ours(p.Instrument)
                                    && p.Instrument.MasterInstrument != null && p.Instrument.MasterInstrument.Name == inst.MasterInstrument.Name)
                                    other.Add(kv.Key + " " + p.Instrument.FullName);
                var lost = new List<string>();
                if (inst != null)
                    foreach (KeyValuePair<string, Account> kv in accts)
                    {
                        PXRuntime lr;
                        if (rt.TryGetValue(kv.Key, out lr) && !lr.InTrade && !lr.Halted && OpenPosition(kv.Value) != null) lost.Add(kv.Key);
                    }
                if (lost.Count > 0) add(1, "NinjaTrader shows an open position U7 is not tracking: " + string.Join(", ", lost.Take(6).ToArray()) + " (the bracket guard takes it back within a few seconds; if this stays, check the account log)");
                if (other.Count > 0) add(1, "Open position in another contract (not managed by U7, close it by hand): " + string.Join(", ", other.Take(4).ToArray()));
                if (ErrorsToday > 0) add(1, ErrorsToday + " order error(s) today. See logs\\<account>.log and the To-Do tab.");
                add(0, "Today: " + SignalsToday + " signals, " + EntriesToday + " entries, " + HedgeSkipsToday + " hedge-guard skips. Last signal: " + LastSignal);
                if (Running && !Paused) add(0, "U7 opens nothing by itself. It still closes trades at the daily close time, on a firm limit, or when a stop is missing.");
                string rp = RuleProblem();
                if (rp.Length > 0) add(1, rp);
                else if (Running && AlertRule != "Off" && levels != null && levels.For == curDate) add(0, "5 a day: " + levels.Text() + (PXRisk.StrategyStop() > 0 ? ", so a stop of about " + PXRisk.StrategyStop().ToString("0") + " points" : ""));
                int high; lock (PXStore.Gate) { high = PXStore.Todos.Count(t => !t.Done && t.Priority == 1); }
                if (high > 0) add(1, high + " HIGH item(s) waiting on the To-Do tab.");
            }
            var odd = new List<string>();
            lock (PXStore.Gate)
                foreach (PXAccount a in PXStore.Accounts.Where(x => x.Enabled && !(x.Account ?? "").StartsWith("Sim", StringComparison.OrdinalIgnoreCase)))
                {
                    PXFirm f = PXStore.FindFirm(a.Firm);
                    if (f != null && !f.AllIn.StartsWith("OK") && !odd.Contains(f.Company)) odd.Add(f.Company);
                }
            if (odd.Count > 0) { l.Add("WARN   Full-risk trades may break the rules of " + string.Join(", ", odd.ToArray()) + ": see the All-in plan column on the Firms tab"); worst = Math.Max(worst, 1); }
            level = worst;
            return l;
        }

        // What every account would do on a signal right now. Places nothing.
        public List<PXPreview> Preview()
        {
            var list = new List<PXPreview>();
            List<PXAccount> rows; lock (PXStore.Gate) { rows = PXStore.Accounts.ToList(); }
            lock (gate)
            {
                double pv = inst != null ? inst.MasterInstrument.PointValue : 2.0;
                foreach (PXAccount a in rows)
                {
                    PXFirm f = PXStore.FindFirm(a.Firm);
                    var pr = new PXPreview { Account = a.Account, Firm = a.Firm, State = a.State };
                    if (f == null) { pr.Note = "pick a Firm on the Accounts tab"; list.Add(pr); continue; }
                    double eq, floor, dayStart;
                    PXRuntime r;
                    if (Running && rt.TryGetValue(a.Account, out r) && r.Equity > 0) { eq = r.Equity; floor = r.Floor; dayStart = r.DayStart; }
                    else
                    {
                        Account ac = FindAccount(a.Account);
                        eq = ac != null ? ac.Get(AccountItem.NetLiquidation, Currency.UsDollar) : a.StartBalance;
                        if (eq <= 0) eq = a.StartBalance;
                        double init = PXRisk.InitialBalance(a);
                        floor = PXRisk.Floor(a, f, Math.Max(Math.Max(eq, a.StartBalance), init));
                        dayStart = eq;
                        pr.Note = "(engine not running: floor estimated) ";
                    }
                    PXPlan p = PXRisk.Plan(a, f, eq, floor, dayStart, pv);
                    pr.Stage = p.Stage; pr.Why = p.Why; pr.Equity = Math.Round(eq); pr.Buffer = Math.Round(eq - floor); pr.Rule = p.Rule;
                    pr.RiskUsd = Math.Round(p.RiskUsd); pr.Qty = p.Qty; pr.StopPts = p.StopPts; pr.TgtPts = Math.Round(p.TgtPts, 2); pr.Rr = p.Rr;
                    pr.WinUsd = Math.Round(p.WinUsd); pr.LossUsd = Math.Round(p.RiskUsd);
                    pr.Note = (pr.Note ?? "") + (a.Enabled ? "" : "disabled; ") + p.Note;
                    list.Add(pr);
                }
            }
            return list;
        }

        // ---------------- dashboard snapshot
        public List<PXDash> Snapshot()
        {
            var list = new List<PXDash>();
            lock (gate)
            {
                foreach (PXRuntime r in rt.Values)
                {
                    PXAccount a = AccountRow(r.Account);
                    if (a == null) continue;
                    string st = r.Halted ? "HALTED: " + r.HaltReason : r.Offline ? "offline" : r.HaltedToday && !r.InTrade ? "done for today (" + r.DayNote + ")" : r.EvalInfo.Length > 0 && r.EvalInfo != "passed" ? r.EvalInfo
                        : Paused ? "paused: " + PauseReason : r.InTrade ? "IN TRADE" : a.MaxTradesPerDay > 0 && r.TradesToday >= a.MaxTradesPerDay ? "done for today" : "ready";
                    list.Add(new PXDash
                    {
                        Account = r.Account, Firm = a.Firm, State = a.State, SizeK = a.SizeK,
                        Equity = Math.Round(r.Equity), DrawdownFloor = Math.Round(r.Floor),
                        Buffer = Math.Round(r.Equity - r.Floor), Profit = Math.Round(r.Equity - a.StartBalance),
                        DayPnl = Math.Round(r.Equity - r.DayStart), Trades = r.TradesToday + (a.MaxTradesPerDay > 0 ? "/" + a.MaxTradesPerDay : ""), Payout = r.PayoutInfo, Status = st,
                        Stage = r.InTrade ? r.Stage + " (in trade)" : r.Stage,
                        Progress = ProgressText(a, r),
                        ProgressPct = ProgressPct(a, r),
                        DayPnlColor = r.Equity - r.DayStart > 0.5 ? "#1B7F2A" : r.Equity - r.DayStart < -0.5 ? "#B3261E" : "#444444",
                        NextTrade = r.InTrade ? r.PlannedRisk <= 0 ? "in trade: " + r.Qty + ", stop and target: see Open trades" : "in trade: " + r.Qty + " @ stop " + r.StopPts + " / tgt " + Math.Round(r.TgtPts, 2) + ", risk $" + Math.Round(r.PlannedRisk) : r.NextPlan
                    });
                }
            }
            return list;
        }
    }
    #endregion

    #region AddOn + window
    public class U7AddOn : NinjaTrader.NinjaScript.AddOnBase
    {
        private NTMenuItem menuItem;
        private NTMenuItem parentMenu;

        protected override void OnStateChange()
        {
            if (State == State.SetDefaults) { Description = "Prop firm account operations"; Name = "U7"; }
            else if (State == State.Terminated) { PXEngine.I.Stop(); }
        }

        protected override void OnWindowCreated(Window window)
        {
            ControlCenter cc = window as ControlCenter;
            if (cc == null) return;
            parentMenu = cc.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;
            if (parentMenu == null) return;
            menuItem = new NTMenuItem { Header = "U7", Style = Application.Current.TryFindResource("MainMenuItem") as Style };
            parentMenu.Items.Add(menuItem);
            menuItem.Click += OnMenuClick;
        }

        protected override void OnWindowDestroyed(Window window)
        {
            if (menuItem != null && window is ControlCenter)
            {
                if (parentMenu != null && parentMenu.Items.Contains(menuItem)) parentMenu.Items.Remove(menuItem);
                menuItem.Click -= OnMenuClick;
                menuItem = null;
            }
        }

        private void OnMenuClick(object sender, RoutedEventArgs e)
        {
            Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
            {
                try { new PXWindow().Show(); }
                catch (Exception ex) { MessageBox.Show("U7 could not open: " + ex.Message, "U7", MessageBoxButton.OK, MessageBoxImage.Error); }
            }));
        }
    }

    public class PXWindow : NTWindow, IWorkspacePersistence
    {
        // ---------- colours used across the window
        static System.Windows.Media.SolidColorBrush B(byte r, byte g, byte b) { return new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b)); }
        static readonly System.Windows.Media.Brush Green = B(46, 125, 50), Orange = B(230, 120, 0), Red = B(183, 28, 28), Grey = B(97, 97, 97),
            Blue = B(25, 118, 210), Ink = System.Windows.Media.Brushes.Black, CardBg = B(245, 247, 250), RowGreen = B(222, 245, 222),
            RowBlue = B(214, 232, 255), RowYellow = B(255, 243, 205), RowOrange = B(255, 228, 188), RowRed = B(255, 214, 214), RowGrey = B(232, 232, 232),
            // for text that sits straight on NinjaTrader's dark window background
            Soft = B(205, 210, 215), White = System.Windows.Media.Brushes.White, LiteRed = B(255, 138, 128), LiteOrange = B(255, 183, 77), LiteGreen = B(129, 199, 132);

        DispatcherTimer timer;
        TabControl tabs;
        TabItem todoTab, dashTab;
        TextBlock statusText, bannerText, bannerSub, todoSummary, goalSummary, previewInfo, ledgerMonth, ledgerAll, saveState;
        StackPanel healthPanel, goalBars;
        WrapPanel cards;
        Border banner;
        DataGrid dashGrid, todoGrid, previewGrid, ledgerGrid, firmStatGrid;
        ComboBox todoGroup, todoFilter;
        CheckBox todoShowDone;
        ObservableCollection<PXAccount> accounts;
        ObservableCollection<PXFirm> firms;
        ObservableCollection<PXRiskRule> rules;
        ObservableCollection<PXGoal> goals;
        ObservableCollection<PXSetting> settings;
        ObservableCollection<PXLedger> ledger;
        ObservableCollection<PXMonthly> monthly;
        ObservableCollection<PXStep> steps;
        ObservableCollection<string> firmNames = new ObservableCollection<string>();
        ObservableCollection<string> ruleFirms = new ObservableCollection<string> { "" };   // firm names with a blank for "any firm"
        ObservableCollection<string> accountNames = new ObservableCollection<string>();
        readonly List<DataGrid> editGrids = new List<DataGrid>();
        int todoSeen = -1;
        bool dirty;
        // trade panel
        Button buyBtn, sellBtn, skipBtn;
        TextBlock nextTitle, nextTrade, nextInfo, nextAfter, buyWhy, sellWhy, clickResult;
        Expander healthExp;
        // open trades list: the rows stay and only their text changes, so a click is never lost to a refresh
        class OpenRow { public Border Box; public TextBlock What, Money; public Button Close; }
        readonly Dictionary<string, OpenRow> openRows = new Dictionary<string, OpenRow>();
        StackPanel openPanel, openList;
        TextBlock openHead;
        int fastTicks;
        // signal bar and small view
        static readonly string[] RuleKeys = { "FiveADay", "Off" }, RuleNames = { "5 a day", "Off" };
        ComboBox ruleBox;
        CheckBox soundBox, popupBox;
        bool syncing;
        DockPanel dashDock;
        FrameworkElement tradePanel;
        WrapPanel tradeButtons;
        Window small;
        Point? smallAt;
        // tables
        System.Windows.Data.ListCollectionView settingsView;
        CheckBox allFirms;
        readonly HashSet<PXFirm> newFirms = new HashSet<PXFirm>();
        DataGrid accountGrid;
        // signal alert
        TextBlock signalText;
        Border tradeCard;
        DispatcherTimer fast;
        PXAlert seen;                                // the signal the window shows now
        static int popupFor;                         // with two U7 windows open, only one shows the pop-up and plays the sound
        Window popup;
        TextBlock popHead, popTrade, popInfo, popResult;
        Button popBtn, popNo;
        DateTime popSince, popClose = DateTime.MaxValue;
        bool popSample;
        Point? popAt;                                // where you dragged the pop-up to
        int healthLevel = -1;
        PXNext shown;                                // exactly what the panel shows; a click sends this trade or nothing
        // optimizer
        PXOpt opt;
        bool optStop;
        List<PXOptResult> optResults;
        CheckBox allRules;
        readonly HashSet<PXRiskRule> newRules = new HashSet<PXRiskRule>();
        DataGrid optGrid;
        TextBlock optText;
        Button optRun, optApply;

        public PXWindow()
        {
            Caption = "U7"; Width = 1400; Height = 860;
            PXStore.LoadOnce();
            LoadCollections();
            Content = Build();
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (s, e) => Refresh();
            timer.Start();
            fast = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            fast.Tick += (s, e) => { try { WatchAlert(); } catch (Exception ex) { PXStore.Log("engine", "alert window " + ex.Message); } };
            fast.Start();
            Closed += (s, e) => { timer.Stop(); fast.Stop(); ClosePopup(); if (small != null) { Window w = small; small = null; w.Close(); } optStop = true; if (opt != null) opt.Cancel = true; };
            Refresh();
        }

        void LoadCollections()
        {
            lock (PXStore.Gate)
            {
                accounts = new ObservableCollection<PXAccount>(PXStore.Accounts);
                firms = new ObservableCollection<PXFirm>(PXStore.Firms);
                rules = new ObservableCollection<PXRiskRule>(PXStore.Rules);
                goals = new ObservableCollection<PXGoal>(PXStore.Goals);
                settings = new ObservableCollection<PXSetting>(PXStore.Settings.OrderBy(x => x.Group).ThenBy(x => PXStore.SettingOrder(x.Key)).ThenBy(x => x.Key));
                ledger = new ObservableCollection<PXLedger>(PXStore.Ledger.OrderByDescending(x => x.Date));
                monthly = new ObservableCollection<PXMonthly>(PXBooks.Monthly);
                steps = new ObservableCollection<PXStep>(PXBooks.Steps);
            }
            RefreshNames();
            foreach (var c in new System.Collections.Specialized.INotifyCollectionChanged[] { accounts, firms, rules, goals, settings, ledger, monthly, steps })
                c.CollectionChanged += (s, e) => MarkDirty();
        }

        // =====================================================================
        // building blocks
        // =====================================================================
        static Button Btn(string text, RoutedEventHandler h, string tip = null, System.Windows.Media.Brush bg = null)
        {
            var b = new Button { Content = text, Margin = new Thickness(4), Padding = new Thickness(12, 5, 12, 5), MinWidth = 70 };
            if (tip != null) b.ToolTip = tip;
            if (bg != null) { b.Background = bg; b.Foreground = System.Windows.Media.Brushes.White; b.FontWeight = FontWeights.Bold; }
            b.Click += h;
            return b;
        }

        static TextBlock Label(string text, double size = 12, bool bold = false, System.Windows.Media.Brush fg = null)
        {
            var t = new TextBlock { Text = text, FontSize = size, Margin = new Thickness(6, 6, 6, 2), TextWrapping = TextWrapping.Wrap };
            if (bold) t.FontWeight = FontWeights.Bold;
            if (fg != null) t.Foreground = fg;
            return t;
        }

        static object Head(string text, string tip)
        {
            return new TextBlock { Text = text, ToolTip = tip, TextWrapping = TextWrapping.Wrap, MaxWidth = 150 };
        }

        static DataGridTextColumn TCol(string header, string path, string tip = null, bool ro = false)
        {
            return new DataGridTextColumn { Header = Head(header, tip ?? header), Binding = new System.Windows.Data.Binding(path), IsReadOnly = ro };
        }

        static DataGridCheckBoxColumn KCol(string header, string path, string tip = null)
        {
            return new DataGridCheckBoxColumn { Header = Head(header, tip ?? header), Binding = new System.Windows.Data.Binding(path) { UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged } };
        }

        static DataGridComboBoxColumn CCol(string header, string path, System.Collections.IEnumerable items, string tip = null)
        {
            return new DataGridComboBoxColumn
            {
                Header = Head(header, tip ?? header), ItemsSource = items,
                SelectedItemBinding = new System.Windows.Data.Binding(path)
                {
                    Mode = System.Windows.Data.BindingMode.TwoWay,
                    UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged
                }
            };
        }

        DataGrid NewGrid(bool editable)
        {
            var g = new DataGrid
            {
                AutoGenerateColumns = false, CanUserAddRows = false, IsReadOnly = !editable, Margin = new Thickness(4),
                HeadersVisibility = DataGridHeadersVisibility.Column, AlternationCount = 2, RowHeight = 26,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, SelectionMode = DataGridSelectionMode.Extended,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
            if (editable)
            {
                editGrids.Add(g);
                g.CellEditEnding += (s, e) => MarkDirty();
            }
            return g;
        }

        // Text box with a faint hint shown while it is empty.
        static FrameworkElement Hinted(TextBox tb, string hint, double width)
        {
            var grid = new Grid { Width = width, Margin = new Thickness(4) };
            tb.Padding = new Thickness(4, 3, 4, 3);
            var h = new TextBlock { Text = hint, Opacity = 0.45, IsHitTestVisible = false, Margin = new Thickness(7, 4, 4, 4), VerticalAlignment = VerticalAlignment.Center };
            tb.TextChanged += (s, e) => h.Visibility = string.IsNullOrEmpty(tb.Text) ? Visibility.Visible : Visibility.Collapsed;
            grid.Children.Add(tb); grid.Children.Add(h);
            return grid;
        }

        static Border Card(string title, string value, System.Windows.Media.Brush accent, string tip)
        {
            var sp = new StackPanel { Margin = new Thickness(10, 6, 14, 6) };
            sp.Children.Add(new TextBlock { Text = title, FontSize = 11, Foreground = Grey });
            sp.Children.Add(new TextBlock { Text = value, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = accent });
            return new Border { Child = sp, Background = CardBg, BorderBrush = accent, BorderThickness = new Thickness(0, 0, 0, 3), Margin = new Thickness(4), CornerRadius = new CornerRadius(4), ToolTip = tip, MinWidth = 120 };
        }

        static FrameworkElement Bar(string title, double value, double goal, string valueText, bool lowerIsBetter = false)
        {
            double pct = goal > 0 ? Math.Max(0, Math.Min(100, 100 * value / goal)) : 0;
            var sp = new StackPanel { Margin = new Thickness(6, 4, 6, 4) };
            sp.Children.Add(new TextBlock { Text = title + ":  " + valueText, FontWeight = FontWeights.Bold });
            var pb = new ProgressBar { Minimum = 0, Maximum = 100, Value = pct, Height = 16, Width = 420, HorizontalAlignment = HorizontalAlignment.Left,
                Foreground = lowerIsBetter ? (pct > 90 ? Red : pct > 70 ? Orange : Green) : (pct >= 100 ? Green : Blue) };
            sp.Children.Add(pb);
            return sp;
        }

        void MarkDirty()
        {
            dirty = true;
            if (saveState != null) { saveState.Text = "●  Unsaved changes - press Save & apply"; saveState.Foreground = Orange; }
        }

        // Toolbar + grid for any editable table.
        UIElement Editor<T>(ObservableCollection<T> col, Func<T> make, DataGrid g, string intro, params UIElement[] extraButtons)
        {
            var dock = new DockPanel();
            var top = new WrapPanel();
            top.Children.Add(Btn("+  Add row", (s, e) => { T x = make(); col.Add(x); g.ScrollIntoView(x); g.SelectedItem = x; }, "Adds an empty row at the bottom."));
            top.Children.Add(Btn("−  Delete selected", (s, e) =>
            {
                var sel = g.SelectedItems.Cast<object>().OfType<T>().ToList();
                if (sel.Count == 0) return;
                if (MessageBox.Show("Delete " + sel.Count + " row(s)?", "U7", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
                foreach (T o in sel) col.Remove(o);
            }, "Removes the selected rows (asks first)."));
            top.Children.Add(Btn("✔  Save & apply", (s, e) => SaveAndApply(), "Saves to disk and gives the changes to the running engine straight away.", Green));
            foreach (UIElement b in extraButtons) top.Children.Add(b);
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            if (!string.IsNullOrEmpty(intro))
            {
                var t = Label(intro, 12, false, Soft);
                DockPanel.SetDock(t, Dock.Top);
                dock.Children.Add(t);
            }
            g.ItemsSource = col;
            dock.Children.Add(g);
            return dock;
        }

        // =====================================================================
        // window layout
        // =====================================================================
        UIElement Build()
        {
            var root = new DockPanel();
            var bottom = new DockPanel { Background = CardBg };
            saveState = new TextBlock { Text = "✓  All changes saved", Foreground = Green, Margin = new Thickness(8, 4, 8, 4), FontWeight = FontWeights.Bold };
            statusText = new TextBlock { Margin = new Thickness(8, 4, 8, 4), Foreground = Ink, TextWrapping = TextWrapping.Wrap };
            DockPanel.SetDock(saveState, Dock.Left);
            bottom.Children.Add(saveState);
            bottom.Children.Add(statusText);
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);

            tabs = new TabControl();
            dashTab = new TabItem { Header = "  Dashboard  ", Content = BuildDashboard() };
            tabs.Items.Add(dashTab);
            todoTab = new TabItem { Header = "  To-Do  ", Content = BuildTodo() };
            tabs.Items.Add(todoTab);
            tabs.Items.Add(new TabItem { Header = "  Goals  ", Content = BuildGoals() });
            tabs.Items.Add(new TabItem { Header = "  Accounts  ", Content = BuildAccounts() });
            tabs.Items.Add(new TabItem { Header = "  Firms  ", Content = BuildFirms() });
            tabs.Items.Add(new TabItem { Header = "  Risk & RR  ", Content = BuildRules() });
            tabs.Items.Add(historyTab = new TabItem { Header = "  Trade history  ", Content = BuildHistory() });
            tabs.Items.Add(ledgerTab = new TabItem { Header = "  Ledger  ", Content = BuildLedger() });
            tabs.Items.Add(resultsTab = new TabItem { Header = "  Results  ", Content = BuildResults() });
            tabs.Items.Add(new TabItem { Header = "  Settings  ", Content = BuildSettings() });
            root.Children.Add(tabs);
            return root;
        }

        // ---------------- Dashboard
        UIElement BuildDashboard()
        {
            var dock = dashDock = new DockPanel();

            var bsp = new StackPanel { Margin = new Thickness(14, 8, 14, 8) };
            bannerText = new TextBlock { FontSize = 26, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White, Text = "STOPPED" };
            bannerSub = new TextBlock { FontSize = 13, Foreground = System.Windows.Media.Brushes.White, Text = "Press Start to begin.", TextWrapping = TextWrapping.Wrap };
            bsp.Children.Add(bannerText); bsp.Children.Add(bannerSub);
            banner = new Border { Child = bsp, Background = Grey, Margin = new Thickness(4), CornerRadius = new CornerRadius(4) };
            DockPanel.SetDock(banner, Dock.Top);
            dock.Children.Add(banner);

            var top = new WrapPanel();
            top.Children.Add(Btn("▶  Start", (s, e) => { SaveAndApply(); PXEngine.I.Start(); }, "Saves your tables, loads the price data and switches BUY and SELL on. Nothing is traded until you click.", Green));
            top.Children.Add(Btn("■  Stop", (s, e) => PXEngine.I.Stop(), "Switches BUY and SELL off. Open trades keep their stop and target."));
            top.Children.Add(Btn("KILL  - flatten and halt everything", (s, e) =>
            {
                if (MessageBox.Show("Close every open position and halt all accounts?", "U7 - KILL", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                    PXEngine.I.Kill();
            }, "Emergency: closes all positions and halts every account.", Red));
            top.Children.Add(new Separator { Width = 16, Visibility = Visibility.Hidden });
            BuildSignalBar(top);
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            FrameworkElement trade = tradePanel = BuildTradePanel();
            DockPanel.SetDock(trade, Dock.Top);
            dock.Children.Add(trade);

            openPanel = new StackPanel { Margin = new Thickness(4, 0, 4, 2), Visibility = Visibility.Collapsed };
            openHead = new TextBlock { FontSize = 14, FontWeight = FontWeights.Bold, Foreground = White, Margin = new Thickness(6, 4, 6, 2) };
            openList = new StackPanel();
            openPanel.Children.Add(openHead);
            openPanel.Children.Add(new ScrollViewer { Content = openList, MaxHeight = 170, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            DockPanel.SetDock(openPanel, Dock.Top);
            dock.Children.Add(openPanel);

            cards = new WrapPanel { Margin = new Thickness(2) };
            DockPanel.SetDock(cards, Dock.Top);
            dock.Children.Add(cards);

            var exp = healthExp = new Expander { Header = "Health checks", IsExpanded = false, Margin = new Thickness(4), Foreground = White };
            healthPanel = new StackPanel { Margin = new Thickness(8, 2, 8, 4) };
            exp.Content = healthPanel;
            DockPanel.SetDock(exp, Dock.Top);
            dock.Children.Add(exp);

            var legend = new WrapPanel { Margin = new Thickness(6, 0, 6, 2) };
            foreach (var kv in new[] { Tuple.Create("ready", RowGreen), Tuple.Create("in a trade", RowBlue), Tuple.Create("paused", RowYellow), Tuple.Create("offline", RowOrange), Tuple.Create("halted - see To-Do", RowRed), Tuple.Create("done for today / disabled", RowGrey) })
                legend.Children.Add(new Border { Background = kv.Item2, Margin = new Thickness(3), Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(3), Child = new TextBlock { Text = kv.Item1, Foreground = Ink } });
            legend.Children.Insert(0, new Border { Background = RowGreen, BorderBrush = Blue, BorderThickness = new Thickness(2), Margin = new Thickness(3), Padding = new Thickness(6, 0, 6, 0), CornerRadius = new CornerRadius(3),
                Child = new TextBlock { Text = "\u25B6 next in line", Foreground = Ink, FontWeight = FontWeights.Bold } });
            DockPanel.SetDock(legend, Dock.Top);
            dock.Children.Add(legend);

            dashGrid = NewGrid(false);
            dashGrid.Columns.Add(TCol("In line", "Line", "NEXT = takes your next trade, then 2, 3 and so on. Order: Priority (Accounts tab), then fewest trades today, then funded before evals, then name. Blank = cannot trade now."));
            dashGrid.Columns.Add(TCol("Account", "Account"));
            dashGrid.Columns.Add(TCol("Firm", "Firm"));
            dashGrid.Columns.Add(TCol("Phase", "State", "Eval or Funded"));
            dashGrid.Columns.Add(TCol("Risk stage", "Stage", "Which Risk & RR row this account uses now"));
            dashGrid.Columns.Add(TCol("Equity $", "Equity"));
            dashGrid.Columns.Add(TCol("Drawdown floor $", "DrawdownFloor", "Equity at or below this = breached"));
            dashGrid.Columns.Add(TCol("Room to floor $", "Buffer", "Equity minus floor"));
            dashGrid.Columns.Add(ProgressColumn());
            dashGrid.Columns.Add(PnlColumn());
            dashGrid.Columns.Add(TCol("Trades today", "Trades"));
            dashGrid.Columns.Add(TCol("Next trade it would take", "NextTrade", "Size, stop, target and risk from its stage right now"));
            dashGrid.Columns.Add(TCol("Payout check", "Payout", "What is still missing for a payout"));
            dashGrid.Columns.Add(TCol("Status", "Status"));
            dashGrid.LoadingRow += (s, e) =>
            {
                PXDash d = e.Row.DataContext as PXDash;
                if (d == null) return;
                string st = d.Status ?? "";
                e.Row.Background = st.StartsWith("HALTED: disabled") || st.StartsWith("done for today") ? RowGrey : st.StartsWith("HALTED") ? RowRed : st == "offline" ? RowOrange
                    : st == "IN TRADE" ? RowBlue : st.StartsWith("paused") ? RowYellow : RowGreen;
                e.Row.Foreground = Ink;
                e.Row.BorderBrush = d.IsNext ? Blue : null; e.Row.BorderThickness = new Thickness(d.IsNext ? 3 : 0); e.Row.FontWeight = d.IsNext ? FontWeights.Bold : FontWeights.Normal;
            };
            dock.Children.Add(dashGrid);
            return dock;
        }

        static DataGridTemplateColumn ProgressColumn()
        {
            var grid = new FrameworkElementFactory(typeof(Grid));
            var pb = new FrameworkElementFactory(typeof(ProgressBar));
            pb.SetBinding(ProgressBar.ValueProperty, new System.Windows.Data.Binding("ProgressPct"));
            pb.SetValue(ProgressBar.MaximumProperty, 100.0);
            pb.SetValue(FrameworkElement.HeightProperty, 18.0);
            pb.SetValue(FrameworkElement.MinWidthProperty, 140.0);
            pb.SetValue(Control.ForegroundProperty, B(102, 187, 106));
            var tx = new FrameworkElementFactory(typeof(TextBlock));
            tx.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Progress"));
            tx.SetValue(TextBlock.ForegroundProperty, System.Windows.Media.Brushes.Black);
            tx.SetValue(TextBlock.FontSizeProperty, 11.0);
            tx.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            tx.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            grid.AppendChild(pb); grid.AppendChild(tx);
            return new DataGridTemplateColumn { Header = Head("Progress", "Eval: towards the profit target. Funded: towards the payout goal."), CellTemplate = new DataTemplate { VisualTree = grid }, MinWidth = 150 };
        }

        static DataGridTemplateColumn PnlColumn()
        {
            var tx = new FrameworkElementFactory(typeof(TextBlock));
            tx.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("DayPnl") { StringFormat = "{0:+#,0;-#,0;0}" });
            tx.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("DayPnlColor"));
            tx.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
            tx.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            return new DataGridTemplateColumn { Header = Head("Today $", "Profit or loss since today's start (18:00 ET)"), CellTemplate = new DataTemplate { VisualTree = tx } };
        }

        // ---------------- signal bar
        void BuildSignalBar(Panel top)
        {
            top.Children.Add(new TextBlock { Text = "Signal rule", Foreground = White, Margin = new Thickness(6, 9, 4, 4) });
            ruleBox = new ComboBox { ItemsSource = RuleNames, Width = 160, Margin = new Thickness(0, 4, 8, 4), ToolTip = "What U7 watches for you. Its numbers are on the Settings tab. Off = no signals. You can switch at any time." };
            soundBox = new CheckBox { Content = "Sound", Foreground = White, Margin = new Thickness(4, 9, 8, 4) };
            popupBox = new CheckBox { Content = "Pop-up", Foreground = White, Margin = new Thickness(4, 9, 8, 4) };
            SyncSignalBar();
            ruleBox.SelectionChanged += (s, e) =>
            {
                if (syncing || ruleBox.SelectedIndex < 0) return;
                SetSetting("SignalRule", RuleKeys[ruleBox.SelectedIndex]);
                PXEngine.I.RuleChanged();
                Refresh();
            };
            soundBox.Click += (s, e) => SetSetting("SignalSound", soundBox.IsChecked == true ? "true" : "false");
            popupBox.Click += (s, e) => SetSetting("SignalPopup", popupBox.IsChecked == true ? "true" : "false");
            top.Children.Add(ruleBox); top.Children.Add(soundBox); top.Children.Add(popupBox);
            top.Children.Add(Btn("Try the alert", (s, e) => ShowPopup(null), "Shows the pop-up and plays the BUY sound, so you can set the volume and drag the window where you want it. Sends nothing."));
            top.Children.Add(Btn("Small view", (s, e) => ShowSmall(), "Only the signal, the next trade and the two buttons, on top of your other windows. Close it to come back here.", Blue));
        }

        // Shows what the settings say, also after a change on the Settings tab.
        void SyncSignalBar()
        {
            if (ruleBox == null) return;
            syncing = true;
            try
            {
                if (!ruleBox.IsDropDownOpen) ruleBox.SelectedIndex = Array.IndexOf(RuleKeys, PXEngine.AlertRule);
                soundBox.IsChecked = PXStore.B("SignalSound", true); popupBox.IsChecked = PXStore.B("SignalPopup", true);
            }
            finally { syncing = false; }
        }

        // Saves one setting at once, without the other unsaved changes in your tables.
        void SetSetting(string key, string value)
        {
            lock (PXStore.Gate)
            {
                PXSetting row = PXStore.Settings.FirstOrDefault(x => x.Key == key);
                if (row == null) return;
                row.Value = value;
                PXSetting shownRow = settings.FirstOrDefault(x => x.Key == key);
                if (shownRow != null) shownRow.Value = value;
                PXCsv.Save("Settings.csv", PXStore.Settings);
            }
            RefreshSettingsView();
        }

        void RefreshSettingsView()
        {
            if (settingsView == null) return;
            if (!settingsView.IsEditingItem && !settingsView.IsAddingNew) settingsView.Refresh();
        }

        // ---------------- small view: the same trade panel, moved to a small window on top of the others
        void ShowSmall()
        {
            if (small != null) { small.Activate(); return; }
            ClosePopup();
            int at = dashDock.Children.IndexOf(tradePanel);
            dashDock.Children.Remove(tradePanel);
            SetSmall(true);
            var w = new Window { Title = "U7", Content = tradePanel, Width = 640, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.ToolWindow, Topmost = true, Background = B(45, 45, 48),
                WindowStartupLocation = WindowStartupLocation.Manual, Left = smallAt.HasValue ? smallAt.Value.X : SystemParameters.WorkArea.Right - 660, Top = smallAt.HasValue ? smallAt.Value.Y : SystemParameters.WorkArea.Top + 20 };
            WindowState before = WindowState;
            w.Closing += (s, e) =>
            {
                smallAt = new Point(w.Left, w.Top);
                w.Content = null;
                if (small == null) return;           // U7 itself is closing
                small = null;
                SetSmall(false);
                dashDock.Children.Insert(at, tradePanel);
                WindowState = before;
                Activate();
                Refresh();
            };
            small = w;
            w.Show();
            WindowState = WindowState.Minimized;
            RefreshNext();
        }

        void SetSmall(bool on)
        {
            Visibility v = on ? Visibility.Collapsed : Visibility.Visible;
            nextInfo.Tag = on ? "small" : null; nextAfter.Visibility = v;
            foreach (UIElement x in tradeButtons.Children) if (x is Button && x != skipBtn) x.Visibility = v;
            foreach (Button b in new[] { buyBtn, sellBtn }) { b.Width = on ? 130 : 190; b.FontSize = on ? 24 : 30; }
            buyWhy.MaxWidth = sellWhy.MaxWidth = on ? 130 : 190;
        }

        // ---------------- open trades
        void RefreshOpen()
        {
            List<PXOpen> open = PXEngine.I.OpenTrades();
            foreach (string gone in openRows.Keys.Where(k => !open.Any(o => o.Account == k)).ToList()) { openList.Children.Remove(openRows[gone].Box); openRows.Remove(gone); }
            foreach (PXOpen o in open)
            {
                OpenRow r;
                if (!openRows.TryGetValue(o.Account, out r))
                {
                    string acc = o.Account;
                    r = new OpenRow { What = new TextBlock { Foreground = Ink, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap },
                        Money = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold, Width = 110, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) } };
                    r.Close = Btn("Close", (s, e) => { clickResult.Text = DateTime.Now.ToString("HH:mm:ss") + "  " + PXEngine.I.CloseOne(acc); clickResult.Foreground = Grey; RefreshOpen(); }, "Closes this trade at the market price now and cancels its stop and target.", Red);
                    r.Close.Focusable = false;
                    var d = new DockPanel { Margin = new Thickness(10, 2, 4, 2) };
                    DockPanel.SetDock(r.Close, Dock.Right); DockPanel.SetDock(r.Money, Dock.Right);
                    d.Children.Add(r.Close); d.Children.Add(r.Money); d.Children.Add(r.What);
                    r.Box = new Border { Child = d, Background = RowBlue, CornerRadius = new CornerRadius(3), Margin = new Thickness(2) };
                    openRows[acc] = r; openList.Children.Add(r.Box);
                }
                r.What.Text = o.Account + " (" + o.Firm + ")   " + o.Side + " " + o.Qty + (o.Filled ? " from " + o.Entry.ToString("0.##") + (o.Stop > 0 ? "   stop " + o.Stop.ToString("0.##") : "   NO STOP SEEN") + (o.Target > 0 ? "   target " + o.Target.ToString("0.##") : "") : "   waiting for the fill");
                r.Money.Text = o.HasPnl ? Money(o.Pnl) : "-";
                r.Money.Foreground = o.Pnl >= 0 ? Green : Red;
                r.Close.IsEnabled = !o.Closing; r.Close.Content = o.Closing ? "Closing..." : "Close";
            }
            openPanel.Visibility = open.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            openHead.Text = "Open trades: " + open.Count + (open.Any(o => o.HasPnl) ? ", together " + Money(open.Sum(o => o.Pnl)) + " before commission" : "");
        }

        static string Money(double v) { return (v >= 0 ? "+$" : "-$") + Math.Abs(v).ToString("N0"); }

        // ---------------- trade panel: SELL | Next up | BUY
        // The buttons cannot take keyboard focus, so Space or Enter never places a trade.
        static Button BigBtn(string text, System.Windows.Media.Brush bg, RoutedEventHandler h, string tip)
        {
            var b = new Button { Content = text, Width = 190, MinHeight = 96, FontSize = 30, FontWeight = FontWeights.Bold, Background = bg, Foreground = System.Windows.Media.Brushes.White,
                Margin = new Thickness(4), Focusable = false, IsEnabled = false, ToolTip = tip };
            ToolTipService.SetShowOnDisabled(b, true);
            b.Click += h;
            return b;
        }

        FrameworkElement BuildTradePanel()
        {
            var g = new Grid { Margin = new Thickness(4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            sellBtn = BigBtn("SELL", Red, (s, e) => TradeClick(-1), "One click = one short trade on the account shown, with its stop and target.");
            buyBtn = BigBtn("BUY", Green, (s, e) => TradeClick(1), "One click = one long trade on the account shown, with its stop and target.");
            sellWhy = new TextBlock { Foreground = LiteOrange, TextWrapping = TextWrapping.Wrap, MaxWidth = 190, Margin = new Thickness(4, 0, 4, 0) };
            buyWhy = new TextBlock { Foreground = LiteOrange, TextWrapping = TextWrapping.Wrap, MaxWidth = 190, Margin = new Thickness(4, 0, 4, 0) };
            var left = new StackPanel(); left.Children.Add(sellBtn); left.Children.Add(sellWhy);
            var right = new StackPanel(); right.Children.Add(buyBtn); right.Children.Add(buyWhy);
            Grid.SetColumn(left, 0); Grid.SetColumn(right, 2);

            var mid = new StackPanel { Margin = new Thickness(14, 6, 14, 6) };
            signalText = new TextBlock { FontSize = 13, Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
            nextTitle = new TextBlock { FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Ink, TextWrapping = TextWrapping.Wrap };
            nextTrade = new TextBlock { FontSize = 16, FontWeight = FontWeights.Bold, Foreground = Blue, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
            nextInfo = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap };
            nextAfter = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap };
            var row = tradeButtons = new WrapPanel();
            skipBtn = Btn("Skip to the next account", (s, e) => { if (shown != null) PXEngine.I.SkipNext(shown.Account); Refresh(); }, "Moves this account to the back of the line. Skips are forgotten after your next trade.");
            row.Children.Add(skipBtn);
            row.Children.Add(Btn("Use the selected account", (s, e) =>
            {
                PXDash d = dashGrid.SelectedItem as PXDash;
                clickResult.Text = d == null ? "Select an account row in the table below first." : PXEngine.I.Pick(d.Account);
                clickResult.Foreground = Grey;
                Refresh();
            }, "Puts the row you selected in the table below first in line, for one trade."));
            clickResult = new TextBlock { FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 9, 4, 4) };
            row.Children.Add(clickResult);
            foreach (UIElement x in new UIElement[] { signalText, nextTitle, nextTrade, nextInfo, nextAfter, row }) mid.Children.Add(x);
            var card = tradeCard = new Border { Child = mid, Background = CardBg, BorderBrush = Blue, BorderThickness = new Thickness(0, 0, 0, 3), CornerRadius = new CornerRadius(4), Margin = new Thickness(4) };
            Grid.SetColumn(card, 1);
            g.Children.Add(left); g.Children.Add(card); g.Children.Add(right);
            return g;
        }

        string TradeClick(int dir, int alertId = 0)
        {
            // the main button belongs to the signal it was lit for
            if (alertId == 0 && seen != null && seen.Dir == dir) alertId = seen.Id;
            string msg = PXEngine.I.ManualTrade(dir, shown, alertId);
            clickResult.Text = DateTime.Now.ToString("HH:mm:ss") + "  " + msg;
            clickResult.Foreground = msg.StartsWith("Nothing sent") ? Red : Green;
            Refresh();
            RefreshOpen();
            return msg;
        }

        // ---------------- signal alert and open trades: runs 4 times a second
        void WatchAlert()
        {
            if (fastTicks++ % 2 == 0) RefreshOpen();
            PXAlert a = PXEngine.I.Alert;
            int id = a == null ? 0 : a.Id, was = seen == null ? 0 : seen.Id;
            if (id != was)
            {
                seen = a;
                if (popup != null && !popSample && popClose == DateTime.MaxValue) ClosePopup();
                Refresh();
                if (a != null && Interlocked.Exchange(ref popupFor, a.Id) != a.Id)
                {
                    if (PXStore.B("SignalPopup", true) && small == null) ShowPopup(a);   // the small view is on top already
                    else if (PXStore.B("SignalSound", true)) Beep(a.Dir);
                }
            }
            if (a != null)
            {
                bool on = DateTime.Now.Millisecond < 500;
                Button lit = a.Dir > 0 ? buyBtn : sellBtn;
                lit.Content = a.Side + "\n" + Left(a);
                if (lit.IsEnabled) lit.Opacity = on ? 1 : 0.6;
                double mv = PXEngine.I.AlertMove(a);
                string text = a.Side + " signal" + (a.Note.Length > 0 ? " (" + a.Note + ")" : "") + ": press " + a.Side + " within " + Left(a) + "." +
                    " Price since the signal: " + (Math.Abs(mv) < 0.01 ? "the same" : Math.Abs(mv).ToString("0.##") + " points " + (mv > 0 ? "worse" : "better")) + ".";
                signalText.Text = text;
                if (popup != null && !popSample) popInfo.Text = text;
            }
            if (popup != null)
            {
                // half a second of delay, so a click meant for the window underneath cannot place a trade
                bool ready = (DateTime.Now - popSince).TotalMilliseconds > 700;
                popBtn.IsEnabled = popClose == DateTime.MaxValue && ready && (popSample || (a != null && (a.Dir > 0 ? buyBtn : sellBtn).IsEnabled));
                popBtn.Opacity = popBtn.IsEnabled ? 1 : 0.4;
                if (DateTime.Now >= popClose) ClosePopup();
            }
        }

        static string Left(PXAlert a) { return (a.SecondsLeft / 60) + ":" + (a.SecondsLeft % 60).ToString("00"); }

        // a = null shows a sample that sends nothing.
        void ShowPopup(PXAlert a)
        {
            ClosePopup();
            popSample = a == null; popSince = DateTime.Now; popClose = DateTime.MaxValue;
            int dir = a == null ? 1 : a.Dir;
            System.Windows.Media.Brush col = dir > 0 ? Green : Red;
            var sp = new StackPanel { Margin = new Thickness(14, 10, 14, 12) };
            popHead = new TextBlock { FontSize = 22, FontWeight = FontWeights.Bold, Foreground = col, Text = (dir > 0 ? "BUY" : "SELL") + " signal" + (popSample ? " (sample)" : "") };
            popTrade = new TextBlock { FontSize = 14, FontWeight = FontWeights.Bold, Foreground = Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 2) };
            popInfo = new TextBlock { Foreground = Grey, TextWrapping = TextWrapping.Wrap };
            popResult = new TextBlock { FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            popBtn = BigBtn(dir > 0 ? "BUY" : "SELL", col, (s, e) => PopupClick(dir, a), null);
            popBtn.Width = double.NaN; popBtn.MinHeight = 80; popBtn.Margin = new Thickness(0, 8, 0, 4); popBtn.HorizontalAlignment = HorizontalAlignment.Stretch;
            popNo = Btn(popSample ? "Close" : "Not this one", (s, e) => { if (a != null) PXEngine.I.DismissAlert(a.Id); ClosePopup(); Refresh(); }, null);
            popNo.Focusable = false;
            if (popSample)
            {
                popTrade.Text = "The account, size, stop, target and risk stand here.";
                popInfo.Text = "Drag this window where you want it; it stays there until you close U7. The button sends nothing in this sample.";
            }
            foreach (UIElement x in new UIElement[] { popHead, popTrade, popInfo, popBtn, popNo, popResult }) sp.Children.Add(x);
            var frame = new Border { Child = sp, Background = CardBg, BorderBrush = col, BorderThickness = new Thickness(4) };
            // ShowActivated = false: the keyboard stays with the window you are working in
            popup = new Window { Title = "U7 signal", Content = frame, Width = 380, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Topmost = true, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
            Window w = popup;
            w.Left = popAt.HasValue ? popAt.Value.X : SystemParameters.WorkArea.Right - 400;
            w.Top = popAt.HasValue ? popAt.Value.Y : SystemParameters.WorkArea.Bottom - 340;
            frame.MouseLeftButtonDown += (s, e) => { try { w.DragMove(); popAt = new Point(w.Left, w.Top); } catch { } };
            if (!popSample) RefreshNext();
            w.Show();
            if (popSample || PXStore.B("SignalSound", true)) Beep(dir);
        }

        void PopupClick(int dir, PXAlert a)
        {
            if (a == null) { popResult.Text = "Sample: nothing was sent."; popResult.Foreground = Green; popClose = DateTime.Now.AddSeconds(3); return; }
            popClose = DateTime.Now.AddSeconds(5);       // from here on the pop-up keeps showing the trade you clicked
            string msg = TradeClick(dir, a.Id);
            bool sent = !msg.StartsWith("Nothing sent");
            popResult.Text = msg; popResult.Foreground = sent ? Green : Red;
            if (sent || PXEngine.I.Alert == null) { popBtn.IsEnabled = false; popNo.Visibility = Visibility.Collapsed; }
            else popClose = DateTime.MaxValue;           // the signal still waits: you can try again
        }

        void ClosePopup()
        {
            Window w = popup; popup = null; popClose = DateTime.MaxValue;
            if (w != null) try { w.Close(); } catch { }
        }

        // Rising notes = BUY, falling notes = SELL. Made here, so no sound file is needed.
        static System.Media.SoundPlayer player;
        static void Beep(int dir)
        {
            try
            {
                const int rate = 22050, note = rate / 6;
                double[] hz = dir > 0 ? new[] { 523.0, 784, 0, 523, 784 } : new[] { 784.0, 523, 0, 784, 523 };
                var ms = new MemoryStream(); var w = new BinaryWriter(ms);
                int bytes = hz.Length * note * 2;
                w.Write(new[] { 'R', 'I', 'F', 'F' }); w.Write(36 + bytes); w.Write(new[] { 'W', 'A', 'V', 'E', 'f', 'm', 't', ' ' });
                w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(rate); w.Write(rate * 2); w.Write((short)2); w.Write((short)16);
                w.Write(new[] { 'd', 'a', 't', 'a' }); w.Write(bytes);
                foreach (double f in hz)
                    for (int k = 0; k < note; k++) w.Write((short)(12000 * Math.Min(1, Math.Min(k, note - k) / 300.0) * Math.Sin(2 * Math.PI * f * k / rate)));
                w.Flush(); ms.Position = 0;
                player = new System.Media.SoundPlayer(ms);
                player.Play();
            }
            catch (Exception ex) { PXStore.Log("engine", "sound " + ex.Message); }
        }

        void RefreshNext()
        {
            if (nextTitle == null) return;
            PXNext n = PXEngine.I.Next();
            shown = n;
            bool has = n.Account.Length > 0, ok = has && n.Block.Length == 0;
            PXAlert al = PXEngine.I.Alert;
            int want = al == null ? 0 : al.Dir;          // while a signal waits, only its side can be pressed
            buyBtn.IsEnabled = ok && n.BuyBlock.Length == 0 && want >= 0; sellBtn.IsEnabled = ok && n.SellBlock.Length == 0 && want <= 0;
            if (want <= 0) buyBtn.Content = "BUY";
            if (want >= 0) sellBtn.Content = "SELL";
            tradeCard.BorderBrush = want > 0 ? Green : want < 0 ? Red : Blue; tradeCard.BorderThickness = want != 0 ? new Thickness(4) : new Thickness(0, 0, 0, 3);
            signalText.Foreground = want > 0 ? Green : want < 0 ? Red : Grey; signalText.FontWeight = want != 0 ? FontWeights.Bold : FontWeights.Normal; signalText.FontSize = want != 0 ? 16 : 13;
            if (want == 0) signalText.Text = PXEngine.I.AlertLine();
            buyBtn.Opacity = buyBtn.IsEnabled ? 1 : 0.35; sellBtn.Opacity = sellBtn.IsEnabled ? 1 : 0.35;
            buyWhy.Text = ok && n.BuyBlock.Length > 0 ? "Would hedge: " + n.BuyBlock : ""; sellWhy.Text = ok && n.SellBlock.Length > 0 ? "Would hedge: " + n.SellBlock : "";
            skipBtn.IsEnabled = has && n.Ready > 1;
            nextTitle.Text = has ? "Next up: " + n.Account + "   (" + n.Firm + ", " + n.State + ")" + (n.Picked ? "   picked by you" : "") : "Next up: nobody";
            nextTrade.Text = has ? n.Qty + " MNQ   stop " + n.StopPts + " pts   target " + n.TgtPts + " pts   risk $" + n.Risk.ToString("N0") + " to make $" + n.Win.ToString("N0") + "   (RR " + n.Rr + ")" : "";
            if (popup != null && !popSample && popClose == DateTime.MaxValue) popTrade.Text = ok ? n.Account + "   (" + n.Firm + ", " + n.State + ")\n" + nextTrade.Text : n.Block;
            nextInfo.Text = n.Block.Length > 0 ? n.Block : n.Stage + ": " + n.Why + ". Room to the drawdown floor $" + n.Buffer.ToString("N0") + (n.Note.Length > 0 ? ". " + n.Note : "") + ".";
            nextInfo.Foreground = n.Block.Length > 0 ? Red : Grey;
            nextInfo.Visibility = nextInfo.Tag != null && n.Block.Length == 0 ? Visibility.Collapsed : Visibility.Visible;   // small view: only if something is wrong
            nextInfo.ToolTip = has ? "Rule used: " + n.Rule : null;
            nextAfter.Text = has ? n.Ready + " account(s) ready" + (n.After.Count > 0 ? ", then " + string.Join(", ", n.After.ToArray()) : "") + (n.Others.Length > 0 ? "   \u00b7   not ready: " + n.Others : "") : "";
        }

        // ---------------- optimizer (on the Risk & RR tab)
        const string AllMine = "All plans my accounts use";

        UIElement BuildOptimizer()
        {
            var sp = new StackPanel { Margin = new Thickness(4) };
            var row = new WrapPanel();
            Func<string, TextBlock> lab = t => new TextBlock { Text = t, Foreground = White, Margin = new Thickness(10, 9, 4, 4) };
            var names = new ObservableCollection<string>(new[] { AllMine }.Concat(firmNames));
            firmNames.CollectionChanged += (s, e) => { foreach (string n in firmNames) if (!names.Contains(n)) names.Add(n); foreach (string n in names.ToList()) if (n != AllMine && firmNames.Count > 0 && !firmNames.Contains(n)) names.Remove(n); };
            var firm = new ComboBox { ItemsSource = names, Width = 220, Margin = new Thickness(0, 4, 4, 4), SelectedIndex = 0, ToolTip = "The firm plan and size to work out" };
            var aim = new ComboBox { Width = 270, Margin = new Thickness(0, 4, 4, 4), SelectedIndex = 0, ItemsSource = PXOpt.Aims,
                ToolTip = "Small bankroll: the first funded trade aims for at most 1.5 x its risk, so payouts come more often. Per eval: get the most out of every fee, with a bigger first target. Per slot: when the number of accounts is what holds you back." };
            var edge = new TextBox { Width = 50, Margin = new Thickness(0, 4, 4, 4), Text = "0",
                ToolTip = "How much more often your entries win than a coin flip, in percentage points. 0 = no edge. 2 = 52 wins instead of 50 at RR 1. Try -2 to see how a plan holds up with poor entries." };
            optRun = Btn("Find the best risk and RR", (s, e) => RunOptimizer(firm.SelectedItem as string, edge.Text, aim.SelectedIndex), "Plays thousands of accounts under the firm's rules, risking the whole drawdown. Changes nothing until you press Use these.", Blue);
            optApply = Btn("Use these", (s, e) => ApplyOptimizer(), "Saves the suggested rows for these firm plans. Accounts use them from the next trade.", Green);
            optApply.IsEnabled = false;
            foreach (UIElement x in new UIElement[] { lab("Firm plan"), firm, lab("Aim"), aim, lab("Win rate vs coin flip (points)"), edge, optRun, optApply }) row.Children.Add(x);
            sp.Children.Add(row);
            optText = Label("All-in plan: every trade that builds profit risks the whole room to the floor. One trade per account a day. It cannot tell you whether you have an edge.", 12, false, Soft);
            sp.Children.Add(optText);
            optGrid = NewGrid(false);
            optGrid.Visibility = Visibility.Collapsed; optGrid.MaxHeight = 260;
            optGrid.Columns.Add(TCol("Firm plan", "Firm"));
            optGrid.Columns.Add(TCol("Stage", "Stage"));
            optGrid.Columns.Add(TCol("Now, as a trade", "Now"));
            optGrid.Columns.Add(TCol("Best, as a trade", "Best"));
            optGrid.LoadingRow += (s, e) => { e.Row.Foreground = Ink; e.Row.Background = ((e.Row.DataContext as PXOptRow) ?? new PXOptRow { Stage = "" }).Stage.StartsWith("EVAL") ? RowBlue : RowGreen; };
            sp.Children.Add(optGrid);
            return sp;
        }

        void RunOptimizer(string firmName, string edgeText, int aim)
        {
            if (opt != null) { optStop = true; opt.Cancel = true; optText.Text = "Stopping..."; return; }
            double edge;
            if (dirty) { optText.Text = "Press Save & apply first, so the optimizer sees your changes."; return; }
            var plans = (firmName == AllMine ? accounts.Where(a => a.Enabled).Select(a => a.Firm).Distinct(StringComparer.OrdinalIgnoreCase) : new[] { firmName }).Select(n => PXStore.FindFirm(n ?? "")).Where(f => f != null).ToList();
            if (plans.Count == 0) { optText.Text = firmName == AllMine ? "No account with a firm is switched on. Pick a firm plan instead." : "Pick a firm plan."; return; }
            if (!double.TryParse((edgeText ?? "").Trim().Replace("+", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out edge) || edge < -20 || edge > 20) { optText.Text = "The win rate must be a number between -20 and 20, such as 0 or 1.5."; return; }
            aim = Math.Max(0, aim);
            opt = new PXOpt(plans[0], 2.0, edge); optStop = false; optResults = null; optApply.IsEnabled = false; optRun.Content = "Stop"; optGrid.Visibility = Visibility.Collapsed;
            int at = 0;
            var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            tick.Tick += (s, e) => { PXOpt o = opt; if (o != null && !optStop) optText.Text = "Simulating " + plans[Math.Min(at, plans.Count - 1)].Firm + "... " + o.DonePct + "%" + (plans.Count > 1 ? "   (" + (at + 1) + " of " + plans.Count + ")" : ""); };
            tick.Start();
            var th = new Thread(() =>
            {
                var res = new List<PXOptResult>();
                for (int i = 0; i < plans.Count && !optStop; i++)
                {
                    at = i;
                    try { PXOpt o = i == 0 ? opt : new PXOpt(plans[i], 2.0, edge); opt = o; if (optStop) break; res.Add(o.Run(aim)); }
                    catch (Exception ex) { res.Add(new PXOptResult { Firm = plans[i].Firm, Error = ex.Message }); }
                }
                Dispatcher.BeginInvoke(new Action(() => { tick.Stop(); opt = null; optRun.Content = "Find the best risk and RR"; ShowOptimizer(res, aim); }));
            });
            th.IsBackground = true; th.Priority = ThreadPriority.BelowNormal;   // never slows the trading side down
            th.Start();
        }

        static string OptLine(string name, PXOptScore s)
        {
            return name + ": " + (s.Pass * 100).ToString("F0") + "% of evals pass, " + (s.PaidShare * 100).ToString("F0") + "% ever pay, " + (s.Net >= 0 ? "+$" : "-$") + Math.Abs(s.Net).ToString("N0") +
                " per eval after fees, " + s.Days.ToString("F1") + " trading days per eval.";
        }

        void ShowOptimizer(List<PXOptResult> res, int aim)
        {
            if (optStop) { optText.Text = "Stopped. Nothing was changed."; return; }
            var good = res.Where(r => r.Error.Length == 0).ToList();
            var text = new List<string>();
            foreach (PXOptResult r in res)
            {
                if (r.Error.Length > 0) { text.Add(r.Firm + ": no result, " + r.Error + "."); continue; }
                PXFirm f = PXStore.FindFirm(r.Firm);
                text.Add(r.Firm + (r.Better ? "" : ": your rows are about as good, no need to change them") + (r.AllIn.StartsWith("OK") ? "" : "   [" + r.AllIn + "]") + (f != null && f.EvalFee <= 0 ? "   (no eval price on the Firms tab, so the fee counts as $0)" : ""));
                text.Add("   " + OptLine("Now", r.Now)); text.Add("   " + OptLine("Best found", r.Best));
            }
            optText.Text = string.Join("\n", text.ToArray());
            optResults = good.Where(r => r.Better).ToList();
            optGrid.ItemsSource = good.SelectMany(r => r.Rows).ToList(); optGrid.Visibility = good.Count > 0 ? Visibility.Visible : Visibility.Collapsed; optApply.IsEnabled = optResults.Count > 0;
        }

        void ApplyOptimizer()
        {
            if (optResults == null || optResults.Count == 0) return;
            foreach (PXOptResult r in optResults)
            {
                foreach (PXRiskRule old in rules.Where(x => string.Equals((x.Firm ?? "").Trim(), r.Firm, StringComparison.OrdinalIgnoreCase)).ToList()) rules.Remove(old);
                for (int i = r.Rows.Count - 1; i >= 0; i--) { rules.Insert(0, r.Rows[i].Rule); newRules.Add(r.Rows[i].Rule); }
            }
            SaveAndApply();
            optApply.IsEnabled = false;
            optText.Text += "\nSaved for " + string.Join(", ", optResults.Select(r => r.Firm).ToArray()) + ". The rows are at the top of the table.";
        }

        // ---------------- To-Do
        UIElement BuildTodo()
        {
            var dock = new DockPanel();
            var top = new WrapPanel();
            top.Children.Add(Btn("✔  Mark selected done", (s, e) =>
            {
                lock (PXStore.Gate)
                {
                    foreach (object o in todoGrid.SelectedItems) { PXTodoRow t = o as PXTodoRow; if (t != null && t.Src != null) t.Src.Done = true; }
                    PXStore.TodoVersion++;
                    PXCsv.Save("Todo.csv", PXStore.Todos);
                }
            }, "Select one or more rows first (Ctrl/Shift for several).", Green));
            top.Children.Add(Btn("Fill it in\u2026", (s, e) =>
            {
                PXTodoRow t = todoGrid.SelectedItem as PXTodoRow;
                string act = t != null && t.Src != null ? t.Src.Action : "";
                if (act != "ACTIVATE FUNDED" && act != "REQUEST PAYOUT") { MessageBox.Show("Select an ACTIVATE FUNDED or REQUEST PAYOUT line first.", "U7", MessageBoxButton.OK, MessageBoxImage.Information); return; }
                PhaseDialog(accounts.FirstOrDefault(a => a.Account == t.Src.Account), act == "REQUEST PAYOUT");
            }, "For a passed eval or a paid payout: updates the account row and the Ledger, and ticks the to-do off.", Blue));
            top.Children.Add(new TextBlock { Text = "Group by", Margin = new Thickness(14, 9, 4, 4) });
            todoGroup = new ComboBox { Width = 100, Margin = new Thickness(0, 4, 4, 4), ItemsSource = new[] { "None", "Action", "Firm", "Account" }, SelectedIndex = 1 };
            todoGroup.SelectionChanged += (s, e) => RefreshTodo();
            top.Children.Add(todoGroup);
            top.Children.Add(new TextBlock { Text = "Show", Margin = new Thickness(10, 9, 4, 4) });
            todoFilter = new ComboBox
            {
                Width = 160, Margin = new Thickness(0, 4, 4, 4), SelectedIndex = 0,
                ItemsSource = new[] { "All", "PLAN", "REQUEST PAYOUT", "ACTIVATE FUNDED", "BUY REPLACEMENT", "CHECK ACCOUNT", "FIX", "CHECK STRATEGY", "SETUP", "INFO" }
            };
            todoFilter.SelectionChanged += (s, e) => RefreshTodo();
            top.Children.Add(todoFilter);
            todoShowDone = new CheckBox { Content = "Show done", Margin = new Thickness(10, 9, 4, 4) };
            todoShowDone.Click += (s, e) => RefreshTodo();
            top.Children.Add(todoShowDone);
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            todoSummary = new TextBlock { Margin = new Thickness(8, 2, 4, 6), FontWeight = FontWeights.Bold, FontSize = 14 };
            DockPanel.SetDock(todoSummary, Dock.Top);
            dock.Children.Add(todoSummary);

            todoGrid = NewGrid(false);
            todoGrid.RowHeight = double.NaN;
            todoGrid.Columns.Add(TCol("Priority", "Priority"));
            todoGrid.Columns.Add(TCol("Action", "Action"));
            todoGrid.Columns.Add(TCol("Account", "Account"));
            todoGrid.Columns.Add(TCol("Firm", "Firm"));
            var what = new DataGridTextColumn { Header = "What to do", Binding = new System.Windows.Data.Binding("What"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) };
            var wrap = new Style(typeof(TextBlock));
            wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            what.ElementStyle = wrap;
            todoGrid.Columns.Add(what);
            todoGrid.Columns.Add(TCol("Time", "Time"));
            todoGrid.Columns.Add(TCol("Done", "Done"));
            string xaml = "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<TextBlock FontWeight='Bold' FontSize='13' Margin='4,8,4,2'><TextBlock.Text><MultiBinding StringFormat='{}{0}   ({1})'>" +
                "<Binding Path='Name'/><Binding Path='ItemCount'/></MultiBinding></TextBlock.Text></TextBlock></DataTemplate>";
            todoGrid.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(xaml) });
            todoGrid.LoadingRow += (s, e) =>
            {
                PXTodoRow r = e.Row.DataContext as PXTodoRow;
                if (r == null) return;
                e.Row.Foreground = Ink;
                if (r.Done == "yes") { e.Row.Background = RowGrey; e.Row.Foreground = Grey; return; }
                e.Row.Background = r.Priority == "HIGH" ? RowRed : r.Priority == "MED" ? RowYellow : RowGreen;
            };
            dock.Children.Add(todoGrid);
            return dock;
        }

        void RefreshTodo()
        {
            try
            {
                List<PXTodo> items;
                lock (PXStore.Gate) { items = PXStore.Todos.ToList(); }
                var open = items.Where(t => !t.Done).ToList();
                string[] order = { "REQUEST PAYOUT", "ACTIVATE FUNDED", "BUY REPLACEMENT", "FIX", "CHECK ACCOUNT", "PLAN", "CHECK STRATEGY", "SETUP", "INFO" };
                var parts = new List<string>();
                foreach (string act in order)
                {
                    int c = open.Count(t => (t.Action ?? "INFO") == act);
                    if (c > 0) parts.Add(act + " " + c);
                }
                int high = open.Count(t => t.Priority == 1);
                todoSummary.Text = open.Count == 0 ? "✓  Nothing to do." : open.Count + " open  (" + high + " HIGH)     " + string.Join("   ·   ", parts);
                todoSummary.Foreground = high > 0 ? Red : open.Count > 0 ? Orange : Green;
                todoTab.Header = open.Count == 0 ? "  To-Do  " : "  To-Do (" + open.Count + ")  ";

                bool showDone = todoShowDone.IsChecked == true;
                string flt = todoFilter.SelectedItem as string ?? "All";
                var rows = items
                    .Where(t => showDone || !t.Done)
                    .Where(t => flt == "All" || (t.Action ?? "INFO") == flt)
                    .OrderBy(t => t.Done)
                    .ThenBy(t => t.Priority <= 0 ? 2 : t.Priority)
                    .ThenBy(t => Array.IndexOf(order, t.Action ?? "INFO"))
                    .ThenByDescending(t => t.Time)
                    .Select(t => new PXTodoRow
                    {
                        Priority = t.Priority == 1 ? "HIGH" : t.Priority == 3 ? "LOW" : "MED",
                        Action = string.IsNullOrEmpty(t.Action) ? "INFO" : t.Action,
                        Account = t.Account ?? "", Firm = t.Firm ?? "",
                        What = string.IsNullOrEmpty(t.Detail) ? t.Message : t.Detail,
                        Time = t.Time, Done = t.Done ? "yes" : "", Src = t
                    }).ToList();
                var view = new System.Windows.Data.ListCollectionView(rows);
                string g = todoGroup.SelectedItem as string ?? "None";
                if (g != "None") view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(g));
                todoGrid.ItemsSource = view;
            }
            catch { }
        }

        // ---------------- Goals
        UIElement BuildGoals()
        {
            var g = NewGrid(true);
            g.Columns.Add(TCol("Month (yyyy-MM)", "Month"));
            g.Columns.Add(TCol("Payouts wanted $", "PayoutUsd"));
            g.Columns.Add(TCol("Number of payouts", "PayoutCount"));
            g.Columns.Add(TCol("Funded accounts by month end", "FundedTarget"));
            g.Columns.Add(TCol("Accounts to keep running", "ActiveAccounts"));
            g.Columns.Add(TCol("Fee budget $", "FeeBudget"));
            g.Columns.Add(TCol("Cost of one eval $", "AvgEvalCost"));
            g.Columns.Add(new DataGridTextColumn { Header = "Notes", Binding = new System.Windows.Data.Binding("Notes"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            var dock = new DockPanel();
            goalSummary = Label(PXPlanner.LastSummary, 13, true);
            DockPanel.SetDock(goalSummary, Dock.Top);
            dock.Children.Add(goalSummary);
            goalBars = new StackPanel { Margin = new Thickness(4) };
            DockPanel.SetDock(goalBars, Dock.Top);
            dock.Children.Add(goalBars);
            var build = Btn("Build today's plan now", (s, e) => { SaveAndApply(); PXPlanner.Build(); RefreshGoals(); }, "Writes today's PLAN items on the To-Do tab (also happens every morning).", Blue);
            dock.Children.Add(Editor(goals, () => new PXGoal(), g, "One row per month. Each morning the To-Do gets PLAN items built from the current month's row.", build));
            return dock;
        }

        void RefreshGoals()
        {
            if (goalBars == null) return;
            goalSummary.Text = PXPlanner.LastSummary;
            goalBars.Children.Clear();
            if (PXPlanner.ActiveGoal <= 0 && PXPlanner.PayGoal <= 0) return;
            goalBars.Children.Add(Bar("Accounts running", PXPlanner.Active, PXPlanner.ActiveGoal, PXPlanner.Active + " of " + PXPlanner.ActiveGoal));
            goalBars.Children.Add(Bar("Funded accounts", PXPlanner.Funded, PXPlanner.FundedGoal, PXPlanner.Funded + " of " + PXPlanner.FundedGoal));
            goalBars.Children.Add(Bar("Payouts received", PXPlanner.Pays, PXPlanner.PayGoal, "$" + PXPlanner.Pays.ToString("N0") + " of $" + PXPlanner.PayGoal.ToString("N0") + "   (month " + (PXPlanner.MonthGone * 100).ToString("F0") + "% gone)"));
            goalBars.Children.Add(Bar("Fees spent", PXPlanner.Fees, PXPlanner.FeeBudget, "$" + PXPlanner.Fees.ToString("N0") + " of $" + PXPlanner.FeeBudget.ToString("N0") + " budget", true));
        }

        // ---------------- Accounts
        UIElement BuildAccounts()
        {
            var g = accountGrid = NewGrid(true);
            g.FrozenColumnCount = 1;
            g.Columns.Add(KCol("On", "Enabled", "Tick to put this account in line for trades"));
            g.Columns.Add(TCol("Account (NinjaTrader name)", "Account"));
            g.Columns.Add(CCol("Firm / plan / size", "Firm", firmNames, "Pick the firm row whose rules apply (Firms tab)"));
            g.Columns.Add(TCol("Size (K)", "SizeK", "25, 50, 100, 150"));
            g.Columns.Add(CCol("Phase", "State", new[] { "Eval", "Funded" }));
            g.Columns.Add(TCol("Start balance $", "StartBalance", "Balance when this phase / payout cycle began. Update after each payout."));
            g.Columns.Add(TCol("Own profit target $", "ProfitTarget", "Eval only. Leave 0 to use the firm's profit target (Firms tab)."));
            g.Columns.Add(TCol("Payout goal $ (0 = firm rule)", "PayoutThreshold", "Funded only. 0 = use the firm's payout rules"));
            g.Columns.Add(TCol("Cycle start (yyyy-MM-dd)", "CycleStart", "Set to the day after your last payout"));
            g.Columns.Add(TCol("Payouts taken", "PayoutsTaken"));
            g.Columns.Add(TCol("Priority (1 = first)", "Priority", "Who is next in line first. 0 = after numbered accounts"));
            g.Columns.Add(TCol("Max trades / day (0 = no limit)", "MaxTradesPerDay", "The account leaves the line for today after this many trades"));
            g.Columns.Add(TCol("Initial balance $ (0 = size)", "InitialBalance", "The trailing drawdown stops here"));
            g.Columns.Add(CCol("Force stage (testing)", "ForceStage", new[] { "" }.Concat(PXRisk.Stages).ToArray(), "Leave blank. Only for testing one Risk & RR row"));
            g.LoadingRow += (s, e) =>
            {
                PXAccount a = e.Row.DataContext as PXAccount;
                if (a == null) return;
                e.Row.Foreground = Ink;
                e.Row.Background = !a.Enabled ? RowGrey : string.IsNullOrEmpty(a.Firm) ? RowRed : RowGreen;
            };
            var import = Btn("⇩  Import from NinjaTrader", (s, e) => ImportAccounts(), "Adds a row for every NinjaTrader account that isn't listed yet (rows start switched off).", Blue);
            Func<bool, RoutedEventHandler> phase = paid => (s, e) =>
            {
                PXAccount a = g.SelectedItem as PXAccount;
                if (a == null) MessageBox.Show("Select the account's row first.", "U7", MessageBoxButton.OK, MessageBoxImage.Information); else PhaseDialog(a, paid);
            };
            var passed = Btn("Eval passed\u2026", phase(false), "Select the eval's row first. Sets up the funded account and logs the activation fee.", Blue);
            var paidBtn = Btn("Payout taken\u2026", phase(true), "Select the funded account's row first. Starts the next payout cycle and logs the payout.", Blue);
            // rarely needed columns: hidden, unless one of them is in use
            var rare = g.Columns.Where(c => new[] { "ProfitTarget", "PayoutThreshold", "InitialBalance", "ForceStage" }.Contains(PathOf(c))).ToList();
            var more = new CheckBox { Content = "Show more columns", Foreground = White, Margin = new Thickness(10, 9, 4, 4), ToolTip = "Own profit target, payout goal, initial balance and test stage",
                IsChecked = accounts.Any(a => a.ProfitTarget > 0 || a.PayoutThreshold > 0 || a.InitialBalance > 0 || !string.IsNullOrEmpty(a.ForceStage)) };
            Action showRare = () => { foreach (DataGridColumn c in rare) c.Visibility = more.IsChecked == true ? Visibility.Visible : Visibility.Collapsed; };
            more.Click += (s, e) => showRare();
            showRare();
            return Editor(accounts, () => new PXAccount(), g, "Green = on and ready · Red = on but no firm picked · Grey = off. Hover a column title for what it means.", import, passed, paidBtn, more);
        }

        static string PathOf(DataGridColumn c)
        {
            var t = c as DataGridBoundColumn; var k = c as DataGridComboBoxColumn;
            var b = (t != null ? t.Binding : k != null ? k.SelectedItemBinding : null) as System.Windows.Data.Binding;
            return b == null || b.Path == null ? "" : b.Path.Path;
        }

        // "Eval passed" (paid = false) or "Payout taken" (paid = true) for one account.
        void PhaseDialog(PXAccount a, bool paid)
        {
            if (a == null) { MessageBox.Show("That account is no longer on the Accounts tab.", "U7", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            if (paid != "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase))
            { MessageBox.Show(a.Account + " is " + (paid ? "not funded yet. Use Eval passed." : "already funded. Use Payout taken."), "U7", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            if (PXEngine.I.HasOpenTrade(a.Account)) { MessageBox.Show(a.Account + " has an open trade. Close it first.", "U7", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            PXFirm f = firms.FirstOrDefault(x => x.Firm == a.Firm);
            CultureInfo inv = CultureInfo.InvariantCulture;
            var w = new Window { Title = "U7 - " + (paid ? "payout taken" : "eval passed"), Width = 470, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, ResizeMode = ResizeMode.NoResize, Background = CardBg };
            var sp = new StackPanel { Margin = new Thickness(14) };
            Action<string, FrameworkElement> field = (label, box) => { sp.Children.Add(new TextBlock { Text = label, Foreground = Ink, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 2) }); sp.Children.Add(box); };
            sp.Children.Add(new TextBlock { Text = a.Account + "   (" + a.Firm + ")", FontWeight = FontWeights.Bold, FontSize = 15, Foreground = Ink });
            var balance = new TextBox(); var money = new TextBox(); var received = new TextBox(); ComboBox name = null;
            double now = PXEngine.EquityNow(a.Account);
            if (paid)
            {
                double max = PXEngine.I.PayoutMax(a), split = f != null && f.SplitPct > 0 ? f.SplitPct / 100 : 1;
                money.TextChanged += (s, e) => { double v; if (Num(money.Text, out v)) received.Text = (v * split).ToString("0.00", inv); };
                if (max > 0) money.Text = Math.Floor(max).ToString("0", inv);
                balance.Text = now > 0 ? now.ToString("0.00", inv) : "";
                field("Payout you requested $", money);
                field("Your share $ (" + (split * 100).ToString("0") + "%), goes into the Ledger", received);
                field("Balance after the payout $. Wait until NinjaTrader shows the lower balance" + (now > 0 ? "; it shows $" + now.ToString("N2") + " now." : "."), balance);
            }
            else
            {
                // NinjaTrader accounts that are not in use yet; most firms give the funded account a new name
                var names = new List<string> { a.Account };
                try { lock (Account.All) foreach (Account x in Account.All) if (!x.Name.StartsWith("Playback") && !accounts.Any(y => y.Enabled && y.Account == x.Name) && !names.Contains(x.Name)) names.Add(x.Name); } catch { }
                name = new ComboBox { ItemsSource = names, SelectedIndex = 0 };
                Action fill = () => { string n = name.SelectedItem as string; double eq = PXEngine.EquityNow(n); balance.Text = (eq > 0 ? eq : PXRisk.InitialBalance(a)).ToString("0.00", inv); };
                name.SelectionChanged += (s, e) => fill();
                fill();
                money.Text = f != null ? f.ActivationFee.ToString("0.00", inv) : "0";
                field("Funded account in NinjaTrader. Pick the new name if the firm gave you a new account.", name);
                field("Its balance now $", balance);
                field("Activation fee you paid $ (0 = none), goes into the Ledger", money);
            }
            var msg = new TextBlock { Foreground = Red, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
            sp.Children.Add(msg);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            row.Children.Add(Btn("Cancel", (s, e) => w.Close()));
            row.Children.Add(Btn("Save", (s, e) =>
            {
                double bal, m;
                if (!Num(balance.Text, out bal) || !Num(paid ? received.Text : money.Text, out m)) { msg.Text = "Enter the amounts as numbers, e.g. 1250.00."; return; }
                if (PXEngine.I.HasOpenTrade(a.Account)) { msg.Text = "It has an open trade. Close it first."; return; }
                string to = paid ? a.Account : ((name.SelectedItem as string) ?? "").Trim();
                string err = paid ? PXPhase.Paid(ledger, a, f, m, bal) : PXPhase.Passed(accounts, ledger, a, to, bal, m);
                if (err.Length > 0) { msg.Text = err; return; }
                PXEngine.I.NewPhase(to);
                SaveAndApply();
                PXPhase.TickOff(paid ? "REQUEST PAYOUT" : "ACTIVATE FUNDED", a.Account, a.Firm);
                try { accountGrid.Items.Refresh(); } catch { }
                w.Close();
                statusText.Text = paid ? "Payout " + a.PayoutsTaken + " saved for " + a.Account + (a.Enabled ? ". The next cycle starts now." : ". That was its last payout, so the account is switched off.")
                    : to + " is set up as funded" + (to != a.Account ? ". " + a.Account + " is switched off." : ".");
                Refresh();
            }, null, Green));
            sp.Children.Add(row);
            w.Content = sp;
            w.ShowDialog();
        }

        static bool Num(string text, out double v)
        {
            return double.TryParse((text ?? "").Replace("$", "").Replace(",", "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        // Firms tab: only the rows your accounts use, plus rows you just added. All rows while no account has a firm.
        void RefreshFirmView()
        {
            if (allFirms == null) return;
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(firms) as System.Windows.Data.ListCollectionView;
            if (view == null || view.IsEditingItem || view.IsAddingNew) return;
            var used = new HashSet<string>(accounts.Where(a => !string.IsNullOrEmpty(a.Firm)).Select(a => a.Firm), StringComparer.OrdinalIgnoreCase);
            if (allFirms.IsChecked == true || used.Count == 0) view.Filter = null;
            else view.Filter = o => { PXFirm f = o as PXFirm; return f != null && (newFirms.Contains(f) || used.Contains(f.Firm ?? "")); };
        }

        // ---------------- Firms
        UIElement BuildFirms()
        {
            var g = NewGrid(true);
            g.FrozenColumnCount = 1;
            g.Columns.Add(TCol("Name (pick this on Accounts)", "Firm", "Unique name. Accounts point to this. Renaming it un-links accounts that use the old name."));
            g.Columns.Add(TCol("Company", "Company"));
            g.Columns.Add(TCol("Plan / account type", "Plan", "e.g. Flex, Pro, Select Flex, Growth, Rapid"));
            g.Columns.Add(TCol("Size K", "SizeK"));
            g.Columns.Add(CCol("Trading", "Automation", new[] { "Allowed", "Manual only", "Banned" }, "Allowed = the firm lets you run a bot too. Manual only = your clicks only (the firm bans bots). U7 trades both on your clicks. Banned = never traded."));
            g.Columns.Add(new DataGridTextColumn { Header = "All-in plan", IsReadOnly = true, Binding = new System.Windows.Data.Binding("AllIn") { Mode = System.Windows.Data.BindingMode.OneWay }, Width = new DataGridLength(230) });
            g.Columns.Add(TCol("Eval profit target $", "ProfitTarget", "Used for every eval on this plan unless the account sets its own target."));
            g.Columns.Add(TCol("Eval consistency %", "EvalConsistencyPct", "Eval: best day must be at most this % of total profit to pass (0 = no rule)."));
            g.Columns.Add(TCol("Eval min days", "EvalMinDays", "Eval: minimum trading days before it can pass (0 = no rule)."));
            g.Columns.Add(TCol("Floor locks at initial + $", "LockAbove", "The trailing floor stops rising at initial balance + this (100 at Lucid, Tradeify, MFFU, FundedNext, Apex; 0 at FTMO)."));
            g.Columns.Add(TCol("Eval floor locks at initial + $", "EvalLockAbove", "Only if the eval differs from funded (Apex: the profit target). 0 = same as the column before."));
            g.Columns.Add(KCol("Payout locks floor", "PayoutLocksFloor", "Funded: from the first payout the floor sits at the lock level."));
            g.Columns.Add(CCol("Funded drawdown type", "FundedDrawdownType", new[] { "", "EOD", "Trailing", "Static" }, "Only if funded differs from the eval (MFFU Rapid: Trailing). Blank = same."));
            g.Columns.Add(TCol("Funded size scaling", "FundedScaling", "Funded contract limit by end-of-day profit, e.g. 10;1000:20 = 10 micros, 20 from $1,000 profit. Blank = Max contracts only."));
            g.Columns.Add(TCol("Eval price $", "EvalFee", "Informational. Pre-fills the Ledger amount."));
            g.Columns.Add(TCol("Activation fee $", "ActivationFee", "Informational. Pre-fills the Ledger amount."));
            g.Columns.Add(CCol("Drawdown type", "DrawdownType", new[] { "EOD", "Trailing", "Static" }));
            g.Columns.Add(TCol("Max drawdown $", "MaxDrawdown"));
            g.Columns.Add(TCol("Daily loss limit $ (0 = none)", "DailyLossLimit"));
            g.Columns.Add(TCol("Max contracts (MNQ)", "MaxContracts"));
            g.Columns.Add(TCol("Payout cap $", "PayoutCap", "Largest payout per request (0 = no cap)."));
            g.Columns.Add(TCol("Caps by payout number", "PayoutCaps", "If the cap changes: 1500;1500;2000 = payouts 1, 2 and 3 on. Blank = the same cap every time."));
            g.Columns.Add(TCol("Payouts per account", "MaxPayouts", "The firm closes the account after this many payouts (0 = no limit)."));
            g.Columns.Add(TCol("Cycle profit min $", "MinCycleProfit", "Profit each payout cycle must make before you can request (0 = no rule)."));
            g.Columns.Add(TCol("Winning days needed", "WinDaysNeeded"));
            g.Columns.Add(TCol("Winning day min $", "WinDayMin"));
            g.Columns.Add(TCol("Consistency % (0 = none)", "ConsistencyPct"));
            g.Columns.Add(TCol("Payout min $", "PayoutMin"));
            g.Columns.Add(TCol("Max % of profit", "PayoutMaxPct"));
            g.Columns.Add(KCol("% counts all profit", "PayoutPctOfTotal", "On = the share counts all profit in the account, also what the last payout left (Lucid Flex, Tradeify Select Flex, TradeDay Fast Pass). Off = this cycle's profit only."));
            g.Columns.Add(TCol("Payout buffer above initial $", "BufferAbove", "Balance must be above initial balance + this before a payout."));
            g.Columns.Add(TCol("Your split %", "SplitPct"));
            g.Columns.Add(new DataGridTextColumn { Header = "Rules checked / notes", Binding = new System.Windows.Data.Binding("RulesVerified"), Width = new DataGridLength(600) });
            g.LoadingRow += (s, e) =>
            {
                PXFirm f = e.Row.DataContext as PXFirm;
                if (f == null) return;
                e.Row.Foreground = Ink;
                e.Row.Background = f.IsBanned ? RowRed : f.AutoAllowed ? RowGreen : RowBlue;
            };
            allFirms = new CheckBox { Content = "Show all firms", Foreground = White, Margin = new Thickness(10, 9, 4, 4), ToolTip = "Off = only the firm plans your accounts use" };
            allFirms.Click += (s, e) => { try { g.CommitEdit(DataGridEditingUnit.Row, true); } catch { } RefreshFirmView(); };
            g.IsVisibleChanged += (s, e) => { if (g.IsVisible) RefreshFirmView(); };
            return Editor(firms, () => { var x = new PXFirm(); newFirms.Add(x); return x; }, g, "Green = the firm allows bots too · Blue = your clicks only · Red = never traded. The notes column says where each row came from and when: check the firm's page before you buy.", allFirms);
        }

        // ---------------- Risk & RR
        // Risk & RR tab: only the rows of the firm plans your accounts use, the rows for any firm, and rows you just added.
        void RefreshRuleView()
        {
            if (allRules == null) return;
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(rules) as System.Windows.Data.ListCollectionView;
            if (view == null || view.IsEditingItem || view.IsAddingNew) return;
            var used = new HashSet<string>(accounts.Where(a => !string.IsNullOrEmpty(a.Firm)).Select(a => a.Firm), StringComparer.OrdinalIgnoreCase);
            if (allRules.IsChecked == true || used.Count == 0) view.Filter = null;
            else view.Filter = o => { PXRiskRule r = o as PXRiskRule; return r != null && (newRules.Contains(r) || string.IsNullOrWhiteSpace(r.Firm) || used.Contains(r.Firm.Trim())); };
            view.Refresh();
        }

        UIElement BuildRules()
        {
            var g = NewGrid(true);
            g.Columns.Add(CCol("Firm plan (blank = any)", "Firm", ruleFirms, "A row for a firm plan wins over a row for any firm."));
            g.Columns.Add(CCol("Stage", "Stage", PXRisk.Stages, "Which account situation this row is for"));
            g.Columns.Add(new DataGridTextColumn { Header = "A typical trade (after costs)", IsReadOnly = true, Binding = new System.Windows.Data.Binding("AsTrade") { Mode = System.Windows.Data.BindingMode.OneWay } });
            g.Columns.Add(CCol("Risk as", "RiskMode", new[] { "AllRoom", "Usd", "PctBuffer" }, "AllRoom = everything above the drawdown floor · Usd = fixed dollars · PctBuffer = share of the room"));
            g.Columns.Add(TCol("Risk value", "RiskValue", "Dollars with Usd, a share such as 0.2 with PctBuffer. Not used with AllRoom."));
            g.Columns.Add(TCol("One win makes $", "TargetUsd", "Target of one trade after costs. The last win is cut to what is still missing. 0 = go for all that is missing."));
            g.Columns.Add(TCol("Build up to $ profit", "UpToUsd", "Funded: build until the account's total profit is this much. 0 = until the payout goal."));
            g.Columns.Add(TCol("RR (if both $ are 0)", "Rr", "Only used when the two dollar columns are 0: target = risk x RR."));
            g.Columns.Add(TCol("Stop (pts)", "StopPts", "The stop to aim for. It gets wider when the firm allows fewer contracts."));
            g.Columns.Add(TCol("Max contracts (0 = firm max)", "MaxQty"));
            g.Columns.Add(TCol("Size (K)", "SizeK"));
            g.Columns.Add(new DataGridTextColumn { Header = "Notes", Binding = new System.Windows.Data.Binding("Notes"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            var stages = new WrapPanel { Margin = new Thickness(4) };
            string[][] info =
            {
                new[] { "EVAL", "every eval trade" }, new[] { "FUNDED_BUILD", "new funded account, until the first payout is in reach" },
                new[] { "FUNDED_WIN_DAYS", "small trades for the winning days still missing" }, new[] { "FUNDED_REBUILD", "after a payout, back up again" }
            };
            foreach (string[] x in info)
                stages.Children.Add(new Border { Background = x[0].StartsWith("EVAL") ? RowBlue : RowGreen, Margin = new Thickness(3), Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(3),
                    Child = new TextBlock { Foreground = Ink, Inlines = { new System.Windows.Documents.Run(x[0]) { FontWeight = FontWeights.Bold }, new System.Windows.Documents.Run("  " + x[1]) } } });
            var dock = new DockPanel();
            DockPanel.SetDock(stages, Dock.Top);
            dock.Children.Add(stages);
            var oexp = new Expander { Header = "Optimizer: best all-in risk and RR for each stage", Content = BuildOptimizer(), IsExpanded = true, Margin = new Thickness(4) };
            DockPanel.SetDock(oexp, Dock.Top);
            dock.Children.Add(oexp);
            var pexp = new Expander { Header = "What every account would trade now", Content = BuildPreview(), IsExpanded = false, Margin = new Thickness(4), MaxHeight = 320 };
            DockPanel.SetDock(pexp, Dock.Bottom);
            dock.Children.Add(pexp);
            allRules = new CheckBox { Content = "Show all firms", Foreground = White, Margin = new Thickness(10, 9, 4, 4), ToolTip = "Off = only the firm plans your accounts use" };
            allRules.Click += (s, e) => { try { g.CommitEdit(DataGridEditingUnit.Row, true); } catch { } RefreshRuleView(); };
            g.IsVisibleChanged += (s, e) => { if (g.IsVisible) RefreshRuleView(); };
            dock.Children.Add(Editor(rules, () => { var x = new PXRiskRule(); newRules.Add(x); return x; }, g, "Dollars are after costs. Press Save & apply to see the typical trade of a row you changed.", allRules));
            return dock;
        }

        // ---------------- Risk preview
        UIElement BuildPreview()
        {
            var dock = new DockPanel();
            var top = new WrapPanel();
            top.Children.Add(Btn("⟳  Refresh preview", (s, e) => RefreshPreview(), "Uses the saved rules. Press Save & apply first if you changed something.", Blue));
            previewInfo = Label("What every account would trade if you clicked now. Nothing is placed.", 12, false, Soft);
            top.Children.Add(previewInfo);
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);
            previewGrid = NewGrid(false);
            previewGrid.Columns.Add(TCol("Account", "Account"));
            previewGrid.Columns.Add(TCol("Firm", "Firm"));
            previewGrid.Columns.Add(TCol("Phase", "State"));
            previewGrid.Columns.Add(TCol("Stage", "Stage"));
            previewGrid.Columns.Add(TCol("Why", "Why"));
            previewGrid.Columns.Add(TCol("Equity $", "Equity"));
            previewGrid.Columns.Add(TCol("Room to floor $", "Buffer"));
            previewGrid.Columns.Add(TCol("Contracts", "Qty"));
            previewGrid.Columns.Add(TCol("Stop pts", "StopPts"));
            previewGrid.Columns.Add(TCol("Target pts", "TgtPts"));
            previewGrid.Columns.Add(TCol("RR", "Rr"));
            previewGrid.Columns.Add(TCol("Risk $", "RiskUsd"));
            previewGrid.Columns.Add(TCol("If it wins $", "WinUsd"));
            previewGrid.Columns.Add(TCol("If it loses $", "LossUsd"));
            previewGrid.Columns.Add(new DataGridTextColumn { Header = "Notes", Binding = new System.Windows.Data.Binding("Note"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            previewGrid.LoadingRow += (s, e) =>
            {
                PXPreview p = e.Row.DataContext as PXPreview;
                if (p == null) return;
                e.Row.Foreground = Ink;
                e.Row.Background = p.Qty <= 0 ? RowRed : (p.Stage ?? "").Contains("LOW") ? RowYellow : RowGreen;
            };
            dock.Children.Add(previewGrid);
            return dock;
        }

        void RefreshPreview()
        {
            try { previewGrid.ItemsSource = PXEngine.I.Preview(); previewInfo.Text = "Updated " + DateTime.Now.ToString("HH:mm:ss") + ". Red = no trade (see Notes)."; }
            catch (Exception ex) { previewInfo.Text = "Preview failed: " + ex.Message; }
        }

        // ---------------- Ledger
        UIElement BuildLedger()
        {
            var dock = new DockPanel();

            var sums = new WrapPanel { Margin = new Thickness(2) };
            ledgerMonth = new TextBlock { FontSize = 15, FontWeight = FontWeights.Bold, Margin = new Thickness(8, 6, 20, 4) };
            ledgerAll = new TextBlock { FontSize = 13, Foreground = Soft, Margin = new Thickness(8, 8, 8, 4) };
            sums.Children.Add(ledgerMonth); sums.Children.Add(ledgerAll);
            DockPanel.SetDock(sums, Dock.Top);
            dock.Children.Add(sums);
            foreach (UIElement x in new[] { BuildExport(), BuildConfirm() }) { DockPanel.SetDock(x, Dock.Top); dock.Children.Add(x); }

            // entry form
            var form = new WrapPanel { Margin = new Thickness(4) };
            var date = new DatePicker { SelectedDate = DateTime.Today, Width = 120, Margin = new Thickness(4), ToolTip = "Date" };
            var type = new ComboBox { ItemsSource = PXLedger.Types, SelectedIndex = 0, Width = 150, Margin = new Thickness(4), ToolTip = "What kind of money" };
            var firm = new ComboBox { ItemsSource = firmNames, IsEditable = true, Width = 170, Margin = new Thickness(4), ToolTip = "Firm (pick or type)" };
            var acct = new ComboBox { ItemsSource = accountNames, IsEditable = true, Width = 170, Margin = new Thickness(4), ToolTip = "Account (optional)" };
            var amount = new TextBox();
            var note = new TextBox();
            var msg = new TextBlock { Margin = new Thickness(8, 9, 4, 4) };
            form.Children.Add(date);
            form.Children.Add(type);
            form.Children.Add(WithHint(firm, "Firm"));
            form.Children.Add(WithHint(acct, "Account (optional)"));
            form.Children.Add(Hinted(amount, "Amount $  e.g. 99.00", 140));
            form.Children.Add(Hinted(note, "Note (optional)  e.g. reset after breach", 260));
            acct.SelectionChanged += (s, e) =>
            {
                string n = acct.SelectedItem as string;
                PXAccount a = accounts.FirstOrDefault(x => x.Account == n);
                if (a != null && string.IsNullOrEmpty(firm.Text)) firm.Text = a.Firm;
            };
            // eval / activation fee: fill in the firm's price if the amount box is still empty
            Action prefill = () =>
            {
                if (!string.IsNullOrWhiteSpace(amount.Text)) return;
                string fn = firm.SelectedItem as string ?? firm.Text;
                PXFirm fr = firms.FirstOrDefault(x => x.Firm == fn);
                if (fr == null) return;
                string ty = type.SelectedItem as string ?? "";
                double v = ty == "Eval fee" ? fr.EvalFee : ty == "Activation fee" ? fr.ActivationFee : 0;
                if (v > 0) amount.Text = v.ToString("0.00", CultureInfo.InvariantCulture);
            };
            firm.SelectionChanged += (s, e) => prefill();
            type.SelectionChanged += (s, e) => prefill();
            form.Children.Add(Btn("+  Add to ledger", (s, e) =>
            {
                double v;
                string txt = (amount.Text ?? "").Replace("$", "").Replace(",", "").Trim();
                if (!double.TryParse(txt, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v <= 0)
                { msg.Text = "Enter an amount above 0."; msg.Foreground = Red; amount.BorderBrush = Red; return; }
                amount.ClearValue(Control.BorderBrushProperty);
                PXAccount a = accounts.FirstOrDefault(x => x.Account == acct.Text);
                var row = new PXLedger
                {
                    Date = (date.SelectedDate ?? DateTime.Today).ToString("yyyy-MM-dd"), Type = type.SelectedItem as string ?? "Other cost",
                    Firm = (firm.Text ?? "").Trim(), Account = (acct.Text ?? "").Trim(), SizeK = a != null ? a.SizeK : 0, Amount = Math.Round(v, 2), Note = (note.Text ?? "").Trim()
                };
                ledger.Insert(0, row);
                SaveAndApply();
                amount.Text = ""; note.Text = "";
                msg.Text = "Added: " + row.Type + " $" + row.Amount.ToString("N2") + (row.Firm.Length > 0 ? " at " + row.Firm : "");
                msg.Foreground = Green;
                RefreshLedger();
            }, "Adds the entry and saves it.", Green));
            form.Children.Add(msg);
            var formBox = new Expander { Header = "Add an entry by hand", Content = form, IsExpanded = false, Margin = new Thickness(4) };
            DockPanel.SetDock(formBox, Dock.Top);
            dock.Children.Add(formBox);

            // per firm
            firmStatGrid = NewGrid(false);
            firmStatGrid.MaxHeight = 220;
            firmStatGrid.Columns.Add(TCol("Firm", "Firm"));
            firmStatGrid.Columns.Add(TCol("Fees $", "Fees"));
            firmStatGrid.Columns.Add(TCol("Payouts $", "Payouts"));
            firmStatGrid.Columns.Add(TCol("Net $", "Net"));
            firmStatGrid.Columns.Add(TCol("Trades", "Trades"));
            firmStatGrid.Columns.Add(TCol("Win rate", "WinRate"));
            firmStatGrid.LoadingRow += (s, e) =>
            {
                PXFirmStat f = e.Row.DataContext as PXFirmStat;
                if (f == null) return;
                e.Row.Foreground = Ink;
                e.Row.Background = f.Net > 0 ? RowGreen : f.Net < 0 ? RowRed : RowGrey;
            };
            var firmBox = new Expander { Header = "By firm (all time)", Content = firmStatGrid, IsExpanded = false, Margin = new Thickness(4) };
            DockPanel.SetDock(firmBox, Dock.Bottom);
            dock.Children.Add(firmBox);
            foreach (var x in new[] { new Expander { Header = "Monthly costs (data, platform, monthly evals)", Content = BuildMonthly() }, new Expander { Header = "Your prices per plan", Content = BuildPrices() } })
            { x.Margin = new Thickness(4); DockPanel.SetDock(x, Dock.Bottom); dock.Children.Add(x); }

            // entries
            ledgerGrid = NewGrid(true);
            ledgerGrid.Columns.Add(TCol("Date", "Date"));
            ledgerGrid.Columns.Add(CCol("Type", "Type", PXLedger.Types));
            ledgerGrid.Columns.Add(CCol("Firm", "Firm", firmNames));
            ledgerGrid.Columns.Add(TCol("Account", "Account"));
            ledgerGrid.Columns.Add(TCol("Size (K)", "SizeK"));
            ledgerGrid.Columns.Add(new DataGridTextColumn { Header = "Amount $", Binding = new System.Windows.Data.Binding("Amount") { StringFormat = "N2" } });
            ledgerGrid.Columns.Add(new DataGridTextColumn { Header = "Note", Binding = new System.Windows.Data.Binding("Note"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            ledgerGrid.Columns.Add(TCol("Entered by", "Source", "Blank = typed by you. U7 = suggested by U7 and confirmed by you.", true));
            ledgerGrid.LoadingRow += (s, e) =>
            {
                PXLedger l = e.Row.DataContext as PXLedger;
                if (l == null) return;
                e.Row.Foreground = Ink;
                e.Row.Background = l.IsPayout || l.IsRefund ? RowGreen : RowOrange;
            };
            dock.Children.Add(Editor(ledger, () => new PXLedger(), ledgerGrid, "Green = money in (payouts, refunds) · Orange = money out (fees). Edit a cell to correct it, then Save & apply."));
            return dock;
        }

        // ---------------- Trade history
        TabItem historyTab;
        DataGrid pastGrid;
        ComboBox pastSpan, pastWho;
        WrapPanel pastCards;
        readonly ObservableCollection<PXPast> past = new ObservableCollection<PXPast>();
        readonly ObservableCollection<string> pastNames = new ObservableCollection<string>(PXPast.Groups);
        System.Windows.Data.ListCollectionView pastView;
        int pastSeen = -1;
        DateTime pastDay;

        UIElement BuildHistory()
        {
            var dock = new DockPanel();
            var top = new WrapPanel { Margin = new Thickness(4, 4, 4, 0) };
            pastSpan = new ComboBox { ItemsSource = PXPast.Spans, SelectedIndex = 0, Width = 120, Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "By the day the trade closed" };
            pastWho = new ComboBox { ItemsSource = pastNames, SelectedIndex = 0, MinWidth = 170, Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center, ToolTip = "Everything, only real or only sim accounts, or one account" };
            pastCards = new WrapPanel();
            top.Children.Add(pastSpan); top.Children.Add(pastWho); top.Children.Add(pastCards);
            DockPanel.SetDock(top, Dock.Top); dock.Children.Add(top);

            pastGrid = NewGrid(false);
            Action<string, string, string, string> col = (head, path, format, tip) => pastGrid.Columns.Add(new DataGridTextColumn { Header = Head(head, tip ?? head), IsReadOnly = true,
                Binding = new System.Windows.Data.Binding(path) { Mode = System.Windows.Data.BindingMode.OneWay, StringFormat = format }, FontWeight = path == "Pnl" ? FontWeights.Bold : FontWeights.Normal });
            col("Closed", "When", "ddd MMM d yyyy  HH:mm", "When the trade closed, on this PC's clock");
            col("Account", "Account", null, null); col("Firm plan", "Firm", null, null); col("Stage", "Stage", null, "Risk stage of the trade (Risk & RR tab)");
            col("Side", "Side", null, null); col("Contracts", "Qty", null, null);
            col("Entry", "Entry", "0.00", "Average fill price"); col("Exit", "Exit", "0.00", "Average exit price, worked out from the result. Empty when the commission of the trade is not known.");
            col("Stop (points)", "StopPts", "0.##", null); col("Target (points)", "TgtPts", "0.##", null);
            col("Ended by", "Ended", null, "Worked out from the result. Closed early = the Close button, the daily close time, KILL or by hand.");
            col("Risk $", "Risk", "N0", "Planned loss at the stop"); col("Commission $", "Fees", "N2", "Empty = not known");
            col("Result $", "Pnl", "N2", "After commission"); col("Result in R", "R", "0.00", "Result divided by the planned risk"); col("Opened by", "From", null, null);
            pastView = new System.Windows.Data.ListCollectionView(past);
            pastView.Filter = o => ((PXPast)o).Fits(pastSpan.SelectedIndex, pastWho.SelectedItem as string, DateTime.Today);
            pastGrid.ItemsSource = pastView;
            pastGrid.LoadingRow += (s, e) => { PXPast x = e.Row.DataContext as PXPast; if (x == null) return; e.Row.Foreground = Ink; e.Row.Background = x.Pnl > 0 ? RowGreen : x.Pnl < 0 ? RowRed : RowGrey; };
            dock.Children.Add(pastGrid);
            pastSpan.SelectionChanged += (s, e) => FilterHistory(); pastWho.SelectionChanged += (s, e) => FilterHistory();
            dock.IsVisibleChanged += (s, e) => { if (dock.IsVisible) RefreshHistory(true); };
            return dock;
        }

        // Filled again only after a new trade, so sorting, selection and scrolling stay.
        void RefreshHistory(bool now)
        {
            if (pastGrid == null || (!now && !historyTab.IsSelected)) return;
            int n; lock (PXStore.Gate) n = PXStore.Trades.Count;
            if (n == pastSeen && pastDay == DateTime.Today) return;
            List<PXPast> all = PXPast.All();
            if (n > pastSeen && pastSeen > 0) { for (int i = all.Count - pastSeen - 1; i >= 0; i--) past.Insert(0, all[i]); }
            else { past.Clear(); foreach (PXPast x in all) past.Add(x); }
            foreach (string a in all.Select(x => x.Account).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x))
                if (a.Length > 0 && !pastNames.Contains(a, StringComparer.OrdinalIgnoreCase)) pastNames.Add(a);
            pastSeen = all.Count; pastDay = DateTime.Today;
            FilterHistory();
        }

        void FilterHistory()
        {
            if (pastView == null) return;
            pastView.Refresh();
            List<PXPast> l = pastView.Cast<PXPast>().ToList(), won = l.Where(x => x.Pnl > 0).ToList(), lost = l.Where(x => x.Pnl < 0).ToList();
            double sum = l.Sum(x => x.Pnl);
            pastCards.Children.Clear();
            pastCards.Children.Add(Card("Trades", l.Count.ToString(), Blue, "Closed trades in this list"));
            pastCards.Children.Add(Card("Won", l.Count == 0 ? "-" : won.Count + "  (" + (100.0 * won.Count / l.Count).ToString("F0") + "%)", Blue, "Trades with a profit after commission"));
            pastCards.Children.Add(Card("Result", Money(sum), sum >= 0 ? Green : Red, "All results in this list together, after commission"));
            pastCards.Children.Add(Card("Average win", won.Count == 0 ? "-" : Money(won.Average(x => x.Pnl)), Green, "After commission"));
            pastCards.Children.Add(Card("Average loss", lost.Count == 0 ? "-" : Money(lost.Average(x => x.Pnl)), Red, "After commission"));
        }

        // ---------------- Ledger: entries waiting for your tick
        class SuggestRow { public Border Box; public PXSuggest S; }
        readonly Dictionary<string, SuggestRow> suggestRows = new Dictionary<string, SuggestRow>();
        StackPanel confirmList;
        TextBlock confirmHead, confirmMsg;
        TabItem ledgerTab, resultsTab;
        int confirmSeen = -1;

        UIElement BuildConfirm()
        {
            var sp = new StackPanel { Margin = new Thickness(4) };
            confirmHead = new TextBlock { FontSize = 14, FontWeight = FontWeights.Bold, Margin = new Thickness(6, 2, 6, 2) };
            confirmMsg = new TextBlock { Foreground = LiteGreen, Margin = new Thickness(6, 0, 6, 2), Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap };
            confirmList = new StackPanel();
            sp.Children.Add(confirmHead); sp.Children.Add(confirmMsg);
            sp.Children.Add(new ScrollViewer { Content = confirmList, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            return sp;
        }

        // Rows stay while they are open, so an amount you are typing is never lost to a refresh.
        void RefreshConfirm()
        {
            if (confirmList == null || confirmSeen == PXBooks.Version) return;
            confirmSeen = PXBooks.Version;
            List<PXSuggest> open; lock (PXStore.Gate) open = PXBooks.Open.ToList();
            foreach (string id in suggestRows.Keys.ToList())
                if (!open.Contains(suggestRows[id].S)) { confirmList.Children.Remove(suggestRows[id].Box); suggestRows.Remove(id); }
            foreach (PXSuggest s in open)
                if (!suggestRows.ContainsKey(s.Id)) { var r = new SuggestRow { S = s, Box = MakeSuggest(s) }; suggestRows[s.Id] = r; confirmList.Children.Add(r.Box); }
            confirmHead.Text = open.Count > 0 ? "To confirm (" + open.Count + "): not counted until you press \u2713" : "To confirm: nothing now. New accounts, payouts and monthly costs show up here by themselves.";
            confirmHead.Foreground = open.Count > 0 ? LiteOrange : Soft;
            ledgerTab.Header = open.Count > 0 ? "  Ledger (" + open.Count + ")  " : "  Ledger  ";
        }

        void RemakeSuggest(PXSuggest s)
        {
            SuggestRow r;
            if (!suggestRows.TryGetValue(s.Id, out r)) return;
            int at = confirmList.Children.IndexOf(r.Box); confirmList.Children.Remove(r.Box);
            r.Box = MakeSuggest(s); confirmList.Children.Insert(Math.Max(0, at), r.Box);
        }

        Border MakeSuggest(PXSuggest s)
        {
            bool account = s.Kind == "Eval" || s.Kind == "Funded";
            var line = new WrapPanel(); var err = new TextBlock { Foreground = Red, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            Action<string> say = t => { err.Text = t; err.Visibility = Visibility.Visible; };
            Func<string, bool, TextBlock> text = (t, bold) => new TextBlock { Text = t, Foreground = Ink, FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 4, 6, 4) };
            line.Children.Add(text(s.Date, false));
            line.Children.Add(text(account ? s.Account : s.Kind == "Payout" ? "Payout from " + s.Account + "  (" + s.Firm + ")" : s.Type + (string.IsNullOrEmpty(s.Firm) ? "" : "  (" + s.Firm + ")"), true));
            if (account)
            {
                const string isNew = "New eval"; const string from = "Funded, from ";
                var kinds = new List<string> { isNew };
                foreach (string w in PXBooks.Waiting(s.Id)) kinds.Add(from + w);
                if (s.Kind == "Funded" && !kinds.Contains(from + s.FromEval)) kinds.Add(from + s.FromEval);
                if (kinds.Count > 1)
                {
                    var what = new ComboBox { ItemsSource = kinds, SelectedItem = s.Kind == "Funded" ? from + s.FromEval : isNew, Margin = new Thickness(4), MinWidth = 150, ToolTip = "A new eval you bought, or the funded account of an eval that passed" };
                    what.SelectionChanged += (o, e) => { string v = what.SelectedItem as string; if (v == null) return; PXBooks.Change(s, null, v == isNew ? "" : v.Substring(from.Length)); Dispatcher.BeginInvoke(new Action(() => RemakeSuggest(s))); };
                    line.Children.Add(what);
                }
                else line.Children.Add(text(isNew, false));
                if (s.Kind == "Eval")
                {
                    var plan = new ComboBox { ItemsSource = firmNames.ToList(), SelectedItem = s.Firm, Margin = new Thickness(4), MinWidth = 190, ToolTip = "Firm plan" };
                    plan.SelectionChanged += (o, e) => { string v = plan.SelectedItem as string; if (v == null) return; PXBooks.Change(s, v, ""); Dispatcher.BeginInvoke(new Action(() => RemakeSuggest(s))); };
                    line.Children.Add(plan);
                }
                else line.Children.Add(text(s.Firm, false));
            }
            line.Children.Add(text(s.Kind == "Payout" ? "Your share $" : s.Kind == "Funded" ? "Activation fee $" : "You paid $", false));
            var amount = new TextBox { Text = s.Amount > 0 || s.Kind == "Funded" ? s.Amount.ToString("0.00", CultureInfo.InvariantCulture) : "", Width = 90, Margin = new Thickness(4), Padding = new Thickness(4, 2, 4, 2), ToolTip = "Correct it if it was different" };
            line.Children.Add(amount);
            var keep = new CheckBox { Content = "my price from now on", Foreground = Ink, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4), ToolTip = "U7 suggests this amount for this plan the next time, too", Visibility = account ? Visibility.Visible : Visibility.Collapsed };
            double start = s.Amount;
            amount.TextChanged += (o, e) => { double v; if (account && Num(amount.Text, out v) && Math.Abs(v - start) > 0.004) keep.IsChecked = true; };
            line.Children.Add(keep);

            var ok = Btn("\u2713", (o, e) =>
            {
                double v;
                if (!Num(amount.Text, out v)) { say("Enter the amount as a number, e.g. 73.80."); return; }
                bool phase = s.Kind == "Funded" || s.Kind == "Payout";
                if (phase && (PXEngine.I.HasOpenTrade(s.Account) || (s.Kind == "Funded" && PXEngine.I.HasOpenTrade(s.FromEval)))) { say("It has an open trade. Close it first."); return; }
                string bad = PXBooks.Confirm(accounts, ledger, s, v, keep.IsChecked == true);
                if (bad.Length > 0) { say(bad); return; }
                if (phase) PXEngine.I.NewPhase(s.Account);
                SaveAndApply();
                if (phase) PXPhase.TickOff(s.Kind == "Payout" ? "REQUEST PAYOUT" : "ACTIVATE FUNDED", s.Kind == "Payout" ? s.Account : s.FromEval, s.Firm);
                try { accountGrid.Items.Refresh(); ledgerGrid.Items.Refresh(); } catch { }
                confirmMsg.Text = "Added: " + s.Type + " $" + v.ToString("N2") + (string.IsNullOrEmpty(s.Account) ? "" : " for " + s.Account) + "." +
                    (s.Kind == "Eval" ? " On the Accounts tab, tick On to trade it." : s.Kind == "Funded" ? " It is set up as funded and switched on." : s.Kind == "Payout" ? " Its next payout cycle starts now." : "");
                confirmMsg.Visibility = Visibility.Visible;
                Refresh();
            }, "Puts it into the ledger", Green);
            var no = Btn("\u2715", (o, e) => { PXBooks.Dismiss(s); RefreshConfirm(); }, "Not mine, or not to be counted: removes the suggestion. You can still add an entry by hand.");
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            buttons.Children.Add(ok); buttons.Children.Add(no);
            var left = new StackPanel(); left.Children.Add(line);
            if (s.Kind != "Monthly" || !string.IsNullOrEmpty(s.Why)) left.Children.Add(new TextBlock { Text = s.Why, Foreground = Grey, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 0, 4, 4) });
            left.Children.Add(err);
            var dock = new DockPanel(); DockPanel.SetDock(buttons, Dock.Right); dock.Children.Add(buttons); dock.Children.Add(left);
            return new Border { Child = dock, Background = s.Kind == "Payout" ? RowGreen : RowYellow, CornerRadius = new CornerRadius(4), Padding = new Thickness(6, 2, 4, 2), Margin = new Thickness(4, 2, 4, 2) };
        }

        // ---------------- Ledger: export
        UIElement BuildExport()
        {
            var bar = new WrapPanel { Margin = new Thickness(4, 0, 4, 0) }; string file = "";
            string[] spans = { "This month", "Last month", "This year", "Everything", "From ... to ..." };
            var span = new ComboBox { ItemsSource = spans, SelectedIndex = 0, Width = 130, Margin = new Thickness(4) };
            var from = new DatePicker { SelectedDate = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1), Width = 120, Margin = new Thickness(4), Visibility = Visibility.Collapsed, ToolTip = "First day" };
            var to = new DatePicker { SelectedDate = DateTime.Today, Width = 120, Margin = new Thickness(4), Visibility = Visibility.Collapsed, ToolTip = "Last day" };
            span.SelectionChanged += (s, e) => from.Visibility = to.Visibility = span.SelectedIndex == 4 ? Visibility.Visible : Visibility.Collapsed;
            var msg = new TextBlock { Margin = new Thickness(8, 9, 4, 4) };
            var show = Btn("Open it", (s, e) => { try { System.Diagnostics.Process.Start(file); } catch (Exception ex) { msg.Text = "Windows could not open it: " + ex.Message; msg.Foreground = LiteRed; } });
            show.Visibility = Visibility.Collapsed;
            bar.Children.Add(new TextBlock { Text = "Export", Foreground = White, Margin = new Thickness(6, 9, 2, 4) });
            bar.Children.Add(span); bar.Children.Add(from); bar.Children.Add(to);
            bar.Children.Add(Btn("\u21E9  Save as Excel file", (s, e) =>
            {
                DateTime t = DateTime.Today, m = new DateTime(t.Year, t.Month, 1), a = m, b = m.AddMonths(1).AddDays(-1); int k = span.SelectedIndex;
                if (k == 1) { a = m.AddMonths(-1); b = m.AddDays(-1); }
                if (k == 2) { a = new DateTime(t.Year, 1, 1); b = new DateTime(t.Year, 12, 31); }
                if (k == 3) { a = DateTime.MinValue; b = DateTime.MaxValue; }
                if (k == 4) { a = from.SelectedDate ?? m; b = to.SelectedDate ?? t; if (b < a) { msg.Text = "The last day is before the first."; msg.Foreground = LiteRed; return; } }
                string span2 = k < 2 ? a.ToString("yyyy-MM") : k == 2 ? a.ToString("yyyy") : k == 3 ? "all until " + t.ToString("yyyy-MM-dd") : a.ToString("yyyy-MM-dd") + " to " + b.ToString("yyyy-MM-dd");
                var d = new Microsoft.Win32.SaveFileDialog { FileName = "U7 ledger " + span2 + ".xlsx", Filter = "Excel file (*.xlsx)|*.xlsx", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
                if (d.ShowDialog(this) != true) return;
                show.Visibility = Visibility.Collapsed;
                try
                {
                    if (dirty) SaveAndApply();
                    int n = PXBooks.Export(d.FileName, a, b); file = d.FileName; show.Visibility = Visibility.Visible;
                    DateTime x; int odd, wait; lock (PXStore.Gate) { odd = PXStore.Ledger.Count(l => !DateTime.TryParse(l.Date, out x)); wait = PXBooks.Open.Count; }
                    msg.Text = "Saved with " + n + " entries." + (wait > 0 ? " The " + wait + " still to confirm are not in it." : "") + (odd > 0 ? " " + odd + " entries have no readable date and are left out." : "");
                    msg.Foreground = odd > 0 ? LiteOrange : LiteGreen;
                }
                catch (Exception ex) { msg.Text = "Not saved: " + ex.Message + " If the file is open in Excel, close it first."; msg.Foreground = LiteRed; }
            }, "One file with three sheets: entries, by month, by account. Opens in Excel and Google Sheets.", Blue));
            bar.Children.Add(show); bar.Children.Add(msg);
            return bar;
        }

        // ---------------- Ledger: your prices, monthly costs
        TextBlock priceList;
        UIElement BuildPrices()
        {
            var sp = new StackPanel(); var form = new WrapPanel();
            var plan = new ComboBox { ItemsSource = firmNames, Width = 200, Margin = new Thickness(4) };
            var eval = new TextBox(); var act = new TextBox(); var msg = new TextBlock { Margin = new Thickness(8, 9, 4, 4) };
            plan.SelectionChanged += (s, e) =>
            {
                PXFirm f = firms.FirstOrDefault(x => x.Firm == plan.SelectedItem as string);
                if (f != null) { eval.Text = f.EvalFee.ToString("0.00", CultureInfo.InvariantCulture); act.Text = f.ActivationFee.ToString("0.00", CultureInfo.InvariantCulture); msg.Text = ""; }
            };
            form.Children.Add(WithHint(plan, "Firm plan"));
            form.Children.Add(Hinted(eval, "Eval $, after discount", 150)); form.Children.Add(Hinted(act, "Activation $", 110));
            form.Children.Add(Btn("Save my price", (s, e) =>
            {
                PXFirm f = firms.FirstOrDefault(x => x.Firm == plan.SelectedItem as string); double a, b;
                if (f == null) { msg.Text = "Pick a firm plan."; msg.Foreground = LiteRed; return; }
                if (!Num(eval.Text, out a) || !Num(act.Text, out b) || a < 0 || b < 0) { msg.Text = "Enter both prices as numbers (0 = none)."; msg.Foreground = LiteRed; return; }
                f.EvalFee = a; f.ActivationFee = b; f.PriceMine = true; SaveAndApply(); ShowPrices();
                msg.Text = "Saved. U7 uses it until you change it."; msg.Foreground = LiteGreen;
            }, "What you really pay for this plan", Green));
            form.Children.Add(msg); sp.Children.Add(form);
            priceList = new TextBlock { Foreground = Soft, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 8, 6) };
            sp.Children.Add(priceList); ShowPrices();
            return sp;
        }
        void ShowPrices()
        {
            var mine = firms.Where(f => f.PriceMine).OrderBy(f => f.Firm).Select(f => f.Firm + " $" + f.EvalFee.ToString("N2") + (f.ActivationFee > 0 ? " + $" + f.ActivationFee.ToString("N2") + " activation" : "")).ToArray();
            priceList.Text = mine.Length == 0 ? "None saved yet: U7 suggests the prices of the Firms tab." : "Yours: " + string.Join("   \u00B7   ", mine);
        }

        UIElement BuildMonthly()
        {
            var g = NewGrid(true); g.MaxHeight = 150;
            g.Columns.Add(KCol("On", "On"));
            g.Columns.Add(TCol("What", "Name", "e.g. NinjaTrader, market data"));
            g.Columns.Add(CCol("Type", "Type", PXLedger.Types.Where(t => t != "Payout" && t != "Refund").ToArray()));
            g.Columns.Add(CCol("Firm (blank = none)", "Firm", ruleFirms));
            g.Columns.Add(TCol("Amount $", "Amount"));
            g.Columns.Add(TCol("Day of the month", "Day", "31 = the last day"));
            g.Columns.Add(TCol("Up to month", "LastMonth", "The newest month U7 has suggested. A new row starts at its next day.", true));
            return Editor(monthly, () => new PXMonthly(), g, "On that day the cost shows up under To confirm.");
        }

        // ---------------- Results: real against plan, bankroll levels, one line per account
        TextBlock bankText;
        DataGrid realGrid, stepGrid, lineGrid;
        string realSig = "", lineSig = "";

        UIElement BuildResults()
        {
            var sp = new StackPanel { Margin = new Thickness(4) };
            sp.Children.Add(Label("Real results against the plan", 15, true, White));
            realGrid = NewGrid(false);
            realGrid.Columns.Add(TCol("Firm plan", "Plan"));
            realGrid.Columns.Add(TCol("Evals bought", "Bought"));
            realGrid.Columns.Add(TCol("Finished", "Ended", "Evals that passed or failed. Running ones do not count yet."));
            realGrid.Columns.Add(TCol("Pass rate: you", "PassYou", "In brackets: the range your true pass rate is in, 90% sure"));
            realGrid.Columns.Add(TCol("Plan", "PassPlan"));
            realGrid.Columns.Add(TCol("Careful plan", "PassCareful"));
            realGrid.Columns.Add(TCol("Back per $1 of fees: you", "BackYou", "All payouts divided by all eval, activation and reset fees so far"));
            realGrid.Columns.Add(TCol("Plan", "BackPlan"));
            realGrid.Columns.Add(TCol("Careful plan", "BackCareful"));
            realGrid.Columns.Add(new DataGridTextColumn { Header = "What it says (pass rate)", Binding = new System.Windows.Data.Binding("Says"), Width = new DataGridLength(1, DataGridLengthUnitType.Star), MinWidth = 220 });
            realGrid.LoadingRow += (s, e) =>
            {
                PXRealRow r = e.Row.DataContext as PXRealRow; if (r == null) return;
                e.Row.Foreground = Ink; e.Row.Background = r.Says.StartsWith("Below the careful") ? RowRed : r.Says.StartsWith("Below") ? RowOrange : r.Says.StartsWith("Fits") || r.Says.StartsWith("Better") ? RowGreen : RowGrey;
            };
            sp.Children.Add(realGrid);
            sp.Children.Add(Label("Plan = simulated with your prices and Risk & RR rows, entries as good as a coin flip. Careful plan = entries win 2 trades in 100 less often and 1 payout in 5 is refused. " +
                "Money back starts low, because payouts come weeks after the fees. Sim accounts are left out.", 12, false, Soft));

            sp.Children.Add(Label("Bankroll needed for each level", 15, true, White));
            var form = new WrapPanel(); var start = new TextBox { Text = PXStore.D("BankrollStart", 5000).ToString("0.##", CultureInfo.InvariantCulture) };
            form.Children.Add(new TextBlock { Text = "Money set aside at the start $", Foreground = White, Margin = new Thickness(6, 9, 2, 4) });
            form.Children.Add(Hinted(start, "e.g. 5000", 90));
            bankText = new TextBlock { FontSize = 14, FontWeight = FontWeights.Bold, Foreground = White, Margin = new Thickness(12, 8, 4, 4) };
            form.Children.Add(Btn("Save", (s, e) =>
            {
                double v;
                if (!Num(start.Text, out v)) { start.BorderBrush = Red; return; }
                start.ClearValue(Control.BorderBrushProperty);
                SetSetting("BankrollStart", v.ToString("0.##", CultureInfo.InvariantCulture)); RefreshResults(true);
            }, "Change it when you add money or take some out. U7 adds payouts and takes off fees by itself.", Green));
            form.Children.Add(bankText); sp.Children.Add(form);
            stepGrid = NewGrid(true);
            stepGrid.Columns.Add(TCol("Level", "Level"));
            stepGrid.Columns.Add(new DataGridTextColumn { Header = Head("Bankroll needed $ (yours to change)", "Type your own amount, then Save & apply"), Binding = new System.Windows.Data.Binding("Needed") { StringFormat = "N0" }, FontWeight = FontWeights.Bold });
            stepGrid.Columns.Add(new DataGridTextColumn { Header = Head("Suggested for 5% ruin $", "From the simulation of 2026-12-29, careful case"), Binding = new System.Windows.Data.Binding("Ruin5") { StringFormat = "N0" }, IsReadOnly = true });
            stepGrid.Columns.Add(new DataGridTextColumn { Header = Head("Suggested for 1% ruin $", "From the simulation of 2026-12-29, careful case"), Binding = new System.Windows.Data.Binding("Ruin1") { StringFormat = "N0" }, IsReadOnly = true });
            stepGrid.Columns.Add(new DataGridTextColumn { Header = "Now", Binding = new System.Windows.Data.Binding("Now") { Mode = System.Windows.Data.BindingMode.OneWay }, IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            stepGrid.LoadingRow += (s, e) => { PXStep x = e.Row.DataContext as PXStep; if (x == null) return; e.Row.Foreground = Ink; e.Row.Background = x.Now.StartsWith("$") || x.Now.Length == 0 ? RowGrey : RowGreen; };
            Func<bool, RoutedEventHandler> back = five => (s, e) =>
            {
                try { stepGrid.CommitEdit(DataGridEditingUnit.Row, true); } catch { }
                foreach (PXStep x in steps) { double v = five ? x.Ruin5 : x.Ruin1; if (v > 0) x.Needed = v; }
                SaveAndApply();
            };
            sp.Children.Add(Editor(steps, () => new PXStep(), stepGrid, "", Btn("Use the 5% amounts", back(true)), Btn("Use the 1% amounts", back(false))));

            sp.Children.Add(Label("One line per eval", 15, true, White));
            var top = new WrapPanel();
            Func<bool, RoutedEventHandler> mark = failed => (s, e) => { PXLine l = lineGrid.SelectedItem as PXLine; if (l != null && l.Account != "(no account)") { PXBooks.Mark(l, failed); RefreshResults(true); } };
            top.Children.Add(Btn("Mark as failed", mark(true), "If the firm closed it and U7 did not see it. Select the line first."));
            top.Children.Add(Btn("Mark as running", mark(false), "If U7 counts it as failed by mistake. Select the line first."));
            sp.Children.Add(top);
            lineGrid = NewGrid(false); lineGrid.MaxHeight = 420; lineGrid.SelectionMode = DataGridSelectionMode.Single;
            lineGrid.Columns.Add(TCol("Account", "Account")); lineGrid.Columns.Add(TCol("Funded account", "Funded", "If the firm gave it a new name")); lineGrid.Columns.Add(TCol("Firm plan", "Firm"));
            lineGrid.Columns.Add(TCol("Bought", "Bought")); lineGrid.Columns.Add(TCol("Result", "Result")); lineGrid.Columns.Add(TCol("Closed", "Closed"));
            foreach (string[] c in new[] { new[] { "Cost $", "Fees" }, new[] { "Payouts $", "Payouts" }, new[] { "Profit $", "Net" } })
                lineGrid.Columns.Add(new DataGridTextColumn { Header = c[0], Binding = new System.Windows.Data.Binding(c[1]) { StringFormat = "N2", Mode = System.Windows.Data.BindingMode.OneWay } });
            lineGrid.LoadingRow += (s, e) => { PXLine l = e.Row.DataContext as PXLine; if (l == null) return; e.Row.Foreground = Ink; e.Row.Background = l.Net > 0 ? RowGreen : l.Closed.Length > 0 ? RowRed : RowGrey; };
            sp.Children.Add(lineGrid);
            var sv = new ScrollViewer { Content = sp, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            // the tables inside would swallow the mouse wheel
            sv.PreviewMouseWheel += (s, e) => { if (lineGrid.IsMouseOver) return; sv.ScrollToVerticalOffset(sv.VerticalOffset - e.Delta); e.Handled = true; };
            sv.IsVisibleChanged += (s, e) => { if (sv.IsVisible) RefreshResults(true); };
            return sv;
        }

        // Tables are only filled again when something in them changed, so your selection stays.
        void RefreshResults(bool now)
        {
            if (realGrid == null || (!now && !resultsTab.IsSelected)) return;
            PXReal.Simulate();
            List<PXRealRow> real = PXReal.Rows();
            string sig = string.Join("\n", real.Select(r => r.Plan + r.Bought + r.Ended + r.PassPlan + r.PassCareful + r.BackYou + r.BackPlan + r.BackCareful + r.Says).ToArray());
            if (sig != realSig) { realSig = sig; realGrid.ItemsSource = real; }
            List<PXLine> lines = PXBooks.Lines(DateTime.MinValue, DateTime.MaxValue);
            sig = string.Join("\n", lines.Select(l => l.Account + l.Funded + l.Firm + l.Result + l.Closed + l.Fees + "/" + l.Payouts).ToArray());
            if (sig != lineSig) { lineSig = sig; lineGrid.ItemsSource = lines; }
            string bank = "Bankroll now: $" + PXBooks.Bankroll().ToString("N0") + "  (start + payouts - all costs in the ledger)";
            if (now || bank != bankText.Text)
            {
                bankText.Text = bank;
                var v = stepGrid.Items as System.ComponentModel.IEditableCollectionView;
                if (v == null || (!v.IsEditingItem && !v.IsAddingNew)) stepGrid.Items.Refresh();
            }
        }

        static FrameworkElement WithHint(ComboBox cb, string hint)
        {
            var grid = new Grid { Margin = new Thickness(0) };
            var h = new TextBlock { Text = hint, Opacity = 0.45, IsHitTestVisible = false, Margin = new Thickness(10, 4, 4, 4), VerticalAlignment = VerticalAlignment.Center };
            Action upd = () => h.Visibility = string.IsNullOrEmpty(cb.Text) ? Visibility.Visible : Visibility.Collapsed;
            cb.SelectionChanged += (s, e) => cb.Dispatcher.BeginInvoke(upd);
            cb.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler((s, e) => upd()));
            grid.Children.Add(cb); grid.Children.Add(h);
            return grid;
        }

        void RefreshLedger()
        {
            try
            {
                DateTime m0 = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
                double fm = 0, pm = 0, fa = 0, pa = 0;
                foreach (PXLedger l in ledger)
                {
                    DateTime d; bool thisMonth = DateTime.TryParse(l.Date, out d) && d >= m0;
                    fa += l.FeeAmount; pa += l.PayoutAmount;
                    if (thisMonth) { fm += l.FeeAmount; pm += l.PayoutAmount; }
                }
                double nm = pm - fm;
                ledgerMonth.Text = DateTime.Now.ToString("MMMM") + ":   fees $" + fm.ToString("N0") + "    payouts $" + pm.ToString("N0") + "    net " + (nm >= 0 ? "+$" : "-$") + Math.Abs(nm).ToString("N0");
                ledgerMonth.Foreground = nm >= 0 ? LiteGreen : LiteRed;
                ledgerAll.Text = "All time:  fees $" + fa.ToString("N0") + " · payouts $" + pa.ToString("N0") + " · net " + (pa - fa >= 0 ? "+$" : "-$") + Math.Abs(pa - fa).ToString("N0") +
                    (fa > 0 ? " · return " + (pa / fa).ToString("F2") + "x per $1 of fees" : "");
                firmStatGrid.ItemsSource = PXStats.PerFirm().Where(f => f.Fees != 0 || f.Payouts != 0 || f.Trades > 0).ToList();
            }
            catch { }
        }

        // ---------------- Settings (with the reset buttons)
        UIElement BuildSettings()
        {
            var g = NewGrid(true);
            g.Columns.Add(TCol("Setting", "Key", null, true));
            g.Columns.Add(new DataGridTextColumn { Header = "Value", Binding = new System.Windows.Data.Binding("Value"), MinWidth = 120, FontWeight = FontWeights.Bold });
            var info = new DataGridTextColumn { Header = "What it does", Binding = new System.Windows.Data.Binding("Info"), IsReadOnly = true, Width = new DataGridLength(1, DataGridLengthUnitType.Star) };
            var wrap = new Style(typeof(TextBlock));
            wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap));
            wrap.Setters.Add(new Setter(TextBlock.ForegroundProperty, Grey));
            info.ElementStyle = wrap;
            g.Columns.Add(info);
            g.RowHeight = double.NaN;
            var view = settingsView = new System.Windows.Data.ListCollectionView(settings);
            view.Filter = o => { string gr = ((PXSetting)o).Group; return !gr.StartsWith("9"); };
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("Group"));
            string xaml = "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<TextBlock FontWeight='Bold' FontSize='13' Margin='4,10,4,2' Text='{Binding Name}'/></DataTemplate>";
            g.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(xaml) });

            var main = new DockPanel();
            var top = new WrapPanel();
            top.Children.Add(Btn("✔  Save & apply", (s, e) => SaveAndApply(), "Saves the settings and gives them to the running engine.", Green));
            top.Children.Add(Btn("Open data folder", (s, e) => { try { System.Diagnostics.Process.Start(PXStore.Dir); } catch { } }, "Logs, CSV files and state are here."));
            top.Children.Add(Label("Change a Value, then Save & apply. Instrument changes need Stop then Start.", 12, false, Soft));
            DockPanel.SetDock(top, Dock.Top);
            main.Children.Add(top);

            // danger zone (bottom)
            var danger = new StackPanel { Margin = new Thickness(10) };
            danger.Children.Add(new TextBlock { Text = "Danger zone", FontWeight = FontWeights.Bold, FontSize = 14, Foreground = Red });
            danger.Children.Add(new TextBlock { Text = "A backup copy of everything is made first. The engine must be stopped.", Foreground = Soft, Margin = new Thickness(0, 2, 0, 6) });
            var dz = new WrapPanel();
            dz.Children.Add(Btn("Reset history…", (s, e) => ConfirmReset(false), "Clears trades, ledger, To-Do, logs and account state. Keeps accounts, firms, risk rules, goals and settings.", Orange));
            dz.Children.Add(Btn("Reset EVERYTHING…", (s, e) => ConfirmReset(true), "Clears all data, including your accounts, firms, rules, goals and settings.", Red));
            danger.Children.Add(dz);
            var dangerBox = new Border { Child = danger, BorderBrush = Red, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(4), Margin = new Thickness(6) };
            DockPanel.SetDock(dangerBox, Dock.Bottom);
            main.Children.Add(dangerBox);

            g.ItemsSource = view;
            main.Children.Add(g);
            return main;
        }

        void ConfirmReset(bool everything)
        {
            if (PXEngine.I.Running) { MessageBox.Show("Stop the engine first (Dashboard > Stop).", "U7 - reset", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            string what = everything
                ? "EVERYTHING will be cleared:\n  • accounts, firms, risk rules, goals, settings\n  • trades, ledger, To-Do, logs, drawdown state"
                : "HISTORY will be cleared:\n  • trades, ledger, To-Do, logs, drawdown peaks and day state\n\nKept: accounts, firms, risk rules, goals, settings.";
            if (MessageBox.Show(what + "\n\nA backup folder is made first. Continue?", "U7 - reset (step 1 of 2)", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;

            string word = everything ? "RESET EVERYTHING" : "RESET";
            var w = new Window { Title = "U7 - reset (step 2 of 2)", Width = 460, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, Owner = this, ResizeMode = ResizeMode.NoResize };
            var sp = new StackPanel { Margin = new Thickness(14) };
            sp.Children.Add(new TextBlock { Text = "Type  " + word + "  to confirm.", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) });
            var box = new TextBox { Margin = new Thickness(0, 0, 0, 10) };
            sp.Children.Add(box);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var ok = new Button { Content = "Reset now", IsEnabled = false, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(4), Background = Red, Foreground = System.Windows.Media.Brushes.White };
            var cancel = new Button { Content = "Cancel", IsCancel = true, IsDefault = true, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(4) };
            box.TextChanged += (s, e) => ok.IsEnabled = box.Text == word;
            bool go = false;
            ok.Click += (s, e) => { go = true; w.Close(); };
            cancel.Click += (s, e) => w.Close();
            row.Children.Add(cancel); row.Children.Add(ok);
            sp.Children.Add(row);
            w.Content = sp;
            w.ShowDialog();
            if (!go) { statusText.Text = "Reset cancelled. Nothing was changed."; return; }
            try
            {
                string backup = PXStore.ResetData(everything);
                MessageBox.Show("Done. Your old data is in:\n" + backup + "\n\nThe U7 window will reopen.", "U7 - reset", MessageBoxButton.OK, MessageBoxImage.Information);
                var nw = new PXWindow();
                nw.Show();
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Reset failed, nothing was deleted: " + ex.Message + "\n(Close any open U7 files, e.g. a CSV open in Excel, and try again.)", "U7 - reset", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // =====================================================================
        // actions
        // =====================================================================

        // Never Clear() these lists: a combo box whose list empties writes a blank back into every row
        // (that wiped the Firm of every account on Save & apply in v9).
        void RefreshNames()
        {
            var want = firms.Select(f => f.Firm).Where(n => !string.IsNullOrEmpty(n)).Distinct().OrderBy(n => n).ToList();
            foreach (string n in want) if (!firmNames.Contains(n)) firmNames.Add(n);
            foreach (string n in firmNames.ToList())
                if (!want.Contains(n) && !accounts.Any(a => a.Firm == n)) firmNames.Remove(n);
            foreach (string n in firmNames) if (!ruleFirms.Contains(n)) ruleFirms.Add(n);
            foreach (string n in ruleFirms.ToList()) if (n.Length > 0 && !firmNames.Contains(n) && !rules.Any(x => x.Firm == n)) ruleFirms.Remove(n);
            var acc = accounts.Select(a => a.Account).Where(n => !string.IsNullOrEmpty(n)).ToList();
            foreach (string n in acc) if (!accountNames.Contains(n)) accountNames.Add(n);
            foreach (string n in accountNames.ToList()) if (!acc.Contains(n)) accountNames.Remove(n);
        }

        void ImportAccounts()
        {
            try
            {
                var list = new List<Account>();
                lock (Account.All) { foreach (Account a in Account.All) list.Add(a); }
                int[] sizes = { 25, 50, 100, 150, 300 };
                int added = 0;
                foreach (Account a in list)
                {
                    if (a.Name.StartsWith("Playback")) continue;   // Sim101 is imported too (it is a normal sim account)
                    if (accounts.Any(x => x.Account == a.Name)) continue;
                    double eq = a.Get(AccountItem.NetLiquidation, Currency.UsDollar);
                    int size = 50;
                    if (eq > 0) size = sizes.OrderBy(z => Math.Abs(z - eq / 1000.0)).First();
                    string firm = "";
                    foreach (PXFirm f in firms)
                    {
                        string[] tok = f.Firm.Split(' ');
                        if (tok.Length < 2) continue;
                        int fs; if (!int.TryParse(tok[tok.Length - 1].Replace("K", ""), out fs) || fs != size) continue;
                        if (a.Name.ToUpperInvariant().Contains(tok[0].ToUpperInvariant())) { firm = f.Firm; break; }
                    }
                    accounts.Add(new PXAccount { Account = a.Name, Firm = firm, SizeK = size, State = "Eval",
                        StartBalance = size * 1000, ProfitTarget = 0, Enabled = false });
                    added++;
                }
                RefreshNames();
                statusText.Text = "Imported " + added + " account(s). Pick the Firm, check Phase and Start balance, tick On, then Save & apply.";
            }
            catch (Exception ex) { statusText.Text = "Import failed: " + ex.Message; }
        }

        void SaveAndApply()
        {
            // finish any cell still being edited, so the last change is not lost
            foreach (DataGrid g in editGrids) { try { g.CommitEdit(DataGridEditingUnit.Cell, true); g.CommitEdit(DataGridEditingUnit.Row, true); } catch { } }
            lock (PXStore.Gate)
            {
                PXStore.Accounts = accounts.ToList();
                PXStore.Firms = firms.ToList();
                PXStore.Rules = rules.ToList();
                PXStore.Goals = goals.ToList();
                PXStore.Settings = settings.Where(x => !string.IsNullOrWhiteSpace(x.Key)).ToList();
                PXStore.Ledger = ledger.ToList();
                PXBooks.Monthly = monthly.ToList();
                PXBooks.Steps = steps.ToList();
            }
            PXStore.SaveAll();
            RefreshNames();
            PXEngine.I.Reload();
            RefreshNext();
            dirty = false;
            saveState.Text = "✓  Saved " + DateTime.Now.ToString("HH:mm:ss") + (PXEngine.I.Running ? " and applied to the running engine" : "");
            saveState.Foreground = Green;
            RefreshLedger();
            RefreshConfirm();
            RefreshResults(true);
            RefreshSettingsView();
            RefreshFirmView();
            RefreshRuleView();
        }

        void Refresh()
        {
            try
            {
                PXEngine e = PXEngine.I;
                int level;
                List<string> h = e.Health(out level);
                healthPanel.Children.Clear();
                foreach (string line in h)
                {
                    bool err = line.StartsWith("ERROR"), warn = line.StartsWith("WARN");
                    var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 1, 0, 1) };
                    row.Children.Add(new TextBlock { Text = err ? "✖" : warn ? "▲" : "✔", Width = 22, FontWeight = FontWeights.Bold, Foreground = err ? LiteRed : warn ? LiteOrange : LiteGreen });
                    row.Children.Add(new TextBlock { Text = line.Substring(Math.Min(7, line.Length)), Foreground = err ? LiteRed : warn ? LiteOrange : White, TextWrapping = TextWrapping.Wrap });
                    healthPanel.Children.Add(row);
                }
                int bad = h.Count(x => x.StartsWith("ERROR")), warned = h.Count(x => x.StartsWith("WARN"));
                healthExp.Header = "Health checks: " + (bad + warned == 0 ? "all fine" : (bad > 0 ? bad + " problem(s)" : "") + (bad > 0 && warned > 0 ? ", " : "") + (warned > 0 ? warned + " warning(s)" : ""));
                healthExp.Foreground = bad > 0 ? LiteRed : warned > 0 ? LiteOrange : LiteGreen;
                if (level != healthLevel) { if (level == 2 && e.Running) healthExp.IsExpanded = true; healthLevel = level; }   // opens by itself when a problem appears
                RefreshNext();
                int n; double z;
                PXStats.Decay(out n, out z);
                healthPanel.Children.Add(new TextBlock { Foreground = White, Margin = new Thickness(22, 2, 0, 0), Text = PXStats.ManualLine() });
                healthPanel.Children.Add(new TextBlock { Foreground = White, Margin = new Thickness(22, 2, 0, 0),
                    Text = "Edge check: " + (n < 30 ? "needs 30+ trades (have " + n + ")" : "live vs expected z = " + z.ToString("F2") + " (alarm below -" + PXStore.D("DecayZ", 2.5) + ")") });

                string head, sub;
                if (!e.Running) { head = "STOPPED"; sub = "BUY and SELL are off. Press Start."; }
                else if (e.Paused) { head = "PAUSED"; sub = e.PauseReason + ". Open trades keep their stop and target."; }
                else if (level == 2) { head = "PROBLEM"; sub = "See the red lines under Health checks."; }
                else if (level == 1) { string rp = e.RuleProblem(); head = rp.Length > 0 ? "ON - BUT NO SIGNALS" : "READY - with warnings"; sub = rp.Length > 0 ? rp : "See the orange lines under Health checks."; }
                else { head = PXEngine.AlertRule == "Off" ? "READY - waiting for your click" : "READY - watching for a signal"; sub = "All checks fine."; }
                bool closed = e.Running && !e.Paused && level < 2 && shown != null && shown.Block.Length > 0;
                if (closed) { head = "ON - no trade possible right now"; sub = shown.Block; }
                PXAlert al = e.Alert;
                if (al != null && !closed && level < 2) { head = al.Side + " SIGNAL - press " + al.Side; sub = "Rule: " + al.Rule + ", " + al.Note + "."; }
                bannerText.Text = head;
                bannerSub.Text = sub + "     " + DateTime.Now.ToString("HH:mm:ss");
                banner.Background = !e.Running ? Grey : e.Paused || level == 2 ? Red : level == 1 || closed ? Orange : Green;
                Caption = "U7 - " + head;
                dashTab.Header = "  " + (!e.Running ? "○" : level == 2 || e.Paused ? "✖" : level == 1 ? "▲" : "●") + " Dashboard  ";

                var snap = e.Snapshot();
                foreach (PXDash d in snap)
                {
                    int at = shown == null ? -1 : shown.Line.IndexOf(d.Account);
                    d.IsNext = at == 0; d.Line = at == 0 ? "\u25B6 NEXT" : at > 0 ? (at + 1).ToString() : "";
                }
                SyncSignalBar();
                var selected = dashGrid.SelectedItem as PXDash;
                dashGrid.ItemsSource = snap;
                if (selected != null) dashGrid.SelectedItem = snap.FirstOrDefault(x => x.Account == selected.Account);

                cards.Children.Clear();
                List<PXAccount> rows; lock (PXStore.Gate) { rows = PXStore.Accounts.ToList(); }
                int on = rows.Count(a => a.Enabled), ev = rows.Count(a => a.Enabled && !"Funded".Equals(a.State)), fu = rows.Count(a => a.Enabled && "Funded".Equals(a.State));
                int inTrade = snap.Count(x => x.Status == "IN TRADE"), halted = snap.Count(x => (x.Status ?? "").StartsWith("HALTED") && !(x.Status ?? "").Contains("disabled"));
                double day = snap.Sum(x => x.DayPnl);
                int high; lock (PXStore.Gate) { high = PXStore.Todos.Count(t => !t.Done && t.Priority == 1); }
                cards.Children.Add(Card("Accounts on", on.ToString(), Blue, "Enabled rows on the Accounts tab"));
                cards.Children.Add(Card("Evals", ev.ToString(), Blue, "Enabled accounts in the Eval phase"));
                cards.Children.Add(Card("Funded", fu.ToString(), Green, "Enabled accounts in the Funded phase"));
                cards.Children.Add(Card("In a trade", inTrade.ToString(), Blue, "Accounts with an open position now"));
                cards.Children.Add(Card("Halted", halted.ToString(), halted > 0 ? Red : Grey, "Breached, passed, payout-ready or killed: see the To-Do"));
                cards.Children.Add(Card("Today", (day >= 0 ? "+$" : "-$") + Math.Abs(day).ToString("N0"), day >= 0 ? Green : Red, "Sum of every account's profit or loss today"));
                cards.Children.Add(Card("Trades today", e.EntriesToday.ToString(), Blue, "Entries sent since Start. Last: " + e.LastSignal));
                cards.Children.Add(Card("HIGH to-dos", high.ToString(), high > 0 ? Red : Green, "Things that need you, on the To-Do tab"));

                if (todoSeen != PXStore.TodoVersion) { todoSeen = PXStore.TodoVersion; RefreshTodo(); }
                RefreshGoals();
                RefreshLedger();
            }
            catch { }
            try { RefreshHistory(false); } catch { }
            try { PXBooks.Tick(); RefreshConfirm(); RefreshResults(false); }
            catch (Exception ex) { if (bookError != ex.Message) { bookError = ex.Message; PXStore.Log("ledger", "ERROR " + ex); } }
        }
        string bookError = "";

        public void Restore(XDocument document, XElement element) { }
        public void Save(XDocument document, XElement element) { }
        public WorkspaceOptions WorkspaceOptions { get; set; }
    }
    #endregion
}
