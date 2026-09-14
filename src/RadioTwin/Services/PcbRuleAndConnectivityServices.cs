using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class PcbRuleService
{
    public void EnsureDefaults(PcbDocument pcb)
    {
        AddIfMissing(pcb,new(){Name="Default",PreferredTrackWidth=.25,MinimumTrackWidth=.15,Clearance=.20,ViaDiameter=.80,ViaDrill=.40,DifferentialWidth=.20,DifferentialGap=.20,LengthTolerance=.50});
        AddIfMissing(pcb,new(){Name="Power",PreferredTrackWidth=.80,MinimumTrackWidth=.40,Clearance=.30,ViaDiameter=1.00,ViaDrill=.50,DifferentialWidth=.25,DifferentialGap=.25,LengthTolerance=1.00});
        AddIfMissing(pcb,new(){Name="RF",PreferredTrackWidth=.35,MinimumTrackWidth=.20,Clearance=.25,ViaDiameter=.70,ViaDrill=.30,DifferentialWidth=.25,DifferentialGap=.20,LengthTolerance=.25});
        AddIfMissing(pcb,new(){Name="Differential",PreferredTrackWidth=.20,MinimumTrackWidth=.15,Clearance=.20,ViaDiameter=.70,ViaDrill=.30,DifferentialWidth=.20,DifferentialGap=.20,LengthTolerance=.20});
    }

    public PcbNetClass RuleFor(PcbDocument pcb,string netName)
    {
        var assignment=pcb.NetClassAssignments.LastOrDefault(x=>string.Equals(x.NetName,netName,StringComparison.OrdinalIgnoreCase));
        return pcb.NetClasses.FirstOrDefault(x=>string.Equals(x.Name,assignment?.NetClassName??"Default",StringComparison.OrdinalIgnoreCase))
               ?? pcb.NetClasses.FirstOrDefault(x=>x.Name=="Default")??new PcbNetClass();
    }

    public void Assign(PcbDocument pcb,string netName,string className)
    {
        var item=pcb.NetClassAssignments.FirstOrDefault(x=>string.Equals(x.NetName,netName,StringComparison.OrdinalIgnoreCase));
        if(item is null)pcb.NetClassAssignments.Add(new(){NetName=netName,NetClassName=className});else item.NetClassName=className;
    }

    public IReadOnlyList<string> DiscoverNets(PcbDocument pcb)=>pcb.Footprints.SelectMany(f=>f.Pads.Select(p=>p.NetName)).Concat(pcb.Tracks.Select(t=>t.NetName)).Concat(pcb.Vias.Select(v=>v.NetName)).Concat(pcb.Zones.Select(z=>z.NetName)).Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x).ToList();
    private static void AddIfMissing(PcbDocument pcb,PcbNetClass rule){if(!pcb.NetClasses.Any(x=>x.Name.Equals(rule.Name,StringComparison.OrdinalIgnoreCase)))pcb.NetClasses.Add(rule);}
}

public sealed record PcbConnectivityReport(int NetCount,int RoutedNetCount,int ConnectedPadCount,int TotalPadCount,IReadOnlyList<(PcbNetConnection From,PcbNetConnection To)> Ratsnest);

public sealed class PcbConnectivityService
{
    private sealed record Node(double X,double Y,HashSet<string> Layers,double Radius,PcbNetConnection? Pad);
    private sealed record TrackRef(PcbTrack Track,int Start,int End);

    public PcbConnectivityReport Analyze(PcbDocument pcb)
    {
        var ratsnest=new List<(PcbNetConnection,PcbNetConnection)>();var netCount=0;var routed=0;var connectedPads=0;var totalPads=0;
        foreach(var group in pcb.Footprints.Where(f=>!f.IsOrphaned).SelectMany(f=>f.Pads.Where(p=>!string.IsNullOrWhiteSpace(p.NetName)).Select(p=>(F:f,P:p,Pos:PcbDesignService.PadPosition(f,p)))).GroupBy(x=>x.P.NetName,StringComparer.OrdinalIgnoreCase))
        {
            netCount++;var result=AnalyzeNet(pcb,group.Key,group.ToList());ratsnest.AddRange(result.Ratsnest);totalPads+=result.TotalPads;connectedPads+=result.ConnectedPads;if(result.Ratsnest.Count==0)routed++;
        }
        return new(netCount,routed,connectedPads,totalPads,ratsnest);
    }

    public IReadOnlyList<(PcbNetConnection From,PcbNetConnection To)> GetRatsnest(PcbDocument pcb)=>Analyze(pcb).Ratsnest;

    private static (int TotalPads,int ConnectedPads,List<(PcbNetConnection From,PcbNetConnection To)> Ratsnest) AnalyzeNet(PcbDocument pcb,string net,List<(PcbFootprint F,PcbPad P,(double X,double Y) Pos)> pads)
    {
        var copper=CopperLayers(pcb);var nodes=new List<Node>();var padIndices=new List<int>();var tracks=new List<TrackRef>();
        foreach(var item in pads){var connection=new PcbNetConnection(net,item.F,item.P,item.Pos.X,item.Pos.Y);padIndices.Add(nodes.Count);nodes.Add(new(item.Pos.X,item.Pos.Y,item.P.Drill>0?copper.ToHashSet(StringComparer.OrdinalIgnoreCase):new(StringComparer.OrdinalIgnoreCase){item.F.Side},Math.Max(item.P.Width,item.P.Height)/2,connection));}
        foreach(var track in pcb.Tracks.Where(x=>string.Equals(x.NetName,net,StringComparison.OrdinalIgnoreCase))){var s=nodes.Count;nodes.Add(new(track.StartX,track.StartY,new(StringComparer.OrdinalIgnoreCase){track.Layer},track.Width/2,null));var e=nodes.Count;nodes.Add(new(track.EndX,track.EndY,new(StringComparer.OrdinalIgnoreCase){track.Layer},track.Width/2,null));tracks.Add(new(track,s,e));}
        foreach(var via in pcb.Vias.Where(x=>string.Equals(x.NetName,net,StringComparison.OrdinalIgnoreCase)))nodes.Add(new(via.X,via.Y,ViaLayers(via,copper),via.Diameter/2,null));
        var set=new UnionSet(nodes.Count);foreach(var track in tracks)set.Union(track.Start,track.End);
        for(var i=0;i<nodes.Count;i++)for(var j=i+1;j<nodes.Count;j++)if(Compatible(nodes[i],nodes[j])&&PcbGeometry.Distance(nodes[i].X,nodes[i].Y,nodes[j].X,nodes[j].Y)<=Math.Max(.12,nodes[i].Radius+nodes[j].Radius*.25))set.Union(i,j);
        for(var i=0;i<nodes.Count;i++)foreach(var track in tracks)
        {
            if(i==track.Start||i==track.End||!nodes[i].Layers.Contains(track.Track.Layer))continue;
            if(PcbGeometry.PointSegmentDistance(nodes[i].X,nodes[i].Y,track.Track.StartX,track.Track.StartY,track.Track.EndX,track.Track.EndY)<=nodes[i].Radius+track.Track.Width/2+.02)set.Union(i,track.Start);
        }
        for(var i=0;i<tracks.Count;i++)for(var j=i+1;j<tracks.Count;j++)if(tracks[i].Track.Layer==tracks[j].Track.Layer&&SegmentDistance(tracks[i].Track,tracks[j].Track)<(tracks[i].Track.Width+tracks[j].Track.Width)/2+.02)set.Union(tracks[i].Start,tracks[j].Start);
        var roots=padIndices.Select(set.Find).Distinct().ToList();var result=new List<(PcbNetConnection,PcbNetConnection)>();if(roots.Count>1)
        {
            var reached=new HashSet<int>{roots[0]};while(reached.Count<roots.Count){(int A,int B,double D) best=(-1,-1,double.MaxValue);foreach(var a in padIndices.Where(x=>reached.Contains(set.Find(x))))foreach(var b in padIndices.Where(x=>!reached.Contains(set.Find(x)))){var d=PcbGeometry.Distance(nodes[a].X,nodes[a].Y,nodes[b].X,nodes[b].Y);if(d<best.D)best=(a,b,d);}if(best.A<0)break;result.Add((nodes[best.A].Pad!,nodes[best.B].Pad!));reached.Add(set.Find(best.B));}
        }
        var largest=padIndices.GroupBy(set.Find).Select(x=>x.Count()).DefaultIfEmpty(0).Max();return(padIndices.Count,largest,result);
    }

    private static bool Compatible(Node a,Node b)=>a.Layers.Overlaps(b.Layers);
    private static List<string> CopperLayers(PcbDocument pcb){var result=pcb.Stackup.Where(x=>x.IsEnabled&&x.Kind=="Copper").OrderBy(x=>x.Order).Select(x=>x.Name).ToList();return result.Count>0?result:["F.Cu","B.Cu"];}
    private static HashSet<string> ViaLayers(PcbVia via,IReadOnlyList<string> copper){var a=Index(copper,via.StartLayer);var b=Index(copper,via.EndLayer);if(a<0||b<0)return copper.ToHashSet(StringComparer.OrdinalIgnoreCase);if(a>b)(a,b)=(b,a);return copper.Skip(a).Take(b-a+1).ToHashSet(StringComparer.OrdinalIgnoreCase);}
    private static int Index(IReadOnlyList<string> items,string value){for(var i=0;i<items.Count;i++)if(items[i].Equals(value,StringComparison.OrdinalIgnoreCase))return i;return-1;}
    private static double SegmentDistance(PcbTrack a,PcbTrack b)
    {
        static double Cross(double x1,double y1,double x2,double y2,double x3,double y3)=>(x2-x1)*(y3-y1)-(y2-y1)*(x3-x1);var c1=Cross(a.StartX,a.StartY,a.EndX,a.EndY,b.StartX,b.StartY);var c2=Cross(a.StartX,a.StartY,a.EndX,a.EndY,b.EndX,b.EndY);var c3=Cross(b.StartX,b.StartY,b.EndX,b.EndY,a.StartX,a.StartY);var c4=Cross(b.StartX,b.StartY,b.EndX,b.EndY,a.EndX,a.EndY);if(((c1<=0&&c2>=0)||(c1>=0&&c2<=0))&&((c3<=0&&c4>=0)||(c3>=0&&c4<=0)))return 0;
        return Math.Min(Math.Min(PcbGeometry.PointSegmentDistance(a.StartX,a.StartY,b.StartX,b.StartY,b.EndX,b.EndY),PcbGeometry.PointSegmentDistance(a.EndX,a.EndY,b.StartX,b.StartY,b.EndX,b.EndY)),Math.Min(PcbGeometry.PointSegmentDistance(b.StartX,b.StartY,a.StartX,a.StartY,a.EndX,a.EndY),PcbGeometry.PointSegmentDistance(b.EndX,b.EndY,a.StartX,a.StartY,a.EndX,a.EndY)));
    }
    private sealed class UnionSet{private readonly int[] _p;public UnionSet(int count){_p=Enumerable.Range(0,count).ToArray();}public int Find(int x)=>_p[x]==x?x:_p[x]=Find(_p[x]);public void Union(int a,int b){a=Find(a);b=Find(b);if(a!=b)_p[b]=a;}}
}
