using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin;

public partial class EngineeringAnalysisWindow : Window, IWorkspaceLifecycle
{
    private Window DialogOwner => UiOwner.Resolve(this);
    private readonly IReadOnlyList<ComponentNode> _nodes;private readonly IReadOnlyList<Connection> _connections;private readonly IReadOnlyList<ScenarioState> _scenarios;private readonly SchematicDocument _schematic;private readonly PcbDocument _pcb;private readonly Assembly3DDocument _assembly;private readonly WorkspaceContext _context;private readonly EngineeringAnalysisService _service=new();private IReadOnlyList<ScenarioSweepPoint> _points=[];
    public EngineeringAnalysisWindow(IEnumerable<ComponentNode> nodes,IEnumerable<Connection> connections,IEnumerable<ScenarioState> scenarios,SchematicDocument schematic,PcbDocument pcb,Assembly3DDocument assembly)
    :this(new WorkspaceContext("Проект",new(nodes),new(connections),new(scenarios),schematic,pcb,assembly)){ }
    public EngineeringAnalysisWindow(WorkspaceContext context)
    {InitializeComponent();_context=context;_nodes=context.Nodes;_connections=context.Connections;_scenarios=context.Scenarios;_schematic=context.Schematic;_pcb=context.Pcb;_assembly=context.Assembly;ScenarioBox.ItemsSource=_scenarios.Count>0?_scenarios:[new ScenarioState{Key="interference",Name="Внешние помехи",Description="Проверочный сценарий"}];ScenarioBox.SelectedIndex=0;VerificationList.ItemsSource=_service.Verify(_nodes,_connections,_schematic,_pcb,_assembly);Loaded+=(_,_)=>RunSweep();}
    private void Schematic_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("schematic"))new SchematicEditorWindow(_context){Owner=this}.ShowDialog();}
    private void Pcb_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("pcb"))new PcbEditorWindow(_context){Owner=this}.ShowDialog();}
    private void ThreeD_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("3d"))new DigitalTwin3DWindow(_context){Owner=this}.ShowDialog();}
    public void ActivateWorkspace()=>RunSweep();
    public void DeactivateWorkspace(){ }
    private void RunSweep_Click(object sender,RoutedEventArgs e)=>RunSweep();private void Plot_SizeChanged(object sender,SizeChangedEventArgs e)=>Draw();
    private void RunSweep(){if(ScenarioBox.SelectedItem is not ScenarioState scenario)return;_points=_service.Sweep(_nodes,_connections,scenario.Key);SweepGrid.ItemsSource=_points;StatusText.Text=$"{scenario.Name}: {_points.Count} расчётных точек";Draw();}
    private void Draw(){DrawPlot(SignalPlot,_points.Select(p=>p.SnrDb).ToList(),_points.Select(p=>p.SignalDbm).ToList(),Color.FromRgb(70,221,185),Color.FromRgb(77,151,255),"SNR dB","Signal dBm");DrawPlot(FailurePlot,_points.Select(p=>p.TemperatureC).ToList(),_points.Select(p=>Math.Log10(Math.Max(1e-12,p.Ber))).ToList(),Color.FromRgb(255,139,96),Color.FromRgb(224,101,209),"Температура °C","log₁₀(BER)");}
    private static void DrawPlot(Canvas canvas,IReadOnlyList<double> a,IReadOnlyList<double> b,Color ca,Color cb,string la,string lb){canvas.Children.Clear();var w=canvas.ActualWidth;var h=canvas.ActualHeight;if(w<60||h<50||a.Count<2)return;for(var i=0;i<=5;i++){var y=12+(h-28)*i/5;canvas.Children.Add(new Line{X1=42,Y1=y,X2=w-10,Y2=y,Stroke=new SolidColorBrush(Color.FromRgb(28,49,66)),StrokeThickness=1});}void Curve(IReadOnlyList<double> values,Color color){var min=values.Min();var max=values.Max();if(Math.Abs(max-min)<1e-12){min-=1;max+=1;}var p=new Polyline{Stroke=new SolidColorBrush(color),StrokeThickness=2};for(var i=0;i<values.Count;i++)p.Points.Add(new Point(42+(w-52)*i/(values.Count-1),h-16-(values[i]-min)/(max-min)*(h-32)));canvas.Children.Add(p);}Curve(a,ca);Curve(b,cb);var label=new TextBlock{Text=$"● {la}     ◆ {lb}     severity →",Foreground=new SolidColorBrush(Color.FromRgb(155,174,191)),FontSize=10};Canvas.SetLeft(label,48);Canvas.SetTop(label,9);canvas.Children.Add(label);}
    private async void Export_Click(object sender,RoutedEventArgs e){if(_points.Count==0)return;var d=new SaveFileDialog{Filter="CSV (*.csv)|*.csv",FileName="radiotwin-sweep.csv"};if(d.ShowDialog(DialogOwner)!=true)return;var sb=new StringBuilder("severity,signal_dbm,snr_db,ber,temperature_c,power_factor,health\n");foreach(var p in _points)sb.AppendLine(string.Join(',',new[]{F(p.Severity),F(p.SignalDbm),F(p.SnrDb),p.Ber.ToString("G9",CultureInfo.InvariantCulture),F(p.TemperatureC),F(p.PowerFactor),p.Health}));await File.WriteAllTextAsync(d.FileName,sb.ToString(),new UTF8Encoding(false));StatusText.Text="CSV экспортирован";}
    private static string F(double v)=>v.ToString("G9",CultureInfo.InvariantCulture);
}
