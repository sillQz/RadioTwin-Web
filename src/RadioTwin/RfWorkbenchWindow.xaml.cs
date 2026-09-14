using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using RadioTwin.Services;
using RadioTwin.Models;

namespace RadioTwin;

public partial class RfWorkbenchWindow : Window, IWorkspaceLifecycle
{
    private readonly RfEngineeringService _service=new();private readonly WorkspaceContext _context;private RfCalculationResult? _result;private IReadOnlyList<RfSweepPoint> _sweep=[];
    public RfWorkbenchWindow():this(WorkspaceContext.Standalone("Проект",new SchematicDocument())){ }
    public RfWorkbenchWindow(WorkspaceContext context){InitializeComponent();_context=context;Loaded+=(_,_)=>Calculate();}
    private void Schematic_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("schematic"))new SchematicEditorWindow(_context){Owner=this}.ShowDialog();}
    private void Pcb_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("pcb"))new PcbEditorWindow(_context){Owner=this}.ShowDialog();}
    private void ThreeD_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("3d"))new DigitalTwin3DWindow(_context){Owner=this}.ShowDialog();}
    private void Solvers_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("solvers"))new SolverCenterWindow(_context){Owner=this}.ShowDialog();}
    public void ActivateWorkspace()=>Calculate();
    public void DeactivateWorkspace(){ }
    private void Calculate_Click(object sender,RoutedEventArgs e)=>Calculate();private void Plot_SizeChanged(object sender,SizeChangedEventArgs e)=>DrawPlots();
    private void Calculate(){var f=D(FrequencyBox.Text,2400);var span=D(SpanBox.Text,1000);var er=D(ErBox.Text,4.2);var h=D(HeightBox.Text,1.6);var w=D(WidthBox.Text,3);var copper=D(CopperBox.Text,35);var length=D(LengthBox.Text,50);var lr=D(LoadRBox.Text,50);var lx=D(LoadXBox.Text,0);_result=_service.Calculate(f,er,h,w,copper,length,lr,lx,D(DistanceBox.Text,1),D(TxPowerBox.Text,20),D(TxGainBox.Text,3),D(RxGainBox.Text,3));_sweep=_service.Sweep(f,span,er,h,w,copper,length,lr,lx);MetricsList.ItemsSource=new[]{new Metric("Z₀",$"{_result.CharacteristicImpedanceOhm:F2} Ω"),new Metric("εeff",$"{_result.EffectivePermittivity:F3}"),new Metric("λg",$"{_result.GuidedWavelengthMm:F2} мм"),new Metric("Задержка",$"{_result.DelayPs:F1} пс"),new Metric("КСВН",$"{_result.Vswr:F2}"),new Metric("Return loss",$"{_result.ReturnLossDb:F2} dB"),new Metric("FSPL",$"{_result.FreeSpaceLossDb:F2} dB"),new Metric("Prx",$"{_result.ReceivedPowerDbm:F2} dBm")};var good=_result.Vswr<=1.5;MatchStatus.Text=good?"СОГЛАСОВАНИЕ В НОРМЕ":"ТРЕБУЕТСЯ СОГЛАСОВАНИЕ";MatchDetail.Text=$"|Γ|={_result.GammaMagnitude:F3}, фаза {_result.GammaPhaseDeg:F1}°. Потери линии {_result.ConductorLossDb:F3} dB.";MatchCard.Background=new SolidColorBrush(good?Color.FromRgb(16,36,31):Color.FromRgb(52,42,22));DrawPlots();}
    private void DrawPlots(){DrawSweep();DrawSmith();}
    private void DrawSweep(){SweepPlot.Children.Clear();var w=SweepPlot.ActualWidth;var h=SweepPlot.ActualHeight;if(w<40||h<40||_sweep.Count==0)return;for(var i=0;i<=5;i++){var y=10+(h-25)*i/5;SweepPlot.Children.Add(new Line{X1=42,Y1=y,X2=w-8,Y2=y,Stroke=new SolidColorBrush(Color.FromRgb(28,49,66)),StrokeThickness=1});var label=new System.Windows.Controls.TextBlock{Text=$"{-i*10} dB",Foreground=new SolidColorBrush(Color.FromRgb(110,132,151)),FontSize=9};Canvas.SetLeft(label,3);Canvas.SetTop(label,y-7);SweepPlot.Children.Add(label);}var poly=new Polyline{Stroke=new SolidColorBrush(Color.FromRgb(70,181,255)),StrokeThickness=2};for(var i=0;i<_sweep.Count;i++){var x=42+(w-50)*i/(_sweep.Count-1);var y=10+Math.Clamp(-_sweep[i].S11Db/50,0,1)*(h-25);poly.Points.Add(new Point(x,y));}SweepPlot.Children.Add(poly);var marker=new System.Windows.Controls.TextBlock{Text=$"S11 @ {_sweep[_sweep.Count/2].FrequencyMhz:F0} МГц = {_sweep[_sweep.Count/2].S11Db:F1} dB",Foreground=new SolidColorBrush(Color.FromRgb(190,225,249)),FontSize=10};Canvas.SetRight(marker,12);Canvas.SetTop(marker,12);SweepPlot.Children.Add(marker);}
    private void DrawSmith(){SmithPlot.Children.Clear();var w=SmithPlot.ActualWidth;var h=SmithPlot.ActualHeight;if(w<50||h<50||_result is null)return;var size=Math.Min(w,h)-24;var cx=w/2;var cy=h/2;void Circle(double x,double y,double d,Color c,double opacity=.55){var e=new Ellipse{Width=d,Height=d,Stroke=new SolidColorBrush(c),StrokeThickness=1,Opacity=opacity};Canvas.SetLeft(e,x-d/2);Canvas.SetTop(e,y-d/2);SmithPlot.Children.Add(e);}Circle(cx,cy,size,Color.FromRgb(83,113,139),.9);SmithPlot.Children.Add(new Line{X1=cx-size/2,Y1=cy,X2=cx+size/2,Y2=cy,Stroke=new SolidColorBrush(Color.FromRgb(63,91,116)),StrokeThickness=1});foreach(var r in new[]{.2,.5,1.0,2.0,5.0}){var center=size/2*r/(1+r);var radius=size/2/(1+r);Circle(cx-size/2+center,cy,radius*2,Color.FromRgb(42,71,94),.6);}var angle=_result.GammaPhaseDeg*Math.PI/180;var px=cx+_result.GammaMagnitude*Math.Cos(angle)*size/2;var py=cy-_result.GammaMagnitude*Math.Sin(angle)*size/2;Circle(px,py,11,Color.FromRgb(70,221,185),1);var label=new System.Windows.Controls.TextBlock{Text=$"Γ {_result.GammaMagnitude:F3} ∠ {_result.GammaPhaseDeg:F1}°",Foreground=new SolidColorBrush(Color.FromRgb(190,235,225)),FontSize=10};Canvas.SetLeft(label,px+8);Canvas.SetTop(label,py-18);SmithPlot.Children.Add(label);}
    private static double D(string text,double fallback)=>double.TryParse(text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var value)?value:fallback;private sealed record Metric(string Name,string Value);
}
