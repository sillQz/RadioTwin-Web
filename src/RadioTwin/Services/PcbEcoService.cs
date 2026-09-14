using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record PcbEcoChange(string Kind, string ObjectId, string Message);
public sealed record PcbEcoConflict(string Code, string Message, bool IsBlocking = true);
public sealed record PcbEcoResult(int Added, int Updated, int Orphaned, int Reactivated, int RenamedNets,
    int PreservedTracks, IReadOnlyList<PcbEcoChange> Changes, IReadOnlyList<PcbEcoConflict> Conflicts)
{
    public bool HasBlockingConflicts => Conflicts.Any(x => x.IsBlocking);
    public override string ToString() =>
        $"+{Added} · обновлено {Updated} · архив {Orphaned} · цепей переименовано {RenamedNets} · дорожек сохранено {PreservedTracks}" +
        (Conflicts.Count > 0 ? $" · конфликтов {Conflicts.Count}" : "");
}

public sealed class PcbEcoService
{
    private readonly SchematicHierarchyService _hierarchy = new();
    private static readonly JsonSerializerOptions CloneOptions = new() { PropertyNameCaseInsensitive = true };

    public PcbEcoResult Preview(SchematicDocument schematic, PcbDocument pcb, string? variantId = null)
    {
        var clone = JsonSerializer.Deserialize<PcbDocument>(JsonSerializer.Serialize(pcb, CloneOptions), CloneOptions)
                    ?? new PcbDocument();
        return Synchronize(schematic, clone, variantId);
    }

    public PcbEcoResult Synchronize(SchematicDocument schematic, PcbDocument pcb, string? variantId = null)
    {
        _hierarchy.EnsureDefaults(schematic);
        var conflicts = AnalyzeConflicts(schematic, pcb);
        if (conflicts.Any(x => x.IsBlocking))
            return new(0, 0, 0, 0, 0, pcb.Tracks.Count, [], conflicts);
        var nets = _hierarchy.AnnotateNets(schematic);
        var desired = _hierarchy.AllComponents(schematic)
            .Where(x => !string.Equals(x.Component.Part.SymbolKind, "Ground", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Component).ToDictionary(x => x.Id, StringComparer.Ordinal);
        var existing = pcb.Footprints.Where(x => !string.IsNullOrWhiteSpace(x.SchematicComponentId))
            .GroupBy(x => x.SchematicComponentId, StringComparer.Ordinal)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal);
        var changes = new List<PcbEcoChange>();
        var netRenames = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var added = 0;
        var updated = 0;
        var orphaned = 0;
        var reactivated = 0;

        foreach (var component in desired.Values)
        {
            var variant = _hierarchy.OverrideFor(schematic, component.Id, variantId);
            var footprintName = FirstNotBlank(variant.AlternateFootprint, component.Part.Footprint,
                "Auto:" + component.Part.Name);
            var desiredPads = PcbDesignService.CreatePads(component.Part.Pins, footprintName);
            foreach (var pad in desiredPads)
                if (nets.TryGetValue(Key(component.Id, pad.Number), out var net)) pad.NetName = net;

            if (!existing.TryGetValue(component.Id, out var footprint))
            {
                var position = FindFreePosition(pcb);
                footprint = new PcbFootprint
                {
                    SchematicComponentId = component.Id,
                    Reference = component.Reference,
                    Name = footprintName,
                    X = position.X,
                    Y = position.Y,
                    IsFitted = variant.IsFitted,
                    Model3DPath = component.Part.Model3DPath,
                    Pads = desiredPads
                };
                pcb.Footprints.Add(footprint);
                added++;
                changes.Add(new("ADD", footprint.Id, $"{component.Reference}: добавлен footprint {footprintName}"));
                continue;
            }

            if (footprint.IsOrphaned) reactivated++;
            footprint.IsOrphaned = false;
            footprint.IsFitted = variant.IsFitted;
            var changed = footprint.Reference != component.Reference || footprint.Name != footprintName ||
                          footprint.Model3DPath != component.Part.Model3DPath;
            footprint.Reference = component.Reference;
            footprint.Name = footprintName;
            footprint.Model3DPath = component.Part.Model3DPath;
            MergePads(footprint, desiredPads, netRenames, ref changed);
            if (changed)
            {
                updated++;
                changes.Add(new("UPDATE", footprint.Id,
                    $"{component.Reference}: свойства и назначение цепей обновлены, геометрия сохранена"));
            }
        }

        foreach (var footprint in existing.Values.Where(x => !desired.ContainsKey(x.SchematicComponentId)))
        {
            if (!footprint.IsOrphaned)
            {
                footprint.IsOrphaned = true;
                footprint.IsFitted = false;
                orphaned++;
                changes.Add(new("ORPHAN", footprint.Id,
                    $"{footprint.Reference}: отсутствует на схеме, сохранён на PCB как архивный"));
            }
        }

        var activeNets = nets.Values.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var appliedRenames = 0;
        foreach (var (oldName, candidates) in netRenames)
        {
            if (string.IsNullOrWhiteSpace(oldName) || activeNets.Contains(oldName)) continue;
            if (candidates.Count != 1)
            {
                conflicts.Add(new("NET_SPLIT",
                    $"Цепь {oldName} разделилась на {string.Join(", ", candidates)}; существующая медь не переименована.",
                    false));
                continue;
            }
            var newName = candidates.First();
            if (string.IsNullOrWhiteSpace(newName) || string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
                continue;
            RenameCopper(pcb, oldName, newName);
            appliedRenames++;
            changes.Add(new("NET", oldName, $"{oldName} → {newName}; медь и правила сохранены"));
        }

        new PcbConstraintService().Propagate(schematic, pcb);
        return new(added, updated, orphaned, reactivated, appliedRenames, pcb.Tracks.Count, changes, conflicts);
    }

    private List<PcbEcoConflict> AnalyzeConflicts(SchematicDocument schematic, PcbDocument pcb)
    {
        var result = new List<PcbEcoConflict>();
        var components = _hierarchy.AllComponents(schematic)
            .Where(x => !string.Equals(x.Component.Part.SymbolKind, "Ground", StringComparison.OrdinalIgnoreCase))
            .Select(x => x.Component).ToList();
        foreach (var duplicate in components.GroupBy(x => x.Id, StringComparer.Ordinal).Where(x => x.Count() > 1))
            result.Add(new("DUPLICATE_COMPONENT_ID",
                $"Несколько компонентов имеют внутренний ID {duplicate.Key}.", true));
        foreach (var duplicate in components.Where(x => !string.IsNullOrWhiteSpace(x.Reference))
                     .GroupBy(x => x.Reference, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1))
            result.Add(new("DUPLICATE_REFERENCE",
                $"Обозначение {duplicate.Key} повторяется на разных листах. Выполните автоаннотацию.", true));
        foreach (var duplicate in pcb.Footprints.Where(x => !string.IsNullOrWhiteSpace(x.SchematicComponentId))
                     .GroupBy(x => x.SchematicComponentId, StringComparer.Ordinal).Where(x => x.Count() > 1))
            result.Add(new("DUPLICATE_LINK",
                $"Несколько footprints связаны с одним компонентом схемы {duplicate.Key}.", true));
        return result;
    }

    private static void MergePads(PcbFootprint footprint, IReadOnlyList<PcbPad> desired,
        IDictionary<string, HashSet<string>> netRenames, ref bool changed)
    {
        var existing = footprint.Pads.GroupBy(x => x.Number, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase);
        var merged = new List<PcbPad>();
        foreach (var wanted in desired)
        {
            if (!existing.TryGetValue(wanted.Number, out var pad))
            {
                merged.Add(wanted);
                changed = true;
                continue;
            }
            if (!string.Equals(pad.NetName, wanted.NetName, StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(pad.NetName))
                {
                    if (!netRenames.TryGetValue(pad.NetName, out var names))
                        netRenames[pad.NetName] = names = new(StringComparer.OrdinalIgnoreCase);
                    names.Add(wanted.NetName);
                }
                changed = true;
            }
            pad.OffsetX = wanted.OffsetX;
            pad.OffsetY = wanted.OffsetY;
            pad.Width = wanted.Width;
            pad.Height = wanted.Height;
            pad.Drill = wanted.Drill;
            pad.Shape = wanted.Shape;
            pad.NetName = wanted.NetName;
            merged.Add(pad);
        }
        if (merged.Count != footprint.Pads.Count) changed = true;
        footprint.Pads = merged;
    }

    private static void RenameCopper(PcbDocument pcb, string oldName, string newName)
    {
        foreach (var track in pcb.Tracks.Where(x => Same(x.NetName, oldName))) track.NetName = newName;
        foreach (var via in pcb.Vias.Where(x => Same(x.NetName, oldName))) via.NetName = newName;
        foreach (var zone in pcb.Zones.Where(x => Same(x.NetName, oldName))) zone.NetName = newName;
        foreach (var assignment in pcb.NetClassAssignments.Where(x => Same(x.NetName, oldName)))
            assignment.NetName = newName;
        foreach (var pair in pcb.DifferentialPairs)
        {
            if (Same(pair.PositiveNet, oldName)) pair.PositiveNet = newName;
            if (Same(pair.NegativeNet, oldName)) pair.NegativeNet = newName;
        }
    }

    private static (double X, double Y) FindFreePosition(PcbDocument pcb)
    {
        const double stepX = 14;
        const double stepY = 11;
        for (var row = 0; row < 100; row++)
            for (var column = 0; column < 100; column++)
            {
                var x = Math.Min(Math.Max(5, pcb.Width - 5), 7 + column * stepX);
                var y = Math.Min(Math.Max(5, pcb.Height - 5), 7 + row * stepY);
                if (x > pcb.Width - 3 || y > pcb.Height - 3) continue;
                if (pcb.Footprints.All(f => Math.Sqrt(Math.Pow(f.X - x, 2) + Math.Pow(f.Y - y, 2)) > 8))
                    return (x, y);
            }
        return (Math.Clamp(pcb.Width / 2, 0, pcb.Width), Math.Clamp(pcb.Height / 2, 0, pcb.Height));
    }

    private static string FirstNotBlank(params string?[] values) =>
        values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "Generic";
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Key(string componentId, string pinNumber) => componentId + ":" + pinNumber;
}
