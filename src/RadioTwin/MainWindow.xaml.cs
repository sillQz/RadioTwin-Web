using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using RadioTwin.Models;
using RadioTwin.Services;
using RadioTwin.ViewModels;

namespace RadioTwin;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private readonly ProjectService _projectService = new();
    private readonly DispatcherTimer _timer;
    private ComponentNode? _dragNode;
    private ComponentNode? _connectionFrom;
    private Point _dragStart;
    private double _dragStartX;
    private double _dragStartY;
    private readonly Dictionary<string, EmbeddedWorkspace> _embeddedWorkspaces = [];
    private EmbeddedWorkspace? _activeEmbeddedWorkspace;
    private bool _updatingWorkspaceSelector;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += SimulationTick;
        _viewModel.Nodes.CollectionChanged += (_, _) => RefreshWorkspace();
        _viewModel.Connections.CollectionChanged += (_, _) => DrawConnections();
        Workspace.SizeChanged += (_, _) => DrawConnections();
        Loaded += (_, _) => { RefreshWorkspace(); SelectWorkspace("system"); };
    }

    private void AddCatalogItem_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ComponentDefinition definition) AddComponent(definition);
        e.Handled = true;
    }

    private void CatalogList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (CatalogList.SelectedItem is ComponentDefinition definition) AddComponent(definition);
    }

    private void AddComponent(ComponentDefinition definition)
    {
        var offset = _viewModel.Nodes.Count * 18;
        _viewModel.AddComponent(definition.Type, 45 + offset % 450, 45 + offset % 240);
        RefreshWorkspace();
    }

    private void CatalogSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded) return;
        var query = CatalogSearch.Text.Trim();
        CatalogList.ItemsSource = string.IsNullOrWhiteSpace(query)
            ? _viewModel.Catalog
            : _viewModel.Catalog.Where(c => (c.Name + c.Category + c.Description).Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToList();
    }

    private void Node_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ComponentNode node || e.OriginalSource is Ellipse) return;
        _viewModel.SelectedNode = node;
        _dragNode = node;
        _dragStart = e.GetPosition(Workspace);
        _dragStartX = node.X;
        _dragStartY = node.Y;
        (sender as UIElement)?.CaptureMouse();
        e.Handled = true;
    }

    private void Node_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragNode is null || e.LeftButton != MouseButtonState.Pressed) return;
        var point = e.GetPosition(Workspace);
        _dragNode.X = Math.Clamp(_dragStartX + point.X - _dragStart.X, 3, Math.Max(3, Workspace.ActualWidth - 168));
        _dragNode.Y = Math.Clamp(_dragStartY + point.Y - _dragStart.Y, 3, Math.Max(3, Workspace.ActualHeight - 82));
        DrawConnections();
    }

    private void Node_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragNode = null;
        (sender as UIElement)?.ReleaseMouseCapture();
    }

    private void OutputPort_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ComponentNode node) return;
        _connectionFrom = node;
        ConnectHint.Text = $"Выберите вход блока для связи от «{node.Name}» · Esc — отмена";
        e.Handled = true;
    }

    private void InputPort_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_connectionFrom is null || (sender as FrameworkElement)?.DataContext is not ComponentNode target) return;
        _viewModel.AddConnection(_connectionFrom, target);
        _connectionFrom = null;
        ConnectHint.Text = "";
        DrawConnections();
        e.Handled = true;
    }

    private void Workspace_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.Source == Workspace) _viewModel.SelectedNode = null;
    }

    private void DrawConnections()
    {
        if (!IsLoaded || ConnectionCanvas is null) return;
        ConnectionCanvas.Children.Clear();
        foreach (var edge in _viewModel.Connections)
        {
            var from = _viewModel.Nodes.FirstOrDefault(n => n.Id == edge.FromId);
            var to = _viewModel.Nodes.FirstOrDefault(n => n.Id == edge.ToId);
            if (from is null || to is null) continue;
            var start = new Point(from.X + 164, from.Y + 39);
            var end = new Point(to.X, to.Y + 39);
            var bend = Math.Max(45, Math.Abs(end.X - start.X) * .45);
            var figure = new PathFigure { StartPoint = start };
            figure.Segments.Add(new BezierSegment(new Point(start.X + bend, start.Y), new Point(end.X - bend, end.Y), end, true));
            var path = new Path
            {
                Data = new PathGeometry([figure]),
                Stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(_viewModel.IsRunning ? "#42D9B7" : "#4D769C")),
                StrokeThickness = _viewModel.IsRunning ? 2.2 : 1.8,
                Opacity = .9
            };
            if (_viewModel.IsRunning) path.Effect = new System.Windows.Media.Effects.DropShadowEffect { Color = Color.FromRgb(66,217,183), BlurRadius = 5, ShadowDepth = 0, Opacity = .5 };
            ConnectionCanvas.Children.Add(path);
        }
    }

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRunning)
        {
            StopSimulation();
            return;
        }
        if (!_viewModel.Nodes.Any(n => n.Type == "source" && n.Enabled))
        {
            MessageBox.Show(this, "Добавьте и включите генератор сигнала.", "РадиоTwin", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        _viewModel.IsRunning = true;
        _timer.Start();
        RunButton.Content = "■  Остановить";
        RunButton.Background = new SolidColorBrush(Color.FromRgb(255,101,119));
        RunButton.Foreground = Brushes.White;
        StatusDot.Fill = new SolidColorBrush(Color.FromRgb(66,217,183));
        StatusText.Text = "Моделирование";
        _viewModel.AddLog("OK", "Испытание запущено");
        DrawConnections();
    }

    private void StopSimulation()
    {
        _timer.Stop();
        _viewModel.IsRunning = false;
        RunButton.Content = "▶  Запустить";
        RunButton.Background = new SolidColorBrush(Color.FromRgb(66,217,183));
        RunButton.Foreground = new SolidColorBrush(Color.FromRgb(6,22,17));
        StatusDot.Fill = new SolidColorBrush(Color.FromRgb(100,116,139));
        StatusText.Text = "Остановлено";
        _viewModel.AddLog("INFO", "Испытание остановлено");
        DrawConnections();
    }

    private void SimulationTick(object? sender, EventArgs e)
    {
        _viewModel.Step(_timer.Interval.TotalSeconds, WaveChart.ActualWidth, WaveChart.ActualHeight);
        if ((int)(_viewModel.SimulationTime * 10) % 25 == 0 && _viewModel.Result?.Health == "ОТКАЗ")
            _viewModel.AddLog("ERROR", $"Отказ: BER={_viewModel.Result.Ber:F3}, питание={_viewModel.Result.PowerFactor:P0}");
    }

    private void Demo_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRunning) StopSimulation();
        _viewModel.LoadDemo();
        RefreshWorkspace();
    }

    private void Schematic_Click(object sender, RoutedEventArgs e)
    {
        SelectWorkspace("schematic");
    }

    private void Pcb_Click(object sender, RoutedEventArgs e)
    {
        SelectWorkspace("pcb");
    }

    private void Rf_Click(object sender, RoutedEventArgs e) => SelectWorkspace("rf");

    private void Assembly3D_Click(object sender, RoutedEventArgs e)
    {
        SelectWorkspace("3d");
    }

    private void Analysis_Click(object sender, RoutedEventArgs e) => SelectWorkspace("analysis");
    private void Solvers_Click(object sender, RoutedEventArgs e) => SelectWorkspace("solvers");
    private void TestBench_Click(object sender, RoutedEventArgs e) => SelectWorkspace("testbench");

    private WorkspaceContext CreateWorkspaceContext()
    {
        var context = new WorkspaceContext(_viewModel.ProjectName,_viewModel.Nodes,_viewModel.Connections,_viewModel.Scenarios,_viewModel.Schematic,_viewModel.Pcb,_viewModel.Assembly3D,_viewModel.TestBench);
        context.Navigate = SelectWorkspace;
        return context;
    }

    private void WorkspaceSelector_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingWorkspaceSelector || !IsLoaded || WorkspaceSelector.SelectedItem is not ComboBoxItem item) return;
        SelectWorkspace(item.Tag?.ToString() ?? "system");
    }

    private void SelectWorkspace(string key)
    {
        key = key.ToLowerInvariant();
        _activeEmbeddedWorkspace?.Lifecycle?.DeactivateWorkspace();
        _activeEmbeddedWorkspace = null;
        if (key == "system")
        {
            WorkspaceHost.Content = null; WorkspaceHost.Visibility = Visibility.Collapsed; SystemWorkspace.Visibility = Visibility.Visible; RefreshWorkspace();
        }
        else
        {
            if (!_embeddedWorkspaces.TryGetValue(key,out var embedded))
            {
                var shell = CreateWorkspaceWindow(key,CreateWorkspaceContext());
                if (shell.Content is not FrameworkElement content) throw new InvalidOperationException("Рабочее пространство не содержит визуального корня.");
                shell.Content = null; content.DataContext = shell.DataContext;
                embedded = new EmbeddedWorkspace(shell,content,shell as IWorkspaceLifecycle);
                _embeddedWorkspaces[key] = embedded;
            }
            SystemWorkspace.Visibility = Visibility.Collapsed; WorkspaceHost.Content = embedded.Content; WorkspaceHost.Visibility = Visibility.Visible; _activeEmbeddedWorkspace = embedded;
            Dispatcher.BeginInvoke(() => embedded.Lifecycle?.ActivateWorkspace(),DispatcherPriority.Loaded);
        }
        _updatingWorkspaceSelector = true;
        WorkspaceSelector.SelectedItem = WorkspaceSelector.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag?.ToString(),key,StringComparison.OrdinalIgnoreCase));
        _updatingWorkspaceSelector = false;
    }

    private static Window CreateWorkspaceWindow(string key,WorkspaceContext context) => key switch
    {
        "schematic" => new SchematicEditorWindow(context), "pcb" => new PcbEditorWindow(context), "rf" => new RfWorkbenchWindow(context), "3d" => new DigitalTwin3DWindow(context), "analysis" => new EngineeringAnalysisWindow(context), "solvers" => new SolverCenterWindow(context), "testbench" => new TestBenchWindow(context), _ => throw new ArgumentOutOfRangeException(nameof(key),key,"Неизвестное рабочее пространство")
    };

    private void ResetEmbeddedWorkspaces()
    {
        _activeEmbeddedWorkspace?.Lifecycle?.DeactivateWorkspace(); WorkspaceHost.Content = null;
        foreach (var embedded in _embeddedWorkspaces.Values) { embedded.Lifecycle?.DeactivateWorkspace(); embedded.Shell.Close(); }
        _embeddedWorkspaces.Clear(); _activeEmbeddedWorkspace = null; SelectWorkspace("system");
    }

    private void ModuleStub_Click(object sender, RoutedEventArgs e)
    {
        var module = (sender as FrameworkElement)?.Tag?.ToString() ?? "модуль";
        MessageBox.Show(this,
            $"Рабочее пространство «{module}» зарегистрировано в оболочке RadioTwin. Его ядро будет добавлено следующими вертикальными итерациями; сейчас полностью доступны схемотехника и системное моделирование.",
            "Модуль CAD-платформы", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsRunning) StopSimulation();
        _viewModel.Nodes.Clear(); _viewModel.Connections.Clear(); _viewModel.Schematic = new SchematicDocument(); _viewModel.Pcb = new PcbDocument(); _viewModel.Assembly3D = new Assembly3DDocument(); _viewModel.TestBench = new TestBenchDocument(); _viewModel.ProjectName = "Новый проект"; _viewModel.SelectedNode = null; _viewModel.ResetSimulation();
        _viewModel.AddLog("INFO", "Создан новый проект");
        ResetEmbeddedWorkspaces(); RefreshWorkspace();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Проект РадиоTwin (*.rtwin.json)|*.rtwin.json|JSON (*.json)|*.json", FileName = MakeSafeName(_viewModel.ProjectName) + ".rtwin.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { await _projectService.SaveAsync(_viewModel.CreateDocument(), dialog.FileName); _viewModel.AddLog("OK", "Проект сохранён"); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Ошибка сохранения", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Проект РадиоTwin (*.rtwin.json;*.json)|*.rtwin.json;*.json" };
        if (dialog.ShowDialog(this) != true) return;
        try { if (_viewModel.IsRunning) StopSimulation(); _viewModel.LoadDocument(await _projectService.LoadAsync(dialog.FileName)); ResetEmbeddedWorkspaces(); RefreshWorkspace(); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Ошибка открытия", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Delete_Click(object sender, RoutedEventArgs e) { _viewModel.DeleteSelected(); RefreshWorkspace(); }
    private void Scenario_Click(object sender, RoutedEventArgs e) => ScenarioPopup.IsOpen = !ScenarioPopup.IsOpen;
    private void CloseScenarios_Click(object sender, RoutedEventArgs e) { ScenarioPopup.IsOpen = false; UpdateScenarioCount(); _viewModel.AddLog("WARN", "Набор испытательных воздействий обновлён"); }
    private void ScenarioChanged(object sender, RoutedEventArgs e) => UpdateScenarioCount();
    private void UpdateScenarioCount() => ScenarioButton.Content = $"Сценарии  {_viewModel.Scenarios.Count(s => s.Enabled)}";

    private void RefreshWorkspace()
    {
        if (EmptyWorkspace is not null) EmptyWorkspace.Visibility = _viewModel.Nodes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.BeginInvoke(DrawConnections, DispatcherPriority.Loaded);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.S && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Save_Click(this, new RoutedEventArgs()); e.Handled = true; return; }
        if (SystemWorkspace.Visibility != Visibility.Visible && _activeEmbeddedWorkspace is not null)
        {
            var source = PresentationSource.FromVisual(this);
            if (source is not null)
            {
                var forwarded = new KeyEventArgs(Keyboard.PrimaryDevice,source,e.Timestamp,e.Key){RoutedEvent=Keyboard.PreviewKeyDownEvent};
                _activeEmbeddedWorkspace.Shell.RaiseEvent(forwarded);e.Handled=forwarded.Handled;
            }
            return;
        }
        if (e.Key == Key.Escape) { _connectionFrom = null; ConnectHint.Text = ""; ScenarioPopup.IsOpen = false; }
        if (e.Key == Key.Delete && Keyboard.FocusedElement is not TextBox) { _viewModel.DeleteSelected(); RefreshWorkspace(); }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _timer.Stop();
        foreach (var embedded in _embeddedWorkspaces.Values) { embedded.Lifecycle?.DeactivateWorkspace(); embedded.Shell.Close(); }
        base.OnClosing(e);
    }

    private static string MakeSafeName(string name)
    {
        foreach (var c in System.IO.Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return string.IsNullOrWhiteSpace(name) ? "project" : name;
    }

    private sealed record EmbeddedWorkspace(Window Shell, FrameworkElement Content, IWorkspaceLifecycle? Lifecycle);
}
