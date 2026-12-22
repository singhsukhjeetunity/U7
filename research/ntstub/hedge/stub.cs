using System; using System.Collections.Generic; using System.Linq;
namespace NinjaTrader.Cbi {
 public enum MarketPosition { Flat, Long, Short }
 public enum OrderState { Initialized, Submitted, Accepted, Working, PartFilled, Filled, Cancelled, Rejected, Unknown }
 public enum OrderAction { Buy, Sell, SellShort, BuyToCover }
 public class MasterInstrument { public string Name; }
 public class Instrument { public MasterInstrument MasterInstrument; public static Instrument Of(string n){ return new Instrument{ MasterInstrument=new MasterInstrument{Name=n}}; } }
 public class Position { public Instrument Instrument; public MarketPosition MarketPosition; public int Quantity; }
 public class Order { public string Name; public Instrument Instrument; public OrderAction OrderAction; public OrderState OrderState; }
 public class Account { public string Name; public List<Position> Positions=new List<Position>(); public List<Order> Orders=new List<Order>(); }
}
namespace NinjaTrader.NinjaScript.AddOns {
 using NinjaTrader.Cbi;
 public class PXFirm { public string Firm, Company; }
 public class PXAccount { public string Account, Firm; }
 public class PXRuntime { public bool InTrade, ExitsPlaced; public int Dir; }
 public static class PXStore { public static object Gate=new object(); public static List<PXAccount> Accounts=new List<PXAccount>(); public static List<PXFirm> Firms=new List<PXFirm>();
   public static Dictionary<string,string> Set=new Dictionary<string,string>();
   public static string S(string k,string d){ string v; return Set.TryGetValue(k,out v)?v:d; }
   public static PXFirm FindFirm(string n){ return Firms.FirstOrDefault(f=>f.Firm.Equals(n,StringComparison.OrdinalIgnoreCase)); } }
 public partial class Eng {
   public Instrument inst=Instrument.Of("MNQ");
   public Dictionary<string,Account> accts=new Dictionary<string,Account>();
   public Dictionary<string,PXRuntime> rt=new Dictionary<string,PXRuntime>();
   public List<Account> all=new List<Account>();
   Account FindAccount(string n){ return all.FirstOrDefault(x=>x.Name==n); }
   public string Check(PXAccount a,int sig){ return HedgeBlock(a, PXStore.FindFirm(a.Firm), sig); }
 }
}
