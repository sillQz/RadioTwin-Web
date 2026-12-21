using System.Globalization;
using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

/// <summary>Deterministic visual packages. These are dimensional estimates unless explicit body dimensions are supplied.</summary>
public sealed class ComponentModel3DService
{
    public static string KindName(ComponentPackageKind kind)=>kind switch
    {
        ComponentPackageKind.Auto=>"Автоматически",
        ComponentPackageKind.ChipResistor=>"Чип-резистор",ComponentPackageKind.CeramicCapacitor=>"Керамический конденсатор",
        ComponentPackageKind.ElectrolyticCapacitor=>"Электролитический конденсатор",ComponentPackageKind.IntegratedCircuit=>"Микросхема",
        ComponentPackageKind.Transistor=>"Транзистор",ComponentPackageKind.Diode=>"Диод",ComponentPackageKind.Inductor=>"Катушка",
        ComponentPackageKind.Connector=>"Разъём",ComponentPackageKind.Crystal=>"Кварцевый резонатор",_=>"Универсальный корпус"
    };
    public static Component3DProfile Profile(PcbFootprint footprint)
    {
        var p = footprint.Package3D ?? new();
        var name = footprint.Name.ToUpperInvariant(); var reference = footprint.Reference.ToUpperInvariant();
        var kind = p.Kind;
        if (kind == ComponentPackageKind.Auto)
            kind = name.Contains("CRYSTAL") || reference.StartsWith("Y") ? ComponentPackageKind.Crystal
                : name.Contains("CONNECTOR") || name.Contains("PINHEADER") || reference.StartsWith("J") ? ComponentPackageKind.Connector
                : name.Contains("CP_") || name.Contains("POLAR") || name.Contains("ELECTROLYT") ? ComponentPackageKind.ElectrolyticCapacitor
                : reference.StartsWith("R") ? ComponentPackageKind.ChipResistor
                : reference.StartsWith("C") ? ComponentPackageKind.CeramicCapacitor
                : reference.StartsWith("U") ? ComponentPackageKind.IntegratedCircuit
                : reference.StartsWith("Q") ? ComponentPackageKind.Transistor
                : reference.StartsWith("D") ? ComponentPackageKind.Diode
                : reference.StartsWith("L") ? ComponentPackageKind.Inductor : ComponentPackageKind.Generic;
        var pads=footprint.Pads.Where(ValidPad).ToList();
        var spanX=pads.Count==0?5:Math.Max(.5,pads.Max(x=>x.OffsetX+x.Width/2)-pads.Min(x=>x.OffsetX-x.Width/2));
        var spanY=pads.Count==0?3:Math.Max(.5,pads.Max(x=>x.OffsetY+x.Height/2)-pads.Min(x=>x.OffsetY-x.Height/2));
        var length=Math.Max(.6,spanX*.65); var width=Math.Max(.4,spanY*.65); var height=1.2;
        var color="#303944";
        switch(kind)
        {
            case ComponentPackageKind.ChipResistor: height=.55; color="#343A42"; break;
            case ComponentPackageKind.CeramicCapacitor: height=.9; color="#C5A079"; break;
            case ComponentPackageKind.ElectrolyticCapacitor: length=width=Math.Max(4,Math.Max(spanX,spanY));height=length*1.5;color="#344E68";break;
            case ComponentPackageKind.IntegratedCircuit: length=Math.Max(2,spanX*.7);width=Math.Max(2,spanY*.7);height=1.6;break;
            case ComponentPackageKind.Transistor: height=1.3;break;
            case ComponentPackageKind.Diode: height=1;break;
            case ComponentPackageKind.Inductor: length=width=Math.Max(3,Math.Max(spanX,spanY)*.8);height=3;color="#515A60";break;
            case ComponentPackageKind.Connector: length=Math.Max(3,spanX);width=Math.Max(2.5,spanY);height=3;color="#263137";break;
            case ComponentPackageKind.Crystal: height=1.6;color="#B9C2C8";break;
        }
        if(kind is ComponentPackageKind.ChipResistor or ComponentPackageKind.CeramicCapacitor)
        {
            foreach(var item in new[]{("0201",.6,.3,.3),("0402",1.0,.5,.4),("0603",1.6,.8,.55),("0805",2.0,1.25,.65),("1206",3.2,1.6,.8),("1210",3.2,2.5,1.0),("2512",6.3,3.2,.9)})
                if(name.Contains(item.Item1)){length=item.Item2;width=item.Item3;height=item.Item4;break;}
        }
        static bool Positive(double v)=>double.IsFinite(v)&&v>0;
        return new(kind,Positive(p.BodyLength)?Math.Clamp(p.BodyLength,.05,1000):length,
            Positive(p.BodyWidth)?Math.Clamp(p.BodyWidth,.05,1000):width,
            Positive(p.BodyHeight)?Math.Clamp(p.BodyHeight,.05,1000):height,
            double.IsFinite(p.Standoff)?Math.Clamp(p.Standoff,0,100):.15,
            ValidColor(p.BodyColor)?p.BodyColor:color,Positive(p.BodyLength)&&Positive(p.BodyWidth)&&Positive(p.BodyHeight));
    }

    public static bool ValidColor(string color)=>color.Length==7&&color[0]=='#'&&int.TryParse(color.AsSpan(1),NumberStyles.HexNumber,CultureInfo.InvariantCulture,out _);
    private static bool ValidPad(PcbPad p)=>new[]{p.OffsetX,p.OffsetY,p.Width,p.Height,p.Drill}.All(double.IsFinite)&&p.Width>0&&p.Height>0&&p.Drill>=0;

    public void Synchronize(PcbDocument pcb, Assembly3DDocument assembly)
    {
        var active=pcb.Footprints.Where(f=>!f.IsOrphaned&&f.IsFitted).ToDictionary(f=>f.Id);
        foreach(var stale in assembly.SceneObjects.Where(x=>!string.IsNullOrEmpty(x.LinkedFootprintId)&&!active.ContainsKey(x.LinkedFootprintId)).ToList()) assembly.SceneObjects.Remove(stale);
        foreach(var f in active.Values)
        {
            var models=assembly.SceneObjects.Where(x=>x.LinkedFootprintId==f.Id).ToList();
            var model=models.FirstOrDefault(x=>!x.IsGeneratedComponent)??models.FirstOrDefault();
            foreach(var duplicate in models.Where(x=>x!=model)) assembly.SceneObjects.Remove(duplicate);
            var signature=JsonSerializer.Serialize(new{GeometryVersion=2,f.Name,f.Reference,f.Package3D,f.Pads});
            if(model is null || (model.IsGeneratedComponent&&model.GeometrySignature!=signature))
            {
                var generated=Build(f); generated.GeometrySignature=signature;
                if(model is not null){generated.Id=model.Id;generated.IsVisible=model.IsVisible;assembly.SceneObjects.Remove(model);}
                model=generated;assembly.SceneObjects.Add(model);
            }
            Place(model,f,pcb,assembly);
        }
    }

    public static void Place(AssemblySceneObject model,PcbFootprint f,PcbDocument pcb,Assembly3DDocument assembly)
    {
        model.X=assembly.Enclosure.BoardOffsetX+f.X-pcb.Width/2;
        model.Y=assembly.Enclosure.BoardOffsetY+f.Y-pcb.Height/2;
        model.RotationX=0; model.RotationY=0; model.RotationZ=f.Rotation;
        // Footprint XY is already in board coordinates on both faces: invert Z only, never mirror pad XY.
        var bottom=f.Side.Equals("B.Cu",StringComparison.OrdinalIgnoreCase);
        model.ScaleZ=(bottom?-1:1)*Math.Abs(model.ScaleZ);
        var datum=model.IsGeneratedComponent?0:model.SizeZ*Math.Abs(model.ScaleZ)/2;
        model.Z=assembly.BoardElevation+(bottom?-1:1)*(pcb.Thickness/2+datum);
        model.IsLocked=true;
    }

    public AssemblySceneObject Build(PcbFootprint footprint)
    {
        var p=Profile(footprint);
        var model=new AssemblySceneObject{Name=$"{footprint.Reference} · {KindName(p.Kind)}",Kind=ScenePrimitiveKind.ImportedMesh,
            Role=SceneObjectRole.Component,LinkedFootprintId=footprint.Id,IsGeneratedComponent=true,IsLocked=true,
            SourceFormat="PARAMETRIC",ColorHex=p.Color,ModelQuality=p.DimensionsSpecified?"Параметрическая: размеры пользователя":"Приближённая: размеры по footprint"};
        var cx=footprint.Pads.Where(ValidPad).Select(x=>x.OffsetX).DefaultIfEmpty(0).Average();
        var cy=footprint.Pads.Where(ValidPad).Select(x=>x.OffsetY).DefaultIfEmpty(0).Average();
        void Part(string color,double x,double y,double z,double sx,double sy,double sz,ScenePrimitiveKind kind=ScenePrimitiveKind.Box)
        {
            var part=new AssemblySceneObject{Kind=kind,X=x,Y=y,Z=z,SizeX=sx,SizeY=sy,SizeZ=sz};
            var mesh=SceneGeometryService.Mesh(part);var offset=model.Vertices.Count;
            model.Vertices.AddRange(mesh.Vertices.Select(v=>SceneGeometryService.Transform(part,v)));
            model.TriangleIndices.AddRange(mesh.Indices.Select(i=>i+offset));
            model.TriangleColors.AddRange(Enumerable.Repeat(color,mesh.Indices.Count/3));
        }
        void BeveledBody()
        {
            var bevel = Math.Min(.24, Math.Min(p.Length, Math.Min(p.Width, p.Height)) * .16);
            var offset = model.Vertices.Count;
            foreach (var (inset, height) in new[]
                     {
                         (bevel, p.Standoff), (0d, p.Standoff + bevel),
                         (0d, p.Standoff + p.Height - bevel), (bevel, p.Standoff + p.Height)
                     })
            {
                var x = p.Length / 2 - inset;
                var y = p.Width / 2 - inset;
                var corner = Math.Min(bevel, Math.Min(x, y) * .5);
                model.Vertices.AddRange(new (double X, double Y)[]
                {
                    (-x + corner, -y), (x - corner, -y), (x, -y + corner), (x, y - corner),
                    (x - corner, y), (-x + corner, y), (-x, y - corner), (-x, -y + corner)
                }.Select(point => new ScenePoint3D(cx + point.X, cy + point.Y, height)));
            }
            void Face(int a, int b, int c)
            {
                model.TriangleIndices.AddRange([offset + a, offset + b, offset + c]);
                model.TriangleColors.Add(p.Color);
            }
            for (var layer = 0; layer < 3; layer++)
                for (var i = 0; i < 8; i++)
                {
                    var a = layer * 8 + i;
                    var b = layer * 8 + (i + 1) % 8;
                    Face(a, b, b + 8);
                    Face(a, b + 8, a + 8);
                }
            for (var i = 1; i < 7; i++)
            {
                Face(0, i + 1, i);
                Face(24, 24 + i, 25 + i);
            }
        }
        var z=p.Standoff+p.Height/2;
        var round=p.Kind==ComponentPackageKind.ElectrolyticCapacitor;
        if (round) Part(p.Color,cx,cy,z,p.Length,p.Width,p.Height,ScenePrimitiveKind.Cylinder);
        else BeveledBody();
        if (p.Kind is ComponentPackageKind.ChipResistor or ComponentPackageKind.CeramicCapacitor)
        {
            var capLength = p.Length * .2;
            foreach (var side in new[] { -1, 1 })
                Part("#BEC6CB", cx + side * (p.Length - capLength) / 2, cy, z,
                    capLength, p.Width, p.Height);
        }
        if(round)
        {
            Part("#CAD1D6",cx,cy,p.Standoff+p.Height+.04,p.Length*.92,p.Width*.92,.08,ScenePrimitiveKind.Cylinder);
            Part("#727E86",cx,cy,p.Standoff+p.Height+.085,p.Length*.7,.08,.012);
            Part("#727E86",cx,cy,p.Standoff+p.Height+.085,.08,p.Width*.7,.012);
            Part("#CFD5D4",cx-p.Length*.45,cy,z,p.Length*.1,p.Width*.12,p.Height*.85);
        }
        else if(p.Kind is ComponentPackageKind.IntegratedCircuit or ComponentPackageKind.Transistor)
            Part("#D4D8D4",cx-p.Length*.3,cy-p.Width*.3,p.Standoff+p.Height+.015,
                Math.Min(.45,p.Length*.12),Math.Min(.45,p.Width*.12),.03,ScenePrimitiveKind.Cylinder);
        else if (p.Kind == ComponentPackageKind.Diode)
        {
            var cathode = footprint.Pads.FirstOrDefault(pad => ValidPad(pad) && string.Equals(pad.Number, "K", StringComparison.OrdinalIgnoreCase))
                          ?? footprint.Pads.FirstOrDefault(pad => ValidPad(pad) && pad.Number == "2");
            var dx = cathode is null ? -1 : cathode.OffsetX - cx;
            var dy = cathode is null ? 0 : cathode.OffsetY - cy;
            if (Math.Abs(dx) >= Math.Abs(dy))
                Part("#BCC6CB", cx + Math.Sign(dx) * p.Length * .29, cy, p.Standoff + p.Height + .015,
                    p.Length * .13, p.Width * .75, .03);
            else
                Part("#BCC6CB", cx, cy + Math.Sign(dy) * p.Width * .29, p.Standoff + p.Height + .015,
                    p.Length * .75, p.Width * .13, .03);
        }
        else if(p.Kind==ComponentPackageKind.ChipResistor)
            Part("#E2E2D9",cx,cy,p.Standoff+p.Height+.01,p.Length*.26,p.Width*.14,.02);
        else if(p.Kind==ComponentPackageKind.Inductor)
            for(var i=-2;i<=2;i++) Part("#BD7842",cx+i*p.Length/7,cy,p.Standoff+p.Height+.03,p.Length*.065,p.Width*.8,.06);

        foreach(var pad in footprint.Pads.Where(ValidPad))
        {
            var px=pad.OffsetX;var py=pad.OffsetY;
            if(pad.Drill>0)
            {
                var diameter=Math.Max(.1,Math.Min(pad.Drill*.7,.8));
                Part("#C8CCD0",px,py,(p.Standoff-2)/2,diameter,diameter,p.Standoff+2,ScenePrimitiveKind.Cylinder);
            }
            else
            {
                Part("#C8CCD0",px,py,.055,Math.Min(pad.Width,.9),Math.Min(pad.Height,.9),.11);
                var bx=Math.Clamp(px,cx-p.Length*.48,cx+p.Length*.48);
                var by=Math.Clamp(py,cy-p.Width*.48,cy+p.Width*.48);
                var h=Math.Max(.08,p.Standoff+Math.Min(.3,p.Height*.2));
                Part("#AAB4BE",(px+bx)/2,(py+by)/2,h/2,
                    Math.Abs(px-bx)+Math.Min(pad.Width*.6,.4),Math.Abs(py-by)+Math.Min(pad.Height*.6,.4),h);
            }
            if(p.Kind==ComponentPackageKind.Connector)
                Part("#DBB356",px,py,p.Standoff+p.Height+1.2,.55,.55,2.4);
        }
        var bounds=SceneGeometryService.Bounds(model);
        model.SizeX=bounds.Max.X-bounds.Min.X;model.SizeY=bounds.Max.Y-bounds.Min.Y;model.SizeZ=bounds.Max.Z-bounds.Min.Z;
        return model;
    }

    public IReadOnlyList<string> Audit(PcbDocument pcb,Assembly3DDocument assembly)
    {
        var issues=new List<string>();var c=assembly.Enclosure;
        var fitted=pcb.Footprints.Where(f=>f.IsFitted&&!f.IsOrphaned).ToList();
        var bounds=new List<(string Reference,ScenePoint3D Min,ScenePoint3D Max)>();
        foreach(var f in fitted)
        {
            var model=assembly.SceneObjects.FirstOrDefault(x=>x.LinkedFootprintId==f.Id);
            if(model is null){issues.Add($"{f.Reference}: отсутствует 3D-модель.");continue;}
            if(!model.IsVisible)issues.Add($"{f.Reference}: модель скрыта.");
            if(model.IsGeneratedComponent&&!Profile(f).DimensionsSpecified)issues.Add($"{f.Reference}: проверьте размеры корпуса по документации компонента.");
            if(f.Pads.Any(p=>!ValidPad(p)))issues.Add($"{f.Reference}: недопустимые параметры площадки; вывод пропущен.");
            if(!string.IsNullOrWhiteSpace(model.ImportWarning))issues.Add($"{f.Reference}: {model.ImportWarning}");
            var b=SceneGeometryService.Bounds(model);
            if(b.Min.X < -c.Width/2+c.Wall || b.Max.X > c.Width/2-c.Wall || b.Min.Y < -c.Depth/2+c.Wall || b.Max.Y > c.Depth/2-c.Wall || b.Min.Z<c.Wall || b.Max.Z>c.Height-c.Wall/2)
                issues.Add($"{f.Reference}: габарит модели пересекает внутреннюю границу корпуса.");
            bounds.Add((f.Reference,b.Min,b.Max));
        }
        for(var i=0;i<bounds.Count;i++)for(var j=i+1;j<bounds.Count;j++)
        {
            var a=bounds[i];var b=bounds[j];
            if(Math.Min(a.Max.X,b.Max.X)-Math.Max(a.Min.X,b.Min.X)>.05 && Math.Min(a.Max.Y,b.Max.Y)-Math.Max(a.Min.Y,b.Min.Y)>.05 && Math.Min(a.Max.Z,b.Max.Z)-Math.Max(a.Min.Z,b.Min.Z)>.05)
                issues.Add($"{a.Reference} / {b.Reference}: пересечение габаритов; проверьте геометрию.");
        }
        return issues;
    }
}
