using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class SchematicProfessionalErcService
{
    private readonly SchematicHierarchyService _hierarchy = new();

    public List<ErcIssue> Check(SchematicDocument document)
    {
        _hierarchy.EnsureDefaults(document);
        var issues = new List<ErcIssue>();
        var nets = _hierarchy.AnnotateNets(document);
        var components = _hierarchy.AllComponents(document).ToList();

        foreach (var group in components.GroupBy(x => x.Component.Reference, StringComparer.OrdinalIgnoreCase)
                     .Where(x => string.IsNullOrWhiteSpace(x.Key) || x.Count() > 1))
            foreach (var item in group)
                issues.Add(new("ERROR", "ERC101", string.IsNullOrWhiteSpace(group.Key)
                    ? "Не задано позиционное обозначение."
                    : $"Позиционное обозначение {group.Key} повторяется на нескольких листах.",
                    item.Component.Id));

        foreach (var content in Contents(document))
        {
            var componentById = content.Components.ToDictionary(x => x.Id, StringComparer.Ordinal);
            var connected = content.Wires.SelectMany(x => new[]
                {
                    Key(x.FromComponentId, x.FromPinNumber), Key(x.ToComponentId, x.ToPinNumber)
                })
                .Concat(content.Ports.Select(x => Key(x.ComponentId, x.PinNumber)))
                .Concat(content.NetLabels.Select(x => Key(x.ComponentId, x.PinNumber)))
                .Concat(content.BusEntries.Select(x => Key(x.ComponentId, x.PinNumber)))
                .ToHashSet(StringComparer.Ordinal);

            foreach (var component in content.Components)
            {
                if (string.IsNullOrWhiteSpace(component.Value) &&
                    !string.Equals(component.Part.SymbolKind, "Ground", StringComparison.OrdinalIgnoreCase))
                    issues.Add(new("WARN", "ERC102",
                        $"{component.Reference}: не задан номинал или модель.", component.Id));

                foreach (var pin in component.Part.Pins)
                {
                    var key = Key(component.Id, pin.Number);
                    var directives = content.PinDirectives.Where(x =>
                        x.ComponentId == component.Id && x.PinNumber == pin.Number).ToList();
                    var noConnect = directives.Any(x => x.Kind == SchematicPinDirectiveKind.NoConnect);
                    if (noConnect && connected.Contains(key))
                        issues.Add(new("ERROR", "ERC103",
                            $"{component.Reference}.{pin.Number}: No Connect противоречит подключению цепи.",
                            component.Id, pin.Number));
                    else if (!noConnect && !connected.Contains(key) && pin.ElectricalType != PinElectricalType.NoConnect)
                    {
                        var severity = pin.ElectricalType switch
                        {
                            PinElectricalType.PowerInput => "ERROR",
                            PinElectricalType.Input or PinElectricalType.Output => "WARN",
                            _ => "INFO"
                        };
                        issues.Add(new(severity, "ERC104",
                            $"{component.Reference}.{pin.Number} ({pin.Name}) не подключён; поставьте No Connect, если это сделано намеренно.",
                            component.Id, pin.Number));
                    }
                }
            }

            foreach (var wire in content.Wires)
            {
                if (wire.FromComponentId == wire.ToComponentId && wire.FromPinNumber == wire.ToPinNumber)
                    issues.Add(new("ERROR", "ERC105", "Провод замкнут на тот же вывод.",
                        wire.FromComponentId, wire.FromPinNumber));
                ValidateTarget(componentById, wire.FromComponentId, wire.FromPinNumber, "провод", issues);
                ValidateTarget(componentById, wire.ToComponentId, wire.ToPinNumber, "провод", issues);
            }

            foreach (var label in content.NetLabels)
            {
                if (string.IsNullOrWhiteSpace(label.Name))
                    issues.Add(new("ERROR", "ERC106", "Метка цепи не имеет имени.", label.ComponentId,
                        label.PinNumber));
                ValidateTarget(componentById, label.ComponentId, label.PinNumber, "метка цепи", issues);
            }

            foreach (var group in content.NetLabels.GroupBy(x => Key(x.ComponentId, x.PinNumber))
                         .Where(x => x.Select(y => y.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1))
                issues.Add(new("ERROR", "ERC107",
                    $"На одном выводе заданы конфликтующие метки: {string.Join(", ", group.Select(x => x.Name).Distinct())}.",
                    group.First().ComponentId, group.First().PinNumber));

            foreach (var bus in content.Buses)
            {
                if (string.IsNullOrWhiteSpace(bus.Name) || Math.Abs(bus.EndIndex - bus.StartIndex) > 1023)
                    issues.Add(new("ERROR", "ERC108", $"Некорректное описание шины {bus.DisplayName}."));
            }

            foreach (var entry in content.BusEntries)
            {
                var bus = content.Buses.FirstOrDefault(x => x.Id == entry.BusId);
                if (bus is null)
                    issues.Add(new("ERROR", "ERC109", $"Ответвление {entry.MemberName} ссылается на удалённую шину.",
                        entry.ComponentId, entry.PinNumber));
                else if (!SchematicHierarchyService.ExpandBusMembers(bus)
                             .Contains(entry.MemberName, StringComparer.OrdinalIgnoreCase))
                    issues.Add(new("ERROR", "ERC110",
                        $"{entry.MemberName} не входит в диапазон {bus.DisplayName}.",
                        entry.ComponentId, entry.PinNumber));
                ValidateTarget(componentById, entry.ComponentId, entry.PinNumber, "ответвление шины", issues);
            }
        }

        foreach (var net in nets.GroupBy(x => x.Value, StringComparer.OrdinalIgnoreCase))
        {
            var pins = net.Select(item => FindPin(components, item.Key)).Where(x => x is not null)
                .Select(x => x!.Value).ToList();
            var drivers = pins.Where(x => x.Pin.ElectricalType is PinElectricalType.Output
                or PinElectricalType.PowerOutput).ToList();
            if (drivers.Count > 1)
                issues.Add(new("ERROR", "ERC111",
                    $"Цепь {net.Key}: несколько активных выходов ({string.Join(", ", drivers.Select(x => x.Component.Reference + "." + x.Pin.Number))})."));

            var powerInputs = pins.Where(x => x.Pin.ElectricalType == PinElectricalType.PowerInput).ToList();
            if (powerInputs.Count > 0 && pins.All(x => x.Pin.ElectricalType != PinElectricalType.PowerOutput) &&
                !HasPowerFlag(document, net.Select(x => x.Key)))
                issues.Add(new("WARN", "ERC112",
                    $"Цепь {net.Key} питает входы, но не содержит Power Output или Power Flag."));
        }

        if (components.Count > 0 && components.All(x =>
                !string.Equals(x.Component.Part.SymbolKind, "Ground", StringComparison.OrdinalIgnoreCase)))
            issues.Add(new("WARN", "ERC113", "В проекте отсутствует опорный узел GND (SPICE node 0)."));

        return issues.OrderBy(x => SeverityRank(x.Severity)).ThenBy(x => x.Code).ToList();
    }

    private static void ValidateTarget(IReadOnlyDictionary<string, SchematicComponent> components,
        string componentId, string pinNumber, string owner, ICollection<ErcIssue> issues)
    {
        if (!components.TryGetValue(componentId, out var component))
            issues.Add(new("ERROR", "ERC114", $"{owner}: целевой компонент не найден.", componentId, pinNumber));
        else if (component.Part.Pins.All(x => x.Number != pinNumber))
            issues.Add(new("ERROR", "ERC115",
                $"{owner}: вывод {component.Reference}.{pinNumber} не существует.", componentId, pinNumber));
    }

    private static (SchematicComponent Component, PartPin Pin)? FindPin(
        IReadOnlyList<(string SheetId, SchematicComponent Component)> components, string key)
    {
        var split = key.LastIndexOf(':');
        if (split < 0) return null;
        var componentId = key[..split];
        var pinNumber = key[(split + 1)..];
        var component = components.FirstOrDefault(x => x.Component.Id == componentId).Component;
        var pin = component?.Part.Pins.FirstOrDefault(x => x.Number == pinNumber);
        return component is null || pin is null ? null : (component, pin);
    }

    private static bool HasPowerFlag(SchematicDocument document, IEnumerable<string> pinKeys)
    {
        var keys = pinKeys.ToHashSet(StringComparer.Ordinal);
        return Contents(document).SelectMany(x => x.PinDirectives)
            .Any(x => x.Kind == SchematicPinDirectiveKind.PowerFlag && keys.Contains(Key(x.ComponentId, x.PinNumber)));
    }

    private static IEnumerable<SheetContent> Contents(SchematicDocument document)
    {
        yield return new(document.Components, document.Wires, document.Ports, document.NetLabels, document.Buses,
            document.BusEntries, document.PinDirectives);
        foreach (var sheet in document.Sheets)
            yield return new(sheet.Components, sheet.Wires, sheet.Ports, sheet.NetLabels, sheet.Buses,
                sheet.BusEntries, sheet.PinDirectives);
    }

    private static int SeverityRank(string value) => value switch { "ERROR" => 0, "WARN" => 1, _ => 2 };
    private static string Key(string componentId, string pinNumber) => componentId + ":" + pinNumber;

    private sealed record SheetContent(IReadOnlyList<SchematicComponent> Components,
        IReadOnlyList<SchematicWire> Wires, IReadOnlyList<SchematicPort> Ports,
        IReadOnlyList<SchematicNetLabel> NetLabels, IReadOnlyList<SchematicBus> Buses,
        IReadOnlyList<SchematicBusEntry> BusEntries, IReadOnlyList<SchematicPinDirective> PinDirectives);
}
