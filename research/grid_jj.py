import sys; sys.path.insert(0,"/tmp/research")
from jj import *
import itertools, multiprocessing as mp
ALL=[("830",830,925),("NY",930,1100),("PM",1400,1500),("6PM",1800,1900),("8PM",2000,2100)]
def stats(t,y):
    g=t[t.year==y]
    if len(g)<50: return (len(g),0,0)
    gw=g.pnl[g.pnl>0].sum(); gl=-g.pnl[g.pnl<0].sum()
    return (len(g), gw/gl if gl>0 else 9, g.pnl.mean())
def job(p):
    stop,rr,mb,bos,cont,rev,ss=p
    t=run(make_jj(stop=stop,rr=rr,minbody=mb,bos=bos,allow_cont=cont,allow_rev=rev),[s for s in ALL if s[0] in ss])
    return p,stats(t,2025),stats(t,2026)
grid=list(itertools.product([10,15,25,40],[0.75,1.0,1.5,2.5],[0.5,1.0,1.5],[3,10],[True,False],[True,False],[("NY",),("830","NY","PM","6PM","8PM")]))
grid=[g for g in grid if g[4] or g[5]]
if __name__=="__main__":
    with mp.Pool(4) as pool: res=pool.map(job,grid)
    import pickle; pickle.dump(res,open("/tmp/research/grid_jj.pkl","wb"))
    res.sort(key=lambda r:-r[1][1])
    print("top by 2025 PF (train) -> 2026 (test)")
    for p,a,b in res[:25]: print(p, "train n=%d PF=%.2f pts=%+.2f"%a, "| test n=%d PF=%.2f pts=%+.2f"%b)
    import numpy as np
    pf_tr=np.array([r[1][1] for r in res]); pf_te=np.array([r[2][1] for r in res])
    print("configs",len(res),"train PF>1.1:",(pf_tr>1.1).sum(),"test PF>1.1:",(pf_te>1.1).sum(),"both:",((pf_tr>1.1)&(pf_te>1.1)).sum())
    print("corr train/test PF", np.corrcoef(pf_tr,pf_te)[0,1])
