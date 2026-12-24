using System; using System.Windows; using System.Windows.Controls; using System.Windows.Threading; using System.Xml.Linq;
namespace NinjaTrader.Gui.Tools {
 public class NTWindow : Window { public string Caption { get; set; } }
 public class NTMenuItem : MenuItem {}
 public interface IWorkspacePersistence { void Restore(XDocument d, XElement e); void Save(XDocument d, XElement e); WorkspaceOptions WorkspaceOptions { get; set; } }
 public class WorkspaceOptions {}
}
namespace NinjaTrader.Gui { public class ControlCenter : Window { public object FindFirst(string s){return null;} } }
namespace NinjaTrader.NinjaScript { public enum State { SetDefaults, Terminated }
 public class AddOnBase { public State State; public string Description, Name; protected virtual void OnStateChange(){} protected virtual void OnWindowCreated(Window w){} protected virtual void OnWindowDestroyed(Window w){} } }
