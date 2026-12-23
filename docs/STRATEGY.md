# Strategy for U7: NY open + Noise area (frozen 23 December 2026)

Two independent signal sources. Each signal goes to one account. Times are New York, bar-end, 1-minute MNQ bars.
Do not retune these numbers during the sim test. Evidence and limits are in RESEARCH.md.

## 1. NY open (already in U7 as FairValue)
NY session only, 9:30-11:00, stop 40 points, RR 2.5, MinBodyAtr 1.0, BosLookback 10, SignalCooldownBars 2.

## 2. Noise area (new, to be built)
Idea: ignore moves of normal size for that time of day, and follow the ones that are bigger. Based on Zarattini, Aziz and Barbon,
"Beat the Market" (2024), tested by its authors on SPY from 2007 to 2024.

**Before the session**
- For each half hour T = 10:00, 10:30 ... 15:30: `move(T)` = average over the last 14 sessions of |close at T / 9:30 open - 1|.
- `range` = average over the last 14 sessions of the 9:30-16:00 high minus low.
- Leave half days out of both averages. Need at least 8 valid sessions. Do not trade half days.

**At each T, using the bar that closes at T**
- `top` = max(today's 9:30 open, yesterday's 16:00 close) x (1 + move(T)); `bottom` = min(same two) x (1 - move(T)).
  If yesterday was a different contract month, use today's open only.
- VWAP starts at 9:30: sum of (high + low + close) / 3 x volume, divided by volume.
- Close above both `top` and VWAP: LONG. Close below both `bottom` and VWAP: SHORT. Otherwise nothing.
- Enter at market on the next bar. A new signal each half hour is allowed while older trades are open.

**Exits, whichever comes first**
- Stop: 0.15 x `range` from entry (typically 40-85 points in 2026, 115 on 1 December 2026). Target: 2.5 x the stop.
- At each later T: close a long if the bar closes below max(`top`, VWAP) at that T; close a short if it closes above min(`bottom`, VWAP).
- 16:00: close everything.

**What the code needs**
- About 25 calendar days of 1-minute history loaded, and a stop that comes from the strategy for this source but from the stage row for NY open.
- Its own trade log name, so the two sources can be judged separately.
- Check: replaying history must reproduce `research/phase3/noise_signals.csv` (time, side, stop).

## Size on 25K
Risk about $250 a trade: 3 MNQ on NY open, usually 1 to 3 MNQ on the noise area. RR 2.5 for both.
Watch two caps in U7: with the $600 daily loss limit on, a trade can risk at most $300; and MaxRiskPctOfBuffer 0.5 makes an
account skip trades once its room falls below twice one contract's risk (about $160 on NY open). The simulation lets such
accounts take a last 1-contract trade.

## How the sim run judges it
| Sim days | Trades | Normal range | Chance of a losing stretch even if the edge is real |
|---|---|---|---|
| 5 | about 26 | -12R to +23R | 50% |
| 20 | about 104 | -24R to +49R | 38% |
| 60 | about 311 | -33R to +93R | 25% |

- One week tells us about fills, stops and exits, not about profit.
- Stop and re-check if the total falls below the normal range, or if average slippage on entries is above 4 ticks.
