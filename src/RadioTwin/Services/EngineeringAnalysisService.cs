using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record ScenarioSweepPoint(double Severity,double SignalDbm,double SnrDb,double Ber,double TemperatureC,double PowerFactor,string Health);
public sealed record VerificationItem(string Area,string Severity,string Check,string Result);

public sealed class EngineeringAnalysisService
{
    private readonly SimulationEngine _engine=new();
    public IReadOnlyList<ScenarioSweepPoint> Sweep(IEnumerable<ComponentNode> nodes,IEnumerable<Connection> connections,string scenarioKey)
        => Sweep(nodes,connections,new ScenarioState{Key=scenarioKey,Name=scenarioKey});

    public IReadOnlyList<ScenarioSweepPoint> Sweep(IEnumerable<ComponentNode> nodes,IEnumerable<Connection> connections,ScenarioState scenario)
    {
        var nodeList=nodes.ToList();var edgeList=connections.ToList();var result=new List<ScenarioSweepPoint>();
        for(var severity=0;severity<=100;severity+=5)
        {
            var sweepScenario=new ScenarioState
            {
                Key=scenario.Key,Name=scenario.Name,Enabled=severity>0,Severity=severity,
                TargetNodeId=scenario.TargetNodeId,TargetReference=scenario.TargetReference
            };
            var value=_engine.Evaluate(nodeList,edgeList,[sweepScenario],severity/5.0);
            result.Add(new(severity,value.SignalDbm,value.SnrDb,value.Ber,value.MaxTemperature,value.PowerFactor,value.Health));
        }
        return result;
    }
    public IReadOnlyList<VerificationItem> Verify(IEnumerable<ComponentNode> nodes,IEnumerable<Connection> connections,SchematicDocument schematic,PcbDocument pcb,Assembly3DDocument assembly)
    {
        var list=new List<VerificationItem>();var nodeList=nodes.ToList();var edgeList=connections.ToList();
        list.Add(new("Система",nodeList.Count>0?"PASS":"ERROR","Системная модель",$"{nodeList.Count} блоков, {edgeList.Count} связей"));
        var dangling=nodeList.Count(n=>!edgeList.Any(e=>e.FromId==n.Id||e.ToId==n.Id));list.Add(new("Система",dangling==0?"PASS":"WARN","Связность блоков",dangling==0?"Все блоки участвуют в связях":$"Изолированных блоков: {dangling}"));
        var erc=new ElectricalRuleChecker().Check(schematic);list.Add(new("Схема",erc.Any(i=>i.Severity=="ERROR")?"ERROR":erc.Count>0?"WARN":"PASS","ERC",erc.Count==0?"Нарушений нет":$"Замечаний: {erc.Count}"));
        var drc=new PcbDesignService().Check(pcb);list.Add(new("PCB",drc.Any(i=>i.Severity=="ERROR")?"ERROR":drc.Any(i=>i.Severity=="WARN")?"WARN":"PASS","DRC",drc.Count==0?"Нарушений нет":$"Замечаний: {drc.Count}"));
        var fit=assembly.Enclosure.Width>=pcb.Width+2*Math.Abs(assembly.Enclosure.BoardOffsetX)+4&&assembly.Enclosure.Depth>=pcb.Height+2*Math.Abs(assembly.Enclosure.BoardOffsetY)+4;list.Add(new("3D",fit?"PASS":"ERROR","Посадка платы в корпус",fit?$"Зазор {(assembly.Enclosure.Width-pcb.Width)/2-Math.Abs(assembly.Enclosure.BoardOffsetX):F1} × {(assembly.Enclosure.Depth-pcb.Height)/2-Math.Abs(assembly.Enclosure.BoardOffsetY):F1} мм":"Плата пересекает стенки корпуса"));
        var thermal=new AssemblyEngineeringService().Evaluate(pcb,schematic,assembly);list.Add(new("CAE",thermal.Status=="НОРМА"?"PASS":thermal.Status=="АВАРИЯ"?"ERROR":"WARN","Тепловой режим",$"Hotspot {thermal.HotspotTemperatureC:F1} °C, запас {thermal.ThermalMarginC:F1} °C"));
        return list;
    }
}
