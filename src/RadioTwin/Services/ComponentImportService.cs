using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class ComponentImportService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };

    public async Task<List<ElectronicPartDefinition>> ImportAsync(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        return extension switch
        {
            ".json" => await ImportJsonAsync(path),
            ".csv" => await ImportCsvAsync(path),
            _ => throw new InvalidDataException("Поддерживаются файлы JSON и CSV.")
        };
    }

    public async Task ExportTemplateAsync(string path)
    {
        var sample = new[]
        {
            new ElectronicPartDefinition
            {
                Id = "vendor_2n3904", Name = "2N3904", Category = "Транзисторы", Prefix = "Q", SymbolKind = "Npn", Symbol = "NPN",
                Manufacturer = "onsemi", ManufacturerPartNumber = "2N3904", Footprint = "TO-92", DefaultValue = "2N3904", SpiceModel = "Q2N3904",
                DatasheetUrl = "https://example.com/2n3904.pdf", Source = "Пример",
                Pins = [new(){Number="1",Name="E",Side=PinSide.Bottom},new(){Number="2",Name="B",Side=PinSide.Left,ElectricalType=PinElectricalType.Input},new(){Number="3",Name="C",Side=PinSide.Top}]
            }
        };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(sample, JsonOptions), Encoding.UTF8);
    }

    private static async Task<List<ElectronicPartDefinition>> ImportJsonAsync(string path)
    {
        var json = await File.ReadAllTextAsync(path, Encoding.UTF8);
        List<ElectronicPartDefinition>? parts = null;
        try { parts = JsonSerializer.Deserialize<List<ElectronicPartDefinition>>(json, JsonOptions); }
        catch (JsonException) { /* Допускается обёртка { "parts": [...] }. */ }
        if (parts is null)
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("parts", out var element)) parts = element.Deserialize<List<ElectronicPartDefinition>>(JsonOptions);
        }
        if (parts is null || parts.Count == 0) throw new InvalidDataException("Файл не содержит компонентов.");
        foreach (var part in parts) Normalize(part, Path.GetFileName(path));
        return parts;
    }

    private static async Task<List<ElectronicPartDefinition>> ImportCsvAsync(string path)
    {
        var lines = await File.ReadAllLinesAsync(path, Encoding.UTF8);
        if (lines.Length < 2) throw new InvalidDataException("CSV должен содержать заголовок и хотя бы одну строку.");
        var headers = ParseCsvLine(lines[0]).Select(h => h.Trim().ToLowerInvariant()).ToArray();
        string Get(string[] values, string name) { var index = Array.IndexOf(headers, name.ToLowerInvariant()); return index >= 0 && index < values.Length ? values[index].Trim() : ""; }
        var result = new List<ElectronicPartDefinition>();
        foreach (var line in lines.Skip(1).Where(l => !string.IsNullOrWhiteSpace(l)))
        {
            var values = ParseCsvLine(line);
            var pins = ParsePins(Get(values, "pins"));
            var part = new ElectronicPartDefinition
            {
                Id = Get(values,"id"), Name=Get(values,"name"), Category=Get(values,"category"), Prefix=Get(values,"prefix"),
                SymbolKind=Get(values,"symbolkind"), Symbol=Get(values,"symbol"), Description=Get(values,"description"),
                Manufacturer=Get(values,"manufacturer"), ManufacturerPartNumber=Get(values,"mpn"), Footprint=Get(values,"footprint"),
                DefaultValue=Get(values,"value"), SpiceModel=Get(values,"spicemodel"), DatasheetUrl=Get(values,"datasheet"), Pins=pins
            };
            Normalize(part, Path.GetFileName(path)); result.Add(part);
        }
        if (result.Count == 0) throw new InvalidDataException("В CSV не найдено компонентов.");
        return result;
    }

    private static List<PartPin> ParsePins(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [new(){Number="1",Name="1",Side=PinSide.Left},new(){Number="2",Name="2",Side=PinSide.Right}];
        var result = new List<PartPin>();
        foreach (var item in text.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = item.Split(':');
            Enum.TryParse<PinElectricalType>(fields.ElementAtOrDefault(2), true, out var type);
            Enum.TryParse<PinSide>(fields.ElementAtOrDefault(3), true, out var side);
            result.Add(new PartPin { Number=fields.ElementAtOrDefault(0)??"1", Name=fields.ElementAtOrDefault(1)??"", ElectricalType=type, Side=fields.Length>3?side:(result.Count%2==0?PinSide.Left:PinSide.Right) });
        }
        return result;
    }

    private static string[] ParseCsvLine(string line)
    {
        var values = new List<string>(); var current = new StringBuilder(); var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"' && quoted && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
            else if (c == '"') quoted = !quoted;
            else if (c == ',' && !quoted) { values.Add(current.ToString()); current.Clear(); }
            else current.Append(c);
        }
        values.Add(current.ToString()); return values.ToArray();
    }

    private static void Normalize(ElectronicPartDefinition part, string source)
    {
        if (string.IsNullOrWhiteSpace(part.Id)) part.Id = "import_" + Guid.NewGuid().ToString("N");
        if (string.IsNullOrWhiteSpace(part.Name)) part.Name = part.ManufacturerPartNumber;
        if (string.IsNullOrWhiteSpace(part.Name)) part.Name = "Импортированный компонент";
        if (string.IsNullOrWhiteSpace(part.Category)) part.Category = "Импортированные";
        if (string.IsNullOrWhiteSpace(part.Prefix)) part.Prefix = "X";
        if (string.IsNullOrWhiteSpace(part.SymbolKind)) part.SymbolKind = "Generic";
        if (string.IsNullOrWhiteSpace(part.Symbol)) part.Symbol = "▭";
        if (string.IsNullOrWhiteSpace(part.Color)) part.Color = "#42D9B7";
        if (part.Pins.Count == 0) part.Pins = [new(){Number="1",Name="1",Side=PinSide.Left},new(){Number="2",Name="2",Side=PinSide.Right}];
        part.Source = source;
    }
}
