# U7 add-on v13.1 - install and use (formerly PropBot)

## v14 (branch claude/noise-area, not on main yet) - Noise area signal source
- New signal source from docs/STRATEGY.md section 2 (branch claude/project-thread-526t4j). Turn it on with
  Settings > Strategy = `NoiseArea` (Noise area only) or `FairValue+NoiseArea` (both). Practice and FairValue work as before.
- Every half hour from 10:00 to 15:30 New York time it compares the bar's close with the "noise area" around today's
  9:30 open / yesterday's 16:00 close (average move at that time of day over the last 14 sessions) and with VWAP from 9:30.
  Outside the area and on the VWAP side = signal. Each signal goes to ONE account (same priority order as FairValue).
- Its own stop and target: stop = `NoiseStopK` (0.15) x the 14-day average 9:30-16:00 range, target = `NoiseRR` (2.5) x stop.
  The account's Risk & RR row still decides the dollars at risk, so the size follows the stage as usual.
- Exits: stop / target bracket as usual; at each later half hour a long is closed if the close is back below
  max(band top, VWAP) (short: above min(band bottom, VWAP)); everything still open is closed at 16:00.
  No trades on half days or when fewer than 8 of the last 14 sessions are complete.
- Accounts that trade the NY session (the default) also take Noise area signals; add `NOISE` to an account's Sessions to
  allow it alone. Trade log strategy name: `NoiseArea`.
- With Noise area on, U7 loads 40 days of 1-minute history at Start (about 25 are needed) and writes every signal it
  finds in that history to `Documents\NinjaTrader 8\U7\noise_replay.csv` (time, side, stop, close, VWAP, band). The
  log says how many, and the Health panel says whether today is ready.
- Replay check: `research/noise_replay/run.sh bars.csv` runs the add-on's own Noise area code over the 2025-2026 MNQ
  export and compares with research/phase3/noise_signals.csv: 1,606 of 1,606 signals, same time and side, stops within 0.01 pt.
  It also trades every signal with the live exit rules (bracket, half-hour trailing exit, 16:00): all 1,606 exit on the
  same bar with the same points after costs (8,570.37 points in total, as in the research).
- Stalled accounts fixed: with `MaxRiskPctOfBuffer` 0.5, an account whose buffer fell below twice one contract's risk
  (about $160 with a 40-point stop) skipped every trade forever. New `LastContractPctOfBuffer` (0.9): 1 contract is still
  allowed while its risk is under 90% of the buffer (and inside the daily-loss room), so the account takes a last trade
  and either recovers or breaches. Set it to 0.5 for the old behaviour.

## What changed in v13.1 (hedge guard)
- Firms ban holding long on one of your accounts and short on another at the same time (checked 2026-12-22 on
  Lucid, MyFundedFutures, FundedNext Futures and TradeDay help pages; Lucid also bans it across different firms
  and across correlated products such as NQ and ES).
- Before every entry (signals and Test buttons) U7 lists what every Accounts-tab account holds or is entering:
  open positions (partial fills included), working Buy/SellShort orders in a product group the account is flat in,
  and U7 entries sent but not yet filled. If the new entry would be the opposite side in the same product group,
  that account is skipped: in Overlap/Sequential the signal goes to the next account by priority, in Parallel the
  account sits that signal out. Log line: `SKIP hedge guard: wants Short MNQ at MFFU, but M1 (MFFU) has open 3 MNQ Long [EQUITY]`.
  The Health panel counts hedge-guard skips today.
- Settings (4 Safety): `HedgeGuard` = Firm (default: same company, so Lucid Flex and Lucid Pro count as one firm),
  All (any of your accounts) or Off. `HedgeCrossFirm` = Lucid (companies whose rules also ban hedging against your
  accounts at other firms; with HedgeGuard=Firm, an entry is checked against every firm when either side is one of them).
- Product groups: equities (NQ MNQ ES MES YM MYM RTY M2K), metals, energies, rates, FX, crypto, grains. A firm row
  with no Company uses its Firm name.
- Sim check: two Sim accounts on the same firm, Test LONG on one, then Test SHORT on the other: the second must say
  "No trade" and its log must show `SKIP hedge guard`. Logic tests: `research/ntstub/hedge/` (21 scenarios).

## v13.4 (2026-12-23) - edge check
- ExpectedWinRate is now "auto" (old built-in 0.52 is switched over): the expected win rate comes from each trade's
  RR and ExpectedEdgeR (default +0.10R), e.g. 31% at RR 2.5. With 0.52 the edge check expected about +0.82R a trade
  and would have paused a healthy strategy after 30-40 trades. You can still type a fixed rate.
- The edge check only counts FairValue trades (Practice, Test and adopted trades are left out).

## v13.3 (2026-12-23) - firm rules checked on the firms' own sites
- Firm rows corrected (applied to saved data only where a value is still the old built-in one, so your edits stay):
  MFFU payout buffers and Rapid contract limits, MFFU Builder 150K cap 3,500, FTMO Growth 100K/150K drawdown
  3,000/4,500, Lucid Pro has no eval consistency rule, eval prices for Tradeify, FundedNext and FTMO.
  New rows: MFFU Rapid EOD 25K/50K, Tradeify Growth Gauntlet 25K-150K.
- Tradeify rows are now Automation = Banned: Tradeify allows a bot only if it runs at Tradeify alone. Set them back
  to Allowed on the Firms tab if you test or run Tradeify on its own.
- New Firms columns: "Floor locks at initial + $" (100 at Lucid/Tradeify/MFFU/FundedNext, 0 at FTMO),
  "Payout locks floor" (Lucid Flex, FundedNext Flex, MFFU Pro/Builder: floor sits at the lock level from the first
  payout), "Funded drawdown type" (MFFU Rapid: intraday trailing when funded), "Funded size scaling"
  (Lucid Flex 25K: 10 micros, 20 from $1,000 end-of-day profit; Tradeify Select 25K/50K too).
- Payout buffer is measured from the initial balance (it is an absolute balance at the firms), not from the
  balance after the last payout. "REQUEST PAYOUT" also needs the withdrawable amount to reach the firm minimum.
- Health warns when more accounts are enabled at a firm than it allows (Lucid 10 total / 5 funded, Tradeify 5
  funded, MFFU 10 evals / 5 funded, FundedNext 5 funded, FTMO 3 funded).
- Not handled by the add-on (do it by hand): MFFU Rapid / Rapid EOD funded accounts may not trade Tier 1 news.

## v13.2 (2026-12-23) - audit before the holiday test
- Holiday calendar (Settings: MarketClosures, CME Globex equity futures, New York time): Dec 24 early close 13:15,
  Dec 25 closed, Dec 31 no evening session, Jan 1 closed, and the 2027 holidays. On an early close or holiday halt,
  every open trade is closed 5 minutes before it and practice signals stop 20 minutes before. The status light
  knows the market is shut, so it does not go red on holidays.
- Order rejections are now watched: a rejected entry frees the account at once; a rejected stop or target closes
  the position (it would otherwise be unprotected).
- The bracket guard leaves an account alone while it is being closed (KILL, pass, breach, early close) and skips
  halted accounts, so it no longer re-attaches exits during a flatten.
- Restart mid-trade: the adopted position keeps its side, size and price, and its existing stop gets 15 s to show up.
- Practice/test flatten only runs 15:55-18:00, so a test trade placed in the evening is not closed on the next bar.
  Adopted positions are closed at practice flatten too.
- Breached account replaced/reset (row changed, Save & apply): drawdown peak and daily history start fresh.
- Daily history is kept per phase and payout cycle (State + StartBalance); payout winning days use it, and
  "REQUEST PAYOUT" only fires once the account is flat.
- Health: warns when the Instrument setting differs from the running contract (Stop, then Start) and lists
  positions left in another contract after a roll.

## Fix 2026-12-21 (bracket order errors)
- NinjaTrader popups "can't be submitted: CancelPending" / "Buy stop can't be placed below the market" came from the
  bracket guard attaching a stop and target again from the original entry price after price had moved past the stop.
- Now: before placing exits, U7 checks the live price; if it is already past the stop or target it closes the trade
  at market instead. The guard attaches exits at most once per position (waits 15 s for NinjaTrader to accept them);
  if there is still no stop after that, it closes the position and adds a to-do. Any unfinished PB-stop or stop
  order counts as protection. The log lists the orders it saw ("BRACKET GUARD orders seen").

## What changed in v13
- Eval pass rules per plan: new Firms columns "Eval consistency %" and "Eval min days" (Lucid Flex/Pro 40%,
  Tradeify Select Flex 40% + 3 days, MFFU Rapid/Pro 50% + 2 days, MFFU Builder 1 day, FundedNext Flex 40%,
  FTMO Pro 50%, FTMO Growth 40%; others none - confirm on each firm's site). An eval now passes only when:
  profit >= target, enough trading days, best day <= consistency % of total profit, and the account is flat.
  If one big day breaks the rule, the target shown rises (best day / %), e.g. a $1,400 day on Lucid Flex needs $3,500.
- Consistency guard (Settings: EvalConsistencyGuard, EvalDayCapPct): an eval stops new entries for the day once
  today's profit reaches 90% of the biggest day the rule allows (Lucid Flex 25K: 40% x 1,250 x 0.9 = $450).
- Daily P&L per account is kept in U7\state\<account>.days (history starts with v13).
- Target reached with a trade open: the trade is closed to lock it in, then the pass is checked.
- Halting an account (pass, breach, payout) now flattens any open position, also one U7 did not know about.
- Bracket guard: every 5 s, any open MNQ position in a managed account without a working stop gets a stop and
  target (stop/RR from the account's current Risk & RR rule) and a CHECK ACCOUNT to-do.
- Accounts with no firm or no balance show "no data" instead of a negative progress figure.


## What changed in v12
- Renamed to U7. File is now U7AddOn.cs, menu Control Center > New > U7, data folder Documents\NinjaTrader 8\U7.
- IMPORTANT when updating: DELETE the old PropBotAddOn.cs from Documents\NinjaTrader 8\bin\Custom\AddOns\ before
  compiling, or NinjaTrader reports duplicate classes.
- On first start U7 copies your old PropBot data folder into the U7 folder (accounts, firms, ledger, trades...).
  The old PropBot folder is left untouched; delete it yourself once U7 looks right.
- Health checks header fixed (showed "System.Windows.Controls.TextBlock").


## What changed in v11
- Firms tab: one row per company + plan + size (e.g. "Lucid Flex 25K", "Lucid Pro 25K", "Tradeify Growth 50K",
  "MFFU Rapid 50K", "FundedNext Rapid Daily 25K", "FTMO Pro 50K"). New columns: Company, Plan, Size K,
  Eval profit target, Eval price, Activation fee. Horizontal scroll bar on every grid.
- Profit target now comes from the firm row (Lucid Flex 25K = $1,250). An account's own target is only used if you
  type one (leave it 0). On first start, old firm names are moved to the new ones (Lucid 25K -> Lucid Flex 25K,
  Tradeify -> Select Flex, MFFU -> Pro, FundedNext -> Flex, FTMO -> Growth); re-pick the plan if yours is different.
- Ledger: picking a firm with type Eval fee / Activation fee fills in the firm's price.
- Health checks text is white; faint helper text is lighter so it reads on the dark background.
- Fixed: Test LONG/SHORT no longer uses up the account's trade for the day (that is how 2/1 appeared), and if
  NinjaTrader reports the entry fill late the stop and target are still placed (checked every second, after 5 s).


## What changed in v10
- Fixed: firms assigned on the Accounts tab vanished after Save & apply. The firm dropdown list was being emptied and
  refilled on save, and that wrote a blank firm into every account. The list is now updated in place, and pending
  edits are committed before saving.
- Tabs now: Dashboard, To-Do, Goals, Accounts, Firms, Risk & RR, Risk preview, Ledger, Settings.
  Calculator removed. Sessions moved into Settings (bottom expander). Health checks are on the Dashboard (expander).
- Ledger: entry form (date, type, firm, account, size, amount, note) with faint hints; monthly and all-time totals;
  green rows = money in, orange = money out. Types: Eval fee, Activation fee, Reset fee, Data / platform fee,
  Payout, Refund, Other cost. Old "Fee" rows become "Other cost".
- Settings: grouped (Market, Strategy, Risk stages, Safety, Monitoring) with a "What it does" column.
- Danger zone (bottom of Settings): "Reset history" keeps your setup (accounts, firms, rules, goals, sessions,
  settings) and clears trades, ledger, to-dos and logs. "Reset EVERYTHING" also restores default firms/rules/settings.
  Both need the bot stopped, a Yes on a warning (default No), and typing RESET / RESET EVERYTHING.
  Nothing is deleted: the old folder is moved to Documents\NinjaTrader 8\U7-backup-<date-time>.
- Bottom bar shows "Saved" or "Unsaved changes". Colours everywhere: green ok, orange attention, red problem, grey off.
  Hover any column header or button for what it means.

Written without access to NinjaTrader: the engine part was type-checked against stand-in NinjaTrader classes and its
risk logic was unit-tested, but the window (WPF) part was not compiled. Expect a compile fix or two (send me the error lines). SIM ACCOUNTS ONLY.

## Install / update
1. Copy U7AddOn.cs to Documents\NinjaTrader 8\bin\Custom\AddOns\ (replace the old one), NinjaScript Editor > Compile (F5).
2. Restart NinjaTrader. Control Center > New > U7.
   Your existing Accounts / Firms / Settings / To-Do are kept. New: Risk & RR rules, Goals, new Settings keys (added automatically).
3. You need a live MNQ data feed (any connection that streams MNQ, e.g. a prop firm's Rithmic connection). Sim fills use it.

## Practice month on sim accounts
- Create sim accounts: Control Center > Accounts tab > right-click > Add Simulation Account (they go live the next
  time you connect to a data provider).
  Name them like the firm and size, e.g. "Sim-Lucid25K-01" ... "Sim-Lucid25K-25". The import uses the name to guess the firm.
- Set each sim account's starting cash to the account size (25,000) in NinjaTrader.
- U7 > Accounts > Import from NinjaTrader. For each row: Firm, State (Eval), Size 25, StartBalance 25000,
  Eval profit target (e.g. 1500), tick Enabled. Save & apply.
- Settings: Strategy = Practice (default). Practice makes one signal every PracticeEveryMin (15) minutes between
  PracticeStart (09:35) and PracticeEnd (15:50) New York time = about 25 signals a day. Each signal goes to ONE account
  (Priority, then fewest trades today, then Funded first). Open practice trades close at PracticeFlatten (15:55).
  The practice strategy is a placeholder with no edge: its job is to exercise the workflow.
- When you play the firm's part: after an eval "passes" (To-Do ACTIVATE FUNDED), change that row to State=Funded,
  StartBalance = current balance, CycleStart = today, Save & apply: the account is released and trades as funded.
  After a "payout" (To-Do REQUEST PAYOUT): in NinjaTrader withdraw the amount from the sim account (or just note it),
  set StartBalance = new balance, CycleStart = today, PayoutsTaken +1, log it in Ledger, Save & apply.
  After a breach (BUY REPLACEMENT): reset the sim account in NinjaTrader or make a new one, Import, Enable.

## Risk & RR by stage (Risk & RR tab)
Every account is in one stage; that stage's row (nearest size) decides risk, stop, RR and size:
- EVAL_START, EVAL_NEAR_TARGET (profit >= EvalNearTargetPct of target), EVAL_LOW_BUFFER
- FUNDED_BUILDING (no payout yet), FUNDED_NEAR_PAYOUT (profit >= FundedNearPayoutPct of payout goal),
  FUNDED_AFTER_PAYOUT1, FUNDED_AFTER_PAYOUT2 (by PayoutsTaken), FUNDED_LOW_BUFFER
- LOW_BUFFER = buffer (equity - drawdown floor) below LowBufferPct of the firm's max drawdown. It wins over the others.
- RiskMode PctBuffer (RiskValue 0.15 = 15% of buffer) or Usd (RiskValue = dollars). Target = StopPts x Rr.
- SizeToFinish: shrink size so one win just reaches the eval target / payout goal.
- Safety caps (Settings): MaxRiskPctOfBuffer (0.5), half of the daily loss room, firm MaxContracts, rule MaxQty.
  MinOneContract: trade 1 contract if the rule's risk is below one contract but 1 fits under the caps.
  RaiseToWinDayMin: funded accounts size up so a win counts as a firm "winning day", if it fits under the caps.
- Payout goal = Accounts "Payout threshold" if set, else firm BufferAbove + PayoutCap (or PayoutMin).
- The default numbers are placeholders for the practice month. Change them any time; Save & apply uses them at once.
- Risk preview tab: shows, for every account, the stage, why, the rule used, and the exact trade it would place now.
- Accounts tab "Force stage (testing)": pin an account to a stage to test that row. Leave blank normally.

## Status light (Dashboard)
- Banner: GREEN = running, all good. ORANGE = running with warnings. RED = problem (engine stopped while it should
  run, no market data for HeartbeatMinutes while the market is open, contract roll due, no account connected).
  GREY = stopped. The window title shows the same.
- The lines under it say exactly what's OK / WARN / ERROR: engine, data heartbeat, contract roll date, accounts
  connected / halted / in trade, order errors today, signals and entries today, last signal, HIGH To-Do items.
- Rows: green ready, blue in a trade, yellow paused, orange offline, red halted. Columns include Stage, Progress
  (to target or payout goal) and Next trade (size / stop / target / risk it would use now).
- Test LONG / Test SHORT on selected: sends one trade now to the selected account (only accounts with "Sim" in the name)
  with the same sizing and bracket as a real signal.

## Goals (Goals tab) -> PLAN items on the To-Do
- One row per month: payouts wanted ($ and count), funded accounts by month end, accounts to keep running,
  fee budget, cost of one eval.
- Every morning (and with "Build today's plan now") the To-Do gets PLAN items: how many evals to buy today, funded
  pace with your real pass rate (after 5 finished evals), payout pace vs the month, fee budget pace, daily routine.
- Log every fee and payout in the Ledger tab, or the plan is wrong.

## Safety and restart behaviour
- Restarting NinjaTrader or the engine: trades already taken today, today's start equity and the drawdown peak are
  restored from disk; an open position is adopted (never added to) and a HIGH To-Do asks you to check its bracket.
- Drawdown floor: trails the peak (intraday for Trailing, end of day for EOD) and stops at the account's initial balance
  (Accounts "Initial balance", 0 = size x 1000). Payouts (StartBalance changes) don't move the floor. Changing State
  (eval -> funded) resets the peak.
- Exit orders are GTC (they don't expire at the session end). Entries that don't fill in 60 s are released with a To-Do.
- Saves are written to a temp file and swapped in, so a crash can't leave a half-written file (a .bak is kept).
- Contract roll: the status light warns 5 days before (MNQ rolls ~8 days before the 3rd-Friday expiry). Change
  Settings > Instrument, Save & apply, Stop, Start.
- Firms marked Banned are never traded. KILL flattens and halts everything.

## Settings worth knowing
Strategy (Practice | FairValue), TradeMode (Overlap | Sequential | Parallel), PracticeEveryMin / Start / End / Flatten,
UseStrategyStop, EvalNearTargetPct, FundedNearPayoutPct, LowBufferPct, MaxRiskPctOfBuffer, MinOneContract,
RaiseToWinDayMin, HeartbeatMinutes, Instrument, AllowTestOnNonSim.

## Files (Documents\NinjaTrader 8\U7\)
Accounts / Firms / RiskRules / Goals / Sessions / Settings / Ledger / Todo / Trades .csv, logs\<account>.log (every
entry with stage, reason, size, stop, target, risk; every skip with the reason), state\ (peak and day-start per account),
save-errors.log. Trades.csv has Stage, RiskUsd, StopPts, TgtPts, Rr per trade: that's your proof each stage used its rule.

## Known limits
- No firm API: balances come from NinjaTrader; drawdown and payout eligibility are calculated from the Firms tab rules.
- Only trades placed by the add-on count toward winning days and consistency.
- Exchange holidays are unknown to the heartbeat check (it may show red on a holiday).
- FairValue strategy is a public-information approximation; on 2025-2026 data it had no edge except NY 40/2.5 (see v8 notes).

See ROADMAP.md for the practice month -> strategy -> live checklist.
