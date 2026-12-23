"""Pre-planned JJ-style grid. Choose on 2025 only; 2026 is printed beside it but never used to choose.
Also saves daily R per variant for the luck test (reality.py)."""
import itertools, pickle
from concurrent.futures import ThreadPoolExecutor
from core import *

ANCHORS = {"Asia 18:00": (1800, 1900, 1930), "Asia 20:00": (2000, 2130, 2200), "London 3:00": (300, 430, 500),
           "News 8:30": (830, 925, 925), "NY 9:30": (930, 1100, 1100), "NY 9:30 hold 16:00": (930, 1100, 1600),
           "NY 9:30 all day": (930, 1530, 1600), "10:00": (1000, 1130, 1200), "PM 14:00": (1400, 1500, 1500),
           "PM 14:00 hold 16:00": (1400, 1530, 1600)}
STOPS = [dict(stop=25.), dict(stop=40.), dict(stop=60.), dict(volk=.12), dict(volk=.2), dict(volk=.3)]
SETUPS = {"both": dict(cont=True, rev=True), "cont": dict(cont=True, rev=False), "rev": dict(cont=False, rev=True)}
grid = [dict(a=a, s=s, setup=u, rr=rr, minbody=mb, bos=bos, tf=tf, bias=bi)
        for a, s, u, rr, mb, bos, (tf, bi) in itertools.product(
            ANCHORS, STOPS, SETUPS, [1.25, 2.0, 3.0], [0.75, 1.25], [5, 10, 20], [(1, 1), (1, 0), (1, 5), (3, 3), (5, 5)])
        if not (u == "rev" and bi != 1 and tf == 1)]


def kw(p):
    an, ee, xh = ANCHORS[p["a"]]
    return dict(anchor=an, entry_end=ee, exit_hm=xh, rr=p["rr"], minbody=p["minbody"], bos=p["bos"], tf=p["tf"],
                bias=p["bias"], revmin=35 if p["tf"] == 1 else 60, **p["s"], **SETUPS[p["setup"]])


def one(p):
    t = run(**kw(p))
    daily = np.bincount(t.day.values.astype(int), weights=t.R.values, minlength=NDAYS).astype(np.float32) if len(t) else np.zeros(NDAYS, np.float32)
    cnt = np.bincount(t.day.values.astype(int), minlength=NDAYS).astype(np.int16) if len(t) else np.zeros(NDAYS, np.int16)
    return stat(t, 2025), stat(t, 2026), daily, cnt


if __name__ == "__main__":
    for tf in (1, 3, 5):
        for b in (5, 10, 20): get_bars(tf, b)
    for a in ANCHORS.values(): window_range(hm(a[0]))
    with ThreadPoolExecutor(4) as ex: res = list(ex.map(one, grid))
    df = pd.DataFrame(grid); df["stop"] = df.s.map(lambda s: f"{s['stop']:.0f}pt" if "stop" in s else f"{s['volk']:.2f}xrange")
    for y, k in ((25, 0), (26, 1)):
        for f in ("n", "perday", "pf", "avgR", "t"): df[f"{f}{y}"] = [r[k][f] for r in res]
    pickle.dump((df, np.array([r[2] for r in res]), np.array([r[3] for r in res])), open("/tmp/research/p2grid.pkl", "wb"))
    df.drop(columns="s").round(3).to_csv("grid_results.csv", index=False)
    show = ["setup", "stop", "rr", "minbody", "bos", "tf", "bias", "perday25", "pf25", "t25", "perday26", "pf26", "t26"]
    pd.set_option("display.width", 220); pd.set_option("display.max_columns", 30)
    print(len(df), "variants")
    ok = df[df.n25 >= 100]
    print("\nPer anchor: best t on 2025 with 100+ trades, then what it did in 2026")
    print(ok.loc[ok.groupby("a").t25.idxmax(), ["a"] + show].round(2).to_string(index=False))
    print("\nTop 15 by 2025 t"); print(ok.nlargest(15, "t25")[["a"] + show].round(2).to_string(index=False))
    print("\nMedian by anchor"); print(ok.groupby("a")[["pf25", "pf26", "perday25"]].median().round(3))
    for c in ("setup", "stop", "rr", "tf", "bias", "bos", "minbody"):
        x = ok[ok.a.str.startswith("NY 9:30")]; print("\nNY median by", c); print(x.groupby(c)[["pf25", "pf26", "perday25"]].median().round(3))
    print("\nshare PF>1.15:", (ok.pf25 > 1.15).mean().round(3), (ok.pf26 > 1.15).mean().round(3), "both", ((ok.pf25 > 1.15) & (ok.pf26 > 1.15)).mean().round(3),
          "rank corr", ok.t25.corr(ok.t26, method="spearman"))
