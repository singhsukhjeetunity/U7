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
 public class Order { public string Name; public OrderState OrderState; public double AverageFillPrice; public int Filled; public int Quantity; public Instrument Instrument; public OrderType OrderType; public OrderAction OrderAction; }
 public class Execution { public Order Order; }
 public class ExecutionEventArgs : EventArgs { public Execution Execution; }
 public class OrderEventArgs : EventArgs { public Order Order; public OrderState OrderState; public int Quantity; public double AverageFillPrice; }
 public class PositionCollection : List<Position> {}
 public class Account { public static List<Account> All=new List<Account>(); public string Name; public ConnectionStatus ConnectionStatus; public PositionCollection Positions=new PositionCollection(); public List<Order> Orders=new List<Order>();
   public double Get(AccountItem i, Currency c){return 0;} public Order CreateOrder(Instrument i, OrderAction a, OrderType t, OrderEntry e, TimeInForce f, int q, double lp, double sp, string oco, string name, DateTime gtd, object x){return null;}
   public void Submit(IEnumerable<Order> o){} public void Flatten(ICollection<Instrument> i){} public event EventHandler<ExecutionEventArgs> ExecutionUpdate; public event EventHandler<OrderEventArgs> OrderUpdate; }
 public class MasterInstrument { public string Name; public double PointValue; public double RoundToTickSize(double p){return p;} public NinjaTrader.Data.TradingHours TradingHours; }
 public class Instrument { public string FullName; public MasterInstrument MasterInstrument; public static Instrument GetInstrument(string n){return null;} }
}
namespace NinjaTrader.Data {
 public class TradingHours {}
 public enum BarsPeriodType { Minute }
 public class BarsPeriod { public BarsPeriodType BarsPeriodType; public int Value; }
 public class Bars { public int Count; public DateTime GetTime(int i){return DateTime.Now;} public double GetOpen(int i){return 0;} public double GetHigh(int i){return 0;} public double GetLow(int i){return 0;} public double GetClose(int i){return 0;} public long GetVolume(int i){return 0;} }
 public class BarsUpdateEventArgs : EventArgs {}
 public class BarsRequest : IDisposable { public BarsRequest(NinjaTrader.Cbi.Instrument i, int n){} public BarsRequest(NinjaTrader.Cbi.Instrument i, DateTime from, DateTime to){} public BarsPeriod BarsPeriod; public TradingHours TradingHours; public Bars Bars;
   public event EventHandler<BarsUpdateEventArgs> Update; public void Request(Action<BarsRequest, NinjaTrader.Cbi.ErrorCode, string> cb){} public void Dispose(){} }
}
namespace NinjaTrader.NinjaScript { public class Dummy{} }
namespace NinjaTrader.Gui { public class Dummy{} }
namespace NinjaTrader.Gui.Tools { public class Dummy{} }
