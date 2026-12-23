# Strategy research, 23 December 2026

# Part 2: any strategy type

**Result: a candidate worth running on sim, not a proven edge.** NY open plus a new "noise area" trend strategy: 5.4 signals a day and
profit factor 1.21 on 2026 (1.11 on 2025). The exact rules are in STRATEGY.md.

**Method.** There is no unseen MNQ data left, so strategies were taken from published studies and run at their published settings.
Those authors worked mostly on earlier years, so 2025-2026 is a fairer test than tuning our own rules.

| Strategy (published settings, costs on) | Signals a day | PF 2025 | PF 2026 |
|---|---|---|---|
| **Noise area** (trade moves larger than normal for the time of day) | 1.0 | 1.15 | 1.23 |
| Noise area, a new trade each half hour | 3.1-3.7 | 1.09 | 1.12 |
| 5-minute opening range, 10R target | 0.95 | 1.29 | 0.94 |
| 15 / 30 / 60-minute opening range | 0.9 | 1.17 / 1.08 / 0.99 | 0.82 / 0.91 / 1.09 |
| Last half hour follows the first / the one before | 0.9 | 0.91 / 0.96 | 1.02 / 1.03 |
| Long 2:00-3:00 / long 20:00-9:30 | 0.9 | 0.99 / 1.15 | 1.23 / 0.93 |
| Gap continuation / gap fade | 0.9 | 0.86 / 1.03 | 1.17 / 0.87 |
| VWAP trend, always in | 15 | 0.98 | 0.91 |

**The pick** (noise area each half hour with the published trailing exit, stop 0.15 x range, RR 2.5, plus NY open):

| | 2025 | 2026 | Both |
|---|---|---|---|
| Signals a day | 4.9 | 5.4 | 5.1 |
| Profit factor | 1.11 | 1.21 | 1.16 (90% range 1.01 to 1.31) |
| Noise area alone | 1.03 | 1.23 | 1.13 |
| Both, 4 ticks slippage | 1.05 | 1.15 | 1.10 |
| Prop simulation, per $1 of a $76 fee | $2.6 | $3.8 | $3.2 |

- The two sources are only loosely linked day to day (correlation about 0.17), which is why they work better together.
- All 16 stop and target combinations tried made a profit over the two years; nearly all did in each year. Shorter or longer averages also held up.
  Bands half as wide lost the edge.
- RR 2.5 and the 0.15 stop were chosen for practical reasons: evals need no day above 40% of profit, one RR per stage row, and a 0.25 stop
  costs over $300 a contract when volatility is high, as it was in late November 2026. The RR cap lowers the noise area's 2025 result.
- Weak points: 2025 was thin, signals bunch up (up to 20 in a day), and in about 37% of days with trades all of them lose together.
- A blind scan of 910 follow/fade rules at every half hour of the day found nothing: the best was worse than luck usually gives.
- A 2026 paper (arXiv 2605.04004) tested 14 rule families on MNQ 2021-2025 and none passed after costs. Most simple rules do not work here.

**Three test evals cannot prove the edge.** Simulated on Lucid Flex 25K:

| | One eval passes | At least 1 of 3 passes | At least 1 of 3 pays out |
|---|---|---|---|
| Edge as tested | 38% | 76% | 43% |
| Half the edge | 33% | 70% | 33% |
| No edge | 28% | 63% | 26% |

Scripts: `research/phase3/` (`published.py`, `stress.py`, `scan.py`, `prop3.py`, `final.py`, `export_signals.py`).

# Part 1: JJ-style only

**Result: nothing passes the Phase 2 bar yet.** One setup, the NY-open one already in U7, is good enough to keep
testing on sim. It is not proven, so do not buy evals because of it.

Data: Sukh's MNQ 1-minute export, January 2025 to 1 December 2026. Costs: $1.24 round trip plus 1 tick on entries,
stops and time exits. If stop and target fall in the same minute, the stop is counted.

## Against the bar

| Check | Needed | NY-open setup in U7 | Met? |
|---|---|---|---|
| Profit factor on unseen data | above 1.15 | 1.17 on 2026, but 2026 helped choose it. Setups picked without seeing the test year average 1.07 to 1.12 | No |
| Signals a day | about 1 per account | 1.9. Another 20-26% of days have none | No, not for 25 accounts |
| Prop simulation | above 2x fees | 3.1x on 2026 at a $76 fee, 3 MNQ | Yes, if the profit factor is real |

The setup: NY only, fair value = 9:30 close, entries to 11:00, everything closed at 11:00, stop 40 points, RR 2.5, body at
least 1.0 x ATR(14), break of the last 10 bars, 2-bar cooldown. 2025: PF 1.22. 2026: PF 1.17. 90% range for 2026: 0.94 to 1.40.

## What was tested
- 14,040 JJ-style variants: 7 fair-value times (18:00, 20:00, 3:00, 8:30, 9:30, 10:00, 14:00), 1/3/5-minute candles, fixed
  and volatility-based stops, RR 1.25 to 3, continuation and reversion, longer holds.
- 360 variants of pullback entries and swing-low/high stops at NY. Pullback entries looked best on 2025 and were worse on 2026.
- **Only the 9:30 open shows anything.** The typical variant there made PF 1.12 in both years. At every other time except
  20:00 and 10:00 in 2026 alone, the typical variant lost money.
- **Luck test:** with this many variants, pure luck usually gives a better-looking best result than the one found
  (p = 0.85 for all, 0.40 for NY only). The U7 setup taken alone has a 2% chance of being luck, before counting that it was picked from hundreds.
- **More signals do not help.** Around 5 a day, profit factor falls to about 0.95-1.05 and at 7+ a day to 0.95 on 2026.
- **Slippage matters.** PF for both years: 1.20 at 1 tick, 1.14 at 4 ticks, 1.03 at 8 ticks.

## Prop simulation (Lucid Flex 25K)
Rules from a third-party page dated December 2026: +$1,250 target, $1,000 end-of-day drawdown, 40% eval consistency, 5 days of
$100+, payout 50% of profit up to $1,000, 5 payouts. Fee $76. Check all of it on Lucid's own site.

| MNQ, eval / funded | Pass rate 2026 | Paid per eval | Per fee dollar | Net a month from all signals |
|---|---|---|---|---|
| 2 / 1 | 46% | $341 | 4.5x | $186 |
| 2 / 2 | 46% | $291 | 3.8x | $263 |
| **3 / 3** | 37% | $237 | 3.1x | **$335** |
| 5 / 3 | 25% | $161 | 2.1x | $245 |
| 3 / 3 with no edge at all | 28% | $104 | 1.4x | $74 |

- Return per fee dollar is not the limit. **Signals are:** about 40 a month feed only about 2 evals from start to finish.
- These are averages. With 2 evals a month, losing months are normal.
- The 2x bar was measured at a $100 fee; 3 / 3 makes 2.4x there.

## U7 settings for the sim test
- Strategy = FairValue. Session = NY only. MinBodyAtr 1.0, BosLookback 10, SignalCooldownBars 2.
- Risk & RR, 25K rows: StopPts 40, Rr 2.5, Risk as = Usd, value 245 (3 MNQ).
- **ExpectedWinRate = 0.31.** At the default 0.52 the edge check expects +0.82R a trade with RR 2.5, so it would pause a
  healthy strategy after roughly 30 to 40 trades. 0.31 matches the backtest average of about +0.1R.
- Two weeks gives about 19 trades. Anything from -9R to +15R is normal, and 42% of two-week stretches lose. The longest losing run was 16.
  So the sim test checks execution (fills, stops, times). It cannot prove the edge.

## Re-running
Python 3 with numpy, pandas, numba, scipy. Each script runs in about a minute or less. From `research/`: `load.py <export folder>`, `prep.py` (both use `/tmp/research`), then
in `phase2/`: `grid.py`, `reality.py`, `folds.py`, `prop.py`, `sizing.py`, `throughput.py`. `holdout.py` is a frozen test for pre-2025 data; it is not planned to be used.
