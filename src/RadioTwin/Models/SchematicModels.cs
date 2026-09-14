using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace RadioTwin.Models;

public enum PinElectricalType { Passive, Input, Output, Bidirectional, PowerInput, PowerOutput, OpenCollector, NoConnect }
public enum PinSide { Left, Right, Top, Bottom }

public sealed class PartPin
{
    public string Number { get; set; } = "1";
    public string Name { get; set; } = "";
    public PinElectricalType ElectricalType { get; set; } = PinElectricalType.Passive;
    public PinSide Side { get; set; } = PinSide.Left;
    public override string ToString() => $"{Number} · {Name} · {ElectricalType}";
}

public sealed class PartProperty
{
    public string Name { get; set; } = "";
    public string Value { get; set; } = "";
    public string Unit { get; set; } = "";
}

public sealed class ElectronicPartDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Компонент";
    public string Category { get; set; } = "Пользовательские";
    public string Prefix { get; set; } = "X";
    public string SymbolKind { get; set; } = "Generic";
    public string Symbol { get; set; } = "▭";
    public string Color { get; set; } = "#42D9B7";
    public string Description { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string ManufacturerPartNumber { get; set; } = "";
    public string Footprint { get; set; } = "";
    public string DefaultValue { get; set; } = "";
    public string SpiceModel { get; set; } = "";
    public string Model3DPath { get; set; } = "";
    public string DatasheetUrl { get; set; } = "";
    public string Source { get; set; } = "RadioTwin";
    public List<PartPin> Pins { get; set; } = [];
    public List<PartProperty> Properties { get; set; } = [];
}

public sealed class ManufacturerModelEntry
{
    public string Name { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string PartNumber { get; set; } = "";
    public string SpiceModelName { get; set; } = "";
    public string SpiceText { get; set; } = "";
    public string StepModelPath { get; set; } = "";
    public string SourceFile { get; set; } = "";
    public DateTime ImportedAt { get; set; } = DateTime.UtcNow;
}

public sealed class SchematicComponent : ObservableObject
{
    private string _reference = "X1";
    private string _value = "";
    private double _x;
    private double _y;
    private double _rotation;
    private bool _isSelected;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public ElectronicPartDefinition Part { get; set; } = new();
    public string Reference { get => _reference; set => Set(ref _reference, value); }
    public string Value { get => _value; set => Set(ref _value, value); }
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double Rotation { get => _rotation; set => Set(ref _rotation, value); }
    [JsonIgnore] public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
}

public sealed class SchematicWire
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string FromComponentId { get; set; } = "";
    public string FromPinNumber { get; set; } = "";
    public string ToComponentId { get; set; } = "";
    public string ToPinNumber { get; set; } = "";
    public string Label { get; set; } = "";
}

public enum HierarchicalPortDirection { Input, Output, Bidirectional, Power }

public sealed class SchematicPort
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "PORT";
    public HierarchicalPortDirection Direction { get; set; } = HierarchicalPortDirection.Bidirectional;
    public string ComponentId { get; set; } = "";
    public string PinNumber { get; set; } = "";
    public string GlobalNetName { get; set; } = "";
}

public enum NetLabelScope { Local, Hierarchical, Global }
public enum SchematicPinDirectiveKind { NoConnect, PowerFlag, TestPoint }

public sealed class SchematicNetLabel
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "NET";
    public NetLabelScope Scope { get; set; } = NetLabelScope.Local;
    public string ComponentId { get; set; } = "";
    public string PinNumber { get; set; } = "";
    public override string ToString() => $"{Name} · {Scope} · pin {PinNumber}";
}

public sealed class SchematicBus
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "DATA";
    public int StartIndex { get; set; }
    public int EndIndex { get; set; } = 7;
    public double X1 { get; set; } = 100;
    public double Y1 { get; set; } = 520;
    public double X2 { get; set; } = 920;
    public double Y2 { get; set; } = 520;
    public string DisplayName => $"{Name}[{StartIndex}..{EndIndex}]";
    public override string ToString() => DisplayName;
}

public sealed class SchematicBusEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string BusId { get; set; } = "";
    public string MemberName { get; set; } = "";
    public string ComponentId { get; set; } = "";
    public string PinNumber { get; set; } = "";
    public override string ToString() => $"{MemberName} · pin {PinNumber}";
}

public sealed class SchematicPinDirective
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ComponentId { get; set; } = "";
    public string PinNumber { get; set; } = "";
    public SchematicPinDirectiveKind Kind { get; set; }
    public string Note { get; set; } = "";
    public override string ToString() => $"{Kind} · pin {PinNumber}";
}

public sealed class SchematicSheet
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Дочерний лист";
    public string ParentSheetId { get; set; } = "";
    public string InstanceName { get; set; } = "Sheet1";
    public ObservableCollection<SchematicComponent> Components { get; set; } = [];
    public ObservableCollection<SchematicWire> Wires { get; set; } = [];
    public ObservableCollection<SchematicPort> Ports { get; set; } = [];
    public ObservableCollection<SchematicNetLabel> NetLabels { get; set; } = [];
    public ObservableCollection<SchematicBus> Buses { get; set; } = [];
    public ObservableCollection<SchematicBusEntry> BusEntries { get; set; } = [];
    public ObservableCollection<SchematicPinDirective> PinDirectives { get; set; } = [];
    public override string ToString()=>Name;
}

public sealed class VariantComponentOverride
{
    public string ComponentId { get; set; } = "";
    public bool IsFitted { get; set; } = true;
    public string AlternateValue { get; set; } = "";
    public string AlternateManufacturer { get; set; } = "";
    public string AlternatePartNumber { get; set; } = "";
    public string AlternateFootprint { get; set; } = "";
}

public sealed class AssemblyVariant
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Основной";
    public string Description { get; set; } = "Базовая комплектация";
    public ObservableCollection<VariantComponentOverride> Overrides { get; set; } = [];
    public override string ToString()=>Name;
}

public sealed class SchematicNetConstraint
{
    public string NetName { get; set; } = "";
    public string NetClassName { get; set; } = "Default";
    public bool IsCritical { get; set; }
    public double MaxLengthMm { get; set; }
    public double TargetImpedanceOhm { get; set; }
    public string DifferentialMateNet { get; set; } = "";
    public double LengthToleranceMm { get; set; } = .5;
    public string Notes { get; set; } = "";
    public override string ToString() =>
        $"{NetName} · {NetClassName}" +
        (MaxLengthMm > 0 ? $" · ≤ {MaxLengthMm:F1} мм" : "") +
        (!string.IsNullOrWhiteSpace(DifferentialMateNet) ? $" · ↔ {DifferentialMateNet}" : "");
}

public sealed class SchematicDocument : ObservableObject
{
    private string _name = "Главная схема";
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }
    public ObservableCollection<SchematicComponent> Components { get; set; } = [];
    public ObservableCollection<SchematicWire> Wires { get; set; } = [];
    public ObservableCollection<SchematicPort> Ports { get; set; } = [];
    public ObservableCollection<SchematicNetLabel> NetLabels { get; set; } = [];
    public ObservableCollection<SchematicBus> Buses { get; set; } = [];
    public ObservableCollection<SchematicBusEntry> BusEntries { get; set; } = [];
    public ObservableCollection<SchematicPinDirective> PinDirectives { get; set; } = [];
    public ObservableCollection<SchematicSheet> Sheets { get; set; } = [];
    public string ActiveSheetId { get; set; } = "";
    public ObservableCollection<AssemblyVariant> Variants { get; set; } = [];
    public string ActiveVariantId { get; set; } = "";
    public ObservableCollection<SchematicNetConstraint> NetConstraints { get; set; } = [];
    public ObservableCollection<ElectronicPartDefinition> ImportedParts { get; set; } = [];
    public ObservableCollection<ManufacturerModelEntry> ManufacturerModels { get; set; } = [];
}

public sealed record ErcIssue(string Severity, string Code, string Message, string? ComponentId = null, string? PinNumber = null);

public sealed class CatalogSearchResult
{
    public string Provider { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string PartNumber { get; set; } = "";
    public string Description { get; set; } = "";
    public string Category { get; set; } = "";
    public string DatasheetUrl { get; set; } = "";
    public string ProductUrl { get; set; } = "";
    public string Availability { get; set; } = "";
    public string Price { get; set; } = "";
}
