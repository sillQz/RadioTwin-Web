using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record EnclosureTemplate(string Id, string Name, string Description, EnclosureStyle Style,
    EnclosureMaterial Material, double Width, double Depth, double Height, double Wall, double CornerRadius,
    double VentArea, string ColorHex)
{
    public override string ToString() => $"{Name} · {Width:F0}×{Depth:F0}×{Height:F0}";
}

public sealed class EnclosureDesignService
{
    public IReadOnlyList<EnclosureTemplate> Templates { get; } =
    [
        new("desktop","Настольный ABS","Компактный корпус для лабораторных устройств",EnclosureStyle.Desktop,
            EnclosureMaterial.Abs,120,85,36,2.5,8,160,"#4F6475"),
        new("instrument","Приборный алюминиевый","Экран и разъёмы на передней панели",EnclosureStyle.Instrument,
            EnclosureMaterial.Aluminum,160,110,46,2,4,260,"#748A99"),
        new("rugged","Герметичный промышленный","Утолщённые стенки, вентиляция закрыта",EnclosureStyle.Rugged,
            EnclosureMaterial.Polycarbonate,145,105,52,3.2,10,0,"#354B42"),
        new("handheld","Ручной контроллер","Эргономичный компактный корпус",EnclosureStyle.Handheld,
            EnclosureMaterial.Abs,96,58,25,2.2,12,45,"#425B75"),
        new("wall","Настенный модуль","Корпус автоматики с крепёжными стойками",EnclosureStyle.WallMount,
            EnclosureMaterial.Polycarbonate,130,95,42,2.8,6,80,"#68776F")
    ];

    public void ApplyTemplate(EnclosureTemplate template, Assembly3DDocument assembly, PcbDocument pcb)
    {
        var box=assembly.Enclosure;
        box.Name=template.Name;box.Style=template.Style;box.Material=template.Material;
        box.Width=Math.Max(template.Width,pcb.Width+14);box.Depth=Math.Max(template.Depth,pcb.Height+14);
        box.Height=template.Height;box.Wall=template.Wall;box.CornerRadius=template.CornerRadius;
        box.VentArea=template.VentArea;box.ColorHex=template.ColorHex;box.ShowLid=true;box.ExplodedView=false;
        assembly.BoardElevation=Math.Max(template.Wall+4,7);
        CreateCornerStandoffs(assembly,pcb);
        assembly.Cutouts.Clear();
        if(template.Style==EnclosureStyle.Instrument)
        {
            assembly.Cutouts.Add(new(){Name="Дисплей",Face=EnclosureFace.Front,X=0,Z=24,Width=58,Height=18});
            assembly.Cutouts.Add(new(){Name="Питание",Face=EnclosureFace.Back,X=-35,Z=16,Width=12,Height=9});
        }
        else if(template.Style==EnclosureStyle.Handheld)
            assembly.Cutouts.Add(new(){Name="USB-C",Face=EnclosureFace.Bottom,X=0,Z=0,Width=10,Height=4});
        else if(template.Style==EnclosureStyle.WallMount)
            assembly.Cutouts.Add(new(){Name="Кабельный ввод",Face=EnclosureFace.Bottom,Shape=EnclosureCutoutShape.Circle,X=0,Diameter=12});
    }

    public void FitToBoard(Assembly3DDocument assembly,PcbDocument pcb,double clearance=8,double height=34)
    {
        var box=assembly.Enclosure;box.Name="Корпус по плате";box.Style=EnclosureStyle.Custom;
        box.Width=Math.Max(30,pcb.Width+clearance*2);box.Depth=Math.Max(30,pcb.Height+clearance*2);
        var tallest=pcb.Footprints.Select(AssemblyEngineeringService.ComponentSize).Select(x=>x.Z).DefaultIfEmpty(4).Max();
        box.Height=Math.Max(height,assembly.BoardElevation+pcb.Thickness+tallest+box.Wall+3);
        CreateCornerStandoffs(assembly,pcb);
    }

    public void CreateCornerStandoffs(Assembly3DDocument assembly,PcbDocument pcb)
    {
        assembly.Standoffs.Clear();
        var x=Math.Max(3,pcb.Width/2-4);var y=Math.Max(3,pcb.Height/2-4);
        foreach(var point in new[]{(-x,-y),(x,-y),(x,y),(-x,y)})
            assembly.Standoffs.Add(new(){X=point.Item1,Y=point.Item2,Height=Math.Max(3,assembly.BoardElevation-assembly.Enclosure.Wall)});
    }

    public IReadOnlyList<string> Validate(Assembly3DDocument assembly,PcbDocument pcb)
    {
        var box=assembly.Enclosure;var issues=new List<string>();
        if(box.Width<pcb.Width+2*Math.Abs(box.BoardOffsetX)+2)issues.Add("Плата пересекает боковые стенки.");
        if(box.Depth<pcb.Height+2*Math.Abs(box.BoardOffsetY)+2)issues.Add("Плата пересекает переднюю или заднюю стенку.");
        if(box.Wall<1)issues.Add("Толщина стенки меньше 1 мм.");
        if(box.Height<=assembly.BoardElevation+pcb.Thickness+2)issues.Add("Недостаточная высота над платой.");
        if(box.CornerRadius>Math.Min(box.Width,box.Depth)/4)issues.Add("Радиус скругления слишком велик.");
        foreach(var cutout in assembly.Cutouts)
            if(cutout.Width<=0||cutout.Height<=0||cutout.Diameter<=0)issues.Add($"Некорректный вырез: {cutout.Name}.");
        if(assembly.SceneObjects.Count(x=>x.IsVisible&&x.ReplacesParametricEnclosure)>1)
            issues.Add("Одновременно активны несколько mesh-корпусов.");
        foreach(var value in assembly.SceneObjects.Where(x=>x.IsVisible))
        {
            if(value.ScaleX==0||value.ScaleY==0||value.ScaleZ==0)
                issues.Add($"{value.Name}: масштаб не должен быть нулевым.");
            if(!double.IsFinite(value.X)||!double.IsFinite(value.Y)||!double.IsFinite(value.Z))
                issues.Add($"{value.Name}: transform содержит недопустимое значение.");
            if(value.Z-value.SizeZ*value.ScaleZ/2<-.01&&value.Role!=SceneObjectRole.Reference)
                issues.Add($"{value.Name}: объект пересекает базовую плоскость Z=0.");
            if(value.Kind==ScenePrimitiveKind.ImportedMesh&&value.TriangleCount==0)
                issues.Add($"{value.Name}: импортированная модель не содержит полигонов.");
            if(value.Role==SceneObjectRole.Component&&!pcb.Footprints.Any(x=>x.Id==value.LinkedFootprintId))
                issues.Add($"{value.Name}: потеряна связь с footprint.");
        }
        return issues;
    }
}
