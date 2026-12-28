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
// v20 (screen): a trade taken back after a restart shows its real stop, target and risk; an account that used up its trades says "done for today".
// v19 (late accounts): an account NinjaTrader had not loaded yet at Start is connected by itself as soon as it shows up, with its open trade.
// v18 (firm rules): every firm row rechecked on the firms' own sites on 2026-12-25; saved rows get the new values except where you edited them.
// v17 (screen): list of open trades with live profit and a Close button, the account that is next stands out in the table,
// "Eval passed" and "Payout taken" fill in the rows and the ledger, signal bar and small view on the Dashboard.
// v16 (signal alerts): U7 reads the signal itself from the 1-minute bars (setting SignalRule) and tells you to press: sound,
// lit button, pop-up on top of your other windows, countdown. It still sends nothing until you click. The rule in use is a
// PLACEHOLDER without an edge; the real rule goes into PXEngine.RuleSignal.
// v15 (button-press trading): U7 creates no signals of its own unless you switch that on. You press BUY or SELL on the
// Dashboard; U7 picks the next account in line and places one trade with the size, stop and target of its stage.
//   * one click = one trade on one account, never the same signal on several accounts
//   * the "Next up" panel shows account, size, stop, target and dollar risk before the click; Skip moves on
//   * firms whose rules ban bots are "Manual only": clicks work, automatic signals never reach them
//   * risk and RR depend on the account's STAGE; the optimizer (Risk & RR tab) simulates a firm's own rules and
//     suggests risk and RR for every stage, saved as rows for that firm plan
//   * optional: Strategy = FairValue lets U7 trade its own NY open signals on firms marked Allowed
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
        public double PayoutMaxPct { get; set; }     // max request as % of cycle profit (0 = 100)
        public double BufferAbove { get; set; }      // balance must exceed INITIAL balance by this before a payout (0 = none)
        public double SplitPct { get; set; }         // trader share, informational
        public string PayoutCaps { get; set; }       // cap per payout number, last one repeats: "1500;1500;2000" (blank = PayoutCap every time)
        public int MaxPayouts { get; set; }          // the firm closes the account after this many payouts (0 = no limit)
        public double MinCycleProfit { get; set; }   // profit a payout cycle must make before a request (0 = no rule)
        public double EvalLockAbove { get; set; }    // eval floor stops at InitialBalance + this when it differs from funded (0 = same as LockAbove)
        public string Automation { get; set; }       // Allowed | Manual only (your clicks only, no automatic signals) | Banned (never traded)
        public string RulesVerified { get; set; }    // date you last checked the firm's rules
        public double EvalConsistencyPct { get; set; } // eval: best day must be <= this % of total eval profit (0 = no rule)
        public int EvalMinDays { get; set; }         // eval: minimum trading days before it can pass (0 = no rule)
        public double LockAbove { get; set; }        // trailing floor stops at InitialBalance + this (100 at Lucid/Tradeify/MFFU/FundedNext, 0 at FTMO)
        public bool PayoutLocksFloor { get; set; }   // funded: after the first payout the floor sits at the lock level
        public string FundedDrawdownType { get; set; } // funded drawdown type when it differs from the eval's (blank = same)
        public string FundedScaling { get; set; }    // funded contract limit by end-of-day profit: "10;1000:20" = 10 micros, 20 from $1,000 profit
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
        public int StartOffsetMin { get; set; }      // minutes after open before this account may enter
        public int MaxTradesPerDay { get; set; }      // total per trading day (18:00 ET to 18:00 ET), 0 = no limit
        public string CycleStart { get; set; }       // yyyy-MM-dd: trades from this day count toward the current payout cycle (set it after each payout)
        public int PayoutsTaken { get; set; }        // informational
        public bool Enabled { get; set; }
        public string Sessions { get; set; }          // which sessions this account trades, e.g. NY;PM;6PM;8PM or ALL
        public int MaxTradesPerSession { get; set; }  // per session budget (still capped by MaxTradesPerDay)
        public int Priority { get; set; }             // 1 gets the first signal, then 2, ... ; 0 = after numbered accounts
        public double InitialBalance { get; set; }    // account size at purchase; the trailing drawdown locks here (0 = SizeK x 1000)
        public string ForceStage { get; set; }        // testing only: force a risk stage (blank = automatic)
        public PXAccount() { State = "Eval"; SizeK = 50; MaxTradesPerDay = 1; Sessions = "NY"; MaxTradesPerSession = 1; }
    }

    // One row per account STAGE and size. The engine picks the row for the account's current stage
    // (a row for its firm plan first, else a row for any firm; nearest SizeK) and uses it for risk, stop, RR and size. See PXRisk.Stage for how the stage is chosen.
    public class PXRiskRule
    {
        public string Stage { get; set; }            // EVAL_START | EVAL_NEAR_TARGET | EVAL_LOW_BUFFER | FUNDED_BUILDING | FUNDED_NEAR_PAYOUT | FUNDED_AFTER_PAYOUT1 | FUNDED_AFTER_PAYOUT2 | FUNDED_LOW_BUFFER
        public string Firm { get; set; }             // firm row this applies to (blank = any firm). The optimizer writes these.
        public int SizeK { get; set; }
        public string RiskMode { get; set; }         // PctBuffer = share of (equity - drawdown floor) | Usd = fixed dollars
        public double RiskValue { get; set; }        // 0.20 = 20% of buffer, or dollars when RiskMode = Usd
        public double StopPts { get; set; }          // stop distance in points
        public double Rr { get; set; }               // target = stop x Rr
        public int MaxQty { get; set; }              // 0 = firm limit only
        public bool SizeToFinish { get; set; }       // shrink size so one win just reaches the eval target / payout goal
        public string Notes { get; set; }
        public PXRiskRule() { Stage = "EVAL_START"; SizeK = 50; RiskMode = "PctBuffer"; RiskValue = 0.15; StopPts = 25; Rr = 1.5; Notes = ""; Firm = ""; }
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

    public class PXSession
    {
        public string Name { get; set; }
        public bool Enabled { get; set; }
        public int FairBarTime { get; set; }         // HHmmss ET; the bar that closes at this time is the fair price
        public int EndTime { get; set; }             // HHmmss ET; no new entries at/after, session trades flattened
        public int ReversionMinutes { get; set; }
        public PXSession() { Enabled = true; ReversionMinutes = 35; }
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
        public PXLedger() { Date = DateTime.Now.ToString("yyyy-MM-dd"); Type = "Eval fee"; Note = ""; Account = ""; }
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
        public bool IsTest { get { return Rule == "Placeholder"; } }   // no edge: its trades stay out of the statistics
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
        public static List<PXSession> Sessions = new List<PXSession>();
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
            new[] { "Strategy", "Manual" },            // Manual = you press BUY / SELL | FairValue = U7 also trades its own NY open signals
            new[] { "SignalRule", "Placeholder" },     // Placeholder | FairValue | Off: the rule U7 watches for you; you still press the button
            new[] { "SignalHours", "09:30-15:30" },    // New York time in which the Placeholder rule may signal
            new[] { "SignalValidSec", "120" },         // a signal not clicked within this many seconds counts as missed
            new[] { "SignalSound", "true" },
            new[] { "SignalPopup", "true" },
            new[] { "FlattenTime", "155500" },         // open trades are closed at this New York time (HHmmss)
            new[] { "ManualClickGapSec", "2" },        // a second click within this many seconds is ignored (double-click guard)
            new[] { "EvalNearTargetPct", "0.75" },     // eval profit >= 75% of target -> stage EVAL_NEAR_TARGET
            new[] { "FundedNearPayoutPct", "0.75" },   // funded profit >= 75% of payout goal -> stage FUNDED_NEAR_PAYOUT
            new[] { "LowBufferPct", "0.35" },          // buffer < 35% of max drawdown -> *_LOW_BUFFER stage
            new[] { "MaxRiskPctOfBuffer", "0.5" },     // hard cap: never risk more than this share of the buffer on one trade
            new[] { "RaiseToWinDayMin", "true" },      // funded: raise size so a win counts as a winning day, if it stays under the hard cap
            new[] { "MinOneContract", "true" },        // if the rule's risk is below 1 contract but 1 contract fits under the hard cap, trade 1 (stops low-buffer accounts stalling forever)
            new[] { "HeartbeatMinutes", "3" },         // status turns red if no new bar for this long while the market is open
            // CME equity futures holiday closures and early closes, New York time "start>end" (Globex, from CME's holiday calendar
            // via third-party summaries, Dec 2026). Add next year's when CME publishes them.
            new[] { "MarketClosures", PXCal.DefaultClosures },
            new[] { "MinBodyAtr", "1.0" },
            new[] { "BosLookback", "10" },             // v8: 10 tested better than 5 on 2025-2026 MNQ data
            new[] { "MinExtensionPoints", "15" },
            new[] { "SignalCooldownBars", "2" },       // ignore new signals for this many bars after one is taken
            new[] { "OneReversionPerSession", "true" }, // only one reversion per session across all accounts (JJ rule)
            new[] { "MaxTotalContracts", "0" },        // 0 = off; cap on total open contracts across accounts
            new[] { "HedgeGuard", "Firm" },            // v13.1: Firm = no opposite sides at one company (+ HedgeCrossFirm); All = none across any accounts; Off
            new[] { "HedgeCrossFirm", "Lucid;FTMO" },       // v13.1: companies whose rules also ban hedging against accounts at other firms (; separated)
            new[] { "EvalConsistencyGuard", "true" },  // evals: stop new entries for the day when today's profit nears the consistency limit
            new[] { "EvalDayCapPct", "0.9" },          // ... at this share of (consistency % x target)
            new[] { "DailyLossGuardPct", "0.8" },      // stop an account at this share of the firm's daily loss limit
            new[] { "ExpectedWinRate", "auto" },       // auto = from each trade's RR and ExpectedEdgeR; or a fixed win rate such as 0.31
            new[] { "ExpectedEdgeR", "0.10" },         // auto mode: expected average result per trade in R (backtest of NY stop 40 / RR 2.5: about +0.11R)
            new[] { "DecayWindow", "100" },
            new[] { "DecayZ", "2.5" },                 // pause when live edge is this many standard errors below expected
            new[] { "AutoPause", "true" },
            new[] { "CircuitBreakerLoss", "0" },       // 0 = off; pause if ledger net over the window is below -this
            new[] { "CircuitBreakerDays", "30" },
            new[] { "OptEvalDays", "20" },             // optimizer: trading days an eval may take
            new[] { "OptFundedDays", "60" }            // optimizer: trading days a funded account is followed
        };

        // Settings that v15 no longer has.
        static readonly string[] Obsolete = { "PracticeEveryMin", "PracticeStart", "PracticeEnd", "PracticeFlatten", "UseStrategyStop", "TradeMode",
            "MaxEntriesPerBar", "AllowTestOnNonSim", "MaxUnrecoveredPerFirm" };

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
            PXSetting st = Settings.FirstOrDefault(x => x.Key == "Strategy");
            if (st != null) st.Value = "Manual";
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

        static void UpdateFirmsV18()
        {
            Dictionary<string, PXFirm> now = DefaultFirms().ToDictionary(x => x.Firm);
            for (int i = 0; i < V18Old.GetLength(0); i++)
            {
                PropertyInfo p = typeof(PXFirm).GetProperty(V18Old[i, 1]);
                foreach (string part in V18Old[i, 2].Split(';'))
                {
                    int eq = part.IndexOf('=');
                    string name = V18Old[i, 0] + " " + part.Substring(0, eq);
                    foreach (PXFirm ex in Firms)
                        if (ex.Firm == name && Convert.ToString(p.GetValue(ex, null), CultureInfo.InvariantCulture) == part.Substring(eq + 1))
                            p.SetValue(ex, p.GetValue(now[name], null), null);
                }
            }
            foreach (PXFirm ex in Firms)
            {
                PXFirm d;
                if (now.TryGetValue(ex.Firm ?? "", out d) && V18OldNotes.Contains(NoteHash(ex.RulesVerified))) ex.RulesVerified = d.RulesVerified;
            }
            PXSetting hedge = Settings.FirstOrDefault(x => x.Key == "HedgeCrossFirm");
            if (hedge != null && (hedge.Value ?? "").Trim() == "Lucid") hedge.Value = "Lucid;FTMO";   // FTMO's ban counts other firms too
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
                Sessions = PXCsv.Load<PXSession>("Sessions.csv");
                Settings = PXCsv.Load<PXSetting>("Settings.csv");
                Ledger = PXCsv.Load<PXLedger>("Ledger.csv");
                foreach (PXLedger l in Ledger) { if (l.Type == "Fee") l.Type = "Other cost"; if (l.Note == null) l.Note = ""; if (l.Account == null) l.Account = ""; }
                Trades = PXCsv.Load<PXTrade>("Trades.csv");
                Todos = PXCsv.Load<PXTodo>("Todo.csv");
                if (Sessions.Count == 0) Sessions = DefaultSessions();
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
                    AddTodo("SETUP: Apex, Take Profit Trader and Tradeify are Manual only: your clicks trade there, automatic signals never do. Ask Apex and Take Profit Trader in writing whether an order button that attaches the stop and target is fine");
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
            string lf = fs + "LucidFlex, 40% eval consistency; payout 5 winning days, 50% of profit; moves to a live account after 5 payouts; price and daily loss limit are the DLL-on version, both third-party";
            string lp = fs + "LucidPro, DLL-on version; no eval consistency; payout after clearing buffer; price third-party; 25K daily loss limit: Lucid's pages say both none and $600, U7 uses $600";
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
                F("Lucid", "Flex", 25, ok, 1250, 1000, 600, 20, 1000, 5, 100, 0, 500, 50, 0, 90, 54.20, lf),
                F("Lucid", "Flex", 50, ok, 3000, 2000, 1200, 40, 2000, 5, 150, 0, 500, 50, 0, 90, 89.90, lf),
                F("Lucid", "Flex", 100, ok, 6000, 3000, 1800, 60, 2500, 5, 200, 0, 500, 50, 0, 90, 155.02, lf),
                F("Lucid", "Flex", 150, ok, 9000, 4500, 2700, 100, 3000, 5, 250, 0, 500, 50, 0, 90, 232.88, lf),
                F("Lucid", "Pro", 25, ok, 1250, 1000, 600, 20, 1000, 0, 0, 40, 500, 0, 1100, 90, 82.20, lp),
                F("Lucid", "Pro", 50, ok, 3000, 2000, 1200, 40, 2000, 0, 0, 40, 500, 0, 2100, 90, 127.00, lp),
                F("Lucid", "Pro", 100, ok, 6000, 3000, 1800, 60, 2500, 0, 0, 40, 500, 0, 3100, 90, 196.11, lp),
                F("Lucid", "Pro", 150, ok, 9000, 4500, 2700, 100, 3000, 0, 0, 40, 500, 0, 4600, 90, 263.17, lp),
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
                case "Lucid Flex": c = 40; break;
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

        // NY = public (9:30 open, trades stop after 11:00, reversion within first 35 min).
        // PM / 6PM / 8PM: JJ trades these sessions but exact end times are not public: ASSUMED, edit on Sessions tab.
        static List<PXSession> DefaultSessions()
        {
            return new List<PXSession>
            {
                new PXSession { Name = "NY",  FairBarTime = 93000,  EndTime = 110000, ReversionMinutes = 35 },
                new PXSession { Name = "PM",  FairBarTime = 140000, EndTime = 150000, ReversionMinutes = 35 },
                new PXSession { Name = "6PM", FairBarTime = 180000, EndTime = 190000, ReversionMinutes = 35 },
                new PXSession { Name = "8PM", FairBarTime = 200000, EndTime = 210000, ReversionMinutes = 35 }
            };
        }

        public static void SaveAll()
        {
            lock (Gate)
            {
                PXCsv.Save("Firms.csv", Firms);
                PXCsv.Save("Accounts.csv", Accounts);
                PXCsv.Save("RiskRules.csv", Rules);
                PXCsv.Save("Goals.csv", Goals);
                PXCsv.Save("Sessions.csv", Sessions);
                PXCsv.Save("Settings.csv", Settings);
                PXCsv.Save("Ledger.csv", Ledger);
                PXCsv.Save("Todo.csv", Todos);
            }
        }

        // Group and one-line description for every setting (shown on the Settings tab).
        static readonly Dictionary<string, string[]> Meta = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            { "Instrument", new[] { "1 Market", "Contract to trade, e.g. MNQ 03-27. Change it at each roll (the status light warns you)." } },
            { "Strategy", new[] { "2 Trading", "Manual = U7 never trades by itself, you press BUY or SELL. FairValue = U7 also trades its own NY open signals on firms marked Allowed (press Stop, then Start, and reopen this window to see its settings)." } },
            { "SignalRule", new[] { "2 Trading", "What U7 watches for you in Manual mode. Placeholder = 9 / 21 average cross, ONLY for trying out the alerts, it has no edge. FairValue = U7's NY open rule. Off = no signals. Also on the Dashboard." } },
            { "SignalHours", new[] { "2 Trading", "New York time in which the Placeholder rule may signal, e.g. 09:30-15:30, or 18:00-15:30 for the whole session. FairValue uses its own session times." } },
            { "SignalValidSec", new[] { "2 Trading", "How long a signal waits for your click before it counts as missed." } },
            { "SignalSound", new[] { "2 Trading", "true = a rising sound for BUY, a falling one for SELL." } },
            { "SignalPopup", new[] { "2 Trading", "true = a small window on top of your other windows with the button in it. The U7 window must be open (it may be minimised)." } },
            { "FlattenTime", new[] { "2 Trading", "Trades still open are closed at this time, New York HHmmss. BUY and SELL are off from then until 18:00." } },
            { "ManualClickGapSec", new[] { "2 Trading", "A second click within this many seconds is ignored, so a double-click cannot place two trades." } },
            { "MinBodyAtr", new[] { "6 Automatic signals", "FairValue: displacement candle body must be at least this x ATR(14)." } },
            { "BosLookback", new[] { "6 Automatic signals", "FairValue: bars looked back for the break of structure." } },
            { "MinExtensionPoints", new[] { "6 Automatic signals", "FairValue: reversion only when price is this many points from fair value." } },
            { "SignalCooldownBars", new[] { "6 Automatic signals", "Ignore new signals for this many bars after one is taken." } },
            { "OneReversionPerSession", new[] { "6 Automatic signals", "FairValue: only one reversion per session." } },
            { "EvalConsistencyGuard", new[] { "4 Safety", "Evals with a consistency rule: no new entries for the day once today's profit nears the biggest day the rule allows." } },
            { "EvalDayCapPct", new[] { "4 Safety", "How close to that biggest allowed day to stop (0.9 = 90%)." } },
            { "EvalNearTargetPct", new[] { "3 Risk stages", "Eval profit at or above this share of the target = EVAL_NEAR_TARGET." } },
            { "FundedNearPayoutPct", new[] { "3 Risk stages", "Funded profit at or above this share of the payout goal = FUNDED_NEAR_PAYOUT." } },
            { "LowBufferPct", new[] { "3 Risk stages", "Buffer below this share of max drawdown = LOW_BUFFER stage." } },
            { "MaxRiskPctOfBuffer", new[] { "4 Safety", "Never risk more than this share of the buffer on one trade." } },
            { "MinOneContract", new[] { "4 Safety", "Trade 1 contract when the rule's risk is below one contract but it still fits under the caps." } },
            { "RaiseToWinDayMin", new[] { "4 Safety", "Funded: size up so a win counts as a winning day, if it fits under the caps." } },
            { "MaxTotalContracts", new[] { "4 Safety", "Cap on open contracts across all accounts (0 = off)." } },
            { "HedgeGuard", new[] { "4 Safety", "Firm = skip an entry that is opposite to a position or working entry in the same product group on another account at the same company. All = at any firm. Off = no check." } },
            { "HedgeCrossFirm", new[] { "4 Safety", "With HedgeGuard=Firm: companies whose rules also ban hedging against your accounts at other firms, ; separated (Lucid and FTMO do)." } },
            { "DailyLossGuardPct", new[] { "4 Safety", "Stop an account for the day at this share of the firm's daily loss limit." } },
            { "MarketClosures", new[] { "5 Monitoring", "Holiday closures / early closes, New York time, format yyyy-MM-dd HH:mm>yyyy-MM-dd HH:mm; separated by ;. Trades are closed 5 min before an early close; the status light knows the market is shut." } },
            { "HeartbeatMinutes", new[] { "4 Safety", "Status turns red if no new bar arrives for this long while the market is open." } },
            { "ExpectedWinRate", new[] { "5 Monitoring", "Win rate the edge-decay alarm expects. auto = worked out from each trade's RR so the expected result is ExpectedEdgeR; or a fixed number such as 0.31." } },
            { "ExpectedEdgeR", new[] { "5 Monitoring", "Expected average result per trade in R after costs, used when ExpectedWinRate is auto. Also the optimizer's starting value. 0.10 = you make 10% of your risk per trade on average." } },
            { "DecayWindow", new[] { "5 Monitoring", "Number of recent trades the edge-decay alarm looks at." } },
            { "DecayZ", new[] { "5 Monitoring", "Pause when live results are this many standard errors below expected." } },
            { "AutoPause", new[] { "5 Monitoring", "true = the edge-decay alarm pauses new entries." } },
            { "CircuitBreakerLoss", new[] { "5 Monitoring", "Pause if ledger net over CircuitBreakerDays is below minus this (0 = off)." } },
            { "CircuitBreakerDays", new[] { "5 Monitoring", "Days the circuit breaker looks back." } },
            { "OptEvalDays", new[] { "3 Risk stages", "Optimizer: trading days one eval may take before it counts as failed." } },
            { "OptFundedDays", new[] { "3 Risk stages", "Optimizer: trading days a funded account is followed." } }
        };
        public static string SettingMeta(string key, int i)
        {
            string[] m;
            if (key != null && Meta.TryGetValue(key, out m)) return m[i];
            return i == 0 ? "9 Internal" : "";
        }

        // Moves the whole U7 data folder to a dated backup folder, then starts fresh.
        // everything = false keeps your setup (accounts, firms, risk rules, goals, sessions, settings) and clears history only.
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
                    foreach (string f in new[] { "Accounts.csv", "Firms.csv", "RiskRules.csv", "Goals.csv", "Sessions.csv", "Settings.csv" })
                    {
                        string src = Path.Combine(backup, f);
                        if (File.Exists(src)) File.Copy(src, Path.Combine(dir, f));
                    }
                }
                Firms = new List<PXFirm>(); Accounts = new List<PXAccount>(); Rules = new List<PXRiskRule>();
                Goals = new List<PXGoal>(); Sessions = new List<PXSession>(); Settings = new List<PXSetting>(); Ledger = new List<PXLedger>();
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
                to.Sessions = a.Sessions; to.MaxTradesPerSession = a.MaxTradesPerSession; to.StartOffsetMin = a.StartOffsetMin;
                a.Enabled = false;
            }
            to.State = "Funded"; to.StartBalance = start; to.CycleStart = Today; to.PayoutsTaken = 0; to.ProfitTarget = 0; to.PayoutThreshold = 0; to.ForceStage = ""; to.Enabled = true;
            if (fee > 0) ledger.Insert(0, new PXLedger { Date = Today, Type = "Activation fee", Firm = a.Firm, Account = name, SizeK = a.SizeK, Amount = Math.Round(fee, 2) });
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
            ledger.Insert(0, new PXLedger { Date = Today, Type = "Payout", Firm = a.Firm, Account = a.Account, SizeK = a.SizeK, Amount = Math.Round(received, 2), Note = "payout " + a.PayoutsTaken });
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
        // z-score of live mean R versus expected mean R. Negative = live edge worse than expected.
        public static void Decay(out int n, out double z)
        {
            List<PXTrade> tr;
            int window = PXStore.I("DecayWindow", 100);
            // the trades of the present mode only (never old Practice / Test trades or adopted positions)
            string mode = PXEngine.IsAuto ? "FairValue" : "Manual";
            lock (PXStore.Gate) { tr = PXStore.Trades.Where(t => t.Strategy == mode).ToList(); }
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

    #region Risk by stage
    public class PXPlan
    {
        public string Stage = "", Why = "", Rule = "", Note = "";
        public int Qty;
        public double RiskUsd, StopPts, TgtPts, Rr, Buffer, PointValue;
        public bool Ok { get { return Qty > 0; } }
        public string Short()
        {
            if (Qty <= 0) return "no trade: " + Note;
            return Qty + " @ stop " + StopPts + " / tgt " + Math.Round(TgtPts, 2) + " (RR " + Rr + ", risk $" + Math.Round(RiskUsd) + ")";
        }
    }

    public static class PXRisk
    {
        public static readonly string[] Stages = { "EVAL_START", "EVAL_NEAR_TARGET", "EVAL_LOW_BUFFER", "FUNDED_BUILDING", "FUNDED_NEAR_PAYOUT", "FUNDED_AFTER_PAYOUT1", "FUNDED_AFTER_PAYOUT2", "FUNDED_LOW_BUFFER" };

        // Starting values; the optimizer writes rows per firm plan. RR 1.25 / 1.5 / 2.0 at 25K / 50K / 150K are your figures.
        public static List<PXRiskRule> DefaultRules()
        {
            var l = new List<PXRiskRule>();
            int[] sz = { 25, 50, 150 };
            double[] rr = { 1.25, 1.5, 2.0 };
            for (int i = 0; i < sz.Length; i++)
            {
                int k = sz[i]; double r = rr[i];
                l.Add(R("EVAL_START", k, 0.20, 25, r, false, "fresh eval: push for the target"));
                l.Add(R("EVAL_NEAR_TARGET", k, 0.15, 25, r, true, "near target: size so one win finishes it"));
                l.Add(R("EVAL_LOW_BUFFER", k, 0.10, 25, r, false, "close to the drawdown floor: smaller"));
                l.Add(R("FUNDED_BUILDING", k, 0.10, 25, r, false, "funded, before first payout"));
                l.Add(R("FUNDED_NEAR_PAYOUT", k, 0.08, 25, r, true, "near payout goal: size so one win reaches it"));
                l.Add(R("FUNDED_AFTER_PAYOUT1", k, 0.08, 25, r, false, "after first payout"));
                l.Add(R("FUNDED_AFTER_PAYOUT2", k, 0.06, 25, r, false, "after second payout and later"));
                l.Add(R("FUNDED_LOW_BUFFER", k, 0.05, 25, r, false, "funded close to the floor: protect it"));
            }
            return l;
        }

        static PXRiskRule R(string st, int k, double pct, double stop, double rr, bool finish, string note)
        {
            return new PXRiskRule { Stage = st, SizeK = k, RiskMode = "PctBuffer", RiskValue = pct, StopPts = stop, Rr = rr, SizeToFinish = finish, Notes = note };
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

        // Profit the account must make before the payout you want (per cycle).
        public static double PayoutGoal(PXAccount a, PXFirm f)
        {
            if (a.PayoutThreshold > 0) return a.PayoutThreshold;
            if (f == null) return 1000;
            // the buffer is an absolute balance (initial + buffer), the payout comes on top of it
            double cap = CapFor(f, a.PayoutsTaken), want = cap > 0 ? cap : f.PayoutMin;
            double g = Math.Max(Math.Max(want, f.MinCycleProfit), InitialBalance(a) + f.BufferAbove + want - a.StartBalance);
            return g > 0 ? g : 1000;
        }

        public static string Stage(PXAccount a, PXFirm f, double eq, double floor, out string why, out double remaining)
        {
            remaining = 0;
            double buffer = eq - floor, profit = eq - a.StartBalance;
            bool funded = "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase);
            if (funded) remaining = PayoutGoal(a, f) - profit;
            else remaining = PXStore.TargetFor(a, f) - profit;
            if (!string.IsNullOrWhiteSpace(a.ForceStage)) { why = "forced on Accounts tab"; return a.ForceStage.Trim().ToUpperInvariant(); }
            double low = PXStore.D("LowBufferPct", 0.35) * (f != null ? f.MaxDrawdown : 0);
            if (f != null && f.MaxDrawdown > 0 && buffer < low)
            {
                why = "buffer $" + buffer.ToString("F0") + " < $" + low.ToString("F0");
                return funded ? "FUNDED_LOW_BUFFER" : "EVAL_LOW_BUFFER";
            }
            if (!funded)
            {
                double tgt = PXStore.TargetFor(a, f);
                double prog = tgt > 0 ? profit / tgt : 0;
                why = "eval " + (prog * 100).ToString("F0") + "% of target";
                return prog >= PXStore.D("EvalNearTargetPct", 0.75) ? "EVAL_NEAR_TARGET" : "EVAL_START";
            }
            double goal = PayoutGoal(a, f);
            double p2 = profit / goal;
            why = "funded " + (p2 * 100).ToString("F0") + "% of payout goal $" + goal.ToString("F0") + ", payouts taken " + a.PayoutsTaken;
            if (p2 >= PXStore.D("FundedNearPayoutPct", 0.75)) return "FUNDED_NEAR_PAYOUT";
            if (a.PayoutsTaken <= 0) return "FUNDED_BUILDING";
            if (a.PayoutsTaken == 1) return "FUNDED_AFTER_PAYOUT1";
            return "FUNDED_AFTER_PAYOUT2";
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
                if (best == null && stage != "EVAL_START" && stage != "FUNDED_BUILDING")
                    return FindRule(stage.StartsWith("FUNDED") ? "FUNDED_BUILDING" : "EVAL_START", sizeK, firm);
                return best;
            }
        }

        // The full decision for one account: stage -> rule -> stop, RR, risk $, size. Used by the engine, the Next up panel and Preview.
        public static PXPlan Plan(PXAccount a, PXFirm f, double eq, double floor, double dayStart, double pv)
        {
            var p = new PXPlan { PointValue = pv };
            double remaining;
            string why;
            p.Stage = Stage(a, f, eq, floor, out why, out remaining);
            p.Why = why;
            p.Buffer = eq - floor;
            PXRiskRule r = FindRule(p.Stage, a.SizeK, a.Firm);
            if (r == null) { p.Note = "no Risk & RR rule for " + p.Stage; return p; }
            p.Rule = r.Stage + " " + (string.IsNullOrWhiteSpace(r.Firm) ? "any firm " + r.SizeK + "K" : r.Firm.Trim());
            p.StopPts = r.StopPts;
            p.Rr = r.Rr;
            p.TgtPts = p.StopPts * r.Rr;
            if (p.StopPts <= 0 || pv <= 0) { p.Note = "stop must be > 0"; return p; }
            if (p.Buffer <= 0) { p.Note = "no buffer left"; return p; }

            double risk = "Usd".Equals(r.RiskMode, StringComparison.OrdinalIgnoreCase) ? r.RiskValue : p.Buffer * r.RiskValue;
            double hard = p.Buffer * PXStore.D("MaxRiskPctOfBuffer", 0.5);
            risk = Math.Min(risk, hard);
            if (f != null && f.DailyLossLimit > 0)
            {
                double dllRoom = (f.DailyLossLimit - Math.Max(0, dayStart - eq)) * 0.5;
                risk = Math.Min(risk, dllRoom);
                hard = Math.Min(hard, dllRoom);
            }
            double perContract = p.StopPts * pv;
            int qty = (int)Math.Floor(risk / perContract);
            if (qty < 1 && PXStore.B("MinOneContract", true) && perContract <= hard)
            { qty = 1; p.Note = "1 contract minimum (rule risk $" + risk.ToString("F0") + " was below one contract)"; }
            if (r.MaxQty > 0) qty = Math.Min(qty, r.MaxQty);
            if (f != null && f.MaxContracts > 0) qty = Math.Min(qty, f.MaxContracts);
            if (f != null && "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase))
            {
                int sc = ScaledMax(f, dayStart - InitialBalance(a));
                if (sc > 0 && qty > sc) { qty = sc; p.Note = (p.Note.Length > 0 ? p.Note + "; " : "") + "funded size limit " + sc + " (scaling by end-of-day profit)"; }
            }

            if (remaining <= 0 && qty > 1 && !"Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase))
            { qty = 1; p.Note = "target already reached, waiting for trading days: smallest size"; }
            if (r.SizeToFinish && remaining > 0 && qty > 0)
            {
                int finish = (int)Math.Ceiling(remaining / (p.TgtPts * pv));
                if (finish < qty) { qty = Math.Max(1, finish); p.Note = "sized to finish ($" + remaining.ToString("F0") + " left)"; }
            }
            bool funded = "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase);
            if (funded && f != null && f.WinDayMin > 0 && PXStore.B("RaiseToWinDayMin", true) && qty > 0)
            {
                int need = (int)Math.Ceiling(f.WinDayMin / (p.TgtPts * pv));
                int scMax = ScaledMax(f, dayStart - InitialBalance(a));
                if (need > qty && need * perContract <= hard && (f.MaxContracts <= 0 || need <= f.MaxContracts) && (scMax <= 0 || need <= scMax))
                { qty = need; p.Note = (p.Note.Length > 0 ? p.Note + "; " : "") + "raised so a win is a winning day ($" + f.WinDayMin.ToString("F0") + ")"; }
                else if (need > qty) p.Note = (p.Note.Length > 0 ? p.Note + "; " : "") + "a win will NOT count as a winning day";
            }
            if (qty < 1) { p.Note = "risk $" + risk.ToString("F0") + " < 1 contract ($" + perContract.ToString("F0") + ")"; p.Qty = 0; p.RiskUsd = 0; return p; }
            p.Qty = qty;
            p.RiskUsd = qty * perContract;
            return p;
        }

    }
    #endregion

    #region Risk and RR optimizer
    // Simulates many accounts under ONE firm plan's own rules (target, drawdown, consistency, payout rules, size limits) with
    // the same sizing as PXRisk.Plan, and searches the risk and RR of every stage that make the most money.
    // It does not know your edge: you give it (average result per trade in R, after costs) and it is kept the same for every
    // RR, so the win rate is (1 + edge) / (1 + RR). What it can tell you is how to get the most out of that edge at this firm.
    public class PXOptRow
    {
        public string Stage { get; set; }
        public string NowRisk { get; set; }
        public double NowRr { get; set; }
        public string BestRisk { get; set; }
        public double BestRr { get; set; }
        public string Example { get; set; }
        public PXRiskRule Rule;                      // what Apply saves (field, so the grid does not show it)
    }

    public class PXOptScore
    {
        public double Pass, PaidShare, Payouts, PayoutUsd, Net, Trades, NetSe;   // per eval bought
        public double PerTrade { get { return Trades > 0 ? Net / Trades : 0; } }
    }

    public class PXOptResult
    {
        public string Firm = "", Error = "";
        public PXOptScore Now, Best;
        public bool Better;
        public List<PXOptRow> Rows = new List<PXOptRow>();
    }

    public class PXOpt
    {
        public static readonly double[] RiskGrid = { 0.04, 0.06, 0.08, 0.10, 0.125, 0.15, 0.20, 0.25, 0.30, 0.40, 0.50 };
        public static readonly double[] RrGrid = { 1, 1.25, 1.5, 2, 2.5, 3, 4 };

        // small random number generator: new Random(seed) gives related numbers for neighbouring seeds, this does not
        public sealed class Rnd
        {
            ulong s;
            public Rnd(int seed) { s = unchecked((ulong)seed * 0x9E3779B97F4A7C15UL + 0x1234567UL); }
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

        // one stage's numbers, copied out of the rule so the simulation never touches shared data
        public struct S { public bool Usd, Finish; public double Risk, Stop, Rr; public int MaxQty; }

        readonly PXFirm f;
        readonly double init, pv, edge, near, nearF, low, hardPct, dllGuard, dayCap;
        readonly bool minOne, raiseWin, consGuard, trailEval, trailFunded, staticEval, staticFunded;
        readonly int perDay, evalDays, fundedDays;
        readonly double[] caps;
        readonly double[] scaleAt; readonly int[] scaleQty;
        public volatile bool Cancel;
        public volatile int DonePct;

        public PXOpt(PXFirm firm, double pointValue, double edgeR, int tradesPerDay)
        {
            f = firm; pv = pointValue; edge = edgeR; perDay = Math.Max(1, tradesPerDay); init = firm.SizeK * 1000.0;
            near = PXStore.D("EvalNearTargetPct", 0.75); nearF = PXStore.D("FundedNearPayoutPct", 0.75); low = PXStore.D("LowBufferPct", 0.35) * f.MaxDrawdown;
            hardPct = PXStore.D("MaxRiskPctOfBuffer", 0.5); dllGuard = PXStore.D("DailyLossGuardPct", 0.8); dayCap = PXStore.D("EvalDayCapPct", 0.9);
            minOne = PXStore.B("MinOneContract", true); raiseWin = PXStore.B("RaiseToWinDayMin", true); consGuard = PXStore.B("EvalConsistencyGuard", true);
            evalDays = Math.Max(1, PXStore.I("OptEvalDays", 20)); fundedDays = Math.Max(1, PXStore.I("OptFundedDays", 60));
            var e = new PXAccount { State = "Eval", SizeK = f.SizeK }; var u = new PXAccount { State = "Funded", SizeK = f.SizeK };
            trailEval = PXRisk.DdType(e, f).Equals("Trailing", StringComparison.OrdinalIgnoreCase); staticEval = PXRisk.DdType(e, f).Equals("Static", StringComparison.OrdinalIgnoreCase);
            trailFunded = PXRisk.DdType(u, f).Equals("Trailing", StringComparison.OrdinalIgnoreCase); staticFunded = PXRisk.DdType(u, f).Equals("Static", StringComparison.OrdinalIgnoreCase);
            caps = new double[24]; for (int i = 0; i < caps.Length; i++) caps[i] = PXRisk.CapFor(f, i);
            // funded size limit by end-of-day profit, as steps
            var at = new List<double> { double.MinValue }; 
            foreach (string part in (f.FundedScaling ?? "").Split(';'))
            {
                double v; string[] kv = part.Split(':');
                if (kv.Length == 2 && double.TryParse(kv[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v)) at.Add(v);
            }
            scaleAt = at.OrderBy(x => x).ToArray();
            scaleQty = scaleAt.Select(x => PXRisk.ScaledMax(f, x)).ToArray();
        }

        int Scaled(double eod) { int q = 0; for (int i = 0; i < scaleAt.Length && eod >= scaleAt[i]; i++) q = scaleQty[i]; return q; }

        // Same steps as PXRisk.Plan (research/ntstub/v15/test.cs checks that they agree).
        public int Qty(ref S s, bool funded, double eq, double floor, double dayStart, double remaining, bool targetMet)
        {
            double buffer = eq - floor, per = s.Stop * pv, tgt = s.Stop * s.Rr * pv;
            if (buffer <= 0 || per <= 0) return 0;
            double hard = buffer * hardPct, risk = Math.Min(s.Usd ? s.Risk : buffer * s.Risk, hard);
            if (f.DailyLossLimit > 0)
            {
                double room = (f.DailyLossLimit - Math.Max(0, dayStart - eq)) * 0.5;
                risk = Math.Min(risk, room); hard = Math.Min(hard, room);
            }
            int qty = (int)Math.Floor(risk / per);
            if (qty < 1 && minOne && per <= hard) qty = 1;
            if (s.MaxQty > 0) qty = Math.Min(qty, s.MaxQty);
            if (f.MaxContracts > 0) qty = Math.Min(qty, f.MaxContracts);
            int sc = funded ? Scaled(dayStart - init) : 0;
            if (sc > 0) qty = Math.Min(qty, sc);
            if (targetMet) return Math.Min(qty, 1);
            if (s.Finish && remaining > 0 && qty > 0)
            {
                int fin = (int)Math.Ceiling(remaining / tgt);
                if (fin < qty) qty = Math.Max(1, fin);
            }
            if (funded && f.WinDayMin > 0 && raiseWin && qty > 0)
            {
                int need = (int)Math.Ceiling(f.WinDayMin / tgt);
                if (need > qty && need * per <= hard && (f.MaxContracts <= 0 || need <= f.MaxContracts) && (sc <= 0 || need <= sc)) qty = need;
            }
            return Math.Max(0, qty);
        }

        // One trade. Moves equity and, with an intraday trailing drawdown, the peak (open profit counts there).
        bool Trade(ref S s, int qty, Rnd rng, bool trailing, ref double eq, ref double peak)
        {
            double win = Math.Min(0.95, (1 + edge) / (1 + s.Rr)), risk = qty * s.Stop * pv;
            if (rng.NextDouble() < win) { eq += risk * s.Rr; if (trailing && eq > peak) peak = eq; return true; }
            if (trailing)
            {
                // how far a losing trade went into profit first: random walk that hits the stop before the target
                double all = 1 / (1 + s.Rr), u = all + rng.NextDouble() * (1 - all), mfe = 1 / u - 1;
                if (eq + mfe * risk > peak) peak = eq + mfe * risk;
            }
            eq -= risk;
            return false;
        }

        // Eval: true = passed.
        bool Eval(S[] r, Rnd rng, out int trades)
        {
            double eq = init, peak = init, best = 0, target = f.ProfitTarget > 0 ? f.ProfitTarget : f.SizeK * 60.0;
            double lockLvl = init + (f.EvalLockAbove > 0 ? f.EvalLockAbove : f.LockAbove), cons = f.EvalConsistencyPct;
            int days = 0; trades = 0;
            for (int d = 0; d < evalDays; d++)
            {
                double day0 = eq; bool traded = false;
                for (int k = 0; k < perDay; k++)
                {
                    double floor = staticEval ? init - f.MaxDrawdown : Math.Min(peak - f.MaxDrawdown, lockLvl);
                    double bestNow = Math.Max(best, eq - day0), need = cons > 0 && bestNow > 0 ? Math.Max(target, bestNow * 100 / cons) : target;
                    double profit = eq - init, buffer = eq - floor;
                    int st = f.MaxDrawdown > 0 && buffer < low ? 2 : profit / need >= near ? 1 : 0;
                    int q = Qty(ref r[st], false, eq, floor, day0, need - profit, profit >= need);
                    if (q < 1) break;
                    trades++; traded = true;
                    Trade(ref r[st], q, rng, trailEval, ref eq, ref peak);
                    floor = staticEval ? init - f.MaxDrawdown : Math.Min(peak - f.MaxDrawdown, lockLvl);
                    if (eq <= floor + 5) return false;
                    bestNow = Math.Max(best, eq - day0); profit = eq - init;
                    need = cons > 0 && bestNow > 0 ? Math.Max(target, bestNow * 100 / cons) : target;
                    if (profit >= need && days + 1 >= f.EvalMinDays) return true;
                    if (cons > 0 && consGuard && eq - day0 >= cons / 100 * target * dayCap) break;
                    if (f.DailyLossLimit > 0 && day0 - eq >= f.DailyLossLimit * dllGuard) break;
                }
                if (traded) days++;
                if (eq - day0 > best) best = eq - day0;
                if (!trailEval && eq > peak) peak = eq;
            }
            return false;
        }

        // Funded account: money paid out to you (after the split).
        double Funded(S[] r, Rnd rng, out int trades, out int payouts)
        {
            double eq = init, peak = init, start = init, best = 0, paid = 0, lockLvl = init + f.LockAbove;
            int wins = 0; trades = 0; payouts = 0;
            double split = f.SplitPct > 0 ? f.SplitPct / 100 : 1, pct = f.PayoutMaxPct > 0 ? f.PayoutMaxPct / 100 : 1;
            for (int d = 0; d < fundedDays; d++)
            {
                double day0 = eq;
                for (int k = 0; k < perDay; k++)
                {
                    double floor = FundedFloor(peak, lockLvl, payouts);
                    double cap = caps[Math.Min(payouts, caps.Length - 1)], goal = Goal(cap, start);
                    double profit = eq - start, buffer = eq - floor;
                    int st = f.MaxDrawdown > 0 && buffer < low ? 7 : profit / goal >= nearF ? 4 : payouts <= 0 ? 3 : payouts == 1 ? 5 : 6;
                    int q = Qty(ref r[st], true, eq, floor, day0, goal - profit, false);
                    if (q < 1) break;
                    trades++;
                    Trade(ref r[st], q, rng, trailFunded, ref eq, ref peak);
                    if (eq <= FundedFloor(peak, lockLvl, payouts) + 5) return paid;

                    // payout rules, as PXPayout.Check
                    profit = eq - start; double above = eq - init, today = eq - day0, bestNow = Math.Max(best, today);
                    int winNow = wins + (today > 0 && today >= f.WinDayMin ? 1 : 0);
                    if (profit > 0 && profit >= f.PayoutMin && profit >= f.MinCycleProfit && winNow >= f.WinDaysNeeded && (f.BufferAbove <= 0 || above >= f.BufferAbove)
                        && (f.ConsistencyPct <= 0 || bestNow <= profit * f.ConsistencyPct / 100))
                    {
                        double take = profit * pct;
                        if (cap > 0) take = Math.Min(take, cap);
                        if (f.BufferAbove > 0) take = Math.Min(take, above - f.BufferAbove);
                        if (take >= Math.Max(1, f.PayoutMin))
                        {
                            if (!trailFunded && eq > peak) peak = eq;
                            paid += take * split; payouts++; eq -= take; start = eq; best = 0; wins = 0; day0 = eq;
                            if (f.MaxPayouts > 0 && payouts >= f.MaxPayouts) return paid;
                            if (eq <= FundedFloor(peak, lockLvl, payouts) + 5) return paid;
                            goto nextDay;                // U7 stops the account until the payout is booked
                        }
                    }
                    if (f.DailyLossLimit > 0 && day0 - eq >= f.DailyLossLimit * dllGuard) break;
                }
                double pnl = eq - day0;
                if (pnl > best) best = pnl;
                if (pnl > 0 && pnl >= f.WinDayMin) wins++;
                if (!trailFunded && eq > peak) peak = eq;
                nextDay: ;
            }
            return paid;
        }

        double FundedFloor(double peak, double lockLvl, int payouts)
        {
            if (staticFunded) return init - f.MaxDrawdown;
            double fl = Math.Min(peak - f.MaxDrawdown, lockLvl);
            return f.PayoutLocksFloor && payouts >= 1 ? Math.Max(fl, lockLvl) : fl;
        }

        double Goal(double cap, double start)
        {
            double want = cap > 0 ? cap : f.PayoutMin, g = Math.Max(Math.Max(want, f.MinCycleProfit), init + f.BufferAbove + want - start);
            return g > 0 ? g : 1000;
        }

        // average of (money - lambda x trades); every candidate sees the same random numbers, so differences are real
        double FundedValue(S[] r, int sims, int seed, double lambda)
        {
            double sum = 0; int t, p;
            for (int i = 0; i < sims; i++) { sum += Funded(r, new Rnd(seed + i), out t, out p) - lambda * t; }
            return sum / sims;
        }

        double EvalValue(S[] r, int sims, int seed, double lambda, double worth)
        {
            double sum = 0; int t;
            for (int i = 0; i < sims; i++) { if (Eval(r, new Rnd(seed + i), out t)) sum += worth; sum -= lambda * t; }
            return sum / sims;
        }

        public PXOptScore Score(S[] r, int sims, int seed)
        {
            var o = new PXOptScore(); int pass = 0, paidN = 0; double pay = 0, pays = 0, tr = 0, net = 0, net2 = 0;
            for (int i = 0; i < sims; i++)
            {
                var rng = new Rnd(seed + i); int t, p = 0, t2 = 0; double money = -f.EvalFee;
                if (Eval(r, rng, out t))
                {
                    pass++; double m = Funded(r, rng, out t2, out p);
                    if (p > 0) paidN++;
                    pays += p; pay += m; money += m - f.ActivationFee;
                }
                tr += t + t2; net += money; net2 += money * money;
            }
            o.Pass = (double)pass / sims; o.PaidShare = (double)paidN / sims; o.Payouts = pays / sims; o.PayoutUsd = pay / sims;
            o.Net = net / sims; o.Trades = tr / sims; o.NetSe = Math.Sqrt(Math.Max(0, net2 / sims - o.Net * o.Net) / sims);
            return o;
        }

        // The rules this firm plan uses now, one per stage.
        public S[] Current()
        {
            var r = new S[PXRisk.Stages.Length];
            for (int i = 0; i < r.Length; i++)
            {
                PXRiskRule x = PXRisk.FindRule(PXRisk.Stages[i], f.SizeK, f.Firm) ?? new PXRiskRule { RiskValue = 0.1 };
                r[i] = new S { Usd = "Usd".Equals(x.RiskMode, StringComparison.OrdinalIgnoreCase), Risk = x.RiskValue, Stop = x.StopPts, Rr = x.Rr, MaxQty = x.MaxQty, Finish = x.SizeToFinish };
            }
            return r;
        }

        void Improve(S[] r, int[] stages, int sims, int seed, Func<S[], double> value, Action tick)
        {
            double best = value(r);
            foreach (int st in stages)
            {
                S keep = r[st];
                foreach (double rr in RrGrid)
                    foreach (double risk in RiskGrid)
                    {
                        if (Cancel) { r[st] = keep; return; }
                        S t = keep; t.Usd = false; t.Risk = risk; t.Rr = rr; r[st] = t;
                        double v = value(r);
                        if (v > best + 1e-9) { best = v; keep = t; }
                        tick();
                    }
                r[st] = keep;
            }
        }

        // perTrade = false: most $ per eval bought. true: most $ per trade (when good signals are scarce, not evals).
        public PXOptResult Run(bool perTrade, int sims = 1500, int checkSims = 20000)
        {
            var res = new PXOptResult { Firm = f.Firm };
            if (f.MaxDrawdown <= 0) { res.Error = "this firm row has no Max drawdown"; return res; }
            S[] now = Current(), r = (S[])now.Clone();
            for (int i = 0; i < r.Length; i++) if (r[i].Stop <= 0) { res.Error = "the Risk & RR row for " + PXRisk.Stages[i] + " has no stop distance"; return res; }
            int rounds = perTrade ? 3 : 2, done = 0, total = rounds * 8 * RiskGrid.Length * RrGrid.Length;
            Action tick = () => { done++; DonePct = (int)(95.0 * done / total); };
            double lambda = 0;
            for (int k = 0; k < rounds && !Cancel; k++)
            {
                if (perTrade) lambda = Math.Max(0, Score(r, 4000, 555000).PerTrade);
                double lam = lambda;
                // the funded part does not depend on the eval, so it comes first and tells what a pass is worth
                Improve(r, new[] { 3, 4, 7, 5, 6 }, sims, 1000, x => FundedValue(x, sims, 1000, lam), tick);
                double worth = FundedValue(r, 4000, 777000, lam) - f.ActivationFee;
                Improve(r, new[] { 0, 1, 2 }, sims, 2000000, x => EvalValue(x, sims, 2000000, lam, Math.Max(1, worth)), tick);
            }
            if (Cancel) { res.Error = "stopped"; return res; }
            // judged on fresh random numbers that the search never saw
            res.Now = Score(now, checkSims, 50000000); res.Best = Score(r, checkSims, 50000000);
            double gain = perTrade ? res.Best.PerTrade - res.Now.PerTrade : res.Best.Net - res.Now.Net;
            double noise = 2 * (perTrade ? (res.Best.NetSe / Math.Max(1, res.Best.Trades) + res.Now.NetSe / Math.Max(1, res.Now.Trades)) : res.Best.NetSe + res.Now.NetSe);
            res.Better = gain > noise;
            for (int i = 0; i < r.Length; i++)
            {
                bool funded = i >= 3; S a = now[i], b = r[i];
                double room = i == 2 || i == 7 ? low * 0.8 : f.MaxDrawdown, eq = init - f.MaxDrawdown + room;
                int q = Qty(ref b, funded, eq, init - f.MaxDrawdown, eq, 1e9, false);
                res.Rows.Add(new PXOptRow
                {
                    Stage = PXRisk.Stages[i], NowRr = a.Rr, BestRr = b.Rr,
                    NowRisk = a.Usd ? "$" + a.Risk.ToString("F0") : (a.Risk * 100).ToString("0.#") + "%", BestRisk = b.Usd ? "$" + b.Risk.ToString("F0") : (b.Risk * 100).ToString("0.#") + "%",
                    Example = q + " MNQ, risk $" + (q * b.Stop * pv).ToString("F0") + " to make $" + (q * b.Stop * b.Rr * pv).ToString("F0") + " with $" + room.ToString("F0") + " room",
                    Rule = new PXRiskRule { Stage = PXRisk.Stages[i], Firm = f.Firm, SizeK = f.SizeK, RiskMode = b.Usd ? "Usd" : "PctBuffer", RiskValue = b.Risk, StopPts = b.Stop, Rr = b.Rr,
                        MaxQty = b.MaxQty, SizeToFinish = b.Finish, Notes = "optimizer " + DateTime.Now.ToString("yyyy-MM-dd") + "; edge " + edge.ToString("0.##", CultureInfo.InvariantCulture) + "R; " + perDay + " trades a day; " + (perTrade ? "most $ per trade" : "most $ per eval") }
                });
            }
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
                " payouts), " + (gone * 100).ToString("F0") + "% of the month gone: " + paceTxt + ". Log every payout in the Ledger tab so this stays right.");
            // 4) fee budget
            if (g.FeeBudget > 0)
            {
                double feePace = fees / g.FeeBudget;
                PXStore.AddAction(feePace > gone + 0.15 ? 1 : 3, "PLAN", "", "", "FEES: $" + fees.ToString("F0") + " of $" + g.FeeBudget.ToString("F0") + " budget spent" +
                    (feePace > gone + 0.15 ? " - spending faster than the month: slow down purchases." : ".") + " Log every eval/activation fee in the Ledger tab.");
            }
            // 5) daily routine
            PXStore.AddAction(3, "PLAN", "", "", "ROUTINE: before the open check the status light is GREEN and every account shows connected. After the close: do the HIGH items, log fees/payouts in Ledger, press Save & apply.");
            Active = active; ActiveGoal = g.ActiveAccounts; Funded = funded; FundedGoal = g.FundedTarget;
            Pays = pays; PayGoal = g.PayoutUsd; Fees = fees; FeeBudget = g.FeeBudget; MonthGone = gone;
            LastSummary = "Goal " + g.Month + ": accounts " + active + "/" + g.ActiveAccounts + ", funded " + funded + "/" + g.FundedTarget +
                ", payouts $" + pays.ToString("F0") + "/$" + g.PayoutUsd.ToString("F0") + " (" + payN + "/" + g.PayoutCount + "), fees $" + fees.ToString("F0") + "/$" + g.FeeBudget.ToString("F0") +
                ", month " + (gone * 100).ToString("F0") + "% gone. Plan built " + now.ToString("HH:mm") + ".";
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
            if (f.PayoutMin > 0 && profit < f.PayoutMin) miss.Add("profit " + profit.ToString("F0") + "<min " + f.PayoutMin.ToString("F0"));
            if (f.MinCycleProfit > 0 && profit >= f.PayoutMin && profit < f.MinCycleProfit) miss.Add("profit " + profit.ToString("F0") + "<cycle min " + f.MinCycleProfit.ToString("F0"));
            double aboveInit = equity - PXRisk.InitialBalance(a), cap = PXRisk.CapFor(f, a.PayoutsTaken);
            if (f.BufferAbove > 0 && aboveInit < f.BufferAbove) miss.Add("buffer: balance $" + equity.ToString("F0") + " < $" + (PXRisk.InitialBalance(a) + f.BufferAbove).ToString("F0"));
            if (f.ConsistencyPct > 0 && profit > 0 && best > profit * f.ConsistencyPct / 100.0)
                miss.Add("best day " + best.ToString("F0") + ">" + f.ConsistencyPct.ToString("F0") + "% of profit");
            if (miss.Count > 0) { info = string.Join("; ", miss); return false; }
            maxReq = profit * (f.PayoutMaxPct > 0 ? f.PayoutMaxPct / 100.0 : 1.0);
            if (cap > 0) maxReq = Math.Min(maxReq, cap);
            if (f.BufferAbove > 0) maxReq = Math.Min(maxReq, aboveInit - f.BufferAbove);
            if (maxReq < Math.Max(1, f.PayoutMin)) { info = "could withdraw $" + Math.Max(0, maxReq).ToString("F0") + ", below the $" + f.PayoutMin.ToString("F0") + " minimum"; return false; }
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
    // and an automatic signal goes to the next account in line.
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
        public int FlatChecks;          // v13.5: Tick checks in a row that saw the account flat while U7 thought it was in a trade
        public int TradesToday, Dir, Qty;
        public string SessionName = "";
        public Dictionary<string, int> TradesBySession = new Dictionary<string, int>();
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

        // per-session market state (fair price + opening candle), reset at 18:00 ET trading-day rollover
        class SessState { public double Fair, OpenBody; public DateTime FairTime; public bool Set, Pending; public int OpenDir, Revs, Signals; }
        int lastSignalBar = -1000;
        Dictionary<string, SessState> sess = new Dictionary<string, SessState>();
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
        static readonly PXSession manualSess = new PXSession { Name = "MANUAL", Enabled = true, EndTime = 235959 };
        // false = Manual (default): U7 only trades when you press BUY or SELL
        public static bool IsAuto { get { return "FairValue".Equals(PXStore.S("Strategy", "Manual").Trim(), StringComparison.OrdinalIgnoreCase); } }
        readonly HashSet<string> skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // accounts you skipped in the Next up panel
        // signal alerts (Manual mode)
        static readonly PXSession alertSess = new PXSession { Name = "SIGNAL", Enabled = true, EndTime = 235959 }, testSess = new PXSession { Name = "PLACEHOLDER", Enabled = true, EndTime = 235959 };
        static int alertIds;
        volatile PXAlert alert;
        public int AlertsToday, AlertsTaken, AlertsMissed;
        double takenSec;                             // total seconds from signal to click today
        public static string AlertRule
        {
            get
            {
                if (IsAuto) return "Off";            // U7 trades those signals itself
                string s = PXStore.S("SignalRule", "Placeholder").Trim();
                return s.Equals("FairValue", StringComparison.OrdinalIgnoreCase) ? "FairValue" : s.Equals("Placeholder", StringComparison.OrdinalIgnoreCase) ? "Placeholder" : "Off";
            }
        }
        // The signal that waits for your click now, or null.
        public PXAlert Alert { get { PXAlert a = alert; return a != null && DateTime.Now < a.Until ? a : null; } }
        static bool ByClick(PXSession s) { return s == manualSess || s == alertSess || s == testSess; }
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
                Paused = false; PauseReason = ""; seeded = false; lastSignalBar = -1000;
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
                Status = "Running (" + inst.FullName + ", " + (IsAuto ? "automatic FairValue signals + your clicks" : "manual: trades only when you click; signal rule: " + AlertRule) + ")";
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
                        lock (PXStore.ConsistencyTarget) { PXStore.ConsistencyTarget.Remove(a.Account); }
                        r.EvalInfo = "";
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
                EndAlert("stopped", "");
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
            curDate = d; sess = new Dictionary<string, SessState>(); skipped.Clear();
            SignalsToday = 0; EntriesToday = 0; ErrorsToday = 0; HedgeSkipsToday = 0;
            AlertsToday = 0; AlertsTaken = 0; AlertsMissed = 0; takenSec = 0;
            foreach (PXRuntime r in rt.Values)
            {
                r.TradesToday = 0; r.TradesBySession.Clear();
                r.DayStartSet = false; r.HaltedToday = false;
            }
        }

        static int GetN(Dictionary<string, int> d, string k) { int v; return d.TryGetValue(k, out v) ? v : 0; }

        void ProcessBar(Bars b, int i, bool live)
        {
            DateTime et = ToEt(b.GetTime(i));
            DateTime td = TradingDate(et);
            if (td != curDate) NewDay(td);
            int t = et.Hour * 10000 + et.Minute * 100 + et.Second;
            double c = b.GetClose(i), o = b.GetOpen(i);

            List<PXSession> sessions;
            lock (PXStore.Gate) { sessions = PXStore.Sessions.Where(x => x.Enabled).ToList(); }
            if (live) CheckAccounts();

            // Early close / holiday halt today: close every open trade 5 minutes before it.
            int early = PXCal.EarlyClose(et);
            if (live && early > 0 && t >= PXCal.Minus(early, 5) && t < 180000) FlattenOpenTrades("early close " + early);
            // Daily close (day session only, so a trade placed in the evening is not closed at once)
            if (live && t >= PXStore.I("FlattenTime", 155500) && t < 180000) FlattenOpenTrades("daily close time");
            string rule = AlertRule;
            if (!IsAuto && rule != "FairValue")       // Manual: U7 only tells you to press
            {
                if (live && i >= b.Count - 2 && rule != "Off" && !Paused && InHours(et))   // newest bar only: no old signals after a data gap
                {
                    int dir = RuleSignal(b, i);
                    if (dir != 0) RaiseAlert(dir, rule, "", c);
                }
            }

            // The sessions' fair price and opening candle are followed under every rule, so you can switch rules at any time.
            foreach (PXSession s in sessions)
            {
                SessState st;
                if (!sess.TryGetValue(s.Name, out st)) { st = new SessState(); sess[s.Name] = st; }

                // The market reopens at 18:00 ET, so no bar closes at 18:00: use the first bar's open as fair price
                // and that first bar as the opening candle.
                if (s.FairBarTime == 180000 && t == 180100 && !st.Set)
                { st.Fair = o; st.FairTime = et.AddMinutes(-1); st.Set = true; st.Pending = false; st.OpenDir = c >= o ? 1 : -1; continue; }
                if (t == s.FairBarTime) { st.Fair = c; st.FairTime = et; st.Set = true; st.Pending = true; st.OpenDir = 0; continue; }
                if (st.Set && st.Pending) { st.OpenDir = c >= o ? 1 : -1; st.OpenBody = Math.Abs(c - o); st.Pending = false; continue; }
                if (!live || !st.Set || st.OpenDir == 0 || (!IsAuto && rule != "FairValue")) continue;
                if (t >= s.EndTime) { if (IsAuto) FlattenSession(s.Name); continue; }
                if (t < s.FairBarTime || Paused) continue;

                bool isRev;
                int sig = GetSignal(b, i, et, s, st, out isRev);
                if (sig != 0 && isRev && PXStore.B("OneReversionPerSession", true) && st.Revs >= 1) sig = 0;
                if (sig != 0 && i - lastSignalBar <= PXStore.I("SignalCooldownBars", 2)) sig = 0;
                if (sig != 0 && !IsAuto)
                {
                    st.Signals++; if (isRev) st.Revs++; lastSignalBar = i;
                    if (i >= b.Count - 2) RaiseAlert(sig, rule, s.Name + (isRev ? " reversion" : " continuation"), c);
                }
                else if (sig != 0)
                {
                    SignalsToday++; LastSignal = et.ToString("HH:mm") + " " + s.Name + " " + (sig > 0 ? "LONG" : "SHORT") + (isRev ? " reversion" : " continuation");
                    bool took = TryOne(s, st, sig, et);
                    if (took) { st.Signals++; if (isRev) st.Revs++; lastSignalBar = i; }
                    else LastSignal += " (no account took it)";
                }
            }
        }

        // =================================================================================
        // SIGNAL RULE: PUT THE REAL RULE HERE. Called once for every closed 1-minute bar i.
        // Return +1 = tell me to BUY, -1 = tell me to SELL, 0 = nothing. Stop and target come from Risk & RR.
        // PLACEHOLDER: the 9-bar average crosses the 21-bar average. It has no edge, it only makes signals to practise with.
        // =================================================================================
        static int RuleSignal(Bars b, int i)
        {
            const int fast = 9, slow = 21, back = 150;
            if (i < 60) return 0;
            int from = Math.Max(0, i - back);
            double f = b.GetClose(from), s = f, wasF = f, wasS = s;
            for (int k = from + 1; k <= i; k++)
            {
                wasF = f; wasS = s;
                f += (b.GetClose(k) - f) * 2 / (fast + 1);
                s += (b.GetClose(k) - s) * 2 / (slow + 1);
            }
            return wasF <= wasS && f > s ? 1 : wasF >= wasS && f < s ? -1 : 0;
        }

        // "09:30-15:30" or, across midnight, "18:00-15:30". False if the text cannot be read.
        public static bool ParseHours(string text, out TimeSpan from, out TimeSpan to)
        {
            from = to = TimeSpan.Zero;
            string[] p = (text ?? "").Split('-');
            return p.Length == 2 && TimeSpan.TryParseExact(p[0].Trim(), @"h\:mm", CultureInfo.InvariantCulture, out from) && TimeSpan.TryParseExact(p[1].Trim(), @"h\:mm", CultureInfo.InvariantCulture, out to);
        }

        static bool InHours(DateTime et)
        {
            TimeSpan a, z, n = et.TimeOfDay;
            if (!ParseHours(PXStore.S("SignalHours", "09:30-15:30"), out a, out z)) return false;   // Health checks says so
            return a <= z ? n >= a && n < z : n >= a || n < z;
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
            string rule = AlertRule;
            if (rule == "Off") return IsAuto ? "" : "Signal rule: off. You decide when to click.";
            return (rule == "Placeholder" ? "Watching: placeholder rule, " + PXStore.S("SignalHours", "") + " ET. For practice on sim, it has no edge." : "Watching: NY open rule (FairValue).") +
                "   Today: " + AlertsToday + " signals, " + AlertsTaken + " taken" + (AlertsTaken > 0 ? " (" + (takenSec / AlertsTaken).ToString("F0") + " s on average)" : "") + ", " + AlertsMissed + " not taken.";
        }

        // Points the price has moved since the signal, in its direction: plus = you would now enter at a worse price.
        public double AlertMove(PXAlert a) { return LastPrice > 0 ? (LastPrice - a.Price) * a.Dir : 0; }

        // =================================================================================
        // STRATEGY LOGIC (JJ-style fair value) - the only strategy-specific code.
        // Same logic for every session; each session has its own fair price and opening candle.
        // Return +1 long, -1 short, 0 none.
        // =================================================================================
        int GetSignal(Bars b, int i, DateTime et, PXSession s, SessState st, out bool isReversion)
        {
            isReversion = false;
            int atrN = 14, bos = PXStore.I("BosLookback", 5);
            if (i < atrN + 2) return 0;

            double o = b.GetOpen(i), c = b.GetClose(i);
            double body = Math.Abs(c - o), prevBody = Math.Abs(b.GetClose(i - 1) - b.GetOpen(i - 1));
            double atr = 0;
            for (int k = i - atrN + 1; k <= i; k++)
            {
                double h = b.GetHigh(k), l = b.GetLow(k), pc = b.GetClose(k - 1);
                atr += Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
            }
            atr /= atrN;
            if (!(body >= PXStore.D("MinBodyAtr", 1.0) * atr && body > prevBody)) return 0;

            double hh = double.MinValue, ll = double.MaxValue;
            for (int k = i - bos; k <= i - 1; k++) { hh = Math.Max(hh, b.GetHigh(k)); ll = Math.Min(ll, b.GetLow(k)); }
            bool bull = c > o, bear = c < o, bosUp = c > hh, bosDown = c < ll;

            if (st.OpenDir == 1 && bull && bosUp && c > st.Fair) return 1;
            if (st.OpenDir == -1 && bear && bosDown && c < st.Fair) return -1;

            bool inRev = (et - st.FairTime).TotalMinutes <= s.ReversionMinutes;
            double ext = PXStore.D("MinExtensionPoints", 15);
            if (inRev && bull && bosUp && st.Fair - c >= ext) { isReversion = true; return 1; }
            if (inRev && bear && bosDown && c - st.Fair >= ext) { isReversion = true; return -1; }
            return 0;
        }

        static bool TradesSession(PXAccount a, string name)
        {
            string list = string.IsNullOrWhiteSpace(a.Sessions) ? "NY" : a.Sessions;
            if (list.Trim().Equals("ALL", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string x in list.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                if (x.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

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
                string no = r.Halted ? "halted" : r.Offline || !accts.TryGetValue(r.Account, out ac) ? "offline" : r.HaltedToday ? "paused for today"
                    : r.InTrade || !IsFlat(ac) ? "in a trade" : a.MaxTradesPerDay > 0 && r.TradesToday >= a.MaxTradesPerDay ? "at their max trades for today" : r.Equity <= 0 ? "without a balance yet" : null;
                if (no == null) elig.Add(new KeyValuePair<PXRuntime, PXAccount>(r, a));
                else if (why != null) { int n; why.TryGetValue(no, out n); why[no] = n + 1; }
            }
            return elig;
        }

        int TotalOpen() { int q = 0; foreach (PXRuntime r in rt.Values) if (r.InTrade) q += r.Qty; return q; }

        // Automatic signal (Strategy = FairValue): firms marked Allowed only.
        bool TryOne(PXSession s, SessState st, int sig, DateTime et)
        {
            var elig = Ready(null).Where(x =>
            {
                PXFirm f = PXStore.FindFirm(x.Value.Firm);
                return f != null && f.AutoAllowed && TradesSession(x.Value, s.Name)
                    && GetN(x.Key.TradesBySession, s.Name) < x.Value.MaxTradesPerSession && (et - st.FairTime).TotalMinutes >= x.Value.StartOffsetMin;
            });
            var ordered = InLine(elig);
            if (ordered.Count == 0) { PXStore.Log("engine", "SIGNAL [" + s.Name + "] no account left to take it"); return false; }
            int maxTotal = PXStore.I("MaxTotalContracts", 0), open = TotalOpen();
            foreach (var x in ordered)
                if (Enter(x.Key, s, sig, maxTotal, open) > 0) return true;   // first account that can size it takes it
            return false;
        }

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
                    if (p.Qty > 0 && p.Qty > room) { p.Qty = Math.Max(0, room); p.RiskUsd = p.Qty * p.StopPts * pv; p.Note = "cut by MaxTotalContracts"; }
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
                n.Qty = pl.Qty; n.StopPts = pl.StopPts; n.TgtPts = Math.Round(pl.TgtPts, 2); n.Rr = pl.Rr; n.Risk = pl.Qty * pl.StopPts * pv; n.Win = pl.Qty * pl.TgtPts * pv; n.Buffer = pl.Buffer;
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
                int q = Enter(r, al == null ? manualSess : al.IsTest ? testSess : alertSess, dir, PXStore.I("MaxTotalContracts", 0), TotalOpen());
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

        int Enter(PXRuntime r, PXSession s, int sig, int maxTotal, int totalOpen)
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
                if (!ByClick(s)) r.TradesBySession[s.Name] = a.MaxTradesPerSession;   // skip the rest of this session
                return 0;
            }

            // expected win rate: fixed, or (auto) the one that gives ExpectedEdgeR at this RR: p*RR - (1-p) = edge -> p = (1+edge)/(1+RR)
            string ew = (PXStore.S("ExpectedWinRate", "auto") ?? "").Trim();
            double winP;
            if (!double.TryParse(ew, NumberStyles.Float, CultureInfo.InvariantCulture, out winP) || winP <= 0 || winP >= 1)
                winP = Math.Min(0.95, (1 + PXStore.D("ExpectedEdgeR", 0.10)) / (1 + Math.Max(0.1, plan.Rr)));
            r.Dir = sig; r.Qty = qty; r.StopPts = plan.StopPts; r.TgtPts = plan.TgtPts; r.Rr = plan.Rr; r.Stage = plan.Stage;
            r.StratName = s == testSess ? "Placeholder" : ByClick(s) ? "Manual" : "FairValue";
            r.PlannedRisk = qty * plan.StopPts * pv;
            r.ExpR = winP * plan.Rr - (1 - winP);
            r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
            r.ExitsPlaced = false; r.InTrade = true; r.EntryTime = DateTime.Now; r.SessionName = s.Name;
            r.TradesToday++;
            r.TradesBySession[s.Name] = GetN(r.TradesBySession, s.Name) + 1;

            try
            {
                Order o = ac.CreateOrder(inst, sig > 0 ? OrderAction.Buy : OrderAction.SellShort, OrderType.Market,
                    OrderEntry.Manual, TimeInForce.Day, qty, 0, 0, "", "PB-entry", Core.Globals.MaxDate, null);
                ac.Submit(new[] { o });
                EntriesToday++;
                PXStore.Log(r.Account, "ENTRY [" + s.Name + "] " + (sig > 0 ? "Long" : "Short") + " stage=" + plan.Stage + " (" + plan.Why + ") qty=" + qty +
                    " stop=" + plan.StopPts + " tgt=" + Math.Round(r.TgtPts, 2) + " RR=" + plan.Rr + " risk=$" + Math.Round(r.PlannedRisk) +
                    (plan.Note.Length > 0 ? " note: " + plan.Note : "") + " buffer=" + buffer.ToString("F0"));
                return qty;
            }
            catch (Exception ex)
            {
                r.InTrade = false;
                r.TradesToday = Math.Max(0, r.TradesToday - 1);
                r.TradesBySession[s.Name] = Math.Max(0, GetN(r.TradesBySession, s.Name) - 1);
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
                    // NinjaTrader can report the execution before the order shows Filled, so also check the filled quantity
                    if (o.Name == "PB-entry" && !r.ExitsPlaced && (o.OrderState == OrderState.Filled || (o.Quantity > 0 && o.Filled >= o.Quantity)))
                        PlaceExits(ac, r, o.AverageFillPrice, o.Filled);
                    else if ((o.Name == "PB-stop" || o.Name == "PB-tgt") && o.OrderState == OrderState.Filled)
                        CloseTrade(ac, r);
                }
            }
            catch (Exception ex) { PXStore.Log("engine", "OnExec error " + ex.Message); }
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
            double stopPx = inst.MasterInstrument.RoundToTickSize(r.Dir > 0 ? fill - r.StopPts : fill + r.StopPts);
            double tgtPx = inst.MasterInstrument.RoundToTickSize(r.Dir > 0 ? fill + r.TgtPts : fill - r.TgtPts);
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
                Order s = ac.CreateOrder(inst, act, OrderType.StopMarket, OrderEntry.Manual, TimeInForce.Gtc, qty, 0, stopPx, oco, "PB-stop", Core.Globals.MaxDate, null);
                Order t = ac.CreateOrder(inst, act, OrderType.Limit, OrderEntry.Manual, TimeInForce.Gtc, qty, tgtPx, 0, oco, "PB-tgt", Core.Globals.MaxDate, null);
                ac.Submit(new[] { s, t });
                r.ExitsSentAt = DateTime.Now;
                PXStore.Log(r.Account, "FILL entry @" + fill + " stop " + stopPx + " target " + tgtPx);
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
                Entry = r.EntryPrice, Strategy = r.StratName
            };
            PXStore.AddTrade(tr);
            PXStore.Log(r.Account, "CLOSED pnl=" + pnl.ToString("F0") + " R=" + tr.R + " stage=" + r.Stage);
            if (r.StratName != "adopted") CheckDecay();
        }

        void CheckDecay()
        {
            int n; double z;
            PXStats.Decay(out n, out z);
            if (n >= 30 && z < -PXStore.D("DecayZ", 2.5) && !Paused)
            {
                PXStore.AddTodo("EDGE DECAY ALARM: live results are " + Math.Abs(z).ToString("F1") + " standard errors below expected over last " + n + (IsAuto ? " automatic" : " manual") + " trades");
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

            if (inst != null)
            {
                PXPlan np = PXRisk.Plan(a, f, eq, r.Floor, r.DayStart, inst.MasterInstrument.PointValue);
                r.Stage = np.Stage; r.NextPlan = np.Short();
            }

            if (r.Halted) return;

            if (eq <= r.Floor + 5)
            {
                PXStore.AddAction(2, "BUY REPLACEMENT", r.Account, a.Firm, a.SizeK + "K " + a.State + " breached. 1) Buy a replacement at the firm. 2) Connect it in NinjaTrader. 3) Accounts tab: Import, set Firm/State/StartBalance, tick Enabled. 4) Untick Enabled on this breached row.");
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
                // target reached with a trade still open: close it to lock the pass in; the pass is checked again once flat
                if (!flat && profit >= PXStore.TargetFor(a, f) && r.EvalInfo.StartsWith("ready"))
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
                        r.HaltedToday = true;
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
            if (f.DailyLossLimit > 0 && r.DayStart - eq >= f.DailyLossLimit * PXStore.D("DailyLossGuardPct", 0.8) && !r.HaltedToday)
            {
                r.HaltedToday = true;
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
            if (profit < need)
            {
                r.EvalInfo = profit >= target ? "target hit but best day $" + best.ToString("F0") + " is over " + f.EvalConsistencyPct + "%: needs $" + need.ToString("F0") + " total" : "";
                return false;
            }
            if (f.EvalMinDays > 0 && days < f.EvalMinDays) { r.EvalInfo = "target hit, needs " + f.EvalMinDays + " trading days (has " + days + ")"; return false; }
            if (!flat) { r.EvalInfo = "ready: closing the open trade"; return false; }
            r.EvalInfo = "passed";
            return true;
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
                        r.InTrade = true; r.ExitsPlaced = true; r.FlatChecks = 0; r.StopPts = 0; r.TgtPts = 0; r.Rr = 0; r.PlannedRisk = 0;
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
                double stop = 25, rr = 1.25;
                if (a != null && f != null)
                {
                    PXPlan pl = PXRisk.Plan(a, f, r.Equity > 0 ? r.Equity : a.StartBalance, r.Floor, r.DayStart, inst.MasterInstrument.PointValue);
                    if (pl.StopPts > 0) { stop = pl.StopPts; rr = pl.Rr > 0 ? pl.Rr : rr; }
                }
                bool was = r.InTrade;
                r.InTrade = true; r.Dir = p.MarketPosition == MarketPosition.Long ? 1 : -1; r.Qty = p.Quantity;
                if (!was) { r.PlannedRisk = 0; r.EntryTime = DateTime.Now; r.SessionName = "ADOPTED"; r.StratName = "adopted"; r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar); }
                if (r.StopPts <= 0 || !was) { r.StopPts = stop; r.TgtPts = stop * rr; r.Rr = rr; }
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

        // Automatic sessions close their own trades at the session's end; your manual trades stay open until FlattenTime.
        void FlattenSession(string name)
        {
            foreach (KeyValuePair<string, Account> kv in accts)
            {
                PXRuntime r;
                if (!rt.TryGetValue(kv.Key, out r) || !r.InTrade || r.SessionName != name) continue;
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
                if (Running && !IsAuto && !Paused) add(0, "Manual mode: U7 opens nothing by itself. It still closes trades at the daily close time, on a firm limit, or when a stop is missing.");
                TimeSpan hf, ht;
                if (AlertRule == "Placeholder" && !ParseHours(PXStore.S("SignalHours", ""), out hf, out ht)) add(1, "SignalHours cannot be read, so there are no signals. Write it like 09:30-15:30.");
                if (Running && IsAuto) add(0, "Automatic FairValue signals are on for firms marked Allowed. Manual only firms trade on your clicks.");
                int high; lock (PXStore.Gate) { high = PXStore.Todos.Count(t => !t.Done && t.Priority == 1); }
                if (high > 0) add(1, high + " HIGH item(s) waiting on the To-Do tab.");
            }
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
                    pr.WinUsd = Math.Round(p.Qty * p.TgtPts * pv); pr.LossUsd = Math.Round(p.Qty * p.StopPts * pv);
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
                    string st = r.Halted ? "HALTED: " + r.HaltReason : r.Offline ? "offline" : r.HaltedToday ? "paused today" : r.EvalInfo.Length > 0 && r.EvalInfo != "passed" ? r.EvalInfo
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
        ObservableCollection<PXSession> sessionRows;
        ObservableCollection<PXSetting> settings;
        ObservableCollection<PXLedger> ledger;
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
        static readonly string[] RuleKeys = { "Placeholder", "FairValue", "Off" }, RuleNames = { "Test rule (no edge)", "NY open rule", "Off" };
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
        Expander sessionsExp;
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
        PXOptResult optResult;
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
            Closed += (s, e) => { timer.Stop(); fast.Stop(); ClosePopup(); if (small != null) { Window w = small; small = null; w.Close(); } if (opt != null) opt.Cancel = true; };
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
                sessionRows = new ObservableCollection<PXSession>(PXStore.Sessions);
                settings = new ObservableCollection<PXSetting>(PXStore.Settings.OrderBy(x => x.Group).ThenBy(x => x.Key));
                ledger = new ObservableCollection<PXLedger>(PXStore.Ledger.OrderByDescending(x => x.Date));
            }
            RefreshNames();
            foreach (var c in new System.Collections.Specialized.INotifyCollectionChanged[] { accounts, firms, rules, goals, sessionRows, settings, ledger })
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
            tabs.Items.Add(new TabItem { Header = "  Ledger  ", Content = BuildLedger() });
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
                e.Row.Background = st.StartsWith("HALTED: disabled") || st == "done for today" ? RowGrey : st.StartsWith("HALTED") ? RowRed : st == "offline" ? RowOrange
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
            ruleBox = new ComboBox { ItemsSource = RuleNames, Width = 160, Margin = new Thickness(0, 4, 8, 4), ToolTip = "What U7 watches for you. Test rule = only for trying out the alerts on sim. You can switch at any time." };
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
                bool auto = PXEngine.IsAuto;
                if (!ruleBox.IsDropDownOpen) ruleBox.SelectedIndex = Array.IndexOf(RuleKeys, PXEngine.AlertRule);
                ruleBox.IsEnabled = !auto;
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
            if (sessionsExp != null) sessionsExp.Visibility = FairRows ? Visibility.Visible : Visibility.Collapsed;
            if (!settingsView.IsEditingItem && !settingsView.IsAddingNew) settingsView.Refresh();
        }
        static bool FairRows { get { return PXEngine.IsAuto || PXEngine.AlertRule == "FairValue"; } }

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
                    if (PXStore.B("SignalPopup", true) && small == null) ShowPopup(a);   // the small view is on top already else if (PXStore.B("SignalSound", true)) Beep(a.Dir);
                }
            }
            if (a != null)
            {
                bool on = DateTime.Now.Millisecond < 500;
                Button lit = a.Dir > 0 ? buyBtn : sellBtn;
                lit.Content = a.Side + "\n" + Left(a);
                if (lit.IsEnabled) lit.Opacity = on ? 1 : 0.6;
                double mv = PXEngine.I.AlertMove(a);
                string text = a.Side + " signal" + (a.Note.Length > 0 ? " (" + a.Note + ")" : "") + ": press " + a.Side + " within " + Left(a) + "." + (a.IsTest ? " Placeholder rule, sim only." : "") +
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
        UIElement BuildOptimizer()
        {
            var sp = new StackPanel { Margin = new Thickness(4) };
            var row = new WrapPanel();
            Func<string, TextBlock> lab = t => new TextBlock { Text = t, Foreground = White, Margin = new Thickness(10, 9, 4, 4) };
            var firm = new ComboBox { ItemsSource = firmNames, Width = 220, Margin = new Thickness(0, 4, 4, 4), ToolTip = "The firm plan and size to work out" };
            PXAccount used = accounts.FirstOrDefault(a => a.Enabled && !string.IsNullOrEmpty(a.Firm)) ?? accounts.FirstOrDefault(a => !string.IsNullOrEmpty(a.Firm));
            firm.SelectedItem = used != null ? used.Firm : firmNames.FirstOrDefault();
            var edge = new TextBox { Width = 60, Margin = new Thickness(0, 4, 4, 4), Text = PXStore.D("ExpectedEdgeR", 0.10).ToString("0.##", CultureInfo.InvariantCulture),
                ToolTip = "Your average result per trade after costs, in units of risk. 0.10 = risking $100 makes $10 on average. Your own trades so far are shown under Health checks." };
            var perDay = new TextBox { Width = 40, Margin = new Thickness(0, 4, 4, 4), Text = "2", ToolTip = "Trades you expect to place on one account per day" };
            var goal = new ComboBox { Width = 170, Margin = new Thickness(0, 4, 4, 4), SelectedIndex = 0, ItemsSource = new[] { "Most $ per eval", "Most $ per trade" },
                ToolTip = "Per eval: get the most out of every eval fee. Per trade: get the most out of every good signal, when signals are what you run out of." };
            optRun = Btn("Find the best risk and RR", (s, e) => RunOptimizer(firm.SelectedItem as string, edge.Text, perDay.Text, goal.SelectedIndex == 1), "Simulates thousands of accounts under this firm's rules. Changes nothing until you press Use these.", Blue);
            optApply = Btn("Use these", (s, e) => ApplyOptimizer(), "Saves the suggested rows for this firm plan. Its accounts use them from the next trade.", Green);
            optApply.IsEnabled = false;
            foreach (UIElement x in new UIElement[] { lab("Firm plan"), firm, lab("Your edge (R)"), edge, lab("Trades a day"), perDay, lab("Aim"), goal, optRun, optApply }) row.Children.Add(x);
            sp.Children.Add(row);
            optText = Label("Assumes your edge is the same at every RR. It cannot tell you whether you have one.", 12, false, Soft);
            sp.Children.Add(optText);
            optGrid = NewGrid(false);
            optGrid.Visibility = Visibility.Collapsed;
            optGrid.Columns.Add(TCol("Stage", "Stage"));
            optGrid.Columns.Add(TCol("Risk now", "NowRisk", "Share of the room to the floor, or fixed dollars"));
            optGrid.Columns.Add(TCol("RR now", "NowRr"));
            optGrid.Columns.Add(TCol("Best risk", "BestRisk", "Share of the room to the drawdown floor"));
            optGrid.Columns.Add(TCol("Best RR", "BestRr"));
            optGrid.Columns.Add(TCol("Best, as a trade", "Example", "Size with the room shown"));
            optGrid.LoadingRow += (s, e) => { e.Row.Foreground = Ink; e.Row.Background = ((e.Row.DataContext as PXOptRow) ?? new PXOptRow { Stage = "" }).Stage.StartsWith("EVAL") ? RowBlue : RowGreen; };
            sp.Children.Add(optGrid);
            return sp;
        }

        void RunOptimizer(string firmName, string edgeText, string dayText, bool perTrade)
        {
            if (opt != null) { opt.Cancel = true; optText.Text = "Stopping..."; return; }
            double edge; int perDay;
            PXFirm f = PXStore.FindFirm(firmName ?? "");
            if (dirty) { optText.Text = "Press Save & apply first, so the optimizer sees your changes."; return; }
            if (f == null) { optText.Text = "Pick a firm plan."; return; }
            if (!double.TryParse((edgeText ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out edge) || edge <= -1 || edge > 1) { optText.Text = "Your edge must be a number between -1 and 1, such as 0.10."; return; }
            if (!int.TryParse((dayText ?? "").Trim(), out perDay) || perDay < 1 || perDay > 20) { optText.Text = "Trades a day must be 1 to 20."; return; }
            PXOpt o = new PXOpt(f, 2.0, edge, perDay);
            opt = o; optResult = null; optApply.IsEnabled = false; optRun.Content = "Stop"; optGrid.Visibility = Visibility.Collapsed;
            var tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            tick.Tick += (s, e) => { if (!o.Cancel) optText.Text = "Simulating " + f.Firm + "... " + o.DonePct + "%"; };
            tick.Start();
            var th = new Thread(() =>
            {
                PXOptResult r;
                try { r = o.Run(perTrade); } catch (Exception ex) { r = new PXOptResult { Error = ex.Message }; }
                Dispatcher.BeginInvoke(new Action(() => { tick.Stop(); opt = null; optRun.Content = "Find the best risk and RR"; ShowOptimizer(r, perTrade); }));
            });
            th.IsBackground = true; th.Priority = ThreadPriority.BelowNormal;   // never slows the trading side down
            th.Start();
        }

        static string OptLine(string name, PXOptScore s)
        {
            return name + ": " + (s.Pass * 100).ToString("F0") + "% of evals pass, " + (s.PaidShare * 100).ToString("F0") + "% reach a payout, " + (s.Net >= 0 ? "+$" : "-$") + Math.Abs(s.Net).ToString("N0") +
                " per eval after fees, " + s.Trades.ToString("F0") + " trades per eval (" + (s.PerTrade >= 0 ? "+$" : "-$") + Math.Abs(s.PerTrade).ToString("F1") + " per trade).";
        }

        void ShowOptimizer(PXOptResult r, bool perTrade)
        {
            if (r.Error.Length > 0) { optText.Text = r.Error == "stopped" ? "Stopped. Nothing was changed." : "No result: " + r.Error + "."; return; }
            optResult = r;
            optText.Text = r.Firm + "\n" + OptLine("Now", r.Now) + "\n" + OptLine("Best found", r.Best) + "\n" +
                (r.Better ? "The suggestion is better by more than chance, if your edge is what you typed." : "Your present rows are about as good. No need to change them.") +
                (PXStore.FindFirm(r.Firm) != null && PXStore.FindFirm(r.Firm).EvalFee <= 0 ? " This firm has no eval price on the Firms tab, so fees count as $0." : "");
            optGrid.ItemsSource = r.Rows; optGrid.Visibility = Visibility.Visible; optApply.IsEnabled = r.Better;
        }

        void ApplyOptimizer()
        {
            if (optResult == null) return;
            foreach (PXRiskRule old in rules.Where(x => string.Equals((x.Firm ?? "").Trim(), optResult.Firm, StringComparison.OrdinalIgnoreCase)).ToList()) rules.Remove(old);
            for (int i = optResult.Rows.Count - 1; i >= 0; i--) rules.Insert(0, optResult.Rows[i].Rule);
            SaveAndApply();
            optApply.IsEnabled = false;
            optText.Text += "\nSaved: 8 rows for " + optResult.Firm + " are at the top of the table. Delete them to go back to the general rows.";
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
            if (PXEngine.IsAuto)
            {
                g.Columns.Add(TCol("Max trades / session", "MaxTradesPerSession"));
                g.Columns.Add(CCol("Sessions", "Sessions", new[] { "NY", "PM", "6PM", "8PM", "NY;PM", "6PM;8PM", "NY;PM;6PM;8PM", "ALL" }, "FairValue strategy only"));
                g.Columns.Add(TCol("Entry delay (min)", "StartOffsetMin", "FairValue: minutes after the open before this account may enter"));
            }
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
            var rare = g.Columns.Where(c => new[] { "ProfitTarget", "PayoutThreshold", "InitialBalance", "ForceStage", "MaxTradesPerSession", "Sessions", "StartOffsetMin" }.Contains(PathOf(c))).ToList();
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
            g.Columns.Add(CCol("Trading", "Automation", new[] { "Allowed", "Manual only", "Banned" }, "Allowed = your clicks and automatic signals. Manual only = your clicks only (the firm bans bots). Banned = never traded."));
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
            return Editor(firms, () => { var x = new PXFirm(); newFirms.Add(x); return x; }, g, "Green = your clicks and automatic signals · Blue = your clicks only · Red = never traded. The notes column says where each row came from and when: check the firm's page before you buy.", allFirms);
        }

        // ---------------- Risk & RR
        UIElement BuildRules()
        {
            var g = NewGrid(true);
            g.Columns.Add(CCol("Stage", "Stage", PXRisk.Stages, "Which account situation this row is for"));
            g.Columns.Add(CCol("Firm plan (blank = any)", "Firm", ruleFirms, "A row for a firm plan wins over a row for any firm. The optimizer writes these."));
            g.Columns.Add(TCol("Size (K)", "SizeK"));
            g.Columns.Add(CCol("Risk as", "RiskMode", new[] { "PctBuffer", "Usd" }, "PctBuffer = share of room to floor · Usd = fixed dollars"));
            g.Columns.Add(TCol("Risk value", "RiskValue", "0.15 = 15% of room to floor, or dollars when Risk as = Usd"));
            g.Columns.Add(TCol("Stop (pts)", "StopPts"));
            g.Columns.Add(TCol("RR (target = stop x RR)", "Rr"));
            g.Columns.Add(TCol("Max contracts (0 = firm max)", "MaxQty"));
            g.Columns.Add(KCol("Size to finish", "SizeToFinish", "Shrink size so one win just reaches the target / payout goal"));
            g.Columns.Add(new DataGridTextColumn { Header = "Notes", Binding = new System.Windows.Data.Binding("Notes"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            var stages = new WrapPanel { Margin = new Thickness(4) };
            string[][] info =
            {
                new[] { "EVAL_START", "eval below the near-target line" }, new[] { "EVAL_NEAR_TARGET", "eval profit ≥ EvalNearTargetPct of target" },
                new[] { "EVAL_LOW_BUFFER", "eval close to its floor" }, new[] { "FUNDED_BUILDING", "funded, no payout yet" },
                new[] { "FUNDED_NEAR_PAYOUT", "funded profit ≥ FundedNearPayoutPct of goal" }, new[] { "FUNDED_AFTER_PAYOUT1", "after 1 payout" },
                new[] { "FUNDED_AFTER_PAYOUT2", "after 2+ payouts" }, new[] { "FUNDED_LOW_BUFFER", "funded close to its floor" }
            };
            foreach (string[] x in info)
                stages.Children.Add(new Border { Background = x[0].Contains("LOW") ? RowRed : x[0].StartsWith("EVAL") ? RowBlue : RowGreen, Margin = new Thickness(3), Padding = new Thickness(8, 3, 8, 3), CornerRadius = new CornerRadius(3),
                    Child = new TextBlock { Foreground = Ink, Inlines = { new System.Windows.Documents.Run(x[0]) { FontWeight = FontWeights.Bold }, new System.Windows.Documents.Run("  " + x[1]) } } });
            var dock = new DockPanel();
            DockPanel.SetDock(stages, Dock.Top);
            dock.Children.Add(stages);
            var oexp = new Expander { Header = "Optimizer: best risk and RR for each stage of one firm plan", Content = BuildOptimizer(), IsExpanded = true, Margin = new Thickness(4) };
            DockPanel.SetDock(oexp, Dock.Top);
            dock.Children.Add(oexp);
            var pexp = new Expander { Header = "What every account would trade now", Content = BuildPreview(), IsExpanded = false, Margin = new Thickness(4), MaxHeight = 320 };
            DockPanel.SetDock(pexp, Dock.Bottom);
            dock.Children.Add(pexp);
            dock.Children.Add(Editor(rules, () => new PXRiskRule(), g, "LOW_BUFFER wins over the others. A row for a firm plan wins over a row for any firm."));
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
            var formBox = new GroupBox { Header = "New entry", Content = form, Margin = new Thickness(4) };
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

            // entries
            ledgerGrid = NewGrid(true);
            ledgerGrid.Columns.Add(TCol("Date", "Date"));
            ledgerGrid.Columns.Add(CCol("Type", "Type", PXLedger.Types));
            ledgerGrid.Columns.Add(CCol("Firm", "Firm", firmNames));
            ledgerGrid.Columns.Add(TCol("Account", "Account"));
            ledgerGrid.Columns.Add(TCol("Size (K)", "SizeK"));
            ledgerGrid.Columns.Add(new DataGridTextColumn { Header = "Amount $", Binding = new System.Windows.Data.Binding("Amount") { StringFormat = "N2" } });
            ledgerGrid.Columns.Add(new DataGridTextColumn { Header = "Note", Binding = new System.Windows.Data.Binding("Note"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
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

        // ---------------- Settings (with Sessions and the reset buttons)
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
            view.Filter = o => { string gr = ((PXSetting)o).Group; return !gr.StartsWith("9") && (FairRows || !gr.StartsWith("6")); };
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("Group"));
            string xaml = "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<TextBlock FontWeight='Bold' FontSize='13' Margin='4,10,4,2' Text='{Binding Name}'/></DataTemplate>";
            g.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(xaml) });

            var main = new DockPanel();
            var top = new WrapPanel();
            top.Children.Add(Btn("✔  Save & apply", (s, e) => SaveAndApply(), "Saves settings and sessions and gives them to the running engine.", Green));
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

            {
                // sessions of the FairValue rule
                var sg = NewGrid(true);
                sg.Columns.Add(TCol("Session", "Name"));
                sg.Columns.Add(KCol("On", "Enabled"));
                sg.Columns.Add(TCol("Fair price bar (ET HHmmss)", "FairBarTime"));
                sg.Columns.Add(TCol("End time (ET HHmmss)", "EndTime"));
                sg.Columns.Add(TCol("Reversion window (min)", "ReversionMinutes"));
                sg.MaxHeight = 190;
                var sdock = new DockPanel();
                var stop = new WrapPanel();
                stop.Children.Add(Btn("+  Add session", (s, e) => sessionRows.Add(new PXSession { Name = "New" })));
                stop.Children.Add(Btn("−  Delete selected", (s, e) => { foreach (PXSession x in sg.SelectedItems.Cast<object>().OfType<PXSession>().ToList()) sessionRows.Remove(x); }));
                DockPanel.SetDock(stop, Dock.Top);
                sdock.Children.Add(stop);
                sg.ItemsSource = sessionRows;
                sdock.Children.Add(sg);
                var sexp = new Expander { Header = "Sessions of the FairValue signals", Content = sdock, Margin = new Thickness(4) };
                sessionsExp = sexp; sexp.Visibility = FairRows ? Visibility.Visible : Visibility.Collapsed;
                DockPanel.SetDock(sexp, Dock.Bottom);
                main.Children.Add(sexp);
            }

            g.ItemsSource = view;
            main.Children.Add(g);
            return main;
        }

        void ConfirmReset(bool everything)
        {
            if (PXEngine.I.Running) { MessageBox.Show("Stop the engine first (Dashboard > Stop).", "U7 - reset", MessageBoxButton.OK, MessageBoxImage.Information); return; }
            string what = everything
                ? "EVERYTHING will be cleared:\n  • accounts, firms, risk rules, goals, sessions, settings\n  • trades, ledger, To-Do, logs, drawdown state"
                : "HISTORY will be cleared:\n  • trades, ledger, To-Do, logs, drawdown peaks and day state\n\nKept: accounts, firms, risk rules, goals, sessions, settings.";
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
                PXStore.Sessions = sessionRows.ToList();
                PXStore.Settings = settings.Where(x => !string.IsNullOrWhiteSpace(x.Key)).ToList();
                PXStore.Ledger = ledger.ToList();
            }
            PXStore.SaveAll();
            RefreshNames();
            PXEngine.I.Reload();
            RefreshNext();
            dirty = false;
            saveState.Text = "✓  Saved " + DateTime.Now.ToString("HH:mm:ss") + (PXEngine.I.Running ? " and applied to the running engine" : "");
            saveState.Foreground = Green;
            RefreshLedger();
            RefreshSettingsView();
            RefreshFirmView();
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
                else if (level == 1) { head = (PXEngine.IsAuto ? "RUNNING" : "READY") + " - with warnings"; sub = "See the orange lines under Health checks."; }
                else { head = PXEngine.IsAuto ? "RUNNING - automatic signals on" : PXEngine.AlertRule == "Off" ? "READY - waiting for your click" : "READY - watching for a signal"; sub = "All checks fine."; }
                bool closed = e.Running && !e.Paused && level < 2 && !PXEngine.IsAuto && shown != null && shown.Block.Length > 0;
                if (closed) { head = "ON - no trade possible right now"; sub = shown.Block; }
                PXAlert al = e.Alert;
                if (al != null && !closed && level < 2) { head = al.Side + " SIGNAL - press " + al.Side; sub = al.IsTest ? "Placeholder rule: for practice on sim, it has no edge." : "Rule: " + al.Rule + " " + al.Note; }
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
        }

        public void Restore(XDocument document, XElement element) { }
        public void Save(XDocument document, XElement element) { }
        public WorkspaceOptions WorkspaceOptions { get; set; }
    }
    #endregion
}
