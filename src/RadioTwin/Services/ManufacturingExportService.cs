using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record ManufacturingExportResult(string ArchivePath, int GerberFiles, int DrillTools, int DrillHits);

public sealed class ManufacturingExportService
{
    public async Task<ManufacturingExportResult> ExportZipAsync(string archivePath, string projectName, PcbDocument pcb, CancellationToken cancellationToken = default)
    {
        await using var stream = File.Create(archivePath);
        return (await ExportZipAsync(stream, projectName, pcb, cancellationToken)) with { ArchivePath = archivePath };
    }

    public async Task<ManufacturingExportResult> ExportZipAsync(Stream output, string projectName, PcbDocument pcb, CancellationToken cancellationToken = default)
    {
            if (pcb.FabricationFeatures.Any(x => !PcbFabricationService.IsValid(x, pcb)))
                throw new InvalidDataException("Проверьте отверстия и окна маски за границей платы в списке DRC.");
            using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
            async Task Write(string name, string content)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Fastest).Open(), new UTF8Encoding(false));
                await writer.WriteAsync(content.AsMemory(), cancellationToken);
            }
            var safe = Safe(projectName);
            var copper=pcb.Stackup.Where(x=>x.IsEnabled&&x.Kind=="Copper").OrderBy(x=>x.Order).Select(x=>x.Name).ToList();if(copper.Count==0)copper=["F.Cu","B.Cu"];
            var attributes=new List<Dictionary<string,string>>();
            for(var i=0;i<copper.Count;i++)
            {
                var layer=copper[i];var layerSafe=Safe(layer.Replace('.','_'));var path=$"{safe}-{layerSafe}.gbr";
                await Write(path, Gerber(pcb,layer,copper));
                attributes.Add(new(){{"Path",path},{"FileFunction",$"Copper,L{i+1},{(i==0?"Top":i==copper.Count-1?"Bot":"Inr")}"}});
            }
            await Write($"{safe}-Edge_Cuts.gbr", Edges(pcb));
            attributes.Add(new(){{"Path",$"{safe}-Edge_Cuts.gbr"},{"FileFunction","Profile,NP"}});
            foreach (var (layer, side) in new[] { ("F.Mask", "Top"), ("B.Mask", "Bot") })
            {
                var name = $"{safe}-{layer.Replace('.', '_')}.gbr";
                await Write(name, Mask(pcb, layer));
                attributes.Add(new() { ["Path"] = name, ["FileFunction"] = $"Soldermask,{side}" });
            }
            var holes = PcbFabricationService.Holes(pcb).ToList();
            var drillTools = 0;
            foreach (var plated in new[] { true, false })
            {
                var selected = holes.Where(h => h.Plated == plated).ToList();
                if (selected.Count == 0) continue;
                var name = $"{safe}-{(plated ? "PTH" : "NPTH")}.drl";
                var (drill, tools) = Excellon(selected);
                drillTools += tools;
                await Write(name, drill);
                attributes.Add(new() { ["Path"] = name,
                    ["FileFunction"] = plated ? $"Plated,1,{copper.Count},PTH" : $"NonPlated,1,{copper.Count},NPTH" });
            }
            var blindGroups = pcb.Vias.Where(v => (v.StartLayer, v.EndLayer) is not
                    (("F.Cu", "B.Cu") or ("B.Cu", "F.Cu")) && v.Drill > 0 && double.IsFinite(v.Drill))
                .GroupBy(v => (From: Math.Min(copper.IndexOf(v.StartLayer), copper.IndexOf(v.EndLayer)),
                               To: Math.Max(copper.IndexOf(v.StartLayer), copper.IndexOf(v.EndLayer))));
            var drillHits = holes.Count;
            foreach (var group in blindGroups)
            {
                if (group.Key.From < 0 || group.Key.From == group.Key.To)
                    throw new InvalidDataException("Проверьте диапазон сверления via в stackup.");
                var from = group.Key.From + 1; var to = group.Key.To + 1;
                var name = $"{safe}-PTH-L{from}-L{to}.drl";
                var (drill, tools) = Excellon(group.Select(v => new BoardHole(v.X, v.Y, v.Drill, true)));
                drillTools += tools;
                drillHits += group.Count();
                await Write(name, drill);
                attributes.Add(new() { ["Path"] = name, ["FileFunction"] = $"Plated,{from},{to},PTH" });
            }
            var job = JsonSerializer.Serialize(new { Header=new{GenerationSoftware=new{Vendor="RadioTwin",Application="RadioTwin",Version="0.22.0"},CreationDate=DateTime.UtcNow}, GeneralSpecs=new{ProjectId=new{Name=projectName},Size=new{X=pcb.Width,Y=pcb.Height},LayerCount=copper.Count,Stackup=pcb.Stackup}, FilesAttributes=attributes },new JsonSerializerOptions{WriteIndented=true});
            await Write($"{safe}.gbrjob", job);
            return new ManufacturingExportResult("", copper.Count + 3, drillTools, drillHits);
    }

    private static string Header(string title)=>$"G04 {title} generated by RadioTwin*\n%FSLAX46Y46*%\n%MOMM*%\n%LPD*%\nG01*\n";
    private static string Gerber(PcbDocument pcb,string layer,IReadOnlyList<string> copperLayers)
    {
        var sb=new StringBuilder(Header(layer));var aperture=10;
        sb.AppendLine($"%ADD{aperture}C,0.100000*%");sb.AppendLine($"D{aperture++}*");
        foreach(var zone in pcb.Zones.Where(z=>z.Layer==layer))
        {
            var points=PcbGeometry.ZonePoints(zone);if(points.Count<3)continue;
            sb.AppendLine($"G04 Copper zone {zone.NetName} clearance {F(zone.Clearance)} mm*");
            sb.AppendLine("G36*");
            sb.AppendLine($"X{C(points[0].X)}Y{C(points[0].Y)}D02*");
            foreach(var point in points.Skip(1))sb.AppendLine($"X{C(point.X)}Y{C(point.Y)}D01*");
            sb.AppendLine($"X{C(points[0].X)}Y{C(points[0].Y)}D01*");
            sb.AppendLine("G37*");
            sb.AppendLine("%LPC*%");
            foreach(var track in pcb.Tracks.Where(t=>t.Layer==layer&&!SameNet(t.NetName,zone.NetName)))
            {
                sb.AppendLine($"%ADD{aperture}C,{F(Math.Max(.05,track.Width+zone.Clearance*2))}*%");sb.AppendLine($"D{aperture++}*");
                sb.AppendLine($"X{C(track.StartX)}Y{C(track.StartY)}D02*");sb.AppendLine($"X{C(track.EndX)}Y{C(track.EndY)}D01*");
            }
            foreach(var pad in pcb.Footprints.Where(f=>!f.IsOrphaned&&(f.Side==layer||f.Pads.Any(p=>p.Drill>0))).SelectMany(f=>f.Pads.Where(p=>f.Side==layer||p.Drill>0).Select(p=>(f,p,pos:PcbDesignService.PadPosition(f,p)))).Where(x=>!SameNet(x.p.NetName,zone.NetName)))
            {
                sb.AppendLine($"%ADD{aperture}C,{F(Math.Max(pad.p.Width,pad.p.Height)+zone.Clearance*2)}*%");sb.AppendLine($"D{aperture++}*");sb.AppendLine($"X{C(pad.pos.X)}Y{C(pad.pos.Y)}D03*");
            }
            foreach(var via in pcb.Vias.Where(v=>ViaOnLayer(v,layer,copperLayers)&&!SameNet(v.NetName,zone.NetName)))
            {
                sb.AppendLine($"%ADD{aperture}C,{F(via.Diameter+zone.Clearance*2)}*%");sb.AppendLine($"D{aperture++}*");sb.AppendLine($"X{C(via.X)}Y{C(via.Y)}D03*");
            }
            foreach (var hole in pcb.FabricationFeatures.Where(f => f.Layer == "Drill" && PcbFabricationService.IsValid(f, pcb)))
            {
                var diameter = hole.Diameter + 2 * Math.Max(0, zone.Clearance);
                sb.AppendLine($"%ADD{aperture}C,{F(diameter)}*%");
                sb.AppendLine($"D{aperture++}*");
                sb.AppendLine($"X{C(hole.X)}Y{C(hole.Y)}D03*");
            }
            sb.AppendLine("%LPD*%");
        }
        foreach(var group in pcb.Tracks.Where(t=>t.Layer==layer).GroupBy(t=>Math.Max(.05,t.Width)).OrderBy(g=>g.Key))
        {
            sb.AppendLine($"%ADD{aperture}C,{F(group.Key)}*%");sb.AppendLine($"D{aperture++}*");
            foreach(var t in group){sb.AppendLine($"X{C(t.StartX)}Y{C(t.StartY)}D02*");sb.AppendLine($"X{C(t.EndX)}Y{C(t.EndY)}D01*");}
        }
        foreach (var f in pcb.Footprints.Where(f => !f.IsOrphaned))
        foreach (var p in f.Pads.Where(p => f.Side == layer || p.Drill > 0))
        {
            var (x, y) = PcbDesignService.PadPosition(f, p);
            if (p.Width <= 0 || p.Height <= 0 || !double.IsFinite(p.Width) || !double.IsFinite(p.Height)) continue;
            if (p.Drill > 0 || p.Shape.Equals("Circle", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine($"%ADD{aperture}C,{F(Math.Max(p.Width,p.Height))}*%");
                sb.AppendLine($"D{aperture++}*");
                sb.AppendLine($"X{C(x)}Y{C(y)}D03*");
            }
            else
            {
                sb.AppendLine("D10*");
                AppendRegion(sb, PcbFabricationService.Outline(new(x, y, p.Width, p.Height, f.Rotation, false)));
            }
        }
        foreach(var via in pcb.Vias.Where(v=>ViaOnLayer(v,layer,copperLayers)))
        {
            sb.AppendLine($"%ADD{aperture}C,{F(Math.Max(.1,via.Diameter))}*%");sb.AppendLine($"D{aperture++}*");sb.AppendLine($"X{C(via.X)}Y{C(via.Y)}D03*");
        }
        sb.AppendLine("M02*");return sb.ToString();
    }
    private static string Edges(PcbDocument pcb)=>Header("Board profile")+"%ADD10C,0.150000*%\nD10*\nX0000000000Y0000000000D02*\n"+$"X{C(pcb.Width)}Y0000000000D01*\nX{C(pcb.Width)}Y{C(pcb.Height)}D01*\nX0000000000Y{C(pcb.Height)}D01*\nX0000000000Y0000000000D01*\nM02*\n";
    private static string Mask(PcbDocument pcb, string side)
    {
        var result = new StringBuilder(Header(side));
        result.AppendLine("%ADD10C,0.010000*%\nD10*");
        foreach (var opening in PcbFabricationService.MaskOpenings(pcb, side))
            AppendRegion(result, PcbFabricationService.Outline(opening, 32));
        return result.AppendLine("M02*").ToString();
    }

    private static void AppendRegion(StringBuilder result, IReadOnlyList<PcbPoint> outline)
    {
        result.AppendLine("G36*");
        result.AppendLine($"X{C(outline[0].X)}Y{C(outline[0].Y)}D02*");
        foreach (var p in outline.Skip(1).Append(outline[0]))
            result.AppendLine($"X{C(p.X)}Y{C(p.Y)}D01*");
        result.AppendLine("G37*");
    }

    private static (string text,int tools) Excellon(IEnumerable<BoardHole> holes)
    {
        var groups=holes.GroupBy(h=>Math.Round(h.Diameter,3)).OrderBy(g=>g.Key).ToList();var sb=new StringBuilder("M48\n; DRILL file generated by RadioTwin\nMETRIC,TZ\n");for(var i=0;i<groups.Count;i++)sb.AppendLine($"T{i+1:00}C{F(groups[i].Key)}");sb.AppendLine("%\nG90\nG05");for(var i=0;i<groups.Count;i++){sb.AppendLine($"T{i+1:00}");foreach(var h in groups[i])sb.AppendLine($"X{F(h.X)}Y{F(h.Y)}");}sb.AppendLine("M30");return(sb.ToString(),groups.Count);
    }
    private static string C(double mm)=>Math.Round(mm*1_000_000).ToString("0000000000",CultureInfo.InvariantCulture);
    private static string F(double value)=>value.ToString("0.######",CultureInfo.InvariantCulture);
    private static bool SameNet(string a,string b)=>!string.IsNullOrWhiteSpace(a)&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private static bool ViaOnLayer(PcbVia via,string layer,IReadOnlyList<string> copper)
    {
        static int Find(IReadOnlyList<string> list,string value){for(var i=0;i<list.Count;i++)if(string.Equals(list[i],value,StringComparison.OrdinalIgnoreCase))return i;return-1;}
        var a=Find(copper,via.StartLayer);var b=Find(copper,via.EndLayer);var current=Find(copper,layer);if(a<0||b<0||current<0)return true;if(a>b)(a,b)=(b,a);return current>=a&&current<=b;
    }
    private static string Safe(string value)=>string.Concat(value.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c));
}
