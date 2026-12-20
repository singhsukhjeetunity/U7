import sys; sys.path.insert(0,"/tmp/research")
from jj import *
ALL=[("830",830,925),("NY",930,1100),("PM",1400,1500),("6PM",1800,1900),("8PM",2000,2100)]
for ss in ALL:
    t=run(make_jj(),[ss]); report(t,ss[0].ljust(4))
t=run(make_jj(),ALL); report(t,"ALL5")
for be in [0.5,1.0]:
    t=run(make_jj(),SESS,be_at=be); report(t,f"BE{be}")
for pl in [0.2,0.5,1.0]:
    t=run(make_jj(place=pl),SESS); report(t,f"place{pl}")
