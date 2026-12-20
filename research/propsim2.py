import sys; sys.path.insert(0,"/tmp/research")
from overlap import *
from propsim import sim
for label,kw,ss in [("NY 40/2.5",dict(stop=40,rr=2.5,minbody=1.0,bos=10),[("NY",930,1100)]),
                    ("NY+PM 40/2.5",dict(stop=40,rr=2.5,minbody=1.0,bos=10),[("NY",930,1100),("PM",1400,1500)]),
                    ("NY 40/1.25",dict(stop=40,rr=1.25,minbody=1.0,bos=10),[("NY",930,1100)])]:
    t=run_overlap(make_jj(**kw),ss,cooldown=2)
    for y in (2025,2026):
        g=t[t.year==y]; R=(g.pnl/g.stop).values
        print(label,y,"n=%d avgR=%+.3f"%(len(R),R.mean()),sim(R,n=10000))
