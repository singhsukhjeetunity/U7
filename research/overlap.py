import sys; sys.path.insert(0,"/tmp/research")
from jj import *
import itertools, multiprocessing as mp
ALL=[("830",830,925),("NY",930,1100),("PM",1400,1500),("6PM",1800,1900),("8PM",2000,2100)]
def run_overlap(signal_fn, sessions, cooldown=0):
    """Every signal opens its own trade (one account per signal); trades may overlap.
       cooldown: min bars between two signals."""
    trades=[]
    for di in range(len(day_start)):
        a,b=day_start[di],day_end[di]
        st={s[0]:dict(fair=None,opendir=0,revs=0,fi=None,n=0) for s in sessions}
        last=-10**9
        for i in range(a,b-1):
            hm=HM[i]
            for sn,fair_hm,end_hm in sessions:
                s=st[sn]
                if fair_hm==1800 and hm==1801 and s['fi'] is None:
                    s['fair']=O[i]; s['fi']=i-1; s['opendir']=1 if C[i]>=O[i] else -1; continue
                if hm==fair_hm: s['fair']=C[i]; s['fi']=i; s['opendir']=0; continue
                if s['fi'] is not None and i==s['fi']+1: s['opendir']=1 if C[i]>=O[i] else -1; continue
                if s['opendir']==0 or s['fi'] is None: continue
                if not (hm_to_min(fair_hm) < hm_to_min(hm) < hm_to_min(end_hm)): continue
                if i-last<=cooldown: continue
                sig=signal_fn(i,s)
                if not sig: continue
                dr,sp,tp,isrev=sig
                if isrev: s['revs']+=1
                last=i
                entry=O[i+1]+dr*SLIP; stop=entry-dr*sp; tgt=entry+dr*tp
                ex=None; j=i+1
                while j<b:
                    if (L[j]<=stop) if dr>0 else (H[j]>=stop): ex=stop-dr*SLIP; break
                    if (H[j]>=tgt) if dr>0 else (L[j]<=tgt): ex=tgt; break
                    if HM[j]==end_hm or j==b-1: ex=C[j]-dr*SLIP; break
                    j+=1
                trades.append((di,YEAR[i],sn,dr,entry,ex,sp,dr*(ex-entry)-COMM_PTS,'',j-i))
    return pd.DataFrame(trades,columns=["day","year","sess","dir","entry","exit","stop","pnl","how","bars"])
def stats(t,y):
    g=t[t.year==y]
    if len(g)<50: return (len(g),0,0,0)
    gw=g.pnl[g.pnl>0].sum(); gl=-g.pnl[g.pnl<0].sum()
    days=(pd.Series(YEAR[day_start])==y).sum()
    return (len(g), gw/gl if gl>0 else 9, g.pnl.mean(), len(g)/days)
def job(p):
    stop,rr,mb,bos,cont,rev,ss,cd=p
    t=run_overlap(make_jj(stop=stop,rr=rr,minbody=mb,bos=bos,allow_cont=cont,allow_rev=rev),[s for s in ALL if s[0] in ss],cooldown=cd)
    return p,stats(t,2025),stats(t,2026)
grid=list(itertools.product([15,25,40,60],[1.0,1.5,2.5],[0.5,1.0,1.5],[3,10],[True],[True,False],[("NY",),("NY","PM"),("830","NY","PM","6PM","8PM")],[0,2]))
if __name__=="__main__":
    with mp.Pool(4) as pool: res=pool.map(job,grid)
    import pickle; pickle.dump(res,open("/tmp/research/grid_overlap.pkl","wb"))
    ok=[r for r in res if r[1][1]>1.1 and r[2][1]>1.1]
    ok.sort(key=lambda r:-r[2][3])
    print("pass both years PF>1.1:",len(ok),"of",len(res))
    for p,a,b in ok[:30]: print(p,"| 2025 n=%d PF=%.2f pts=%+.2f /day=%.1f"%a,"| 2026 n=%d PF=%.2f pts=%+.2f /day=%.1f"%b)
