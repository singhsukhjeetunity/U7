"""Phase 3: any strategy type. Signals are (bar index, direction, stop points, RR, exit minute); core.py holds data and costs."""
import sys, os
sys.path.insert(0, os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "phase2"))
from core import *

SHORT = np.array([not ((MIN[a:b] == 960).any() and (MIN[a:b] == 570).any()) for a, b in zip(START, END)])   # holidays, half days
IDX = np.full((NDAYS, 1441), -1, np.int64)                       # IDX[day, minute] = bar ending at that ET minute
for k in range(NDAYS): IDX[k, MIN[START[k]:END[k]]] = np.arange(START[k], END[k])


def px(k, m, arr=C):
    """Value at the last bar at or before minute m, same day, within 5 minutes; NaN if missing."""
    for q in range(m, m - 6, -1):
        if IDX[k, q] >= 0: return arr[IDX[k, q]]
    return np.nan


OPEN = np.array([O[IDX[k, 571]] if IDX[k, 571] >= 0 else np.nan for k in range(NDAYS)])       # 9:30 open
CLOSE = np.array([px(k, 960) for k in range(NDAYS)])
ROLL = np.r_[True, [CONTRACT[START[k]] != CONTRACT[START[k - 1]] for k in range(1, NDAYS)]]
PREVC = np.where(ROLL, np.nan, np.r_[np.nan, CLOSE[:-1]])                                     # no prior close across a roll
_r = np.full(NDAYS, np.nan)
for k in range(NDAYS):
    if not SHORT[k]:
        q = IDX[k, 571:961]; q = q[q >= 0]; _r[k] = H[q].max() - L[q].min()
RANGE = pd.Series(_r).rolling(14, min_periods=8).mean().shift(1).values                       # 14-day mean cash-session range
VWAP = np.full(len(C), np.nan); V = d.v.values.astype(float)
for k in range(NDAYS):
    q = IDX[k, 571:961]; q = q[q >= 0]
    if len(q): VWAP[q] = np.cumsum((H[q] + L[q] + C[q]) / 3 * V[q]) / np.cumsum(V[q])


@njit(cache=True, nogil=True)
def _exec(sig, dr, day, sp, rr, xm, O, H, L, C, MIN, END, SLIP, COMM):
    """Exits: hard stop, target rr x stop, or time xm."""
    out = np.empty((len(sig), 2))
    for n in range(len(sig)):
        x, b, j0 = dr[n], END[day[n]], sig[n] + 1
        e = O[j0] + x * SLIP; st = e - x * sp[n]; tg = e + x * sp[n] * rr[n]
        ex = C[b - 1] - x * SLIP; j = j0
        while j < b:
            if (L[j] <= st) if x > 0 else (H[j] >= st):
                ex = (min(st, O[j]) if x > 0 else max(st, O[j])) - x * SLIP; break
            if (H[j] >= tg) if x > 0 else (L[j] <= tg): ex = tg; break
            if MIN[j] == xm[n] or (MIN[j] > xm[n] and MIN[j] - xm[n] < 30): ex = C[j] - x * SLIP; break
            j += 1
        out[n, 0] = x * (ex - e) - COMM; out[n, 1] = min(j, b - 1)
    return out


def execute(sigs, slip=SLIP):
    """sigs: rows (day, i, dir, stop, rr, exit_min)."""
    s = pd.DataFrame(sigs, columns=["day", "i", "dir", "stop", "rr", "xm"]).dropna()
    s = s[(s.stop > 0)].astype(dict(day=np.int64, i=np.int64, dir=np.int64, stop=float, rr=float, xm=np.int64)).reset_index(drop=True)
    s = s[s.i + 1 < END[s.day.values]].reset_index(drop=True)
    z = _exec(s.i.values, s.dir.values, s.day.values, s.stop.values, s.rr.values, s.xm.values, O, H, L, C, MIN, END, slip, COMM)
    s["pnl"], s["j"] = z[:, 0], z[:, 1]; s["R"] = s.pnl / s.stop; s["year"] = YEAR[s.day.values]
    return s


def orb(minutes=5, rr=10., mode="candle", exit_min=960, stop="other"):
    """candle: trade the direction of the first candle at its close. break: trade the first 1-minute close outside the range."""
    out = []
    for k in np.nonzero(~SHORT)[0]:
        q = IDX[k, 571:571 + minutes]; q = q[q >= 0]
        if len(q) < minutes * .8: continue
        hi, lo, op, cl, i = H[q].max(), L[q].min(), O[q[0]], C[q[-1]], q[-1]
        if mode == "candle":
            if cl == op: continue
            x = 1 if cl > op else -1
        else:
            x = 0
            for i in IDX[k, 571 + minutes:900]:
                if i >= 0 and (C[i] > hi or C[i] < lo): x = 1 if C[i] > hi else -1; break
            if x == 0: continue
        sp = (C[i] - lo if x > 0 else hi - C[i]) if stop == "other" else stop * RANGE[k]
        out.append((k, i, x, max(sp, 4.), rr, exit_min))
    return out


def noise_bands(look=14, vm=1.0):
    mv = np.array([[abs(px(k, m) / OPEN[k] - 1) if not SHORT[k] else np.nan for m in range(600, 960, 30)] for k in range(NDAYS)])
    sg = pd.DataFrame(mv).rolling(look, min_periods=min(8, look)).mean().shift(1).values * vm
    ref_hi = np.fmax(OPEN, PREVC)[:, None]; ref_lo = np.fmin(OPEN, PREVC)[:, None]
    return ref_hi * (1 + sg), ref_lo * (1 - sg)


def noise_published(stopk=.25, look=14, vm=1.0):
    """Zarattini, Aziz, Barbon 2024: one position, checks at :00 and :30, trailing stop max(band, VWAP). Adds a hard stop for prop use."""
    U, D = noise_bands(look, vm); out = []
    for k in np.nonzero(~SHORT & np.isfinite(RANGE))[0]:
        pos = 0; sp = stopk * RANGE[k]; e = 0.; ei = 0
        def close(px_, j): out.append((k, ei, pos, sp, pos * (px_ - e) - COMM, j))
        for n, m in enumerate(range(600, 960, 30)):
            i = IDX[k, m]
            if i < 0: continue
            c = C[i]
            if pos:                                   # hard stop between checks
                w = np.arange(max(ei + 1, IDX[k, m - 30] + 1 if IDX[k, m - 30] >= 0 else ei + 1), i + 1)
                hit = np.nonzero(L[w] <= e - sp if pos > 0 else H[w] >= e + sp)[0]
                if len(hit):
                    g = w[hit[0]]; lv = e - pos * sp
                    close((min(lv, O[g]) if pos > 0 else max(lv, O[g])) - pos * SLIP, g); pos = 0
            if pos > 0 and c < max(U[k, n], VWAP[i]) or pos < 0 and c > min(D[k, n], VWAP[i]):
                close(O[i + 1] - pos * SLIP, i); pos = 0
            if pos == 0:
                x = 1 if c > U[k, n] else -1 if c < D[k, n] else 0
                if x: pos = x; e = O[i + 1] + x * SLIP; ei = i
        if pos:
            z = IDX[k, 960]; w = np.arange(max(ei + 1, IDX[k, 930] + 1), z + 1)
            hit = np.nonzero(L[w] <= e - sp if pos > 0 else H[w] >= e + sp)[0]
            if len(hit): g = w[hit[0]]; lv = e - pos * sp; close((min(lv, O[g]) if pos > 0 else max(lv, O[g])) - pos * SLIP, g)
            else: close(C[z] - pos * SLIP, z)
    s = pd.DataFrame(out, columns=["day", "i", "dir", "stop", "pnl", "j"]); s["R"] = s.pnl / s.stop; s["year"] = YEAR[s.day.values]
    return s


def noise_each(stopk=.25, rr=10., last=930, vm=1.0):
    """One account per signal: every half hour that price is outside the noise area, one new trade in that direction."""
    U, D = noise_bands(14, vm); out = []
    for k in np.nonzero(~SHORT & np.isfinite(RANGE))[0]:
        for n, m in enumerate(range(600, last + 1, 30)):
            i = IDX[k, m]
            if i < 0: continue
            x = 1 if C[i] > U[k, n] else -1 if C[i] < D[k, n] else 0
            if x: out.append((k, i, x, stopk * RANGE[k], rr, 960))
    return out


def timed(m_in, m_out, direction, stopk=.25, rr=10.):
    """Enter at a fixed time in direction(k); the bar ending at m_in is the signal bar."""
    out = []
    for k in np.nonzero(~SHORT)[0]:
        i = IDX[k, m_in]; x = direction(k)
        if i >= 0 and x == x and x != 0: out.append((k, i, int(np.sign(x)), stopk * RANGE[k], rr, m_out))
    return out


def row(name, t):
    a, b, c = stat(t, 2025), stat(t, 2026), stat(t)
    yr = lambda s: f"{s['perday']:.2f}/d PF {s['pf']:.2f} R {s['avgR']:+.3f}"
    print(f"{name:44s} 2025 {yr(a)} | 2026 {yr(b)} t {b['t']:+.2f} | both PF {c['pf']:.2f} t {c['t']:+.2f} pts {t.pnl.mean():+.1f}", flush=True)
