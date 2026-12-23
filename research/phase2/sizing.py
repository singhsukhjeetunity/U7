"""Size per stage for the setup already in U7 (NY 9:30-11:00, stop 40, RR 2.5, body 1.0, BOS 10, cooldown 2)."""
from core import *
from prop import _sim
t = run(); rows = []
for ce in (1, 2, 3, 4, 5):
    for cf in (1, 2, 3):
        r = dict(eval_MNQ=ce, funded_MNQ=cf)
        for y, nd in ((2025, 259), (2026, 239)):
            P = (t.pnl[t.year == y] * PV).values
            for tag, Q in ((str(y), P), ("noedge", P - P.mean())):
                ps, paid, k, te, tf = _sim(Q, 30000, 3, ce, cf, 82., 1250., 1000., .4, 5); ev = 21 * len(P) / nd / (te + tf)
                r.update({f"pass_{tag}": ps, f"paid_{tag}": paid, f"trades_{tag}": te + tf, f"net76_{tag}": ev * (paid - 76.), f"net100_{tag}": ev * (paid - 100)})
        rows.append(r)
x = pd.DataFrame(rows); pd.set_option("display.width", 250); pd.set_option("display.max_columns", 40)
print(x.round(2).to_string(index=False)); x.round(3).to_csv("sizing_results.csv", index=False)
