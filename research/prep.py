import pandas as pd, numpy as np
df = pd.read_pickle("/tmp/research/raw.pkl")
df["et"] = df.dt.dt.tz_localize("UTC").dt.tz_convert("America/New_York").dt.tz_localize(None)  # bar END time, ET
df["tdate"] = (df.et + pd.Timedelta(hours=6)).dt.normalize()   # trading day: 18:00 ET rolls to next date
# choose the most-traded contract per trading day
vol = df.groupby(["tdate","contract"]).v.sum().reset_index()
best = vol.loc[vol.groupby("tdate").v.idxmax(), ["tdate","contract"]]
d = df.merge(best, on=["tdate","contract"]).sort_values("et").reset_index(drop=True)
d = d[d.tdate.dt.dayofweek < 5]
d = d[["et","tdate","contract","o","h","l","c","v"]].reset_index(drop=True)
print(len(d), d.tdate.nunique(), d.et.min(), d.et.max())
print(d.groupby(d.tdate.dt.year).tdate.nunique())
d.to_pickle("/tmp/research/cont.pkl")
