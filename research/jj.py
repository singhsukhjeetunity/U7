import sys; sys.path.insert(0,"/tmp/research")
from engine import *
SESS=[("NY",930,1100),("PM",1400,1500),("6PM",1800,1900),("8PM",2000,2100)]
def make_jj(stop=25, rr=1.25, minbody=1.0, bos=5, ext=15, revmin=35, place=None, revs_per_sess=1, allow_rev=True, allow_cont=True):
    hh=pd.Series(H).shift(1).rolling(bos).max().values
    ll=pd.Series(L).shift(1).rolling(bos).min().values
    def f(i,s):
        o,c=O[i],C[i]
        if not (BODY[i]>=minbody*ATR14[i] and BODY[i]>BODY[i-1]): return None
        bull=c>o; bear=c<o; fair=s['fair']
        tp=stop*rr
        if allow_cont:
            if s['opendir']==1 and bull and c>hh[i] and c>fair and (place is None or c-fair<=place*tp): return (1,stop,tp,False)
            if s['opendir']==-1 and bear and c<ll[i] and c<fair and (place is None or fair-c<=place*tp): return (-1,stop,tp,False)
        if allow_rev and s['revs']<revs_per_sess and (i-s['fi'])<=revmin:
            if bull and c>hh[i] and fair-c>=ext: return (1,stop,tp,True)
            if bear and c<ll[i] and c-fair>=ext: return (-1,stop,tp,True)
        return None
    return f
if __name__=="__main__":
    t=run(make_jj(),SESS); report(t,"JJ base 25/1.25")
    print(t.groupby("sess").pnl.agg(['count','mean','sum']))
