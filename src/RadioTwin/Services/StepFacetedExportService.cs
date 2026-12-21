using System.Globalization;
using System.IO;
using System.Text;
using RadioTwin.Models;

namespace RadioTwin.Services;

/// <summary>Writes an ISO-10303-21 faceted B-Rep assembly using closed box shells.</summary>
public sealed class StepFacetedExportService
{
    public async Task ExportAsync(string path,PcbDocument pcb,Assembly3DDocument assembly,CancellationToken cancellationToken=default)
    {
        await new AssemblySceneService().SynchronizeComponentModelsAsync(pcb,assembly,cancellationToken);
        var writer=new StepWriter();
        foreach(var value in AssemblyGeometryService.Objects(pcb,assembly,true))
        {
            var mesh=SceneGeometryService.Mesh(value);
            var points=mesh.Vertices.Select(v=>SceneGeometryService.Transform(value,v)).Select(p=>(p.X,p.Y,p.Z)).ToList();
            var faces=new List<int[]>();
            for(var i=0;i+2<mesh.Indices.Count;i+=3)
            {
                var a=mesh.Indices[i];var b=mesh.Indices[i+1];var c=mesh.Indices[i+2];
                if(value.ScaleX*value.ScaleY*value.ScaleZ<0)(b,c)=(c,b);
                faces.Add([a,b,c]);
            }
            writer.Mesh(value.Name,points,faces);
        }
        await File.WriteAllTextAsync(path,writer.Build(),new UTF8Encoding(false),cancellationToken);
    }
    private sealed class StepWriter
    {
        private readonly List<string> _data=[];private readonly List<int> _breps=[];
        private int Add(string entity){_data.Add(entity);return _data.Count;}
        public void Box(string name,double cx,double cy,double cz,double sx,double sy,double sz)
        {
            var v=new[]{(cx-sx/2,cy-sy/2,cz-sz/2),(cx+sx/2,cy-sy/2,cz-sz/2),(cx+sx/2,cy+sy/2,cz-sz/2),(cx-sx/2,cy+sy/2,cz-sz/2),(cx-sx/2,cy-sy/2,cz+sz/2),(cx+sx/2,cy-sy/2,cz+sz/2),(cx+sx/2,cy+sy/2,cz+sz/2),(cx-sx/2,cy+sy/2,cz+sz/2)};
            var p=v.Select(x=>Add($"CARTESIAN_POINT('',({F(x.Item1)},{F(x.Item2)},{F(x.Item3)}))")).ToArray();
            int[][] sides=[[0,3,2,1],[4,5,6,7],[0,1,5,4],[1,2,6,5],[2,3,7,6],[3,0,4,7]];var faces=new List<int>();
            foreach(var side in sides){var loop=Add($"POLY_LOOP('',({string.Join(',',side.Select(i=>$"#{p[i]}"))}))");var bound=Add($"FACE_OUTER_BOUND('',#{loop},.T.)");faces.Add(Add($"FACE('',(#{bound}))"));}
            var shell=Add($"CLOSED_SHELL('',({string.Join(',',faces.Select(i=>$"#{i}"))}))");_breps.Add(Add($"FACETED_BREP('{Escape(name)}',#{shell})"));
        }
        public void Mesh(string name,IReadOnlyList<(double X,double Y,double Z)> vertices,
            IReadOnlyList<int[]> triangles)
        {
            // A component can contain independent closed bodies (body, pins, markings).
            // Export each connected shell separately; do not label an open imported mesh as a solid.
            var parent=Enumerable.Range(0,vertices.Count).ToArray();
            int Root(int i){while(parent[i]!=i){parent[i]=parent[parent[i]];i=parent[i];}return i;}
            var valid=triangles.Where(t=>t.Length==3&&t.All(i=>i>=0&&i<vertices.Count)&&t.Distinct().Count()==3).ToList();
            foreach(var t in valid){parent[Root(t[1])]=Root(t[0]);parent[Root(t[2])]=Root(t[0]);}
            var groups=valid.GroupBy(t=>Root(t[0])).ToList();
            var part=0;
            foreach(var group in groups)Shell(groups.Count==1?name:$"{name} part {++part}",vertices,group.ToList());
        }
        private void Shell(string name,IReadOnlyList<(double X,double Y,double Z)> vertices,IReadOnlyList<int[]> triangles)
        {
            var edges=new Dictionary<(int,int),int>();
            foreach(var t in triangles)foreach(var edge in new[]{(t[0],t[1]),(t[1],t[2]),(t[2],t[0])})edges[edge]=edges.GetValueOrDefault(edge)+1;
            var closed=edges.All(e=>e.Value==1&&edges.GetValueOrDefault((e.Key.Item2,e.Key.Item1))==1);
            var points = triangles.SelectMany(x => x).Distinct().ToDictionary(i => i, i =>
            {
                var vertex = vertices[i];
                return Add($"CARTESIAN_POINT('',({F(vertex.X)},{F(vertex.Y)},{F(vertex.Z)}))");
            });
            var faces=new List<int>();
            foreach(var triangle in triangles)
            {
                if(triangle.Length<3)continue;
                var loop=Add($"POLY_LOOP('',({string.Join(',',triangle.Select(i=>$"#{points[i]}"))}))");
                var bound=Add($"FACE_OUTER_BOUND('',#{loop},.T.)");
                faces.Add(Add($"FACE('',(#{bound}))"));
            }
            if(faces.Count==0)return;
            var shell=Add($"{(closed?"CLOSED_SHELL":"OPEN_SHELL")}('',({string.Join(',',faces.Select(i=>$"#{i}"))}))");
            _breps.Add(Add(closed?$"FACETED_BREP('{Escape(name)}',#{shell})":$"SHELL_BASED_SURFACE_MODEL('{Escape(name)}',(#{shell}))"));
        }
        public string Build()
        {
            var sb=new StringBuilder("ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('RadioTwin faceted B-Rep assembly'),'2;1');\nFILE_NAME('RadioTwin.step','");sb.Append(DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss",CultureInfo.InvariantCulture));sb.Append("',('RadioTwin'),('RadioTwin'),'RadioTwin 0.22.0','RadioTwin','');\nFILE_SCHEMA(('CONFIG_CONTROL_DESIGN'));\nENDSEC;\nDATA;\n");
            for(var i=0;i<_data.Count;i++)sb.Append('#').Append(i+1).Append('=').Append(_data[i]).AppendLine(";");
            sb.AppendLine("ENDSEC;\nEND-ISO-10303-21;");return sb.ToString();
        }
        private static string F(double v)=>v.ToString("0.######",CultureInfo.InvariantCulture);
        private static string Escape(string v)=>v.Replace("'","''");
    }
}
