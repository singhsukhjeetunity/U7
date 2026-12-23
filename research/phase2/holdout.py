"""The deciding test. Run the frozen setup ONCE on years never looked at (MNQ before 2025), rule written on 2026-12-23:
PASS   profit factor > 1.15 and t > 1.65      FAIL   profit factor < 1.05      otherwise UNCLEAR: stay on sim.
Do not change the setup after seeing the output; that would use these years up."""
from core import *
from prop import _sim

FROZEN = dict(anchor=930, entry_end=1100, exit_hm=1100, stop=40., rr=2.5, minbody=1.0, bos=10, tf=1, bias=1, ext=.375, revmin=35, cooldown=2)

if __name__ == "__main__":
    new = YEAR < 2025
    if not new.any(): raise SystemExit("No days before 2025 in this file, so there is nothing unseen to test.")
    def line(label, t, days):
        s = stat(t, days=days); print(f"{label:28s} n={s['n']} /day={s['perday']:.2f} PF={s['pf']:.2f} avgR={s['avgR']:+.3f} t={s['t']:.2f}"); return s
    t = run(**FROZEN); s = line("Frozen setup, unseen years", t, new)
    for y in np.unique(YEAR[new]): line(f"  {y}", t, new & (YEAR == y))
    line("Stop = 0.20 x daily range", run(**{**FROZEN, "volk": .2}), new)       # information only
    line("Frozen, 4 ticks slippage", run(**FROZEN, slip=1.0), new)              # information only
    P = (t.pnl[new[t.day.values.astype(int)]] * PV).values
    ps, paid, _, te, tf = _sim(P, 30000, 1, 3, 3, 82., 1250., 1000., .4, 5)
    print(f"Prop simulation, 3 MNQ: pass {ps:.0%}, paid ${paid:.0f} per eval, {paid/76:.1f}x a $76 fee")
    print("VERDICT:", "PASS" if s["pf"] > 1.15 and s["t"] > 1.65 else "FAIL" if s["pf"] < 1.05 else "UNCLEAR, stay on sim")
