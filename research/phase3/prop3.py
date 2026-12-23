"""Prop simulation (Lucid Flex 25K, same rules as phase2/prop.py) for strategies whose stop changes daily.
Whole MNQ contracts sized to a dollar risk, one trade per account per day. Size picked on 2025, read on 2026."""
import itertools
from lib import *
from stress import noise_trail

@njit(cache=True, nogil=True)
def sim(P, S, n, seed, re, rf, target=1250., DD=1000., cons=.4, maxpay=5):
    """P = $ result and S = $ risk of one contract, per trade."""
    np.random.seed(seed); ps = 0; paid = 0.; te = 0; m = len(P); anyp = 0
    for _ in range(n):
        bal = peak = best = 0.; ok = False
        for _d in range(120):
            fl = min(peak - DD, 100.); q = np.random.randint(m)
            c = max(1, int(min(re, bal - fl) // S[q]))      # always at least 1 contract: a nearly dead account takes its last shot
            r = c * P[q]; bal += r; te += 1; best = max(best, r)
            if bal <= fl: break
            peak = max(peak, bal)
            if bal >= target and best <= cons * bal: ok = True; break
        if not ok: continue
        ps += 1; bal = peak = cyc = 0.; w = k = 0
        for _d in range(250):
            fl = 100. if k > 0 else min(peak - DD, 100.); q = np.random.randint(m)
            c = max(1, int(min(rf, bal - fl) // S[q])); te += 1
            r = c * P[q]; bal += r; cyc += r
            if bal <= fl: break
            peak = max(peak, bal); w += r >= 100
            if w >= 5 and cyc > 0:
                a = min(1000., .5 * bal)
                if a >= 500:
                    paid += .9 * a; bal -= a; k += 1; w = 0; cyc = 0.
                    if k >= maxpay: break
        anyp += k > 0
    return ps / n, paid / n, te / n, anyp / n

SIZES = list(itertools.product([150., 200., 250., 350.], [100., 175., 250.]))
def evaluate(name, t, fee=76.):
    g = {y: ((t.pnl[t.year == y] * PV).values, (t.stop[t.year == y] * PV + 2).values, (YEAR == y).sum()) for y in (2025, 2026)}
    def net(y, z, n=30000, flat=False):
        P, S, nd = g[y]; P = P - (P / S).mean() * S if flat else P
        ps, paid, te, a = sim(P, S, n, 3, *z); return 21 * len(P) / nd / te * (paid - fee), ps, paid, a, 21 * len(P) / nd / te
    z = max(SIZES, key=lambda z: net(2025, z, 6000)[0]); x, y, f = net(2025, z), net(2026, z), net(2026, z, flat=True)
    s = stat(t, 2026)
    print(f"{name:40s} ${z[0]:.0f}/{z[1]:.0f} | 2025 {x[2]/fee:.1f}x ${x[0]:.0f}/mo | 2026 {s['perday']:.1f}/d PF {s['pf']:.2f} pass {y[1]:.0%} any payout {y[3]:.0%} {y[2]/fee:.1f}x {y[4]:.1f} evals/mo ${y[0]:.0f}/mo | no edge {f[2]/fee:.1f}x ${f[0]:.0f}/mo", flush=True)

if __name__ == "__main__":
    from prop import _sim as old
    q = run(); q = q[q.year == 2026]; P = (q.pnl * PV).values; a = sim(P, np.full(len(P), 82.), 40000, 1, 250., 250.); b = old(P, 40000, 1, 3, 3, 82., 1250., 1000., .4, 5)
    print("check against phase2, 3 MNQ: pass %.3f/%.3f paid %.0f/%.0f trades %.1f/%.1f" % (a[0], b[0], a[1], b[1], a[2], b[3] + b[4]))
    c = ["day", "i", "dir", "stop", "pnl", "R", "year"]; ny = run()
    print("median stop, points:", {k: round(float((k * RANGE)[YEAR == 2026].mean())) for k in (.15, .25)})
    evaluate("NY open (in U7)", ny); evaluate("ORB 5m, 10R", execute(orb())); evaluate("Noise area, published", noise_published())
    N = {(sk, rr): noise_trail(sk, rr) for sk in (.15, .25) for rr in (1.5, 2.5, 99.)}
    for (sk, rr), t in N.items(): evaluate(f"Noise each half hour, {sk} range, RR {rr:g}", t)
    for (sk, rr) in ((.15, 2.5), (.25, 2.5), (.25, 99.)): evaluate(f"NY open + noise {sk}, RR {rr:g}", pd.concat([ny[c], N[sk, rr][c]]))
