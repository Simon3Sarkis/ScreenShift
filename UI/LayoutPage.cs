using System.Windows.Controls;
namespace ScreenShift.UI;
public sealed class LayoutPage : StackPanel { public LayoutPage(MainWindow host) { Children.Add(Cards.PageTitle("Arrange displays")); } }
