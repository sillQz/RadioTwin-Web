using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record SchematicSheetInfo(string Id, string Name, string ParentSheetId, string Path, bool IsRoot)
{
    public override string ToString() => IsRoot ? $"⌂ {Name}" : $"└ {Path}";
}

public sealed class SchematicHierarchyService
{
    public void EnsureDefaults(SchematicDocument document)
    {
        if (string.IsNullOrWhiteSpace(document.ActiveSheetId) ||
            document.ActiveSheetId != document.Id && document.Sheets.All(x => x.Id != document.ActiveSheetId))
            document.ActiveSheetId = document.Id;
        if (document.Variants.Count == 0)
            document.Variants.Add(new AssemblyVariant { Name = "Основной", Description = "Базовая комплектация" });
        if (string.IsNullOrWhiteSpace(document.ActiveVariantId) ||
            document.Variants.All(x => x.Id != document.ActiveVariantId))
            document.ActiveVariantId = document.Variants[0].Id;
    }

    public ObservableCollection<SchematicComponent> Components(SchematicDocument document, string? sheetId = null)
        => Resolve(document, sheetId).Components;

    public ObservableCollection<SchematicWire> Wires(SchematicDocument document, string? sheetId = null)
        => Resolve(document, sheetId).Wires;

    public ObservableCollection<SchematicPort> Ports(SchematicDocument document, string? sheetId = null)
        => Resolve(document, sheetId).Ports;

    public ObservableCollection<SchematicNetLabel> NetLabels(SchematicDocument document, string? sheetId = null)
        => Resolve(document, sheetId).NetLabels;

    public ObservableCollection<SchematicBus> Buses(SchematicDocument document, string? sheetId = null)
        => Resolve(document, sheetId).Buses;

    public ObservableCollection<SchematicBusEntry> BusEntries(SchematicDocument document, string? sheetId = null)
        => Resolve(document, sheetId).BusEntries;

    public ObservableCollection<SchematicPinDirective> PinDirectives(SchematicDocument document,
        string? sheetId = null) => Resolve(document, sheetId).PinDirectives;

    public static IReadOnlyList<string> ExpandBusMembers(SchematicBus bus)
    {
        var step = bus.EndIndex >= bus.StartIndex ? 1 : -1;
        var count = Math.Min(1024, Math.Abs(bus.EndIndex - bus.StartIndex) + 1);
        return Enumerable.Range(0, count).Select(offset => $"{bus.Name}[{bus.StartIndex + offset * step}]").ToList();
    }

    public IReadOnlyList<SchematicSheetInfo> GetSheets(SchematicDocument document)
    {
        EnsureDefaults(document);
        var result = new List<SchematicSheetInfo>
        {
            new(document.Id, document.Name, "", document.Name, true)
        };
        AddChildren(document, document.Id, document.Name, result);
        foreach (var orphan in document.Sheets.Where(x => x.ParentSheetId != document.Id &&
                     document.Sheets.All(p => p.Id != x.ParentSheetId)))
            AddSheetTree(document, orphan, document.Name, result);
        return result;
    }

    public SchematicSheet AddSheet(SchematicDocument document, string name, string? parentSheetId = null)
    {
        EnsureDefaults(document);
        var parent = string.IsNullOrWhiteSpace(parentSheetId) ? document.ActiveSheetId : parentSheetId;
        var baseName = string.IsNullOrWhiteSpace(name) ? "Новый лист" : name.Trim();
        var sheet = new SchematicSheet
        {
            Name = baseName,
            InstanceName = UniqueInstanceName(document, baseName),
            ParentSheetId = parent
        };
        document.Sheets.Add(sheet);
        document.ActiveSheetId = sheet.Id;
        return sheet;
    }

    public bool RemoveSheet(SchematicDocument document, string sheetId)
    {
        if (sheetId == document.Id) return false;
        var descendants = new HashSet<string>(StringComparer.Ordinal);
        CollectDescendants(document, sheetId, descendants);
        descendants.Add(sheetId);
        foreach (var sheet in document.Sheets.Where(x => descendants.Contains(x.Id)).ToList())
            document.Sheets.Remove(sheet);
        document.ActiveSheetId = document.Id;
        return true;
    }

    public IEnumerable<(string SheetId, SchematicComponent Component)> AllComponents(SchematicDocument document)
    {
        foreach (var component in document.Components) yield return (document.Id, component);
        foreach (var sheet in document.Sheets)
            foreach (var component in sheet.Components)
                yield return (sheet.Id, component);
    }

    public Dictionary<string, string> AnnotateNets(SchematicDocument document)
    {
        EnsureDefaults(document);
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sheet in EnumerateContent(document))
        {
            var set = new DisjointSet();
            foreach (var component in sheet.Components)
                foreach (var pin in component.Part.Pins)
                    set.Add(Key(component.Id, pin.Number));
            foreach (var wire in sheet.Wires)
                set.Union(Key(wire.FromComponentId, wire.FromPinNumber), Key(wire.ToComponentId, wire.ToPinNumber));

            var preferredNames = new Dictionary<string, List<(int Priority, string Name)>>(StringComparer.Ordinal);
            void Prefer(string key, int priority, string? name)
            {
                if (string.IsNullOrWhiteSpace(name)) return;
                var root = set.Find(key);
                if (!preferredNames.TryGetValue(root, out var names)) preferredNames[root] = names = [];
                names.Add((priority, name.Trim()));
            }

            foreach (var component in sheet.Components.Where(x =>
                         string.Equals(x.Part.SymbolKind, "Ground", StringComparison.OrdinalIgnoreCase)))
                foreach (var pin in component.Part.Pins)
                    Prefer(Key(component.Id, pin.Number), 100, "GND");
            foreach (var wire in sheet.Wires)
            {
                Prefer(Key(wire.FromComponentId, wire.FromPinNumber), 80, wire.Label);
                Prefer(Key(wire.ToComponentId, wire.ToPinNumber), 80, wire.Label);
            }
            foreach (var port in sheet.Ports)
                Prefer(Key(port.ComponentId, port.PinNumber), 90,
                    string.IsNullOrWhiteSpace(port.GlobalNetName) ? port.Name : port.GlobalNetName);
            foreach (var label in sheet.NetLabels)
            {
                var effectiveName = label.Scope == NetLabelScope.Local
                    ? $"LOCAL/{sheet.Id[..Math.Min(8, sheet.Id.Length)]}/{label.Name.Trim()}"
                    : label.Name.Trim();
                Prefer(Key(label.ComponentId, label.PinNumber),
                    label.Scope == NetLabelScope.Global ? 97 : label.Scope == NetLabelScope.Hierarchical ? 94 : 85,
                    effectiveName);
            }
            foreach (var entry in sheet.BusEntries)
                Prefer(Key(entry.ComponentId, entry.PinNumber), 92, entry.MemberName);
            foreach (var directive in sheet.PinDirectives.Where(x =>
                         x.Kind == SchematicPinDirectiveKind.PowerFlag))
                Prefer(Key(directive.ComponentId, directive.PinNumber), 88,
                    sheet.NetLabels.FirstOrDefault(x => x.ComponentId == directive.ComponentId &&
                                                        x.PinNumber == directive.PinNumber)?.Name);

            foreach (var group in sheet.Components.SelectMany(c => c.Part.Pins.Select(p => Key(c.Id, p.Number)))
                         .GroupBy(set.Find))
            {
                var stableKey = group.OrderBy(x => x, StringComparer.Ordinal).First();
                var name = preferredNames.TryGetValue(group.Key, out var names)
                    ? names.OrderByDescending(x => x.Priority).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase).First().Name
                    : "N$" + StableSuffix(stableKey);
                foreach (var pinKey in group) result[pinKey] = name;
            }
        }
        return result;
    }

    public AssemblyVariant ActiveVariant(SchematicDocument document)
    {
        EnsureDefaults(document);
        return document.Variants.First(x => x.Id == document.ActiveVariantId);
    }

    public VariantComponentOverride OverrideFor(SchematicDocument document, string componentId,
        string? variantId = null, bool create = false)
    {
        EnsureDefaults(document);
        var variant = document.Variants.FirstOrDefault(x => x.Id == (variantId ?? document.ActiveVariantId))
                      ?? ActiveVariant(document);
        var value = variant.Overrides.FirstOrDefault(x => x.ComponentId == componentId);
        if (value is not null || !create) return value ?? new VariantComponentOverride { ComponentId = componentId };
        value = new VariantComponentOverride { ComponentId = componentId };
        variant.Overrides.Add(value);
        return value;
    }

    private static SheetContent Resolve(SchematicDocument document, string? sheetId)
    {
        var id = string.IsNullOrWhiteSpace(sheetId) ? document.ActiveSheetId : sheetId;
        if (string.IsNullOrWhiteSpace(id) || id == document.Id)
            return new(document.Components, document.Wires, document.Ports, document.NetLabels, document.Buses,
                document.BusEntries, document.PinDirectives);
        var sheet = document.Sheets.FirstOrDefault(x => x.Id == id);
        return sheet is null
            ? new(document.Components, document.Wires, document.Ports, document.NetLabels, document.Buses,
                document.BusEntries, document.PinDirectives)
            : new(sheet.Components, sheet.Wires, sheet.Ports, sheet.NetLabels, sheet.Buses, sheet.BusEntries,
                sheet.PinDirectives);
    }

    private static IEnumerable<(string Id, ObservableCollection<SchematicComponent> Components,
        ObservableCollection<SchematicWire> Wires, ObservableCollection<SchematicPort> Ports,
        ObservableCollection<SchematicNetLabel> NetLabels, ObservableCollection<SchematicBus> Buses,
        ObservableCollection<SchematicBusEntry> BusEntries,
        ObservableCollection<SchematicPinDirective> PinDirectives)> EnumerateContent(
        SchematicDocument document)
    {
        yield return (document.Id, document.Components, document.Wires, document.Ports, document.NetLabels,
            document.Buses, document.BusEntries, document.PinDirectives);
        foreach (var sheet in document.Sheets)
            yield return (sheet.Id, sheet.Components, sheet.Wires, sheet.Ports, sheet.NetLabels, sheet.Buses,
                sheet.BusEntries, sheet.PinDirectives);
    }

    private static void AddChildren(SchematicDocument document, string parentId, string path,
        ICollection<SchematicSheetInfo> result)
    {
        foreach (var child in document.Sheets.Where(x => x.ParentSheetId == parentId)
                     .OrderBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase))
            AddSheetTree(document, child, path, result);
    }

    private static void AddSheetTree(SchematicDocument document, SchematicSheet sheet, string parentPath,
        ICollection<SchematicSheetInfo> result)
    {
        var path = parentPath + " / " + sheet.Name;
        result.Add(new(sheet.Id, sheet.Name, sheet.ParentSheetId, path, false));
        AddChildren(document, sheet.Id, path, result);
    }

    private static void CollectDescendants(SchematicDocument document, string parentId, ISet<string> result)
    {
        foreach (var child in document.Sheets.Where(x => x.ParentSheetId == parentId))
        {
            if (!result.Add(child.Id)) continue;
            CollectDescendants(document, child.Id, result);
        }
    }

    private static string UniqueInstanceName(SchematicDocument document, string name)
    {
        var stem = new string(name.Where(char.IsLetterOrDigit).ToArray());
        if (string.IsNullOrWhiteSpace(stem)) stem = "Sheet";
        var used = document.Sheets.Select(x => x.InstanceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 1;; i++)
        {
            var candidate = stem + i.ToString(CultureInfo.InvariantCulture);
            if (!used.Contains(candidate)) return candidate;
        }
    }

    private static string StableSuffix(string value)
    {
        uint hash = 2166136261;
        foreach (var ch in value) hash = (hash ^ ch) * 16777619;
        return hash.ToString("X8", CultureInfo.InvariantCulture);
    }

    private static string Key(string componentId, string pinNumber) => componentId + ":" + pinNumber;
    private sealed record SheetContent(ObservableCollection<SchematicComponent> Components,
        ObservableCollection<SchematicWire> Wires, ObservableCollection<SchematicPort> Ports,
        ObservableCollection<SchematicNetLabel> NetLabels, ObservableCollection<SchematicBus> Buses,
        ObservableCollection<SchematicBusEntry> BusEntries,
        ObservableCollection<SchematicPinDirective> PinDirectives);

    private sealed class DisjointSet
    {
        private readonly Dictionary<string, string> _parents = [];
        public void Add(string value) { if (!_parents.ContainsKey(value)) _parents[value] = value; }
        public string Find(string value)
        {
            Add(value);
            if (_parents[value] != value) _parents[value] = Find(_parents[value]);
            return _parents[value];
        }
        public void Union(string a, string b)
        {
            var rootA = Find(a);
            var rootB = Find(b);
            if (rootA != rootB) _parents[rootB] = rootA;
        }
    }
}

public sealed class BomRow
{
    public string Key { get; set; } = "";
    public int Quantity { get; set; }
    public string References { get; set; } = "";
    public string Value { get; set; } = "";
    public string Footprint { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string PartNumber { get; set; } = "";
    public bool IsFitted { get; set; } = true;
    public string VariantName { get; set; } = "";
    public override string ToString() =>
        $"{(IsFitted ? Quantity.ToString(CultureInfo.InvariantCulture) : "DNP")} × {References} · {Value} · {PartNumber}";
}

public sealed record BomGenerationResult(IReadOnlyList<BomRow> Rows, int DesignComponents, int FittedComponents,
    int DnpComponents, string VariantName);

public sealed class BomService
{
    private readonly SchematicHierarchyService _hierarchy = new();

    public AssemblyVariant AddVariant(SchematicDocument document, string name)
    {
        _hierarchy.EnsureDefaults(document);
        var variant = new AssemblyVariant
        {
            Name = string.IsNullOrWhiteSpace(name) ? $"Вариант {document.Variants.Count + 1}" : name.Trim(),
            Description = "Вариант сборки"
        };
        document.Variants.Add(variant);
        document.ActiveVariantId = variant.Id;
        return variant;
    }

    public BomGenerationResult Generate(SchematicDocument document, string? variantId = null)
    {
        _hierarchy.EnsureDefaults(document);
        var variant = document.Variants.FirstOrDefault(x => x.Id == (variantId ?? document.ActiveVariantId))
                      ?? _hierarchy.ActiveVariant(document);
        var lines = new List<BomLine>();
        foreach (var (_, component) in _hierarchy.AllComponents(document)
                     .Where(x => !string.Equals(x.Component.Part.SymbolKind, "Ground",
                         StringComparison.OrdinalIgnoreCase)))
        {
            var value = variant.Overrides.FirstOrDefault(x => x.ComponentId == component.Id);
            var fitted = value?.IsFitted ?? true;
            var actualValue = BlankFallback(value?.AlternateValue, component.Value, component.Part.DefaultValue);
            var manufacturer = BlankFallback(value?.AlternateManufacturer, component.Part.Manufacturer);
            var partNumber = BlankFallback(value?.AlternatePartNumber, component.Part.ManufacturerPartNumber);
            var footprint = BlankFallback(value?.AlternateFootprint, component.Part.Footprint);
            lines.Add(new(component.Reference, actualValue, footprint, manufacturer, partNumber, fitted));
        }
        var rows = lines.GroupBy(x => string.Join("\u001f", x.Fitted, x.Value, x.Footprint, x.Manufacturer, x.PartNumber),
                StringComparer.OrdinalIgnoreCase)
            .Select(group =>
            {
                var first = group.First();
                return new BomRow
                {
                    Key = group.Key,
                    Quantity = group.Count(),
                    References = string.Join(", ", group.Select(x => x.Reference).OrderBy(ReferenceOrder)),
                    Value = first.Value,
                    Footprint = first.Footprint,
                    Manufacturer = first.Manufacturer,
                    PartNumber = first.PartNumber,
                    IsFitted = first.Fitted,
                    VariantName = variant.Name
                };
            }).OrderByDescending(x => x.IsFitted).ThenBy(x => x.References, StringComparer.OrdinalIgnoreCase).ToList();
        return new(rows, lines.Count, lines.Count(x => x.Fitted), lines.Count(x => !x.Fitted), variant.Name);
    }

    public string ExportCsv(SchematicDocument document, string? variantId = null)
    {
        var result = Generate(document, variantId);
        var text = new StringBuilder();
        text.AppendLine("Variant;Status;Quantity;References;Value;Footprint;Manufacturer;PartNumber");
        foreach (var row in result.Rows)
            text.AppendLine(string.Join(";", Csv(row.VariantName), row.IsFitted ? "FITTED" : "DNP",
                row.Quantity.ToString(CultureInfo.InvariantCulture), Csv(row.References), Csv(row.Value),
                Csv(row.Footprint), Csv(row.Manufacturer), Csv(row.PartNumber)));
        return text.ToString();
    }

    private static string BlankFallback(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";
    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    private static string ReferenceOrder(BomLine line) => ReferenceOrder(line.Reference);
    private static string ReferenceOrder(string reference)
    {
        var prefix = new string(reference.TakeWhile(char.IsLetter).ToArray());
        var suffix = new string(reference.SkipWhile(char.IsLetter).ToArray());
        return prefix.PadRight(6) + (int.TryParse(suffix, out var number) ? number.ToString("D8") : suffix);
    }
    private sealed record BomLine(string Reference, string Value, string Footprint, string Manufacturer,
        string PartNumber, bool Fitted);
}
