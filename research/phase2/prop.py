"""Prop-account simulation, Lucid Flex 25K (proptradingvibes.com, Dec 2026: $76; third-party, unconfirmed).
One trade per account per day. Whole MNQ contracts. Eval: +$1,250, best day <= 40% of profit. Drawdown $1,000 end of day,
funded floor stops rising at start + $100 and a payout locks it there. Payout: 5 days of $100+, 50% of profit, $500 min, $1,000 cap, 90% split, 5 payouts max."""
from core import *

@njit(cache=True, nogil=True)
def _sim(P, n, seed, ce, cf, stop_risk, target, DD, cons, maxpay):
    """P = $ result of one trade per contract. Returns passes, $ paid out, payouts, eval trades, funded trades."""
    np.random.seed(seed)
    ps = 0; paid = 0.0; npay = 0; te = 0; tf = 0; m = len(P)
    for _ in range(n):
        bal = 0.0; peak = 0.0; best = 0.0; ok = False
        for _d in range(120):
            fl = min(peak - DD, 100.0)
            c = min(ce, max(1, int((bal - fl) // stop_risk)))
            r = c * P[np.random.randint(m)]; bal += r; te += 1; best = max(best, r)
            if bal <= fl: break
            peak = max(peak, bal)
            if bal >= target and best <= cons * bal: ok = True; break
        if not ok: continue
        ps += 1; bal = 0.0; peak = 0.0; cyc = 0.0; w = 0; k = 0
        for _d in range(250):
            fl = 100.0 if k > 0 else min(peak - DD, 100.0)
            c = min(cf, max(1, int((bal - fl) // stop_risk)))
            r = c * P[np.random.randint(m)]; bal += r; cyc += r; tf += 1
            if bal <= fl: break
            peak = max(peak, bal)
            if r >= 100: w += 1
            if w >= 5 and cyc > 0:
                a = min(1000.0, 0.5 * bal)
                if a >= 500:
                    paid += .9 * a; bal -= a; npay += 1; k += 1; w = 0; cyc = 0.0
                    if k >= maxpay: break
    return ps / n, paid / n, npay / n, te / n, tf / n

def sim(t, ce, cf, n=40000, seed=1, target=1250., DD=1000., cons=.4, maxpay=5):
    P = (t.pnl * PV).values; return _sim(P, n, seed, ce, cf, float(t.stop.iloc[0]) * PV + 2, target, DD, cons, maxpay)

if __name__ == "__main__":
    FEE = 76.0
    print("size chosen on 2025 only; ROI = payout per $ of eval fee; fee $%.2f and the older $100 assumption" % FEE)
    for stop, rr in ((40., 1.25), (40., 2.), (40., 2.5), (40., 3.)):
        t = run(stop=stop, rr=rr); a, b = t[t.year == 2025], t[t.year == 2026]
        g = {(ce, cf): sim(a, ce, cf, 8000)[1] for ce in range(2, 9) for cf in range(1, 7)}
        ce, cf = max(g, key=g.get)
        flat = lambda x: x.assign(pnl=x.pnl - x.pnl.mean() )   # same trades with the edge removed
        for nm, x in (("2025", a), ("2026", b), ("2026 no edge", flat(b)), ("2026 -half edge", b.assign(pnl=b.pnl - b.pnl.mean() / 2))):
            p, pay, k, te, tf = sim(x, ce, cf); mo = 21 * len(b) / 239 / (te + tf)
            print(f"RR {rr} eval {ce} / funded {cf} MNQ | {nm:15s} PF {pf(x.pnl):.2f} pass {p:.0%} payouts/eval {k:.2f} paid ${pay:.0f} ROI {pay/FEE:.1f}x (${100} fee: {pay/100:.1f}x) trades/eval {te+tf:.0f} -> {mo:.1f} evals/mo, net ${mo*(pay-FEE):.0f}/mo")
    t = run(); b = t[t.year == 2026]; t25 = t[t.year == 2025]; rng = np.random.default_rng(5)
    g = {(ce, cf): sim(t25, ce, cf, 8000)[1] for ce in range(2, 9) for cf in range(1, 7)}; ce, cf = max(g, key=g.get)
    for nm, x in (("2026", b), ("both years", t)):
        by = [q for _, q in x.groupby("day")]; r = []; f = []
        for s in range(400):
            z = pd.concat([by[i] for i in rng.integers(0, len(by), len(by))]); r.append(sim(z, ce, cf, 4000, s)[1]); f.append(pf(z.pnl))
        r, f = np.array(r), np.array(f)
        print(f"day bootstrap {nm}: PF 90% range {np.quantile(f,.05):.2f}-{np.quantile(f,.95):.2f}, P(PF>1.15) {np.mean(f>1.15):.0%}, P(PF>1) {np.mean(f>1):.0%}; ROI at $76 fee {np.quantile(r,.05)/FEE:.1f}-{np.quantile(r,.95)/FEE:.1f}x; at $100 {np.quantile(r,.05)/100:.1f}-{np.quantile(r,.95)/100:.1f}x, P(>2x) {np.mean(r>200):.0%}")
