using System.Windows.Controls;
namespace ScreenShift.UI;
public sealed class MonitorsPage : StackPanel { public MonitorsPage(MainWindow host) { Children.Add(Cards.PageTitle("Monitor controls")); } }
