using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record SchematicCrossProbeTarget(string SheetId, SchematicComponent Component, string NetName);
public sealed record PcbCrossProbeTarget(PcbFootprint Footprint, string NetName);

public sealed class DesignCrossProbeService
{
    private readonly SchematicHierarchyService _hierarchy = new();

    public SchematicCrossProbeTarget? FindOnSchematic(SchematicDocument schematic,
        string schematicComponentId, string? preferredNet = null)
    {
        var match = _hierarchy.AllComponents(schematic)
            .FirstOrDefault(x => x.Component.Id == schematicComponentId);
        if (match.Component is null) return null;
        var net = preferredNet;
        if (string.IsNullOrWhiteSpace(net))
            net = _hierarchy.AnnotateNets(schematic)
                .FirstOrDefault(x => x.Key.StartsWith(schematicComponentId + ":", StringComparison.Ordinal)).Value;
        return new(match.SheetId, match.Component, net ?? "");
    }

    public PcbCrossProbeTarget? FindOnPcb(PcbDocument pcb, string schematicComponentId,
        string? preferredNet = null)
    {
        var footprint = pcb.Footprints.FirstOrDefault(x =>
            x.SchematicComponentId == schematicComponentId);
        if (footprint is null) return null;
        var net = string.IsNullOrWhiteSpace(preferredNet)
            ? footprint.Pads.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.NetName))?.NetName ?? ""
            : preferredNet;
        return new(footprint, net);
    }
}
