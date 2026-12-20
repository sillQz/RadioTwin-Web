using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using RadioTwin.Avalonia.Views;
using RadioTwin.Services;

namespace RadioTwin.Avalonia;

public partial class MainView : UserControl
{
    private readonly AppState _state;
    private readonly ProjectService _projects = new();
    private readonly Dictionary<string, Control> _views;

    public MainView() : this(new AppState()) { }

    public MainView(AppState state)
    {
        InitializeComponent();
        _state = state;
        DataContext = state;
        if (OperatingSystem.IsBrowser())
        {
            RuntimeText.Text = "CORE 0.22.0 · WASM · net10.0";
            EngineLine1.Text = "Схема · PCB · 3D";
            EngineLine2.Text = "DRC · FEA · RF";
        }
        _views = new Dictionary<string, Control>(StringComparer.OrdinalIgnoreCase);
        ResetViews();
        _state.CrossProbeRequested += CrossProbeRequested;
        Navigate("system");
    }

    private void CrossProbeRequested(object? sender, CrossProbeRequest request)
    {
        Navigate(request.TargetWorkspace);
        if (request.TargetWorkspace.Equals("pcb", StringComparison.OrdinalIgnoreCase) &&
            _views["pcb"] is PcbView pcb)
            pcb.CrossProbeFromSchematic(request.SchematicComponentId, request.NetName);
        else if (request.TargetWorkspace.Equals("schematic", StringComparison.OrdinalIgnoreCase) &&
                 _views["schematic"] is SchematicView schematic)
            schematic.CrossProbeFromPcb(request.SchematicComponentId, request.NetName);
    }

    private void Navigate_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key }) Navigate(key);
    }

    private void Navigate(string key)
    {
        if (!_views.TryGetValue(key, out var view)) view = _views[key] = new ModulePlaceholderView(key, _state);
        if (view is SchematicView schematic) schematic.Render();
        if (view is PcbView pcb) pcb.Render();
        if (view is Assembly3DView assembly) assembly.RefreshFromProject();
        if (view is MultiphysicsView multiphysics) multiphysics.RefreshFromProject();
        if (view is TestBenchView testBench) testBench.RefreshFromProject();
        WorkspaceHost.Content = view;
        _state.Status = "Открыто рабочее пространство: " + key +
                        (OperatingSystem.IsBrowser() ? " · WEB: локальное моделирование" : "");
    }

    public void ShowWorkspace(string key) => Navigate(key);

    private void Run_Click(object? sender, RoutedEventArgs e)
    {
        _state.RunSimulation();
        if (_views.TryGetValue("system", out var view) && view is DashboardView dashboard) dashboard.Refresh();
    }

    private async void Open_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null) throw new PlatformNotSupportedException("Файловый диалог недоступен.");
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Открыть проект RadioTwin",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("RadioTwin project")
                    {
                        Patterns = ["*.rtwin.json", "*.json"],
                        MimeTypes = ["application/json"]
                    }
                ]
            });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync();
            _state.ApplyProject(await _projects.LoadAsync(stream));
            ResetViews();
            Navigate("system");
        }
        catch (Exception ex) { _state.Status = "Ошибка открытия: " + ex.Message; }
    }

    private async void Save_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider;
            if (storage is null) throw new PlatformNotSupportedException("Файловый диалог недоступен.");
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Сохранить проект RadioTwin",
                SuggestedFileName = "project.rtwin.json",
                FileTypeChoices =
                [
                    new FilePickerFileType("RadioTwin project")
                    {
                        Patterns = ["*.rtwin.json"],
                        MimeTypes = ["application/json"]
                    }
                ]
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            await _projects.SaveAsync(_state.CreateProject(), stream);
            _state.Status = "Проект сохранён";
        }
        catch (Exception ex) { _state.Status = "Ошибка сохранения: " + ex.Message; }
    }

    private void ResetViews()
    {
        _views.Clear();
        _views["system"] = new DashboardView(_state);
        _views["schematic"] = new SchematicView(_state);
        _views["pcb"] = new PcbView(_state);
        _views["3d"] = new Assembly3DView(_state);
        _views["rf"] = new EngineeringModuleView("rf", _state);
        _views["analysis"] = new EngineeringModuleView("analysis", _state);
        _views["solvers"] = new MultiphysicsView(_state);
        _views["testbench"] = new TestBenchView(_state);
    }
}
