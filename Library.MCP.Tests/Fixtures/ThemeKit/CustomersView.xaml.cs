using System.Windows.Controls;

namespace ThemeKit;

public partial class CustomersView : UserControl
{
    public CustomersView() => InitializeComponent();
}

public sealed record Customer(string Name);
