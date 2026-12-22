using System; using System.Collections.Generic; using System.Linq; using NinjaTrader.Cbi; using NinjaTrader.NinjaScript.AddOns;
public static class T {
 static int fails=0;
 static void Expect(string name, string got, bool blocked){ bool b=got!=null; Console.WriteLine((b==blocked?"PASS ":"FAIL ")+name+" -> "+(got??"allowed")); if(b!=blocked) fails++; }
 static Eng Setup(){
  PXStore.Firms=new List<PXFirm>{ new PXFirm{Firm="Lucid Flex 50K",Company="Lucid"}, new PXFirm{Firm="Lucid Pro 50K",Company="Lucid"}, new PXFirm{Firm="MFFU Rapid 50K",Company="MFFU"}, new PXFirm{Firm="TradeDay EOD 50K",Company="TradeDay"}, new PXFirm{Firm="FundedNext Rapid Pro 50K",Company="FundedNext"}, new PXFirm{Firm="OldName",Company=""} };
  PXStore.Accounts=new List<PXAccount>{ new PXAccount{Account="L1",Firm="Lucid Flex 50K"}, new PXAccount{Account="L2",Firm="Lucid Pro 50K"}, new PXAccount{Account="M1",Firm="MFFU Rapid 50K"}, new PXAccount{Account="M2",Firm="MFFU Rapid 50K"}, new PXAccount{Account="T1",Firm="TradeDay EOD 50K"}, new PXAccount{Account="N1",Firm="FundedNext Rapid Pro 50K"}, new PXAccount{Account="O1",Firm="OldName"}, new PXAccount{Account="O2",Firm="OldName"} };
  PXStore.Set.Clear();
  var e=new Eng();
  foreach(var a in PXStore.Accounts){ var ac=new Account{Name=a.Account}; e.all.Add(ac); if(a.Account!="M2") e.accts[a.Account]=ac; e.rt[a.Account]=new PXRuntime(); }
  return e;
 }
 static PXAccount A(string n){ return PXStore.Accounts.First(x=>x.Account==n); }
 static Account AC(Eng e,string n){ return e.all.First(x=>x.Name==n); }
 static void Pos(Eng e,string acct,string sym,int dir,int q){ AC(e,acct).Positions.Add(new Position{Instrument=Instrument.Of(sym),MarketPosition=dir>0?MarketPosition.Long:MarketPosition.Short,Quantity=q}); }
 public static void Main(){
  Eng e;
  e=Setup(); Expect("nothing open, long M1", e.Check(A("M1"),1), false);
  e=Setup(); Pos(e,"M1","MNQ",1,3); Expect("M1 long MNQ, M2 wants short (same firm, M2 not in engine map)", e.Check(A("M2"),-1), true);
  e=Setup(); Pos(e,"M2","MNQ",1,3); Expect("M2 long (not hooked), M1 wants short", e.Check(A("M1"),-1), true);
  e=Setup(); Pos(e,"M1","MNQ",1,3); Expect("M1 long, M2 wants long", e.Check(A("M2"),1), false);
  e=Setup(); Pos(e,"M1","MNQ",1,3); Expect("M1 long MFFU, T1 wants short (other firm, Firm scope)", e.Check(A("T1"),-1), false);
  e=Setup(); Pos(e,"M1","MNQ",1,3); PXStore.Set["HedgeGuard"]="All"; Expect("same with HedgeGuard=All", e.Check(A("T1"),-1), true);
  e=Setup(); Pos(e,"M1","MNQ",1,3); Expect("M1 long MFFU, L1 wants short (Lucid bans cross-firm)", e.Check(A("L1"),-1), true);
  e=Setup(); Pos(e,"L1","MNQ",1,3); Expect("L1 long Lucid, N1 wants short (Lucid side breaks its rule)", e.Check(A("N1"),-1), true);
  e=Setup(); Pos(e,"L1","MNQ",1,3); PXStore.Set["HedgeCrossFirm"]=""; Expect("same with HedgeCrossFirm empty", e.Check(A("N1"),-1), false);
  e=Setup(); Pos(e,"L1","MNQ",1,3); Expect("L1 long Flex, L2 Pro wants short (same company, different plan)", e.Check(A("L2"),-1), true);
  e=Setup(); Pos(e,"N1","MES",-1,2); Pos(e,"N1","MCL",1,1); e.rt["N1"]=new PXRuntime(); Expect("N1 short MES (correlated), N1? no: other FN acct none; M1 wants long", e.Check(A("M1"),1), false);
  e=Setup(); PXStore.Accounts.Add(new PXAccount{Account="N2",Firm="FundedNext Rapid Pro 50K"}); var n2=new Account{Name="N2"}; e.all.Add(n2); e.accts["N2"]=n2; Pos(e,"N2","MES",-1,2); Expect("N2 short MES, N1 wants long MNQ (correlated, same firm)", e.Check(A("N1"),1), true);
  e=Setup(); Pos(e,"M1","MCL",-1,1); Expect("M1 short crude, M2 wants long MNQ (unrelated)", e.Check(A("M2"),1), false);
  e=Setup(); e.rt["M1"]=new PXRuntime{InTrade=true,ExitsPlaced=false,Dir=1}; Expect("M1 U7 entry in flight long, M2 wants short", e.Check(A("M2"),-1), true);
  e=Setup(); e.rt["M1"]=new PXRuntime{InTrade=true,ExitsPlaced=true,Dir=1}; Expect("M1 trade closed but not yet detected (flat, exits placed), M2 short", e.Check(A("M2"),-1), false);
  e=Setup(); AC(e,"M1").Orders.Add(new Order{Name="manual",Instrument=Instrument.Of("NQ"),OrderAction=OrderAction.SellShort,OrderState=OrderState.Working}); Expect("M1 working sell-short NQ limit, M2 wants long", e.Check(A("M2"),1), true);
  e=Setup(); AC(e,"M1").Orders.Add(new Order{Name="manual",Instrument=Instrument.Of("NQ"),OrderAction=OrderAction.SellShort,OrderState=OrderState.Cancelled}); Expect("cancelled order ignored", e.Check(A("M2"),1), false);
  e=Setup(); Pos(e,"M1","MNQ",1,2); AC(e,"M1").Orders.Add(new Order{Name="PB-stop",Instrument=Instrument.Of("MNQ"),OrderAction=OrderAction.Sell,OrderState=OrderState.Working}); AC(e,"M1").Orders.Add(new Order{Name="manual-exit",Instrument=Instrument.Of("MNQ"),OrderAction=OrderAction.SellShort,OrderState=OrderState.Working}); Expect("M1 long with exit orders; M2 long allowed", e.Check(A("M2"),1), false);
  e=Setup(); Pos(e,"M1","MNQ",1,1); Expect("partial fill (1 of 3) still counts", e.Check(A("M2"),-1), true);
  e=Setup(); Pos(e,"O1","MNQ",1,1); Expect("firm row with blank Company falls back to firm name", e.Check(A("O2"),-1), true);
  e=Setup(); Pos(e,"M1","MNQ",1,3); PXStore.Set["HedgeGuard"]="Off"; Expect("HedgeGuard=Off", e.Check(A("M2"),-1), false);
  Console.WriteLine(fails==0?"ALL PASS":fails+" FAILED");
 }
}
