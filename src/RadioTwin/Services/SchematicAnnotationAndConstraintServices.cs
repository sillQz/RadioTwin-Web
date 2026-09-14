using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record AnnotationChange(string ComponentId, string OldReference, string NewReference, string SheetId);
public sealed record AnnotationResult(IReadOnlyList<AnnotationChange> Changes, int Components,
    IReadOnlyList<string> DuplicateReferences)
{
    public override string ToString() => $"{Components} компонентов · изменено {Changes.Count}";
}

public sealed class SchematicAnnotationService
{
    private readonly SchematicHierarchyService _hierarchy = new();

    public AnnotationResult Annotate(SchematicDocument document)
    {
        _hierarchy.EnsureDefaults(document);
        var changes = new List<AnnotationChange>();
        var groups = _hierarchy.AllComponents(document)
            .Where(x => !string.Equals(x.Component.Part.SymbolKind, "Ground", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => Prefix(x.Component), StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x.Key, StringComparer.OrdinalIgnoreCase);
        foreach (var group in groups)
        {
            var number = 1;
            foreach (var item in group.OrderBy(x => SheetOrder(document, x.SheetId))
                         .ThenBy(x => x.Component.Y).ThenBy(x => x.Component.X)
                         .ThenBy(x => x.Component.Id, StringComparer.Ordinal))
            {
                var next = group.Key + number++;
                if (string.Equals(item.Component.Reference, next, StringComparison.OrdinalIgnoreCase)) continue;
                changes.Add(new(item.Component.Id, item.Component.Reference, next, item.SheetId));
                item.Component.Reference = next;
            }
        }
        var all = _hierarchy.AllComponents(document).Select(x => x.Component).ToList();
        var duplicates = all.GroupBy(x => x.Reference, StringComparer.OrdinalIgnoreCase)
            .Where(x => x.Count() > 1).Select(x => x.Key).OrderBy(x => x).ToList();
        return new(changes, all.Count, duplicates);
    }

    public IReadOnlyList<string> FindDuplicateReferences(SchematicDocument document) =>
        _hierarchy.AllComponents(document).Select(x => x.Component.Reference)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1)
            .Select(x => x.Key).OrderBy(x => x).ToList();

    private static string Prefix(SchematicComponent component)
    {
        if (!string.IsNullOrWhiteSpace(component.Part.Prefix)) return component.Part.Prefix.Trim().ToUpperInvariant();
        var prefix = new string(component.Reference.TakeWhile(char.IsLetter).ToArray());
        return string.IsNullOrWhiteSpace(prefix) ? "X" : prefix.ToUpperInvariant();
    }

    private static int SheetOrder(SchematicDocument document, string sheetId)
    {
        if (sheetId == document.Id) return 0;
        var index = document.Sheets.ToList().FindIndex(x => x.Id == sheetId);
        return index < 0 ? int.MaxValue : index + 1;
    }
}

public sealed record ConstraintPropagationResult(int Constraints, int ClassAssignments, int DifferentialPairs);

public sealed class PcbConstraintService
{
    public ConstraintPropagationResult Propagate(SchematicDocument schematic, PcbDocument pcb)
    {
        var rules = new PcbRuleService();
        rules.EnsureDefaults(pcb);
        var validNets = new SchematicHierarchyService().AnnotateNets(schematic).Values
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copied = 0;
        var assignments = 0;
        var pairs = 0;
        foreach (var source in schematic.NetConstraints.Where(x =>
                     !string.IsNullOrWhiteSpace(x.NetName) && validNets.Contains(x.NetName)))
        {
            var target = pcb.NetConstraints.FirstOrDefault(x =>
                string.Equals(x.NetName, source.NetName, StringComparison.OrdinalIgnoreCase));
            if (target is null)
            {
                target = new PcbNetConstraint { NetName = source.NetName };
                pcb.NetConstraints.Add(target);
            }
            target.IsCritical = source.IsCritical;
            target.MaxLengthMm = Math.Max(0, source.MaxLengthMm);
            target.TargetImpedanceOhm = Math.Max(0, source.TargetImpedanceOhm);
            target.DifferentialMateNet = source.DifferentialMateNet.Trim();
            target.LengthToleranceMm = Math.Max(.01, source.LengthToleranceMm);
            copied++;

            var className = pcb.NetClasses.Any(x =>
                string.Equals(x.Name, source.NetClassName, StringComparison.OrdinalIgnoreCase))
                ? source.NetClassName
                : "Default";
            rules.Assign(pcb, source.NetName, className);
            assignments++;

            if (string.IsNullOrWhiteSpace(source.DifferentialMateNet) ||
                !validNets.Contains(source.DifferentialMateNet)) continue;
            var pair = pcb.DifferentialPairs.FirstOrDefault(x =>
                SamePair(x.PositiveNet, x.NegativeNet, source.NetName, source.DifferentialMateNet));
            if (pair is null)
            {
                var rule = rules.RuleFor(pcb, source.NetName);
                pair = new PcbDifferentialPair
                {
                    Name = $"DP_{source.NetName}_{source.DifferentialMateNet}",
                    PositiveNet = source.NetName,
                    NegativeNet = source.DifferentialMateNet,
                    Width = rule.DifferentialWidth,
                    Gap = rule.DifferentialGap
                };
                pcb.DifferentialPairs.Add(pair);
            }
            pair.LengthTolerance = target.LengthToleranceMm;
            pairs++;
        }
        foreach (var stale in pcb.NetConstraints.Where(x => !validNets.Contains(x.NetName)).ToList())
            pcb.NetConstraints.Remove(stale);
        return new(copied, assignments, pairs);
    }

    public double RoutedLength(PcbDocument pcb, string netName) =>
        pcb.Tracks.Where(x => string.Equals(x.NetName, netName, StringComparison.OrdinalIgnoreCase))
            .Sum(x => PcbGeometry.Distance(x.StartX, x.StartY, x.EndX, x.EndY));

    private static bool SamePair(string a, string b, string c, string d) =>
        string.Equals(a, c, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(b, d, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(a, d, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(b, c, StringComparison.OrdinalIgnoreCase);
}
