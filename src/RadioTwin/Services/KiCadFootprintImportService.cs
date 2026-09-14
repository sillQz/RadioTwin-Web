using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class KiCadFootprintImportService
{
    private static readonly Regex Head = new("""\(footprint\s+(?:"(?<q>[^"]+)"|(?<u>[^\s\)]+))""", RegexOptions.Compiled);
    private static readonly Regex Pad = new("""\(pad\s+(?:"(?<nq>[^"]*)"|(?<nu>[^\s\)]+))\s+(?<type>[^\s\)]+)\s+(?<shape>[^\s\)]+)(?<body>.*?)\)(?=\s*\(pad|\s*\(fp_|\s*\(model|\s*\)\s*$)""", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex At = new(@"\(at\s+(?<x>[-+\d\.eE]+)\s+(?<y>[-+\d\.eE]+)", RegexOptions.Compiled);
    private static readonly Regex Size = new(@"\(size\s+(?<w>[-+\d\.eE]+)\s+(?<h>[-+\d\.eE]+)", RegexOptions.Compiled);
    private static readonly Regex Drill = new(@"\(drill(?:\s+oval)?\s+(?<d>[-+\d\.eE]+)", RegexOptions.Compiled);

    public async Task<PcbFootprintTemplate> ImportAsync(string path, CancellationToken cancellationToken = default)
    {
        var text = await File.ReadAllTextAsync(path, cancellationToken);
        var nameMatch = Head.Match(text);
        if (!nameMatch.Success) throw new InvalidDataException("Файл не содержит корневой узел KiCad footprint.");
        var result = new PcbFootprintTemplate
        {
            Name = nameMatch.Groups["q"].Success ? nameMatch.Groups["q"].Value : nameMatch.Groups["u"].Value,
            SourceFile = path
        };
        foreach (Match match in Pad.Matches(text))
        {
            var body = match.Groups["body"].Value;
            var at = At.Match(body); var size = Size.Match(body); var drill = Drill.Match(body);
            if (!size.Success) continue;
            result.Pads.Add(new PcbPad
            {
                Number = match.Groups["nq"].Success ? match.Groups["nq"].Value : match.Groups["nu"].Value,
                OffsetX = at.Success ? Number(at.Groups["x"].Value) : 0,
                OffsetY = at.Success ? Number(at.Groups["y"].Value) : 0,
                Width = Number(size.Groups["w"].Value),
                Height = Number(size.Groups["h"].Value),
                Drill = drill.Success ? Number(drill.Groups["d"].Value) : 0,
                Shape = MapShape(match.Groups["shape"].Value)
            });
        }
        if (result.Pads.Count == 0) throw new InvalidDataException("В footprint не найдены площадки с размером.");
        return result;
    }

    public static void Apply(PcbFootprintTemplate template, PcbFootprint footprint)
    {
        footprint.Name = template.Name;
        footprint.Pads = template.Pads.Select(p => new PcbPad { Number=p.Number,OffsetX=p.OffsetX,OffsetY=p.OffsetY,Width=p.Width,Height=p.Height,Drill=p.Drill,Shape=p.Shape,NetName=p.NetName }).ToList();
    }

    private static double Number(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
    private static string MapShape(string shape) => shape.ToLowerInvariant() switch { "circle" => "Circle", "rect" => "Rect", "oval" => "Oval", _ => "RoundRect" };
}
