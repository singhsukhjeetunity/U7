"""Writes every noise-area trade of the frozen pick, so the U7 version can be checked against it signal by signal."""
from lib import *
from stress import noise_trail
from final import STOPK
t = noise_trail(STOPK, 2.5)
ts = d.et.dt.strftime("%Y-%m-%d %H:%M").values
pd.DataFrame(dict(signal_bar_et=ts[t.i], contract=d.contract.values[t.i], side=np.where(t.dir > 0, "LONG", "SHORT"), signal_close=C[t.i],
    vwap=VWAP[t.i].round(2), stop_points=t.stop.round(2), exit_bar_et=ts[t.j.astype(int)], points_after_costs=t.pnl.round(2), R=t.R.round(3))).to_csv("noise_signals.csv", index=False)
print(len(t))
