# U7 v15 - install and use

U7 is a NinjaTrader 8 add-on for trading many prop accounts by hand, one click per trade. You decide long or short.
U7 decides which account takes it, how many contracts, where the stop and target go, and keeps track of drawdowns,
payouts and to-dos.

## Install / update
1. Finish any sim test on the old version first. Only one U7 can be installed at a time.
2. Copy `addon/U7AddOn.cs` to `Documents\NinjaTrader 8\bin\Custom\AddOns\` (replace the old one), then compile (F5).
3. Restart NinjaTrader. Control Center > New > U7.

On its first start v15 copies your whole data folder to `Documents\NinjaTrader 8\U7-before-v15`. To go back: put the old
.cs file back, compile, and rename that folder to `U7`. Data must come from v13.2 or newer.

## Trading
1. Connect your accounts, press **Start** on the Dashboard.
2. The **Next up** panel shows the account your next click trades: size, stop, target, dollars at risk, and why.
3. Press **BUY** or **SELL**. One click = one trade on that one account. The stop and target go in the moment the entry
   fills. Then the next account moves up.

- **Who is next:** Priority on the Accounts tab (1 first), then fewest trades today, then funded before evals, then name.
- **Skip to the next account** moves the account to the back until your next trade. **Use the selected account** puts the
  row you picked in the table first, for one trade.
- **Nothing is sent** if the trade changed since the panel was drawn, on a double-click, without a live price, after the
  daily close time, or when it would hedge. The panel says why.
- **Hedging:** if another account at the same company is long, SELL is off for this one (at Lucid: any of your accounts
  at any firm). Skip to an account at another firm if you want the other side.
- An account leaves the line after "Max trades / day" (Accounts tab, 0 = no limit).
- To try it out, use sim accounts: they work like real ones.

U7 opens nothing by itself, but it still **closes** trades: at the daily close time (15:55 ET), before an early close, when
an eval reaches its target, at 80% of a daily loss limit, at a breach, when a stop is missing, and on KILL.

## Firms
The Firms tab holds only firms that connect to NinjaTrader. **Trading** column:
- **Allowed** (green): the firm lets you run your own bot. Clicks and automatic signals.
- **Manual only** (blue): Apex, Take Profit Trader (TPT), Tradeify, TradeDay. Your clicks only.
- **Banned** (red): never traded. Set it yourself if you want a firm left alone.

Before trading Apex or Take Profit Trader, ask them in writing whether an order button that attaches the stop and target,
and closes trades at a set time, is fine under their bot ban.

The notes column says when and where each row was checked. Rows marked third-party come from review sites, because the
firm's own page could not be read. Check the firm's page before you buy. Left out: Topstep and Alpha Futures (not on
NinjaTrader), E8 (bans semi-automated tools), Earn2Trade, Funded Futures Network, Tradeify Growth (no longer sold).

Newer columns: caps by payout number, payouts per account, minimum cycle profit, eval floor lock.

## Risk & RR by stage
Every account is in one stage, and that stage's row decides risk, stop and RR. A row for the account's firm plan wins
over a row for any firm; then the nearest size counts.
- EVAL_START, EVAL_NEAR_TARGET, EVAL_LOW_BUFFER
- FUNDED_BUILDING, FUNDED_NEAR_PAYOUT, FUNDED_AFTER_PAYOUT1, FUNDED_AFTER_PAYOUT2, FUNDED_LOW_BUFFER
- LOW_BUFFER (room to the floor below 35% of the max drawdown) wins over the others.
- Caps on top: half the room to the floor, half the daily loss room, the firm's contract limits.
- An eval that has its target but still needs trading days trades 1 contract.

### Optimizer
Pick a firm plan, type your edge and trades a day, press **Find the best risk and RR** (about 15 seconds). It simulates
thousands of accounts under that plan's rules, with U7's own sizing, and suggests risk and RR for all eight stages.
**Use these** saves them as rows for that plan.
- *Your edge (R)*: average result per trade after costs, in units of risk. 0.10 = risking $100 makes $10 on average.
  This number is yours. The optimizer assumes it is the same at every RR, and cannot tell you whether you have an edge.
  Your real average is under Health checks once you have trades.
- *Aim*: most dollars per eval bought, or most dollars per trade (when good signals are what you run out of).
- It keeps each row's stop distance. Change the stop in the table first if you want another one.
- It counts a payout as soon as the rules allow one, as the to-do does. It leaves out slippage and news rules.
- Big suggested risk on evals is normal: an eval costs a fee, not the drawdown. Check it against the firm's own rules.

## Day to day
- **Banner:** green = ready, orange = warnings or no trade possible now, red = problem, grey = stopped.
- **To-Do:** payouts to request, funded accounts to activate, evals to replace.
- After passing: State = Funded, StartBalance = new balance, CycleStart = today, Save & apply.
- After a payout: StartBalance = new balance, CycleStart = today, PayoutsTaken + 1, log it in the Ledger, Save & apply.
- **Edge check** (Health checks): compares your clicked trades with the expected edge, from 30 trades on. A bad run pauses
  new trades (AutoPause setting).
- Log every fee and payout in the Ledger, or Goals and the plan are wrong.

## Automatic signals (off)
Settings > Strategy = FairValue switches U7's own NY open signals on, for firms marked Allowed only. Then Stop, Start and
reopen the window to see its settings and sessions.

## Safety and restarts
- After a restart, trades taken today, the day's start balance and the drawdown peak come back from disk. An open position
  is adopted, never added to, and does not count as one of your clicked trades in the edge check.
- A position without a stop gets one within seconds, also if you opened it outside U7.
- Exit orders do not expire at the session end. KILL closes and halts everything.
- Contract roll: the banner warns 5 days before. Change Instrument, Save & apply, Stop, Start.

## Files (`Documents\NinjaTrader 8\U7\`)
Accounts, Firms, RiskRules, Goals, Sessions, Settings, Ledger, Todo and Trades (.csv), `logs\<account>.log`, `state\`.
In Trades.csv your clicks have Strategy = Manual.

## Known limits
- Balances come from NinjaTrader. Drawdown and payouts are calculated from the Firms tab, not read from the firm.
- Never run inside NinjaTrader by its author. What was checked without it: `research/ntstub/v15/run.sh` (logic, sizing,
  data move) and `check_window.sh` (type check of the whole file, window included).

## History
- v15: button trading, Next up panel, Manual only firms, new firm list, optimizer, manual trades in the stats. Removed:
  Practice signals, Parallel and Sequential modes, Test buttons, the unused calculator, the Risk preview tab (now at the
  bottom of Risk & RR).
- v13.5: trades matched by contract; lost trades taken back. v13.4: automatic expected win rate. v13.3: firm rows from the
  firms' own sites. v13.1: hedge guard. v13: eval consistency and minimum days. v12: renamed from PropBot. Details: git log.
