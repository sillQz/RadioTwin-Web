using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using RadioTwin.Models;

namespace RadioTwin.Avalonia.Views;

public partial class DashboardView : UserControl
{
    private readonly AppState _state;
    private bool _ready;
    public DashboardView() : this(new AppState()) { }
    public DashboardView(AppState state)
    {
        InitializeComponent(); _state = state; DataContext = state;
        NodeList.ItemsSource = state.Nodes; ScenarioList.ItemsSource = state.Scenarios;
        _state.SynchronizeEngineeringModel();
        FailureTargetBox.ItemsSource = state.Nodes;
        SelectFailureTarget();
        _ready = true;
    }
    private void Demo_Click(object? sender, RoutedEventArgs e) { _state.LoadDemo(); Refresh(); }
    private void Sync_Click(object? sender, RoutedEventArgs e)
    {
        var report = _state.SynchronizeEngineeringModel();
        _state.RunSimulation();
        Refresh();
        _state.Status = report?.ToString() ?? "В схеме пока нет компонентов; системная модель не изменена";
    }
    private void FailureTarget_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_ready || FailureTargetBox.SelectedItem is not ComponentNode node) return;
        foreach (var scenario in _state.Scenarios.Where(x => x.Key is "componentFailure" or "overheat"))
        {
            scenario.TargetNodeId = node.Id;
            scenario.TargetReference = node.Reference;
        }
        _state.ScenarioChanged();
    }
    private void ScenarioChanged_Click(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;
        _state.ScenarioChanged();
    }
    private void ScenarioSeverity_Changed(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (!_ready || sender is not Slider { DataContext: ScenarioState scenario } || !scenario.Enabled) return;
        _state.ScenarioChanged();
    }
    public void Refresh()
    {
        var ready = _ready; _ready = false;
        NodeList.ItemsSource = null; NodeList.ItemsSource = _state.Nodes;
        ScenarioList.ItemsSource = null; ScenarioList.ItemsSource = _state.Scenarios;
        FailureTargetBox.ItemsSource = null; FailureTargetBox.ItemsSource = _state.Nodes;
        SelectFailureTarget();
        DataContext = null; DataContext = _state;
        _ready = ready;
    }
    private void SelectFailureTarget()
    {
        var target = _state.Scenarios.FirstOrDefault(x => x.Key == "componentFailure")?.TargetNodeId;
        FailureTargetBox.SelectedItem = _state.Nodes.FirstOrDefault(x => x.Id == target) ?? _state.Nodes.FirstOrDefault();
    }
}
