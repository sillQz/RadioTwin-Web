using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin;

public partial class PcbEditorWindow : Window
{
    private Window DialogOwner => UiOwner.Resolve(this);
    private const double Scale=10;private const double MarginPx=50;private readonly PcbDesignService _service=new();private readonly KiCadFootprintImportService _footprintImport=new();private readonly ManufacturingExportService _manufacturing=new();private readonly SchematicDocument _schematic;private readonly WorkspaceContext _context;private PcbFootprint? _selected;private PcbFootprint? _drag;private Point _dragStart;private double _startX,_startY;private PadHandle? _routeStart;private bool _viaMode;private bool _updating;
    public PcbDocument Document{get;} public Assembly3DDocument AssemblyDocument{get;}
    public PcbEditorWindow(PcbDocument document,SchematicDocument schematic,Assembly3DDocument? assembly=null):this(WorkspaceContext.Standalone("Проект",schematic,document,assembly)){ }
    public PcbEditorWindow(WorkspaceContext context){InitializeComponent();_context=context;Document=context.Pcb;_schematic=context.Schematic;AssemblyDocument=context.Assembly;BoardWidthBox.Text=Document.Width.ToString("F1",CultureInfo.InvariantCulture);BoardHeightBox.Text=Document.Height.ToString("F1",CultureInfo.InvariantCulture);PcbCanvas.MouseMove+=Canvas_MouseMove;Render();}

    private void Render()
    {
        PcbCanvas.Children.Clear();PcbCanvas.Width=Math.Max(900,Document.Width*Scale+MarginPx*2);PcbCanvas.Height=Math.Max(650,Document.Height*Scale+MarginPx*2);
        var board=new Border{Width=Document.Width*Scale,Height=Document.Height*Scale,CornerRadius=new CornerRadius(5),BorderBrush=new SolidColorBrush(Color.FromRgb(55,153,124)),BorderThickness=new Thickness(2),Background=new LinearGradientBrush(Color.FromRgb(15,62,55),Color.FromRgb(9,39,38),45),Effect=new System.Windows.Media.Effects.DropShadowEffect{Color=Color.FromRgb(20,210,170),BlurRadius=18,Opacity=.15,ShadowDepth=0}};Canvas.SetLeft(board,MarginPx);Canvas.SetTop(board,MarginPx);PcbCanvas.Children.Add(board);
        foreach(var pair in _service.GetRatsnest(Document)){var line=MakeLine(pair.From.X,pair.From.Y,pair.To.X,pair.To.Y,new SolidColorBrush(Color.FromArgb(150,240,179,90)),1);line.StrokeDashArray=[4,4];line.IsHitTestVisible=false;PcbCanvas.Children.Add(line);}
        foreach(var track in Document.Tracks){var color=track.Layer=="F.Cu"?Color.FromRgb(255,91,105):Color.FromRgb(65,145,255);var line=MakeLine(track.StartX,track.StartY,track.EndX,track.EndY,new SolidColorBrush(color),Math.Max(2,track.Width*Scale));line.Tag=track;line.Cursor=Cursors.Hand;line.MouseLeftButtonDown+=(s,e)=>{if(Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){Document.Tracks.Remove(track);Render();}e.Handled=true;};PcbCanvas.Children.Add(line);}
        foreach(var via in Document.Vias){var e=new Ellipse{Width=via.Diameter*Scale,Height=via.Diameter*Scale,Fill=new SolidColorBrush(Color.FromRgb(223,180,79)),Stroke=new SolidColorBrush(Color.FromRgb(56,36,14)),StrokeThickness=Math.Max(1,(via.Diameter-via.Drill)*Scale/2)};Canvas.SetLeft(e,Px(via.X)-e.Width/2);Canvas.SetTop(e,Px(via.Y)-e.Height/2);PcbCanvas.Children.Add(e);}
        foreach(var footprint in Document.Footprints)DrawFootprint(footprint);
        FootprintList.ItemsSource=null;FootprintList.ItemsSource=Document.Footprints;BoardSummary.Text=$"{Document.Width:F0} × {Document.Height:F0} мм · {Document.Footprints.Count} элементов";StatusText.Text=$"Дорожек: {Document.Tracks.Count} · переходных: {Document.Vias.Count} · ratsnest: {_service.GetRatsnest(Document).Count}";
    }

    private void DrawFootprint(PcbFootprint f)
    {
        double centerX=Px(f.X),centerY=Px(f.Y);var outline=new Border{Width=80,Height=56,BorderBrush=new SolidColorBrush(f.IsSelected?Color.FromRgb(77,224,189):Color.FromArgb(170,220,230,240)),BorderThickness=new Thickness(f.IsSelected?2:1),CornerRadius=new CornerRadius(3),Background=new SolidColorBrush(Color.FromArgb(f.IsSelected?(byte)40:(byte)16,77,224,189)),Tag=f,Cursor=Cursors.SizeAll,RenderTransformOrigin=new Point(.5,.5),RenderTransform=new RotateTransform(f.Rotation)};Canvas.SetLeft(outline,centerX-40);Canvas.SetTop(outline,centerY-28);outline.MouseLeftButtonDown+=Footprint_MouseDown;outline.MouseMove+=Footprint_MouseMove;outline.MouseLeftButtonUp+=Footprint_MouseUp;PcbCanvas.Children.Add(outline);
        var text=new TextBlock{Text=f.Reference,Foreground=new SolidColorBrush(Color.FromRgb(232,241,250)),FontWeight=FontWeights.Bold,FontSize=10,IsHitTestVisible=false};Canvas.SetLeft(text,centerX-18);Canvas.SetTop(text,centerY-8);PcbCanvas.Children.Add(text);
        foreach(var pad in f.Pads){var pos=PcbDesignService.PadPosition(f,pad);var shape=new Border{Width=pad.Width*Scale,Height=pad.Height*Scale,CornerRadius=new CornerRadius(pad.Shape=="Circle"?pad.Width*Scale/2:3),Background=new SolidColorBrush(Color.FromRgb(223,180,79)),BorderBrush=new SolidColorBrush(Color.FromRgb(255,222,133)),BorderThickness=new Thickness(1),Tag=new PadHandle(f,pad),ToolTip=$"{f.Reference}.{pad.Number} · {pad.NetName}",Cursor=Cursors.Cross};Canvas.SetLeft(shape,Px(pos.X)-shape.Width/2);Canvas.SetTop(shape,Px(pos.Y)-shape.Height/2);shape.MouseLeftButtonDown+=Pad_MouseDown;PcbCanvas.Children.Add(shape);}
    }
    private Line MakeLine(double x1,double y1,double x2,double y2,Brush brush,double width)=>new(){X1=Px(x1),Y1=Px(y1),X2=Px(x2),Y2=Px(y2),Stroke=brush,StrokeThickness=width,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round};

    private void Pad_MouseDown(object sender,MouseButtonEventArgs e)
    {
        if((sender as FrameworkElement)?.Tag is not PadHandle pad)return;if(_routeStart is null){_routeStart=pad;RouteHint.Text=$"Трасса {pad.Pad.NetName}: выберите конечную площадку · Esc — отмена";}else{if(_routeStart.Footprint!=pad.Footprint||_routeStart.Pad!=pad.Pad){if(!string.IsNullOrWhiteSpace(_routeStart.Pad.NetName)&&!string.IsNullOrWhiteSpace(pad.Pad.NetName)&&_routeStart.Pad.NetName!=pad.Pad.NetName){MessageBox.Show(DialogOwner,"Нельзя соединить площадки разных цепей.","Трассировка",MessageBoxButton.OK,MessageBoxImage.Warning);}else{var a=PcbDesignService.PadPosition(_routeStart.Footprint,_routeStart.Pad);var b=PcbDesignService.PadPosition(pad.Footprint,pad.Pad);Document.Tracks.Add(new(){StartX=a.X,StartY=a.Y,EndX=b.X,EndY=b.Y,Width=ReadDouble(TrackWidthBox.Text,.25),Layer=SelectedLayer,NetName=_routeStart.Pad.NetName});}}_routeStart=null;RouteHint.Text="";}Select(pad.Footprint);Render();e.Handled=true;
    }
    private void Footprint_MouseDown(object sender,MouseButtonEventArgs e){if((sender as FrameworkElement)?.Tag is not PcbFootprint f)return;Select(f);_drag=f;_dragStart=e.GetPosition(PcbCanvas);_startX=f.X;_startY=f.Y;(sender as UIElement)?.CaptureMouse();e.Handled=true;}
    private void Footprint_MouseMove(object sender,MouseEventArgs e){if(_drag is null||e.LeftButton!=MouseButtonState.Pressed)return;var p=e.GetPosition(PcbCanvas);_drag.X=Math.Clamp(Snap(_startX+(p.X-_dragStart.X)/Scale),0,Document.Width);_drag.Y=Math.Clamp(Snap(_startY+(p.Y-_dragStart.Y)/Scale),0,Document.Height);Render();}
    private void Footprint_MouseUp(object sender,MouseButtonEventArgs e){_drag=null;(sender as UIElement)?.ReleaseMouseCapture();}
    private void Select(PcbFootprint? f){foreach(var item in Document.Footprints)item.IsSelected=item==f;_selected=f;_updating=true;InspectorPanel.IsEnabled=f is not null;InspectorTitle.Text=f is null?"Объект не выбран":f.Reference;FootprintNameBox.Text=f?.Name??"";SideBox.SelectedIndex=f?.Side=="B.Cu"?1:0;XBox.Text=f?.X.ToString("F2",CultureInfo.InvariantCulture)??"";YBox.Text=f?.Y.ToString("F2",CultureInfo.InvariantCulture)??"";_updating=false;}

    private void Generate_Click(object sender,RoutedEventArgs e){if(Document.Footprints.Count>0&&MessageBox.Show(DialogOwner,"Пересоздать PCB из электрической схемы? Существующая разводка будет удалена.","Синхронизация PCB",MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;_service.GenerateFromSchematic(_schematic,Document);Select(null);Render();}
    private void Rotate_Click(object sender,RoutedEventArgs e){if(_selected is null)return;_selected.Rotation=(_selected.Rotation+90)%360;Render();}
    private void Via_Click(object sender,RoutedEventArgs e){_viaMode=!_viaMode;ViaButton.Background=new SolidColorBrush(_viaMode?Color.FromRgb(77,224,189):Color.FromRgb(22,34,50));ViaButton.Foreground=new SolidColorBrush(_viaMode?Color.FromRgb(6,22,17):Color.FromRgb(234,241,251));RouteHint.Text=_viaMode?"Режим переходных отверстий: щёлкните внутри платы":"";}
    private void Delete_Click(object sender,RoutedEventArgs e){if(_selected is null)return;Document.Footprints.Remove(_selected);Select(null);Render();}
    private void Drc_Click(object sender,RoutedEventArgs e){var issues=_service.Check(Document);DrcList.ItemsSource=issues;StatusText.Text=issues.Count==0?"DRC: нарушений нет":$"DRC: {issues.Count} замечаний, {issues.Count(i=>i.Severity=="ERROR")} ошибок";}
    private void Open3D_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("3d"))new DigitalTwin3DWindow(_context){Owner=this}.ShowDialog();}
    private void OpenSchematic_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("schematic"))new SchematicEditorWindow(_context){Owner=this}.ShowDialog();}
    private async void ImportFootprint_Click(object sender,RoutedEventArgs e){var d=new OpenFileDialog{Filter="KiCad footprint (*.kicad_mod)|*.kicad_mod"};if(d.ShowDialog(DialogOwner)!=true)return;try{var template=await _footprintImport.ImportAsync(d.FileName);Document.FootprintLibrary.Add(template);if(_selected is not null)KiCadFootprintImportService.Apply(template,_selected);Render();StatusText.Text=_selected is null?$"Добавлен footprint {template.Name} в библиотеку":$"{template.Name} применён к {_selected.Reference}";}catch(Exception ex){MessageBox.Show(DialogOwner,ex.Message,"Импорт .kicad_mod",MessageBoxButton.OK,MessageBoxImage.Error);}}
    private async void Manufacturing_Click(object sender,RoutedEventArgs e){var d=new SaveFileDialog{Filter="Производственный пакет (*.zip)|*.zip",FileName="RadioTwin-Gerber.zip"};if(d.ShowDialog(DialogOwner)!=true)return;try{var result=await _manufacturing.ExportZipAsync(d.FileName,_context.ProjectName,Document);StatusText.Text=$"Gerber/Excellon: {result.GerberFiles} слоя, {result.DrillHits} отверстий · {result.ArchivePath}";}catch(Exception ex){MessageBox.Show(DialogOwner,ex.Message,"Экспорт производства",MessageBoxButton.OK,MessageBoxImage.Error);}}
    private void Canvas_MouseDown(object sender,MouseButtonEventArgs e){if(e.Source!=PcbCanvas)return;var p=e.GetPosition(PcbCanvas);double x=(p.X-MarginPx)/Scale,y=(p.Y-MarginPx)/Scale;if(_viaMode&&x>=0&&y>=0&&x<=Document.Width&&y<=Document.Height){Document.Vias.Add(new(){X=Snap(x),Y=Snap(y)});Render();}else{Select(null);Render();}}
    private void Canvas_MouseMove(object sender,MouseEventArgs e){var p=e.GetPosition(PcbCanvas);CursorText.Text=$"X {(p.X-MarginPx)/Scale:F2}  Y {(p.Y-MarginPx)/Scale:F2} mm";}
    private void FootprintList_Changed(object sender,SelectionChangedEventArgs e){if(FootprintList.SelectedItem is PcbFootprint f){Select(f);Render();}}
    private void Inspector_Changed(object sender,RoutedEventArgs e){if(_updating||_selected is null)return;_selected.Name=FootprintNameBox.Text;_selected.Side=SideBox.SelectedIndex==1?"B.Cu":"F.Cu";_selected.X=Math.Clamp(ReadDouble(XBox.Text,_selected.X),0,Document.Width);_selected.Y=Math.Clamp(ReadDouble(YBox.Text,_selected.Y),0,Document.Height);Render();}
    private void BoardSize_Changed(object sender,RoutedEventArgs e){Document.Width=Math.Max(10,ReadDouble(BoardWidthBox.Text,Document.Width));Document.Height=Math.Max(10,ReadDouble(BoardHeightBox.Text,Document.Height));Render();}
    protected override void OnPreviewKeyDown(KeyEventArgs e){base.OnPreviewKeyDown(e);if(e.Key==Key.Escape){_routeStart=null;_viaMode=false;RouteHint.Text="";Render();}if(e.Key==Key.Delete&&Keyboard.FocusedElement is not TextBox)Delete_Click(this,new RoutedEventArgs());}
    private string SelectedLayer=>(LayerBox.SelectedItem as ComboBoxItem)?.Content?.ToString()??"F.Cu";private static double ReadDouble(string text,double fallback)=>double.TryParse(text.Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out var v)?v:fallback;private static double Snap(double v)=>Math.Round(v*2)/2;private static double Px(double mm)=>MarginPx+mm*Scale;private sealed record PadHandle(PcbFootprint Footprint,PcbPad Pad);
}
