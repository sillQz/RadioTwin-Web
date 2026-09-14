using System.Collections.ObjectModel;

namespace RadioTwin.Models;

[Flags]
public enum PhysicsDomain
{
    None = 0,
    Electrical = 1,
    Thermal = 2,
    Fluid = 4,
    Structural = 8,
    RfEmc = 16,
    All = Electrical | Thermal | Fluid | Structural | RfEmc
}

public enum MultiphysicsPreset { Laboratory, HotDay, ForcedCooling, Vibration, RainAndIngress, EmcStress, PowerFault }
public enum MultiphysicsFieldKind { Temperature, AirVelocity, ElectricPotential, Displacement, Stress, EmField }
public enum BoundaryConditionKind { AmbientTemperature, AirInlet, HeatFlux, FixedSupport, Acceleration, ExternalPressure, EmPlaneWave }

public sealed class MultiphysicsBoundaryCondition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Граничное условие";
    public BoundaryConditionKind Kind { get; set; }
    public string Region { get; set; } = "Enclosure";
    public double Value { get; set; }
    public string Unit { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public override string ToString() => $"{(Enabled ? "●" : "○")} {Name} · {Value:G4} {Unit} · {Region}";
}

public sealed class MultiphysicsStudy : ObservableObject
{
    private string _name = "Связанный рабочий режим";
    private PhysicsDomain _domains = PhysicsDomain.All;
    private int _meshColumns = 48, _meshRows = 30, _maxCouplingIterations = 40;
    private double _convergenceTolerance = .02, _durationSeconds = 30, _timeStepSeconds = 1;
    private bool _transient;
    private double _forcedAirVelocity, _externalPressurePa, _accelerationG = 1, _vibrationFrequencyHz = 50;
    private double _emcFrequencyMhz = 433, _switchingFrequencyMhz = 40, _immunityLimitDbuvm = 80;
    private double _pcbThermalConductivity = .32, _pcbElasticModulusGpa = 22, _pcbExpansionPpmC = 14;
    private double _powerTemperatureCoefficient = .0039, _oscillatorTemperaturePpmC2 = .035;
    private bool _useBenchCalibration;
    private double _benchCalibrationErrorPercent = 8;

    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get => _name; set => Set(ref _name, value); }
    public PhysicsDomain EnabledDomains { get => _domains; set => Set(ref _domains, value); }
    public int MeshColumns { get => _meshColumns; set => Set(ref _meshColumns, value); }
    public int MeshRows { get => _meshRows; set => Set(ref _meshRows, value); }
    public int MaxCouplingIterations { get => _maxCouplingIterations; set => Set(ref _maxCouplingIterations, value); }
    public double ConvergenceTolerance { get => _convergenceTolerance; set => Set(ref _convergenceTolerance, value); }
    public bool Transient { get => _transient; set => Set(ref _transient, value); }
    public double DurationSeconds { get => _durationSeconds; set => Set(ref _durationSeconds, value); }
    public double TimeStepSeconds { get => _timeStepSeconds; set => Set(ref _timeStepSeconds, value); }
    public double ForcedAirVelocity { get => _forcedAirVelocity; set => Set(ref _forcedAirVelocity, value); }
    public double ExternalPressurePa { get => _externalPressurePa; set => Set(ref _externalPressurePa, value); }
    public double AccelerationG { get => _accelerationG; set => Set(ref _accelerationG, value); }
    public double VibrationFrequencyHz { get => _vibrationFrequencyHz; set => Set(ref _vibrationFrequencyHz, value); }
    public double EmcFrequencyMhz { get => _emcFrequencyMhz; set => Set(ref _emcFrequencyMhz, value); }
    public double SwitchingFrequencyMhz { get => _switchingFrequencyMhz; set => Set(ref _switchingFrequencyMhz, value); }
    public double ImmunityLimitDbuvm { get => _immunityLimitDbuvm; set => Set(ref _immunityLimitDbuvm, value); }
    public double PcbThermalConductivity { get => _pcbThermalConductivity; set => Set(ref _pcbThermalConductivity, value); }
    public double PcbElasticModulusGpa { get => _pcbElasticModulusGpa; set => Set(ref _pcbElasticModulusGpa, value); }
    public double PcbExpansionPpmC { get => _pcbExpansionPpmC; set => Set(ref _pcbExpansionPpmC, value); }
    public double PowerTemperatureCoefficient { get => _powerTemperatureCoefficient; set => Set(ref _powerTemperatureCoefficient, value); }
    public double OscillatorTemperaturePpmC2 { get => _oscillatorTemperaturePpmC2; set => Set(ref _oscillatorTemperaturePpmC2, value); }
    public bool UseBenchCalibration { get => _useBenchCalibration; set => Set(ref _useBenchCalibration, value); }
    public double BenchCalibrationErrorPercent { get => _benchCalibrationErrorPercent; set => Set(ref _benchCalibrationErrorPercent, value); }
    public ObservableCollection<MultiphysicsBoundaryCondition> BoundaryConditions { get; set; } = [];
}

public sealed class MultiphysicsField
{
    public MultiphysicsFieldKind Kind { get; set; }
    public string Name { get; set; } = "";
    public string Unit { get; set; } = "";
    public int Columns { get; set; }
    public int Rows { get; set; }
    public double[] Values { get; set; } = [];
    public double Minimum => Values.Length == 0 ? 0 : Values.Min();
    public double Maximum => Values.Length == 0 ? 0 : Values.Max();
    public double Average => Values.Length == 0 ? 0 : Values.Average();
    public override string ToString() => $"{Name} · {Minimum:F2}…{Maximum:F2} {Unit}";
}

public sealed record MultiphysicsCouplingIteration(int Iteration, double TemperatureResidualC,
    double VoltageResidualV, double VelocityResidualMs, double DisplacementResidualMm, double GlobalResidual);

public sealed record MultiphysicsTimePoint(double TimeSeconds, double SupplyVoltage, double TotalCurrentA,
    double HotspotTemperatureC, double MaximumVelocityMs, double MaximumStressMpa, double EmcMarginDb,
    double SignalSnrDb);

public sealed record MultiphysicsComponentState(string FootprintId, string Reference, double Voltage,
    double CurrentA, double PowerW, double TemperatureC, double DisplacementMm, double StressMpa,
    double EmissionDbuvm, bool LimitExceeded);

public sealed class MultiphysicsResult
{
    public string StudyName { get; set; } = "";
    public DateTime CalculatedAt { get; set; } = DateTime.UtcNow;
    public bool Converged { get; set; }
    public int CouplingIterations { get; set; }
    public double FinalResidual { get; set; }
    public double SupplyVoltage { get; set; }
    public double TotalCurrentA { get; set; }
    public double TotalPowerW { get; set; }
    public double HotspotTemperatureC { get; set; }
    public double MaximumAirVelocityMs { get; set; }
    public double PressureDropPa { get; set; }
    public double DewPointC { get; set; }
    public double CondensationMarginC { get; set; }
    public double EstimatedIngressMlPerHour { get; set; }
    public double MaximumDisplacementMm { get; set; }
    public double MaximumStressMpa { get; set; }
    public double ResonanceMarginPercent { get; set; }
    public double FrequencyDriftPpm { get; set; }
    public double ShieldingEffectivenessDb { get; set; }
    public double EmcMarginDb { get; set; }
    public double CoupledSnrDb { get; set; }
    public double CoupledBer { get; set; }
    public double ConfidencePercent { get; set; }
    public string ConfidenceBasis { get; set; } = "";
    public string Status { get; set; } = "";
    public string Explanation { get; set; } = "";
    public List<MultiphysicsField> Fields { get; set; } = [];
    public List<MultiphysicsCouplingIteration> CouplingHistory { get; set; } = [];
    public List<MultiphysicsTimePoint> Timeline { get; set; } = [];
    public List<MultiphysicsComponentState> Components { get; set; } = [];
    public MultiphysicsField? Field(MultiphysicsFieldKind kind) => Fields.FirstOrDefault(x => x.Kind == kind);
}
