using Avalonia.Controls;
using Avalonia.Interactivity;

namespace RadioTwin.Avalonia.Views;

public partial class DashboardView : UserControl
{
    private readonly AppState _state;
    public DashboardView() : this(new AppState()) { }
    public DashboardView(AppState state)
    {
        InitializeComponent(); _state = state; DataContext = state;
        NodeList.ItemsSource = state.Nodes; ScenarioList.ItemsSource = state.Scenarios;
    }
    private void Demo_Click(object? sender, RoutedEventArgs e) { _state.LoadDemo(); Refresh(); }
    public void Refresh() { NodeList.ItemsSource = null; NodeList.ItemsSource = _state.Nodes; DataContext = null; DataContext = _state; }
}
