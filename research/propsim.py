import sys; sys.path.insert(0,"/tmp/research")
from jj import *
rng=np.random.default_rng(1)
SESS=[("NY",930,1100),("PM",1400,1500),("6PM",1800,1900),("8PM",2000,2100)]
def Rs(t,y=2026):
    g=t[t.year==y]; return (g.pnl/g.stop).values
def sim(R, n=20000, DD=1000, target=1500, fee=100, risk_eval=250, risk_fund=150, windays=5, daymin=100, paymin=500, cap=1000, split=0.9, maxpay=5, maxdays=60):
    passed=0; payouts_total=0; npay=0; days_eval=[]
    for k in range(n):
        bal=0; peak=0; d=0; ok=False
        while d<maxdays:
            bal+=risk_eval*R[rng.integers(len(R))]; d+=1
            peak=max(peak,bal); floor=min(peak-DD,0)
            if bal<=floor: break
            if bal>=target: ok=True; break
        if not ok: continue
        passed+=1; days_eval.append(d)
        # funded: start 0, EOD trailing floor locks at start
        bal=0; peak=0; cyc=0; wd=0; pays=0
        for d in range(250):
            r=risk_fund*R[rng.integers(len(R))]; bal+=r; cyc+=r
            if r>=daymin: wd+=1
            peak=max(peak,bal); floor=min(peak-DD,0)
            if bal<=floor-1000+DD and bal<=floor: break
            if wd>=windays and cyc>0 and bal>0:
                amt=min(cap,bal)
                if amt>=paymin:
                    payouts_total+=amt*split; bal-=amt; pays+=1; npay+=1; cyc=0; wd=0
                    if pays>=maxpay: break
    pr=passed/n
    ev=payouts_total/n-fee
    return dict(pass_rate=round(pr,3), payouts_per_eval=round(npay/n,2), payout_per_eval=round(payouts_total/n), net_per_eval=round(ev), roi=round((payouts_total/n)/fee,2), eval_days=round(np.mean(days_eval),1) if days_eval else None)
if __name__=="__main__":
    cands={
     "JJ base 25/1.25 (your backtest)": run(make_jj(),SESS),
     "NY continuation 40/2.5 (best robust)": run(make_jj(stop=40,rr=2.5,minbody=1.5,bos=10),[("NY",930,1100)]),
    }
    for name,t in cands.items():
        R=Rs(t); print(name, "2026 avg R=%+.3f n=%d"%(R.mean(),len(R)))
        print("   ", sim(R))
    # pure zero-edge coin flip at 1:1.25 minus costs ~0.04R
    R0=np.where(rng.random(100000)<1/2.25,1.25,-1.0)-0.04
    print("zero-edge coin flip 1:1.25 (minus costs) avgR=%+.3f"%R0.mean(), sim(R0))
