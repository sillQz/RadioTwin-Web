using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record BoardHole(double X, double Y, double Diameter, bool Plated);
public sealed record MaskOpening(double X, double Y, double Width, double Height, double Angle, bool Round);

public static class PcbFabricationService
{
    public static bool IsValid(PcbFabricationFeature feature, PcbDocument pcb)
    {
        var r = feature.Diameter / 2;
        return feature.Layer is "Drill" or "F.Mask" or "B.Mask" &&
            double.IsFinite(r) && r >= .05 && feature.X >= r && feature.Y >= r &&
            feature.X <= pcb.Width - r && feature.Y <= pcb.Height - r;
    }

    public static IEnumerable<BoardHole> Holes(PcbDocument pcb)
    {
        foreach (var feature in pcb.FabricationFeatures.Where(x => x.Layer == "Drill" && IsValid(x, pcb)))
            yield return new(feature.X, feature.Y, feature.Diameter, false);
        foreach (var via in pcb.Vias.Where(x => x.Drill > 0 && double.IsFinite(x.Drill) &&
                     ((x.StartLayer, x.EndLayer) is ("F.Cu", "B.Cu") or ("B.Cu", "F.Cu"))))
            yield return new(via.X, via.Y, via.Drill, true);
        foreach (var footprint in pcb.Footprints.Where(x => !x.IsOrphaned))
        foreach (var pad in footprint.Pads.Where(x => double.IsFinite(x.Drill) && x.Drill > 0))
        {
            var (x, y) = PcbDesignService.PadPosition(footprint, pad);
            yield return new(x, y, pad.Drill, true);
        }
    }

    public static IEnumerable<MaskOpening> MaskOpenings(PcbDocument pcb, string side)
    {
        var expansion = double.IsFinite(pcb.MaskExpansionMm) ? Math.Clamp(pcb.MaskExpansionMm, 0, 1) : .05;
        foreach (var feature in pcb.FabricationFeatures.Where(x => x.Layer == side && IsValid(x, pcb)))
            yield return new(feature.X, feature.Y, feature.Diameter, feature.Diameter, 0, true);
        foreach (var hole in Holes(pcb).Where(x => !x.Plated))
            yield return new(hole.X, hole.Y, hole.Diameter + 2 * expansion, hole.Diameter + 2 * expansion, 0, true);
        var copper = side == "F.Mask" ? "F.Cu" : "B.Cu";
        foreach (var via in pcb.Vias.Where(v => (v.StartLayer == copper || v.EndLayer == copper) &&
                     v.Diameter > 0 && double.IsFinite(v.Diameter)))
            yield return new(via.X, via.Y, via.Diameter + 2 * expansion, via.Diameter + 2 * expansion, 0, true);
        foreach (var footprint in pcb.Footprints.Where(x => !x.IsOrphaned))
        foreach (var pad in footprint.Pads)
        {
            if (pad.Drill <= 0 && footprint.Side != copper) continue;
            if (pad.Width <= 0 || pad.Height <= 0 || !double.IsFinite(pad.Width) || !double.IsFinite(pad.Height)) continue;
            var (x, y) = PcbDesignService.PadPosition(footprint, pad);
            var round = pad.Drill > 0 || pad.Shape.Equals("Circle", StringComparison.OrdinalIgnoreCase);
            var width = (round ? Math.Max(pad.Width, pad.Height) : pad.Width) + 2 * expansion;
            yield return new(x, y, width, round ? width : pad.Height + 2 * expansion, footprint.Rotation, round);
        }
    }

    public static IReadOnlyList<PcbPoint> Outline(MaskOpening opening, int segments = 20)
    {
        var angle = opening.Angle * Math.PI / 180;
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        PcbPoint Map(double x, double y) => new(opening.X + x * cos - y * sin, opening.Y + x * sin + y * cos);
        var w = opening.Width / 2;
        var h = opening.Height / 2;
        if (!opening.Round) return [Map(-w, -h), Map(w, -h), Map(w, h), Map(-w, h)];
        return Enumerable.Range(0, segments).Select(i =>
        {
            var a = i * 2 * Math.PI / segments;
            return Map(w * Math.Cos(a), h * Math.Sin(a));
        }).ToArray();
    }
}
