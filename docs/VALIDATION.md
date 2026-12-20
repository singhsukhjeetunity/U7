# U7 v9 - how to validate it (practice month, sim accounts only)

Tick each box. If one fails, send me the matching log file from Documents\NinjaTrader 8\U7\logs\.

## Day 0 - install (30 min)
- [ ] Compiles with no errors (send me any error text).
- [ ] Control Center > New > U7 opens. Tabs: Dashboard, To-Do, Goals, Accounts, Firms, Risk & RR, Risk preview, Ledger, Settings.
- [ ] Settings: Instrument = current MNQ contract; Strategy = Practice.
- [ ] 25 sim accounts created (Accounts tab > right-click > Add Simulation Account), each with $25,000.
- [ ] Imported, Firm = Lucid 25K (or your firm), State Eval, StartBalance 25000, target 1500, Enabled. Save & apply.
- [ ] (v11) Firms tab: Lucid Flex 25K shows target 1250; an account on it shows "target ...% ($x/1250)" on the Dashboard.
- [ ] (v11) Test LONG on an account: its Trades count does not change (stays 0/1 or 1/1).
- [ ] (v10 bug fix) Close and reopen U7: every account still shows its firm. Bottom bar says "Saved".
- [ ] Goals tab: a row for this month. "Build today's plan now" -> PLAN items appear on the To-Do.
- [ ] Risk preview: every account shows EVAL_START and a size/stop/target. Check one by hand:
      risk = buffer x RiskValue (e.g. 1000 x 0.20 = $200) -> contracts = 200 / (25 pts x $2) = 4.

## Day 1 - first session (watch the first hour)
- [ ] Start: banner turns GREEN within a minute of the open; "Market data: last bar" updates every minute.
- [ ] Unplug the internet or disconnect the data for 4+ minutes while the market is open: banner goes RED (no market data). Reconnect: back to GREEN.
- [ ] First signal at 09:45 (or the first multiple of 15 after 09:35): exactly ONE account gets the trade; the Last signal line shows it.
- [ ] NinjaTrader Orders tab: the entry filled and has a linked stop + target (OCO). Distance = the rule's stop and stop x RR.
- [ ] Log for that account shows: ENTRY ... stage=EVAL_START ... qty, stop, tgt, RR, risk.
- [ ] Next signals go to different accounts; no account gets a second trade (Max trades/day = 1).
- [ ] 15:55: any practice trade still open is closed.
- [ ] End of day: about 25 entries. Trades.csv has one row per trade with Stage, RiskUsd, StopPts, TgtPts, Rr.

## Week 1 - every stage once (use Force stage to get there quickly)
For each stage: set one account's "Force stage (testing)", Save & apply, check Risk preview, wait for that account's next trade (or press Test LONG on selected), then check its log line and its Trades.csv row match the Risk & RR row. Clear Force stage afterwards.
- [ ] EVAL_START  - [ ] EVAL_NEAR_TARGET (size shrinks so one win reaches the target)  - [ ] EVAL_LOW_BUFFER
- [ ] FUNDED_BUILDING  - [ ] FUNDED_NEAR_PAYOUT  - [ ] FUNDED_AFTER_PAYOUT1  - [ ] FUNDED_AFTER_PAYOUT2  - [ ] FUNDED_LOW_BUFFER
- [ ] Change a Risk & RR number, Save & apply, Risk preview shows the new size immediately (no restart).

## Workflow events (they will happen naturally during the month)
- [ ] Eval reaches target: account halts, HIGH "ACTIVATE FUNDED" To-Do. Set State=Funded, StartBalance=balance, CycleStart=today, Save & apply: it trades again as FUNDED_BUILDING.
- [ ] Breach (equity hits floor): account halts, "BUY REPLACEMENT" To-Do with steps. Dashboard row red with "breached".
- [ ] Payout eligible: "REQUEST PAYOUT up to $X" To-Do; dashboard Payout column showed progress (win days n/5) before that.
      Withdraw that amount from the sim account, StartBalance = new balance, CycleStart = today, PayoutsTaken +1, Ledger row, Save & apply.
      Next stage is FUNDED_AFTER_PAYOUT1 (or LOW_BUFFER if near the floor). Floor must NOT jump up after the payout.
- [ ] Daily loss guard: if a firm has a daily loss limit, the account stops for the day at 80% of it.

## Restart safety (do once, during a session, while a trade is open)
- [ ] Close NinjaTrader while an account is in a trade. Reopen, connect, Start.
- [ ] That account shows IN TRADE (adopted), a HIGH "CHECK ACCOUNT" To-Do appears, it does NOT get another entry.
- [ ] Accounts that already traded today don't trade again. Day P&L is the same as before the restart.

## Eval pass rules (v13)
- [ ] One big day on a Lucid Flex eval: Status shows "target hit but best day ... needs $X total", no ACTIVATE FUNDED.
- [ ] Consistency guard: after a ~$450 day on a 25K Lucid Flex eval, the account shows "paused today".
- [ ] Place a position by hand with no stop: within ~5 s U7 attaches stop + target and adds a CHECK ACCOUNT to-do.

## Other checks
- [ ] Ledger: add an Eval fee and a Payout with the form; totals update; reopen U7 and both rows are still there.
- [ ] Reset history with the bot running: refused. Stopped: warning (No is default), then typing box; the red button
      stays disabled until RESET is typed. After: accounts/firms kept, ledger/trades empty, backup folder exists.
- [ ] KILL: everything flattened, all accounts halted, banner says PAUSED/KILL.
- [ ] Contract roll: about 5 days before the roll date the health line turns WARN; change Instrument, Save & apply, Stop, Start.
- [ ] Each evening: PLAN items rebuilt next morning; payout and fee pace match your Ledger.
- [ ] Compare the Dashboard drawdown floor with what the firm's rule would give (for sim, by hand once a week).

## Done = ready for real evals when
- [ ] A full month with no ERROR lines you couldn't explain, no account trading twice a day, no position without a bracket.
- [ ] Every stage traded at least 5 times with the logged size matching the rule.
- [ ] You went through at least one pass, one breach and one payout cycle end to end.
