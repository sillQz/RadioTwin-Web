using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace RadioTwin.Models;

public sealed record ParameterDefinition(string Key, string Name, double DefaultValue, string Unit);

public sealed record ComponentDefinition(
    string Type,
    string Name,
    string Category,
    string Symbol,
    string Color,
    string Description,
    IReadOnlyList<ParameterDefinition> Parameters);

public sealed class ComponentParameter : ObservableObject
{
    private double _value;
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public double Value { get => _value; set => Set(ref _value, value); }
}

public sealed class ComponentNode : ObservableObject
{
    private string _name = "";
    private double _x;
    private double _y;
    private bool _enabled = true;
    private double _temperature = 25;
    private bool _isSelected;
    private bool _isFailed;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SourceComponentId { get; set; } = "";
    public string Reference { get; set; } = "";
    public string SourceKind { get; set; } = "manual";
    public string Type { get; set; } = "";
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Symbol { get; set; } = "";
    public string Color { get; set; } = "#42D9B7";
    public string Description { get; set; } = "";
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public double Temperature { get => _temperature; set => Set(ref _temperature, value); }
    [JsonIgnore] public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    [JsonIgnore] public bool IsFailed { get => _isFailed; set => Set(ref _isFailed, value); }
    public ObservableCollection<ComponentParameter> Parameters { get; set; } = [];

    public double Get(string key, double fallback = 0) => Parameters.FirstOrDefault(p => p.Key == key)?.Value ?? fallback;
    public override string ToString() => string.IsNullOrWhiteSpace(Reference) ? Name : $"{Reference} · {Name}";
}

public sealed class Connection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FromId { get; set; } = "";
    public string ToId { get; set; } = "";
}

public sealed class ScenarioState : ObservableObject
{
    private bool _enabled;
    private double _severity = 50;
    private string _targetNodeId = "";
    private string _targetReference = "";
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Symbol { get; set; } = "!";
    public string Color { get; set; } = "#F0B35A";
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public double Severity { get => _severity; set => Set(ref _severity, value); }
    public string TargetNodeId { get => _targetNodeId; set => Set(ref _targetNodeId, value); }
    public string TargetReference { get => _targetReference; set => Set(ref _targetReference, value); }
    public override string ToString() => Name;
}

public sealed class ProjectDocument
{
    public string Format { get; set; } = "RadioTwinProject";
      public int Version { get; set; } = 16;
    public string ProjectName { get; set; } = "Новый проект";
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;
    public List<ComponentNode> Nodes { get; set; } = [];
    public List<Connection> Connections { get; set; } = [];
    public List<ScenarioState> Scenarios { get; set; } = [];
    public SchematicDocument Schematic { get; set; } = new();
    public PcbDocument Pcb { get; set; } = new();
    public Assembly3DDocument Assembly3D { get; set; } = new();
    public TestBenchDocument TestBench { get; set; } = new();
}

public sealed record SimulationResult(
    double SignalDbm,
    double NoiseDbm,
    double SnrDb,
    double Ber,
    double MaxTemperature,
    double FrequencyMhz,
    double Distortion,
    double PowerFactor,
    string Health,
    string Detail,
    IReadOnlySet<string> FailedNodeIds,
    double Interference);

public sealed record LogEntry(DateTime Time, string Level, string Message);

public static class ComponentCatalog
{
    private static ParameterDefinition P(string key, string name, double value, string unit) => new(key, name, value, unit);

    public static IReadOnlyList<ComponentDefinition> All { get; } =
    [
        new("source", "Генератор сигнала", "Источники", "∿", "#2F91FF", "ВЧ/НЧ источник", [P("frequency","Несущая частота",433,"МГц"),P("level","Выходной уровень",10,"dBm"),P("dataRate","Скорость данных",1000,"кбит/с")]),
        new("antenna", "Антенна", "ВЧ-тракт", "Y", "#42D9B7", "Излучение и приём", [P("gain","Усиление",3,"dBi"),P("efficiency","КПД",82,"%"),P("bandwidth","Полоса",20,"МГц"),P("vswr","КСВН",1.4,"")]),
        new("channel", "Радиоканал", "Среда", "≈", "#5FB9D4", "Распространение сигнала", [P("distance","Расстояние",1,"км"),P("pathLoss","Потери",76,"dB"),P("noiseFloor","Шумовой фон",-105,"dBm"),P("doppler","Доплер",0,"Гц")]),
        new("amplifier", "Усилитель", "ВЧ-тракт", ">", "#F0B35A", "LNA или PA", [P("gain","Усиление",20,"dB"),P("noiseFigure","Коэффициент шума",2.2,"dB"),P("p1db","P1dB",18,"dBm"),P("power","Потребление",2.5,"Вт")]),
        new("filter", "Полосовой фильтр", "ВЧ-тракт", "≋", "#9B7BFF", "Частотная селекция", [P("centerFrequency","Центральная частота",433,"МГц"),P("bandwidth","Полоса",10,"МГц"),P("insertionLoss","Вносимые потери",1.5,"dB"),P("rejection","Подавление",50,"dB")]),
        new("mixer", "Смеситель", "ВЧ-тракт", "×", "#E077D1", "Преобразование частоты", [P("loFrequency","Частота гетеродина",423,"МГц"),P("conversionLoss","Потери преобразования",6,"dB"),P("isolation","Развязка",35,"dB"),P("noiseFigure","Коэффициент шума",7,"dB")]),
        new("adc", "АЦП", "Цифровая часть", "01", "#EF7B63", "Оцифровка сигнала", [P("sampleRate","Частота дискретизации",40,"Мвыб/с"),P("bits","Разрядность",14,"бит"),P("fullScale","Полная шкала",10,"dBm"),P("clockJitter","Джиттер",0.8,"пс")]),
        new("processor", "Процессор DSP", "Цифровая часть", "µ", "#768CFF", "Обработка и протокол", [P("clock","Тактовая частота",400,"МГц"),P("load","Загрузка",35,"%"),P("dataRate","Скорость данных",1000,"кбит/с"),P("power","Потребление",4,"Вт")]),
        new("power", "Источник питания", "Питание", "⏻", "#7FC86B", "Шина электропитания", [P("voltage","Напряжение",12,"В"),P("current","Ток",3,"А"),P("ripple","Пульсации",20,"мВ"),P("efficiency","КПД",90,"%")]),
        new("sensor", "Датчик", "Контроль", "◎", "#5FB9D4", "Измерение и телеметрия", [P("sensitivity","Чувствительность",-90,"dBm"),P("accuracy","Точность",1,"%"),P("updateRate","Частота обновления",10,"Гц"),P("power","Потребление",0.2,"Вт")])
    ];

    public static ComponentNode Create(string type, double x, double y, string? name = null)
    {
        var definition = All.Single(d => d.Type == type);
        return new ComponentNode
        {
            Type = type,
            Name = name ?? definition.Name,
            Symbol = definition.Symbol,
            Color = definition.Color,
            Description = definition.Description,
            X = x,
            Y = y,
            Parameters = new ObservableCollection<ComponentParameter>(definition.Parameters.Select(p => new ComponentParameter { Key = p.Key, Name = p.Name, Value = p.DefaultValue, Unit = p.Unit }))
        };
    }
}
