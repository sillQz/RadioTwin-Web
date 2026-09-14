using System.Globalization;
using System.IO;
using System.Text;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class AssemblyEngineeringService
{
    public AssemblyTestResult Evaluate(PcbDocument pcb,SchematicDocument schematic,Assembly3DDocument assembly)
    {
        var env=assembly.Environment;var box=assembly.Enclosure;var componentStates=new List<ComponentThermalState>();
        var activeFootprints=pcb.Footprints.Where(x=>!x.IsOrphaned).ToList();
        var basePowers=activeFootprints.ToDictionary(f=>f.Id,EstimatePower);var basePower=basePowers.Values.Sum();
        var shortFootprint=activeFootprints.FirstOrDefault(f=>f.Id==env.ShortFootprintId)??activeFootprints.FirstOrDefault();
        var shortCurrent=env.ShortCircuit?Math.Min(100,env.SupplyVoltage/Math.Max(.01,env.SourceResistance+env.ShortResistance)):0;
        var shortPower=env.ShortCircuit?shortCurrent*shortCurrent*Math.Max(.01,env.ShortResistance):0;
        var sourcePower=env.ShortCircuit?env.SupplyVoltage*shortCurrent:0;var transientFactor=env.ShortCircuit?1-Math.Exp(-Math.Max(.001,env.FaultDurationMs/1000.0)/18.0):1;
        var boardArea=Math.Max(.001,pcb.Width*pcb.Height/1_000_000.0);var h=5.7+3.8*Math.Sqrt(Math.Max(0,env.WindSpeed));
        var materialFactor=box.Material switch{EnclosureMaterial.Aluminum=>.72,EnclosureMaterial.Steel=>.86,EnclosureMaterial.Polycarbonate=>1.18,_=>1.28};
        var ventFactor=1+Math.Max(0,box.VentArea)/450.0;var enclosureFactor=(box.ShowLid?1.0:.58)*materialFactor;
        var solarAbsorptivity=box.Material==EnclosureMaterial.Aluminum?.35:.72;var solarPower=env.SolarIrradiance*Math.Max(.001,box.Width*box.Depth/1_000_000.0)*solarAbsorptivity;
        var effectivePower=basePower+sourcePower*.10*transientFactor+solarPower;var thetaBoard=Math.Clamp(7.2*enclosureFactor/(ventFactor*(1+env.WindSpeed*.16)),1.2,18);
        var precipitationCooling=env.Precipitation>0&&!box.ShowLid?Math.Min(12,env.Precipitation*.4):0;
        var boardTemp=env.AmbientTemperature+effectivePower*thetaBoard-precipitationCooling;var enclosureTemp=env.AmbientTemperature+(effectivePower*.42)*Math.Max(.6,thetaBoard*.35);
        foreach(var footprint in activeFootprints)
        {
            var isShort=env.ShortCircuit&&footprint==shortFootprint;var power=basePowers[footprint.Id]+(isShort?shortPower:0);var rja=ThermalResistance(footprint);var local=boardTemp+basePowers[footprint.Id]*rja/(1+h/10.0)+(isShort?shortPower*rja/(1+h/10.0)*transientFactor:0);componentStates.Add(new(footprint.Id,footprint.Reference,power,local,125-local,isShort));
        }
        var hotspot=componentStates.Count==0?boardTemp:componentStates.Max(c=>c.TemperatureC);var dew=DewPoint(env.AmbientTemperature,env.Humidity);var innerSurface=Math.Min(boardTemp,enclosureTemp)-Math.Max(0,env.WindSpeed*.25);var condensation=innerSurface-dew;
        var ingress=env.Precipitation<=0?0:env.Precipitation*Math.Max(0,box.VentArea)/900.0*(box.ShowLid?.22:1.0);var thermalMargin=125-hotspot;
        var status=thermalMargin<0||shortCurrent>25?"АВАРИЯ":thermalMargin<25||condensation<2||ingress>2?"ПРЕДУПРЕЖДЕНИЕ":"НОРМА";
        var reason=env.ShortCircuit?$"КЗ: {shortFootprint?.Reference??"плата"}, I≈{shortCurrent:F1} А, {shortPower:F1} Вт в течение {env.FaultDurationMs:F0} мс.":condensation<2?$"Риск конденсации: запас {condensation:F1} °C относительно точки росы.":$"Тепловой запас {thermalMargin:F1} °C; коэффициент теплоотдачи {h:F1} Вт/(м²·К).";
        return new(basePower+sourcePower,shortCurrent,boardTemp,enclosureTemp,hotspot,dew,condensation,thermalMargin,h,ingress,status,reason,componentStates);
    }

    public void ApplyPreset(EnvironmentTestSettings env,WeatherPreset preset)
    {
        env.Preset=preset;(env.AmbientTemperature,env.Humidity,env.WindSpeed,env.SolarIrradiance,env.Precipitation)=preset switch
        {
            WeatherPreset.Clear=>(22,40,2,500,0),WeatherPreset.HotSun=>(42,25,1,1000,0),WeatherPreset.Rain=>(12,96,8,80,18),WeatherPreset.Snow=>(-15,82,6,120,4),WeatherPreset.DustStorm=>(38,18,18,650,0),_=>(25,45,.2,0,0)
        };
    }

    public async Task ExportObjAsync(string path,PcbDocument pcb,Assembly3DDocument assembly,CancellationToken cancellationToken=default)
    {
        await new AssemblySceneService().SynchronizeComponentModelsAsync(pcb,assembly,cancellationToken);
        var sb=new StringBuilder("# RadioTwin assembly, millimetres\n");var vertex=1;
        var materials=new Dictionary<string,string>();
        var materialFile=Path.GetFileNameWithoutExtension(path)+".mtl";
        sb.AppendLine("mtllib "+materialFile);
        foreach(var value in AssemblyGeometryService.Objects(pcb,assembly,true))
        {
            var mesh=SceneGeometryService.Mesh(value);
            sb.AppendLine("o "+Safe(value.Name));
            foreach(var p in mesh.Vertices.Select(v=>SceneGeometryService.Transform(value,v)))
                sb.AppendLine(string.Create(CultureInfo.InvariantCulture,$"v {p.X:G9} {p.Y:G9} {p.Z:G9}"));
            string previous="";
            for(var i=0;i+2<mesh.Indices.Count;i+=3)
            {
                var color=value.TriangleColors.Count>i/3?value.TriangleColors[i/3]:value.ColorHex;
                if(!ComponentModel3DService.ValidColor(color))color="#7898A8";
                if(!materials.TryGetValue(color,out var material))materials[color]=material="mat_"+color[1..];
                if(previous!=material){sb.AppendLine("usemtl "+material);previous=material;}
                var a=mesh.Indices[i]+vertex;var b=mesh.Indices[i+1]+vertex;var c=mesh.Indices[i+2]+vertex;
                if(value.ScaleX*value.ScaleY*value.ScaleZ<0)(b,c)=(c,b);
                sb.AppendLine($"f {a} {b} {c}");
            }
            vertex+=mesh.Vertices.Count;
        }
        var mtl=new StringBuilder();
        foreach(var pair in materials)
        {
            var rgb=Convert.ToInt32(pair.Key[1..],16);
            mtl.AppendLine("newmtl "+pair.Value);
            mtl.AppendLine(string.Create(CultureInfo.InvariantCulture,$"Kd {((rgb>>16)&255)/255.0:F5} {((rgb>>8)&255)/255.0:F5} {(rgb&255)/255.0:F5}"));
            mtl.AppendLine("Ks 0.22 0.22 0.22\nNs 48\nd 1\n");
        }
        await File.WriteAllTextAsync(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,materialFile),mtl.ToString(),new UTF8Encoding(false),cancellationToken);
        await File.WriteAllTextAsync(path,sb.ToString(),new UTF8Encoding(false),cancellationToken);
    }
    public static (double X,double Y,double Z) ComponentSize(PcbFootprint f)
    {
        var p=ComponentModel3DService.Profile(f);return(p.Length,p.Width,p.Height+p.Standoff);
    }
    public static double EstimatePower(PcbFootprint f)=>f.Reference.ToUpperInvariant() switch{var r when r.StartsWith("U")=>.65,var r when r.StartsWith("Q")=>.42,var r when r.StartsWith("D")=>.12,var r when r.StartsWith("L")=>.16,var r when r.StartsWith("R")=>.06,_=>.025};
    private static double ThermalResistance(PcbFootprint f)=>f.Reference.ToUpperInvariant() switch{var r when r.StartsWith("U")=>42,var r when r.StartsWith("Q")=>55,var r when r.StartsWith("D")=>70,_=>80};
    private static double DewPoint(double t,double rh){rh=Math.Clamp(rh,1,100);const double a=17.62,b=243.12;var g=Math.Log(rh/100)+a*t/(b+t);return b*g/(a-g);}
    private static string Safe(string value)=>new(value.Select(c=>char.IsLetterOrDigit(c)||c is '_' or '-'?c:'_').ToArray());
}
