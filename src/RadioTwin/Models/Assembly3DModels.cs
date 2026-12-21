using System.Collections.ObjectModel;

namespace RadioTwin.Models;

public enum WeatherPreset { Laboratory, Clear, HotSun, Rain, Snow, DustStorm }
public enum EnclosureMaterial { Abs, Polycarbonate, Aluminum, Steel }
public enum EnclosureStyle { Desktop, Instrument, Rugged, Handheld, WallMount, Custom }
public enum EnclosureFace { Front, Back, Left, Right, Lid, Bottom }
public enum EnclosureCutoutShape { Rectangle, Circle }
public enum ScenePrimitiveKind { Box, Cylinder, Sphere, ImportedMesh }
public enum SceneObjectRole { Mechanical, Enclosure, Fixture, Component, Reference }
public enum ViewportShadingMode { Material, Solid, Wireframe, Thermal }
public enum ViewportCameraPreset { Perspective, Front, Back, Left, Right, Top, Bottom }

public sealed class ScenePoint3D
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public ScenePoint3D() { }
    public ScenePoint3D(double x, double y, double z) { X = x; Y = y; Z = z; }
}

public sealed class AssemblySceneObject : ObservableObject
{
    private string _name = "Объект";
    private double _x, _y, _z, _rotationX, _rotationY, _rotationZ, _scaleX = 1, _scaleY = 1, _scaleZ = 1;
    private double _sizeX = 20, _sizeY = 20, _sizeZ = 20, _opacity = 1;
    private bool _isVisible = true, _isLocked;
    private string _colorHex = "#8AA7B8";

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }
    public ScenePrimitiveKind Kind { get; set; } = ScenePrimitiveKind.Box;
    public SceneObjectRole Role { get; set; } = SceneObjectRole.Mechanical;
    public double X { get => _x; set => Set(ref _x, value); }
    public double Y { get => _y; set => Set(ref _y, value); }
    public double Z { get => _z; set => Set(ref _z, value); }
    public double RotationX { get => _rotationX; set => Set(ref _rotationX, value); }
    public double RotationY { get => _rotationY; set => Set(ref _rotationY, value); }
    public double RotationZ { get => _rotationZ; set => Set(ref _rotationZ, value); }
    public double ScaleX { get => _scaleX; set => Set(ref _scaleX, value); }
    public double ScaleY { get => _scaleY; set => Set(ref _scaleY, value); }
    public double ScaleZ { get => _scaleZ; set => Set(ref _scaleZ, value); }
    public double SizeX { get => _sizeX; set => Set(ref _sizeX, value); }
    public double SizeY { get => _sizeY; set => Set(ref _sizeY, value); }
    public double SizeZ { get => _sizeZ; set => Set(ref _sizeZ, value); }
    public string ColorHex { get => _colorHex; set => Set(ref _colorHex, value); }
    public double Opacity { get => _opacity; set => Set(ref _opacity, value); }
    public bool IsVisible { get => _isVisible; set => Set(ref _isVisible, value); }
    public bool IsLocked { get => _isLocked; set => Set(ref _isLocked, value); }
    public bool ReplacesParametricEnclosure { get; set; }
    public string SourcePath { get; set; } = "";
    public string SourceFormat { get; set; } = "";
    public string ImportWarning { get; set; } = "";
    public string LinkedFootprintId { get; set; } = "";
    public List<ScenePoint3D> Vertices { get; set; } = [];
    public List<int> TriangleIndices { get; set; } = [];
    public List<string> TriangleColors { get; set; } = [];
    public bool IsGeneratedComponent { get; set; }
    public string GeometrySignature { get; set; } = "";
    public string ModelQuality { get; set; } = "Импорт / геометрия пользователя";
    public int VertexCount => Kind switch
    {
        ScenePrimitiveKind.Box => 8,
        ScenePrimitiveKind.Cylinder => 66,
        ScenePrimitiveKind.Sphere => 266,
        _ => Vertices.Count
    };
    public int TriangleCount => Kind switch
    {
        ScenePrimitiveKind.Box => 12,
        ScenePrimitiveKind.Cylinder => 128,
        ScenePrimitiveKind.Sphere => 528,
        _ => TriangleIndices.Count / 3
    };
    public override string ToString() =>
        $"{(IsVisible ? "◉" : "○")} {Name}" + (IsGeneratedComponent ? "" : $" · {Kind}");
}

public sealed class Enclosure3DSettings : ObservableObject
{
    private double _width=100,_depth=70,_height=32,_wall=2,_ventArea=120,_transparency=.28;
    private EnclosureMaterial _material=EnclosureMaterial.Aluminum;private bool _showLid=true;
    private string _name="Пользовательский корпус",_colorHex="#7294AA";
    private EnclosureStyle _style=EnclosureStyle.Custom;
    private double _cornerRadius=5,_lidGap=.4,_boardOffsetX,_boardOffsetY;
    private bool _explodedView;
    public double Width{get=>_width;set=>Set(ref _width,value);} public double Depth{get=>_depth;set=>Set(ref _depth,value);} public double Height{get=>_height;set=>Set(ref _height,value);} public double Wall{get=>_wall;set=>Set(ref _wall,value);}
    public double VentArea{get=>_ventArea;set=>Set(ref _ventArea,value);} public double Transparency{get=>_transparency;set=>Set(ref _transparency,value);}
    public EnclosureMaterial Material{get=>_material;set=>Set(ref _material,value);} public bool ShowLid{get=>_showLid;set=>Set(ref _showLid,value);}
    public string Name{get=>_name;set=>Set(ref _name,value);}
    public string ColorHex{get=>_colorHex;set=>Set(ref _colorHex,value);}
    public EnclosureStyle Style{get=>_style;set=>Set(ref _style,value);}
    public double CornerRadius{get=>_cornerRadius;set=>Set(ref _cornerRadius,value);}
    public double LidGap{get=>_lidGap;set=>Set(ref _lidGap,value);}
    public double BoardOffsetX{get=>_boardOffsetX;set=>Set(ref _boardOffsetX,value);}
    public double BoardOffsetY{get=>_boardOffsetY;set=>Set(ref _boardOffsetY,value);}
    public bool ExplodedView{get=>_explodedView;set=>Set(ref _explodedView,value);}
}

public sealed class EnclosureStandoff
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public double X { get; set; }
    public double Y { get; set; }
    public double Height { get; set; } = 6;
    public double Diameter { get; set; } = 6;
    public double HoleDiameter { get; set; } = 2.7;
    public override string ToString() => $"Стойка X {X:F1} · Y {Y:F1} · H {Height:F1}";
}

public sealed class EnclosureCutout
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Разъём";
    public EnclosureFace Face { get; set; } = EnclosureFace.Front;
    public EnclosureCutoutShape Shape { get; set; } = EnclosureCutoutShape.Rectangle;
    public double X { get; set; }
    public double Z { get; set; } = 10;
    public double Width { get; set; } = 12;
    public double Height { get; set; } = 8;
    public double Diameter { get; set; } = 8;
    public override string ToString() =>
        $"{Name} · {Face} · {(Shape == EnclosureCutoutShape.Circle ? $"Ø {Diameter:F1}" : $"{Width:F1}×{Height:F1}")}";
}

public sealed class EnvironmentTestSettings : ObservableObject
{
    private WeatherPreset _preset=WeatherPreset.Laboratory;private double _ambient=25,_humidity=45,_wind=0.2,_solar,_precipitation,_supply=12,_sourceResistance=.2,_shortResistance=.05,_faultDurationMs=250;private bool _shortCircuit;
    private string _shortFootprintId="";
    public WeatherPreset Preset{get=>_preset;set=>Set(ref _preset,value);} public double AmbientTemperature{get=>_ambient;set=>Set(ref _ambient,value);} public double Humidity{get=>_humidity;set=>Set(ref _humidity,value);} public double WindSpeed{get=>_wind;set=>Set(ref _wind,value);} public double SolarIrradiance{get=>_solar;set=>Set(ref _solar,value);} public double Precipitation{get=>_precipitation;set=>Set(ref _precipitation,value);}
    public double SupplyVoltage{get=>_supply;set=>Set(ref _supply,value);} public double SourceResistance{get=>_sourceResistance;set=>Set(ref _sourceResistance,value);} public double ShortResistance{get=>_shortResistance;set=>Set(ref _shortResistance,value);} public double FaultDurationMs{get=>_faultDurationMs;set=>Set(ref _faultDurationMs,value);} public bool ShortCircuit{get=>_shortCircuit;set=>Set(ref _shortCircuit,value);} public string ShortFootprintId{get=>_shortFootprintId;set=>Set(ref _shortFootprintId,value);}
}

public sealed class Assembly3DDocument
{
    public Enclosure3DSettings Enclosure{get;set;}=new();
    public EnvironmentTestSettings Environment{get;set;}=new();
    public double BoardElevation{get;set;}=7;
    public string VisualMode{get;set;}="Realistic";
    public ObservableCollection<EnclosureStandoff> Standoffs{get;set;}=[];
    public ObservableCollection<EnclosureCutout> Cutouts{get;set;}=[];
    public ObservableCollection<AssemblySceneObject> SceneObjects { get; set; } = [];
    public string SelectedSceneObjectId { get; set; } = "";
    public ViewportShadingMode ShadingMode { get; set; } = ViewportShadingMode.Material;
    public ViewportCameraPreset CameraPreset { get; set; } = ViewportCameraPreset.Perspective;
    public bool ShowGrid { get; set; } = true;
    public bool ShowAxes { get; set; } = true;
    public bool ShowOutlines { get; set; } = true;
    public bool ShowEnclosure { get; set; } = true;
    public bool ShowComponentLabels { get; set; } = true;
    public bool ShowSolderMask { get; set; } = true;
    public MultiphysicsStudy MultiphysicsStudy { get; set; } = new();
    public MultiphysicsResult? LastMultiphysicsResult { get; set; }
}

public sealed record ComponentThermalState(string FootprintId,string Reference,double PowerW,double TemperatureC,double MarginC,bool IsShortCircuit);
public sealed record AssemblyTestResult(double TotalPowerW,double ShortCurrentA,double BoardTemperatureC,double EnclosureTemperatureC,double HotspotTemperatureC,double DewPointC,double CondensationMarginC,double ThermalMarginC,double ConvectiveCoefficient,double EstimatedIngressMlPerHour,string Status,string Explanation,IReadOnlyList<ComponentThermalState> Components);
