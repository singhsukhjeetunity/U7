"""Wide scan with no theory: at every half hour of the 23-hour day, follow or fade the last 30/60/120/240 minutes and hold 30/60/120.
Only useful if the best beats what luck gives for this many tries."""
from lib import *
T = [m % 1440 for m in range(1110, 1110 + 22 * 60, 30)]            # 18:30 to 16:00
P = np.array([[px(k, m) for m in T] for k in range(NDAYS)]); cost = COMM + 2 * SLIP
res = []; S = []
for a in (1, 2, 4, 8):
    for h in (1, 2, 4):
        for n in range(a, len(T) - h):
            r = P[:, n + h] - P[:, n]; s = np.sign(P[:, n] - P[:, n - a]); vol = pd.Series(np.abs(r)).rolling(20, min_periods=10).mean().shift(1).values
            for side in (1, -1):
                S.append(np.nan_to_num((side * s * r - cost * (s != 0)) / vol)); res.append((T[n], a * 30, h * 30, side))
S = np.array(S); y5, y6 = YEAR == 2025, YEAR == 2026
t = lambda X: X.mean(1) / X.std(1) * np.sqrt(X.shape[1])
a, b, c = t(S[:, y5]), t(S[:, y6]), t(S); rng = np.random.default_rng(1)
Z = (S - S.mean(1, keepdims=True)) / S.std(1, keepdims=True); W = rng.multinomial(NDAYS, np.ones(NDAYS) / NDAYS, 2000).T
null = (Z @ W).max(0) / np.sqrt(NDAYS)
print(len(S), "rules. best t both years %.2f; luck gives median %.2f, 95%% %.2f, p=%.2f" % (c.max(), np.median(null), np.quantile(null, .95), (null >= c.max()).mean()))
print("corr of 2025 t with 2026 t: %.2f" % np.corrcoef(a, b)[0, 1])
o = np.argsort(-a)[:15]; print("best 15 on 2025 ->2026 t: mean %.2f" % b[o].mean())
for i in np.argsort(-c)[:8]: m, l, h, s = res[i]; print(f"  {m//60:02d}:{m%60:02d} {'follow' if s>0 else 'fade'} last {l}m hold {h}m  t25 {a[i]:.2f} t26 {b[i]:.2f}")
