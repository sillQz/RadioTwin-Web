using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace RadioTwin.Services;

public sealed record NgSpiceVariable(int Index, string Name, string Type);
public sealed record NgSpiceSeries(string Name, string Type, IReadOnlyList<double> Values)
{
    public double Minimum => Values.Count == 0 ? double.NaN : Values.Min();
    public double Maximum => Values.Count == 0 ? double.NaN : Values.Max();
    public double Final => Values.Count == 0 ? double.NaN : Values[^1];
}
public sealed record NgSpiceRunResult(bool Success, int ExitCode, string Log, string ExecutablePath, string WorkDirectory, IReadOnlyList<NgSpiceSeries> Series, TimeSpan Duration);

public sealed class NgSpiceService
{
    public string? FindExecutable(string? configuredPath = null)
    {
        if (OperatingSystem.IsBrowser()) return null;
        foreach (var path in new[] { configuredPath, Environment.GetEnvironmentVariable("RADIOTWIN_NGSPICE") })
            if (!string.IsNullOrWhiteSpace(path) && File.Exists(path)) return Path.GetFullPath(path);

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var level = 0; level < 7 && directory is not null; level++, directory = directory.Parent)
        {
            var tools = Path.Combine(directory.FullName, "tools", "ngspice");
            if (!Directory.Exists(tools)) continue;
            var match = Directory.EnumerateFiles(tools, "ngspice.exe", SearchOption.AllDirectories).FirstOrDefault();
            if (match is not null) return match;
        }
        return null;
    }

    public async Task<NgSpiceRunResult> RunAsync(string netlist, string? executablePath = null, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("ngspice запускается в настольной версии или через будущий сервер расчётов.");
        var executable = FindExecutable(executablePath) ?? throw new FileNotFoundException("ngspice.exe не найден. Укажите путь к исполняемому файлу.");
        var work = Path.Combine(Path.GetTempPath(), "RadioTwin", "ngspice", DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(work);
        var circuit = Path.Combine(work, "circuit.cir"); var log = Path.Combine(work, "ngspice.log"); var raw = Path.Combine(work, "result.raw");
        await File.WriteAllTextAsync(circuit, netlist, new UTF8Encoding(false), cancellationToken);
        var start = DateTime.UtcNow;
        using var process = new Process { StartInfo = new ProcessStartInfo { FileName=executable,WorkingDirectory=work,UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true } };
        process.StartInfo.ArgumentList.Add("-b"); process.StartInfo.ArgumentList.Add("-o"); process.StartInfo.ArgumentList.Add(log); process.StartInfo.ArgumentList.Add("-r"); process.StartInfo.ArgumentList.Add(raw); process.StartInfo.ArgumentList.Add(circuit);
        process.Start();
        var outputTask=process.StandardOutput.ReadToEndAsync(cancellationToken);var errorTask=process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeoutCts=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);timeoutCts.CancelAfter(timeout??TimeSpan.FromSeconds(30));
        try{await process.WaitForExitAsync(timeoutCts.Token);}catch(OperationCanceledException){if(!process.HasExited)process.Kill(true);throw new TimeoutException("Расчёт ngspice превысил допустимое время.");}
        var console=(await outputTask)+(await errorTask);var logText=File.Exists(log)?await File.ReadAllTextAsync(log,cancellationToken):console;
        var series=File.Exists(raw)?ParseAsciiRaw(await File.ReadAllLinesAsync(raw,cancellationToken)):[];
        return new NgSpiceRunResult(process.ExitCode==0&&series.Count>0,process.ExitCode,logText,executable,work,series,DateTime.UtcNow-start);
    }

    public IReadOnlyList<NgSpiceSeries> ParseAsciiRaw(IReadOnlyList<string> lines)
    {
        var variables=new List<NgSpiceVariable>();var valuesIndex=-1;var inVariables=false;
        for(var i=0;i<lines.Count;i++)
        {
            var line=lines[i].Trim();
            if(line.Equals("Variables:",StringComparison.OrdinalIgnoreCase)){inVariables=true;continue;}
            if(line.Equals("Values:",StringComparison.OrdinalIgnoreCase)){valuesIndex=i+1;break;}
            if(inVariables)
            {
                var tokens=line.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
                if(tokens.Length>=3&&int.TryParse(tokens[0],out var index))variables.Add(new(index,tokens[1],tokens[2]));
            }
        }
        if(variables.Count==0||valuesIndex<0)return [];
        var columns=variables.Select(_=>new List<double>()).ToArray();var row=new List<double>();
        for(var i=valuesIndex;i<lines.Count;i++)
        {
            var tokens=lines[i].Trim().Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);if(tokens.Length==0)continue;
            string valueToken;
            if(tokens.Length>=2&&int.TryParse(tokens[0],out _)){if(row.Count>0)Commit();valueToken=tokens[1];}else valueToken=tokens[0];
            valueToken=valueToken.Split(',')[0];if(double.TryParse(valueToken,NumberStyles.Float,CultureInfo.InvariantCulture,out var value))row.Add(value);
            if(row.Count==variables.Count)Commit();
        }
        Commit();return variables.Select((v,i)=>new NgSpiceSeries(v.Name,v.Type,columns[i])).ToList();
        void Commit(){if(row.Count!=variables.Count){row.Clear();return;}for(var c=0;c<columns.Length;c++)columns[c].Add(row[c]);row.Clear();}
    }
}
