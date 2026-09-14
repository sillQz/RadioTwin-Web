using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record SceneMesh(IReadOnlyList<ScenePoint3D> Vertices, IReadOnlyList<int> Indices);

/// <summary>Shared local mesh and transform conventions for the viewport and exporters.</summary>
public static class SceneGeometryService
{
    public static ScenePoint3D Transform(AssemblySceneObject value, ScenePoint3D source)
    {
        var x = source.X * value.ScaleX; var y = source.Y * value.ScaleY; var z = source.Z * value.ScaleZ;
        var rx = value.RotationX * Math.PI / 180; var ry = value.RotationY * Math.PI / 180;
        var rz = value.RotationZ * Math.PI / 180;
        (y, z) = (y * Math.Cos(rx) - z * Math.Sin(rx), y * Math.Sin(rx) + z * Math.Cos(rx));
        (x, z) = (x * Math.Cos(ry) + z * Math.Sin(ry), -x * Math.Sin(ry) + z * Math.Cos(ry));
        (x, y) = (x * Math.Cos(rz) - y * Math.Sin(rz), x * Math.Sin(rz) + y * Math.Cos(rz));
        return new(x + value.X, y + value.Y, z + value.Z);
    }

    public static SceneMesh Mesh(AssemblySceneObject value)
    {
        if (value.Kind == ScenePrimitiveKind.ImportedMesh) return new(value.Vertices, value.TriangleIndices);
        var v = new List<ScenePoint3D>(); var t = new List<int>();
        var sx = value.SizeX / 2; var sy = value.SizeY / 2; var sz = value.SizeZ / 2;
        if (value.Kind == ScenePrimitiveKind.Cylinder)
        {
            const int n = 32;
            for (var layer = 0; layer < 2; layer++)
                for (var i = 0; i < n; i++) v.Add(new(Math.Cos(i * 2 * Math.PI / n) * sx,
                    Math.Sin(i * 2 * Math.PI / n) * sy, layer == 0 ? -sz : sz));
            v.Add(new(0, 0, -sz)); v.Add(new(0, 0, sz));
            for (var i = 0; i < n; i++) { var j = (i + 1) % n; t.AddRange([i,j,n+j,i,n+j,n+i,2*n,j,i,2*n+1,n+i,n+j]); }
        }
        else if (value.Kind == ScenePrimitiveKind.Sphere)
        {
            const int slices = 24, rings = 12;
            v.Add(new(0, 0, sz));
            for (var r = 1; r < rings; r++) for (var s = 0; s < slices; s++)
            { var phi = Math.PI*r/rings; var theta=2*Math.PI*s/slices; v.Add(new(sx*Math.Sin(phi)*Math.Cos(theta),sy*Math.Sin(phi)*Math.Sin(theta),sz*Math.Cos(phi))); }
            var bottom = v.Count; v.Add(new(0,0,-sz));
            for (var s=0;s<slices;s++)
            {
                var next=(s+1)%slices; t.AddRange([0,1+s,1+next]);
                for (var r=0;r<rings-2;r++) { var a=1+r*slices+s; var b=1+r*slices+next; t.AddRange([a,a+slices,b+slices,a,b+slices,b]); }
                t.AddRange([bottom,1+(rings-2)*slices+next,1+(rings-2)*slices+s]);
            }
        }
        else
        {
            v.AddRange([new(-sx,-sy,-sz),new(sx,-sy,-sz),new(sx,sy,-sz),new(-sx,sy,-sz),new(-sx,-sy,sz),new(sx,-sy,sz),new(sx,sy,sz),new(-sx,sy,sz)]);
            t.AddRange([0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,2,3,7,2,7,6,3,0,4,3,4,7]);
        }
        return new(v,t);
    }

    public static (ScenePoint3D Min, ScenePoint3D Max) Bounds(AssemblySceneObject value)
    {
        var points=Mesh(value).Vertices.Select(p=>Transform(value,p)).ToList();
        if(points.Count==0) return(new(value.X,value.Y,value.Z),new(value.X,value.Y,value.Z));
        return(new(points.Min(p=>p.X),points.Min(p=>p.Y),points.Min(p=>p.Z)),new(points.Max(p=>p.X),points.Max(p=>p.Y),points.Max(p=>p.Z)));
    }
}
