import sys; sys.path.insert(0,"/tmp/research")
from engine import *
import itertools, multiprocessing as mp
# session VWAP from 9:30 ET (RTH)
pv=(H+L+C)/3
vw=np.full(N,np.nan); sd=np.full(N,np.nan)
for a,b in zip(day_start,day_end):
    idx=np.arange(a,b); m=(HM[idx]>930)&(HM[idx]<=1600)
    ii=idx[m]
    if len(ii)==0: continue
    cv=np.cumsum(V[ii]); cpv=np.cumsum(pv[ii]*V[ii]); cpv2=np.cumsum(pv[ii]**2*V[ii])
    mu=cpv/np.maximum(cv,1); var=np.maximum(cpv2/np.maximum(cv,1)-mu**2,0)
    vw[ii]=mu; sd[ii]=np.sqrt(var)
EMA_F=pd.Series(C).ewm(span=20).mean().values; EMA_S=pd.Series(C).ewm(span=60).mean().values
RTH=[("RTH",930,1555)]

def orb(minutes=15, stopmult=1.0, rr=1.5, maxbreaks=2):
    def f(i,s):
        k=i-s['fi']
        if k<=minutes: return None
        a=s['fi']+1; b=s['fi']+minutes
        if 'orh' not in s or s.get('orb_fi')!=s['fi']:
            s['orh']=H[a:b+1].max(); s['orl']=L[a:b+1].min(); s['orb_fi']=s['fi']; s['breaks']=0
        if s['breaks']>=maxbreaks: return None
        rng=s['orh']-s['orl']; sp=max(4,stopmult*rng*0.5); tp=sp*rr
        if C[i]>s['orh'] and C[i-1]<=s['orh']: s['breaks']+=1; return (1,sp,tp,False)
        if C[i]<s['orl'] and C[i-1]>=s['orl']: s['breaks']+=1; return (-1,sp,tp,False)
        return None
    return f

def vwap_rev(z=2.0, stop_atr=3.0, rr=1.0):
    def f(i,s):
        if np.isnan(sd[i]) or sd[i]<=0 or i-s['fi']<15: return None
        dz=(C[i]-vw[i])/sd[i]
        sp=max(4,stop_atr*ATR14[i]); tp=sp*rr
        if dz>z and C[i]<O[i]: return (-1,sp,tp,False)
        if dz<-z and C[i]>O[i]: return (1,sp,tp,False)
        return None
    return f

def vwap_trend(stop_atr=3.0, rr=2.0):
    # pullback to VWAP in direction of trend (EMA20>EMA60 and price above VWAP), entry on bar closing back away
    def f(i,s):
        if np.isnan(vw[i]) or i-s['fi']<15: return None
        sp=max(4,stop_atr*ATR14[i]); tp=sp*rr
        if EMA_F[i]>EMA_S[i] and L[i]<=vw[i]+0.5*ATR14[i] and C[i]>vw[i] and C[i]>O[i]: return (1,sp,tp,False)
        if EMA_F[i]<EMA_S[i] and H[i]>=vw[i]-0.5*ATR14[i] and C[i]<vw[i] and C[i]<O[i]: return (-1,sp,tp,False)
        return None
    return f

def mom(stop_atr=3.0, rr=1.5, look=30):
    # intraday momentum: trade in direction of return since open when a displacement bar confirms
    def f(i,s):
        if i-s['fi']<look: return None
        r=C[i]-s['fair']
        sp=max(4,stop_atr*ATR14[i]); tp=sp*rr
        if r>0 and BODY[i]>=ATR14[i] and C[i]>O[i] and C[i]>EMA_F[i]: return (1,sp,tp,False)
        if r<0 and BODY[i]>=ATR14[i] and C[i]<O[i] and C[i]<EMA_F[i]: return (-1,sp,tp,False)
        return None
    return f

def stats(t,y):
    g=t[t.year==y]
    if len(g)<30: return (len(g),0,0,0)
    gw=g.pnl[g.pnl>0].sum(); gl=-g.pnl[g.pnl<0].sum()
    days=(pd.Series(YEAR[day_start])==y).sum()
    return (len(g), gw/gl if gl>0 else 9, g.pnl.mean(), len(g)/days)
def job(spec):
    name,fn,kw=spec
    t=run(fn(**kw),RTH)
    return name,kw,stats(t,2025),stats(t,2026)
specs=[]
for m,sm,rr in itertools.product([5,15,30],[0.5,1.0],[1.0,2.0]): specs.append(("ORB",orb,dict(minutes=m,stopmult=sm,rr=rr)))
for z,sa,rr in itertools.product([1.5,2.0,2.5],[2.0,4.0],[0.5,1.0,2.0]): specs.append(("VWAPrev",vwap_rev,dict(z=z,stop_atr=sa,rr=rr)))
for sa,rr in itertools.product([2.0,3.0,5.0],[1.0,2.0,3.0]): specs.append(("VWAPtrend",vwap_trend,dict(stop_atr=sa,rr=rr)))
for sa,rr,lk in itertools.product([2.0,4.0],[1.0,2.0],[15,60]): specs.append(("Mom",mom,dict(stop_atr=sa,rr=rr,look=lk)))
if __name__=="__main__":
    with mp.Pool(4) as pool: res=pool.map(job,specs)
    for name,kw,a,b in sorted(res,key=lambda r:(r[0],-r[2][1])):
        print(name.ljust(9),kw,"| 2025 n=%d PF=%.2f pts=%+.2f /day=%.1f"%a,"| 2026 n=%d PF=%.2f pts=%+.2f /day=%.1f"%b)
