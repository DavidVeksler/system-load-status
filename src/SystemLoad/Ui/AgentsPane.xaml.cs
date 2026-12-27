using System.Windows;
using System.Windows.Controls;

namespace SystemLoad.Ui;

public partial class AgentsPane : UserControl
{
    private AgentsModel Model => (AgentsModel)DataContext;

    public AgentsPane()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (DataContext is AgentsModel m) m.Visible = IsVisible; };
        DataContextChanged += (_, _) => { if (DataContext is AgentsModel m) m.Visible = IsVisible; };
    }

    private void OnSort(object sender, RoutedEventArgs e) => Model.SortBy((string)((Button)sender).Tag);
    private void OnToggle(object sender, RoutedEventArgs e) => Model.Toggle(((AgentLine)((FrameworkElement)sender).DataContext).Key);
}
