using System.Collections.ObjectModel;
using System.Text.Json.Serialization;

namespace RadioTwin.Models;

public sealed class PcbPad
{
    public string Number { get; set; } = "1";
    public double OffsetX { get; set; }
    public double OffsetY { get; set; }
    public double Width { get; set; } = 1.8;
    public double Height { get; set; } = 1.8;
    public double Drill { get; set; }
    public string Shape { get; set; } = "RoundRect";
    public string NetName { get; set; } = "";
}

public sealed class PcbFootprint : ObservableObject
{
    private double _x;
    private double _y;
    private double _rotation;
    private bool _isSelected;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string SchematicComponentId { get; set; } = "";
    public string Reference { get; set; } = "U1";
    public string Name { get; set; } = "Generic";
    public string Side { get; set; } = "F.Cu";
      public bool IsOrphaned { get; set; }
      public bool IsFitted { get; set; } = true;
      public string Model3DPath { get; set; } = "";
    public ComponentPackage3D Package3D { get; set; } = new();
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double Rotation { get => _rotation; set => Set(ref _rotation, value); }
    [JsonIgnore] public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public List<PcbPad> Pads { get; set; } = [];
    public override string ToString() => Reference;
}

public sealed class PcbTrack
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double StartX { get; set; }
    public double StartY { get; set; }
    public double EndX { get; set; }
    public double EndY { get; set; }
    public double Width { get; set; } = .25;
    public string Layer { get; set; } = "F.Cu";
    public string NetName { get; set; } = "";
    public string DifferentialPairId { get; set; } = "";
    public string PairPolarity { get; set; } = "";
    public string StartFootprintId { get; set; } = "";
    public string StartPadNumber { get; set; } = "";
    public string EndFootprintId { get; set; } = "";
    public string EndPadNumber { get; set; } = "";
}

public sealed class PcbVia
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double X { get; set; }
    public double Y { get; set; }
    public double Diameter { get; set; } = .8;
    public double Drill { get; set; } = .4;
    public string NetName { get; set; } = "";
    public string StartLayer { get; set; } = "F.Cu";
    public string EndLayer { get; set; } = "B.Cu";
}

public sealed class PcbPoint
{
    public double X { get; set; }
    public double Y { get; set; }
    public PcbPoint() { }
    public PcbPoint(double x,double y) { X=x;Y=y; }
}

public sealed class PcbCopperZone
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 10;
    public double Height { get; set; } = 10;
    public double Clearance { get; set; } = .25;
    public string Layer { get; set; } = "F.Cu";
    public string NetName { get; set; } = "GND";
    public List<PcbPoint> Points { get; set; } = [];
}

public sealed class PcbStackupLayer
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "F.Cu";
    public string Kind { get; set; } = "Copper";
    public int Order { get; set; }
    public double ThicknessMm { get; set; } = .035;
    public string Material { get; set; } = "Copper";
    public double RelativePermittivity { get; set; } = 1;
    public double LossTangent { get; set; }
    public bool IsEnabled { get; set; } = true;
    public override string ToString()=>Kind=="Copper"?$"{Name} · {ThicknessMm*1000:F0} µm":$"{Name} · {ThicknessMm:F3} mm";
}

public sealed class PcbDifferentialPair
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "PAIR1";
    public string PositiveNet { get; set; } = "USB_D+";
    public string NegativeNet { get; set; } = "USB_D-";
    public double Width { get; set; } = .2;
    public double Gap { get; set; } = .2;
    public double LengthTolerance { get; set; } = .5;
    public string Layer { get; set; } = "F.Cu";
}

public sealed class CamDfmConfiguration
{
    public string EngineName { get; set; } = "External CAM/DFM";
    public string ExecutablePath { get; set; } = "";
    public string ArgumentsTemplate { get; set; } = "\"{gerberZip}\"";
    public string WorkingDirectory { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 120;
}

public sealed class PcbNetClass
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Default";
    public double PreferredTrackWidth { get; set; } = .25;
    public double MinimumTrackWidth { get; set; } = .15;
    public double Clearance { get; set; } = .20;
    public double ViaDiameter { get; set; } = .80;
    public double ViaDrill { get; set; } = .40;
    public double DifferentialWidth { get; set; } = .20;
    public double DifferentialGap { get; set; } = .20;
    public double LengthTolerance { get; set; } = .50;
    public override string ToString()=>$"{Name} · W {PreferredTrackWidth:F2} / C {Clearance:F2} mm";
}

public sealed class PcbNetClassAssignment
{
    public string NetName { get; set; } = "";
    public string NetClassName { get; set; } = "Default";
}

public sealed class PcbNetConstraint
{
    public string NetName { get; set; } = "";
    public bool IsCritical { get; set; }
    public double MaxLengthMm { get; set; }
    public double TargetImpedanceOhm { get; set; }
    public string DifferentialMateNet { get; set; } = "";
    public double LengthToleranceMm { get; set; } = .5;
}

public sealed class PcbFootprintTemplate
{
    public string Name { get; set; } = "Footprint";
    public string SourceFile { get; set; } = "";
    public string Description { get; set; } = "";
    public List<PcbPad> Pads { get; set; } = [];
    public override string ToString() => $"{Name} · {Pads.Count} pads";
}

public sealed class PcbDocument : ObservableObject
{
    private string _name = "Основная плата";
    private double _width = 80;
    private double _height = 50;
    private double _thickness = 1.6;
    public string Name { get => _name; set => Set(ref _name, value); }
    public double Width { get => _width; set => Set(ref _width, value); }
    public double Height { get => _height; set => Set(ref _height, value); }
    public double Thickness { get => _thickness; set => Set(ref _thickness, value); }
    public ObservableCollection<PcbFootprint> Footprints { get; set; } = [];
    public ObservableCollection<PcbTrack> Tracks { get; set; } = [];
    public ObservableCollection<PcbVia> Vias { get; set; } = [];
    public ObservableCollection<PcbFabricationFeature> FabricationFeatures { get; set; } = [];
    public double MaskExpansionMm { get; set; } = .05;
    public ObservableCollection<PcbCopperZone> Zones { get; set; } = [];
    public ObservableCollection<PcbStackupLayer> Stackup { get; set; } = [];
    public ObservableCollection<PcbDifferentialPair> DifferentialPairs { get; set; } = [];
    public CamDfmConfiguration CamDfm { get; set; } = new();
    public ObservableCollection<PcbNetClass> NetClasses { get; set; } = [];
    public ObservableCollection<PcbNetClassAssignment> NetClassAssignments { get; set; } = [];
    public ObservableCollection<PcbNetConstraint> NetConstraints { get; set; } = [];
    public ObservableCollection<PcbFootprintTemplate> FootprintLibrary { get; set; } = [];
}

public sealed class PcbFabricationFeature
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    // Drill entries are unplated. Mask entries are additional circular openings.
    public string Layer { get; set; } = "Drill";
    public double X { get; set; }
    public double Y { get; set; }
    public double Diameter { get; set; } = 3.2;
}

public sealed record PcbDrcIssue(string Severity, string Code, string Message, string? ObjectId = null);
public sealed record PcbNetConnection(string NetName, PcbFootprint Footprint, PcbPad Pad, double X, double Y);
