using System.Text;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class SpiceNetlistService
{
    public string Generate(SchematicDocument document, string projectName, SpiceAnalysisOptions? analysis = null)
    {
        var union = new DisjointSet();
        foreach (var component in document.Components)
            foreach (var pin in component.Part.Pins) union.Add(Key(component.Id, pin.Number));
        foreach (var wire in document.Wires) union.Union(Key(wire.FromComponentId, wire.FromPinNumber), Key(wire.ToComponentId, wire.ToPinNumber));

        var groundRoots = document.Components.Where(c => c.Part.SymbolKind == "Ground")
            .SelectMany(c => c.Part.Pins.Select(p => union.Find(Key(c.Id, p.Number)))).ToHashSet();
        var preferredNames = new Dictionary<string, List<(int Priority, string Name)>>();
        void Prefer(string componentId, string pin, int priority, string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            var root = union.Find(Key(componentId, pin));
            if (!preferredNames.TryGetValue(root, out var values)) preferredNames[root] = values = [];
            values.Add((priority, SpiceNodeName(name)));
        }
        foreach (var wire in document.Wires)
        {
            Prefer(wire.FromComponentId, wire.FromPinNumber, 80, wire.Label);
            Prefer(wire.ToComponentId, wire.ToPinNumber, 80, wire.Label);
        }
        foreach (var port in document.Ports)
            Prefer(port.ComponentId, port.PinNumber, 90,
                string.IsNullOrWhiteSpace(port.GlobalNetName) ? port.Name : port.GlobalNetName);
        foreach (var label in document.NetLabels)
            Prefer(label.ComponentId, label.PinNumber, label.Scope switch
            {
                NetLabelScope.Global => 97,
                NetLabelScope.Hierarchical => 94,
                _ => 85
            }, label.Name);
        foreach (var entry in document.BusEntries)
            Prefer(entry.ComponentId, entry.PinNumber, 92, entry.MemberName);

        var rootNames = new Dictionary<string,string>(); var next = 1;
        string Node(string componentId, string pin)
        {
            var root = union.Find(Key(componentId, pin));
            if (groundRoots.Contains(root)) return "0";
            if (!rootNames.TryGetValue(root, out var name))
                rootNames[root] = name = preferredNames.TryGetValue(root, out var names)
                    ? names.OrderByDescending(x => x.Priority).ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                        .First().Name
                    : "N" + next++;
            return name;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"* RadioTwin SPICE netlist: {projectName}");
        sb.AppendLine($"* Generated {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine(".option filetype=ascii");
        var usedReferences = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var component in document.Components.Where(c => c.Part.SymbolKind != "Ground").OrderBy(c => c.Reference))
        {
            var pins = OrderPins(component).Select(p => Node(component.Id, p.Number)).ToList();
            if (component.Part.SymbolKind == "Nmos" && pins.Count == 3)
                pins.Add(pins[^1]); // SPICE MOS order is D G S B; discrete NMOS body is tied to source.
            var model = ComponentModel(component);
            if (string.IsNullOrWhiteSpace(model)) model = "1";
            var reference = UniqueReference(NormalizeReference(component), usedReferences);

            if (component.Part.SymbolKind == "Connector")
            {
                sb.AppendLine($"* {reference} skipped: connector pins are external circuit boundaries");
                continue;
            }
            if (reference.StartsWith('X') && component.Part.SymbolKind != "OpAmp" && !HasSubcircuit(document, model))
            {
                sb.AppendLine($"* {reference} skipped: no .SUBCKT definition for {Sanitize(model)}");
                continue;
            }

            if (component.Part.SymbolKind is "Diode" or "Led" or "Npn" or "Pnp" or "Nmos" or "OpAmp")
                model = Sanitize(model);
            sb.Append(reference).Append(' ').Append(string.Join(' ', pins)).Append(' ').AppendLine(model);
            if (!string.IsNullOrWhiteSpace(component.Part.SpiceModel) && component.Part.SpiceModel.Contains(' '))
                sb.AppendLine($"* model hint: {component.Part.SpiceModel}");
        }
        AppendModels(sb, document);
        sb.AppendLine((analysis ?? SpiceAnalysisOptions.OperatingPoint()).Directive);
        sb.AppendLine(".save all");
        sb.AppendLine(".end");
        return sb.ToString();
    }

    private static void AppendModels(StringBuilder sb, SchematicDocument document)
    {
        var externalModels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in document.ManufacturerModels.Where(entry => !string.IsNullOrWhiteSpace(entry.SpiceText)))
        {
            if (!string.IsNullOrWhiteSpace(entry.SpiceModelName)) externalModels.Add(entry.SpiceModelName);
            sb.AppendLine($"* manufacturer model: {entry.Name}");
            foreach (var line in entry.SpiceText.Replace("\r\n", "\n").Split('\n'))
                if (!line.Trim().Equals(".end", StringComparison.OrdinalIgnoreCase)) sb.AppendLine(line);
        }

        var models = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var component in document.Components)
        {
            var model = ComponentModel(component);
            if (string.IsNullOrWhiteSpace(model) || externalModels.Contains(model) || !models.Add(model)) continue;
            switch (component.Part.SymbolKind)
            {
                case "Diode": case "Led": sb.AppendLine($".model {Sanitize(model)} D(Is=2.5n N=1.75 Rs=0.6 Cjo=2p)"); break;
                case "Npn": sb.AppendLine($".model {Sanitize(model)} NPN(Is=1e-14 Bf=200 Vaf=100 Cje=8p Cjc=4p Tf=0.3n)"); break;
                case "Pnp": sb.AppendLine($".model {Sanitize(model)} PNP(Is=1e-14 Bf=150 Vaf=80 Cje=10p Cjc=5p)"); break;
                case "Nmos": sb.AppendLine($".model {Sanitize(model)} NMOS(Level=1 Vto=2.1 Kp=0.12 Lambda=0.02 Rd=0.2 Rs=0.2)"); break;
                case "OpAmp":
                    sb.AppendLine($".subckt {Sanitize(model)} out neg pos vss vdd");
                    sb.AppendLine("EGAIN nint 0 pos neg 100k"); sb.AppendLine("RDOM nint out 1k"); sb.AppendLine("CDOM out 0 15p"); sb.AppendLine(".ends"); break;
            }
        }
    }

    private static string Sanitize(string value) => new(value.Where(ch => char.IsLetterOrDigit(ch) || ch is '_' or '.').ToArray());
    private static string SpiceNodeName(string value)
    {
        var result = new string(value.Trim().Select(x => char.IsLetterOrDigit(x) || x is '_' or '.'
            ? x
            : '_').ToArray());
        if (string.IsNullOrWhiteSpace(result)) return "N_UNNAMED";
        return char.IsDigit(result[0]) ? "N_" + result : result;
    }

    private static string ComponentModel(SchematicComponent component)
    {
        var declared = component.Part.SpiceModel?.Trim() ?? "";
        if (declared.Length > 1 && !declared.Any(char.IsWhiteSpace)) return declared;
        if (!string.IsNullOrWhiteSpace(component.Value)) return component.Value.Trim();
        if (!string.IsNullOrWhiteSpace(component.Part.DefaultValue)) return component.Part.DefaultValue.Trim();
        return declared;
    }

    private static bool HasSubcircuit(SchematicDocument document, string model) =>
        document.ManufacturerModels.Any(entry =>
            entry.SpiceModelName.Equals(model, StringComparison.OrdinalIgnoreCase) &&
            entry.SpiceText.Contains(".subckt", StringComparison.OrdinalIgnoreCase));

    private static IEnumerable<PartPin> OrderPins(SchematicComponent c)
    {
        var preferred = c.Part.SymbolKind switch
        {
            "Npn" or "Pnp" => new[] { "3", "1", "2" },
            "Nmos" => new[] { "3", "1", "2" },
            _ => c.Part.Pins.Select(p => p.Number).ToArray()
        };
        return preferred.Select(number => c.Part.Pins.FirstOrDefault(p => p.Number == number)).Where(p => p is not null)!;
    }

    private static string NormalizeReference(SchematicComponent component)
    {
        var spicePrefix = component.Part.SymbolKind switch
        {
            "Resistor" or "RfPort" => "R",
            "Capacitor" or "CapacitorPolar" => "C",
            "Inductor" => "L",
            "Diode" or "Led" => "D",
            "Npn" or "Pnp" => "Q",
            "Nmos" => "M",
            "VoltageSource" => "V",
            "CurrentSource" => "I",
            "OpAmp" => "X",
            "TransmissionLine" => "T",
            _ => FirstAllowedPrefix(component.Part.Prefix)
        };
        var suffix = new string(component.Reference.SkipWhile(char.IsLetter).ToArray());
        if (component.Part.SymbolKind == "RfPort") return "RPORT" + (string.IsNullOrWhiteSpace(suffix) ? Sanitize(component.Reference) : suffix);
        return spicePrefix + (string.IsNullOrWhiteSpace(suffix) ? Sanitize(component.Reference) : suffix);
    }

    private static string FirstAllowedPrefix(string? prefix)
    {
        var value = string.IsNullOrWhiteSpace(prefix) ? "X" : prefix[..1].ToUpperInvariant();
        return value is "R" or "C" or "L" or "D" or "Q" or "M" or "V" or "I" or "X" or "T" ? value : "X";
    }

    private static string UniqueReference(string requested, HashSet<string> used)
    {
        if (used.Add(requested)) return requested;
        for (var index = 2; ; index++)
        {
            var candidate = requested + "_" + index;
            if (used.Add(candidate)) return candidate;
        }
    }
    private static string Key(string component, string pin) => component + ":" + pin;

    private sealed class DisjointSet
    {
        private readonly Dictionary<string,string> _parent = [];
        public void Add(string x) { if (!_parent.ContainsKey(x)) _parent[x] = x; }
        public string Find(string x) { Add(x); if (_parent[x] != x) _parent[x] = Find(_parent[x]); return _parent[x]; }
        public void Union(string a, string b) { var ra=Find(a); var rb=Find(b); if(ra!=rb)_parent[rb]=ra; }
    }
}

public enum SpiceAnalysisKind { OperatingPoint, Transient, AcSweep, DcSweep }

public sealed record SpiceAnalysisOptions(SpiceAnalysisKind Kind, string Directive, string Description)
{
    public static SpiceAnalysisOptions OperatingPoint() => new(SpiceAnalysisKind.OperatingPoint, ".op", "Рабочая точка DC");
    public static SpiceAnalysisOptions Transient(string step = "10u", string stop = "10m") => new(SpiceAnalysisKind.Transient, $".tran {step} {stop}", $"Переходный процесс {step}…{stop}");
    public static SpiceAnalysisOptions Ac(string points = "50", string start = "10", string stop = "100Meg") => new(SpiceAnalysisKind.AcSweep, $".ac dec {points} {start} {stop}", $"AC sweep {start}…{stop}");
    public static SpiceAnalysisOptions Dc(string source = "V1", string start = "0", string stop = "12", string step = ".1") => new(SpiceAnalysisKind.DcSweep, $".dc {source} {start} {stop} {step}", $"DC sweep {source}");
}
