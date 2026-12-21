using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class PcbDesignService
{
    public void GenerateFromSchematic(SchematicDocument schematic, PcbDocument pcb)
    {
        pcb.Footprints.Clear();pcb.Tracks.Clear();pcb.Vias.Clear();pcb.Zones.Clear();var nets=BuildPinNets(schematic);var columns=Math.Max(1,(int)Math.Ceiling(Math.Sqrt(Math.Max(1,schematic.Components.Count))));var index=0;
        foreach(var component in schematic.Components.Where(c=>c.Part.SymbolKind!="Ground"))
        {
            var footprint=new PcbFootprint{SchematicComponentId=component.Id,Reference=component.Reference,Name=string.IsNullOrWhiteSpace(component.Part.Footprint)?"Auto:"+component.Part.Name:component.Part.Footprint,Model3DPath=component.Part.Model3DPath,X=10+(index%columns)*18,Y=10+(index/columns)*14};
            footprint.Pads=CreatePads(component.Part.Pins,component.Part.Footprint);
            foreach(var pad in footprint.Pads)if(nets.TryGetValue(Key(component.Id,pad.Number),out var net))pad.NetName=net;
            pcb.Footprints.Add(footprint);index++;
        }
    }

    public List<PcbNetConnection> GetConnections(PcbDocument pcb) => pcb.Footprints.Where(f=>!f.IsOrphaned).SelectMany(f=>f.Pads.Where(p=>!string.IsNullOrWhiteSpace(p.NetName)).Select(p=>{var point=PadPosition(f,p);return new PcbNetConnection(p.NetName,f,p,point.X,point.Y);})).ToList();

    public List<(PcbNetConnection From,PcbNetConnection To)> GetRatsnest(PcbDocument pcb)
        => new PcbConnectivityService().GetRatsnest(pcb).ToList();

    public List<PcbDrcIssue> Check(PcbDocument pcb)
    {
        var issues=new List<PcbDrcIssue>();
        var ruleService=new PcbRuleService();
        var copperLayers=pcb.Stackup.Where(x=>x.IsEnabled&&x.Kind=="Copper").Select(x=>x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(copperLayers.Count==0){copperLayers.Add("F.Cu");copperLayers.Add("B.Cu");}
        foreach(var duplicate in pcb.Footprints.Where(f=>!f.IsOrphaned).GroupBy(f=>f.Reference,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))foreach(var f in duplicate)issues.Add(new("ERROR","PCB001",$"Повторяется обозначение {f.Reference}.",f.Id));
        foreach(var f in pcb.Footprints)
        {
            if(f.IsOrphaned){issues.Add(new("WARN","PCB026",$"{f.Reference}: архивный footprint после ECO; удалите вручную, когда сохранённая разводка больше не нужна.",f.Id));continue;}
            if(f.X<0||f.Y<0||f.X>pcb.Width||f.Y>pcb.Height)issues.Add(new("ERROR","PCB002",$"{f.Reference} находится вне контура платы.",f.Id));
            if(string.IsNullOrWhiteSpace(f.Name)||f.Name.StartsWith("Auto:"))issues.Add(new("WARN","PCB003",$"{f.Reference}: назначен временный footprint.",f.Id));
        }
        foreach(var track in pcb.Tracks)
        {
            var rule=ruleService.RuleFor(pcb,track.NetName);
            if(track.Width<rule.MinimumTrackWidth)issues.Add(new("ERROR","PCB004",$"Дорожка {track.NetName}: ширина {track.Width:F2} мм меньше {rule.MinimumTrackWidth:F2} мм по классу {rule.Name}.",track.Id));
            if(!Inside(pcb,track.StartX,track.StartY)||!Inside(pcb,track.EndX,track.EndY))issues.Add(new("ERROR","PCB005",$"Дорожка {track.NetName} выходит за границы платы.",track.Id));
            if(!copperLayers.Contains(track.Layer))issues.Add(new("ERROR","PCB012",$"Дорожка {track.NetName}: неизвестный медный слой {track.Layer}.",track.Id));
            if(Distance(track.StartX,track.StartY,track.EndX,track.EndY)<.01)issues.Add(new("WARN","PCB013",$"Дорожка {track.NetName} имеет нулевую длину.",track.Id));
        }
        issues.AddRange(new PcbTrackAttachmentService().Validate(pcb));
        foreach (var feature in pcb.FabricationFeatures)
        {
            if (!PcbFabricationService.IsValid(feature, pcb))
            {
                issues.Add(new("ERROR", "PCB035", $"{feature.Layer}: проверьте диаметр и положение относительно контура.", feature.Id));
                continue;
            }
            if (feature.Layer != "Drill") continue;
            var radius = feature.Diameter / 2;
            foreach (var track in pcb.Tracks)
                if (PointSegmentDistance(feature.X, feature.Y, track.StartX, track.StartY, track.EndX, track.EndY) <
                    radius + track.Width / 2 + ruleService.RuleFor(pcb, track.NetName).Clearance)
                    issues.Add(new("ERROR", "PCB036", $"NPTH Ø{feature.Diameter:G} мм нарушает зазор до дорожки {track.NetName}.", feature.Id));
            foreach (var via in pcb.Vias)
                if (Distance(feature.X, feature.Y, via.X, via.Y) <
                    radius + via.Diameter / 2 + ruleService.RuleFor(pcb, via.NetName).Clearance)
                    issues.Add(new("ERROR", "PCB036", $"NPTH Ø{feature.Diameter:G} мм нарушает зазор до перехода {via.NetName}.", feature.Id));
            foreach (var pad in pcb.Footprints.Where(f => !f.IsOrphaned)
                         .SelectMany(f => f.Pads.Select(p => (Pad: p, Position: PadPosition(f, p), f.Reference))))
                if (Distance(feature.X, feature.Y, pad.Position.X, pad.Position.Y) <
                    radius + Math.Max(pad.Pad.Width, pad.Pad.Height) / 2 + ruleService.RuleFor(pcb, pad.Pad.NetName).Clearance)
                    issues.Add(new("ERROR", "PCB036", $"NPTH Ø{feature.Diameter:G} мм нарушает зазор до площадки {pad.Reference}.{pad.Pad.Number}.", feature.Id));
        }
        foreach(var via in pcb.Vias)
        {
            var rule=ruleService.RuleFor(pcb,via.NetName);
            if(!Inside(pcb,via.X,via.Y))issues.Add(new("ERROR","PCB008",$"Via {via.NetName} находится вне платы.",via.Id));
            if(via.Drill<=0||via.Diameter<=via.Drill)issues.Add(new("ERROR","PCB009",$"Via {via.NetName}: диаметр {via.Diameter:F2} мм должен быть больше отверстия {via.Drill:F2} мм.",via.Id));
            if(!copperLayers.Contains(via.StartLayer)||!copperLayers.Contains(via.EndLayer))issues.Add(new("ERROR","PCB024",$"Via {via.NetName}: неверный диапазон слоёв {via.StartLayer} → {via.EndLayer}.",via.Id));
            if(via.Diameter+1e-6<rule.ViaDiameter||via.Drill+1e-6<rule.ViaDrill)issues.Add(new("WARN","PCB025",$"Via {via.NetName}: Ø {via.Diameter:F2}/{via.Drill:F2} мм меньше правила {rule.Name} ({rule.ViaDiameter:F2}/{rule.ViaDrill:F2} мм).",via.Id));
        }
        foreach(var zone in pcb.Zones)
        {
            var polygon=PcbGeometry.ZonePoints(zone);
            if(polygon.Count<3||polygon.Any(p=>!Inside(pcb,p.X,p.Y)))issues.Add(new("ERROR","PCB010",$"Зона {zone.NetName} имеет неверную геометрию или выходит за границы платы.",zone.Id));
            if(!copperLayers.Contains(zone.Layer))issues.Add(new("ERROR","PCB011",$"Зона {zone.NetName}: неизвестный слой {zone.Layer}.",zone.Id));
            if(SelfIntersects(polygon))issues.Add(new("ERROR","PCB018",$"Полигон зоны {zone.NetName} имеет самопересечение.",zone.Id));
        }
        var pads=pcb.Footprints.Where(f=>!f.IsOrphaned).SelectMany(f=>f.Pads.Select(p=>(F:f,P:p,Pos:PadPosition(f,p)))).ToList();
        for(var i=0;i<pads.Count;i++)for(var j=i+1;j<pads.Count;j++)if(Distance(pads[i].Pos.X,pads[i].Pos.Y,pads[j].Pos.X,pads[j].Pos.Y)<Math.Max(pads[i].P.Width,pads[j].P.Width)*.45&&pads[i].P.NetName!=pads[j].P.NetName)issues.Add(new("ERROR","PCB006",$"Перекрытие площадок разных цепей: {pads[i].F.Reference}.{pads[i].P.Number} и {pads[j].F.Reference}.{pads[j].P.Number}."));
        for(var i=0;i<pcb.Tracks.Count;i++)for(var j=i+1;j<pcb.Tracks.Count;j++)
        {
            var a=pcb.Tracks[i];var b=pcb.Tracks[j];
            var clearance=Math.Max(ruleService.RuleFor(pcb,a.NetName).Clearance,ruleService.RuleFor(pcb,b.NetName).Clearance);
            if(a.Layer==b.Layer&&!SameNet(a.NetName,b.NetName)&&SegmentDistance(a.StartX,a.StartY,a.EndX,a.EndY,b.StartX,b.StartY,b.EndX,b.EndY)<a.Width/2+b.Width/2+clearance)
                issues.Add(new("ERROR","PCB014",$"КЗ дорожек разных цепей: {a.NetName} и {b.NetName} на {a.Layer}.",a.Id));
        }
        foreach(var track in pcb.Tracks)
        {
            foreach(var via in pcb.Vias.Where(v=>!SameNet(v.NetName,track.NetName)))
                if(PointSegmentDistance(via.X,via.Y,track.StartX,track.StartY,track.EndX,track.EndY)<via.Diameter/2+track.Width/2+Math.Max(ruleService.RuleFor(pcb,track.NetName).Clearance,ruleService.RuleFor(pcb,via.NetName).Clearance))
                    issues.Add(new("ERROR","PCB015",$"КЗ между дорожкой {track.NetName} и via {via.NetName}.",track.Id));
            foreach(var pad in pads.Where(p=>(p.F.Side==track.Layer||p.P.Drill>0)&&!SameNet(p.P.NetName,track.NetName)))
                if(PointSegmentDistance(pad.Pos.X,pad.Pos.Y,track.StartX,track.StartY,track.EndX,track.EndY)<Math.Max(pad.P.Width,pad.P.Height)/2+track.Width/2+Math.Max(ruleService.RuleFor(pcb,track.NetName).Clearance,ruleService.RuleFor(pcb,pad.P.NetName).Clearance))
                    issues.Add(new("ERROR","PCB017",$"КЗ между дорожкой {track.NetName} и площадкой {pad.F.Reference}.{pad.P.Number} ({pad.P.NetName}).",track.Id));
        }
        for(var i=0;i<pcb.Vias.Count;i++)for(var j=i+1;j<pcb.Vias.Count;j++)
        {
            var a=pcb.Vias[i];var b=pcb.Vias[j];
            var clearance=Math.Max(ruleService.RuleFor(pcb,a.NetName).Clearance,ruleService.RuleFor(pcb,b.NetName).Clearance);
            if(!SameNet(a.NetName,b.NetName)&&Distance(a.X,a.Y,b.X,b.Y)<a.Diameter/2+b.Diameter/2+clearance)
                issues.Add(new("ERROR","PCB016",$"КЗ между vias разных цепей: {a.NetName} и {b.NetName}.",a.Id));
        }
        foreach(var pair in pcb.DifferentialPairs)
        {
            var positiveTracks=pcb.Tracks.Where(t=>t.DifferentialPairId==pair.Id&&t.PairPolarity=="+").ToList();var negativeTracks=pcb.Tracks.Where(t=>t.DifferentialPairId==pair.Id&&t.PairPolarity=="-").ToList();
            var positive=positiveTracks.Sum(t=>Distance(t.StartX,t.StartY,t.EndX,t.EndY));var negative=negativeTracks.Sum(t=>Distance(t.StartX,t.StartY,t.EndX,t.EndY));
            if(positive>0&&negative>0&&Math.Abs(positive-negative)>pair.LengthTolerance)issues.Add(new("ERROR","PCB019",$"Дифференциальная пара {pair.Name}: рассогласование длины {Math.Abs(positive-negative):F2} мм больше допуска {pair.LengthTolerance:F2} мм.",pair.Id));
            for(var i=0;i<Math.Min(positiveTracks.Count,negativeTracks.Count);i++)
            {
                var actual=Distance(positiveTracks[i].StartX,positiveTracks[i].StartY,negativeTracks[i].StartX,negativeTracks[i].StartY);var expected=pair.Width+pair.Gap;
                if(Math.Abs(actual-expected)>.15)issues.Add(new("WARN","PCB020",$"Дифференциальная пара {pair.Name}: gap вне допуска, расстояние осей {actual:F2} мм вместо {expected:F2} мм.",pair.Id));
            }
        }
        if(pcb.Stackup.Count>0)
        {
            if(copperLayers.Count<2)issues.Add(new("ERROR","PCB021","Stackup должен содержать минимум два медных слоя."));
            foreach(var duplicate in pcb.Stackup.GroupBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).Where(x=>x.Count()>1))issues.Add(new("ERROR","PCB022",$"Повторяется имя слоя stackup: {duplicate.Key}."));
            var total=pcb.Stackup.Where(x=>x.IsEnabled).Sum(x=>x.ThicknessMm);if(Math.Abs(total-pcb.Thickness)>.05)issues.Add(new("WARN","PCB023",$"Толщина stackup {total:F3} мм не совпадает с толщиной платы {pcb.Thickness:F3} мм."));
        }
        var constraintService=new PcbConstraintService();
        foreach(var constraint in pcb.NetConstraints)
        {
            var length=constraintService.RoutedLength(pcb,constraint.NetName);
            if(constraint.MaxLengthMm>0&&length>constraint.MaxLengthMm+1e-6)
                issues.Add(new("ERROR","PCB027",$"Цепь {constraint.NetName}: длина {length:F2} мм превышает ограничение {constraint.MaxLengthMm:F2} мм.",constraint.NetName));
            if(!string.IsNullOrWhiteSpace(constraint.DifferentialMateNet))
            {
                var mateLength=constraintService.RoutedLength(pcb,constraint.DifferentialMateNet);
                if(length>0&&mateLength>0&&Math.Abs(length-mateLength)>constraint.LengthToleranceMm)
                    issues.Add(new("ERROR","PCB028",$"Пара {constraint.NetName}/{constraint.DifferentialMateNet}: рассогласование {Math.Abs(length-mateLength):F2} мм превышает {constraint.LengthToleranceMm:F2} мм.",constraint.NetName));
            }
        }
        var rats=GetRatsnest(pcb);
        foreach(var open in rats.Where(x=>pcb.Tracks.Any(t=>SameNet(t.NetName,x.From.NetName))))
            issues.Add(new("ERROR","PCB033",$"Разрыв ранее разведённой цепи {open.From.NetName}: {open.From.Footprint.Reference}.{open.From.Pad.Number} ↔ {open.To.Footprint.Reference}.{open.To.Pad.Number}. Возможно, footprint был перемещён без сохранения привязки.",open.From.Footprint.Id));
        foreach(var constraint in pcb.NetConstraints.Where(x=>x.IsCritical))
        {
            var opens=rats.Count(x=>string.Equals(x.From.NetName,constraint.NetName,StringComparison.OrdinalIgnoreCase));
            if(opens>0)issues.Add(new("ERROR","PCB029",$"Критическая цепь {constraint.NetName} не разведена: разрывов {opens}.",constraint.NetName));
        }
        if(rats.Count>0)issues.Add(new("INFO","PCB007",$"Осталось неразведённых соединений: {rats.Count}."));
        return issues;
    }

    public static (double X,double Y) PadPosition(PcbFootprint footprint,PcbPad pad)
    {
        var angle=footprint.Rotation*Math.PI/180;var x=pad.OffsetX*Math.Cos(angle)-pad.OffsetY*Math.Sin(angle);var y=pad.OffsetX*Math.Sin(angle)+pad.OffsetY*Math.Cos(angle);return(footprint.X+x,footprint.Y+y);
    }

    public static List<PcbPad> CreatePads(IReadOnlyList<PartPin> pins,string footprint)
    {
        var result=new List<PcbPad>();var count=Math.Max(1,pins.Count);var twoRows=count>2;var leftCount=(int)Math.Ceiling(count/2.0);
        for(var i=0;i<count;i++)
        {
            var pin=i<pins.Count?pins[i]:new PartPin{Number=(i+1).ToString()};double x,y;
            if(!twoRows){x=(i-(count-1)/2.0)*2.4;y=0;}else if(i<leftCount){x=-3;y=(i-(leftCount-1)/2.0)*2;}else{x=3;y=((i-leftCount)-(count-leftCount-1)/2.0)*2;}
            var smd=!footprint.Contains("THT",StringComparison.OrdinalIgnoreCase)&&!footprint.Contains("TO-92",StringComparison.OrdinalIgnoreCase)&&!footprint.Contains("PinHeader",StringComparison.OrdinalIgnoreCase);
            result.Add(new PcbPad{Number=pin.Number,OffsetX=x,OffsetY=y,Width=smd?1.5:2,Height=smd?1.2:2,Drill=smd?0:1,Shape=smd?"RoundRect":"Circle"});
        }
        return result;
    }

    private static Dictionary<string,string> BuildPinNets(SchematicDocument schematic)
    {
        var set=new DisjointSet();foreach(var c in schematic.Components)foreach(var p in c.Part.Pins)set.Add(Key(c.Id,p.Number));foreach(var w in schematic.Wires)set.Union(Key(w.FromComponentId,w.FromPinNumber),Key(w.ToComponentId,w.ToPinNumber));
        var roots=new Dictionary<string,string>();var groundRoots=schematic.Components.Where(c=>c.Part.SymbolKind=="Ground").SelectMany(c=>c.Part.Pins.Select(p=>set.Find(Key(c.Id,p.Number)))).ToHashSet();var next=1;
        var result=new Dictionary<string,string>();foreach(var c in schematic.Components)foreach(var p in c.Part.Pins){var key=Key(c.Id,p.Number);var root=set.Find(key);if(groundRoots.Contains(root))result[key]="GND";else{if(!roots.TryGetValue(root,out var name))roots[root]=name="Net-"+next++;result[key]=name;}}return result;
    }
    private static bool IsDirectlyRouted(PcbDocument pcb,PcbNetConnection a,PcbNetConnection b)=>pcb.Tracks.Any(t=>t.NetName==a.NetName&&((Near(t.StartX,t.StartY,a.X,a.Y)&&Near(t.EndX,t.EndY,b.X,b.Y))||(Near(t.StartX,t.StartY,b.X,b.Y)&&Near(t.EndX,t.EndY,a.X,a.Y))));
    private static bool Near(double x1,double y1,double x2,double y2)=>Distance(x1,y1,x2,y2)<.35;
    private static double Distance(double x1,double y1,double x2,double y2)=>Math.Sqrt(Math.Pow(x2-x1,2)+Math.Pow(y2-y1,2));
    private static bool SameNet(string a,string b)=>!string.IsNullOrWhiteSpace(a)&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private static double PointSegmentDistance(double px,double py,double ax,double ay,double bx,double by)
    {
        var dx=bx-ax;var dy=by-ay;if(Math.Abs(dx)+Math.Abs(dy)<1e-12)return Distance(px,py,ax,ay);
        var t=Math.Clamp(((px-ax)*dx+(py-ay)*dy)/(dx*dx+dy*dy),0,1);
        return Distance(px,py,ax+t*dx,ay+t*dy);
    }
    private static double SegmentDistance(double ax,double ay,double bx,double by,double cx,double cy,double dx,double dy)
    {
        if(SegmentsIntersect(ax,ay,bx,by,cx,cy,dx,dy))return 0;
        return Math.Min(Math.Min(PointSegmentDistance(ax,ay,cx,cy,dx,dy),PointSegmentDistance(bx,by,cx,cy,dx,dy)),Math.Min(PointSegmentDistance(cx,cy,ax,ay,bx,by),PointSegmentDistance(dx,dy,ax,ay,bx,by)));
    }
    private static bool SegmentsIntersect(double ax,double ay,double bx,double by,double cx,double cy,double dx,double dy)
    {
        static double Cross(double x1,double y1,double x2,double y2,double x3,double y3)=>(x2-x1)*(y3-y1)-(y2-y1)*(x3-x1);
        var c1=Cross(ax,ay,bx,by,cx,cy);var c2=Cross(ax,ay,bx,by,dx,dy);var c3=Cross(cx,cy,dx,dy,ax,ay);var c4=Cross(cx,cy,dx,dy,bx,by);
        return ((c1<=0&&c2>=0)||(c1>=0&&c2<=0))&&((c3<=0&&c4>=0)||(c3>=0&&c4<=0));
    }
    private static bool Inside(PcbDocument p,double x,double y)=>x>=0&&y>=0&&x<=p.Width&&y<=p.Height;
    private static bool SelfIntersects(IReadOnlyList<PcbPoint> points)
    {
        if(points.Count<4)return false;
        for(var i=0;i<points.Count;i++)for(var j=i+1;j<points.Count;j++)
        {
            var i2=(i+1)%points.Count;var j2=(j+1)%points.Count;if(i==j||i2==j||j2==i)continue;
            if(Intersect(points[i],points[i2],points[j],points[j2]))return true;
        }
        return false;
    }
    private static bool Intersect(PcbPoint a,PcbPoint b,PcbPoint c,PcbPoint d)
    {
        static double Cross(PcbPoint p,PcbPoint q,PcbPoint r)=>(q.X-p.X)*(r.Y-p.Y)-(q.Y-p.Y)*(r.X-p.X);
        var x=Cross(a,b,c);var y=Cross(a,b,d);var z=Cross(c,d,a);var w=Cross(c,d,b);return((x<=0&&y>=0)||(x>=0&&y<=0))&&((z<=0&&w>=0)||(z>=0&&w<=0));
    }
    private static string Key(string c,string p)=>c+":"+p;
    private sealed class DisjointSet{private readonly Dictionary<string,string> _p=[];public void Add(string x){if(!_p.ContainsKey(x))_p[x]=x;}public string Find(string x){Add(x);if(_p[x]!=x)_p[x]=Find(_p[x]);return _p[x];}public void Union(string a,string b){var x=Find(a);var y=Find(b);if(x!=y)_p[y]=x;}}
}
