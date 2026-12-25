# U7 v18 - how to check it (sim accounts only)

Tick each box. If one fails, send the matching file from `Documents\NinjaTrader 8\U7\logs\` and a screenshot.
Times are New York time.

## Install
- [ ] Compiles without errors, U7 opens. Tabs: Dashboard, To-Do, Goals, Accounts, Firms, Risk & RR, Ledger, Settings.
- [ ] `U7-before-v15` exists next to the U7 folder. Your accounts still show their firms.
- [ ] v18: Firms > Show all firms: notes start with 2026-12-25, MFFU Pro 50K has "Funded size scaling" 3, and any row you edited kept your value.
- [ ] Firms: Apex, TPT, Tradeify and TradeDay are blue (Manual only). No Topstep, Alpha or E8.
- [ ] Settings: Strategy = Manual, FlattenTime = 155500.

## Clicking (market open, 3 sim accounts on different firms)
- [ ] Before Start, BUY and SELL are grey. After Start they light up within a few seconds.
- [ ] Leave it running 30 minutes without clicking: no trades.
- [ ] Next up shows the Priority 1 account. Check one by hand: $1,000 room x 0.20 = $200, 25 points x $2 = $50, so 4 MNQ.
- [ ] BUY: one entry on that account only. Orders tab: a linked stop and target at the shown distance.
- [ ] The next account is up. Double-click BUY: only one trade.
- [ ] With one account long, SELL is off for another account at the same firm, and says why.
- [ ] Skip, and Use the selected account, change who is next.
- [ ] Trades.csv: a click without a signal has Strategy = Manual, one on a test signal Placeholder. Health checks: "Your trades: 1".
- [ ] A trade left open is closed at 15:55, and BUY and SELL are off until 18:00.

## Signal alerts
- [ ] Try the alert: the pop-up appears bottom right with a rising sound. Drag it; the next one opens in the same place.
- [ ] Type in another program while an alert appears: your typing is not interrupted.
- [ ] Market open, SignalRule = Placeholder: a signal comes within about an hour. The matching button flashes and counts down,
      the other one is off. No order exists until you click.
- [ ] Click in the pop-up: one trade on the account shown, then the pop-up closes by itself.
- [ ] Leave one alone: gone after 2 minutes, no trade, "missed" in Signals.csv. *Not this one* gives "passed by you".

## Screen
- [ ] The account in Next up has a blue frame and NEXT in the table. Change Priority on the Accounts tab: it moves.
- [ ] With 2 trades open, both are listed with a moving profit. Close on one closes only that one, and its stop and target go.
- [ ] Small view: buttons work, the signal flashes there, closing it brings the full window back with the buttons in place.
- [ ] Switch the signal rule, sound and pop-up on the Dashboard; the Settings tab shows the same values.
- [ ] Eval passed on a sim account: funded row, fee in the Ledger, to-do ticked off, the account is back in line.
- [ ] Payout taken: Payouts taken + 1, Today $ is 0, your share in the Ledger.
- [ ] Firms shows only your plans, Show all firms shows the rest.

## Optimizer
- [ ] Risk & RR: pick a plan, run it. It finishes, and the rest of U7 keeps working meanwhile.
- [ ] Use these: 8 rows for that plan at the top of the table, and Next up shows the new size for its accounts.

## Pass, breach, payout
- [ ] Target reached and the rules met: any open trade is closed, the account halts, HIGH to-do ACTIVATE FUNDED.
- [ ] One big day on Lucid Flex 25K: "target hit but best day ... needs $X total", no pass.
- [ ] Breach: position closed, account halts, to-do BUY REPLACEMENT.
- [ ] Payout: REQUEST PAYOUT once flat. After Payout taken, the account is back in line.
- [ ] Apex funded: the payout check counts 5 qualifying days and the 50% best day.

## Safety
- [ ] Restart with a trade open: the account shows IN TRADE, no second entry, stop and target still there.
- [ ] A hand-placed position without a stop gets one within about 5 seconds.
- [ ] Data feed off for 4 minutes: banner red, BUY and SELL off.
- [ ] KILL closes everything and nothing comes back. Stop, then Start, to go on.
