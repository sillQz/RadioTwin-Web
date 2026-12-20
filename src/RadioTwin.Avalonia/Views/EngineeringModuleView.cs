using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.Avalonia.Views;

public sealed class EngineeringModuleView : UserControl
{
    private readonly string _key;private readonly AppState _state;private readonly StackPanel _content=new(){Spacing=12};
    public EngineeringModuleView(string key,AppState state)
    {
        _key=key;_state=state;DataContext=state;
        var refresh=new Button{Content="Пересчитать",Classes={"accent"},HorizontalAlignment=HorizontalAlignment.Left};refresh.Click+=Refresh_Click;
        Content=new ScrollViewer{Content=new StackPanel{Margin=new Thickness(26),Spacing=16,Children={new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),Children={Header(),refresh}},_content}}};
        Grid.SetColumn(refresh,1);Refresh();
    }
    private Control Header(){var titles=new Dictionary<string,(string,string)>{{"rf",("RF / СВЧ","Микрополосковая линия, согласование, S-параметры и бюджет радиолинии")},{"analysis",("Инженерный анализ","Параметрический sweep сценариев отказа по общей системной модели")},{"solvers",("Центр решателей","Встроенная сеточная тепловая модель и адаптеры внешних CAE-ядер")},{"testbench",("Испытательный стенд","Сопоставление цифрового двойника с измерительными каналами")}};var item=titles[_key];return new StackPanel{Children={new TextBlock{Text=item.Item1,FontSize=27,FontWeight=FontWeight.SemiBold},new TextBlock{Text=item.Item2,Foreground=Brush.Parse("#8FA3BA"),Margin=new Thickness(0,5,0,0)}}};}
    private void Refresh_Click(object? sender,RoutedEventArgs e)=>Refresh();
    private void Refresh()
    {
        _content.Children.Clear();
        switch(_key){case"rf":Rf();break;case"analysis":Analysis();break;case"solvers":Solvers();break;default:Bench();break;}
    }
    private void Rf()
    {
        _state.SynchronizeEngineeringModel();
        var source=_state.Nodes.FirstOrDefault(x=>x.Type=="source");
        var antennas=_state.Nodes.Where(x=>x.Type=="antenna").ToList();
        var channel=_state.Nodes.FirstOrDefault(x=>x.Type=="channel");
        var dielectric=_state.Pcb.Stackup.FirstOrDefault(x=>x.IsEnabled&&x.Kind.Equals("Dielectric",StringComparison.OrdinalIgnoreCase));
        var copper=_state.Pcb.Stackup.FirstOrDefault(x=>x.IsEnabled&&x.Kind.Equals("Copper",StringComparison.OrdinalIgnoreCase));
        var constrainedNets=_state.Pcb.NetConstraints.Where(x=>x.TargetImpedanceOhm>0).Select(x=>x.NetName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rfTracks=_state.Pcb.Tracks.Where(x=>constrainedNets.Count==0||constrainedNets.Contains(x.NetName)).ToList();
        var frequency=source?.Get("frequency",433)??433;
        var er=dielectric?.RelativePermittivity>1?dielectric.RelativePermittivity:4.2;
        var height=dielectric?.ThicknessMm>0?dielectric.ThicknessMm:_state.Pcb.Thickness;
        var width=rfTracks.Count>0?rfTracks.Average(x=>x.Width):3.1;
        var copperUm=(copper?.ThicknessMm??.035)*1000;
        var length=rfTracks.Count>0?rfTracks.Sum(x=>Math.Sqrt(Math.Pow(x.EndX-x.StartX,2)+Math.Pow(x.EndY-x.StartY,2))):50;
        var load=_state.Pcb.NetConstraints.FirstOrDefault(x=>x.TargetImpedanceOhm>0)?.TargetImpedanceOhm??50;
        var distance=channel?.Get("distance",1)??1;
        var txPower=source?.Get("level",10)??10;
        var txGain=antennas.FirstOrDefault()?.Get("gain",0)??0;
        var rxGain=antennas.Skip(1).FirstOrDefault()?.Get("gain",txGain)??txGain;
        var service=new RfEngineeringService();var result=service.Calculate(frequency,er,height,width,copperUm,length,load,0,distance,txPower,txGain,rxGain);var sweep=service.Sweep(frequency,Math.Max(10,frequency*.25),er,height,width,copperUm,length,load,0);
        _content.Children.Add(Metrics(("Z₀",$"{result.CharacteristicImpedanceOhm:F2} Ω"),("КСВН",$"{result.Vswr:F2}"),("S11",$"{-result.ReturnLossDb:F1} dB"),("Prx",$"{result.ReceivedPowerDbm:F1} dBm")));
        _content.Children.Add(Info("Частотный sweep",$"{sweep.Count} точек · {sweep.Min(p=>p.S11Db):F1}…{sweep.Max(p=>p.S11Db):F1} dB S11\nПотери проводника {result.ConductorLossDb:F2} dB · задержка {result.DelayPs/1000:F2} нс\nИсходные данные: {frequency:F1} МГц · дорожка {length:F1} мм / {width:F2} мм · Er {er:F2} · {distance:F2} км"));_state.Status="RF-модель пересчитана из схемы и PCB";
    }
    private void Analysis()
    {
        var sync=_state.SynchronizeEngineeringModel();var service=new EngineeringAnalysisService();var scenario=_state.Scenarios.FirstOrDefault(s=>s.Enabled)??_state.Scenarios.FirstOrDefault(s=>s.Key=="interference")??new ScenarioState{Key="interference",Name="Внешняя помеха"};var points=service.Sweep(_state.Nodes,_state.Connections,scenario);var first=points[0];var last=points[^1];
        var verification=service.Verify(_state.Nodes,_state.Connections,_state.Schematic,_state.Pcb,_state.Assembly);var errors=verification.Count(x=>x.Severity=="ERROR");var warnings=verification.Count(x=>x.Severity=="WARN");
        _content.Children.Add(Metrics(("ТОЧЕК",points.Count.ToString()),("SNR 0%",$"{first.SnrDb:F1} dB"),("SNR 100%",$"{last.SnrDb:F1} dB"),("T MAX",$"{points.Max(p=>p.TemperatureC):F1} °C")));
        _content.Children.Add(Info("Активный сценарий",$"{scenario.Name}"+(string.IsNullOrWhiteSpace(scenario.TargetReference)?"":$" → {scenario.TargetReference}")+ $"\nBER: {first.Ber:0.00E+0} → {last.Ber:0.00E+0}\nСостояние при 100%: {last.Health}"));
        _content.Children.Add(Info("Сквозная верификация",$"{sync?.ToString()??_state.ModelSyncSummary}\nERROR {errors} · WARN {warnings} · PASS {verification.Count-errors-warnings}\n"+string.Join("\n",verification.Select(x=>$"[{x.Severity}] {x.Area} / {x.Check}: {x.Result}"))));_state.Status=$"Анализ завершён · ERROR {errors} · WARN {warnings}";
    }
    private void Solvers()
    {
        if(_state.Pcb.Footprints.Count==0)new PcbEcoService().Synchronize(_state.Schematic,_state.Pcb);var result=new MeshThermalSolver().Solve(_state.Pcb,_state.Schematic,_state.Assembly,32,20);
        _content.Children.Add(Metrics(("СЕТКА",$"{result.Columns} × {result.Rows}"),("MIN",$"{result.MinimumC:F1} °C"),("MAX",$"{result.MaximumC:F1} °C"),("НЕВЯЗКА",$"{result.ResidualC:F5} °C")));
        _content.Children.Add(Info("Встроенный thermal FDM",$"{result.Iterations} итераций · шаг {result.CellWidthMm:F2} × {result.CellHeightMm:F2} мм\nДля OpenCascade/CFD/FEA/EMC сохраняется адаптерная архитектура RadioTwin.Core."));_state.Status="Тепловой solver сошёлся";
    }
    private void Bench()
    {
        var service=new TestBenchService();var context=_state.Context();var prediction=service.Predict(context,new BenchMeasurement{ScenarioKey="baseline"});var report=service.Validate(context,_state.TestBench.Measurements.ToList());
        _content.Children.Add(Metrics(("ИЗМЕРЕНИЙ",report.TotalSamples.ToString()),("ПРОГНОЗ SNR",$"{prediction.SnrDb:F1} dB"),("ПРОГНОЗ T",$"{prediction.TemperatureC:F1} °C"),("НАДЁЖНОСТЬ",report.ReliabilityConfirmed?"≥ 97%":"нужны данные")));
        _content.Children.Add(Info("Статистическая валидация",report.TotalSamples<30?"Подключите CSV или TCP/SCPI стенд. Подтверждение 97% не выдаётся на малой выборке.":$"Holdout: {report.ValidationSamples} · нижняя граница модели {report.ModelCoverageLower97*100:F1}%\n{report.Verdict}"));_state.Status="Стенд: отчёт обновлён";
    }
    private static Border Metrics(params(string Name,string Value)[] values){var grid=new UniformGrid{Columns=values.Length};foreach(var value in values)grid.Children.Add(new Border{Classes={"card"},Margin=new Thickness(0,0,9,0),Child=new StackPanel{Children={new TextBlock{Text=value.Name,Foreground=Brush.Parse("#8FA3BA"),FontSize=10},new TextBlock{Text=value.Value,FontSize=22,FontWeight=FontWeight.SemiBold,Margin=new Thickness(0,7,0,0)}}}});return new Border{Child=grid};}
    private static Border Info(string title,string text)=>new(){Classes={"card"},Child=new StackPanel{Spacing=7,Children={new TextBlock{Text=title,FontSize=16,FontWeight=FontWeight.SemiBold},new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Foreground=Brush.Parse("#A9B9CC"),LineHeight=22}}}};
}
