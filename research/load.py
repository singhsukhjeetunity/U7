import pandas as pd, numpy as np, glob, os, sys
src = sys.argv[1]
frames = []
for f in sorted(glob.glob(os.path.join(src, "*.txt"))):
    c = os.path.basename(f).split(".")[0]
    d = pd.read_csv(f, sep=";", header=None, names=["dt","o","h","l","c","v"])
    d["dt"] = pd.to_datetime(d["dt"], format="%Y%m%d %H%M%S")
    d["contract"] = c
    frames.append(d)
df = pd.concat(frames)
# check time zone: volume by hour-minute
df["hm"] = df.dt.dt.hour*100 + df.dt.dt.minute
vol = df.groupby("hm").v.mean().sort_values(ascending=False)
print(vol.head(10))
df.to_pickle("/tmp/research/raw.pkl")
