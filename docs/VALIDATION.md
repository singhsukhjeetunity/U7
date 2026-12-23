# U7 v13.3 - how to validate it (sim accounts only)

Tick each box. If one fails, send me the matching file from Documents\NinjaTrader 8\U7\logs\ (and a screenshot).
Times are New York time.

## Day 0 - install (30 min)
- [ ] Delete any old PropBotAddOn.cs from Documents\NinjaTrader 8\bin\Custom\AddOns\. Copy addon/U7AddOn.cs there. Compile (F5): no errors.
- [ ] Control Center > New > U7 opens. Tabs: Dashboard, To-Do, Goals, Accounts, Firms, Risk & RR, Risk preview, Ledger, Settings.
- [ ] Settings: Instrument = current MNQ contract (MNQ 03-27); Strategy = Practice; MarketClosures is filled in.
- [ ] Sim accounts at $25,000 (Accounts tab > right-click > Add Simulation Account). Sim101 imports too.
- [ ] Accounts tab: Import, pick each Firm (e.g. Lucid Flex 25K), State Eval, StartBalance 25000, leave Own profit target 0, On. Save & apply.
- [ ] Close and reopen U7: every account still shows its firm; bottom bar says Saved.
- [ ] Firms tab: Lucid Flex 25K shows target 1250, eval consistency 40, floor locks at +100, funded size scaling 10;1000:20.
      Dashboard progress for those accounts reads "$x/1250".
- [ ] Tradeify rows show Automation = Banned. If you test Tradeify sim accounts, set their rows to Allowed and Save & apply.
- [ ] Risk preview: each account shows a stage and a size/stop/target. Check one by hand:
      risk = room to floor x RiskValue (1000 x 0.20 = $200) -> contracts = 200 / (25 pts x $2) = 4.
- [ ] Goals tab: a row for this month. "Build today's plan now" -> PLAN items appear on the To-Do.

## Day 1 - first session
- [ ] Start: banner turns green within a minute of the open; "Market data: last bar" updates every minute.
- [ ] First practice signal at 09:45 (every 15 min from 09:35): exactly ONE account takes it.
- [ ] Orders tab: each entry has a linked stop + target (OCO). Distance = the rule's stop and stop x RR.
- [ ] Log line: ENTRY ... stage=... qty, stop, tgt, RR, risk; then FILL entry @... stop ... target ....
- [ ] No account gets more than its trades per day. Test LONG/SHORT does not change the Trades count.
- [ ] 15:55: practice trades still open are closed. A test trade placed in the evening is NOT closed at once.
- [ ] No "BRACKET GUARD" line in any log on a normal day. If one shows up, send me that log.

## Holidays (this is the holiday window)
- [ ] Wed Dec 23: normal day.
- [ ] Thu Dec 24 (early close 13:15): health shows "Early close today at 13:15"; last practice signal by 12:55;
      every open trade closed at 13:10; after 13:15 the banner is NOT red ("holiday closure now").
- [ ] Fri Dec 25 and the weekend: banner not red for missing data. Sunday Dec 27 18:00: data returns.
- [ ] Thu Dec 31: normal day until 17:00, no evening session; Fri Jan 1 closed; Sunday Jan 3 18:00 reopens.

## Every risk stage once (Force stage on the Accounts tab gets you there fast)
Set one account's "Force stage (testing)", Save & apply, check Risk preview, press Test LONG on it, check the log
line matches the Risk & RR row. Clear Force stage afterwards.
- [ ] EVAL_START  - [ ] EVAL_NEAR_TARGET  - [ ] EVAL_LOW_BUFFER
- [ ] FUNDED_BUILDING  - [ ] FUNDED_NEAR_PAYOUT  - [ ] FUNDED_AFTER_PAYOUT1  - [ ] FUNDED_AFTER_PAYOUT2  - [ ] FUNDED_LOW_BUFFER
- [ ] Change a Risk & RR number, Save & apply: Risk preview shows the new size at once (no restart).

## Pass / breach / payout
- [ ] Eval with one big day (e.g. +$700 on Lucid Flex 25K): Status says "target hit but best day ... needs $X total"; no pass.
- [ ] Consistency guard: once an eval is up about $450 in a day (Lucid Flex 25K), it shows "paused today".
- [ ] Real pass (target reached, rule met): any open trade is closed first, then the account halts with a HIGH
      "ACTIVATE FUNDED" to-do. Set State=Funded, StartBalance=balance, CycleStart=today, Save & apply: trades as FUNDED_BUILDING.
- [ ] Breach (equity at the floor): position closed, account halts, "BUY REPLACEMENT" to-do. Reset that sim account in
      NinjaTrader to $25,000, change something on its row (e.g. StartBalance), Save & apply: room to floor is back to $1,000.
- [ ] Payout eligible: shown in the Payout column first; "REQUEST PAYOUT up to $X" only once the account is flat.
      Withdraw that amount from the sim account, StartBalance = new balance, CycleStart = today, PayoutsTaken +1,
      Ledger row, Save & apply. Floor must NOT jump up after the payout. Winning days start again from 0.
- [ ] Lucid Flex 25K funded: first trades are at most 10 micros; once the account has closed a day $1,000+ up, up to 20.
- [ ] Floor: after a Lucid eval is $1,100+ up at a close, Drawdown floor shows 25,100 and stops there.
- [ ] Daily loss guard: a firm with a daily loss limit stops the account for the day at 80% of it.

## Safety
- [ ] Restart mid-trade: close NinjaTrader with a trade open, reopen, connect, Start. That account shows IN TRADE
      (adopted), a CHECK ACCOUNT to-do, no second entry, and its stop/target still in the Orders tab.
- [ ] Manual position with no stop on a managed sim account: within ~5 s U7 attaches a stop + target (one attempt only);
      if price is already past the stop it closes the position instead. No NinjaTrader error popups.
- [ ] Connection loss: disconnect for 4+ minutes while the market is open: banner red; reconnect: green, trades still protected.
- [ ] KILL: every position closed, all accounts halted, no stop/target re-attached afterwards. Stop, then Start, to resume.
- [ ] Contract roll (Mar 11): health turns orange about 5 days before. Change Instrument to MNQ 06-27, Save & apply:
      health says "press Stop, then Start". After Start, any position left in the old contract is listed as not managed.

## Noise area (v14 branch, Strategy = NoiseArea)
- [ ] Start: the log says `NOISE history: N signals replayed ... today ready`; noise_replay.csv exists. Pick 3 rows and check
      them on a 1-minute chart (close outside the band and on the VWAP side at that half hour).
- [ ] A live signal goes to one account only, with stop = the logged stop (points) and target = 2.5 x stop.
- [ ] A NOISE trade that falls back inside the area is closed at the next half hour (`NOISE exit` in the account log);
      anything still open is closed at 16:00.
- [ ] Half day (Dec 24, Dec 31 if early): no NOISE signals, Health says not ready today.
- [ ] Low buffer: an account with buffer under 2x one contract's risk still takes 1 contract (`last contract:` in its log).

## Other
- [ ] Ledger: add an Eval fee and a Payout with the form; totals update; reopen U7 and both rows are still there.
- [ ] Reset history with the bot running: refused. Stopped: warning, then type RESET. Accounts/firms kept, history empty, backup folder made.

## Done = ready for the strategy phase when
- [ ] 10 trading days with no ERROR line you couldn't explain, no account trading twice a day, no position without a bracket.
- [ ] Every stage traded at least a few times with the logged size matching the rule.
- [ ] At least one pass, one breach and one payout cycle done end to end.
