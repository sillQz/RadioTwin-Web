using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.IO;
using IOPath = System.IO.Path;
using Microsoft.Win32;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin;

public partial class SolverCenterWindow : Window, IWorkspaceLifecycle
{
    private Window DialogOwner => UiOwner.Resolve(this);
    private readonly WorkspaceContext _context;private readonly MeshThermalSolver _solver=new();private ThermalMeshResult? _result;private List<SolverAdapter> _adapters=[];
    public SolverCenterWindow(WorkspaceContext context){InitializeComponent();_context=context;LoadAdapters();Loaded+=(_,_)=>Solve();}
    private void Solve_Click(object sender,RoutedEventArgs e)=>Solve();
    private void Solve(){var columns=ReadInt(ColumnsBox.Text,64);var rows=ReadInt(RowsBox.Text,40);_result=_solver.Solve(_context.Pcb,_context.Schematic,_context.Assembly,columns,rows);MetricsText.Text=$"min  {_result.MinimumC:F2} °C\nmean {_result.AverageC:F2} °C\nmax  {_result.MaximumC:F2} °C\niter {_result.Iterations}\nres  {_result.ResidualC:G3} °C";StatusText.Text=$"Thermal FDM: {_result.Columns} × {_result.Rows}, hotspot {_result.MaximumC:F1} °C";DrawHeatmap();}
    private void DrawHeatmap(){HeatmapCanvas.Children.Clear();if(_result is null||HeatmapCanvas.ActualWidth<20||HeatmapCanvas.ActualHeight<20)return;var cw=HeatmapCanvas.ActualWidth/_result.Columns;var ch=HeatmapCanvas.ActualHeight/_result.Rows;var range=Math.Max(.001,_result.MaximumC-_result.MinimumC);for(var y=0;y<_result.Rows;y++)for(var x=0;x<_result.Columns;x++){var t=(_result.Temperatures[y*_result.Columns+x]-_result.MinimumC)/range;var color=ThermalColor(t);var rect=new Rectangle{Width=cw+.5,Height=ch+.5,Fill=new SolidColorBrush(color),ToolTip=$"X {x*_result.CellWidthMm:F1} мм · Y {y*_result.CellHeightMm:F1} мм · {_result.Temperatures[y*_result.Columns+x]:F2} °C"};Canvas.SetLeft(rect,x*cw);Canvas.SetTop(rect,y*ch);HeatmapCanvas.Children.Add(rect);}}
    private static Color ThermalColor(double value){value=Math.Clamp(value,0,1);return value<.5?Color.FromRgb((byte)(20+80*value*2),(byte)(80+150*value*2),(byte)(190-70*value*2)):Color.FromRgb((byte)(100+155*(value-.5)*2),(byte)(230-190*(value-.5)*2),(byte)(120-80*(value-.5)*2));}
    private void Heatmap_SizeChanged(object sender,SizeChangedEventArgs e)=>DrawHeatmap();
    private async void ExportCsv_Click(object sender,RoutedEventArgs e){if(_result is null)return;var d=new SaveFileDialog{Filter="CSV (*.csv)|*.csv",FileName="thermal-mesh.csv"};if(d.ShowDialog(DialogOwner)!=true)return;var sb=new StringBuilder("x_mm,y_mm,temperature_c\n");for(var y=0;y<_result.Rows;y++)for(var x=0;x<_result.Columns;x++)sb.AppendLine(string.Create(CultureInfo.InvariantCulture,$"{x*_result.CellWidthMm:G9},{y*_result.CellHeightMm:G9},{_result.Temperatures[y*_result.Columns+x]:G9}"));await File.WriteAllTextAsync(d.FileName,sb.ToString(),new UTF8Encoding(false));StatusText.Text="Сетка экспортирована: "+d.FileName;}
    private void LoadAdapters(){_adapters=[new("CAD","OpenCascade","NURBS, булевы операции и точный STEP/B-Rep","DRAWEXE","RADIOTWIN_OPENCASCADE","Не проверен"),new("CAM","KiCad GerbView","CAM/DFM-проверка Gerber/Excellon","gerbview","RADIOTWIN_CAM","Не проверен"),new("CFD","OpenFOAM","Поток воздуха и сопряжённый теплообмен","simpleFoam","RADIOTWIN_OPENFOAM","Не проверен"),new("FEA","CalculiX","Прочность, деформации и термоупругость","ccx","RADIOTWIN_CALCULIX","Не проверен"),new("FEA","Elmer","Тепло, механика и мультифизика","ElmerSolver","RADIOTWIN_ELMER","Не проверен"),new("EMC","openEMS","Полноволновой FDTD-анализ","openEMS","RADIOTWIN_OPENEMS","Не проверен")];AdaptersGrid.ItemsSource=_adapters;}
    private void Probe_Click(object sender,RoutedEventArgs e){_adapters=_adapters.Select(a=>a with{Status=FindTool(a.Executable,a.EnvironmentKey)}).ToList();AdaptersGrid.ItemsSource=_adapters;StatusText.Text="Проверка CAD/CAM/CAE-инструментов завершена";}
    private static string FindTool(string executable,string environmentKey){var configured=Environment.GetEnvironmentVariable(environmentKey);if(!string.IsNullOrWhiteSpace(configured)&&(File.Exists(configured)||Directory.Exists(configured)))return"Настроен";var path=Environment.GetEnvironmentVariable("PATH")??"";return path.Split(IOPath.PathSeparator,StringSplitOptions.RemoveEmptyEntries).Any(folder=>File.Exists(IOPath.Combine(folder,executable+".exe"))||File.Exists(IOPath.Combine(folder,executable)))?"Найден в PATH":"Не найден";}
    private void Pcb_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("pcb"))new PcbEditorWindow(_context){Owner=this}.ShowDialog();}
    private void ThreeD_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("3d"))new DigitalTwin3DWindow(_context){Owner=this}.ShowDialog();}
    public void ActivateWorkspace()=>Solve();
    public void DeactivateWorkspace(){ }
    private static int ReadInt(string value,int fallback)=>int.TryParse(value,out var n)?n:fallback;
    private sealed record SolverAdapter(string Domain,string Name,string Purpose,string Executable,string EnvironmentKey,string Status);
}
