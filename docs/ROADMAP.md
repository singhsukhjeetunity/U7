# U7 roadmap: practice month -> strategy -> live

Updated 2026-12-23 for v13.2 (eval consistency rules, bracket guard, holiday calendar). The holiday window
(Dec 24 early close, Dec 25 and Jan 1 closed) counts toward Phase 1 because those days test the calendar.

## Phase 1 - Practice month on sim (weeks 1-4)
Week 1 - setup and first days
- [ ] Latest U7 (v13.2) compiles, every tab opens. Follow docs/VALIDATION.md day by day.
- [ ] Sim accounts at $25,000 on the plans you will buy (e.g. Lucid Flex 25K, target $1,250), On, Saved. Reopen U7: firms still there.
- [ ] Goals row for the month filled in; To-Do shows PLAN items each morning.
- [ ] Test LONG and SHORT on one account: entry, linked stop + target in the Orders tab, trade count unchanged.
- [ ] First full Practice day: about 25 signals, each on a different account, no account above its trades per day.
- [ ] Banner green all session; you know what each orange/red line means.

Week 2 - stages and records
- [ ] Each eval stage seen in the Risk preview and in the logs: START, NEAR_TARGET, LOW_BUFFER.
- [ ] Logged size matches the Risk & RR row for that stage (spot check 10 trades).
- [ ] At least one eval passed -> ACTIVATE FUNDED to-do -> you switch it to Funded by hand.
- [ ] At least one breach -> BUY REPLACEMENT to-do -> you replace it in the sim the way you would for real.
- [ ] Every fee and "payout" logged in the Ledger; month totals look right.

Week 3 - funded side and restarts
- [ ] Funded stages seen: BUILDING, NEAR_PAYOUT, AFTER_PAYOUT1, LOW_BUFFER.
- [ ] One full payout cycle: REQUEST PAYOUT to-do -> withdraw from the sim account -> StartBalance, CycleStart, PayoutsTaken updated.
- [ ] Restart NinjaTrader mid-trade: open position adopted, no second trade that day, bracket still there.
- [ ] Connection loss and KILL tested; data-feed WARN shows when the feed stops.
- [ ] Drawdown floor on the Dashboard checked by hand for 3 accounts.

Week 4 - steady running
- [ ] 5 trading days in a row with no ERROR lines you couldn't explain.
- [ ] No position ever without a stop and target; no account traded twice in a day.
- [ ] Daily routine takes you under 30 minutes (open check, after-close to-dos, ledger).
- [ ] Contract roll done once (or rehearsed): Instrument changed, Stop, Start.
- [ ] Send me: Trades.csv, the logs folder, and any odd screenshots. I review and fix.

## Phase 2 - Strategy (about 2-4 weeks)
- [ ] Decide the market set (MNQ only, or add ES / gold / crude for more signals).
- [ ] I research candidates on your data, staying with JJ's approach: tune on one period, test on another, costs on.
- [ ] Pass bar: profit factor above 1.15 out of sample, enough signals a day for the account count, prop simulation return above 2x per fee dollar.
- [ ] Pick stop / RR per stage from the research and enter them in Risk & RR.
- [ ] Noise area (branch claude/noise-area): merge after the untouched sim week, set Strategy = NoiseArea on the sims, compare `noise_replay.csv` and the live NOISE signals with your chart for a few days.
- [ ] Stalled low-buffer accounts: fixed on the same branch (`LastContractPctOfBuffer`); check a LOW_BUFFER account still takes its last 1-contract trade.
- [ ] Run the chosen strategy on the sim accounts for 2 weeks (Strategy = FairValue or the new one). Results within the expected range; edge check line not alarming once 30+ trades exist.

## Phase 3 - Go live (small first)
- [ ] Re-check every firm row you will buy against the firm's own site (target, drawdown, contracts, payout, automation policy). Update "Rules checked".
- [ ] Buy 3-5 real evals at one automation-allowed firm. Leave the rest of the 25 on sim.
- [ ] Import, set Firm, State, StartBalance, tick On. Check Risk preview before the first session.
- [ ] Week 1 live: watch every entry, compare fills and brackets with the sim.
- [ ] After 2 clean live weeks: scale toward 25 accounts in batches of 5. Use the Goals tab for the month plan.
- [ ] After the 3x on 25K accounts: switch to 50K plans and re-run the strategy optimisation.
