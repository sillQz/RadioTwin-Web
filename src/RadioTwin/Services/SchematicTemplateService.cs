using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record SchematicTemplateInfo(string Id, string Name, string Category, string Description, string Accent);

public sealed class SchematicTemplateService
{
    public IReadOnlyList<SchematicTemplateInfo> Templates { get; } =
    [
        new("divider", "Делитель напряжения", "Базовые", "Источник 12 В и резистивный делитель 10k/10k.", "#42D9B7"),
        new("rc", "RC-фильтр НЧ", "Фильтры", "Однополюсный фильтр 1k/100n с нагрузкой.", "#5FB9D4"),
        new("rlc", "RLC-контур", "ВЧ / СВЧ", "Последовательный резонансный контур с ВЧ-портами.", "#9B7BFF"),
        new("npn", "Усилитель ОЭ", "Аналоговые", "Транзисторный каскад с входной и выходной развязкой.", "#E077D1"),
        new("mosfet", "MOSFET-ключ", "Силовые", "N-канальный ключ с затворным резистором и нагрузкой.", "#F0B35A"),
        new("led", "Индикатор LED", "Базовые", "Светодиод с токоограничивающим резистором.", "#FF6577"),
        new("opamp", "Неинвертирующий ОУ", "Аналоговые", "Усилитель на ОУ с коэффициентом около 11.", "#768CFF"),
        new("rfpi", "П-согласование 50 Ом", "ВЧ / СВЧ", "Начальная П-цепь между двумя ВЧ-портами.", "#2F91FF")
    ];

    public void Apply(string id, SchematicDocument document)
    {
        document.Components.Clear();
        document.Wires.Clear();
        var parts = SchematicLibrary.BuiltIn.Concat(document.ImportedParts).GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        SchematicComponent Add(string partId, string reference, string value, double x, double y)
        {
            var part = parts[partId];
            var component = new SchematicComponent { Part = part, Reference = reference, Value = value, X = x, Y = y };
            document.Components.Add(component);
            return component;
        }
        void Wire(SchematicComponent a, string ap, SchematicComponent b, string bp) => document.Wires.Add(new SchematicWire { FromComponentId=a.Id, FromPinNumber=ap, ToComponentId=b.Id, ToPinNumber=bp });

        var v = Add("vsource", "V1", id is "rc" or "rlc" ? "AC 1" : "12", 80, 130);
        var g = Add("ground", "GND1", "0", 80, 360);
        Wire(v, "-", g, "1");
        switch (id)
        {
            case "divider":
            { var r1=Add("resistor","R1","10k",300,100); var r2=Add("resistor","R2","10k",300,280); Wire(v,"+",r1,"1"); Wire(r1,"2",r2,"1"); Wire(r2,"2",g,"1"); break; }
            case "rc":
            { var r=Add("resistor","R1","1k",300,130); var c=Add("capacitor","C1","100n",540,240); var load=Add("resistor","R2","10k",760,240); Wire(v,"+",r,"1"); Wire(r,"2",c,"1"); Wire(r,"2",load,"1"); Wire(c,"2",g,"1"); Wire(load,"2",g,"1"); break; }
            case "rlc":
            { var p1=Add("rfport","P1","50",40,130); var r=Add("resistor","R1","50",260,130); var l=Add("inductor","L1","1u",470,130); var c=Add("capacitor","C1","100p",680,130); var p2=Add("rfport","P2","50",900,130); Wire(v,"+",p1,"1"); Wire(p1,"1",r,"1"); Wire(r,"2",l,"1"); Wire(l,"2",c,"1"); Wire(c,"2",p2,"1"); Wire(p1,"2",g,"1"); Wire(p2,"2",g,"1"); break; }
            case "npn":
            { var r1=Add("resistor","R1","100k",280,80); var r2=Add("resistor","R2","22k",280,280); var q=Add("npn","Q1","BC847",510,170); var rc=Add("resistor","R3","2.2k",510,40); var cin=Add("capacitor","C1","100n",60,210); var cout=Add("capacitor","C2","1u",720,170); var load=Add("resistor","R4","10k",920,250); Wire(v,"+",r1,"1"); Wire(r1,"2",q,"1"); Wire(q,"1",r2,"1"); Wire(r2,"2",g,"1"); Wire(v,"+",rc,"1"); Wire(rc,"2",q,"3"); Wire(q,"2",g,"1"); Wire(cin,"2",q,"1"); Wire(q,"3",cout,"1"); Wire(cout,"2",load,"1"); Wire(load,"2",g,"1"); break; }
            case "mosfet":
            { var gate=Add("vsource","V2","5",80,260); var rg=Add("resistor","R1","100",280,240); var m=Add("nmos","Q1","2N7002",520,180); var load=Add("resistor","R2","1k",520,40); Wire(gate,"-",g,"1"); Wire(gate,"+",rg,"1"); Wire(v,"+",load,"1"); Wire(load,"2",m,"3"); Wire(rg,"2",m,"1"); Wire(m,"2",g,"1"); break; }
            case "led":
            { var r=Add("resistor","R1","470",310,130); var d=Add("led","D1","LED",540,130); Wire(v,"+",r,"1"); Wire(r,"2",d,"1"); Wire(d,"2",g,"1"); break; }
            case "opamp":
            { var vin=Add("vsource","V2","1",120,230); var op=Add("opamp","U1","LM358",520,140); var r1=Add("resistor","R1","10k",340,270); var r2=Add("resistor","R2","100k",700,270); Wire(v,"+",op,"8"); Wire(op,"4",g,"1"); Wire(vin,"-",g,"1"); Wire(vin,"+",op,"3"); Wire(op,"2",r1,"1"); Wire(r1,"2",g,"1"); Wire(op,"1",r2,"2"); Wire(r2,"1",op,"2"); break; }
            default:
            { var p1=Add("rfport","P1","50",70,140); var c1=Add("capacitor","C1","12p",290,250); var l=Add("inductor","L1","82n",500,140); var c2=Add("capacitor","C2","12p",710,250); var p2=Add("rfport","P2","50",920,140); Wire(p1,"1",l,"1"); Wire(l,"2",p2,"1"); Wire(p1,"1",c1,"1"); Wire(c1,"2",g,"1"); Wire(p2,"1",c2,"1"); Wire(c2,"2",g,"1"); Wire(p1,"2",g,"1"); Wire(p2,"2",g,"1"); break; }
        }
    }
}
