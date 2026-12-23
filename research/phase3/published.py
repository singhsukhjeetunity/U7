"""Published intraday index strategies at their PUBLISHED settings. Nothing is tuned here, so 2025 and 2026 are both a fair test."""
from lib import *
last = lambda k: px(k, 600) - PREVC[k]
twelfth = lambda k: px(k, 930) - px(k, 900)
row("ORB 5m candle, other side, 10R (Zarattini)", execute(orb()))
row("  same, 4 ticks slippage", execute(orb(), slip=1.))
for m in (15, 30, 60): row(f"ORB {m}m breakout, other side, to close", execute(orb(m, 10., "break")))
row("Noise area (Beat the Market)", noise_published()); row("  hard stop 0.5 x range", noise_published(.5))
row("Noise area, new trade each half hour", execute(noise_each()))
row("Last half hour follows first (Gao et al)", execute(timed(930, 960, last)))
row("Last half hour follows 15:00-15:30", execute(timed(930, 960, twelfth)))
row("Overnight drift long 2:00-3:00 (NY Fed)", execute(timed(120, 180, lambda k: 1)))
row("Long 20:00 to 9:30", execute(timed(1200, 570, lambda k: 1)))
row("Gap continuation 9:31 to close", execute(timed(571, 960, lambda k: OPEN[k] - PREVC[k])))
row("Gap fade 9:31 to 12:00", execute(timed(571, 720, lambda k: PREVC[k] - OPEN[k])))
# VWAP trend (Zarattini and Aziz): always in, flips on a 1-minute close across VWAP
out = []
for k in np.nonzero(~SHORT)[0]:
    q = IDX[k, 571:961]; q = q[q >= 0]; s = np.sign(C[q] - VWAP[q]); s[s == 0] = 1; ch = np.r_[0, np.nonzero(s[1:] != s[:-1])[0] + 1]
    for a, b in zip(ch, np.r_[ch[1:], len(q) - 1]):
        if a < len(q) - 2: x = s[a]; e, z = O[q[a + 1]] + x * SLIP, (O[q[min(b + 1, len(q) - 1)]] if b < len(q) - 1 else C[q[-1]]) - x * SLIP; out.append((k, q[a], x, .25 * RANGE[k], x * (z - e) - COMM))
t = pd.DataFrame(out, columns=["day", "i", "dir", "stop", "pnl"]).dropna(); t["R"] = t.pnl / t.stop; row("VWAP trend, always in", t)
