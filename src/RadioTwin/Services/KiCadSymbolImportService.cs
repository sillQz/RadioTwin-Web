using System.Globalization;
using System.IO;
using System.Text;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record KiCadImportResult(IReadOnlyList<ElectronicPartDefinition> Parts, IReadOnlyList<string> Warnings, string Version);

public sealed class KiCadSymbolImportService
{
    public async Task<KiCadImportResult> ImportAsync(string path, CancellationToken cancellationToken = default)
    {
        var text=await File.ReadAllTextAsync(path,Encoding.UTF8,cancellationToken);var tokens=Tokenize(text).ToList();var position=0;var root=Parse(tokens,ref position);
        if(root.Head!="kicad_symbol_lib")throw new InvalidDataException("Файл не является библиотекой KiCad .kicad_sym.");
        var version=root.Child("version")?.Value(1)??"unknown";var parts=new List<ElectronicPartDefinition>();var warnings=new List<string>();
        foreach(var symbol in root.Children.Where(n=>n.Head=="symbol"))
        {
            var name=symbol.Value(1);if(string.IsNullOrWhiteSpace(name))continue;
            var properties=symbol.Children.Where(n=>n.Head=="property"&&n.Children.Count>=3).GroupBy(n=>n.Value(1),StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First().Value(2),StringComparer.OrdinalIgnoreCase);
            string Property(string key)=>properties.TryGetValue(key,out var value)?value:"";
            var pins=symbol.Descendants("pin").Select(ParsePin).Where(p=>p is not null).Cast<PartPin>().GroupBy(p=>p.Number).Select(g=>g.First()).ToList();
            if(pins.Count==0){warnings.Add($"{name}: нет выводов или символ наследуется через extends; добавлен как универсальный.");pins=[new(){Number="1",Name="1",Side=PinSide.Left},new(){Number="2",Name="2",Side=PinSide.Right}];}
            var reference=Property("Reference");var value=Property("Value");var footprint=Property("Footprint");var datasheet=Property("Datasheet");var description=Property("ki_description");
            var inferred=Infer(name,reference,description);
            parts.Add(new ElectronicPartDefinition{Id="kicad_"+Guid.NewGuid().ToString("N"),Name=name,Category=inferred.Category,Prefix=string.IsNullOrWhiteSpace(reference)?inferred.Prefix:reference.Trim('~','?'),SymbolKind=inferred.Kind,Symbol=inferred.Symbol,Color=inferred.Color,Description=description,DefaultValue=string.IsNullOrWhiteSpace(value)?name:value,Footprint=footprint,DatasheetUrl=datasheet,SpiceModel=inferred.Spice,Source="KiCad "+Path.GetFileName(path),Pins=pins,Properties=properties.Where(p=>p.Key is not ("Reference" or "Value" or "Footprint" or "Datasheet")).Select(p=>new PartProperty{Name=p.Key,Value=p.Value}).ToList()});
        }
        return new KiCadImportResult(parts,warnings,version);
    }

    private static PartPin? ParsePin(SNode node)
    {
        if(node.Children.Count<3)return null;var type=MapElectrical(node.Value(1));var at=node.Child("at");var angle=at is null?0:ParseDouble(at.Value(3));var name=node.Child("name")?.Value(1)??"";var number=node.Child("number")?.Value(1)??"";
        if(string.IsNullOrWhiteSpace(number))return null;var side=angle switch{>=315 or <45=>PinSide.Left,>=45 and <135=>PinSide.Bottom,>=135 and <225=>PinSide.Right,_=>PinSide.Top};
        return new PartPin{Number=number,Name=name,ElectricalType=type,Side=side};
    }
    private static PinElectricalType MapElectrical(string value)=>value switch{"input"=>PinElectricalType.Input,"output"=>PinElectricalType.Output,"bidirectional" or "tri_state"=>PinElectricalType.Bidirectional,"power_in"=>PinElectricalType.PowerInput,"power_out"=>PinElectricalType.PowerOutput,"open_collector" or "open_emitter"=>PinElectricalType.OpenCollector,"no_connect" or "free"=>PinElectricalType.NoConnect,_=>PinElectricalType.Passive};
    private static double ParseDouble(string value)=>double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var number)?((number%360)+360)%360:0;
    private static (string Category,string Prefix,string Kind,string Symbol,string Color,string Spice) Infer(string name,string reference,string description)
    {
        var text=(name+" "+description).ToLowerInvariant();var prefix=reference.Trim('~','?');
        if(prefix.StartsWith("R")||text.Contains("resistor"))return("Пассивные","R","Resistor","R","#F0B35A","R");
        if(prefix.StartsWith("C")||text.Contains("capacitor"))return("Пассивные","C","Capacitor","C","#5FB9D4","C");
        if(prefix.StartsWith("L")||text.Contains("inductor"))return("Пассивные","L","Inductor","L","#9B7BFF","L");
        if(prefix.StartsWith("D")||text.Contains("diode"))return("Полупроводники","D","Diode","▶|","#EF7B63","D");
        if(prefix.StartsWith("Q")||text.Contains("transistor"))return("Полупроводники","Q",text.Contains("mosfet")?"Nmos":"Npn",text.Contains("mosfet")?"NMOS":"NPN","#E077D1",text.Contains("mosfet")?"M":"Q");
        if(text.Contains("connector")||prefix.StartsWith("J"))return("Разъёмы","J","Connector","J","#8292AA","X");
        return("KiCad",string.IsNullOrWhiteSpace(prefix)?"U":prefix,"Generic","▭","#768CFF","X");
    }
    private static IEnumerable<string> Tokenize(string text)
    {
        for(var i=0;i<text.Length;){var c=text[i];if(char.IsWhiteSpace(c)){i++;continue;}if(c==';'){while(i<text.Length&&text[i]!='\n')i++;continue;}if(c is '(' or ')'){yield return c.ToString();i++;continue;}if(c=='"'){i++;var sb=new StringBuilder();while(i<text.Length){c=text[i++];if(c=='"')break;if(c=='\\'&&i<text.Length){var escaped=text[i++];sb.Append(escaped switch{'n'=>'\n','r'=>'\r','t'=>'\t',_=>escaped});}else sb.Append(c);}yield return sb.ToString();continue;}var start=i;while(i<text.Length&&!char.IsWhiteSpace(text[i])&&text[i] is not '(' and not ')')i++;yield return text[start..i];}
    }
    private static SNode Parse(IReadOnlyList<string> tokens,ref int position)
    {
        if(position>=tokens.Count)throw new InvalidDataException("Неожиданный конец S-expression.");var token=tokens[position++];if(token!="(")return new SNode(token,[]);var children=new List<SNode>();while(position<tokens.Count&&tokens[position]!=")")children.Add(Parse(tokens,ref position));if(position>=tokens.Count)throw new InvalidDataException("Незакрытая скобка S-expression.");position++;return new SNode(null,children);
    }
    private sealed record SNode(string? Atom,List<SNode> Children)
    {
        public string Head=>Children.FirstOrDefault()?.Atom??"";public string Value(int index)=>index>=0&&index<Children.Count?Children[index].Atom??"":"";public SNode? Child(string head)=>Children.FirstOrDefault(n=>n.Head==head);
        public IEnumerable<SNode> Descendants(string head){foreach(var child in Children){if(child.Head==head)yield return child;foreach(var nested in child.Descendants(head))yield return nested;}}
    }
}
