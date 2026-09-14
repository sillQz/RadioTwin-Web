using System.Collections.ObjectModel;

namespace RadioTwin.Models;

public sealed class TestBenchDocument : ObservableObject
{
    private double _minSignalDbm=-90,_minSnrDb=10,_maxBer=1e-3,_maxTemperatureC=85,_minPowerFactor=.8;
    public ObservableCollection<BenchMeasurement> Measurements { get; set; } = [];
    public double MinSignalDbm { get=>_minSignalDbm; set=>Set(ref _minSignalDbm,value); }
    public double MinSnrDb { get=>_minSnrDb; set=>Set(ref _minSnrDb,value); }
    public double MaxBer { get=>_maxBer; set=>Set(ref _maxBer,value); }
    public double MaxTemperatureC { get=>_maxTemperatureC; set=>Set(ref _maxTemperatureC,value); }
    public double MinPowerFactor { get=>_minPowerFactor; set=>Set(ref _minPowerFactor,value); }
}

public sealed class BenchMeasurement
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    public string Source { get; set; } = "CSV";
    public string ScenarioKey { get; set; } = "baseline";
    public double Severity { get; set; }
    public double SignalDbm { get; set; }
    public double SnrDb { get; set; }
    public double Ber { get; set; }
    public double TemperatureC { get; set; }
    public double PowerFactor { get; set; } = 1;
}

public sealed record BenchPrediction(double SignalDbm,double SnrDb,double Ber,double TemperatureC,double PowerFactor,string Health);
public sealed record BenchComparison(DateTime Timestamp,string Source,string Scenario,double Severity,double PredictedSignalDbm,double MeasuredSignalDbm,double SignalErrorDb,double PredictedSnrDb,double MeasuredSnrDb,double PredictedBer,double MeasuredBer,double PredictedTemperatureC,double MeasuredTemperatureC,bool DevicePassed);
public sealed record BenchMetricValidation(string Metric,string Unit,int CalibrationSamples,int ValidationSamples,double Bias,double Mae,double IntervalHalfWidth,double Coverage,double CoverageLower97,bool Confirmed);
public sealed record BenchValidationReport(int TotalSamples,int CalibrationSamples,int ValidationSamples,int PassedSamples,double PassRate,double ReliabilityLower97,double ReliabilityUpper97,bool ReliabilityConfirmed,double MeanModelCoverage,double ModelCoverageLower97,bool ModelConfirmed,IReadOnlyList<BenchMetricValidation> Metrics,IReadOnlyList<BenchComparison> Comparisons,string Verdict);
