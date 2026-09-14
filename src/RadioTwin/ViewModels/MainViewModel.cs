using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.ViewModels;

public sealed class MainViewModel : ObservableObject
{
    private readonly SimulationEngine _engine = new();
    private string _projectName = "Новый проект";
    private ComponentNode? _selectedNode;
    private bool _isRunning;
    private double _simulationTime;
    private SimulationResult? _result;
    private PointCollection _wavePoints = [];
    private PointCollection _spectrumPoints = [];
    private SchematicDocument _schematic = new();
    private PcbDocument _pcb = new();
    private Assembly3DDocument _assembly3D = new();
    private TestBenchDocument _testBench = new();

    public IReadOnlyList<ComponentDefinition> Catalog => ComponentCatalog.All;
    public ObservableCollection<ComponentNode> Nodes { get; } = [];
    public ObservableCollection<Connection> Connections { get; } = [];
    public ObservableCollection<ScenarioState> Scenarios { get; } = [];
    public ObservableCollection<LogEntry> Logs { get; } = [];
    public SchematicDocument Schematic { get => _schematic; set => Set(ref _schematic, value); }
    public PcbDocument Pcb { get => _pcb; set => Set(ref _pcb, value); }
    public Assembly3DDocument Assembly3D { get => _assembly3D; set => Set(ref _assembly3D, value); }
    public TestBenchDocument TestBench { get => _testBench; set => Set(ref _testBench, value); }

    public string ProjectName { get => _projectName; set => Set(ref _projectName, value); }
    public ComponentNode? SelectedNode
    {
        get => _selectedNode;
        set
        {
            if (_selectedNode is not null) _selectedNode.IsSelected = false;
            if (Set(ref _selectedNode, value) && value is not null) value.IsSelected = true;
        }
    }
    public bool IsRunning { get => _isRunning; set => Set(ref _isRunning, value); }
    public double SimulationTime { get => _simulationTime; set { if (Set(ref _simulationTime, value)) Raise(nameof(SimulationTimeText)); } }
    public string SimulationTimeText => $"t = {SimulationTime:F2} с";
    public SimulationResult? Result { get => _result; private set => Set(ref _result, value); }
    public PointCollection WavePoints { get => _wavePoints; private set => Set(ref _wavePoints, value); }
    public PointCollection SpectrumPoints { get => _spectrumPoints; private set => Set(ref _spectrumPoints, value); }

    public string SignalText => Result is null ? "— dBm" : $"{Result.SignalDbm:F1} dBm";
    public string SnrText => Result is null ? "— dB" : $"{Result.SnrDb:F1} dB";
    public string BerText => Result is null ? "—" : Result.Ber < 1e-4 ? Result.Ber.ToString("0.0E+0") : Result.Ber.ToString("F4");
    public string TemperatureText => Result is null ? "— °C" : $"{Result.MaxTemperature:F1} °C";
    public string HealthText => Result?.Health ?? "ГОТОВ";
    public string HealthDetail => Result?.Detail ?? "ожидание запуска";
    public string NoiseText => Result is null ? "нет данных" : $"шум {Result.NoiseDbm:F1} dBm";

    public MainViewModel()
    {
        CreateScenarios();
        CreateChartPlaceholders();
        AddLog("INFO", "Стенд инициализирован. Создайте или загрузите схему.");
    }

    public ComponentNode AddComponent(string type, double x, double y, string? name = null)
    {
        var node = ComponentCatalog.Create(type, x, y, name);
        Nodes.Add(node);
        SelectedNode = node;
        AddLog("INFO", $"Добавлен компонент: {node.Name}");
        return node;
    }

    public void AddConnection(ComponentNode from, ComponentNode to)
    {
        if (from == to || Connections.Any(c => c.FromId == from.Id && c.ToId == to.Id)) return;
        Connections.Add(new Connection { FromId = from.Id, ToId = to.Id });
        AddLog("INFO", $"Соединены {from.Name} → {to.Name}");
    }

    public void DeleteSelected()
    {
        if (SelectedNode is null) return;
        var node = SelectedNode;
        foreach (var edge in Connections.Where(e => e.FromId == node.Id || e.ToId == node.Id).ToList()) Connections.Remove(edge);
        Nodes.Remove(node);
        SelectedNode = null;
        AddLog("WARN", $"Удалён компонент: {node.Name}");
    }

    public void Step(double deltaSeconds, double chartWidth, double chartHeight)
    {
        SimulationTime += deltaSeconds;
        Result = _engine.Evaluate(Nodes, Connections, Scenarios, SimulationTime);
        foreach (var node in Nodes) node.IsFailed = Result.FailedNodeIds.Contains(node.Id);
        BuildCharts(Math.Max(100, chartWidth), Math.Max(50, chartHeight));
        RaiseTelemetry();
    }

    public void ResetSimulation()
    {
        SimulationTime = 0;
        Result = null;
        foreach (var node in Nodes) node.IsFailed = false;
        CreateChartPlaceholders();
        RaiseTelemetry();
    }

    public void LoadDemo()
    {
        Nodes.Clear(); Connections.Clear(); ResetSimulation();
        var specification = new (string Type, double X, double Y, string Name)[]
        {
            ("source",30,35,"Передатчик"), ("amplifier",225,35,"Усилитель мощности"), ("antenna",420,35,"TX-антенна"),
            ("channel",615,35,"Городской радиоканал"), ("antenna",810,35,"RX-антенна"),
            ("filter",120,155,"Входной фильтр"), ("amplifier",315,155,"Малошумящий усилитель"), ("adc",510,155,"АЦП приёмника"),
            ("processor",705,155,"Демодулятор DSP"), ("sensor",900,155,"Контроль качества"), ("power",30,270,"Шина 12 В")
        };
        var created = specification.Select(s => AddComponent(s.Type, s.X, s.Y, s.Name)).ToList();
        var path = new[] { 0,1,2,3,4,5,6,7,8,9 };
        for (var i = 0; i < path.Length - 1; i++) AddConnection(created[path[i]], created[path[i + 1]]);
        created[0].Parameters.First(p => p.Key == "level").Value = 5;
        created[1].Parameters.First(p => p.Key == "gain").Value = 23;
        created[3].Parameters.First(p => p.Key == "pathLoss").Value = 82;
        created[5].Parameters.First(p => p.Key == "insertionLoss").Value = 1.8;
        created[6].Parameters.First(p => p.Key == "gain").Value = 24;
        created[6].Parameters.First(p => p.Key == "noiseFigure").Value = 1.7;
        ProjectName = "Демо: радиолиния 433 МГц";
        SelectedNode = null;
        AddLog("OK", "Демонстрационная радиолиния загружена");
    }

    public ProjectDocument CreateDocument() => new()
    {
        ProjectName = ProjectName,
        Nodes = Nodes.ToList(),
        Connections = Connections.ToList(),
        Scenarios = Scenarios.ToList()
        ,Schematic = Schematic, Pcb = Pcb, Assembly3D = Assembly3D, TestBench = TestBench
    };

    public void LoadDocument(ProjectDocument document)
    {
        Nodes.Clear(); Connections.Clear();
        foreach (var node in document.Nodes) Nodes.Add(node);
        foreach (var connection in document.Connections) Connections.Add(connection);
        foreach (var scenario in Scenarios)
        {
            var saved = document.Scenarios.FirstOrDefault(s => s.Key == scenario.Key);
            if (saved is null) continue;
            scenario.Enabled = saved.Enabled;
            scenario.Severity = saved.Severity;
        }
        ProjectName = document.ProjectName;
        Schematic = document.Schematic ?? new SchematicDocument();
        Pcb = document.Pcb ?? new PcbDocument();
        Assembly3D = document.Assembly3D ?? new Assembly3DDocument();
        TestBench = document.TestBench ?? new TestBenchDocument();
        SelectedNode = null;
        ResetSimulation();
        AddLog("OK", $"Открыт проект: {ProjectName}");
    }

    public void AddLog(string level, string message)
    {
        Logs.Insert(0, new LogEntry(DateTime.Now, level, message));
        while (Logs.Count > 100) Logs.RemoveAt(Logs.Count - 1);
    }

    private void CreateScenarios()
    {
        Scenarios.Add(new() { Key="weakSignal", Name="Слабый сигнал", Description="Затухание полезного сигнала", Symbol="↓", Color="#5FB9D4", Severity=65 });
        Scenarios.Add(new() { Key="overload", Name="Перегрузка приёмника", Description="Компрессия и нелинейность", Symbol="!", Color="#F0B35A", Severity=70 });
        Scenarios.Add(new() { Key="componentFailure", Name="Отказ компонента", Description="Деградация активного блока", Symbol="×", Color="#FF6577", Severity=80 });
        Scenarios.Add(new() { Key="powerLoss", Name="Потеря питания", Description="Просадка общей шины", Symbol="⏻", Color="#FF6577", Severity=55 });
        Scenarios.Add(new() { Key="overheat", Name="Перегрев", Description="Температура и тепловой шум", Symbol="°", Color="#F08A5D", Severity=65 });
        Scenarios.Add(new() { Key="interference", Name="Внешняя помеха", Description="Мешающий радиосигнал", Symbol="≋", Color="#9B7BFF", Severity=60 });
        Scenarios.Add(new() { Key="movement", Name="Движение объекта", Description="Доплер и замирания", Symbol="→", Color="#2F91FF", Severity=45 });
        Scenarios.Add(new() { Key="cyberattack", Name="Кибератака", Description="Повреждение цифровых данных", Symbol="#", Color="#E077D1", Severity=40 });
        Scenarios.Add(new() { Key="antennaDamage", Name="Повреждение антенны", Description="Снижение КПД и рост КСВН", Symbol="Y", Color="#F0B35A", Severity=70 });
    }

    private void BuildCharts(double width, double height)
    {
        var wave = new PointCollection();
        var spectrum = new PointCollection();
        var amplitude = Result is null ? .15 : Math.Clamp((Result.SnrDb + 10) / 45, .06, .9);
        for (var i = 0; i < 180; i++)
        {
            var x = width * i / 179;
            var phase = i / 179.0 * Math.PI * 18 + SimulationTime * 8;
            var interference = Result?.Interference ?? 0;
            var y = height / 2 - (Math.Sin(phase) + interference * .25 * Math.Sin(phase * 1.27)) * amplitude * height * .38;
            wave.Add(new Point(x, y));

            var q = i / 179.0;
            var peak = Math.Exp(-Math.Pow((q - .5) / .035, 2)) * amplitude;
            var side = .18 * Math.Exp(-Math.Pow((q - .5) / .12, 2)) * amplitude;
            var interferer = interference * .8 * Math.Exp(-Math.Pow((q - .72) / .018, 2));
            spectrum.Add(new Point(x, height - (.08 + peak + side + interferer) * height * .86));
        }
        WavePoints = wave;
        SpectrumPoints = spectrum;
    }

    private void CreateChartPlaceholders() => BuildCharts(380, 105);

    private void RaiseTelemetry()
    {
        Raise(nameof(SignalText)); Raise(nameof(SnrText)); Raise(nameof(BerText)); Raise(nameof(TemperatureText));
        Raise(nameof(HealthText)); Raise(nameof(HealthDetail)); Raise(nameof(NoiseText));
    }
}
