# U7 (v26)

U7 is a NinjaTrader 8 add-on for trading many prop accounts by hand, one click per trade. U7 tells you when and
which side (the 5-a-day strategy); you press the button. U7 decides which account takes it, how many contracts, where the stop and target go, and keeps track of drawdowns,
payouts and to-dos.

## Install / update
1. Copy `addon/U7AddOn.cs` to `Documents\NinjaTrader 8\bin\Custom\AddOns\` (replace the old one), then compile (F5).
2. Restart NinjaTrader. Control Center > New > U7.

Only one copy of U7 can be in that folder.

## Trading
1. Connect your accounts, press **Start** on the Dashboard.
2. The **Next up** panel shows the account your next click trades: size, stop, target, dollars at risk, and why.
3. Press **BUY** or **SELL**. One click = one trade on that one account. The stop and target go in the moment the entry
   fills. Then the next account moves up.

- **Who is next:** Priority on the Accounts tab (1 first), then fewest trades today, then funded before evals, then name.
- In the table below, that account has a blue frame and says NEXT; the others show their place in line (2, 3 ...).
- **Skip to the next account** moves the account to the back until your next trade. **Use the selected account** puts the
  row you picked in the table first, for one trade.
- **Nothing is sent** if the trade changed since the panel was drawn, on a double-click, without a live price, after the
  daily close time, or when it would hedge. The panel says why.
- **Hedging:** if another account at the same company is long, SELL is off for this one (at Lucid: any of your accounts
  at any firm). Skip to an account at another firm if you want the other side.
- An account leaves the line after "Max trades / day" (Accounts tab, 0 = no limit). The table then says
  "done for today". It also says so, with the reason, once the day's profit or loss limit is reached.
- To try it out, use sim accounts: they work like real ones.
- **Open trades** appear under the buttons with their live profit (before commission). **Close** ends that one trade at the
  market price, without asking again.
- **Small view** shows only the signal, the next trade and the two buttons, on top of your other windows. Close it to go back.

U7 opens nothing by itself, but it still **closes** trades: at the daily close time (15:55 ET), before an early close, when
an eval reaches its target, at 95% of a daily loss limit, at a breach, when a stop is missing, and on KILL.

## Firms
The Firms tab holds only firms that connect to NinjaTrader. **Trading** column:
- **Allowed** (green): the firm lets you run your own bot. U7 itself only trades on your clicks.
- **Manual only** (blue): Apex, Take Profit Trader (TPT), Tradeify, TradeDay. Your clicks only.
- **Banned** (red): never traded. Set it yourself if you want a firm left alone.

Before trading Apex or Take Profit Trader, ask them in writing whether an order button that attaches the stop and target,
and closes trades at a set time, is fine under their bot ban.

The notes column says when and where each row was checked. Every row was rechecked on the firm's own site on 2026-12-25; the
note names what is still third-party (Lucid prices, Apex Intraday payouts, Bulenox payouts, some fees). Check the firm's page
before you buy. An update of U7 changes a saved row only where it still holds the old built-in value; your own edits stay.
Not enforced by U7: news bans (funded MFFU Rapid, Rapid EOD and Pro; TPT PRO around FOMC, NFP and CPI), trade-every-week rules,
FTMO Growth's funded soft daily loss limit, new-profit and 7-day payout rules. Left out: Topstep and Alpha Futures (not on
NinjaTrader), E8 (bans semi-automated tools), Earn2Trade, Funded Futures Network, Tradeify Growth (no longer sold).

Newer columns: all-in plan, % counts all profit, caps by payout number, payouts per account, minimum cycle profit, eval floor lock.

## Risk & RR by stage: the all-in plan
Every firm plan has four rows, filled in with the best numbers found for it. Dollars are after costs ($2.24 per MNQ, setting
CostPerMicro). A row for the account's firm plan wins over a row for any firm.

| Stage | When | Risk |
|---|---|---|
| EVAL | every eval trade | everything above the drawdown floor |
| FUNDED_BUILD | new funded account, until the first payout is in reach | everything above the floor |
| FUNDED_WIN_DAYS | winning days still missing for a payout | small, fixed dollars |
| FUNDED_REBUILD | after a payout, back up again | everything above the floor |

- *One win makes $*: the target of one trade. The last win is cut to what is still missing. *Build up to $ profit*: stop building
  there. Example Lucid Flex 25K: risk $1,000 to make $625, twice; then $1,000 to make $1,500; then $330 to make $110 until there
  are 5 winning days; after a payout, back up to $2,000.
- U7 works out contracts, stop and target from the dollars. While the 5-a-day rule is on, it aims for a stop of 0.15 x the average day
  range (StopRangePct), otherwise for the stop in the row, about 50 points. Fewer contracts allowed = wider stop (up to MaxStopPts 100). Targets end at MaxTargetPts 150; a bigger one takes a second win.
- **A full loss ends the account.** When everything above the floor is at risk, the stop sits on the first tick past the floor, without
  counting on commission (sims charge none). The same goes for a smaller trade whose loss would leave less than 3% of the drawdown. If the
  firm allows so few contracts that MaxStopPts gets in the way by a few points, the stop goes that little bit wider. At a daily loss limit
  the loss is spread so that the last trade still has something worth risking.
- **Commission:** NinjaTrader reports it with every fill, and U7 sets the target from it, also on an account's first trade. Before that it
  shows an estimate: what your other accounts at that company were charged, else $2.24 per MNQ. Sims charge nothing unless you set a
  commission for them in NinjaTrader. Trades.csv has the real cost per contract in the column Cost.
- **Wins never end a few dollars short.** Targets are rounded up. If a win must match the best day (50% consistency), U7 may split the target
  over two prices one tick apart. Targets go a little past MaxTargetPts if that saves a trade.
- **Lucid Flex with the 50% add-on:** Lucid's page shows a cushion, a best day of 52% still passes. U7 aims for 50% and accepts 52%.
- Always kept: the firm's contract limit, never more than 4 x the target at risk, and at most 90% of a daily loss limit.
- An account with less than 3% of its drawdown left is taken out of line, with a to-do to replace it.
- Meant for **one trade per account a day** (Max trades / day = 1 on the Accounts tab).
- **Lucid rows are the version without the daily loss limit, and Flex with the 50% consistency add-on.** If you buy another version,
  change those two cells on the Firms tab, save, and run the optimizer for it.
- The *All-in plan* column on the Firms tab says what each firm's rules say about this style. FundedNext, FTMO and Apex ban it,
  MFFU, Tradeify and TradeDay may refuse payouts, ask BluSky first, TPT was not checked. U7 warns while an account there is on
  (sim accounts excepted).

### Optimizer
Pick a firm plan, or *All plans my accounts use*, and press **Find the best risk and RR** (a few seconds per plan). It plays thousands
of accounts under that firm's rules with U7's own sizing. **Use these** saves the rows.
- *Aim*: **Small bankroll** holds the first funded target at 1.5 x the risk, so payouts come more often. This is how the built-in rows
  were found. **Most $ per eval** and **Most $ per account slot a day** push further: fewer payouts, bigger ones.
- *Win rate vs coin flip*: 0 = no edge. Try -2 to see what poor entries do.
- It counts at most 5 payouts per account, and leaves out refused payouts, news rules, trades still open at the close and early moves to
  a live account. So real results will be lower.
- The rows for Lucid Flex 25K and 50K, Lucid Pro 25K and 50K and BluSky Orbit 50K are those of the "All-in plan" Google Sheet.

The first start of v21 replaces the old risk table. The old one is kept as `RiskRules-before-v21.csv`.

## Day to day
- **Banner:** green = ready, orange = warnings or no trade possible now, red = problem, grey = stopped.
- **To-Do:** payouts to request, funded accounts to activate, evals to replace.
- After passing: Accounts tab, select the eval, **Eval passed**. Pick the funded account's name in NinjaTrader, check the
  balance and fee, Save. U7 makes the funded row, switches the eval off and logs the fee.
- After a payout: wait until NinjaTrader shows the lower balance, then **Payout taken**. It starts the next cycle and logs
  your share.
- Both also open from the To-Do tab: select the line, press **Fill it in**.
- Firms shows only the plans your accounts use (*Show all firms* for the rest). Rare columns on Accounts: *Show more columns*.
- **Edge check** (Health checks): compares your clicked trades with the expected edge, from 30 trades on. A bad run pauses
  new trades (AutoPause setting).
- Confirm what waits on the Ledger tab, or Goals and Results are wrong.

## Trade history
Every closed trade, newest first, sim accounts too: account, side, contracts, entry, exit, stop, target, commission, result, and what ended it.
Filter by days and by account (all, real, sim, or one); the totals on top follow the filter. Click a column title to sort.
- It reads Trades.csv, so trades of earlier versions are there too. *Reset history* on the Settings tab empties it.
- Exit price and *Ended by* are worked out from the result. The exit is empty when U7 did not see the whole commission (for example a trade
  it took over after a restart). Trades you place outside U7 show only if U7 took them over.

## Ledger: fills itself in, you confirm
While the U7 window is open (Start is not needed) U7 watches the balances of your real accounts and puts entries under **To confirm**
on the Ledger tab. Check the amount, press ✓. ✕ throws the suggestion away. Nothing counts before the ✓. Sim accounts are left out.

| What U7 sees | What it suggests |
|---|---|
| a new account in NinjaTrader | an eval fee at your price for that plan; the ✓ also adds the account to the Accounts tab, switched off |
| a new account while a passed eval waits | that it is the funded account; the ✓ does what *Eval passed* does. Not right? Pick *New eval* in the list |
| the balance of a funded account falls without a trade | a payout with your share; the ✓ does what *Payout taken* does |
| the day of a monthly cost | that cost (list at the bottom of the Ledger tab) |

- U7 believes a balance only after 60 seconds without a change or an open trade.
- A payout is a guess from the balance. Trades made while U7 was closed can look the same: the suggestion says so. A payout of less than
  half the plan's minimum, or more than the account's profit, is not suggested.
- Entered it by hand or with the buttons already? It is not counted twice.
- An account that hits its drawdown floor is closed in the books by itself. Correct it on the Results tab if needed.
- **Your prices per plan:** what you really pay. Typing another amount in a suggestion ticks *my price from now on*.
- **Save as Excel file:** entries, by month and by account, for a month, a year, any dates or everything. Opens in Google Sheets too.

## Results
- **Real against the plan:** your pass rate and money back per $1 of fees, next to the simulation of the same plans with your prices and
  Risk & RR rows. *Careful plan*: entries win 2 trades in 100 less often and 1 payout in 5 is refused. U7 judges from 20 finished evals on.
- **Bankroll needed for each level:** type your own amounts. The suggested ones stay next to them and come back with one button.
  Bankroll now = money set aside at the start + payouts - all costs in the ledger.
- **One line per eval**, with its funded account: cost, payouts, profit.

## Signals: the 5-a-day strategy
Every 5 minutes from 9:35 to 13:00 New York, U7 picks a side. The first line that fits decides:
1. Price is above last week's high: buy. Below last week's low: sell. (Highs and lows between 9:30 and 16:00.)
2. The last hour was clean (it went one way for more than 0.4 of the distance it moved in total): follow it. From 10:30 on.
3. Otherwise the side of today's 9:30 open: above it buy, below it sell.

**When it tells you to trade**
- No trade open: at the next check.
- A trade is open: it waits for it to close, unless the day is behind schedule. Trades 1 to 5 are due by 9:35, 10:25, 11:15, 12:05 and
  13:00. When behind, it asks for one more next to the open trade, on the same side, on the next account.
- **Done for the day after 3 blown accounts.** Open trades count as if they lose, so a fourth account can't blow. With 3 trades open U7
  waits for one to close. This limit also blocks your own BUY and SELL clicks. After a restart U7 still knows the count.
- No signals on days with an early close: the strategy was only tested on full days.
- With one trade per account a day, 5 trades need 5 accounts. With fewer, U7 goes quiet when all have traded. With more, it goes on
  one trade at a time after the fifth, until 13:00.

**The signal**
- a rising sound (BUY) or a falling one (SELL), and a small window on top of your other windows with the account, size,
  stop, target, risk and one button (not while Small view is open, which is on top already). One click there places the trade. It never takes the keyboard focus.
- on the Dashboard the right button flashes and counts down. The other side is off until you click, pass or run out of time.
- *Not this one* passes on it. After 120 seconds (SignalValidSec) it counts as missed, and the next check can ask again.
- If the first account in line would hedge, U7 brings up the first one that may take that side.
- One signal is one trade on one account. U7 sends nothing without your click.

**Price history:** the rule needs last week and the last 14 full days of MNQ 1-minute prices, which U7 loads from NinjaTrader once a day.
If a day is missing, the banner says *ON - BUT NO SIGNALS* and which day, and U7 tries again every 2 minutes. It never signals on incomplete
levels. Your buttons still work. The Health checks show the levels in use.

**Settings tab, group "5 a day"** (a change counts from the next check on):

| Setting | Built in | What it does |
|---|---|---|
| SignalRule | FiveADay | Off = no signals |
| EntryHours | 09:35-13:00 | first and last check, New York |
| CheckEveryMin | 5 | minutes between checks |
| LastWeekRule, LastHourRule, OpenSideRule | true | switch steps 1, 2 and 3 on or off |
| CleanMovePct, CleanMoveMin | 0.4, 60 | how clean the last hour must be, and how long that "hour" is |
| StopRangePct, StopRangeDays | 0.15, 14 | the stop to aim for as a share of the average day range; 0 = the stop of the Risk & RR row |
| CatchUpTimes | 09:35;10:25;11:15;12:05;13:00 | when trade 1, 2, 3 ... is due; empty = never two at once |
| MaxOpenTrades | 5 | most trades open at once |
| StopAfterBlown | 3 | blown accounts that end the day; 0 = no limit |

The edge is small and other numbers than these were not tested together. A value U7 can't read stops the signals and the banner says which one.

Signals.csv lists every signal, the reason for its side, what became of it, how many seconds you took and the price at that moment.
The U7 window must stay open (minimised is fine). Pick the rule, sound and pop-up at the top of the Dashboard. *Try the alert* shows a sample at any time, also with the market closed.

The first start of v25 removes the settings of the older rules. A copy stays in `Settings-before-v25.csv`.

## Safety and restarts
- After a restart, trades taken today, the day's start balance and the drawdown peak come back from disk. An open position
  is adopted, never added to, and does not count as one of your clicked trades in the edge check.
- An account that NinjaTrader loads after U7 has started connects by itself about 10 seconds after it shows up, with its
  open trade. If it stays missing, its name on the Accounts tab doesn't match NinjaTrader exactly.
- A position without a stop gets one within seconds, also if you opened it outside U7.
- Exit orders do not expire at the session end. KILL closes and halts everything.
- Contract roll: the banner warns 5 days before. Change Instrument, Save & apply, Stop, Start.

## Files (`Documents\NinjaTrader 8\U7\`)
Accounts, Firms, RiskRules, Goals, Settings, Ledger, LedgerToConfirm, LedgerAccounts, MonthlyCosts, Bankroll, Todo, Trades and Signals (.csv), `logs\<account>.log`, `state\`.
In Trades.csv your clicks have Strategy = Manual.

## Known limits
- Balances come from NinjaTrader. Drawdown and payouts are calculated from the Firms tab, not read from the firm.
- The U7 code is checked outside NinjaTrader only, so try each new version on sim accounts first.
