"""The frozen pick: NY open (already in U7) + noise area every half hour. Error bars, forward-test ranges, and the 3-eval test."""
from lib import *
from stress import noise_trail
from prop3 import sim

STOPK = float(os.environ.get("STOPK", .15))      # .25 also tested; its stop is over $300 a contract on volatile days, too big for a 25K account

def pick(slip=SLIP):
    a = run(slip=slip).assign(src="ny"); b = noise_trail(STOPK, 2.5, slip=slip).assign(src="noise")
    return pd.concat([x[["day", "i", "dir", "stop", "pnl", "R", "year", "src"]] for x in (a, b)]).sort_values(["day", "i"]).reset_index(drop=True)

if __name__ == "__main__":
    t = pick(); row("both together", t); row("  NY open", t[t.src == "ny"]); row("  noise area", t[t.src == "noise"])
    for s in (1., 2.): row(f"  both, {s*4:.0f} ticks slippage", pick(s))
    n = t[t.src == "noise"]; w = t.R > 0
    print("win rate: all %.2f, ny %.2f, noise %.2f; avg R %.3f; sd %.2f" % (w.mean(), w[t.src == "ny"].mean(), w[t.src == "noise"].mean(), t.R.mean(), t.R.std()))
    print("noise stop points 2026: 10%% %.0f median %.0f 90%% %.0f" % tuple(n.stop[n.year == 2026].quantile([.1, .5, .9])), "| latest", round(n.stop.iloc[-1], 1))
    by = {k: g for k, g in t.groupby("day")}; day = t.groupby("day").R.sum().reindex(range(NDAYS), fill_value=0).values
    cnt = t.groupby("day").size().reindex(range(NDAYS), fill_value=0).values
    print("days with no signal %.0f%%; busiest day %d; days where all trades lose %.0f%%" % (100 * (cnt == 0).mean(), cnt.max(), 100 * np.mean([(g.R < 0).all() for g in by.values()])))
    rng = np.random.default_rng(4); full = np.nonzero(np.isfinite(RANGE))[0]
    for y in (2026, 0):
        dd = full[YEAR[full] == y] if y else full; f = []; r = []
        for s in range(400):
            z = pd.concat([by[k] for k in rng.choice(dd, len(dd)) if k in by]); f.append(pf(z.R.values))
            r.append(sim((z.pnl * PV).values, (z.stop * PV + 2).values, 3000, s, 250., 250.)[1] / 76)
        f, r = np.array(f), np.array(r); print(f"{y or 'both years'}: PF 90% {np.quantile(f,.05):.2f}-{np.quantile(f,.95):.2f}, P(PF>1) {np.mean(f>1):.0%}, P(>1.15) {np.mean(f>1.15):.0%}; paid per fee $ 90% {np.quantile(r,.05):.1f}-{np.quantile(r,.95):.1f}, P(>2x) {np.mean(r>2):.0%}")
    P, S = (t.pnl * PV).values, (t.stop * PV + 2).values
    for nm, q in (("as tested", 0), ("half the edge", .5), ("no edge", 1)):
        ps, paid, te, anyp = sim(P - q * (P / S).mean() * S, S, 60000, 9, 250., 250.)
        print(f"{nm}: pass {ps:.0%} payout {anyp:.0%} paid/fee {paid/76:.1f}x | 3 evals: at least one pass {1-(1-ps)**3:.0%}, at least one payout {1-(1-anyp)**3:.0%}")
    for D in (5, 20, 60, 120):
        b = rng.choice(full, (20000, D)); s = day[b].sum(1); c = cnt[b].sum(1); e = day[full].mean() * D; s0 = s - e
        print(f"{D:3d} days: ~{c.mean():.0f} trades, R 5/50/95% {np.quantile(s,.05):.0f}/{np.median(s):.0f}/{np.quantile(s,.95):.0f}, P(loss) {np.mean(s<0):.0%}; with no edge P(as good as expected) {np.mean(s0>=e):.0%}")
    # opposite positions open together (matters for the hedge guard)
    m = n.merge(t[t.src == "ny"], on="day", suffixes=("", "2")); print("days with NY and noise on opposite sides", m[m.dir != m.dir2].day.nunique(), "of", NDAYS)
