using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class ElectricalRuleChecker
{
    public List<ErcIssue> Check(SchematicDocument document)
    {
        var issues = new List<ErcIssue>();
        var duplicates = document.Components.GroupBy(c => c.Reference, StringComparer.OrdinalIgnoreCase).Where(g => string.IsNullOrWhiteSpace(g.Key) || g.Count() > 1);
        foreach (var group in duplicates)
            foreach (var component in group)
                issues.Add(new("ERROR", "ERC001", string.IsNullOrWhiteSpace(group.Key) ? "Не задано позиционное обозначение." : $"Повторяется обозначение {group.Key}.", component.Id));

        var connected = document.Wires.SelectMany(w => new[] { (w.FromComponentId, w.FromPinNumber), (w.ToComponentId, w.ToPinNumber) }).ToHashSet();
        foreach (var component in document.Components)
        {
            if (string.IsNullOrWhiteSpace(component.Value) && component.Part.SymbolKind != "Ground") issues.Add(new("WARN", "ERC002", $"{component.Reference}: не задан номинал или модель.", component.Id));
            foreach (var pin in component.Part.Pins)
            {
                if (pin.ElectricalType != PinElectricalType.NoConnect && !connected.Contains((component.Id, pin.Number)))
                    issues.Add(new(pin.ElectricalType is PinElectricalType.PowerInput or PinElectricalType.Input ? "WARN" : "INFO", "ERC003", $"{component.Reference}.{pin.Number} ({pin.Name}) не подключён.", component.Id, pin.Number));
            }
        }

        if (document.Components.Count > 0 && !document.Components.Any(c => c.Part.SymbolKind == "Ground"))
            issues.Add(new("WARN", "ERC004", "На схеме отсутствует опорный узел GND (SPICE node 0)."));

        foreach (var wire in document.Wires)
        {
            if (wire.FromComponentId == wire.ToComponentId && wire.FromPinNumber == wire.ToPinNumber)
                issues.Add(new("ERROR", "ERC005", "Цепь замкнута на тот же вывод.", wire.FromComponentId, wire.FromPinNumber));
        }
        return issues;
    }
}
