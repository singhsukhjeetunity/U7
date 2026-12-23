"""Phase 2 engine: JJ-style fair-value signals, one account per signal, overlapping trades allowed.

Input: /tmp/research/cont.pkl (or the file named in U7_DATA) made by ../load.py and ../prep.py from the NinjaTrader MNQ export.
All times are ET bar-END times. A signal is read at a bar close and filled at the next 1-minute open.
If stop and target sit inside the same minute, the stop is assumed to fill first.
"""
import os
import numpy as np, pandas as pd
from numba import njit

d = pd.read_pickle(os.environ.get("U7_DATA", "/tmp/research/cont.pkl"))
O, H, L, C = (d[k].values.astype(float) for k in "ohlc")
MIN = (d.et.dt.hour * 60 + d.et.dt.minute).values.astype(np.int64)
CONTRACT = pd.factorize(d.contract)[0]
TD = d.tdate.values
START = np.r_[0, np.nonzero(TD[1:] != TD[:-1])[0] + 1].astype(np.int64)
END = np.r_[START[1:], len(d)].astype(np.int64)
DATES = pd.DatetimeIndex(TD[START])
YEAR = DATES.year.values
NDAYS = len(START)
PV = 2.0                 # MNQ $ per point
COMM = 1.24 / PV         # round trip, in points
SLIP = 0.25              # points on market entry, stop and time exit


def hm(x):
    return (x // 100) * 60 + x % 100


def bars(tf, bos, atr_n=14):
    """Signal-bar arrays on the 1-minute index; NaN where no tf-minute bar closes."""
    n = len(d)
    if tf == 1:
        close_i = np.arange(n); bo, bh, bl, bc = O, H, L, C
    else:
        # bar-end minute m belongs to the bucket ending at ceil(m/tf)*tf
        key = pd.Series(pd.factorize(d.et.dt.ceil(f"{tf}min"))[0])
        g = pd.DataFrame(dict(o=O, h=H, l=L, c=C, i=np.arange(n), td=TD)).groupby([key, "td"], sort=False)
        a = g.agg(o=("o", "first"), h=("h", "max"), l=("l", "min"), c=("c", "last"), i=("i", "last"))
        close_i = a.i.values; bo, bh, bl, bc = a.o.values, a.h.values, a.l.values, a.c.values
    pc = np.r_[bc[0], bc[:-1]]
    tr = np.maximum(bh - bl, np.maximum(abs(bh - pc), abs(bl - pc)))
    atr = pd.Series(tr).rolling(atr_n).mean().values
    body = abs(bc - bo)
    out = np.full((6, n), np.nan)
    for k, v in enumerate([bo, bc, atr, np.r_[np.nan, body[:-1]],
                           pd.Series(bh).shift(1).rolling(bos).max().values,
                           pd.Series(bl).shift(1).rolling(bos).min().values]):
        out[k, close_i] = v
    return out


_cache = {}
def get_bars(tf, bos):
    if (tf, bos) not in _cache:
        _cache[(tf, bos)] = bars(tf, bos)
    return _cache[(tf, bos)]


_vol = {}
def window_range(anchor, minutes=90, look=10):
    """Average high-low range of the window after the anchor over the PREVIOUS `look` days, known in advance."""
    if anchor not in _vol:
        r = np.full(NDAYS, np.nan)
        for k in range(NDAYS):
            m = MIN[START[k]:END[k]]
            w = (m > anchor) & (m <= anchor + minutes)
            if w.sum() > 30:
                r[k] = H[START[k]:END[k]][w].max() - L[START[k]:END[k]][w].min()
        _vol[anchor] = pd.Series(r).rolling(look, min_periods=5).mean().shift(1).values
    return _vol[anchor]


@njit(cache=True, nogil=True)
def _run(O, H, L, C, MIN, START, END, B, anchor, entry_end, exit_min, stop_day, rr, minbody,
         bias_min, cont, rev, ext_mult, revmin, cooldown, maxday, SLIP, COMM, thru):
    out = []
    for k in range(len(START)):
        sp = stop_day[k]
        if not sp > 0:
            continue
        a, b = START[k], END[k]
        fi = -1; bias = 0; last = -10**9; cnt = 0; revs = 0; fair = 0.0
        for i in range(a, b - 1):
            m = MIN[i]
            if fi < 0:
                if anchor == 1080:                 # 18:00 reopen: no bar closes at 18:00, first open is fair
                    if m == 1081:
                        fair = O[i]; fi = i - 1
                elif m == anchor:
                    fair = C[i]; fi = i
                    continue
                if fi < 0:
                    continue
            el = i - fi
            if bias_min > 0:
                if el < bias_min:
                    continue
                if el == bias_min:
                    bias = 1 if C[i] >= fair else -1
                    if bias_min == 1:
                        bias = 1 if C[i] >= O[i] else -1
                    continue
            if m >= entry_end or cnt >= maxday:
                break
            if i - last <= cooldown or np.isnan(B[1, i]):
                continue
            o, c, atr, pb, hh, ll = B[0, i], B[1, i], B[2, i], B[3, i], B[4, i], B[5, i]
            body = abs(c - o)
            if not (body >= minbody * atr and body > pb):
                continue
            up = c > o and c > hh
            dn = c < o and c < ll
            dr = 0
            if cont:
                if up and c > fair and (bias == 1 or bias_min == 0): dr = 1
                elif dn and c < fair and (bias == -1 or bias_min == 0): dr = -1
            if dr == 0 and rev and revs < 1 and el <= revmin:
                if up and fair - c >= ext_mult * sp: dr = 1; revs += 1
                elif dn and c - fair >= ext_mult * sp: dr = -1; revs += 1
            if dr == 0:
                continue
            last = i; cnt += 1
            e = O[i + 1] + dr * SLIP
            st = e - dr * sp; tg = e + dr * sp * rr
            ex = C[b - 1] - dr * SLIP; j = i + 1; mae = 0.0
            while j < b:
                if (L[j] <= st) if dr > 0 else (H[j] >= st):
                    # a gap through the stop fills at the open, not at the stop price
                    ex = (min(st, O[j]) if dr > 0 else max(st, O[j])) - dr * SLIP
                    break
                if (H[j] >= tg + thru) if dr > 0 else (L[j] <= tg - thru):
                    ex = tg; break
                if MIN[j] == exit_min:
                    ex = C[j] - dr * SLIP; break
                j += 1
            out.append((k, i, dr, sp, dr * (ex - e) - COMM, min(j, b - 1) - i))
    return out


def run(anchor=930, entry_end=1100, exit_hm=1100, stop=40.0, volk=None, rr=2.5, minbody=1.0, bos=10, tf=1,
        bias=1, cont=True, rev=True, ext=0.375, revmin=35, cooldown=2, maxday=99, slip=SLIP, thru=0.0):
    a = hm(anchor)
    sd = np.full(NDAYS, float(stop)) if volk is None else np.maximum(volk * window_range(a), 8.0)
    t = _run(O, H, L, C, MIN, START, END, get_bars(tf, bos), a, hm(entry_end), hm(exit_hm), sd, rr, minbody,
             bias, cont, rev, ext, revmin, cooldown, maxday, slip, COMM, thru)
    t = pd.DataFrame(t, columns=["day", "i", "dir", "stop", "pnl", "bars"])
    t["R"] = t.pnl / t.stop
    t["year"] = YEAR[t.day.values.astype(int)] if len(t) else []
    return t


def pf(x):
    g = x[x > 0].sum(); l = -x[x < 0].sum()
    return g / l if l > 0 else np.nan


def stat(t, year=None, days=None):
    """n, signals/day, PF in R (equal risk per trade, how U7 sizes), avg R, day-clustered t-stat."""
    mask = np.ones(NDAYS, bool) if days is None else days
    if year is not None: mask = mask & (YEAR == year)
    g = t[mask[t.day.values.astype(int)]] if len(t) else t
    nd = mask.sum()
    if len(g) < 20: return dict(n=len(g), perday=len(g) / nd, pf=np.nan, avgR=np.nan, t=np.nan)
    day = np.bincount(g.day.values.astype(int), weights=g.R.values, minlength=NDAYS)[mask]
    return dict(n=len(g), perday=len(g) / nd, pf=pf(g.R.values), avgR=g.R.mean(),
                t=day.mean() / day.std(ddof=1) * np.sqrt(nd))
