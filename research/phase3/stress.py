"""Stress of the noise-area strategy. Neighbouring settings are shown to see if the result is a plateau, not to pick the best."""
import itertools
from lib import *

def noise_trail(stopk=.25, rr=99., look=14, vm=1.0, first=600, last=930, slip=SLIP, trail=True, step=30, maxopen=99):
    """Every half hour that price is outside the noise area: one new trade (one account). Exit: hard stop, target rr x stop,
    half-hour close back inside max(band, VWAP) for longs / min(band, VWAP) for shorts, or 16:00."""
    U, D = noise_bands(look, vm); out = []; grid = list(range(600, 960, 30))
    for k in np.nonzero(~SHORT & np.isfinite(RANGE))[0]:
        for n, m in enumerate(grid):
            i = IDX[k, m]
            if i < 0 or m < first or m > last: continue
            x = 1 if C[i] > max(U[k, n], VWAP[i]) else -1 if C[i] < min(D[k, n], VWAP[i]) else 0
            if not x: continue
            sp = stopk * RANGE[k]; e = O[i + 1] + x * slip; st = e - x * sp; tg = e + x * sp * rr; ex = None
            q = IDX[k, m + 1:961]; q = q[q >= 0]
            hs = np.nonzero(L[q] <= st if x > 0 else H[q] >= st)[0]; ht = np.nonzero(H[q] >= tg if x > 0 else L[q] <= tg)[0]
            js = hs[0] if len(hs) else 10**6; jt = ht[0] if len(ht) else 10**6
            tr = 10**6
            if trail:
                for n2 in range(n + 1, len(grid)):
                    j = IDX[k, grid[n2]]
                    if j < 0: continue
                    if (C[j] < max(U[k, n2], VWAP[j])) if x > 0 else (C[j] > min(D[k, n2], VWAP[j])): tr = np.searchsorted(q, j); break
            f = min(js, jt, tr)
            if f == 10**6: j = q[-1]; ex = C[j] - x * slip
            elif js == f: j = q[js]; ex = (min(st, O[j]) if x > 0 else max(st, O[j])) - x * slip
            elif jt == f: j = q[jt]; ex = tg
            else: j = q[tr]; ex = O[j + 1] - x * slip
            out.append((k, i, x, sp, x * (ex - e) - COMM, j))
    s = pd.DataFrame(out, columns=["day", "i", "dir", "stop", "pnl", "j"]); s["R"] = s.pnl / s.stop; s["year"] = YEAR[s.day.values]
    return s

if __name__ == "__main__":
    p = noise_published(); row("published, one position", p); row("  long", p[p.dir > 0]); row("  short", p[p.dir < 0])
    b = noise_trail(); row("each half hour + published trailing exit", b); row("  long", b[b.dir > 0]); row("  short", b[b.dir < 0])
    row("  4 ticks slippage", noise_trail(slip=1.)); row("  8 ticks slippage", noise_trail(slip=2.))
    for g in (600, 660, 720, 780, 840, 900): row(f"  entries {g//60}:00-{g//60}:30", b[MIN[b.i.values].astype(int) // 60 == g // 60])
    print("quarters", {str(q): round(pf(x.R.values), 2) for q, x in b.groupby(pd.PeriodIndex(DATES[b.day.values], freq="Q"))})
    print("neighbours:")
    for sk in (.1, .15, .25, .4): 
        for rr in (1.5, 2.5, 4., 99.): row(f"  stop {sk} x range, RR {rr}", noise_trail(sk, rr))
    for lk in (7, 21, 40): row(f"  lookback {lk}", noise_trail(look=lk))
    for vm in (.5, .75, 1.25, 1.5): row(f"  band x {vm}", noise_trail(vm=vm))
    row("  no trailing exit", noise_trail(trail=False)); row("  no trailing, RR 2.5", noise_trail(rr=2.5, trail=False))
    # placebo: same moments and exits by time, opposite or random direction
    ny = run(); f = lambda t: np.bincount(t.day.values.astype(int), weights=t.R.values, minlength=NDAYS)
    X = {"NY open": f(ny), "noise": f(b), "ORB5": f(execute(orb()))}
    print("daily correlation"); print(pd.DataFrame(X).corr().round(2))
    u = pd.concat([ny[["day", "i", "dir", "stop", "pnl", "R", "year"]], b]); row("NY open + noise, all signals", u)
    e = u.groupby("day").size(); print("days without signals %.0f%%" % (100 * (1 - len(e) / NDAYS)))
