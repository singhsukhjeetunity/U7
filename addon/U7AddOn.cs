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
// JJ-approach core (public-information approximation, see README):
//   * fair price = close of the bar just before the NY open
//   * continuation (with opening-candle direction) and reversion (back toward fair price)
//   * displacement candle + break of structure entries
//   * every account is its own independent trader (no copying), one trade per account per day,
//     never overlapping positions on an account
//   * risk-reward, stop and size depend on account State (Eval/Funded) and Size
// Extras (monitoring only, they never change the setup): pre-purchase calculator, edge-decay
// alarm, entry-concentration cap, firm ledger/exposure, operation circuit breaker.
// v9: Practice strategy (placeholder, ~25 signals/day), risk & RR by account STAGE (Risk & RR tab),
//     status light + health checks, monthly Goals -> daily PLAN items, risk preview, test trade,
//     restart-safe state (open positions adopted, trades/day and day start restored), live Save & apply.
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
        public string Automation { get; set; }       // Allowed | Unverified | Banned (Banned = engine will not trade these accounts)
        public string RulesVerified { get; set; }    // date you last checked the firm's rules
        public double EvalConsistencyPct { get; set; } // eval: best day must be <= this % of total eval profit (0 = no rule)
        public int EvalMinDays { get; set; }         // eval: minimum trading days before it can pass (0 = no rule)
        public double LockAbove { get; set; }        // trailing floor stops at InitialBalance + this (100 at Lucid/Tradeify/MFFU/FundedNext, 0 at FTMO)
        public bool PayoutLocksFloor { get; set; }   // funded: after the first payout the floor sits at the lock level
        public string FundedDrawdownType { get; set; } // funded drawdown type when it differs from the eval's (blank = same)
        public string FundedScaling { get; set; }    // funded contract limit by end-of-day profit: "10;1000:20" = 10 micros, 20 from $1,000 profit
        public PXFirm() { Firm = "NewFirm"; Company = ""; Plan = ""; DrawdownType = "EOD"; MaxContracts = 50; RulesVerified = ""; }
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
        public int MaxTradesPerDay { get; set; }      // total per trading day (18:00 ET to 18:00 ET)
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

    public class PXProfile
    {
        public string State { get; set; }
        public int SizeK { get; set; }
        public double StopPts { get; set; }
        public double Rr { get; set; }
        public double RiskPct { get; set; }          // share of remaining drawdown buffer risked per trade
        public PXProfile() { State = "Eval"; StopPts = 25; Rr = 1.5; RiskPct = 0.10; }
    }

    // One row per account STAGE and size. The engine picks the row for the account's current stage
    // (nearest SizeK) and uses it for risk, stop, RR and size. See PXRisk.Stage for how the stage is chosen.
    public class PXRiskRule
    {
        public string Stage { get; set; }            // EVAL_START | EVAL_NEAR_TARGET | EVAL_LOW_BUFFER | FUNDED_BUILDING | FUNDED_NEAR_PAYOUT | FUNDED_AFTER_PAYOUT1 | FUNDED_AFTER_PAYOUT2 | FUNDED_LOW_BUFFER
        public int SizeK { get; set; }
        public string RiskMode { get; set; }         // PctBuffer = share of (equity - drawdown floor) | Usd = fixed dollars
        public double RiskValue { get; set; }        // 0.20 = 20% of buffer, or dollars when RiskMode = Usd
        public double StopPts { get; set; }          // used when the strategy gives no stop (or UseStrategyStop = false)
        public double Rr { get; set; }               // target = stop x Rr
        public int MaxQty { get; set; }              // 0 = firm limit only
        public bool SizeToFinish { get; set; }       // shrink size so one win just reaches the eval target / payout goal
        public string Notes { get; set; }
        public PXRiskRule() { Stage = "EVAL_START"; SizeK = 50; RiskMode = "PctBuffer"; RiskValue = 0.15; StopPts = 25; Rr = 1.5; Notes = ""; }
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
        public static List<PXProfile> Profiles = new List<PXProfile>();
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
            new[] { "Strategy", "Practice" },          // Practice = placeholder signals every PracticeEveryMin minutes | FairValue = JJ-style setup | NoiseArea | FairValue+NoiseArea
            new[] { "NoiseStopK", "0.15" },            // Noise area: stop = this x the 14-day average 9:30-16:00 range (docs/STRATEGY.md)
            new[] { "NoiseRR", "2.5" },                // Noise area: target = this x stop
            new[] { "PracticeEveryMin", "15" },        // Practice: one signal every N minutes inside the window (15 -> ~25 a day)
            new[] { "PracticeStart", "093500" },       // Practice window, New York time HHmmss
            new[] { "PracticeEnd", "155000" },
            new[] { "PracticeFlatten", "155500" },     // Practice trades still open are closed at this time
            new[] { "UseStrategyStop", "false" },      // true = use the strategy's stop distance; false = the stage rule's StopPts
            new[] { "EvalNearTargetPct", "0.75" },     // eval profit >= 75% of target -> stage EVAL_NEAR_TARGET
            new[] { "FundedNearPayoutPct", "0.75" },   // funded profit >= 75% of payout goal -> stage FUNDED_NEAR_PAYOUT
            new[] { "LowBufferPct", "0.35" },          // buffer < 35% of max drawdown -> *_LOW_BUFFER stage
            new[] { "MaxRiskPctOfBuffer", "0.5" },     // hard cap: never risk more than this share of the buffer on one trade
            new[] { "RaiseToWinDayMin", "true" },
            new[] { "LastContractPctOfBuffer", "0.9" }, // v14: with MinOneContract, 1 contract is still allowed while its risk is under this share of the buffer (was MaxRiskPctOfBuffer, which stalled accounts below 2x one contract's risk)
            new[] { "MinOneContract", "true" },        // if the rule's risk is below 1 contract but 1 contract fits under the hard cap, trade 1 (stops low-buffer accounts stalling forever)      // funded: raise size so a win counts as a winning day, if it stays under the hard cap
            new[] { "HeartbeatMinutes", "3" },
            // CME equity futures holiday closures and early closes, New York time "start>end" (Globex, from CME's holiday calendar
            // via third-party summaries, Dec 2026). Add next year's when CME publishes them.
            new[] { "MarketClosures", PXCal.DefaultClosures },         // status turns red if no new bar for this long while the market is open
            new[] { "MinBodyAtr", "1.0" },
            new[] { "BosLookback", "10" },             // v8: 10 tested better than 5 on 2025-2026 MNQ data
            new[] { "MinExtensionPoints", "15" },
            new[] { "TradeMode", "Overlap" },          // Overlap (default) = every signal goes to ONE account (next by priority); trades may overlap.
                                                       // Sequential = same, but no new signal until the open trade closes. Parallel = one signal to several accounts.
            new[] { "SignalCooldownBars", "2" },       // Overlap: ignore new signals for this many bars after one is taken
            new[] { "OneReversionPerSession", "true" }, // Sequential: only one reversion per session across all accounts (JJ rule)
            new[] { "MaxEntriesPerBar", "3" },         // Parallel mode only: max accounts entering on one signal bar
            new[] { "MaxTotalContracts", "0" },        // 0 = off; cap on total open contracts across accounts
            new[] { "HedgeGuard", "Firm" },            // v13.1: Firm = no opposite sides at one company (+ HedgeCrossFirm); All = none across any accounts; Off
            new[] { "HedgeCrossFirm", "Lucid" },       // v13.1: companies whose rules also ban hedging against accounts at other firms (; separated)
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
            new[] { "MaxUnrecoveredPerFirm", "0" }     // 0 = off; warn when fees minus payouts at a firm exceeds this
        };

        // The bot was called PropBot up to v11. First start as U7: copy the old PropBot data folder (the old one is left as it is).
        static void MigrateOldFolder()
        {
            try
            {
                string old = Path.Combine(NinjaTrader.Core.Globals.UserDataDir, "Prop" + "Bot");
                if (Directory.Exists(Dir) || !Directory.Exists(old)) return;
                foreach (string d in Directory.GetDirectories(old, "*", SearchOption.AllDirectories))
                    Directory.CreateDirectory(d.Replace(old, Dir));
                Directory.CreateDirectory(Dir);
                foreach (string f in Directory.GetFiles(old, "*", SearchOption.AllDirectories))
                    File.Copy(f, f.Replace(old, Dir), false);
            }
            catch { }
        }

        public static void LoadOnce()
        {
            lock (Gate)
            {
                if (loaded) return;
                MigrateOldFolder();
                Firms = PXCsv.Load<PXFirm>("Firms.csv");
                Accounts = PXCsv.Load<PXAccount>("Accounts.csv");
                Profiles = PXCsv.Load<PXProfile>("RiskProfiles.csv");
                Rules = PXCsv.Load<PXRiskRule>("RiskRules.csv");
                if (Rules.Count == 0) Rules = PXRisk.DefaultRules();
                Goals = PXCsv.Load<PXGoal>("Goals.csv");
                if (Goals.Count == 0) Goals.Add(new PXGoal());
                Sessions = PXCsv.Load<PXSession>("Sessions.csv");
                Settings = PXCsv.Load<PXSetting>("Settings.csv");
                Ledger = PXCsv.Load<PXLedger>("Ledger.csv");
                foreach (PXLedger l in Ledger) { if (l.Type == "Fee") l.Type = "Other cost"; if (l.Note == null) l.Note = ""; if (l.Account == null) l.Account = ""; }
                Trades = PXCsv.Load<PXTrade>("Trades.csv");
                Todos = PXCsv.Load<PXTodo>("Todo.csv");
                if (Profiles.Count == 0) Profiles = DefaultProfiles();
                if (Sessions.Count == 0) Sessions = DefaultSessions();
                Firms.RemoveAll(f => f.Firm == "ExampleFirm");
                if (!Settings.Any(x => x.Key == "MigratedV11"))
                {
                    // Old built-in rows (no plan, no profit target) are replaced by the new company/plan/size rows,
                    // and every account that pointed at an old row is moved to its new name.
                    foreach (string[] m in FirmRename)
                    {
                        Firms.RemoveAll(f => f.Firm == m[0]);
                        foreach (PXAccount ac in Accounts) if (ac.Firm == m[0]) ac.Firm = m[1];
                    }
                    // a profit target that the import filled in automatically (6% of size) now comes from the firm
                    foreach (PXAccount ac in Accounts)
                        if (ac.ProfitTarget == Math.Round(ac.SizeK * 1000 * 0.06)) ac.ProfitTarget = 0;
                    Settings.Add(new PXSetting { Key = "MigratedV11", Value = "1" });
                }
                foreach (PXFirm f in Firms) { if (f.Company == null) f.Company = ""; if (f.Plan == null) f.Plan = ""; }
                foreach (PXFirm f in Firms) { if (f.FundedDrawdownType == null) f.FundedDrawdownType = ""; if (f.FundedScaling == null) f.FundedScaling = ""; }
                if (!Settings.Any(x => x.Key == "MigratedV134"))
                {
                    PXSetting ew = Settings.FirstOrDefault(x => x.Key == "ExpectedWinRate");
                    if (ew != null && ew.Value.Trim() == "0.52") ew.Value = "auto";   // old built-in value expected far too much at RR 2.5
                    Settings.Add(new PXSetting { Key = "MigratedV134", Value = "1" });
                }
                if (!Settings.Any(x => x.Key == "MigratedV132"))
                {
                    MigrateFirmsV132();
                    Settings.Add(new PXSetting { Key = "MigratedV132", Value = "1" });
                }
                if (!Settings.Any(x => x.Key == "MigratedV13"))
                {
                    foreach (PXFirm f in Firms) if (f.EvalConsistencyPct == 0 && f.EvalMinDays == 0) SetEvalRules(f);
                    Settings.Add(new PXSetting { Key = "MigratedV13", Value = "1" });
                }
                foreach (PXFirm d in DefaultFirms())
                {
                    PXFirm ex = Firms.FirstOrDefault(x => x.Firm == d.Firm);
                    if (ex == null) Firms.Add(d);
                    else
                    {
                        if (string.IsNullOrEmpty(ex.Automation)) ex.Automation = d.Automation;
                        if (ex.WinDaysNeeded == 0 && ex.ConsistencyPct == 0 && ex.PayoutMin == 0 && ex.BufferAbove == 0 && d.WinDaysNeeded > 0)
                        {
                            ex.WinDaysNeeded = d.WinDaysNeeded; ex.WinDayMin = d.WinDayMin; ex.ConsistencyPct = d.ConsistencyPct;
                            ex.PayoutMin = d.PayoutMin; ex.PayoutMaxPct = d.PayoutMaxPct; ex.BufferAbove = d.BufferAbove;
                            ex.SplitPct = d.SplitPct; ex.RulesVerified = d.RulesVerified;
                        }
                    }
                }
                if (!Settings.Any(x => x.Key == "MigratedV8"))
                {
                    PXSetting bos = Settings.FirstOrDefault(x => x.Key == "BosLookback");
                    if (bos != null && bos.Value.Trim() == "5") bos.Value = "10";
                    PXSetting tm = Settings.FirstOrDefault(x => x.Key == "TradeMode");
                    if (tm != null && tm.Value.Trim() == "Sequential") tm.Value = "Overlap";
                    Settings.Add(new PXSetting { Key = "MigratedV8", Value = "1" });
                }
                foreach (string[] d in DefaultSettings)
                    if (!Settings.Any(s => s.Key == d[0])) Settings.Add(new PXSetting { Key = d[0], Value = d[1] });
                if (Todos.Count == 0 && !Settings.Any(x => x.Key == "SeededTodo"))
                {
                    Settings.Add(new PXSetting { Key = "SeededTodo", Value = "1" });
                    AddTodo("SETUP: Settings tab - set Instrument to the current MNQ contract (e.g. MNQ 03-27)");
                    AddTodo("SETUP: connect prop accounts in NinjaTrader, then Accounts tab > Import from NinjaTrader; pick Firm from the dropdown, set State, tick Enabled, Save & apply");
                    AddTodo("SETUP: confirm each firm's rules on its own help center (Firms tab) and update RulesVerified");
                    AddTodo("SETUP: firms marked Banned are never traded; check Unverified firms' automation policy before enabling");
                    AddTodo("FIRST SIM RUN: in NinjaTrader's Orders tab confirm every entry gets a linked stop and target");
                }
                loaded = true;
            }
        }

        // Firm rules by plan and size, compiled 2026-12-17 from third-party summaries (not the firms' own pages).
        // CONFIRM each against the firm's help center before buying. MaxContracts is in MNQ micros (1 mini = 10 micros).
        // PayoutCap = max per payout request (0 = not found; set PayoutThreshold per account instead).
        // Automation policy per CrossTrade (Nov 2026): Lucid/MFFU/Tradeify/FundedNext/FTMO allow own-account automation, no HFT.
        // Excluded because they ban or block bots/NinjaTrader automation: Topstep, Apex, Take Profit Trader, Alpha Futures, Earn2Trade.
        // F(company, plan, sizeK, automation, target, maxDD, dailyLoss, micros, payoutCap, winDays, winDayMin, consistency%,
        //   payoutMin, maxPctOfProfit, bufferAbove, split%, evalFee, note)
        static PXFirm F(string co, string plan, int k, string auto, double target, double dd, double dll, int micros, double cap,
                        int days, double dayMin, double cons, double payMin, double maxPct, double buf, double split, double fee, string note)
        {
            return new PXFirm { Firm = co + " " + plan + " " + k + "K", Company = co, Plan = plan, SizeK = k, ProfitTarget = target,
                EvalFee = fee, DrawdownType = "EOD", MaxDrawdown = dd, DailyLossLimit = dll, MaxContracts = micros, PayoutCap = cap,
                WinDaysNeeded = days, WinDayMin = dayMin, ConsistencyPct = cons, PayoutMin = payMin, PayoutMaxPct = maxPct,
                BufferAbove = buf, SplitPct = split, Automation = auto, RulesVerified = "2026-12-20 third-party; " + note, FundedDrawdownType = "", FundedScaling = "" };
        }

        // Firm rules by company, plan and size, compiled 2026-12-20 from third-party summaries (pipback, tradetanto),
        // not the firms' own pages. CONFIRM on each firm's help centre before buying. Contracts are MNQ micros (1 mini = 10).
        // Automation policy per CrossTrade (Nov 2026): Lucid/MFFU/Tradeify/FundedNext/FTMO allow own-account automation, no HFT.
        // Banned (bots / NinjaTrader automation not allowed): Topstep, Apex, Take Profit Trader, Alpha Futures, Earn2Trade.
        static List<PXFirm> DefaultFirms()
        {
            string ok = "Allowed", unv = "Unverified", ban = "Banned";
            string lf = "LucidFlex, DLL-on price; payout 5 winning days, 50% of profit; contracts not published - confirm";
            string lp = "LucidPro, DLL-on price; payout after clearing buffer; contracts/consistency not published - confirm";
            // Tradeify allows a bot only if it is used at Tradeify alone, so its rows start Banned. Set Allowed if you run Tradeify only.
            string tdyAuto = "Banned";
            string tsf = "Select Flex; eval 40% consistency, min 3 days; funded no DLL; funded size 25K 10 then 20 from $1,500 profit; BOT ONLY IF USED AT TRADEIFY ALONE";
            string tg = "Growth (no longer sold, kept for old accounts); funded 35% consistency; payout caps rise after payout 1; BOT ONLY IF USED AT TRADEIFY ALONE";
            string tgg = "Growth Gauntlet; soft DLL; funded 40% consistency; payout needs balance of initial + buffer; BOT ONLY IF USED AT TRADEIFY ALONE";
            string mre = "Rapid EOD; EOD drawdown in eval AND funded; eval 30% consistency, min 4 days; no Tier 1 news trading when funded";
            string mr = "Rapid; eval 50% consistency; funded drawdown is intraday trailing (Funded drawdown type column); no Tier 1 news trading when funded; daily payouts";
            string mp = "Pro; eval 50% consistency; drawdown fixed after first payout; first payout 14 days after first funded trade";
            string mb = "Builder; soft daily pause; 2+ trading days per cycle, best day <= 50%";
            string nf = "Flex; 40% consistency in challenge only; 5 payouts then account closes";
            string nr = "Rapid Pro; 40% consistency when funded; payout every 3 days; caps rise after payout 3";
            string nd = "Rapid Daily; payout daily once balance clears buffer; caps rise after payout 3";
            string fp = "Pro; monthly subscription; eval best day <= 50%; hard DLL; 100% of profit withdrawable";
            string fg = "Growth; monthly subscription; eval best day <= 40%; funded DLL is soft";
            string bn = "BANS or blocks bot / NinjaTrader automation - do not enable";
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
                F("Tradeify", "Select Flex", 25, tdyAuto, 1500, 1000, 0, 10, 1250, 5, 100, 0, 250, 50, 0, 90, 109, tsf),
                F("Tradeify", "Select Flex", 50, tdyAuto, 3000, 2000, 0, 40, 2500, 5, 150, 0, 250, 50, 0, 90, 174, tsf),
                F("Tradeify", "Select Flex", 100, tdyAuto, 6000, 3000, 0, 80, 3500, 5, 200, 0, 250, 50, 0, 90, 265, tsf),
                F("Tradeify", "Select Flex", 150, tdyAuto, 9000, 4500, 0, 120, 4500, 5, 250, 0, 250, 50, 0, 90, 369, tsf),
                F("Tradeify", "Growth", 25, tdyAuto, 1500, 1000, 600, 10, 1000, 5, 100, 35, 250, 0, 0, 90, 0, tg),
                F("Tradeify", "Growth", 50, tdyAuto, 3000, 2000, 1250, 40, 1500, 5, 150, 35, 500, 0, 0, 90, 0, tg),
                F("Tradeify", "Growth", 100, tdyAuto, 6000, 3500, 2500, 80, 2000, 5, 200, 35, 1000, 0, 0, 90, 0, tg),
                F("Tradeify", "Growth", 150, tdyAuto, 9000, 5000, 3750, 120, 2500, 5, 250, 35, 1500, 0, 0, 90, 0, tg),
                F("Tradeify", "Growth Gauntlet", 25, tdyAuto, 1500, 1000, 600, 10, 1000, 0, 0, 40, 250, 0, 1500, 90, 62, tgg),
                F("Tradeify", "Growth Gauntlet", 50, tdyAuto, 3000, 2000, 1250, 40, 1500, 0, 0, 40, 500, 0, 3000, 90, 95, tgg),
                F("Tradeify", "Growth Gauntlet", 100, tdyAuto, 6000, 3500, 2500, 80, 2000, 0, 0, 40, 1000, 0, 4500, 90, 170, tgg),
                F("Tradeify", "Growth Gauntlet", 150, tdyAuto, 9000, 5000, 3750, 120, 2500, 0, 0, 40, 1500, 0, 6500, 90, 269, tgg),
                F("MFFU", "Rapid", 25, ok, 1500, 1000, 0, 20, 0, 0, 0, 0, 500, 0, 1100, 90, 0, mr),
                F("MFFU", "Rapid", 50, ok, 3000, 2000, 0, 30, 0, 0, 0, 0, 500, 0, 2100, 90, 0, mr),
                F("MFFU", "Rapid", 100, ok, 6000, 3000, 0, 60, 0, 0, 0, 0, 500, 0, 3100, 90, 0, mr),
                F("MFFU", "Rapid", 150, ok, 9000, 4500, 0, 80, 0, 0, 0, 0, 500, 0, 4600, 90, 0, mr),
                F("MFFU", "Rapid EOD", 25, ok, 1500, 1000, 0, 20, 0, 0, 0, 0, 500, 0, 1100, 90, 0, mre),
                F("MFFU", "Rapid EOD", 50, ok, 3000, 2000, 0, 30, 0, 0, 0, 0, 500, 0, 2100, 90, 0, mre),
                F("MFFU", "Pro", 50, ok, 3000, 2000, 0, 30, 0, 0, 0, 0, 1000, 0, 2100, 80, 0, mp),
                F("MFFU", "Pro", 100, ok, 6000, 3000, 0, 60, 0, 0, 0, 0, 1000, 0, 3100, 80, 0, mp),
                F("MFFU", "Pro", 150, ok, 9000, 4500, 0, 90, 0, 0, 0, 0, 1000, 0, 4600, 80, 0, mp),
                F("MFFU", "Builder", 25, ok, 1500, 1000, 600, 20, 1000, 2, 0, 50, 250, 0, 1100, 80, 0, mb),
                F("MFFU", "Builder", 50, ok, 3000, 2000, 1000, 40, 2000, 2, 0, 50, 500, 0, 2100, 80, 0, mb),
                F("MFFU", "Builder", 100, ok, 6000, 3000, 1750, 60, 3000, 2, 0, 50, 1000, 0, 3100, 80, 0, mb),
                F("MFFU", "Builder", 150, ok, 9000, 4500, 2500, 90, 3500, 2, 0, 50, 1500, 0, 4600, 80, 0, mb),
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
                F("FTMO", "Growth", 100, ok, 6000, 3000, 0, 100, 3000, 4, 250, 0, 20, 50, 0, 90, 169, fg),
                F("FTMO", "Growth", 150, ok, 9000, 4500, 0, 150, 4000, 4, 300, 0, 20, 50, 0, 90, 229, fg),
                F("E8", "Signature", 50, unv, 0, 2000, 0, 40, 1250, 0, 0, 0, 0, 0, 0, 0, 0, "automation policy and targets not verified - fill in"),
                F("E8", "Signature", 150, unv, 0, 4500, 0, 120, 3250, 0, 0, 0, 0, 0, 0, 0, 0, "automation policy and targets not verified - fill in"),
                F("FFF", "Prime", 150, unv, 0, 4500, 0, 150, 3500, 3, 200, 40, 500, 0, 0, 90, 0, "automation policy and target not verified - fill in"),
                F("TradeDay", "EOD", 150, unv, 0, 4000, 0, 150, 0, 0, 0, 0, 0, 0, 0, 0, 0, "third-party bots banned, own-built tool unclear - confirm"),
                F("Topstep", "Combine", 50, ban, 3000, 2000, 0, 50, 2000, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("Topstep", "Combine", 150, ban, 9000, 4500, 0, 150, 5000, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("Apex", "EOD", 50, ban, 3000, 2000, 1000, 100, 0, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("Apex", "EOD", 150, ban, 9000, 5000, 0, 170, 0, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("TPT", "Standard", 50, ban, 3000, 2000, 0, 60, 0, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("TPT", "Standard", 150, ban, 9000, 4500, 0, 150, 0, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("Alpha", "Standard", 50, ban, 0, 2000, 1000, 50, 0, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("Alpha", "Standard", 150, ban, 0, 4500, 3000, 150, 0, 0, 0, 0, 0, 0, 0, 0, 0, bn),
                F("Earn2Trade", "Gauntlet", 150, ban, 0, 4500, 3300, 150, 0, 0, 0, 0, 0, 0, 0, 0, 0, bn)
            };
            foreach (PXFirm x in all) { SetEvalRules(x); SetEngineRules(x); MarkConfirmed(x); }
            return all;
        }

        // Eval consistency and minimum days by plan (third-party summaries, 2026-12-20; confirm on the firm's site).
        static void SetEvalRules(PXFirm x)
        {
            string k = (x.Company + " " + x.Plan).Trim();
            double c = 0; int d = 0;
            switch (k)
            {
                case "Lucid Flex": c = 40; break;
                case "Lucid Pro": c = 0; break;          // firm site 2026-12-23: no eval consistency rule
                case "MFFU Rapid EOD": c = 30; d = 4; break;
                case "Tradeify Select Flex": c = 40; d = 3; break;
                case "MFFU Rapid": c = 50; d = 2; break;
                case "MFFU Pro": c = 50; d = 2; break;
                case "MFFU Builder": d = 1; break;
                case "FundedNext Flex": c = 40; break;
                case "FTMO Pro": c = 50; break;
                case "FTMO Growth": c = 40; break;
            }
            x.EvalConsistencyPct = c; x.EvalMinDays = d;
        }

        // Floor lock level, floor after payout, funded drawdown type and funded contract scaling (firm sites, 2026-12-23).
        static void SetEngineRules(PXFirm x)
        {
            string co = x.Company ?? "", k = (co + " " + x.Plan).Trim();
            x.LockAbove = (co == "Lucid" || co == "Tradeify" || co == "MFFU" || co == "FundedNext") ? 100 : 0;
            x.PayoutLocksFloor = k == "Lucid Flex" || k == "FundedNext Flex" || k == "MFFU Pro" || k == "MFFU Builder";
            x.FundedDrawdownType = k == "MFFU Rapid" ? "Trailing" : "";
            string sc = "";
            if (k == "Lucid Flex")
                sc = x.SizeK == 25 ? "10;1000:20" : x.SizeK == 50 ? "20;1000:30;2000:40" : x.SizeK == 100 ? "30;1000:40;2000:50;3000:60" : x.SizeK == 150 ? "40;1000:50;2000:60;3000:80;4500:100" : "";
            else if (k == "Tradeify Select Flex")
                sc = x.SizeK == 25 ? "10;1500:20" : x.SizeK == 50 ? "20;1500:30;2000:40" : "";
            x.FundedScaling = sc;
        }

        // Rows whose values were checked on the firm's own site (2026-12-23).
        static void MarkConfirmed(PXFirm x)
        {
            string k = ((x.Company ?? "") + " " + x.Plan).Trim();
            string[] ok = { "Lucid Flex", "Tradeify Select Flex", "Tradeify Growth Gauntlet", "MFFU Rapid", "MFFU Rapid EOD", "MFFU Pro", "MFFU Builder",
                            "FundedNext Flex", "FundedNext Rapid Pro", "FundedNext Rapid Daily", "FTMO Pro" };
            if (ok.Contains(k) && x.RulesVerified.StartsWith("2026-12-20 third-party; "))
                x.RulesVerified = "2026-12-23 firm site; " + x.RulesVerified.Substring("2026-12-20 third-party; ".Length);
        }

        // Built-in values that changed on 2026-12-23: { row, field, old value, new value }. A saved row is only changed
        // where it still holds the old built-in value, so anything you edited yourself is kept.
        static readonly object[][] FirmFix20261223 =
        {
            new object[] { "Tradeify Select Flex 25K", "EvalFee", 0, 109 },
            new object[] { "Tradeify Select Flex 50K", "EvalFee", 0, 174 },
            new object[] { "Tradeify Select Flex 100K", "EvalFee", 0, 265 },
            new object[] { "Tradeify Select Flex 150K", "EvalFee", 0, 369 },
            new object[] { "MFFU Rapid 25K", "MaxContracts", 30, 20 },
            new object[] { "MFFU Rapid 25K", "BufferAbove", 0, 1100 },
            new object[] { "MFFU Rapid 50K", "MaxContracts", 50, 30 },
            new object[] { "MFFU Rapid 50K", "BufferAbove", 0, 2100 },
            new object[] { "MFFU Rapid 100K", "MaxContracts", 80, 60 },
            new object[] { "MFFU Rapid 100K", "BufferAbove", 0, 3100 },
            new object[] { "MFFU Rapid 150K", "MaxContracts", 100, 80 },
            new object[] { "MFFU Rapid 150K", "BufferAbove", 0, 4600 },
            new object[] { "MFFU Pro 50K", "BufferAbove", 0, 2100 },
            new object[] { "MFFU Pro 100K", "BufferAbove", 0, 3100 },
            new object[] { "MFFU Pro 150K", "BufferAbove", 0, 4600 },
            new object[] { "MFFU Builder 25K", "BufferAbove", 0, 1100 },
            new object[] { "MFFU Builder 50K", "BufferAbove", 0, 2100 },
            new object[] { "MFFU Builder 100K", "BufferAbove", 0, 3100 },
            new object[] { "MFFU Builder 150K", "PayoutCap", 4500, 3500 },
            new object[] { "MFFU Builder 150K", "BufferAbove", 0, 4600 },
            new object[] { "FundedNext Flex 50K", "EvalFee", 0, 74.99 },
            new object[] { "FundedNext Flex 100K", "EvalFee", 0, 144.99 },
            new object[] { "FundedNext Flex 150K", "EvalFee", 0, 259.99 },
            new object[] { "FundedNext Rapid Pro 25K", "EvalFee", 0, 64.99 },
            new object[] { "FundedNext Rapid Pro 50K", "EvalFee", 0, 149.99 },
            new object[] { "FundedNext Rapid Pro 100K", "EvalFee", 0, 249.99 },
            new object[] { "FundedNext Rapid Daily 25K", "EvalFee", 0, 64.99 },
            new object[] { "FundedNext Rapid Daily 50K", "EvalFee", 0, 149.99 },
            new object[] { "FundedNext Rapid Daily 100K", "EvalFee", 0, 249.99 },
            new object[] { "FTMO Pro 50K", "EvalFee", 0, 139 },
            new object[] { "FTMO Pro 100K", "EvalFee", 0, 199 },
            new object[] { "FTMO Pro 150K", "EvalFee", 0, 269 },
            new object[] { "FTMO Growth 50K", "EvalFee", 0, 119 },
            new object[] { "FTMO Growth 100K", "MaxDrawdown", 3500, 3000 },
            new object[] { "FTMO Growth 100K", "EvalFee", 0, 169 },
            new object[] { "FTMO Growth 150K", "MaxDrawdown", 5000, 4500 },
            new object[] { "FTMO Growth 150K", "EvalFee", 0, 229 },
        };

        static void MigrateFirmsV132()
        {
            var defs = DefaultFirms().ToDictionary(x => x.Firm);
            foreach (object[] fx in FirmFix20261223)
            {
                PXFirm ex = Firms.FirstOrDefault(x => x.Firm == (string)fx[0]);
                if (ex == null) continue;
                var pr = typeof(PXFirm).GetProperty((string)fx[1]);
                double cur = Convert.ToDouble(pr.GetValue(ex, null)), oldV = Convert.ToDouble(fx[2]), newV = Convert.ToDouble(fx[3]);
                if (Math.Abs(cur - oldV) > 0.001) continue;
                if (pr.PropertyType == typeof(int)) pr.SetValue(ex, (int)Math.Round(newV), null); else pr.SetValue(ex, newV, null);
            }
            foreach (PXFirm ex in Firms)
            {
                PXFirm d;
                if (!defs.TryGetValue(ex.Firm, out d)) continue;
                // new columns: fill from the built-in rules
                ex.LockAbove = d.LockAbove; ex.PayoutLocksFloor = d.PayoutLocksFloor;
                if (string.IsNullOrEmpty(ex.FundedDrawdownType)) ex.FundedDrawdownType = d.FundedDrawdownType;
                if (string.IsNullOrEmpty(ex.FundedScaling)) ex.FundedScaling = d.FundedScaling;
                if (ex.Firm.StartsWith("Lucid Pro ") && ex.EvalConsistencyPct == 40) ex.EvalConsistencyPct = 0;
                if (ex.Firm.StartsWith("Tradeify ") && ex.Automation == "Allowed") ex.Automation = d.Automation;
                if ((ex.RulesVerified ?? "").StartsWith("2026-12-20 third-party")) ex.RulesVerified = d.RulesVerified;   // built-in note, not yours
            }
        }

        // v10 and older firm names -> v11 names (company + plan + size).
        static readonly string[][] FirmRename =
        {
            new[] { "Lucid 25K", "Lucid Flex 25K" }, new[] { "Lucid 50K", "Lucid Flex 50K" }, new[] { "Lucid 150K", "Lucid Flex 150K" },
            new[] { "Tradeify 25K", "Tradeify Select Flex 25K" }, new[] { "Tradeify 50K", "Tradeify Select Flex 50K" }, new[] { "Tradeify 150K", "Tradeify Select Flex 150K" },
            new[] { "MFFU 50K", "MFFU Pro 50K" }, new[] { "MFFU 150K", "MFFU Pro 150K" },
            new[] { "FundedNext 50K", "FundedNext Flex 50K" }, new[] { "FundedNext 150K", "FundedNext Flex 150K" },
            new[] { "FTMO 50K", "FTMO Growth 50K" }, new[] { "FTMO 150K", "FTMO Growth 150K" },
            new[] { "E8 50K", "E8 Signature 50K" }, new[] { "E8 150K", "E8 Signature 150K" }, new[] { "FFF 150K", "FFF Prime 150K" },
            new[] { "TradeDay 150K", "TradeDay EOD 150K" }, new[] { "Topstep 50K", "Topstep Combine 50K" }, new[] { "Topstep 150K", "Topstep Combine 150K" },
            new[] { "Apex 50K", "Apex EOD 50K" }, new[] { "Apex 150K", "Apex EOD 150K" }, new[] { "TPT 50K", "TPT Standard 50K" }, new[] { "TPT 150K", "TPT Standard 150K" },
            new[] { "Alpha 50K", "Alpha Standard 50K" }, new[] { "Alpha 150K", "Alpha Standard 150K" }, new[] { "Earn2Trade 150K", "Earn2Trade Gauntlet 150K" }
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

        static List<PXProfile> DefaultProfiles()
        {
            // RR 1.25 at 25K and 2.0 at 150K are the user's figures; 50K/100K interpolated.
            var l = new List<PXProfile>();
            double[] rr = { 1.25, 1.5, 1.75, 2.0 };
            int[] sz = { 25, 50, 100, 150 };
            for (int i = 0; i < 4; i++)
            {
                l.Add(new PXProfile { State = "Eval", SizeK = sz[i], StopPts = 25, Rr = rr[i], RiskPct = 0.10 });
                l.Add(new PXProfile { State = "Funded", SizeK = sz[i], StopPts = 25, Rr = rr[i], RiskPct = 0.05 });
            }
            return l;
        }

        public static void SaveAll()
        {
            lock (Gate)
            {
                PXCsv.Save("Firms.csv", Firms);
                PXCsv.Save("Accounts.csv", Accounts);
                PXCsv.Save("RiskProfiles.csv", Profiles);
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
            { "Strategy", new[] { "2 Strategy", "Practice = placeholder signals for testing | FairValue = JJ-style setup | NoiseArea = noise-area breakout every half hour 10:00-15:30 | FairValue+NoiseArea = both." } },
            { "NoiseStopK", new[] { "2 Strategy", "NoiseArea: stop = this x the 14-day average 9:30-16:00 range (0.15 tested)." } },
            { "NoiseRR", new[] { "2 Strategy", "NoiseArea: target = this x stop (2.5 tested). NoiseArea always uses its own stop and RR; the stage row still sets the risk $." } },
            { "TradeMode", new[] { "2 Strategy", "Overlap = each signal to one account, trades may overlap | Sequential = one trade at a time | Parallel = one signal to several accounts." } },
            { "PracticeEveryMin", new[] { "2 Strategy", "Practice: one signal every N minutes (15 = about 25 a day)." } },
            { "PracticeStart", new[] { "2 Strategy", "Practice: first signal time, New York HHmmss." } },
            { "PracticeEnd", new[] { "2 Strategy", "Practice: last signal time, New York HHmmss." } },
            { "PracticeFlatten", new[] { "2 Strategy", "Practice / test trades still open are closed at this time (New York HHmmss)." } },
            { "UseStrategyStop", new[] { "2 Strategy", "true = use the strategy's stop distance, false = the Risk & RR row's stop." } },
            { "MinBodyAtr", new[] { "2 Strategy", "FairValue: displacement candle body must be at least this x ATR(14)." } },
            { "BosLookback", new[] { "2 Strategy", "FairValue: bars looked back for the break of structure." } },
            { "MinExtensionPoints", new[] { "2 Strategy", "FairValue: reversion only when price is this many points from fair value." } },
            { "SignalCooldownBars", new[] { "2 Strategy", "Overlap: ignore new signals for this many bars after one is taken." } },
            { "OneReversionPerSession", new[] { "2 Strategy", "FairValue: only one reversion per session." } },
            { "MaxEntriesPerBar", new[] { "2 Strategy", "Parallel mode only: max accounts entering on one signal." } },
            { "EvalConsistencyGuard", new[] { "4 Safety", "Evals with a consistency rule: no new entries for the day once today's profit nears the biggest day the rule allows." } },
            { "EvalDayCapPct", new[] { "4 Safety", "How close to that biggest allowed day to stop (0.9 = 90%)." } },
            { "EvalNearTargetPct", new[] { "3 Risk stages", "Eval profit at or above this share of the target = EVAL_NEAR_TARGET." } },
            { "FundedNearPayoutPct", new[] { "3 Risk stages", "Funded profit at or above this share of the payout goal = FUNDED_NEAR_PAYOUT." } },
            { "LowBufferPct", new[] { "3 Risk stages", "Buffer below this share of max drawdown = LOW_BUFFER stage." } },
            { "MaxRiskPctOfBuffer", new[] { "4 Safety", "Never risk more than this share of the buffer on one trade." } },
            { "MinOneContract", new[] { "4 Safety", "Trade 1 contract when the rule's risk is below one contract but it still fits under the caps." } },
            { "LastContractPctOfBuffer", new[] { "4 Safety", "With MinOneContract: 1 contract is allowed while its risk is under this share of the buffer, so a low account takes a last trade instead of sitting stuck. Set it equal to MaxRiskPctOfBuffer for the old behaviour." } },
            { "RaiseToWinDayMin", new[] { "4 Safety", "Funded: size up so a win counts as a winning day, if it fits under the caps." } },
            { "MaxTotalContracts", new[] { "4 Safety", "Cap on open contracts across all accounts (0 = off)." } },
            { "HedgeGuard", new[] { "4 Safety", "Firm = skip an entry that is opposite to a position or working entry in the same product group on another account at the same company. All = at any firm. Off = no check." } },
            { "HedgeCrossFirm", new[] { "4 Safety", "With HedgeGuard=Firm: companies whose rules also ban hedging against your accounts at other firms, ; separated (Lucid does)." } },
            { "DailyLossGuardPct", new[] { "4 Safety", "Stop an account for the day at this share of the firm's daily loss limit." } },
            { "MarketClosures", new[] { "5 Monitoring", "Holiday closures / early closes, New York time, format yyyy-MM-dd HH:mm>yyyy-MM-dd HH:mm; separated by ;. Trades are closed 5 min before an early close; the status light knows the market is shut." } },
            { "HeartbeatMinutes", new[] { "4 Safety", "Status turns red if no new bar arrives for this long while the market is open." } },
            { "AllowTestOnNonSim", new[] { "4 Safety", "true lets the Test buttons trade accounts without 'Sim' in the name." } },
            { "ExpectedWinRate", new[] { "5 Monitoring", "Win rate the edge-decay alarm expects. auto = worked out from each trade's RR so the expected result is ExpectedEdgeR; or a fixed number such as 0.31." } },
            { "ExpectedEdgeR", new[] { "5 Monitoring", "Expected average result per FairValue trade in R, used when ExpectedWinRate is auto (backtest: about +0.11R)." } },
            { "DecayWindow", new[] { "5 Monitoring", "Number of recent trades the edge-decay alarm looks at." } },
            { "DecayZ", new[] { "5 Monitoring", "Pause when live results are this many standard errors below expected." } },
            { "AutoPause", new[] { "5 Monitoring", "true = the edge-decay alarm pauses new entries." } },
            { "CircuitBreakerLoss", new[] { "5 Monitoring", "Pause if ledger net over CircuitBreakerDays is below minus this (0 = off)." } },
            { "CircuitBreakerDays", new[] { "5 Monitoring", "Days the circuit breaker looks back." } },
            { "MaxUnrecoveredPerFirm", new[] { "5 Monitoring", "Warn when fees minus payouts at one firm passes this (0 = off)." } }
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
                    foreach (string f in new[] { "Accounts.csv", "Firms.csv", "RiskRules.csv", "RiskProfiles.csv", "Goals.csv", "Sessions.csv", "Settings.csv" })
                    {
                        string src = Path.Combine(backup, f);
                        if (File.Exists(src)) File.Copy(src, Path.Combine(dir, f));
                    }
                }
                Firms = new List<PXFirm>(); Accounts = new List<PXAccount>(); Profiles = new List<PXProfile>(); Rules = new List<PXRiskRule>();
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
            lock (Gate) { return Firms.FirstOrDefault(f => f.Firm.Equals(name, StringComparison.OrdinalIgnoreCase)); }
        }

        public static PXProfile FindProfile(string state, int sizeK)
        {
            lock (Gate)
            {
                PXProfile best = null;
                foreach (PXProfile p in Profiles)
                {
                    if (!p.State.Equals(state, StringComparison.OrdinalIgnoreCase)) continue;
                    if (best == null || Math.Abs(p.SizeK - sizeK) < Math.Abs(best.SizeK - sizeK)) best = p;
                }
                return best;
            }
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
    }
    #endregion

    #region Stats (edge decay, circuit breaker, firm exposure)
    public static class PXStats
    {
        // z-score of live mean R versus expected mean R. Negative = live edge worse than expected.
        public static void Decay(out int n, out double z)
        {
            List<PXTrade> tr;
            int window = PXStore.I("DecayWindow", 100);
            // only real strategy trades (not Practice, Test or adopted positions)
            lock (PXStore.Gate) { tr = PXStore.Trades.Where(t => t.Strategy == "FairValue").ToList(); }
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

    #region Pre-purchase calculator (Monte Carlo)
    public static class PXCalc
    {
        // One account, one trade per day. Returns true if goal reached before drawdown breach / 60 days.
        static bool Run(PXFirm f, PXProfile p, double start, double goal, double pv, double winRate, Random rng, out int days)
        {
            double eq = start, peak = start;
            days = 0;
            while (days < 60)
            {
                days++;
                double floor = f.DrawdownType.Equals("Static", StringComparison.OrdinalIgnoreCase)
                    ? start - f.MaxDrawdown : Math.Min(peak - f.MaxDrawdown, start);
                double buffer = eq - floor;
                if (buffer <= 0) return false;
                double risk = buffer * p.RiskPct;
                if (f.DailyLossLimit > 0) risk = Math.Min(risk, f.DailyLossLimit * 0.5);
                int qty = (int)Math.Floor(risk / (p.StopPts * pv));
                qty = Math.Min(qty, f.MaxContracts);
                if (qty < 1) continue;
                bool win = rng.NextDouble() < winRate;
                eq += win ? qty * p.StopPts * p.Rr * pv : -qty * p.StopPts * pv;
                if (eq <= floor) return false;
                if (eq > peak) peak = eq;
                if (eq - start >= goal) return true;
            }
            return false;
        }

        public static string Simulate(PXFirm f, int sizeK, double evalTarget, double payoutThr, double winRate,
                                      double costPerAttempt, double split, int sims)
        {
            PXProfile pe = PXRisk.AsProfile("EVAL_START", sizeK);
            PXProfile pf = PXRisk.AsProfile("FUNDED_BUILDING", sizeK);
            if (pe == null || pf == null) return "Missing EVAL_START / FUNDED_BUILDING rows on the Risk & RR tab.";
            double pv = 2.0;                                  // MNQ $ per point
            double start = sizeK * 1000.0;
            double thr = payoutThr;
            if (f.PayoutCap > 0 && (thr <= 0 || thr > f.PayoutCap)) thr = f.PayoutCap;
            if (thr <= 0) thr = evalTarget;
            var rng = new Random();
            int pass = 0, payout = 0; double passDays = 0;
            for (int s = 0; s < sims; s++)
            {
                int d;
                if (!Run(f, pe, start, evalTarget, pv, winRate, rng, out d)) continue;
                pass++; passDays += d;
                int d2;
                if (Run(f, pf, start, thr, pv, winRate, rng, out d2)) payout++;
            }
            double passRate = (double)pass / sims;
            double payoutGivenPass = pass > 0 ? (double)payout / pass : 0;
            double ev = passRate * payoutGivenPass * thr * split - costPerAttempt;
            return "Eval pass rate: " + (passRate * 100).ToString("F1") + "%   (avg " + (pass > 0 ? passDays / pass : 0).ToString("F1") + " trading days)\n" +
                   "Funded reaches first payout: " + (payoutGivenPass * 100).ToString("F1") + "% of passes\n" +
                   "Chance one attempt ends in a payout: " + (passRate * payoutGivenPass * 100).ToString("F1") + "%\n" +
                   "Expected payout per attempt: $" + (passRate * payoutGivenPass * thr * split).ToString("F0") + " vs cost $" + costPerAttempt.ToString("F0") + "\n" +
                   "Expected net per attempt: $" + ev.ToString("F0") + "   (first payout only, 1 trade/day)\n" +
                   "Inputs from you: win rate " + (winRate * 100).ToString("F0") + "%, profile RR " + pe.Rr + " eval / " + pf.Rr + " funded. " +
                   "Garbage in, garbage out: the win rate is the big unknown.";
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

        // Placeholder values for the practice month. RR 1.25 / 1.5 / 2.0 at 25K / 50K / 150K are your figures.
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
            double init = InitialBalance(a), lockLvl = init + f.LockAbove;
            if (DdType(a, f).Equals("Static", StringComparison.OrdinalIgnoreCase)) return init - f.MaxDrawdown;
            double floor = Math.Min(peak - f.MaxDrawdown, lockLvl);
            if (f.PayoutLocksFloor && a.PayoutsTaken >= 1 && "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase)) floor = Math.Max(floor, lockLvl);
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

        // Profit the account must make before the payout you want (per cycle).
        public static double PayoutGoal(PXAccount a, PXFirm f)
        {
            if (a.PayoutThreshold > 0) return a.PayoutThreshold;
            if (f == null) return 1000;
            // the buffer is an absolute balance (initial + buffer), the payout comes on top of it
            double want = f.PayoutCap > 0 ? f.PayoutCap : f.PayoutMin;
            double g = Math.Max(want, InitialBalance(a) + f.BufferAbove + want - a.StartBalance);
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

        public static PXRiskRule FindRule(string stage, int sizeK)
        {
            lock (PXStore.Gate)
            {
                PXRiskRule best = null;
                foreach (PXRiskRule r in PXStore.Rules)
                {
                    if (r.Stage == null || !r.Stage.Trim().Equals(stage, StringComparison.OrdinalIgnoreCase)) continue;
                    if (best == null || Math.Abs(r.SizeK - sizeK) < Math.Abs(best.SizeK - sizeK)) best = r;
                }
                if (best == null && stage != "EVAL_START" && stage != "FUNDED_BUILDING")
                    return FindRule(stage.StartsWith("FUNDED") ? "FUNDED_BUILDING" : "EVAL_START", sizeK);
                return best;
            }
        }

        // The full decision for one account: stage -> rule -> stop, RR, risk $, size. Used by the engine and by Preview.
        public static PXPlan Plan(PXAccount a, PXFirm f, double eq, double floor, double dayStart, double pv, double strategyStopPts)
        { return Plan(a, f, eq, floor, dayStart, pv, strategyStopPts, 0); }

        // forceRr > 0: the strategy sets its own stop (strategyStopPts) and RR (Noise area); the stage row still sets the risk $.
        public static PXPlan Plan(PXAccount a, PXFirm f, double eq, double floor, double dayStart, double pv, double strategyStopPts, double forceRr)
        {
            var p = new PXPlan { PointValue = pv };
            double remaining;
            string why;
            p.Stage = Stage(a, f, eq, floor, out why, out remaining);
            p.Why = why;
            p.Buffer = eq - floor;
            PXRiskRule r = FindRule(p.Stage, a.SizeK);
            if (r == null) { p.Note = "no Risk & RR rule for " + p.Stage; return p; }
            p.Rule = r.Stage + " " + r.SizeK + "K";
            p.StopPts = (PXStore.B("UseStrategyStop", false) && strategyStopPts > 0) ? strategyStopPts : r.StopPts;
            p.Rr = r.Rr;
            if (forceRr > 0 && strategyStopPts > 0) { p.StopPts = strategyStopPts; p.Rr = forceRr; }
            p.TgtPts = p.StopPts * p.Rr;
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
            // last-contract room: the old check (perContract <= hard = 50% of buffer) left an account stuck for good once its buffer
            // fell below 2x one contract's risk. Allow 1 contract up to LastContractPctOfBuffer, still inside the daily-loss room.
            double lastRoom = p.Buffer * Math.Max(PXStore.D("MaxRiskPctOfBuffer", 0.5), PXStore.D("LastContractPctOfBuffer", 0.9));
            if (f != null && f.DailyLossLimit > 0) lastRoom = Math.Min(lastRoom, (f.DailyLossLimit - Math.Max(0, dayStart - eq)) * 0.9);
            if (qty < 1 && PXStore.B("MinOneContract", true) && perContract <= hard)
            { qty = 1; p.Note = "1 contract minimum (rule risk $" + risk.ToString("F0") + " was below one contract)"; }
            else if (qty < 1 && PXStore.B("MinOneContract", true) && perContract <= lastRoom)
            { qty = 1; p.Note = "last contract: 1 contract risks $" + perContract.ToString("F0") + " of $" + p.Buffer.ToString("F0") + " buffer"; }
            if (r.MaxQty > 0) qty = Math.Min(qty, r.MaxQty);
            if (f != null && f.MaxContracts > 0) qty = Math.Min(qty, f.MaxContracts);
            if (f != null && "Funded".Equals(a.State, StringComparison.OrdinalIgnoreCase))
            {
                int sc = ScaledMax(f, dayStart - InitialBalance(a));
                if (sc > 0 && qty > sc) { qty = sc; p.Note = (p.Note.Length > 0 ? p.Note + "; " : "") + "funded size limit " + sc + " (scaling by end-of-day profit)"; }
            }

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

        // Shim for the pre-purchase calculator (it simulates with a % of buffer).
        public static PXProfile AsProfile(string stage, int sizeK)
        {
            PXRiskRule r = FindRule(stage, sizeK);
            if (r == null) return null;
            double pct = "Usd".Equals(r.RiskMode, StringComparison.OrdinalIgnoreCase) ? Math.Min(1.0, r.RiskValue / Math.Max(1, sizeK * 40.0)) : r.RiskValue;
            return new PXProfile { State = stage, SizeK = r.SizeK, StopPts = r.StopPts, Rr = r.Rr, RiskPct = pct };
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
    #region Noise area
    // =================================================================================
    // NOISE AREA (second signal source, docs/STRATEGY.md section 2). Zarattini, Aziz & Barbon (2024) "Beat the Market",
    // one account per signal. Pure logic: it is fed 1-minute bars (New York bar-END time) and says what to do.
    // Every half hour T = 10:00 ... 15:30 (entries until 15:30):
    //   move(T)  = mean over the last 14 sessions of |close at T / 9:30 open - 1|  (half days left out, need 8)
    //   range    = mean over the last 14 sessions of the 9:30-16:00 high - low      (same rule)
    //   top      = max(today's 9:30 open, yesterday's 16:00 close) x (1 + move(T)); bottom = min(...) x (1 - move(T))
    //   LONG when the T bar closes above top and VWAP; SHORT when below bottom and VWAP. Stop 0.15 x range, target 2.5 x stop.
    //   Exit a long at a later T if the bar closes below max(top, VWAP) (short: above min(bottom, VWAP)); close all at 16:00.
    // =================================================================================
    public class PXNoiseSignal
    {
        public DateTime Time;        // bar-end time (New York) of the signal bar
        public int Dir;              // +1 long, -1 short
        public double StopPts, Close, Vwap, Top, Bottom;
    }

    public class PXNoise
    {
        class Day
        {
            public DateTime Date; public string Contract = "";
            public bool Short = true; public double Range = double.NaN, Close = double.NaN;
            public double[] Move = new double[12];
        }

        public const int Grid0 = 600, GridStep = 30, GridN = 12;     // 10:00 ... 15:30 (minutes after midnight, bar-end)
        public int Lookback = 14, MinDays = 8;
        public double StopK = 0.15;
        public int LastEntry = 930;                                  // last entry at 15:30

        readonly List<Day> days = new List<Day>();
        DateTime curDate = DateTime.MinValue;
        string curContract = "";
        double open = double.NaN, hi = double.MinValue, lo = double.MaxValue, pv = 0, vol = 0;
        bool has571, has960;
        readonly double[] closeAt = new double[1441];
        readonly bool[] barAt = new bool[1441];
        // today's bands, set at the first bar after 9:30 once the open is known
        public double[] Top = new double[GridN], Bottom = new double[GridN];
        public double TodayRange = double.NaN;
        public bool TodayOk;                 // enough history and not a half day
        public double Vwap = double.NaN;
        public Func<DateTime, bool> IsHalfDay = d => false;   // half days: no trading (from the holiday calendar)

        static int Min(DateTime et) { return et.Hour * 60 + et.Minute; }
        public static DateTime TradingDate(DateTime et) { return et.Hour >= 18 ? et.Date.AddDays(1) : et.Date; }

        double Px(int m)
        {
            for (int q = m; q >= m - 5 && q >= 0; q--) if (barAt[q]) return closeAt[q];
            return double.NaN;
        }

        void FinishDay()
        {
            if (curDate == DateTime.MinValue) return;
            var d = new Day { Date = curDate, Contract = curContract };
            d.Short = !(has571 && has960);
            d.Close = Px(960);
            for (int n = 0; n < GridN; n++) d.Move[n] = d.Short ? double.NaN : Math.Abs(Px(Grid0 + n * GridStep) / open - 1);
            d.Range = d.Short ? double.NaN : hi - lo;
            days.Add(d);
            if (days.Count > 60) days.RemoveAt(0);
        }

        void StartDay(DateTime date, string contract)
        {
            curDate = date; curContract = contract;
            open = double.NaN; hi = double.MinValue; lo = double.MaxValue; pv = 0; vol = 0; has571 = has960 = false;
            Vwap = double.NaN; TodayOk = false; TodayRange = double.NaN;
            for (int i = 0; i < 1441; i++) { barAt[i] = false; closeAt[i] = 0; }
            for (int n = 0; n < GridN; n++) { Top[n] = double.NaN; Bottom[n] = double.NaN; }
        }

        // mean of the last Lookback values (NaN = left out), at least MinDays valid, else NaN
        double Mean(Func<Day, double> get)
        {
            double s = 0; int c = 0;
            for (int i = Math.Max(0, days.Count - Lookback); i < days.Count; i++) { double v = get(days[i]); if (!double.IsNaN(v)) { s += v; c++; } }
            return c >= MinDays ? s / c : double.NaN;
        }

        void SetBands()
        {
            Day prev = days.Count > 0 ? days[days.Count - 1] : null;
            double prevC = prev != null && prev.Contract == curContract ? prev.Close : double.NaN;   // no prior close across a roll
            double refHi = double.IsNaN(prevC) ? open : Math.Max(open, prevC), refLo = double.IsNaN(prevC) ? open : Math.Min(open, prevC);
            TodayRange = Mean(d => d.Range);
            bool any = false;
            for (int n = 0; n < GridN; n++)
            {
                int nn = n;
                double mv = Mean(d => d.Move[nn]);
                Top[n] = refHi * (1 + mv); Bottom[n] = refLo * (1 - mv);
                if (!double.IsNaN(mv)) any = true;
            }
            TodayOk = any && !double.IsNaN(TodayRange) && !IsHalfDay(curDate);
        }

        // Feed one 1-minute bar. Returns a signal if this bar is a half-hour bar outside the noise area.
        // exitLong / exitShort: at a half-hour bar, open noise trades in that direction should be closed.
        public PXNoiseSignal OnBar(DateTime etEnd, string contract, double o, double h, double l, double c, double v, out bool exitLong, out bool exitShort)
        {
            exitLong = exitShort = false;
            DateTime td = TradingDate(etEnd);
            if (td != curDate) { FinishDay(); StartDay(td, contract); }
            int m = Min(etEnd);
            if (etEnd.Hour >= 18) return null;                      // evening part of the trading day: nothing to do
            barAt[m] = true; closeAt[m] = c;
            if (m < 571 || m > 960) return null;
            if (m == 571) { open = o; has571 = true; SetBands(); }
            if (m == 960) has960 = true;
            if (h > hi) hi = h; if (l < lo) lo = l;
            pv += (h + l + c) / 3 * v; vol += v;
            Vwap = vol > 0 ? pv / vol : double.NaN;
            if (!has571 || m < Grid0 || m > Grid0 + (GridN - 1) * GridStep || (m - Grid0) % GridStep != 0) return null;
            int n = (m - Grid0) / GridStep;
            if (!TodayOk || double.IsNaN(Top[n])) return null;
            exitLong = c < Math.Max(Top[n], Vwap);
            exitShort = c > Math.Min(Bottom[n], Vwap);
            if (m > LastEntry) return null;
            int dir = c > Math.Max(Top[n], Vwap) ? 1 : c < Math.Min(Bottom[n], Vwap) ? -1 : 0;
            if (dir == 0) return null;
            return new PXNoiseSignal { Time = etEnd, Dir = dir, StopPts = StopK * TodayRange, Close = c, Vwap = Vwap, Top = Top[n], Bottom = Bottom[n] };
        }
    }
    #endregion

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
            double total = days.Values.Where(v => v > 0).Sum();
            var miss = new List<string>();
            if (f.WinDaysNeeded > 0 && win < f.WinDaysNeeded) miss.Add("win days " + win + "/" + f.WinDaysNeeded);
            if (profit <= 0) miss.Add("profit<=0");
            if (f.PayoutMin > 0 && profit < f.PayoutMin) miss.Add("profit " + profit.ToString("F0") + "<min " + f.PayoutMin.ToString("F0"));
            double aboveInit = equity - PXRisk.InitialBalance(a);
            if (f.BufferAbove > 0 && aboveInit < f.BufferAbove) miss.Add("buffer: balance $" + equity.ToString("F0") + " < $" + (PXRisk.InitialBalance(a) + f.BufferAbove).ToString("F0"));
            if (f.ConsistencyPct > 0 && profit > 0 && best > profit * f.ConsistencyPct / 100.0)
                miss.Add("best day " + best.ToString("F0") + ">" + f.ConsistencyPct.ToString("F0") + "% of profit");
            if (miss.Count > 0) { info = string.Join("; ", miss); return false; }
            maxReq = profit * (f.PayoutMaxPct > 0 ? f.PayoutMaxPct / 100.0 : 1.0);
            if (f.PayoutCap > 0) maxReq = Math.Min(maxReq, f.PayoutCap);
            if (f.BufferAbove > 0) maxReq = Math.Min(maxReq, aboveInit - f.BufferAbove);
            if (maxReq < Math.Max(1, f.PayoutMin)) { info = "could withdraw $" + Math.Max(0, maxReq).ToString("F0") + ", below the $" + f.PayoutMin.ToString("F0") + " minimum"; return false; }
            info = "ELIGIBLE up to " + maxReq.ToString("F0");
            return true;
        }
    }

    // =====================================================================================
    // HEDGE GUARD (v13.1)
    // Every shortlisted firm bans holding long on one of your accounts and short on another at the same time.
    // Lucid also counts correlated products (equities, metals, energies...) and accounts at other firms.
    // Before an entry the engine lists what every Accounts-tab account holds or is entering (positions,
    // working entry orders, U7 entries not yet filled) and asks Conflict() whether the new entry would be the
    // opposite side in the same product group. If it would, that account is skipped: in Overlap/Sequential the
    // signal goes to the next account in priority order, in Parallel the account just sits this signal out.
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
        public int TradesToday, Dir, Qty;
        public string SessionName = "";
        public Dictionary<string, int> TradesBySession = new Dictionary<string, int>();
        public Dictionary<string, int> RevBySession = new Dictionary<string, int>();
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
        HashSet<string> hooked = new HashSet<string>();
        static TimeZoneInfo etZone;

        // per-session market state (fair price + opening candle), reset at 18:00 ET trading-day rollover
        class SessState { public double Fair, OpenBody; public DateTime FairTime; public bool Set, Pending; public int OpenDir, Revs, Signals; }
        bool rearmNext;            // Sequential: skip the first bar after a trade closes (it contains the exit), then look for a fresh signal
        string Mode { get { return PXStore.S("TradeMode", "Overlap").Trim(); } }
        bool Sequential { get { return "Sequential".Equals(Mode, StringComparison.OrdinalIgnoreCase); } }
        bool Parallel { get { return "Parallel".Equals(Mode, StringComparison.OrdinalIgnoreCase); } }
        int lastSignalBar = -1000;
        bool AnyInTrade() { foreach (PXRuntime r in rt.Values) if (r.InTrade) return true; return false; }
        Dictionary<string, SessState> sess = new Dictionary<string, SessState>();
        DateTime curDate = DateTime.MinValue;
        readonly Random rng = new Random();

        public bool Running;
        public bool Paused;
        public string Status = "Stopped";
        public string PauseReason = "";
        public DateTime LastBarLocal = DateTime.MinValue, LastBarEt = DateTime.MinValue;
        public int SignalsToday, EntriesToday, ErrorsToday;
        public int HedgeSkipsToday;   // v13.1: entries skipped by the hedge guard today
        public string LastSignal = "none yet";
        DateTime planDate = DateTime.MinValue;
        static readonly PXSession practiceSess = new PXSession { Name = "PRACTICE", Enabled = true, FairBarTime = 0, EndTime = 235959, ReversionMinutes = 0 };
        PXNoise noise;
        StreamWriter noiseReplay;
        int noiseSeen;
        public static bool NoiseOn { get { return PXStore.S("Strategy", "Practice").IndexOf("Noise", StringComparison.OrdinalIgnoreCase) >= 0; } }
        public static bool FairValueOn { get { string x = PXStore.S("Strategy", "Practice"); return x.IndexOf("FairValue", StringComparison.OrdinalIgnoreCase) >= 0 || !(NoiseOn || IsPractice); } }
        static readonly PXSession noiseSess = new PXSession { Name = "NOISE", Enabled = true, FairBarTime = 93000, EndTime = 160000, ReversionMinutes = 0 };
        public string NoiseStatus = "";
        public static bool IsPractice { get { return "Practice".Equals(PXStore.S("Strategy", "Practice").Trim(), StringComparison.OrdinalIgnoreCase); } }

        static string AccountSig(PXAccount a)
        {
            return a.Enabled + "|" + a.State + "|" + a.StartBalance + "|" + a.PayoutsTaken + "|" + a.CycleStart + "|" + a.Firm + "|" + a.InitialBalance;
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
                SignalsToday = 0; EntriesToday = 0; ErrorsToday = 0; LastSignal = "none yet";

                // Noise area needs 14 valid sessions of history (about 25 calendar days); FairValue / Practice need only a few hours
                noise = null; noiseSeen = 0; NoiseStatus = "";
                if (NoiseOn && !IsPractice)
                {
                    noise = new PXNoise { StopK = PXStore.D("NoiseStopK", 0.15) };
                    noise.IsHalfDay = d => PXCal.EarlyClose(d) > 0 || PXCal.InClosure(d.AddHours(12));
                    try { noiseReplay = new StreamWriter(Path.Combine(PXStore.Dir, "noise_replay.csv"), false); noiseReplay.WriteLine("signal_bar_et,side,stop_points,signal_close,vwap,top,bottom"); } catch { noiseReplay = null; }
                    req = new BarsRequest(inst, DateTime.Now.AddDays(-40), DateTime.Now);
                }
                else req = new BarsRequest(inst, 400);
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
                if (noiseReplay != null) { try { noiseReplay.Close(); } catch { } noiseReplay = null; }
                if (noise != null) PXStore.Log("engine", "NOISE history: " + noiseSeen + " signals replayed from " + (b.Count > 0 ? ToEt(b.GetTime(0)).ToString("yyyy-MM-dd") : "-") + " -> noise_replay.csv; today " + (noise.TodayOk ? "ready" : "not ready (needs 8 full sessions, no half day)"));
                lastProcessed = b.Count - 2;
                if (b.Count > 1) { LastBarLocal = DateTime.Now; LastBarEt = ToEt(b.GetTime(b.Count - 2)); }
                foreach (PXRuntime x in rt.Values) RestoreState(x);
                seeded = true; Running = true;
                Status = "Running (" + inst.FullName + ", strategy " + PXStore.S("Strategy", "Practice") + ")";
            }
        }

        // Creates the runtime for one Accounts-tab row and connects it to its NinjaTrader account.
        PXRuntime AddRuntime(PXAccount a)
        {
            var r = new PXRuntime { Account = a.Account, Halted = !a.Enabled, Sig = AccountSig(a) };
            r.HaltReason = a.Enabled ? "" : "disabled";
            PXFirm fr = PXStore.FindFirm(a.Firm);
            if (a.Enabled && fr == null) { r.Halted = true; r.HaltReason = "no firm picked"; }
            if (a.Enabled && fr != null && "Banned".Equals(fr.Automation, StringComparison.OrdinalIgnoreCase))
            {
                r.Halted = true; r.HaltReason = "firm bans automation";
                PXStore.AddAction(2, "CHECK ACCOUNT", a.Account, a.Firm, "Not traded: " + a.Firm + " bans automation. Untick Enabled, or change the Firm in the Accounts tab.");
            }
            rt[a.Account] = r;
            Account ac = FindAccount(a.Account);
            if (ac == null) { r.Halted = true; r.HaltReason = "account not found in NinjaTrader"; return r; }
            accts[a.Account] = ac;
            if (hooked.Add(a.Account)) { ac.ExecutionUpdate += OnExec; ac.OrderUpdate += OnOrder; }
            LoadPeak(r, a);
            LoadDays(r, a);
            return r;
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
                    PXStore.Log(r.Account, "ADOPTED open position found at start");
                    PXStore.AddAction(1, "CHECK ACCOUNT", r.Account, "", "An open position was found when the add-on started. It will not add to it. Check in the Orders tab that it has a stop and a target; if not, close it by hand.");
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
                    if (!a.Enabled) { r.Halted = true; r.HaltReason = "disabled"; continue; }
                    PXFirm fr = PXStore.FindFirm(a.Firm);
                    if (fr == null) { r.Halted = true; r.HaltReason = "no firm picked"; continue; }
                    if ("Banned".Equals(fr.Automation, StringComparison.OrdinalIgnoreCase)) { r.Halted = true; r.HaltReason = "firm bans automation"; continue; }
                    if (!accts.ContainsKey(a.Account)) { Account ac = FindAccount(a.Account); if (ac == null) { r.Halted = true; r.HaltReason = "account not found in NinjaTrader"; continue; } accts[a.Account] = ac; if (hooked.Add(a.Account)) { ac.ExecutionUpdate += OnExec; ac.OrderUpdate += OnOrder; } }
                    r.Halted = false; r.HaltReason = ""; r.PayoutAlerted = false; r.PayoutInfo = "";
                    PXStore.Log(a.Account, "row changed by Save & apply: account released (" + sig + ")");
                }
                foreach (string name in rt.Keys.ToList())
                    if (!rows.Any(x => x.Account == name) && !rt[name].InTrade) rt.Remove(name);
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
                Running = false; seeded = false; Status = "Stopped";
            }
        }

        public void Kill()
        {
            lock (gate)
            {
                Paused = true; PauseReason = "KILL pressed";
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
            curDate = d; sess = new Dictionary<string, SessState>();
            SignalsToday = 0; EntriesToday = 0; ErrorsToday = 0; HedgeSkipsToday = 0;
            foreach (PXRuntime r in rt.Values)
            {
                r.TradesToday = 0; r.TradesBySession.Clear(); r.RevBySession.Clear();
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
            // Practice / test trades are closed at PracticeFlatten (day session only, so a test trade placed in the evening is not closed at once)
            if (live && t >= PXStore.I("PracticeFlatten", 155500) && t < 180000) { FlattenSession("PRACTICE"); FlattenSession("ADOPTED"); }
            if (IsPractice) { if (live) Practice(b, i, et, t); return; }
            if (noise != null) Noise(b, i, et, t, live);
            if (!FairValueOn) return;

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
                if (!live || !st.Set || st.OpenDir == 0) continue;
                if (t >= s.EndTime) { FlattenSession(s.Name); continue; }
                if (t < s.FairBarTime || Paused) continue;

                if (Sequential)
                {
                    // one trade at a time across ALL accounts: no new signal while any account is in a trade
                    if (AnyInTrade()) { rearmNext = true; continue; }
                    if (rearmNext) { rearmNext = false; continue; }
                }

                bool isRev;
                int sig = GetSignal(b, i, et, s, st, out isRev);
                if (sig != 0 && isRev && !Parallel && PXStore.B("OneReversionPerSession", true) && st.Revs >= 1) sig = 0;
                if (sig != 0 && !Parallel && !Sequential && i - lastSignalBar <= PXStore.I("SignalCooldownBars", 2)) sig = 0;
                if (sig != 0)
                {
                    SignalsToday++; LastSignal = et.ToString("HH:mm") + " " + s.Name + " " + (sig > 0 ? "LONG" : "SHORT") + (isRev ? " reversion" : " continuation");
                    bool took = Parallel ? TryEntriesParallel(s, st, sig, isRev, et) : TryOne(s, st, sig, isRev, et, 0);
                    if (took) { st.Signals++; if (isRev) st.Revs++; lastSignalBar = i; }
                    else LastSignal += " (no account took it)";
                }
            }
        }

        // =================================================================================
        // NOISE AREA source (docs/STRATEGY.md section 2): every bar feeds PXNoise; at each half hour it may give a signal
        // (one account takes it, own stop and RR) and closes NOISE trades whose side has fallen back inside the noise area.
        // =================================================================================
        void Noise(Bars b, int i, DateTime et, int t, bool live)
        {
            bool exitLong, exitShort;
            PXNoiseSignal sig = noise.OnBar(et, inst.FullName, b.GetOpen(i), b.GetHigh(i), b.GetLow(i), b.GetClose(i), b.GetVolume(i), out exitLong, out exitShort);
            NoiseStatus = noise.TodayOk ? "ready, stop " + (noise.StopK * noise.TodayRange).ToString("F1") + " pts" : "not ready today (needs 8 full sessions in the last 14; no half days)";
            if (sig != null)
            {
                noiseSeen++;
                if (noiseReplay != null)
                    try
                    {
                        var ci = CultureInfo.InvariantCulture;
                        noiseReplay.WriteLine(sig.Time.ToString("yyyy-MM-dd HH:mm", ci) + "," + (sig.Dir > 0 ? "LONG" : "SHORT") + "," + sig.StopPts.ToString("F2", ci) + "," +
                            sig.Close.ToString("F2", ci) + "," + sig.Vwap.ToString("F2", ci) + "," + sig.Top.ToString("F2", ci) + "," + sig.Bottom.ToString("F2", ci));
                    }
                    catch { }
            }
            if (!live) return;
            if (t >= 160000 && t < 180000) { FlattenSession("NOISE"); return; }
            // trailing exit first (a trade opened on this bar's signal is checked from the next half hour on)
            if (exitLong || exitShort)
                foreach (KeyValuePair<string, Account> kv in accts)
                {
                    PXRuntime r;
                    if (!rt.TryGetValue(kv.Key, out r) || !r.InTrade || r.SessionName != "NOISE" || !r.ExitsPlaced) continue;
                    if ((r.Dir > 0 && exitLong) || (r.Dir < 0 && exitShort))
                    {
                        PXStore.Log(r.Account, "NOISE exit: " + (r.Dir > 0 ? "long" : "short") + " back inside the noise area at " + et.ToString("HH:mm"));
                        try { FlatAcct(kv.Value); } catch { }
                    }
                }
            if (sig == null || Paused) return;
            SignalsToday++;
            LastSignal = et.ToString("HH:mm") + " NOISE " + (sig.Dir > 0 ? "LONG" : "SHORT") + " (stop " + sig.StopPts.ToString("F1") + " pts)";
            PXStore.Log("engine", "NOISE signal " + LastSignal + " close " + sig.Close + " vwap " + sig.Vwap.ToString("F2") + " band " + sig.Bottom.ToString("F2") + "/" + sig.Top.ToString("F2"));
            var nst = new SessState { FairTime = et.Date.AddHours(9).AddMinutes(30), Set = true, OpenDir = sig.Dir };
            double stop = Math.Round(sig.StopPts * 4) / 4.0;
            if (!TryOne(noiseSess, nst, sig.Dir, false, et, stop)) LastSignal += " (no account took it)";
        }

        // =================================================================================
        // PRACTICE STRATEGY (placeholder, NOT an edge): one signal every PracticeEveryMin minutes inside the
        // practice window, direction = close vs 20-bar average, stop suggestion = 2 x ATR(14).
        // Its only job is to make about 25 trades a day so the whole workflow (risk by stage, payouts,
        // breaches, To-Do, goals) gets exercised on sim accounts. Each signal goes to ONE account.
        // =================================================================================
        void Practice(Bars b, int i, DateTime et, int t)
        {
            int start = PXStore.I("PracticeStart", 93500), end = PXStore.I("PracticeEnd", 155000), flat = PXStore.I("PracticeFlatten", 155500);
            int early = PXCal.EarlyClose(et);
            if (early > 0) { end = Math.Min(end, PXCal.Minus(early, 20)); flat = Math.Min(flat, PXCal.Minus(early, 5)); }
            if (t >= flat) { FlattenSession("PRACTICE"); return; }
            if (Paused || t < start || t > end) return;
            int every = Math.Max(1, PXStore.I("PracticeEveryMin", 15));
            if ((et.Hour * 60 + et.Minute) % every != 0) return;
            if (i < 25) return;
            double sum = 0; for (int k = i - 19; k <= i; k++) sum += b.GetClose(k);
            double avg = sum / 20.0, c = b.GetClose(i);
            int dir = c >= avg ? 1 : -1;
            double atr = 0;
            for (int k = i - 13; k <= i; k++)
            {
                double h = b.GetHigh(k), l = b.GetLow(k), pc = b.GetClose(k - 1);
                atr += Math.Max(h - l, Math.Max(Math.Abs(h - pc), Math.Abs(l - pc)));
            }
            atr /= 14.0;
            double stratStop = Math.Max(4, Math.Round(2 * atr * 4) / 4.0);
            SignalsToday++;
            LastSignal = et.ToString("HH:mm") + " PRACTICE " + (dir > 0 ? "LONG" : "SHORT") + " (strategy stop " + stratStop + ")";
            var pst = new SessState { FairTime = et.Date.AddHours(start / 10000).AddMinutes((start / 100) % 100), Set = true, OpenDir = dir };
            if (!TryOne(practiceSess, pst, dir, false, et, stratStop)) LastSignal += " (no account took it)";
        }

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
            if (name == "PRACTICE") return true;
            string list = string.IsNullOrWhiteSpace(a.Sessions) ? "NY" : a.Sessions;
            if (name == "NOISE") return TradesSession(a, "NY") || list.IndexOf("NOISE", StringComparison.OrdinalIgnoreCase) >= 0;   // a New York day-session source
            if (list.Trim().Equals("ALL", StringComparison.OrdinalIgnoreCase)) return true;
            foreach (string x in list.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries))
                if (x.Trim().Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // ---------------- entries (each account independent; concentration capped)
        // Sequential: the signal goes to exactly ONE account, the next in priority that still has a trade left today.
        // Order: Priority column (1, 2, 3 ... then 0 = unnumbered), then fewest trades today, then Funded before Eval, then random.
        bool TryOne(PXSession s, SessState st, int sig, bool isRev, DateTime et, double stratStop)
        {
            var elig = new List<KeyValuePair<PXRuntime, PXAccount>>();
            foreach (PXRuntime r in rt.Values)
            {
                if (r.Halted || r.HaltedToday || r.InTrade || r.Offline) continue;
                PXAccount a = AccountRow(r.Account);
                if (a == null || !a.Enabled || !TradesSession(a, s.Name)) continue;
                if (r.TradesToday >= a.MaxTradesPerDay) continue;
                if (GetN(r.TradesBySession, s.Name) >= a.MaxTradesPerSession) continue;
                if ((et - st.FairTime).TotalMinutes < a.StartOffsetMin) continue;
                elig.Add(new KeyValuePair<PXRuntime, PXAccount>(r, a));
            }
            if (elig.Count == 0) { PXStore.Log("engine", "SIGNAL [" + s.Name + "] no account left to take it"); return false; }
            var ordered = elig
                .OrderBy(x => x.Value.Priority > 0 ? x.Value.Priority : int.MaxValue)
                .ThenBy(x => x.Key.TradesToday)
                .ThenBy(x => "Funded".Equals(x.Value.State, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(x => rng.Next()).ToList();
            int maxTotal = PXStore.I("MaxTotalContracts", 0);
            foreach (var x in ordered)
                if (Enter(x.Key, s, sig, isRev, maxTotal, 0, stratStop) > 0) return true;   // first account that can size it takes it
            return false;
        }

        bool TryEntriesParallel(PXSession s, SessState st, int sig, bool isRev, DateTime et)
        {
            var elig = new List<PXRuntime>();
            int totalOpen = 0;
            foreach (PXRuntime r in rt.Values) if (r.InTrade) totalOpen += r.Qty;

            foreach (PXRuntime r in rt.Values)
            {
                if (r.Halted || r.HaltedToday || r.InTrade || r.Offline) continue;
                PXAccount a = AccountRow(r.Account);
                if (a == null || !a.Enabled || !TradesSession(a, s.Name)) continue;
                if (r.TradesToday >= a.MaxTradesPerDay) continue;
                if (GetN(r.TradesBySession, s.Name) >= a.MaxTradesPerSession) continue;
                if (isRev && GetN(r.RevBySession, s.Name) >= 1) continue;
                if ((et - st.FairTime).TotalMinutes < a.StartOffsetMin) continue;
                elig.Add(r);
            }
            // random order so the same accounts do not always go first
            elig = elig.OrderBy(x => rng.Next()).ToList();
            int cap = Math.Max(1, PXStore.I("MaxEntriesPerBar", 3));
            int maxTotal = PXStore.I("MaxTotalContracts", 0);
            int entered = 0;
            foreach (PXRuntime r in elig)
            {
                if (entered >= cap) break;
                int q = Enter(r, s, sig, isRev, maxTotal, totalOpen, 0);
                if (q > 0) { entered++; totalOpen += q; }
            }
            return entered > 0;
        }

        // ---------------- hedge guard (v13.1)
        // Returns why the entry is blocked, or null when it may go ahead.
        string HedgeBlock(PXAccount a, PXFirm f, int sig)
        {
            string scope = PXStore.S("HedgeGuard", "Firm").Trim();
            if (scope.Equals("Off", StringComparison.OrdinalIgnoreCase)) return null;
            string cross = PXStore.S("HedgeCrossFirm", "Lucid");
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

        int Enter(PXRuntime r, PXSession s, int sig, bool isRev, int maxTotal, int totalOpen, double stratStop, bool test = false)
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
            PXPlan plan = PXRisk.Plan(a, f, r.Equity, r.Floor, r.DayStart, pv, stratStop, s.Name == "NOISE" ? PXStore.D("NoiseRR", 2.5) : 0);
            int qty = plan.Qty;
            if (maxTotal > 0) qty = Math.Min(qty, maxTotal - totalOpen);
            if (qty < 1)
            {
                PXStore.Log(r.Account, "SKIP [" + plan.Stage + "] " + plan.Note + " buffer=" + buffer.ToString("F0"));
                if (s.Name != "PRACTICE") r.TradesBySession[s.Name] = a.MaxTradesPerSession;   // skip the rest of this session
                return 0;
            }

            // expected win rate: fixed, or (auto) the one that gives ExpectedEdgeR at this RR: p*RR - (1-p) = edge -> p = (1+edge)/(1+RR)
            string ew = (PXStore.S("ExpectedWinRate", "auto") ?? "").Trim();
            double winP;
            if (!double.TryParse(ew, NumberStyles.Float, CultureInfo.InvariantCulture, out winP) || winP <= 0 || winP >= 1)
                winP = Math.Min(0.95, (1 + PXStore.D("ExpectedEdgeR", 0.10)) / (1 + Math.Max(0.1, plan.Rr)));
            r.Dir = sig; r.Qty = qty; r.StopPts = plan.StopPts; r.TgtPts = plan.TgtPts; r.Rr = plan.Rr; r.Stage = plan.Stage;
            r.StratName = test ? "Test" : s.Name == "PRACTICE" ? "Practice" : s.Name == "NOISE" ? "NoiseArea" : "FairValue";
            r.PlannedRisk = qty * plan.StopPts * pv;
            r.ExpR = winP * plan.Rr - (1 - winP);
            r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar);
            r.ExitsPlaced = false; r.InTrade = true; r.EntryTime = DateTime.Now; r.SessionName = s.Name;
            // test trades do not use up the account's trades for the day
            if (!test)
            {
                r.TradesToday++;
                r.TradesBySession[s.Name] = GetN(r.TradesBySession, s.Name) + 1;
                if (isRev) r.RevBySession[s.Name] = GetN(r.RevBySession, s.Name) + 1;
            }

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
                if (!test)
                {
                    r.TradesToday = Math.Max(0, r.TradesToday - 1);
                    r.TradesBySession[s.Name] = Math.Max(0, GetN(r.TradesBySession, s.Name) - 1);
                    if (isRev) r.RevBySession[s.Name] = Math.Max(0, GetN(r.RevBySession, s.Name) - 1);
                }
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
                        if (r.StratName != "Test") r.TradesToday = Math.Max(0, r.TradesToday - 1);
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
            if (!IsPractice && r.StratName != "adopted") CheckDecay();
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
                    CheckAccounts();
                    GuardBrackets();
                    if (planDate != DateTime.Now.Date) { planDate = DateTime.Now.Date; PXPlanner.Build(); RollCheck(true); }
                    // detect closes that were not ours (flatten, manual)
                    foreach (PXRuntime r in rt.Values)
                    {
                        Account ac;
                        if (r.InTrade && r.ExitsPlaced && (DateTime.Now - r.EntryTime).TotalSeconds > 10 && accts.TryGetValue(r.Account, out ac) && IsFlat(ac))
                            CloseTrade(ac, r);
                        // entry filled but the fill event was missed: put the stop and target on now
                        else if (r.InTrade && !r.ExitsPlaced && (DateTime.Now - r.EntryTime).TotalSeconds > 5 && accts.TryGetValue(r.Account, out ac) && !IsFlat(ac))
                        {
                            Position p = OpenPosition(ac);
                            if (p != null) { PXStore.Log(r.Account, "fill event missed, placing exits from the position"); PlaceExits(ac, r, p.AveragePrice, p.Quantity); }
                        }
                        // entry never filled (rejected/cancelled): release it so Sequential mode is not blocked forever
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
                    if (p.Instrument != null && p.Instrument.FullName == inst.FullName && p.MarketPosition != MarketPosition.Flat) return p;
            }
            return null;
        }

        bool IsFlat(Account ac)
        {
            lock (ac.Positions)
            {
                foreach (Position p in ac.Positions)
                    if (p.Instrument != null && p.Instrument.FullName == inst.FullName && p.MarketPosition != MarketPosition.Flat) return false;
            }
            return true;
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
                PXPlan np = PXRisk.Plan(a, f, eq, r.Floor, r.DayStart, inst.MasterInstrument.PointValue, 0);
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
                    PXStore.AddAction(1, "ACTIVATE FUNDED", r.Account, a.Firm, a.SizeK + "K eval passed (" + why + "). 1) Check the firm shows it passed. 2) Activate the funded account at the firm. 3) Accounts tab: State=Funded, StartBalance=new balance, CycleStart=today, tick Enabled.");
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
                bool hasRules = f.WinDaysNeeded > 0 || f.ConsistencyPct > 0 || f.PayoutMin > 0 || f.BufferAbove > 0;
                if (hasRules)
                {
                    bool ok = PXPayout.Check(a, f, eq, out pinfo, out maxReq, r.DayPnl);
                    r.PayoutInfo = pinfo;
                    if (ok && !IsFlat(ac)) r.PayoutInfo = "eligible once the open trade closes";
                    if (ok && !r.PayoutAlerted && IsFlat(ac))
                    {
                        r.PayoutAlerted = true;
                        string warn = (f.RulesVerified ?? "").Contains("UNVERIFIED-PAYOUT") ? " (payout rules unverified: check the firm page first)" : "";
                        PXStore.AddAction(1, "REQUEST PAYOUT", r.Account, a.Firm, "Eligible up to $" + maxReq.ToString("F0") + warn + ". 1) Request the payout at the firm. 2) Accounts tab: StartBalance=new balance, CycleStart=today, PayoutsTaken+1, tick Enabled. 3) Log it in the Ledger tab.");
                        HaltAccount(r, ac, "payout eligible"); return;
                    }
                }
                else
                {
                    double thr = a.PayoutThreshold;
                    if (f.PayoutCap > 0 && (thr <= 0 || thr > f.PayoutCap)) thr = f.PayoutCap;
                    if (thr > 0 && profit >= thr)
                    {
                        PXStore.AddAction(1, "REQUEST PAYOUT", r.Account, a.Firm, "Profit $" + profit.ToString("F0") + " reached the payout threshold. 1) Request the payout at the firm. 2) Accounts tab: StartBalance=new balance, tick Enabled. 3) Log it in the Ledger tab.");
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
                if (HasWorkingStop(ac)) { r.GuardTries = 0; continue; }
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
                    PXPlan pl = PXRisk.Plan(a, f, r.Equity > 0 ? r.Equity : a.StartBalance, r.Floor, r.DayStart, inst.MasterInstrument.PointValue, 0);
                    if (pl.StopPts > 0) { stop = pl.StopPts; rr = pl.Rr > 0 ? pl.Rr : rr; }
                }
                bool was = r.InTrade;
                r.InTrade = true; r.Dir = p.MarketPosition == MarketPosition.Long ? 1 : -1; r.Qty = p.Quantity;
                if (!was) { r.EntryTime = DateTime.Now; r.SessionName = "ADOPTED"; r.StratName = "adopted"; r.RealizedAtEntry = ac.Get(AccountItem.RealizedProfitLoss, Currency.UsDollar); }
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
                    if (o.Instrument != null && o.Instrument.FullName == inst.FullName)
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
                    if (o.Instrument == null || o.Instrument.FullName != inst.FullName) continue;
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
            ac.Flatten(new List<Instrument> { inst });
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
                else if (Running && offline.Count > 0) add(1, offline.Count + " of " + enabled + " accounts not connected: " + string.Join(", ", offline.Take(6).ToArray()) + (offline.Count > 6 ? "..." : ""));
                else add(0, "Accounts: " + enabled + " enabled, " + connected + " connected, " + halted + " halted, " + inTrade + " in a trade");
                // firm account caps (firm sites, 2026-12-23): { company, max evals (0 = none), max funded, max evals+funded together }
                string[][] caps = { new[] { "Lucid", "0", "5", "10" }, new[] { "Tradeify", "0", "5", "0" }, new[] { "MFFU", "10", "5", "0" },
                                    new[] { "FundedNext", "0", "5", "0" }, new[] { "FTMO", "0", "3", "0" } };
                foreach (string[] c in caps)
                {
                    int ev = 0, fu = 0;
                    foreach (PXAccount a in rows)
                    {
                        PXFirm fr = PXStore.FindFirm(a.Firm);
                        if (fr == null || fr.Company != c[0]) continue;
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
                                if (p.Instrument != null && p.MarketPosition != MarketPosition.Flat && p.Instrument.FullName != inst.FullName
                                    && p.Instrument.MasterInstrument != null && p.Instrument.MasterInstrument.Name == inst.MasterInstrument.Name)
                                    other.Add(kv.Key + " " + p.Instrument.FullName);
                if (other.Count > 0) add(1, "Open position in another contract (not managed by U7, close it by hand): " + string.Join(", ", other.Take(4).ToArray()));
                if (ErrorsToday > 0) add(1, ErrorsToday + " order error(s) today. See logs\\<account>.log and the To-Do tab.");
                add(0, "Today: " + SignalsToday + " signals, " + EntriesToday + " entries, " + HedgeSkipsToday + " hedge-guard skips. Last signal: " + LastSignal);
                if (IsPractice) add(1, "Strategy = Practice (placeholder for testing the workflow, not an edge). Sim accounts only.");
                if (!IsPractice && NoiseOn && Running) add(noise != null && noise.TodayOk ? 0 : 1, "Noise area: " + (NoiseStatus.Length > 0 ? NoiseStatus : "waiting for data"));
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
                    PXPlan p = PXRisk.Plan(a, f, eq, floor, dayStart, pv, 0);
                    pr.Stage = p.Stage; pr.Why = p.Why; pr.Equity = Math.Round(eq); pr.Buffer = Math.Round(eq - floor); pr.Rule = p.Rule;
                    pr.RiskUsd = Math.Round(p.RiskUsd); pr.Qty = p.Qty; pr.StopPts = p.StopPts; pr.TgtPts = Math.Round(p.TgtPts, 2); pr.Rr = p.Rr;
                    pr.WinUsd = Math.Round(p.Qty * p.TgtPts * pv); pr.LossUsd = Math.Round(p.Qty * p.StopPts * pv);
                    pr.Note = (pr.Note ?? "") + (a.Enabled ? "" : "disabled; ") + p.Note;
                    list.Add(pr);
                }
            }
            return list;
        }

        // Places one trade now on one account, with the same sizing and bracket as a real signal. For checking orders.
        public string TestTrade(string account, int dir)
        {
            lock (gate)
            {
                if (!Running) return "Start the engine first.";
                PXRuntime r;
                if (!rt.TryGetValue(account, out r)) return "Account not in the engine. Save & apply first.";
                if (r.Halted) return "Account is halted: " + r.HaltReason;
                if (r.InTrade) return "Account already in a trade.";
                Account ac;
                if (accts.TryGetValue(account, out ac) && !ac.Name.ToLowerInvariant().Contains("sim") && !PXStore.B("AllowTestOnNonSim", false))
                    return "Test trades only go to accounts with 'Sim' in the name (Settings: AllowTestOnNonSim=true to override).";
                int q = Enter(r, practiceSess, dir, false, 0, 0, 0, true);
                return q > 0 ? "Test " + (dir > 0 ? "LONG" : "SHORT") + " sent: " + q + " contract(s) on " + account + ". Watch the Orders tab for a linked stop + target. It closes at the practice flatten time if neither is hit."
                             : "No trade: see logs\\" + account + ".log (" + r.NextPlan + ")";
            }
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
                        : Paused ? "paused: " + PauseReason : r.InTrade ? "IN TRADE" : "ready";
                    list.Add(new PXDash
                    {
                        Account = r.Account, Firm = a.Firm, State = a.State, SizeK = a.SizeK,
                        Equity = Math.Round(r.Equity), DrawdownFloor = Math.Round(r.Floor),
                        Buffer = Math.Round(r.Equity - r.Floor), Profit = Math.Round(r.Equity - a.StartBalance),
                        DayPnl = Math.Round(r.Equity - r.DayStart), Trades = r.TradesToday + "/" + a.MaxTradesPerDay, Payout = r.PayoutInfo, Status = st,
                        Stage = r.InTrade ? r.Stage + " (in trade)" : r.Stage,
                        Progress = ProgressText(a, r),
                        ProgressPct = ProgressPct(a, r),
                        DayPnlColor = r.Equity - r.DayStart > 0.5 ? "#1B7F2A" : r.Equity - r.DayStart < -0.5 ? "#B3261E" : "#444444",
                        NextTrade = r.InTrade ? "in trade: " + r.Qty + " @ stop " + r.StopPts + " / tgt " + Math.Round(r.TgtPts, 2) + ", risk $" + Math.Round(r.PlannedRisk) : r.NextPlan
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
            Core.Globals.RandomDispatcher.BeginInvoke(new Action(() => new PXWindow().Show()));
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
        TextBlock statusText, bannerText, bannerSub, todoSummary, goalSummary, previewInfo, edgeLine, ledgerMonth, ledgerAll, saveState;
        StackPanel healthPanel, goalBars;
        WrapPanel cards;
        Border banner;
        DataGrid dashGrid, todoGrid, previewGrid, ledgerGrid, firmStatGrid;
        ComboBox todoGroup, todoFilter;
        CheckBox todoShowDone;
        ObservableCollection<PXAccount> accounts;
        ObservableCollection<PXFirm> firms;
        ObservableCollection<PXProfile> profiles;
        ObservableCollection<PXRiskRule> rules;
        ObservableCollection<PXGoal> goals;
        ObservableCollection<PXSession> sessionRows;
        ObservableCollection<PXSetting> settings;
        ObservableCollection<PXLedger> ledger;
        ObservableCollection<string> firmNames = new ObservableCollection<string>();
        ObservableCollection<string> accountNames = new ObservableCollection<string>();
        readonly List<DataGrid> editGrids = new List<DataGrid>();
        int todoSeen = -1;
        bool dirty;

        public PXWindow()
        {
            Caption = "U7"; Width = 1400; Height = 860;
            PXStore.LoadOnce();
            LoadCollections();
            Content = Build();
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
            timer.Tick += (s, e) => Refresh();
            timer.Start();
            Closed += (s, e) => timer.Stop();
            Refresh();
        }

        void LoadCollections()
        {
            lock (PXStore.Gate)
            {
                accounts = new ObservableCollection<PXAccount>(PXStore.Accounts);
                firms = new ObservableCollection<PXFirm>(PXStore.Firms);
                profiles = new ObservableCollection<PXProfile>(PXStore.Profiles);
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
            tabs.Items.Add(new TabItem { Header = "  Risk preview  ", Content = BuildPreview() });
            tabs.Items.Add(new TabItem { Header = "  Ledger  ", Content = BuildLedger() });
            tabs.Items.Add(new TabItem { Header = "  Settings  ", Content = BuildSettings() });
            root.Children.Add(tabs);
            return root;
        }

        // ---------------- Dashboard
        UIElement BuildDashboard()
        {
            var dock = new DockPanel();

            var bsp = new StackPanel { Margin = new Thickness(14, 8, 14, 8) };
            bannerText = new TextBlock { FontSize = 26, FontWeight = FontWeights.Bold, Foreground = System.Windows.Media.Brushes.White, Text = "STOPPED" };
            bannerSub = new TextBlock { FontSize = 13, Foreground = System.Windows.Media.Brushes.White, Text = "Press Start to begin.", TextWrapping = TextWrapping.Wrap };
            bsp.Children.Add(bannerText); bsp.Children.Add(bannerSub);
            banner = new Border { Child = bsp, Background = Grey, Margin = new Thickness(4), CornerRadius = new CornerRadius(4) };
            DockPanel.SetDock(banner, Dock.Top);
            dock.Children.Add(banner);

            var top = new WrapPanel();
            top.Children.Add(Btn("▶  Start", (s, e) => { SaveAndApply(); PXEngine.I.Start(); }, "Saves your tables and starts trading on all enabled accounts.", Green));
            top.Children.Add(Btn("■  Stop", (s, e) => PXEngine.I.Stop(), "Stops looking for signals. Open trades keep their stop and target."));
            top.Children.Add(Btn("KILL  - flatten and halt everything", (s, e) =>
            {
                if (MessageBox.Show("Close every open position and halt all accounts?", "U7 - KILL", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                    PXEngine.I.Kill();
            }, "Emergency: closes all positions and halts every account.", Red));
            top.Children.Add(new Separator { Width = 16, Visibility = Visibility.Hidden });
            top.Children.Add(Btn("Test LONG on selected", (s, e) => TestSelected(1), "Sends one trade now to the selected sim account, sized by its stage."));
            top.Children.Add(Btn("Test SHORT on selected", (s, e) => TestSelected(-1), "Sends one trade now to the selected sim account, sized by its stage."));
            top.Children.Add(Btn("Open data folder", (s, e) => { try { System.Diagnostics.Process.Start(PXStore.Dir); } catch { } }, "Logs, CSV files and state are here."));
            DockPanel.SetDock(top, Dock.Top);
            dock.Children.Add(top);

            cards = new WrapPanel { Margin = new Thickness(2) };
            DockPanel.SetDock(cards, Dock.Top);
            dock.Children.Add(cards);

            var exp = new Expander { Header = "Health checks", IsExpanded = true, Margin = new Thickness(4), Foreground = White };
            healthPanel = new StackPanel { Margin = new Thickness(8, 2, 8, 4) };
            exp.Content = healthPanel;
            DockPanel.SetDock(exp, Dock.Top);
            dock.Children.Add(exp);

            var legend = new WrapPanel { Margin = new Thickness(6, 0, 6, 2) };
            foreach (var kv in new[] { Tuple.Create("ready", RowGreen), Tuple.Create("in a trade", RowBlue), Tuple.Create("paused", RowYellow), Tuple.Create("offline", RowOrange), Tuple.Create("halted - see To-Do", RowRed), Tuple.Create("disabled", RowGrey) })
                legend.Children.Add(new Border { Background = kv.Item2, Margin = new Thickness(3), Padding = new Thickness(8, 2, 8, 2), CornerRadius = new CornerRadius(3), Child = new TextBlock { Text = kv.Item1, Foreground = Ink } });
            DockPanel.SetDock(legend, Dock.Top);
            dock.Children.Add(legend);

            dashGrid = NewGrid(false);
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
                e.Row.Background = st.StartsWith("HALTED: disabled") ? RowGrey : st.StartsWith("HALTED") ? RowRed : st == "offline" ? RowOrange
                    : st == "IN TRADE" ? RowBlue : st.StartsWith("paused") ? RowYellow : RowGreen;
                e.Row.Foreground = Ink;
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

        void TestSelected(int dir)
        {
            PXDash d = dashGrid.SelectedItem as PXDash;
            if (d == null) { statusText.Text = "Select an account row on the Dashboard first."; return; }
            statusText.Text = PXEngine.I.TestTrade(d.Account, dir);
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
            var g = NewGrid(true);
            g.FrozenColumnCount = 1;
            g.Columns.Add(KCol("On", "Enabled", "Tick to let the add-on trade this account"));
            g.Columns.Add(TCol("Account (NinjaTrader name)", "Account"));
            g.Columns.Add(CCol("Firm / plan / size", "Firm", firmNames, "Pick the firm row whose rules apply (Firms tab)"));
            g.Columns.Add(TCol("Size (K)", "SizeK", "25, 50, 100, 150"));
            g.Columns.Add(CCol("Phase", "State", new[] { "Eval", "Funded" }));
            g.Columns.Add(TCol("Start balance $", "StartBalance", "Balance when this phase / payout cycle began. Update after each payout."));
            g.Columns.Add(TCol("Own profit target $", "ProfitTarget", "Eval only. Leave 0 to use the firm's profit target (Firms tab)."));
            g.Columns.Add(TCol("Payout goal $ (0 = firm rule)", "PayoutThreshold", "Funded only. 0 = use the firm's payout rules"));
            g.Columns.Add(TCol("Cycle start (yyyy-MM-dd)", "CycleStart", "Set to the day after your last payout"));
            g.Columns.Add(TCol("Payouts taken", "PayoutsTaken"));
            g.Columns.Add(TCol("Priority (1 = first)", "Priority", "Who gets the next signal first. 0 = after numbered accounts"));
            g.Columns.Add(TCol("Max trades / day", "MaxTradesPerDay"));
            g.Columns.Add(TCol("Max trades / session", "MaxTradesPerSession"));
            g.Columns.Add(CCol("Sessions", "Sessions", new[] { "NY", "PM", "6PM", "8PM", "NY;PM", "6PM;8PM", "NY;PM;6PM;8PM", "ALL" }, "FairValue strategy only"));
            g.Columns.Add(TCol("Entry delay (min)", "StartOffsetMin", "FairValue: minutes after the open before this account may enter"));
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
            return Editor(accounts, () => new PXAccount(), g, "Green = on and ready · Red = on but no firm picked · Grey = off. Hover a column title for what it means.", import);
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
            g.Columns.Add(CCol("Automation", "Automation", new[] { "Allowed", "Unverified", "Banned" }, "Banned firms are never traded"));
            g.Columns.Add(TCol("Eval profit target $", "ProfitTarget", "Used for every eval on this plan unless the account sets its own target."));
            g.Columns.Add(TCol("Eval consistency %", "EvalConsistencyPct", "Eval: best day must be at most this % of total profit to pass (0 = no rule)."));
            g.Columns.Add(TCol("Eval min days", "EvalMinDays", "Eval: minimum trading days before it can pass (0 = no rule)."));
            g.Columns.Add(TCol("Floor locks at initial + $", "LockAbove", "The trailing floor stops rising at initial balance + this (100 at Lucid, Tradeify, MFFU, FundedNext; 0 at FTMO)."));
            g.Columns.Add(KCol("Payout locks floor", "PayoutLocksFloor", "Funded: from the first payout the floor sits at the lock level."));
            g.Columns.Add(CCol("Funded drawdown type", "FundedDrawdownType", new[] { "", "EOD", "Trailing", "Static" }, "Only if funded differs from the eval (MFFU Rapid: Trailing). Blank = same."));
            g.Columns.Add(TCol("Funded size scaling", "FundedScaling", "Funded contract limit by end-of-day profit, e.g. 10;1000:20 = 10 micros, 20 from $1,000 profit. Blank = Max contracts only."));
            g.Columns.Add(TCol("Eval price $", "EvalFee", "Informational. Pre-fills the Ledger amount."));
            g.Columns.Add(TCol("Activation fee $", "ActivationFee", "Informational. Pre-fills the Ledger amount."));
            g.Columns.Add(CCol("Drawdown type", "DrawdownType", new[] { "EOD", "Trailing", "Static" }));
            g.Columns.Add(TCol("Max drawdown $", "MaxDrawdown"));
            g.Columns.Add(TCol("Daily loss limit $ (0 = none)", "DailyLossLimit"));
            g.Columns.Add(TCol("Max contracts (MNQ)", "MaxContracts"));
            g.Columns.Add(TCol("Payout cap $", "PayoutCap"));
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
                e.Row.Background = "Banned".Equals(f.Automation) ? RowRed : "Unverified".Equals(f.Automation) ? RowYellow : RowGreen;
            };
            return Editor(firms, () => new PXFirm(), g, "Green = automation allowed · Yellow = check the firm's policy first · Red = banned (never traded). Values came from third-party summaries: confirm on each firm's help centre.");
        }

        // ---------------- Risk & RR
        UIElement BuildRules()
        {
            var g = NewGrid(true);
            g.Columns.Add(CCol("Stage", "Stage", PXRisk.Stages, "Which account situation this row is for"));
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
            dock.Children.Add(Editor(rules, () => new PXRiskRule(), g, "LOW_BUFFER wins over the others. Check the result per account on the Risk preview tab."));
            return dock;
        }

        // ---------------- Risk preview
        UIElement BuildPreview()
        {
            var dock = new DockPanel();
            var top = new WrapPanel();
            top.Children.Add(Btn("⟳  Refresh preview", (s, e) => RefreshPreview(), "Uses the saved rules. Press Save & apply first if you changed something.", Blue));
            previewInfo = Label("What every account would trade if a signal came now. Nothing is placed.", 12, false, Soft);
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
            var view = new System.Windows.Data.ListCollectionView(settings);
            view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription("Group"));
            string xaml = "<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>" +
                "<TextBlock FontWeight='Bold' FontSize='13' Margin='4,10,4,2' Text='{Binding Name}'/></DataTemplate>";
            g.GroupStyle.Add(new GroupStyle { HeaderTemplate = (DataTemplate)System.Windows.Markup.XamlReader.Parse(xaml) });

            var main = new DockPanel();
            var top = new WrapPanel();
            top.Children.Add(Btn("✔  Save & apply", (s, e) => SaveAndApply(), "Saves settings and sessions and gives them to the running engine.", Green));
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

            // sessions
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
            var sexp = new Expander { Header = "Sessions (used by the FairValue strategy only)", Content = sdock, Margin = new Thickness(4) };
            DockPanel.SetDock(sexp, Dock.Bottom);
            main.Children.Add(sexp);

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
                PXStore.Profiles = profiles.ToList();
                PXStore.Rules = rules.ToList();
                PXStore.Goals = goals.ToList();
                PXStore.Sessions = sessionRows.ToList();
                PXStore.Settings = settings.Where(x => !string.IsNullOrWhiteSpace(x.Key)).ToList();
                PXStore.Ledger = ledger.ToList();
            }
            PXStore.SaveAll();
            RefreshNames();
            PXEngine.I.Reload();
            dirty = false;
            saveState.Text = "✓  Saved " + DateTime.Now.ToString("HH:mm:ss") + (PXEngine.I.Running ? " and applied to the running engine" : "");
            saveState.Foreground = Green;
            RefreshLedger();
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
                int n; double z;
                PXStats.Decay(out n, out z);
                healthPanel.Children.Add(new TextBlock { Foreground = White, Margin = new Thickness(22, 2, 0, 0),
                    Text = "Edge check: " + (n < 30 ? "needs 30+ FairValue trades (have " + n + ")" : "live vs expected z = " + z.ToString("F2") + " (alarm below -" + PXStore.D("DecayZ", 2.5) + ")") });

                string head, sub;
                if (!e.Running) { head = "STOPPED"; sub = "Not trading. Press Start."; }
                else if (e.Paused) { head = "PAUSED"; sub = e.PauseReason + ". Open trades keep their stop and target."; }
                else if (level == 2) { head = "PROBLEM"; sub = "See the red lines under Health checks."; }
                else if (level == 1) { head = "RUNNING - with warnings"; sub = "Trading. See the orange lines under Health checks."; }
                else { head = "RUNNING - all good"; sub = "Trading normally."; }
                bannerText.Text = head;
                bannerSub.Text = sub + "     " + DateTime.Now.ToString("HH:mm:ss");
                banner.Background = !e.Running ? Grey : e.Paused || level == 2 ? Red : level == 1 ? Orange : Green;
                Caption = "U7 - " + head;
                dashTab.Header = "  " + (!e.Running ? "○" : level == 2 || e.Paused ? "✖" : level == 1 ? "▲" : "●") + " Dashboard  ";

                var snap = e.Snapshot();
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
                cards.Children.Add(Card("Signals / entries", e.SignalsToday + " / " + e.EntriesToday, Blue, "Today. Last: " + e.LastSignal));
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
