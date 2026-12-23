"""How much of the best result is luck? Day-block bootstrap of the best variant (White's reality check, studentised)."""
import pickle
from core import *
df, D, N = pickle.load(open("/tmp/research/p2grid.pkl", "rb"))
rng = np.random.default_rng(7)

def check(sel, days, label, B=1000, block=5):
    X = D[sel][:, days].astype(np.float32); n = X.shape[1]
    mu, sd = X.mean(1), X.std(1); X = X[sd > 0]; mu, sd = mu[sd > 0], sd[sd > 0]
    best = (mu / sd * np.sqrt(n)).max()
    Z = (X - mu[:, None]) / sd[:, None]
    W = np.zeros((n, B), np.float32)
    for b in range(B):
        s = rng.integers(0, n, n // block + 1)
        np.add.at(W, (((s[:, None] + np.arange(block)) % n).ravel()[:n], b), 1)
    null = (Z @ W).max(0) / np.sqrt(n)
    print(f"{label}: {len(X)} variants, best t {best:.2f}, luck alone gives median {np.median(null):.2f}, 95% {np.quantile(null, .95):.2f}, p={(null >= best).mean():.2f}")

ok = (df.n25 >= 100).values; ny = df.a.str.startswith("NY 9:30").values
check(ok, YEAR == 2025, "All anchors, 2025"); check(ok & ny, YEAR == 2025, "NY only, 2025"); check(ok, YEAR > 0, "All anchors, both years")
print("rank corr 2025 vs 2026: all %.2f, NY %.2f" % (df[ok].t25.corr(df[ok].t26, method="spearman"), df[ok & ny].t25.corr(df[ok & ny].t26, method="spearman")))
print("PF>1.15: 2025 %.1f%%, 2026 %.1f%%, both %.1f%%" % tuple(100 * x.mean() for x in (df[ok].pf25 > 1.15, df[ok].pf26 > 1.15, (df[ok].pf25 > 1.15) & (df[ok].pf26 > 1.15))))
