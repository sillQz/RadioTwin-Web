using System.Collections.ObjectModel;
using System.Globalization;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record SystemModelSyncReport(int Components, int Connections, int Added, int Updated,
    IReadOnlyList<string> Warnings)
{
    public override string ToString() =>
        $"Схема → система: {Components} блоков, {Connections} связей · добавлено {Added}, обновлено {Updated}" +
        (Warnings.Count == 0 ? "" : $" · предупреждений {Warnings.Count}");
}

public sealed class SystemModelSyncService
{
    public SystemModelSyncReport Synchronize(SchematicDocument schematic,
        ObservableCollection<ComponentNode> nodes, ObservableCollection<Connection> connections,
        ObservableCollection<ScenarioState> scenarios)
    {
        var hierarchy = new SchematicHierarchyService();
        hierarchy.EnsureDefaults(schematic);
        var components = hierarchy.AllComponents(schematic)
            .Select(x => x.Component)
            .Where(x => !IsGround(x))
            .DistinctBy(x => x.Id)
            .ToList();
        if (components.Count == 0)
            return new(nodes.Count, connections.Count, 0, 0,
                ["В схеме нет компонентов: системная модель оставлена без изменений."]);

        var existing = nodes
            .Where(x => !string.IsNullOrWhiteSpace(x.SourceComponentId))
            .GroupBy(x => x.SourceComponentId)
            .ToDictionary(x => x.Key, x => x.First());
        var rebuilt = new List<ComponentNode>();
        var added = 0;
        var updated = 0;
        var warnings = new List<string>();
        foreach (var component in components)
        {
            var type = InferType(component);
            ComponentNode node;
            if (existing.TryGetValue(component.Id, out var current))
            {
                node = current;
                updated++;
            }
            else
            {
                node = ComponentCatalog.Create(type, component.X, component.Y,
                    $"{component.Reference} · {component.Value}".TrimEnd(' ', '·'));
                added++;
            }
            var definition = ComponentCatalog.All.First(x => x.Type == type);
            node.Id = component.Id;
            node.SourceComponentId = component.Id;
            node.Reference = component.Reference;
            node.SourceKind = "schematic";
            node.Type = type;
            node.Name = string.IsNullOrWhiteSpace(component.Value)
                ? $"{component.Reference} · {component.Part.Name}"
                : $"{component.Reference} · {component.Value}";
            node.Symbol = string.IsNullOrWhiteSpace(component.Part.Symbol) ? definition.Symbol : component.Part.Symbol;
            node.Color = string.IsNullOrWhiteSpace(component.Part.Color) ? definition.Color : component.Part.Color;
            node.Description = $"Связано со схемой: {component.Part.Name} · {component.Part.Footprint}";
            node.X = component.X;
            node.Y = component.Y;
            EnsureParameters(node, definition, component);
            rebuilt.Add(node);
            if (type == "processor" && component.Part.SymbolKind.Equals("Generic", StringComparison.OrdinalIgnoreCase))
                warnings.Add($"{component.Reference}: тип системного блока определён как processor; уточните свойство SystemType.");
        }

        var byId = components.ToDictionary(x => x.Id);
        var rebuiltConnections = new List<Connection>();
        foreach (var wire in EnumerateWires(schematic))
        {
            if (!byId.TryGetValue(wire.FromComponentId, out var from) ||
                !byId.TryGetValue(wire.ToComponentId, out var to) || from.Id == to.Id) continue;
            var fromPin = from.Part.Pins.FirstOrDefault(x => x.Number == wire.FromPinNumber);
            var toPin = to.Part.Pins.FirstOrDefault(x => x.Number == wire.ToPinNumber);
            var pair = Orient(from, fromPin, to, toPin);
            if (rebuiltConnections.Any(x => x.FromId == pair.From.Id && x.ToId == pair.To.Id)) continue;
            rebuiltConnections.Add(new Connection { FromId = pair.From.Id, ToId = pair.To.Id });
        }

        nodes.Clear();
        foreach (var node in rebuilt.OrderBy(x => x.X).ThenBy(x => x.Y)) nodes.Add(node);
        connections.Clear();
        foreach (var connection in rebuiltConnections) connections.Add(connection);
        AssignScenarioTargets(nodes, scenarios);
        return new(nodes.Count, connections.Count, added, updated, warnings);
    }

    private static IEnumerable<SchematicWire> EnumerateWires(SchematicDocument document)
    {
        foreach (var wire in document.Wires) yield return wire;
        foreach (var sheet in document.Sheets)
            foreach (var wire in sheet.Wires)
                yield return wire;
    }

    private static (SchematicComponent From, SchematicComponent To) Orient(SchematicComponent a, PartPin? aPin,
        SchematicComponent b, PartPin? bPin)
    {
        if (IsOutput(aPin) && !IsOutput(bPin)) return (a, b);
        if (IsOutput(bPin) && !IsOutput(aPin)) return (b, a);
        if (IsInput(aPin) && !IsInput(bPin)) return (b, a);
        if (IsInput(bPin) && !IsInput(aPin)) return (a, b);
        return a.X <= b.X ? (a, b) : (b, a);
    }

    private static bool IsOutput(PartPin? pin) => pin?.ElectricalType is PinElectricalType.Output or
        PinElectricalType.PowerOutput or PinElectricalType.OpenCollector;
    private static bool IsInput(PartPin? pin) => pin?.ElectricalType is PinElectricalType.Input or
        PinElectricalType.PowerInput;

    private static void AssignScenarioTargets(IReadOnlyCollection<ComponentNode> nodes,
        IEnumerable<ScenarioState> scenarios)
    {
        var preferred = nodes.FirstOrDefault(x => x.Type is "amplifier" or "processor" or "adc") ?? nodes.First();
        foreach (var scenario in scenarios.Where(x => x.Key is "componentFailure" or "overheat" or "antennaDamage"))
        {
            var target = nodes.FirstOrDefault(x => x.Id == scenario.TargetNodeId) ??
                         nodes.FirstOrDefault(x => x.Reference == scenario.TargetReference) ??
                         (scenario.Key == "antennaDamage" ? nodes.FirstOrDefault(x => x.Type == "antenna") : null) ??
                         preferred;
            scenario.TargetNodeId = target.Id;
            scenario.TargetReference = target.Reference;
        }
    }

    private static void EnsureParameters(ComponentNode node, ComponentDefinition definition,
        SchematicComponent component)
    {
        foreach (var parameter in definition.Parameters)
        {
            var existing = node.Parameters.FirstOrDefault(x => x.Key == parameter.Key);
            if (existing is null)
            {
                existing = new ComponentParameter
                    { Key = parameter.Key, Name = parameter.Name, Unit = parameter.Unit, Value = parameter.DefaultValue };
                node.Parameters.Add(existing);
            }
            var property = component.Part.Properties.FirstOrDefault(x =>
                Normalize(x.Name) == Normalize(parameter.Key) || Normalize(x.Name) == Normalize(parameter.Name));
            if (property is not null && TryNumber(property.Value, out var value)) existing.Value = value;
        }
        if (TryNumber(component.Value, out var nominal))
        {
            var primary = node.Type switch
            {
                "source" => "level",
                "amplifier" => "gain",
                "filter" => "insertionLoss",
                "power" => "voltage",
                _ => ""
            };
            var parameter = node.Parameters.FirstOrDefault(x => x.Key == primary);
            if (parameter is not null) parameter.Value = nominal;
        }
    }

    private static string InferType(SchematicComponent component)
    {
        var explicitType = component.Part.Properties.FirstOrDefault(x =>
            Normalize(x.Name) is "systemtype" or "типсистемногоблока")?.Value?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(explicitType) && ComponentCatalog.All.Any(x => x.Type == explicitType))
            return explicitType;
        var text = $"{component.Part.SymbolKind} {component.Part.Name} {component.Part.Category} {component.Reference}"
            .ToLowerInvariant();
        if (Has(text, "source", "generator", "oscillator", "генератор", "источник сигнала")) return "source";
        if (Has(text, "antenna", "антенн")) return "antenna";
        if (Has(text, "channel", "канал", "cable", "connector", "разъём")) return "channel";
        if (Has(text, "amplifier", "opamp", "mosfet", "transistor", "усилит", "lna", "pa ")) return "amplifier";
        if (Has(text, "filter", "фильтр", "inductor", "capacitor", "resistor")) return "filter";
        if (Has(text, "mixer", "смесител")) return "mixer";
        if (Has(text, "adc", "ацп")) return "adc";
        if (Has(text, "power", "supply", "regulator", "питан", "стабилиз")) return "power";
        if (Has(text, "sensor", "датчик")) return "sensor";
        return "processor";
    }

    private static bool IsGround(SchematicComponent component) =>
        component.Part.SymbolKind.Equals("Ground", StringComparison.OrdinalIgnoreCase);
    private static bool Has(string value, params string[] fragments) => fragments.Any(value.Contains);
    private static string Normalize(string value) => new(value.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
    private static bool TryNumber(string? text, out double value)
    {
        var token = new string((text ?? "").Trim().Replace(',', '.').TakeWhile(c => char.IsDigit(c) || c is '-' or '+' or '.' or 'e' or 'E').ToArray());
        return double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
