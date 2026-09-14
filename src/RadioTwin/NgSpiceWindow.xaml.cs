using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin;

public partial class NgSpiceWindow : Window
{
    private readonly SchematicDocument _document; private readonly string _projectName;
    private readonly SpiceNetlistService _netlist=new(); private readonly NgSpiceService _ngspice=new();
    private NgSpiceRunResult? _result; private bool _initializing=true;
    public NgSpiceWindow(SchematicDocument document,string projectName)
    {
        InitializeComponent(); _document=document; _projectName=projectName;
        AnalysisBox.ItemsSource=new[]{"Рабочая точка (.op)","Переходный процесс (.tran)","Частотный анализ (.ac)","DC sweep (.dc)"}; AnalysisBox.SelectedIndex=0;
        ExecutableBox.Text=_ngspice.FindExecutable()??"ngspice.exe не найден"; _initializing=false; UpdateNetlist();
    }
    private SpiceAnalysisOptions Options()
    {
        var tokens=ParametersBox.Text.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        return AnalysisBox.SelectedIndex switch{1=>SpiceAnalysisOptions.Transient(tokens.ElementAtOrDefault(0)??"10u",tokens.ElementAtOrDefault(1)??"10m"),2=>SpiceAnalysisOptions.Ac(tokens.ElementAtOrDefault(0)??"50",tokens.ElementAtOrDefault(1)??"10",tokens.ElementAtOrDefault(2)??"100Meg"),3=>SpiceAnalysisOptions.Dc(tokens.ElementAtOrDefault(0)??"V1",tokens.ElementAtOrDefault(1)??"0",tokens.ElementAtOrDefault(2)??"12",tokens.ElementAtOrDefault(3)??".1"),_=>SpiceAnalysisOptions.OperatingPoint()};
    }
    private void Analysis_Changed(object sender,SelectionChangedEventArgs e){if(_initializing)return;_initializing=true;ParametersBox.Text=AnalysisBox.SelectedIndex switch{1=>"10u 10m",2=>"50 10 100Meg",3=>"V1 0 12 .1",_=>""};_initializing=false;UpdateNetlist();}
    private void Parameters_Changed(object sender,TextChangedEventArgs e){if(!_initializing)UpdateNetlist();}
    private void UpdateNetlist(){if(!IsInitialized)return;NetlistBox.Text=_netlist.Generate(_document,_projectName,Options());}
    private void Browse_Click(object sender,RoutedEventArgs e){var d=new OpenFileDialog{Filter="ngspice executable (ngspice.exe)|ngspice.exe|Программы (*.exe)|*.exe"};if(d.ShowDialog(this)==true)ExecutableBox.Text=d.FileName;}
    private async void Run_Click(object sender,RoutedEventArgs e)
    {
        try{RunButton.IsEnabled=false;RunButton.Content="Расчёт…";StatusText.Text="ngspice выполняет пакетный расчёт";LogBox.Text="Запуск…";
            _result=await _ngspice.RunAsync(NetlistBox.Text,ExecutableBox.Text);LogBox.Text=_result.Log;ResultsGrid.ItemsSource=_result.Series;SeriesBox.ItemsSource=_result.Series.Skip(1).DefaultIfEmpty(_result.Series.FirstOrDefault()).Where(s=>s is not null);SeriesBox.DisplayMemberPath="Name";SeriesBox.SelectedIndex=0;StatusText.Text=_result.Success?$"Готово · {_result.Series.Count} величин · {_result.Duration.TotalMilliseconds:F0} мс":$"ngspice завершён с кодом {_result.ExitCode}";DrawPlot();}
        catch(Exception ex){LogBox.Text=ex.ToString();StatusText.Text="Ошибка запуска";MessageBox.Show(this,ex.Message,"ngspice",MessageBoxButton.OK,MessageBoxImage.Error);}finally{RunButton.IsEnabled=true;RunButton.Content="▶  Запустить";}
    }
    private void Series_Changed(object sender,SelectionChangedEventArgs e)=>DrawPlot();
    private void Plot_SizeChanged(object sender,SizeChangedEventArgs e)=>DrawPlot();
    private void DrawPlot()
    {
        if(PlotCanvas is null)return;PlotCanvas.Children.Clear();var w=PlotCanvas.ActualWidth;var h=PlotCanvas.ActualHeight;if(w<40||h<40)return;
        for(var i=1;i<5;i++){var x=w*i/5;var y=h*i/5;PlotCanvas.Children.Add(new Line{X1=x,Y1=0,X2=x,Y2=h,Stroke=new SolidColorBrush(Color.FromRgb(25,45,60)),StrokeThickness=1});PlotCanvas.Children.Add(new Line{X1=0,Y1=y,X2=w,Y2=y,Stroke=new SolidColorBrush(Color.FromRgb(25,45,60)),StrokeThickness=1});}
        if(SeriesBox.SelectedItem is not NgSpiceSeries series||series.Values.Count==0)return;var values=series.Values;var min=values.Min();var max=values.Max();if(Math.Abs(max-min)<1e-18){min-=1;max+=1;}var poly=new Polyline{Stroke=new SolidColorBrush(Color.FromRgb(66,217,183)),StrokeThickness=2};for(var i=0;i<values.Count;i++){var x=values.Count==1?w/2:i*w/(values.Count-1);var y=h-8-(values[i]-min)/(max-min)*(h-16);poly.Points.Add(new Point(x,y));}PlotCanvas.Children.Add(poly);
        PlotCanvas.Children.Add(new TextBlock{Text=$"{series.Name}   min {series.Minimum:G5}   max {series.Maximum:G5}",Foreground=new SolidColorBrush(Color.FromRgb(145,161,183)),FontSize=10,Margin=new Thickness(9)});
    }
}
