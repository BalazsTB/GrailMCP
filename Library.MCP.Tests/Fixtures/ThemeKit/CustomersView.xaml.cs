using System.Windows.Controls;
using Reading = ThemeKit.FineGauge;

namespace ThemeKit;

public partial class CustomersView : UserControl
{
    public CustomersView() => InitializeComponent();
    internal static int ReadGauge(Reading gauge) => gauge.Value;
}

public sealed record Customer(string Name);
