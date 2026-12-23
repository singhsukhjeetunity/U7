"""Which variant earns the most per MONTH, given one account per signal? Setup and size picked on 2025, read on 2026."""
import itertools
from concurrent.futures import ThreadPoolExecutor
from core import *
from grid import ANCHORS, SETUPS
from prop import _sim
SIZES = list(itertools.product([160, 240, 350, 480], [80, 160, 240]))   # $ risk per trade: eval, funded
G = list(itertools.product(["NY 9:30", "NY 9:30 hold 16:00", "NY 9:30 all day"], [25., 40., 60.], ["both", "cont"], [1.25, 2., 3.], [.75, 1.25], [5, 10, 20], [0, 1, 5]))

def month(P, stop, days, size, fee, n=3000, seed=1, noedge=False):
    if noedge: P = P - P.mean()
    risk = stop * PV + 2; ce, cf = (max(1, round(s / risk)) for s in size)
    ps, paid, _, te, tf = _sim(P, n, seed, ce, cf, risk, 1250., 1000., .4, 5)
    ev = 21 * len(P) / days / (te + tf)
    return ev * (paid - fee), paid, ev, ps

def one(g):
    a, st, u, rr, mb, bos, bi = g; an, ee, xh = ANCHORS[a]
    t = run(anchor=an, entry_end=ee, exit_hm=xh, stop=st, rr=rr, minbody=mb, bos=bos, bias=bi, **SETUPS[u])
    A, B = ((t.pnl[t.year == y] * PV).values for y in (2025, 2026)); da, db = 259, 239
    r = dict(anchor=a, stop=st, setup=u, rr=rr, minbody=mb, bos=bos, bias=bi, perday25=len(A) / da, perday26=len(B) / db, pf25=pf(A), pf26=pf(B))
    for fee in (76., 100.):
        sz = max(SIZES, key=lambda s: month(A, st, da, s, fee)[0]); f = int(fee)
        m25, m26, m0 = month(A, st, da, sz, fee, 8000, 2), month(B, st, db, sz, fee, 8000, 3), month(B, st, db, sz, fee, 8000, 4, True)
        r.update({f"size{f}": "%d/%d" % sz, f"net25_{f}": m25[0], f"net26_{f}": m26[0], f"roi26_{f}": m26[1] / fee, f"evals26_{f}": m26[2], f"pass26_{f}": m26[3], f"noedge26_{f}": m0[0], f"noedgeroi_{f}": m0[1] / fee})
    return r

if __name__ == "__main__":
    for b in (5, 10, 20): get_bars(1, b)
    with ThreadPoolExecutor(4) as ex: x = pd.DataFrame(ex.map(one, G))
    x.round(3).to_csv("throughput_results.csv", index=False)
    pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40)
    x["band"] = pd.cut(x.perday25, [0, 1.5, 2.5, 4, 7, 30])
    for f in (76, 100):
        c = ["perday25", "perday26", "pf25", "pf26", f"net25_{f}", f"net26_{f}", f"roi26_{f}", f"evals26_{f}", f"pass26_{f}", f"noedge26_{f}", f"noedgeroi_{f}"]
        print(f"\nFee ${f}: median variant per frequency band"); print(x.groupby("band", observed=True)[c].median().round(2).to_string())
        top = x.sort_values(f"net25_{f}", ascending=False).groupby("band", observed=True).head(20)
        print("top 20 per band by 2025 $/month, average:"); print(top.groupby("band", observed=True)[c].mean().round(2).to_string())
        print("top 6 overall on 2025:"); print(x.nlargest(6, f"net25_{f}")[["anchor", "stop", "setup", "rr", "minbody", "bos", "bias", f"size{f}"] + c].round(2).to_string(index=False))
