using RadioTwin.Models;

namespace RadioTwin.Services;

public readonly record struct PcbPadAnchor(string FootprintId, string PadNumber)
{
    public bool IsEmpty => string.IsNullOrWhiteSpace(FootprintId) || string.IsNullOrWhiteSpace(PadNumber);
}

public sealed class PcbTrackAttachmentService
{
    public int BindNearbyLegacyEndpoints(PcbDocument pcb, double tolerance = .35)
    {
        var pads = pcb.Footprints.Where(x => !x.IsOrphaned)
            .SelectMany(f => f.Pads.Where(p => !string.IsNullOrWhiteSpace(p.NetName))
                .Select(p => (Footprint: f, Pad: p, Position: PcbDesignService.PadPosition(f, p))))
            .ToList();
        var bound = 0;
        foreach (var track in pcb.Tracks)
        {
            if (string.IsNullOrWhiteSpace(track.StartFootprintId))
            {
                var match = pads.Where(x => string.Equals(x.Pad.NetName, track.NetName, StringComparison.OrdinalIgnoreCase) &&
                                             (x.Footprint.Side == track.Layer || x.Pad.Drill > 0))
                    .Select(x => (Value: x, Distance: PcbGeometry.Distance(track.StartX, track.StartY, x.Position.X, x.Position.Y)))
                    .Where(x => x.Distance <= tolerance).OrderBy(x => x.Distance).FirstOrDefault();
                if (match.Value.Footprint is not null)
                {
                    AnchorStart(track, new(match.Value.Footprint.Id, match.Value.Pad.Number));
                    bound++;
                }
            }
            if (string.IsNullOrWhiteSpace(track.EndFootprintId))
            {
                var match = pads.Where(x => string.Equals(x.Pad.NetName, track.NetName, StringComparison.OrdinalIgnoreCase) &&
                                             (x.Footprint.Side == track.Layer || x.Pad.Drill > 0))
                    .Select(x => (Value: x, Distance: PcbGeometry.Distance(track.EndX, track.EndY, x.Position.X, x.Position.Y)))
                    .Where(x => x.Distance <= tolerance).OrderBy(x => x.Distance).FirstOrDefault();
                if (match.Value.Footprint is not null)
                {
                    AnchorEnd(track, new(match.Value.Footprint.Id, match.Value.Pad.Number));
                    bound++;
                }
            }
        }
        return bound;
    }

    public void AnchorStart(PcbTrack track, PcbPadAnchor anchor)
    {
        track.StartFootprintId = anchor.FootprintId;
        track.StartPadNumber = anchor.PadNumber;
    }

    public void AnchorEnd(PcbTrack track, PcbPadAnchor anchor)
    {
        track.EndFootprintId = anchor.FootprintId;
        track.EndPadNumber = anchor.PadNumber;
    }

    public int UpdateAnchoredEndpoints(PcbDocument pcb, PcbFootprint footprint)
    {
        var changed = 0;
        foreach (var track in pcb.Tracks)
        {
            if (track.StartFootprintId == footprint.Id && TryPosition(footprint, track.StartPadNumber, out var start))
            {
                track.StartX = start.X;
                track.StartY = start.Y;
                changed++;
            }
            if (track.EndFootprintId == footprint.Id && TryPosition(footprint, track.EndPadNumber, out var end))
            {
                track.EndX = end.X;
                track.EndY = end.Y;
                changed++;
            }
        }
        return changed;
    }

    public IReadOnlyList<PcbDrcIssue> Validate(PcbDocument pcb, double tolerance = .05)
    {
        var issues = new List<PcbDrcIssue>();
        foreach (var track in pcb.Tracks)
        {
            ValidateEndpoint(pcb, track, true, tolerance, issues);
            ValidateEndpoint(pcb, track, false, tolerance, issues);
        }
        return issues;
    }

    private static void ValidateEndpoint(PcbDocument pcb, PcbTrack track, bool start, double tolerance,
        ICollection<PcbDrcIssue> issues)
    {
        var footprintId = start ? track.StartFootprintId : track.EndFootprintId;
        var padNumber = start ? track.StartPadNumber : track.EndPadNumber;
        if (string.IsNullOrWhiteSpace(footprintId) && string.IsNullOrWhiteSpace(padNumber)) return;
        var side = start ? "начала" : "конца";
        var footprint = pcb.Footprints.FirstOrDefault(x => x.Id == footprintId);
        if (footprint is null)
        {
            issues.Add(new("ERROR", "PCB030", $"Якорь {side} дорожки {track.NetName} ссылается на удалённый footprint.", track.Id));
            return;
        }
        var pad = footprint.Pads.FirstOrDefault(x => x.Number == padNumber);
        if (pad is null)
        {
            issues.Add(new("ERROR", "PCB031", $"Якорь {side} дорожки {track.NetName}: площадка {footprint.Reference}.{padNumber} не найдена.", track.Id));
            return;
        }
        if (!string.Equals(track.NetName, pad.NetName, StringComparison.OrdinalIgnoreCase) ||
            (pad.Drill <= 0 && !string.Equals(track.Layer, footprint.Side, StringComparison.OrdinalIgnoreCase)))
            issues.Add(new("ERROR", "PCB034",
                $"Якорь {side} дорожки {track.NetName}: цепь или слой несовместимы с площадкой {footprint.Reference}.{padNumber}.", track.Id));
        var position = PcbDesignService.PadPosition(footprint, pad);
        var x = start ? track.StartX : track.EndX;
        var y = start ? track.StartY : track.EndY;
        if (PcbGeometry.Distance(x, y, position.X, position.Y) > tolerance)
            issues.Add(new("ERROR", "PCB032", $"Дорожка {track.NetName} оторвана от площадки {footprint.Reference}.{padNumber}.", track.Id));
    }

    private static bool TryPosition(PcbFootprint footprint, string padNumber, out (double X, double Y) position)
    {
        var pad = footprint.Pads.FirstOrDefault(x => x.Number == padNumber);
        if (pad is null) { position = default; return false; }
        position = PcbDesignService.PadPosition(footprint, pad);
        return true;
    }
}
