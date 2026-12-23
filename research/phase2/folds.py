"""Honest out-of-sample: pick on one year, read the other. Picks a plateau, not a spike: each variant is scored by
the median t of itself and its one-step neighbours. Then tests alternative JJ entries/stops on the NY signals."""
import pickle, itertools
from core import *
from grid import ANCHORS, STOPS, SETUPS, kw

df, D, N = pickle.load(open("/tmp/research/p2grid.pkl", "rb"))
ny = df[df.a == "NY 9:30"].copy()
AX = dict(stopi=6, setup=3, rr=3, minbody=2, bos=3, tb=5)
ny["stopi"] = [STOPS.index(s) for s in ny.s]
code = {c: {v: i for i, v in enumerate(sorted(ny[c].unique()))} for c in ("rr", "minbody", "bos")}
code["setup"] = {k: i for i, k in enumerate(SETUPS)}
tb = {(1, 1): 0, (1, 0): 1, (1, 5): 2, (3, 3): 3, (5, 5): 4}
ix = [ny.stopi.values] + [ny[c].map(code[c]).values for c in ("setup", "rr", "minbody", "bos")] + [np.array([tb[x] for x in zip(ny.tf, ny.bias)])]
ordered = [True, False, True, True, True, False]
for y in ("25", "26"):
    cube = np.full((6, 3, 3, 2, 3, 5), np.nan); cube[tuple(ix)] = np.where(ny["n" + y] >= 100, ny["t" + y], np.nan)
    sc = []
    for p in zip(*ix):
        v = [cube[p]]
        for ax in range(6):
            if ordered[ax]:
                for s in (-1, 1):
                    q = list(p); q[ax] += s
                    if 0 <= q[ax] < cube.shape[ax]: v.append(cube[tuple(q)])
        sc.append(np.nanmedian(v) if np.isfinite(cube[p]) else np.nan)
    ny["score" + y] = sc
pd.set_option("display.width", 230); pd.set_option("display.max_columns", 30)
cols = ["setup", "stop", "rr", "minbody", "bos", "tf", "bias", "perday25", "pf25", "t25", "perday26", "pf26", "t26"]
for y, o in (("25", "26"), ("26", "25")):
    top = ny.nlargest(20, "score" + y)
    print(f"\nPicked on 20{y} (plateau score). Read 20{o}. Top 5:"); print(top[cols].head(5).round(2).to_string(index=False))
    print(f"top 20 average PF on 20{o}: {top['pf'+o].mean():.2f}, at {top['perday'+o].mean():.1f}/day; share above 1.15: {(top['pf'+o] > 1.15).mean():.0%}")


@njit(cache=True)
def execute(sig, dr, day, O, H, L, C, MIN, END, frac, struct, stop0, look, rr, exit_min, SLIP, COMM):
    """frac>0: limit entry that far back into the signal candle, valid 5 bars, must trade through by a tick."""
    out = np.full((len(sig), 2), np.nan)
    for n in range(len(sig)):
        i, x, b = sig[n], dr[n], END[day[n]]
        if frac > 0:
            lim = np.floor((C[i] - frac * (C[i] - O[i])) / .25 + .5) * .25; j0 = -1
            for j in range(i + 1, min(i + 6, b)):
                if MIN[j] >= exit_min: break
                if (L[j] < lim) if x > 0 else (H[j] > lim): j0 = j; break
            if j0 < 0: continue
            e = min(lim, O[j0]) if x > 0 else max(lim, O[j0])
        else:
            j0 = i + 1; e = O[j0] + x * SLIP
        sp = stop0
        if struct:
            q = L[max(0, i - look + 1):i + 1].min() if x > 0 else H[max(0, i - look + 1):i + 1].max()
            sp = min(max(x * (e - q) + 1.0, 15.0), 120.0)
        st, tg = e - x * sp, e + x * sp * rr; ex = C[b - 1] - x * SLIP
        for j in range(j0, b):
            if (L[j] <= st) if x > 0 else (H[j] >= st):
                ex = st - x * SLIP if j == j0 else (min(st, O[j]) if x > 0 else max(st, O[j])) - x * SLIP; break
            # on a limit-fill bar the target may have printed before the fill, so it only counts from the next bar
            if (j > j0 or frac == 0) and ((H[j] >= tg) if x > 0 else (L[j] <= tg)): ex = tg; break
            if MIN[j] == exit_min: ex = C[j] - x * SLIP; break
        out[n, 0] = (x * (ex - e) - COMM) / sp; out[n, 1] = sp
    return out


print("\nAlternative JJ entries/stops on NY signals, picked on 2025:")
rows = []
for mb, bos, frac, (struct, s0, look), rr in itertools.product([.75, 1.0, 1.25], [5, 10], [0., .3, .5, .8],
        [(False, 25., 1), (False, 40., 1), (False, 60., 1), (True, 0., 3), (True, 0., 10)], [1.25, 2., 3.]):
    t = run(minbody=mb, bos=bos)
    z = execute(t.i.values.astype(np.int64), t.dir.values.astype(np.int64), t.day.values.astype(np.int64), O, H, L, C, MIN, END, frac, struct, s0, look, rr, 660, SLIP, COMM)
    u = t.assign(R=z[:, 0]).dropna(subset=["R"]); a, b = stat(u, 2025), stat(u, 2026)
    rows.append(dict(minbody=mb, bos=bos, pullback=frac, stop="swing%d" % look if struct else s0, rr=rr, perday25=a["perday"], pf25=a["pf"], t25=a["t"], perday26=b["perday"], pf26=b["pf"], t26=b["t"]))
x = pd.DataFrame(rows); print(len(x)); print(x.nlargest(8, "t25").round(2).to_string(index=False))
for c in ("pullback", "stop"): print(x.groupby(c)[["pf25", "pf26", "perday25"]].median().round(3))
