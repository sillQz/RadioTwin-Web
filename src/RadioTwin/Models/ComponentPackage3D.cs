namespace RadioTwin.Models;

public enum ComponentPackageKind { Auto, ChipResistor, CeramicCapacitor, ElectrolyticCapacitor, IntegratedCircuit, Transistor, Diode, Inductor, Connector, Crystal, Generic }

/// <summary>Body dimensions in mm; zero requests footprint-derived estimates. Pad coordinates are authoritative.</summary>
public sealed class ComponentPackage3D
{
    public ComponentPackageKind Kind { get; set; }
    public double BodyLength { get; set; }
    public double BodyWidth { get; set; }
    public double BodyHeight { get; set; }
    public double Standoff { get; set; } = .15;
    public string BodyColor { get; set; } = "";
}

public sealed record Component3DProfile(ComponentPackageKind Kind, double Length, double Width, double Height,
    double Standoff, string Color, bool DimensionsSpecified);
