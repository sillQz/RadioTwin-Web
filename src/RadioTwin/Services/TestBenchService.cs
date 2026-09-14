using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class TestBenchService
{
    private const double Z97 = 2.17009037758456;
    private readonly SimulationEngine _engine = new();

    public async Task<IReadOnlyList<BenchMeasurement>> ImportCsvAsync(string path,CancellationToken cancellationToken=default)
    {
        var lines=await File.ReadAllLinesAsync(path,cancellationToken);if(lines.Length<2)throw new InvalidDataException("CSV должен содержать заголовок и хотя бы одну строку измерения.");
        var delimiter=lines[0].Count(c=>c==';')>lines[0].Count(c=>c==',')?';':',';var headers=Split(lines[0],delimiter).Select(Normalize).ToList();var result=new List<BenchMeasurement>();
        for(var row=1;row<lines.Length;row++)
        {
            if(string.IsNullOrWhiteSpace(lines[row]))continue;var values=Split(lines[row],delimiter);string Cell(params string[] names){foreach(var name in names){var i=headers.IndexOf(Normalize(name));if(i>=0&&i<values.Count)return values[i];}return"";}
            result.Add(new BenchMeasurement{Timestamp=ReadDate(Cell("timestamp","time"),DateTime.UtcNow),Source=Cell("source") is var source&&!string.IsNullOrWhiteSpace(source)?source:"CSV: "+Path.GetFileName(path),ScenarioKey=Cell("scenario","scenario_key") is var scenario&&!string.IsNullOrWhiteSpace(scenario)?scenario:"baseline",Severity=D(Cell("severity","severity_percent"),0),SignalDbm=DRequired(Cell("signal_dbm"),row,"signal_dbm"),SnrDb=DRequired(Cell("snr_db"),row,"snr_db"),Ber=Math.Max(0,DRequired(Cell("ber"),row,"ber")),TemperatureC=DRequired(Cell("temperature_c","temp_c"),row,"temperature_c"),PowerFactor=D(Cell("power_factor"),1)});
        }
        if(result.Count==0)throw new InvalidDataException("В CSV нет строк измерений.");return result;
    }

    public async Task<BenchMeasurement> AcquireScpiAsync(string host,int port,string scenario,double severity,CancellationToken cancellationToken=default)
    {
        if(OperatingSystem.IsBrowser())throw new PlatformNotSupportedException("Прямое TCP/SCPI-подключение доступно в настольной версии или через будущий сервер-шлюз.");
        using var client=new TcpClient();await client.ConnectAsync(host,port,cancellationToken);await using var stream=client.GetStream();using var reader=new StreamReader(stream,Encoding.ASCII,false,1024,true);await using var writer=new StreamWriter(stream,Encoding.ASCII,1024,true){NewLine="\n",AutoFlush=true};
        async Task<double> Query(string command){await writer.WriteLineAsync(command.AsMemory(),cancellationToken);var answer=await reader.ReadLineAsync(cancellationToken);if(answer is null)throw new IOException($"Стенд закрыл соединение после {command}.");return DRequired(answer,0,command);}
        return new BenchMeasurement{Timestamp=DateTime.UtcNow,Source=$"SCPI {host}:{port}",ScenarioKey=string.IsNullOrWhiteSpace(scenario)?"baseline":scenario,Severity=Math.Clamp(severity,0,100),SignalDbm=await Query("MEAS:SIGNAL_DBM?"),SnrDb=await Query("MEAS:SNR_DB?"),Ber=Math.Max(0,await Query("MEAS:BER?")),TemperatureC=await Query("MEAS:TEMP_C?"),PowerFactor=await Query("MEAS:POWER_FACTOR?")};
    }

    public BenchPrediction Predict(WorkspaceContext context,BenchMeasurement measurement)
    {
        IReadOnlyList<ScenarioState> scenarios=measurement.ScenarioKey.Equals("baseline",StringComparison.OrdinalIgnoreCase)?[]:[new ScenarioState{Key=measurement.ScenarioKey,Name=measurement.ScenarioKey,Enabled=true,Severity=Math.Clamp(measurement.Severity,0,100)}];
        var result=_engine.Evaluate(context.Nodes,context.Connections,scenarios,1);
        return new BenchPrediction(result.SignalDbm,result.SnrDb,result.Ber,result.MaxTemperature,result.PowerFactor,result.Health);
    }

    public BenchValidationReport Validate(WorkspaceContext context,IReadOnlyList<BenchMeasurement> measurements)
    {
        if(measurements.Count==0)return new(0,0,0,0,0,0,1,false,0,0,false,[],[],"Нет реальных измерений: вероятность и точность не рассчитаны.");
        var ordered=measurements.OrderBy(x=>x.Timestamp).ToList();var predictions=ordered.Select(x=>Predict(context,x)).ToList();var split=ordered.Count<10?ordered.Count:Math.Clamp((int)Math.Floor(ordered.Count*.7),5,ordered.Count-1);var validation=ordered.Count-split;
        var passed=ordered.Count((m)=>DevicePass(context.TestBench,m));var (passLow,passHigh)=Wilson(passed,ordered.Count);var passRate=passed/(double)ordered.Count;
        var metrics=new List<BenchMetricValidation>
        {
            Metric("Signal","dB",ordered,predictions,split,(m,p)=>m.SignalDbm,(m,p)=>p.SignalDbm,.05),
            Metric("SNR","dB",ordered,predictions,split,(m,p)=>m.SnrDb,(m,p)=>p.SnrDb,.05),
            Metric("BER","dec",ordered,predictions,split,(m,p)=>Math.Log10(Math.Max(1e-15,m.Ber)),(m,p)=>Math.Log10(Math.Max(1e-15,p.Ber)),.01),
            Metric("Temperature","°C",ordered,predictions,split,(m,p)=>m.TemperatureC,(m,p)=>p.TemperatureC,.05),
            Metric("Power factor","",ordered,predictions,split,(m,p)=>m.PowerFactor,(m,p)=>p.PowerFactor,.001)
        };
        var comparisons=ordered.Select((m,i)=>new BenchComparison(m.Timestamp,m.Source,m.ScenarioKey,m.Severity,predictions[i].SignalDbm,m.SignalDbm,m.SignalDbm-predictions[i].SignalDbm,predictions[i].SnrDb,m.SnrDb,predictions[i].Ber,m.Ber,predictions[i].TemperatureC,m.TemperatureC,DevicePass(context.TestBench,m))).ToList();
        var modelCoverage=metrics.Average(x=>x.Coverage);var modelLower=metrics.Min(x=>x.CoverageLower97);var modelConfirmed=metrics.All(x=>x.Confirmed);var reliabilityConfirmed=ordered.Count>=30&&passLow>=.97;
        var verdict=validation<10?"Недостаточно отложенных измерений: загрузите минимум 34–50 точек из реального стенда.":!modelConfirmed?$"97%-е покрытие модели не подтверждено; нижняя граница {modelLower:P1}.":!reliabilityConfirmed?$"Модель подтверждена, но надёжность устройства 97% не доказана; нижняя граница {passLow:P1}.":"ПОДТВЕРЖДЕНО: модель и исход устройства имеют нижнюю 97%-ю доверительную границу не ниже 97%.";
        return new(ordered.Count,split,validation,passed,passRate,passLow,passHigh,reliabilityConfirmed,modelCoverage,modelLower,modelConfirmed,metrics,comparisons,verdict);
    }

    public async Task ExportProtocolAsync(string path,TestBenchDocument limits,CancellationToken cancellationToken=default)
    {
        var protocol=new{Format="RadioTwinTestBenchProtocol",Version=1,Transport="TCP/SCPI line protocol",Queries=new[]{"MEAS:SIGNAL_DBM?","MEAS:SNR_DB?","MEAS:BER?","MEAS:TEMP_C?","MEAS:POWER_FACTOR?"},CsvColumns=new[]{"timestamp","source","scenario","severity","signal_dbm","snr_db","ber","temperature_c","power_factor"},Acceptance=new{limits.MinSignalDbm,limits.MinSnrDb,limits.MaxBer,limits.MaxTemperatureC,limits.MinPowerFactor},Statistics=new{PredictionInterval=.97,CalibrationFraction=.70,Validation="chronological holdout",Reliability="Wilson 97% interval"}};
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(protocol,new JsonSerializerOptions{WriteIndented=true}),new UTF8Encoding(false),cancellationToken);
    }

    private static BenchMetricValidation Metric(string name,string unit,IReadOnlyList<BenchMeasurement> measured,IReadOnlyList<BenchPrediction> predicted,int split,Func<BenchMeasurement,BenchPrediction,double> measuredValue,Func<BenchMeasurement,BenchPrediction,double> predictedValue,double minimumHalfWidth)
    {
        if(split==0)return new(name,unit,0,0,0,0,0,0,0,false);var calibration=Enumerable.Range(0,split).Select(i=>measuredValue(measured[i],predicted[i])-predictedValue(measured[i],predicted[i])).ToList();var bias=calibration.Average();var centered=calibration.Select(x=>x-bias).ToList();var sigma=centered.Count>1?Math.Sqrt(centered.Sum(x=>x*x)/(centered.Count-1)):0;var half=Math.Max(minimumHalfWidth,Z97*sigma);var errors=Enumerable.Range(split,measured.Count-split).Select(i=>measuredValue(measured[i],predicted[i])-(predictedValue(measured[i],predicted[i])+bias)).ToList();if(errors.Count==0)return new(name,unit,split,0,bias,0,half,0,0,false);var hits=errors.Count(x=>Math.Abs(x)<=half);var coverage=hits/(double)errors.Count;var (low,_)=Wilson(hits,errors.Count);return new(name,unit,split,errors.Count,bias,errors.Average(Math.Abs),half,coverage,low,errors.Count>=30&&low>=.97);
    }
    private static bool DevicePass(TestBenchDocument limits,BenchMeasurement m)=>m.SignalDbm>=limits.MinSignalDbm&&m.SnrDb>=limits.MinSnrDb&&m.Ber<=limits.MaxBer&&m.TemperatureC<=limits.MaxTemperatureC&&m.PowerFactor>=limits.MinPowerFactor;
    private static (double low,double high) Wilson(int successes,int total){if(total==0)return(0,1);var p=successes/(double)total;var d=1+Z97*Z97/total;var center=(p+Z97*Z97/(2*total))/d;var margin=Z97*Math.Sqrt(p*(1-p)/total+Z97*Z97/(4*total*total))/d;return(Math.Max(0,center-margin),Math.Min(1,center+margin));}
    private static List<string> Split(string line,char delimiter){var result=new List<string>();var sb=new StringBuilder();var quoted=false;for(var i=0;i<line.Length;i++){var c=line[i];if(c=='"'){if(quoted&&i+1<line.Length&&line[i+1]=='"'){sb.Append('"');i++;}else quoted=!quoted;}else if(c==delimiter&&!quoted){result.Add(sb.ToString().Trim());sb.Clear();}else sb.Append(c);}result.Add(sb.ToString().Trim());return result;}
    private static string Normalize(string value)=>new(value.Trim().ToLowerInvariant().Where(c=>char.IsLetterOrDigit(c)||c=='_').ToArray());
    private static double D(string value,double fallback)=>double.TryParse(value.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var result)?result:fallback;
    private static double DRequired(string value,int row,string column)=>double.TryParse(value.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var result)?result:throw new InvalidDataException($"Строка {row+1}: поле {column} не является числом.");
    private static DateTime ReadDate(string value,DateTime fallback)=>DateTime.TryParse(value,CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var result)?result.ToUniversalTime():fallback;
}
