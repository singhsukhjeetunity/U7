import pandas as pd, numpy as np
d = pd.read_pickle("/tmp/research/cont.pkl")
O=d.o.values; H=d.h.values; L=d.l.values; C=d.c.values; V=d.v.values.astype(float)
ET=d.et; HM=(ET.dt.hour*100+ET.dt.minute).values
TD=d.tdate.values
YEAR=d.tdate.dt.year.values
N=len(d)
# day boundaries
day_start=np.r_[0, np.nonzero(TD[1:]!=TD[:-1])[0]+1]
day_end=np.r_[day_start[1:], N]
DAY=np.zeros(N,dtype=int)
for k,(a,b) in enumerate(zip(day_start,day_end)): DAY[a:b]=k
TICK=0.25; PV=2.0
COMM_PTS=1.24/PV          # $1.24 round trip per MNQ
SLIP=0.25                 # 1 tick on market entry, stop and time exits

def atr(n=14):
    pc=np.r_[C[0],C[:-1]]
    tr=np.maximum(H-L,np.maximum(abs(H-pc),abs(L-pc)))
    return pd.Series(tr).rolling(n).mean().values
ATR14=atr(14)
BODY=abs(C-O)

def hm_to_min(x): return (x//100)*60+x%100

def run(signal_fn, sessions, max_per_day=25, be_at=None, rearm=True, name=""):
    """Sequential engine. sessions: list of (name, fair_hm, end_hm). signal_fn(i, s) -> (dir, stop_pts, tgt_pts) or None
       evaluated on close of bar i, entry at open of bar i+1. be_at: move stop to entry once price moved be_at*stop."""
    trades=[]
    pos=0
    for di in range(len(day_start)):
        a,b=day_start[di],day_end[di]
        st={s[0]:dict(fair=None,opendir=0,revs=0,fi=None,n=0) for s in sessions}
        ntoday=0; pos=0; skip=False
        i=a
        while i<b-1:
            hm=HM[i]
            if pos!=0:
                # manage open trade on bar i
                hit_s = (L[i]<=stop) if pos>0 else (H[i]>=stop)
                hit_t = (H[i]>=tgt) if pos>0 else (L[i]<=tgt)
                ex=None
                if hit_s: ex=(stop - pos*SLIP, 'S')
                elif hit_t: ex=(tgt,'T')
                elif hm==sess_end or i==b-2: ex=(C[i]-pos*SLIP,'E')
                if ex is None and be_at is not None and not moved:
                    if (pos>0 and H[i]>=entry+be_at*stopd) or (pos<0 and L[i]<=entry-be_at*stopd):
                        stop=entry; moved=True
                if ex:
                    pnl=pos*(ex[0]-entry)-COMM_PTS
                    trades.append((di,YEAR[i],sname,pos,entry,ex[0],stopd,pnl,ex[1],i-ei))
                    pos=0; skip=rearm
                    i+=1; continue
                i+=1; continue
            for sn,fair_hm,end_hm in sessions:
                s=st[sn]
                if fair_hm==1800 and hm==1801 and s['fi'] is None:
                    # market reopens at 18:00: no bar closes at 18:00, so fair = first bar's open and that bar is the opening candle
                    s['fair']=O[i]; s['fi']=i-1; s['opendir']=1 if C[i]>=O[i] else -1; continue
                if hm==fair_hm: s['fair']=C[i]; s['fi']=i; s['opendir']=0; continue
                if s['fi'] is not None and i==s['fi']+1: s['opendir']=1 if C[i]>=O[i] else -1; continue
            if skip: skip=False; i+=1; continue
            if ntoday<max_per_day:
                for sn,fair_hm,end_hm in sessions:
                    s=st[sn]
                    if s['opendir']==0 or s['fi'] is None: continue
                    if not (hm_to_min(fair_hm) < hm_to_min(hm) < hm_to_min(end_hm)): continue
                    sig=signal_fn(i,s)
                    if sig:
                        dr,sp,tp,isrev=sig
                        pos=dr; entry=O[i+1]+dr*SLIP; stopd=sp
                        stop=entry-dr*sp; tgt=entry+dr*tp; moved=False
                        sname=sn; sess_end=end_hm; ei=i+1; ntoday+=1; s['n']+=1
                        if isrev: s['revs']+=1
                        break
            i+=1
    t=pd.DataFrame(trades,columns=["day","year","sess","dir","entry","exit","stop","pnl","how","bars"])
    return t

def report(t, label=""):
    ndays=len(day_start)
    out=[]
    for y,g in [("ALL",t)]+list(t.groupby("year")):
        days = ndays if y=="ALL" else int((pd.Series(YEAR[day_start])==y).sum())
        if len(g)==0: out.append(f"{y}: no trades"); continue
        gw=g.pnl[g.pnl>0].sum(); gl=-g.pnl[g.pnl<0].sum()
        pf=gw/gl if gl>0 else np.inf
        R=(g.pnl/g.stop)
        out.append(f"{y}: n={len(g)} /day={len(g)/days:.2f} PF={pf:.2f} win={ (g.pnl>0).mean():.0%} avgR={R.mean():+.3f} pts/trade={g.pnl.mean():+.2f} bars={g.bars.mean():.0f}")
    print(label, " | ".join(out))
