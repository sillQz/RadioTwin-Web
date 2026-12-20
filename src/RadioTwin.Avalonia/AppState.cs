using System.Collections.ObjectModel;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.Avalonia;

public sealed record CrossProbeRequest(string TargetWorkspace, string SchematicComponentId, string NetName = "");

public sealed class AppState : ObservableObject
{
    private readonly SimulationEngine _simulation = new();
    private readonly SystemModelSyncService _systemSync = new();
    private string _projectName = "Новый проект";
    private SimulationResult? _result;
    private string _status = "Готово";
    private double _simulationTimeSeconds;
    private string _modelSyncSummary = "Системная модель создана вручную";

    public string ProjectName { get => _projectName; set => Set(ref _projectName, value); }
    public ObservableCollection<ComponentNode> Nodes { get; } = [];
    public ObservableCollection<Connection> Connections { get; } = [];
    public ObservableCollection<ScenarioState> Scenarios { get; } = [];
    public ObservableCollection<LogEntry> Logs { get; } = [];
    public SchematicDocument Schematic { get; set; } = new();
    public PcbDocument Pcb { get; set; } = new();
    public Assembly3DDocument Assembly { get; set; } = new();
    public TestBenchDocument TestBench { get; set; } = new();
    public SimulationResult? Result { get => _result; private set { if (Set(ref _result, value)) RaiseTelemetry(); } }
    public string Status { get => _status; set => Set(ref _status, value); }
    public double SimulationTimeSeconds { get => _simulationTimeSeconds; private set => Set(ref _simulationTimeSeconds, value); }
    public string ModelSyncSummary { get => _modelSyncSummary; private set => Set(ref _modelSyncSummary, value); }
    public event EventHandler<CrossProbeRequest>? CrossProbeRequested;

    public string Signal => Result is null ? "— dBm" : $"{Result.SignalDbm:F1} dBm";
    public string Snr => Result is null ? "— dB" : $"{Result.SnrDb:F1} dB";
    public string Ber => Result is null ? "—" : Result.Ber.ToString("0.00E+0");
    public string Temperature => Result is null ? "— °C" : $"{Result.MaxTemperature:F1} °C";
    public string Health => Result?.Health ?? "ГОТОВО";
    public string ActiveScenarioSummary
    {
        get
        {
            var active = Scenarios.Where(x => x.Enabled).ToList();
            return active.Count == 0 ? "Базовый режим" : string.Join(" · ", active.Select(x =>
                $"{x.Name} {x.Severity:F0}%" + (string.IsNullOrWhiteSpace(x.TargetReference) ? "" : $" → {x.TargetReference}")));
        }
    }

    public AppState()
    {
        CreateScenarios();
        LoadDemo();
    }

    public WorkspaceContext Context() => new(ProjectName, Nodes, Connections, Scenarios, Schematic, Pcb, Assembly, TestBench);

    public void RequestCrossProbe(string targetWorkspace, string schematicComponentId, string netName = "")
    {
        CrossProbeRequested?.Invoke(this, new(targetWorkspace, schematicComponentId, netName));
    }

    public void RunSimulation()
    {
        SynchronizeEngineeringModel();
        SimulationTimeSeconds += 1;
        Result = _simulation.Evaluate(Nodes, Connections, Scenarios, SimulationTimeSeconds);
        foreach (var node in Nodes) node.IsFailed = Result.FailedNodeIds.Contains(node.Id);
        Status = $"Расчёт t={SimulationTimeSeconds:F1} с · {Result.Health} · {Result.Detail}";
        Logs.Insert(0, new LogEntry(DateTime.Now, Result.Health == "НОРМА" ? "OK" : "WARN",
            $"SNR {Result.SnrDb:F1} dB · BER {Result.Ber:0.00E+0} · {Result.Detail}"));
        Raise(nameof(ActiveScenarioSummary));
    }

    public SystemModelSyncReport? SynchronizeEngineeringModel()
    {
        var hierarchy = new SchematicHierarchyService();
        if (!hierarchy.AllComponents(Schematic).Any()) return null;
        var report = _systemSync.Synchronize(Schematic, Nodes, Connections, Scenarios);
        ModelSyncSummary = report.ToString();
        Raise(nameof(ActiveScenarioSummary));
        return report;
    }

    public void ScenarioChanged()
    {
        Raise(nameof(ActiveScenarioSummary));
        RunSimulation();
    }

    public void LoadDemo()
    {
        Nodes.Clear(); Connections.Clear();
        var types = new[] { "source", "amplifier", "antenna", "channel", "antenna", "filter", "amplifier", "adc", "processor", "sensor", "power" };
        var names = new[] { "Передатчик", "Усилитель мощности", "TX-антенна", "Радиоканал", "RX-антенна", "Входной фильтр", "МШУ", "АЦП", "DSP", "Контроль качества", "Шина 12 В" };
        for (var i = 0; i < types.Length; i++) Nodes.Add(ComponentCatalog.Create(types[i], 40 + (i % 5) * 190, 45 + (i / 5) * 125, names[i]));
        for (var i = 0; i < 9; i++) Connections.Add(new Connection { FromId = Nodes[i].Id, ToId = Nodes[i + 1].Id });
        ProjectName = "Демо: радиолиния 433 МГц";
        SimulationTimeSeconds = 0;
        ModelSyncSummary = "Демонстрационная системная модель · без связи со схемой";
        Status = "Демонстрационный проект загружен";
        RunSimulation();
    }

    public void ApplyProject(ProjectDocument document)
    {
        ProjectName = document.ProjectName;
        Nodes.Clear(); foreach (var item in document.Nodes) Nodes.Add(item);
        Connections.Clear(); foreach (var item in document.Connections) Connections.Add(item);
        Scenarios.Clear();
        if (document.Scenarios.Count > 0) foreach (var item in document.Scenarios) Scenarios.Add(item);
        else CreateScenarios();
        Schematic = document.Schematic ?? new(); Pcb = document.Pcb ?? new(); Assembly = document.Assembly3D ?? new(); TestBench = document.TestBench ?? new();
        TestBench.Scpi ??= new ScpiBenchProfile();
        Assembly.MultiphysicsStudy ??= new MultiphysicsStudy();
        new SchematicHierarchyService().EnsureDefaults(Schematic);
        SimulationTimeSeconds = 0;
        SynchronizeEngineeringModel();
        Status = "Проект открыт";
        RunSimulation();
    }

    public ProjectDocument CreateProject() => new()
    {
        ProjectName = ProjectName, Nodes = Nodes.ToList(), Connections = Connections.ToList(), Scenarios = Scenarios.ToList(),
        Schematic = Schematic, Pcb = Pcb, Assembly3D = Assembly, TestBench = TestBench
    };

    private void CreateScenarios()
    {
        var data = new[]
        {
            ("weakSignal","Слабый сигнал","↓","#5FB9D4"),("overload","Перегрузка приёмника","!","#F0B35A"),
            ("componentFailure","Отказ компонента","×","#FF6577"),("powerLoss","Потеря питания","⏻","#FF6577"),
            ("overheat","Перегрев","°","#F08A5D"),("interference","Внешняя помеха","≋","#9B7BFF"),
            ("movement","Движение объекта","→","#2F91FF"),("cyberattack","Кибератака","#","#E077D1"),
            ("antennaDamage","Повреждение антенны","Y","#F0B35A")
        };
        foreach (var item in data) Scenarios.Add(new ScenarioState { Key=item.Item1, Name=item.Item2, Symbol=item.Item3, Color=item.Item4, Severity=60,
            Description = item.Item1 switch
            {
                "componentFailure" => "Адресный отказ выбранного компонента схемы",
                "powerLoss" => "Просадка питания всех зависимых блоков",
                "overheat" => "Локальный перегрев выбранного компонента",
                "antennaDamage" => "Снижение усиления выбранной антенны",
                _ => "Воздействие на общую связанную модель"
            }});
    }

    private void RaiseTelemetry()
    {
        Raise(nameof(Signal)); Raise(nameof(Snr)); Raise(nameof(Ber)); Raise(nameof(Temperature)); Raise(nameof(Health));
    }
}
