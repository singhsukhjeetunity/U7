using System; using System.Collections.Generic;
namespace NinjaTrader.Core { public static class Globals { public static string UserDataDir=""; public static DateTime MaxDate; public static GO GeneralOptions=new GO(); } public class GO { public TimeZoneInfo TimeZoneInfo; } }
namespace NinjaTrader.Cbi {
 public enum AccountItem { NetLiquidation, RealizedProfitLoss }
 public enum Currency { UsDollar }
 public enum ConnectionStatus { Connected, Disconnected }
 public enum MarketPosition { Flat, Long, Short }
 public enum OrderState { Initialized, Submitted, Accepted, TriggerPending, Working, ChangePending, ChangeSubmitted, CancelPending, CancelSubmitted, Cancelled, Rejected, PartFilled, Filled, Unknown }
 public enum OrderAction { Buy, Sell, SellShort, BuyToCover }
 public enum OrderType { Market, Limit, StopMarket, StopLimit, MIT }
 public enum OrderEntry { Manual, Automated }
 public enum TimeInForce { Day, Gtc }
 public enum ErrorCode { NoError }
 public class Position { public Instrument Instrument; public MarketPosition MarketPosition; public double AveragePrice; public int Quantity; }
 public class Order { public string Name; public OrderState OrderState; public double AverageFillPrice; public int Filled; public int Quantity; public double LimitPrice, StopPrice; public Instrument Instrument; public OrderType OrderType; public OrderAction OrderAction; }
 public class Execution { public Order Order; }
 public class ExecutionEventArgs : EventArgs { public Execution Execution; }
 public class OrderEventArgs : EventArgs { public Order Order; public OrderState OrderState; public int Quantity; public double AverageFillPrice; }
 public class PositionCollection : List<Position> {}
 public class Account { public static List<Account> All=new List<Account>(); public string Name; public ConnectionStatus ConnectionStatus; public PositionCollection Positions=new PositionCollection(); public List<Order> Orders=new List<Order>();
   public double Equity, Realized; public List<Order> Sent=new List<Order>(); public int Flattens;
   public double Get(AccountItem i, Currency c){return i==AccountItem.NetLiquidation?Equity:Realized;}
   public Order CreateOrder(Instrument i, OrderAction a, OrderType t, OrderEntry e, TimeInForce f, int q, double lp, double sp, string oco, string name, DateTime gtd, object x){return new Order{Instrument=i,OrderAction=a,OrderType=t,Quantity=q,Name=name,LimitPrice=lp,StopPrice=sp,OrderState=OrderState.Initialized};}
   public void Fire(Order o){ if(ExecutionUpdate!=null) ExecutionUpdate(this,new ExecutionEventArgs{Execution=new Execution{Order=o}}); }
   public void Submit(IEnumerable<Order> o){ foreach(Order x in o){ x.OrderState=OrderState.Working; Orders.Add(x); Sent.Add(x);} } public void Flatten(ICollection<Instrument> i){ Flattens++; Positions.Clear(); foreach(Order x in Orders) x.OrderState=OrderState.Cancelled; } public event EventHandler<ExecutionEventArgs> ExecutionUpdate; public event EventHandler<OrderEventArgs> OrderUpdate; }
 public class MasterInstrument { public string Name; public double PointValue; public double RoundToTickSize(double p){return Math.Round(p*4)/4;} public NinjaTrader.Data.TradingHours TradingHours; }
 public class Instrument { public string FullName; public MasterInstrument MasterInstrument; public static Instrument GetInstrument(string n){return new Instrument{FullName=n,MasterInstrument=new MasterInstrument{Name=n.Split(' ')[0],PointValue=2}};} }
}
namespace NinjaTrader.Data {
 public class TradingHours {}
 public enum BarsPeriodType { Minute }
 public class BarsPeriod { public BarsPeriodType BarsPeriodType; public int Value; }
 public class Bars { public int Count=3; public Func<int,DateTime> T; public Func<int,double> O, C;   // T, O, C: test prices, else a flat market now
   public DateTime GetTime(int i){return T==null?DateTime.Now:T(i);} public double GetOpen(int i){return O==null?GetClose(i):O(i);} public double GetClose(int i){return C==null?25000:C(i);} public double GetHigh(int i){return Math.Max(GetOpen(i),GetClose(i));} public double GetLow(int i){return Math.Min(GetOpen(i),GetClose(i));} }
 public class BarsUpdateEventArgs : EventArgs {}
 public class BarsRequest : IDisposable { public static BarsRequest Last; public BarsRequest(NinjaTrader.Cbi.Instrument i, int n){Last=this;} public BarsPeriod BarsPeriod; public TradingHours TradingHours; public Bars Bars=new Bars(); public void Tick(){ if(Update!=null) Update(this,new BarsUpdateEventArgs()); }
   public event EventHandler<BarsUpdateEventArgs> Update; public void Request(Action<BarsRequest, NinjaTrader.Cbi.ErrorCode, string> cb){ cb(this, NinjaTrader.Cbi.ErrorCode.NoError, ""); } public void Dispose(){} }
}
namespace NinjaTrader.NinjaScript { public class Dummy{} }
namespace NinjaTrader.Gui { public class Dummy{} }
namespace NinjaTrader.Gui.Tools { public class Dummy{} }
