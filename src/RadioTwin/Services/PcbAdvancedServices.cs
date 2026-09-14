using System.Diagnostics;
using System.IO;
using RadioTwin.Models;

namespace RadioTwin.Services;

public static class PcbGeometry
{
    public static IReadOnlyList<PcbPoint> ZonePoints(PcbCopperZone zone)=>zone.Points.Count>=3?zone.Points:
    [new(zone.X,zone.Y),new(zone.X+zone.Width,zone.Y),new(zone.X+zone.Width,zone.Y+zone.Height),new(zone.X,zone.Y+zone.Height)];
    public static double Distance(double x1,double y1,double x2,double y2)=>Math.Sqrt(Math.Pow(x2-x1,2)+Math.Pow(y2-y1,2));
    public static double PointSegmentDistance(double px,double py,double ax,double ay,double bx,double by)
    {
        var dx=bx-ax;var dy=by-ay;if(Math.Abs(dx)+Math.Abs(dy)<1e-12)return Distance(px,py,ax,ay);
        var t=Math.Clamp(((px-ax)*dx+(py-ay)*dy)/(dx*dx+dy*dy),0,1);return Distance(px,py,ax+t*dx,ay+t*dy);
    }
}

public sealed class PcbStackupService
{
    public void EnsureDefault(PcbDocument pcb)
    {
        if(pcb.Stackup.Count>0)return;
        pcb.Stackup.Add(new(){Name="F.Cu",Kind="Copper",Order=0,ThicknessMm=.035,Material="Copper"});
        pcb.Stackup.Add(new(){Name="Prepreg 1",Kind="Dielectric",Order=1,ThicknessMm=.20,Material="FR-4",RelativePermittivity=4.2,LossTangent=.018});
        pcb.Stackup.Add(new(){Name="In1.Cu",Kind="Copper",Order=2,ThicknessMm=.035,Material="Copper"});
        pcb.Stackup.Add(new(){Name="Core",Kind="Dielectric",Order=3,ThicknessMm=1.06,Material="FR-4",RelativePermittivity=4.3,LossTangent=.016});
        pcb.Stackup.Add(new(){Name="In2.Cu",Kind="Copper",Order=4,ThicknessMm=.035,Material="Copper"});
        pcb.Stackup.Add(new(){Name="Prepreg 2",Kind="Dielectric",Order=5,ThicknessMm=.20,Material="FR-4",RelativePermittivity=4.2,LossTangent=.018});
        pcb.Stackup.Add(new(){Name="B.Cu",Kind="Copper",Order=6,ThicknessMm=.035,Material="Copper"});
        pcb.Thickness=pcb.Stackup.Sum(x=>x.ThicknessMm);
    }

    public IReadOnlyList<PcbStackupLayer> CopperLayers(PcbDocument pcb)=>pcb.Stackup.Where(x=>x.IsEnabled&&x.Kind=="Copper").OrderBy(x=>x.Order).ToList();

    public PcbStackupLayer AddInternalCopper(PcbDocument pcb)
    {
        EnsureDefault(pcb);var bottom=pcb.Stackup.First(x=>x.Name=="B.Cu");var index=pcb.Stackup.IndexOf(bottom);var number=pcb.Stackup.Count(x=>x.Kind=="Copper"&&x.Name.StartsWith("In",StringComparison.OrdinalIgnoreCase))+1;
        var dielectric=new PcbStackupLayer{Name=$"Prepreg {number+2}",Kind="Dielectric",ThicknessMm=.10,Material="FR-4",RelativePermittivity=4.2,LossTangent=.018};
        var copper=new PcbStackupLayer{Name=$"In{number}.Cu",Kind="Copper",ThicknessMm=.035,Material="Copper"};
        pcb.Stackup.Insert(index,dielectric);pcb.Stackup.Insert(index+1,copper);Reorder(pcb);return copper;
    }

    public bool RemoveLastInternalCopper(PcbDocument pcb)
    {
        var layer=pcb.Stackup.LastOrDefault(x=>x.Kind=="Copper"&&x.Name.StartsWith("In",StringComparison.OrdinalIgnoreCase));if(layer is null)return false;
        var index=pcb.Stackup.IndexOf(layer);pcb.Stackup.Remove(layer);if(index>0&&pcb.Stackup[index-1].Kind=="Dielectric"&&pcb.Stackup[index-1].Name.StartsWith("Prepreg"))pcb.Stackup.RemoveAt(index-1);Reorder(pcb);return true;
    }

    private static void Reorder(PcbDocument pcb){for(var i=0;i<pcb.Stackup.Count;i++)pcb.Stackup[i].Order=i;pcb.Thickness=pcb.Stackup.Sum(x=>x.ThicknessMm);}
}

public sealed record PcbRouteResult(IReadOnlyList<PcbPoint> Points,int ShovedTracks,bool UsedDetour);

public sealed class PcbRouterService
{
    public PcbRouteResult Route(PcbDocument pcb,PcbPoint start,PcbPoint end,string layer,string net,double width,double clearance,double grid,bool pushAndShove)
    {
        var shoved=pushAndShove?ShoveConflicts(pcb,start,end,layer,net,width,clearance):0;
        if(!BlockedSegment(pcb,start,end,layer,net,width,clearance))return new([start,end],shoved,false);
        var path=AStar(pcb,start,end,layer,net,width,clearance,Math.Max(.25,grid));
        return new(path.Count>=2?path:[start,end],shoved,path.Count>=2);
    }

    public (IReadOnlyList<PcbPoint> Positive,IReadOnlyList<PcbPoint> Negative) OffsetPair(IReadOnlyList<PcbPoint> center,double spacing)
    {
        if(center.Count<2)return(center,center);var normals=new (double X,double Y)[center.Count];
        for(var i=0;i<center.Count-1;i++){var dx=center[i+1].X-center[i].X;var dy=center[i+1].Y-center[i].Y;var len=Math.Max(1e-9,Math.Sqrt(dx*dx+dy*dy));var nx=-dy/len;var ny=dx/len;normals[i].X+=nx;normals[i].Y+=ny;normals[i+1].X+=nx;normals[i+1].Y+=ny;}
        var plus=new List<PcbPoint>();var minus=new List<PcbPoint>();for(var i=0;i<center.Count;i++){var n=normals[i];var len=Math.Max(1e-9,Math.Sqrt(n.X*n.X+n.Y*n.Y));var ox=n.X/len*spacing/2;var oy=n.Y/len*spacing/2;plus.Add(new(center[i].X+ox,center[i].Y+oy));minus.Add(new(center[i].X-ox,center[i].Y-oy));}return(plus,minus);
    }

    private static int ShoveConflicts(PcbDocument pcb,PcbPoint a,PcbPoint b,string layer,string net,double width,double clearance)
    {
        var dx=b.X-a.X;var dy=b.Y-a.Y;var len=Math.Max(1e-9,Math.Sqrt(dx*dx+dy*dy));var nx=-dy/len;var ny=dx/len;var moved=0;
        foreach(var track in pcb.Tracks.Where(t=>t.Layer==layer&&!SameNet(t.NetName,net)).ToList())
        {
            var limit=(width+track.Width)/2+clearance;if(SegmentDistance(a.X,a.Y,b.X,b.Y,track.StartX,track.StartY,track.EndX,track.EndY)>=limit)continue;
            var shift=limit+.15;var options=new[]{shift,-shift};var applied=false;
            foreach(var sign in options){var sx=nx*sign;var sy=ny*sign;if(Inside(pcb,track.StartX+sx,track.StartY+sy)&&Inside(pcb,track.EndX+sx,track.EndY+sy)){track.StartX+=sx;track.StartY+=sy;track.EndX+=sx;track.EndY+=sy;applied=true;break;}}
            if(applied)moved++;
        }
        return moved;
    }

    private static List<PcbPoint> AStar(PcbDocument pcb,PcbPoint start,PcbPoint end,string layer,string net,double width,double clearance,double grid)
    {
        var cols=(int)Math.Ceiling(pcb.Width/grid)+1;var rows=(int)Math.Ceiling(pcb.Height/grid)+1;
        (int X,int Y) Node(PcbPoint p)=>((int)Math.Round(p.X/grid),(int)Math.Round(p.Y/grid));PcbPoint Point((int X,int Y)n)=>new(Math.Clamp(n.X*grid,0,pcb.Width),Math.Clamp(n.Y*grid,0,pcb.Height));
        var s=Node(start);var goal=Node(end);var open=new PriorityQueue<(int X,int Y),double>();var came=new Dictionary<(int,int),(int,int)>();var cost=new Dictionary<(int,int),double>{{s,0}};open.Enqueue(s,0);var dirs=new[]{(1,0),(-1,0),(0,1),(0,-1),(1,1),(1,-1),(-1,1),(-1,-1)};
        while(open.Count>0){var current=open.Dequeue();if(current==goal)break;foreach(var d in dirs){var next=(current.X+d.Item1,current.Y+d.Item2);if(next.Item1<0||next.Item2<0||next.Item1>=cols||next.Item2>=rows)continue;var p=Point(next);if(next!=goal&&next!=s&&BlockedPoint(pcb,p,layer,net,width,clearance))continue;var nextCost=cost[current]+(d.Item1==0||d.Item2==0?1:1.414);if(cost.TryGetValue(next,out var old)&&old<=nextCost)continue;cost[next]=nextCost;came[next]=current;var h=Math.Abs(goal.X-next.Item1)+Math.Abs(goal.Y-next.Item2);open.Enqueue(next,nextCost+h);}}
        if(!came.ContainsKey(goal))return[];var nodes=new List<(int X,int Y)>{goal};while(nodes[^1]!=s)nodes.Add(came[nodes[^1]]);nodes.Reverse();var raw=nodes.Select(Point).ToList();raw[0]=start;raw[^1]=end;return Simplify(raw);
    }

    private static List<PcbPoint> Simplify(List<PcbPoint> points){if(points.Count<3)return points;var r=new List<PcbPoint>{points[0]};for(var i=1;i<points.Count-1;i++){var a=r[^1];var b=points[i];var c=points[i+1];if(Math.Abs((b.X-a.X)*(c.Y-b.Y)-(b.Y-a.Y)*(c.X-b.X))>.0001)r.Add(b);}r.Add(points[^1]);return r;}
    private static bool BlockedPoint(PcbDocument pcb,PcbPoint p,string layer,string net,double width,double clearance)
    {
        var radius=width/2+clearance;
        if(pcb.Tracks.Any(t=>t.Layer==layer&&!SameNet(t.NetName,net)&&PcbGeometry.PointSegmentDistance(p.X,p.Y,t.StartX,t.StartY,t.EndX,t.EndY)<radius+t.Width/2))return true;
        if(pcb.Vias.Any(v=>!SameNet(v.NetName,net)&&PcbGeometry.Distance(p.X,p.Y,v.X,v.Y)<radius+v.Diameter/2))return true;
        return pcb.Footprints.SelectMany(f=>f.Pads.Select(pad=>(f,pad,pos:PcbDesignService.PadPosition(f,pad)))).Any(x=>(x.f.Side==layer||x.pad.Drill>0)&&!SameNet(x.pad.NetName,net)&&PcbGeometry.Distance(p.X,p.Y,x.pos.X,x.pos.Y)<radius+Math.Max(x.pad.Width,x.pad.Height)/2);
    }
    private static bool BlockedSegment(PcbDocument pcb,PcbPoint a,PcbPoint b,string layer,string net,double width,double clearance)=>pcb.Tracks.Any(t=>t.Layer==layer&&!SameNet(t.NetName,net)&&SegmentDistance(a.X,a.Y,b.X,b.Y,t.StartX,t.StartY,t.EndX,t.EndY)<(width+t.Width)/2+clearance);
    private static bool SameNet(string a,string b)=>!string.IsNullOrWhiteSpace(a)&&string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
    private static bool Inside(PcbDocument p,double x,double y)=>x>=0&&y>=0&&x<=p.Width&&y<=p.Height;
    private static double SegmentDistance(double ax,double ay,double bx,double by,double cx,double cy,double dx,double dy)
    {
        static double Cross(double x1,double y1,double x2,double y2,double x3,double y3)=>(x2-x1)*(y3-y1)-(y2-y1)*(x3-x1);
        var c1=Cross(ax,ay,bx,by,cx,cy);var c2=Cross(ax,ay,bx,by,dx,dy);var c3=Cross(cx,cy,dx,dy,ax,ay);var c4=Cross(cx,cy,dx,dy,bx,by);if(((c1<=0&&c2>=0)||(c1>=0&&c2<=0))&&((c3<=0&&c4>=0)||(c3>=0&&c4<=0)))return 0;
        return Math.Min(Math.Min(PcbGeometry.PointSegmentDistance(ax,ay,cx,cy,dx,dy),PcbGeometry.PointSegmentDistance(bx,by,cx,cy,dx,dy)),Math.Min(PcbGeometry.PointSegmentDistance(cx,cy,ax,ay,bx,by),PcbGeometry.PointSegmentDistance(dx,dy,ax,ay,bx,by)));
    }
}

public sealed record CamDfmResult(bool Success,bool TimedOut,int ExitCode,string StandardOutput,string StandardError,TimeSpan Duration);

public sealed class CamDfmService
{
    public async Task<CamDfmResult> RunAsync(CamDfmConfiguration configuration,string gerberZip,CancellationToken cancellationToken=default)
    {
        if(OperatingSystem.IsBrowser())throw new PlatformNotSupportedException("Внешнее CAM/DFM-ядро запускается в настольной версии или через будущий сервер расчётов.");
        if(string.IsNullOrWhiteSpace(configuration.ExecutablePath)||!File.Exists(configuration.ExecutablePath))throw new FileNotFoundException("CAM/DFM executable not found.",configuration.ExecutablePath);
        var arguments=configuration.ArgumentsTemplate.Replace("{gerberZip}",gerberZip,StringComparison.OrdinalIgnoreCase);var info=new ProcessStartInfo(configuration.ExecutablePath,arguments){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=string.IsNullOrWhiteSpace(configuration.WorkingDirectory)?Path.GetDirectoryName(configuration.ExecutablePath)!:configuration.WorkingDirectory};
        var watch=Stopwatch.StartNew();using var process=new Process{StartInfo=info};process.Start();var stdout=process.StandardOutput.ReadToEndAsync(cancellationToken);var stderr=process.StandardError.ReadToEndAsync(cancellationToken);using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(configuration.TimeoutSeconds,1,3600)));
        try{await process.WaitForExitAsync(timeout.Token);watch.Stop();return new(process.ExitCode==0,false,process.ExitCode,await stdout,await stderr,watch.Elapsed);}
        catch(OperationCanceledException) when(!cancellationToken.IsCancellationRequested){try{process.Kill(true);}catch{}watch.Stop();return new(false,true,-1,await stdout,await stderr,watch.Elapsed);}
    }
}
