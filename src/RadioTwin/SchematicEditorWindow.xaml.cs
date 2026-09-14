using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using Microsoft.Win32;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin;

public partial class SchematicEditorWindow : Window
{
    private const double ComponentWidth = 150;
    private const double ComponentHeight = 100;
    private readonly ComponentImportService _importService = new();
    private readonly KiCadSymbolImportService _kiCadImport = new();
    private readonly SpiceNetlistService _spiceService = new();
    private readonly ElectricalRuleChecker _erc = new();
    private readonly string _projectName;
    private readonly WorkspaceContext _context;
    private readonly ManufacturerModelLibraryService _manufacturerModels = new();
    private readonly ObservableCollection<ElectronicPartDefinition> _library = [];
    private SchematicComponent? _selected;
    private PinHandle? _wireStart;
    private SchematicComponent? _dragComponent;
    private Point _dragStart;
    private double _startX;
    private double _startY;
    private bool _updatingInspector;

    public SchematicDocument Document { get; private set; }
    private Window DialogOwner => UiOwner.Resolve(this);

    public SchematicEditorWindow(SchematicDocument document, string projectName) : this(document,projectName,WorkspaceContext.Standalone(projectName,document)) { }

    public SchematicEditorWindow(WorkspaceContext context) : this(context.Schematic,context.ProjectName,context) { }

    private SchematicEditorWindow(SchematicDocument document, string projectName, WorkspaceContext context)
    {
        InitializeComponent();
        Document = document;
        _projectName = projectName;
        _context = context;
        foreach (var part in SchematicLibrary.BuiltIn) _library.Add(part);
        foreach (var part in Document.ImportedParts) _library.Add(part);
        RefreshCategories();
        RefreshLibrary();
        RenderSheet();
        SheetCanvas.MouseMove += SheetCanvas_MouseMove;
    }

    private void AddPart_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ElectronicPartDefinition part) AddPart(part);
        e.Handled = true;
    }

    private void LibraryList_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (LibraryList.SelectedItem is ElectronicPartDefinition part) AddPart(part);
    }

    private void AddPart(ElectronicPartDefinition part)
    {
        var reference = NextReference(part.Prefix);
        var count = Document.Components.Count;
        var component = new SchematicComponent
        {
            Part = part, Reference = reference, Value = part.DefaultValue,
            X = Snap(90 + count * 30 % 650), Y = Snap(80 + count * 40 % 420)
        };
        Document.Components.Add(component);
        SelectComponent(component);
        RenderSheet();
        StatusText.Text = $"Добавлен {reference}: {part.Name}";
    }

    private string NextReference(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix)) prefix = "X";
        var numbers = Document.Components.Where(c => c.Reference.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(c => int.TryParse(new string(c.Reference.SkipWhile(ch => !char.IsDigit(ch)).ToArray()), out var n) ? n : 0);
        return prefix + (numbers.DefaultIfEmpty(0).Max() + 1);
    }

    private void RenderSheet()
    {
        SheetCanvas.Children.Clear();
        foreach (var wire in Document.Wires) DrawWire(wire);
        foreach (var component in Document.Components) DrawComponent(component);
        EmptyStatus();
        UpdateAnalysis();
    }

    private void DrawWire(SchematicWire wire)
    {
        var fromComponent = Document.Components.FirstOrDefault(c => c.Id == wire.FromComponentId);
        var toComponent = Document.Components.FirstOrDefault(c => c.Id == wire.ToComponentId);
        var fromPin = fromComponent?.Part.Pins.FirstOrDefault(p => p.Number == wire.FromPinNumber);
        var toPin = toComponent?.Part.Pins.FirstOrDefault(p => p.Number == wire.ToPinNumber);
        if (fromComponent is null || toComponent is null || fromPin is null || toPin is null) return;
        var start = AbsolutePinPoint(fromComponent, fromPin);
        var end = AbsolutePinPoint(toComponent, toPin);
        var middleX = Snap((start.X + end.X) / 2);
        var figure = new PathFigure { StartPoint = start };
        figure.Segments.Add(new PolyLineSegment([new Point(middleX,start.Y), new Point(middleX,end.Y), end], true));
        var path = new System.Windows.Shapes.Path { Data = new PathGeometry([figure]), Stroke = new SolidColorBrush(Color.FromRgb(66,217,183)), StrokeThickness = 2, Tag = wire, Cursor = Cursors.Hand };
        path.MouseLeftButtonDown += (_, e) => { if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { Document.Wires.Remove(wire); RenderSheet(); } e.Handled = true; };
        SheetCanvas.Children.Add(path);
        foreach (var p in new[] { start, end }) SheetCanvas.Children.Add(new Ellipse { Width=5,Height=5,Fill=new SolidColorBrush(Color.FromRgb(66,217,183)),Margin=new Thickness(p.X-2.5,p.Y-2.5,0,0),IsHitTestVisible=false });
    }

    private void DrawComponent(SchematicComponent component)
    {
        var root = new Grid { Width = ComponentWidth, Height = ComponentHeight, Tag = component, Background = Brushes.Transparent, Cursor = Cursors.SizeAll };
        Canvas.SetLeft(root, component.X); Canvas.SetTop(root, component.Y);
        root.MouseLeftButtonDown += Component_MouseDown;
        root.MouseMove += Component_MouseMove;
        root.MouseLeftButtonUp += Component_MouseUp;

        if (component.IsSelected)
        {
            root.Children.Add(new Border { Margin=new Thickness(2),CornerRadius=new CornerRadius(6),BorderBrush=new SolidColorBrush(Color.FromArgb(120,66,217,183)),BorderThickness=new Thickness(1),Background=new SolidColorBrush(Color.FromArgb(18,66,217,183)),IsHitTestVisible=false });
        }

        var reference = new TextBlock { Text=component.Reference,Foreground=new SolidColorBrush(Color.FromRgb(234,241,251)),FontWeight=FontWeights.SemiBold,FontSize=10,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,3,0,0),IsHitTestVisible=false };
        var value = new TextBlock { Text=component.Value,Foreground=new SolidColorBrush(Color.FromRgb(130,146,170)),FontSize=9,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,3),IsHitTestVisible=false };
        root.Children.Add(reference); root.Children.Add(value);

        var symbolHost = CreateSymbol(component.Part);
        symbolHost.HorizontalAlignment=HorizontalAlignment.Center; symbolHost.VerticalAlignment=VerticalAlignment.Center;
        symbolHost.RenderTransformOrigin = new Point(.5,.5); symbolHost.RenderTransform = new RotateTransform(component.Rotation);
        root.Children.Add(symbolHost);

        foreach (var pin in component.Part.Pins)
        {
            var point = RelativePinPoint(component.Part, pin);
            var lineEnd = PinLineEnd(pin.Side, point);
            root.Children.Add(new Line { X1=point.X,Y1=point.Y,X2=lineEnd.X,Y2=lineEnd.Y,Stroke=new SolidColorBrush(Color.FromRgb(117,141,169)),StrokeThickness=1.2,IsHitTestVisible=false });
            var ellipse = new Ellipse { Width=11,Height=11,Fill=new SolidColorBrush(Color.FromRgb(12,18,27)),Stroke=new SolidColorBrush(_wireStart is not null && _wireStart.Component.Id==component.Id && _wireStart.Pin.Number==pin.Number ? Color.FromRgb(255,179,90) : Color.FromRgb(66,217,183)),StrokeThickness=2,Cursor=Cursors.Cross,Tag=new PinHandle(component,pin),ToolTip=$"{component.Reference}.{pin.Number}  {pin.Name} · {pin.ElectricalType}" };
            ellipse.HorizontalAlignment=HorizontalAlignment.Left; ellipse.VerticalAlignment=VerticalAlignment.Top; ellipse.Margin=new Thickness(point.X-5.5,point.Y-5.5,0,0); ellipse.MouseLeftButtonDown += Pin_MouseDown; root.Children.Add(ellipse);
            var label = new TextBlock { Text=pin.Name,FontSize=7,Foreground=new SolidColorBrush(Color.FromRgb(108,128,151)),IsHitTestVisible=false };
            label.HorizontalAlignment=HorizontalAlignment.Left;label.VerticalAlignment=VerticalAlignment.Top;
            label.Margin=pin.Side switch { PinSide.Left=>new Thickness(13,point.Y-6,0,0),PinSide.Right=>new Thickness(point.X-30,point.Y-6,0,0),PinSide.Top=>new Thickness(point.X+5,13,0,0),_=>new Thickness(point.X+5,point.Y-13,0,0) };
            root.Children.Add(label);
        }
        SheetCanvas.Children.Add(root);
    }

    private static Canvas CreateSymbol(ElectronicPartDefinition part)
    {
        var c = new Canvas { Width=70, Height=38, IsHitTestVisible=false };
        var stroke = new SolidColorBrush((Color)ColorConverter.ConvertFromString(part.Color));
        void Line(double x1,double y1,double x2,double y2,double thickness=1.8) => c.Children.Add(new Line{X1=x1,Y1=y1,X2=x2,Y2=y2,Stroke=stroke,StrokeThickness=thickness});
        switch (part.SymbolKind)
        {
            case "Resistor":
                c.Children.Add(new Polyline { Points=[new(0,19),new(10,19),new(15,9),new(23,29),new(31,9),new(39,29),new(47,9),new(53,19),new(70,19)],Stroke=stroke,StrokeThickness=1.8 }); break;
            case "Capacitor": case "CapacitorPolar":
                Line(0,19,29,19);Line(29,5,29,33,2.2);Line(41,5,41,33,2.2);Line(41,19,70,19); if(part.SymbolKind=="CapacitorPolar"){Line(18,7,26,7);Line(22,3,22,11);} break;
            case "Inductor":
                Line(0,19,8,19); for(var i=0;i<4;i++)c.Children.Add(new ArcPlaceholder(8+i*13,6,16,26,stroke)); Line(60,19,70,19);break;
            case "Diode": case "Led":
                Line(0,19,23,19);c.Children.Add(new Polygon{Points=[new(23,6),new(23,32),new(48,19)],Stroke=stroke,Fill=Brushes.Transparent,StrokeThickness=1.8});Line(49,5,49,33,2);Line(49,19,70,19);if(part.SymbolKind=="Led"){Line(46,5,58,0);Line(51,10,63,5);}break;
            case "Npn": case "Pnp": case "Nmos":
                c.Children.Add(new Ellipse{Width=34,Height=34,Margin=new Thickness(18,2,0,0),Stroke=stroke,StrokeThickness=1.5});Line(0,19,24,19);Line(24,8,24,30,2);Line(24,13,48,3);Line(24,25,48,35);break;
            case "OpAmp":
                c.Children.Add(new Polygon{Points=[new(15,3),new(15,35),new(58,19)],Stroke=stroke,Fill=Brushes.Transparent,StrokeThickness=1.8});Line(0,12,15,12);Line(0,27,15,27);Line(58,19,70,19);break;
            case "Ground":
                Line(35,0,35,18);Line(18,18,52,18,2);Line(23,24,47,24,2);Line(29,30,41,30,2);break;
            case "VoltageSource": case "CurrentSource":
                c.Children.Add(new Ellipse{Width=34,Height=34,Margin=new Thickness(18,2,0,0),Stroke=stroke,StrokeThickness=1.8});Line(35,0,35,4);Line(35,36,35,38);var tx=new TextBlock{Text=part.SymbolKind=="VoltageSource"?"+ −":"↑",Foreground=stroke,FontWeight=FontWeights.Bold,FontSize=11,Width=34,TextAlignment=TextAlignment.Center,Margin=new Thickness(18,10,0,0)};c.Children.Add(tx);break;
            default:
                c.Children.Add(new Border{Width=48,Height=30,Margin=new Thickness(11,4,0,0),BorderBrush=stroke,BorderThickness=new Thickness(1.8),CornerRadius=new CornerRadius(2)});c.Children.Add(new TextBlock{Text=part.Symbol,Foreground=stroke,Width=48,TextAlignment=TextAlignment.Center,Margin=new Thickness(11,11,0,0),FontWeight=FontWeights.Bold});break;
        }
        return c;
    }

    private void Pin_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PinHandle handle) return;
        if (_wireStart is null)
        {
            _wireStart = handle; ConnectionHint.Text = $"Провод: {handle.Component.Reference}.{handle.Pin.Number} → выберите второй вывод · Esc — отмена";
        }
        else
        {
            if (_wireStart.Component.Id != handle.Component.Id || _wireStart.Pin.Number != handle.Pin.Number)
            {
                var duplicate = Document.Wires.Any(w => Connects(w,_wireStart,handle));
                if (!duplicate) Document.Wires.Add(new SchematicWire{FromComponentId=_wireStart.Component.Id,FromPinNumber=_wireStart.Pin.Number,ToComponentId=handle.Component.Id,ToPinNumber=handle.Pin.Number});
            }
            _wireStart=null;ConnectionHint.Text="";
        }
        SelectComponent(handle.Component);RenderSheet();e.Handled=true;
    }

    private static bool Connects(SchematicWire w, PinHandle a, PinHandle b) =>
        (w.FromComponentId==a.Component.Id&&w.FromPinNumber==a.Pin.Number&&w.ToComponentId==b.Component.Id&&w.ToPinNumber==b.Pin.Number) ||
        (w.FromComponentId==b.Component.Id&&w.FromPinNumber==b.Pin.Number&&w.ToComponentId==a.Component.Id&&w.ToPinNumber==a.Pin.Number);

    private void Component_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not SchematicComponent component || e.OriginalSource is Ellipse) return;
        SelectComponent(component);_dragComponent=component;_dragStart=e.GetPosition(SheetCanvas);_startX=component.X;_startY=component.Y;(sender as UIElement)?.CaptureMouse();e.Handled=true;
    }
    private void Component_MouseMove(object sender, MouseEventArgs e)
    {
        if(_dragComponent is null||e.LeftButton!=MouseButtonState.Pressed)return;var p=e.GetPosition(SheetCanvas);_dragComponent.X=Math.Clamp(Snap(_startX+p.X-_dragStart.X),0,SheetCanvas.Width-ComponentWidth);_dragComponent.Y=Math.Clamp(Snap(_startY+p.Y-_dragStart.Y),0,SheetCanvas.Height-ComponentHeight);RenderSheet();
    }
    private void Component_MouseUp(object sender, MouseButtonEventArgs e){_dragComponent=null;(sender as UIElement)?.ReleaseMouseCapture();}

    private void SelectComponent(SchematicComponent? component)
    {
        foreach(var c in Document.Components)c.IsSelected=c==component;_selected=component;PopulateInspector();
    }

    private void PopulateInspector()
    {
        _updatingInspector=true;InspectorPanel.IsEnabled=_selected is not null;InspectorHeading.Text=_selected is null?"Ничего не выбрано":$"{_selected.Reference} · {_selected.Part.Name}";
        ReferenceBox.Text=_selected?.Reference??"";ValueBox.Text=_selected?.Value??"";ManufacturerBox.Text=_selected?.Part.Manufacturer??"";MpnBox.Text=_selected?.Part.ManufacturerPartNumber??"";FootprintBox.Text=_selected?.Part.Footprint??"";SpiceBox.Text=_selected?.Part.SpiceModel??"";PinsList.ItemsSource=_selected?.Part.Pins;_updatingInspector=false;
    }

    private void Inspector_TextChanged(object sender, TextChangedEventArgs e)
    {
        if(_updatingInspector||_selected is null)return;_selected.Reference=ReferenceBox.Text;_selected.Value=ValueBox.Text;_selected.Part.Footprint=FootprintBox.Text;_selected.Part.SpiceModel=SpiceBox.Text;RenderSheet();
    }

    private void Sheet_MouseDown(object sender, MouseButtonEventArgs e){if(e.Source==SheetCanvas){SelectComponent(null);RenderSheet();}}
    private void SheetCanvas_MouseMove(object sender, MouseEventArgs e){var p=e.GetPosition(SheetCanvas);CursorText.Text=$"X {p.X:F0}  Y {p.Y:F0} · grid 10";}
    private void LibrarySearch_TextChanged(object sender, TextChangedEventArgs e){if(IsLoaded)RefreshLibrary();}
    private void CategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e){if(IsLoaded)RefreshLibrary();}
    private void RefreshLibrary(){var q=LibrarySearch?.Text.Trim()??"";var category=CategoryFilter?.SelectedItem?.ToString()??"Все категории";var items=_library.Where(p=>(category=="Все категории"||p.Category==category)&&(string.IsNullOrWhiteSpace(q)||(p.Name+" "+p.Category+" "+p.Manufacturer+" "+p.ManufacturerPartNumber+" "+p.Footprint).Contains(q,StringComparison.CurrentCultureIgnoreCase))).ToList();LibraryList.ItemsSource=items;if(LibraryCount is not null)LibraryCount.Text=$"{items.Count} компонентов";}
    private void RefreshCategories(){var selected=CategoryFilter.SelectedItem?.ToString();CategoryFilter.ItemsSource=new[]{"Все категории"}.Concat(_library.Select(p=>p.Category).Distinct().Order()).ToList();CategoryFilter.SelectedItem=selected is not null&&CategoryFilter.Items.Contains(selected)?selected:"Все категории";}

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="Все библиотеки (*.json;*.csv;*.kicad_sym)|*.json;*.csv;*.kicad_sym|KiCad symbols (*.kicad_sym)|*.kicad_sym|JSON/CSV (*.json;*.csv)|*.json;*.csv",Multiselect=true};if(dialog.ShowDialog(DialogOwner)!=true)return;
        try{var count=0;var warnings=new List<string>();foreach(var file in dialog.FileNames){IReadOnlyList<ElectronicPartDefinition> imported;if(System.IO.Path.GetExtension(file).Equals(".kicad_sym",StringComparison.OrdinalIgnoreCase)){var result=await _kiCadImport.ImportAsync(file);imported=result.Parts;warnings.AddRange(result.Warnings);}else imported=await _importService.ImportAsync(file);foreach(var part in imported){Document.ImportedParts.Add(part);_library.Add(part);count++;}}RefreshCategories();RefreshLibrary();StatusText.Text=$"Импортировано компонентов: {count}";if(warnings.Count>0)MessageBox.Show(DialogOwner,string.Join(Environment.NewLine,warnings.Take(20)),"Импорт KiCad: предупреждения",MessageBoxButton.OK,MessageBoxImage.Warning);}catch(Exception ex){MessageBox.Show(DialogOwner,ex.Message,"Ошибка импорта",MessageBoxButton.OK,MessageBoxImage.Error);}
    }
    private async void ExportTemplate_Click(object sender,RoutedEventArgs e){var d=new SaveFileDialog{Filter="JSON (*.json)|*.json",FileName="radiotwin-component-library-template.json"};if(d.ShowDialog(DialogOwner)==true){await _importService.ExportTemplateAsync(d.FileName);StatusText.Text="Шаблон библиотеки сохранён";}}
    private void OnlineCatalog_Click(object sender,RoutedEventArgs e){var browser=new CatalogBrowserWindow{Owner=DialogOwner};if(browser.ShowDialog()==true&&browser.SelectedPart is not null){Document.ImportedParts.Add(browser.SelectedPart);_library.Add(browser.SelectedPart);RefreshCategories();RefreshLibrary();StatusText.Text=$"Добавлен компонент из {browser.SelectedPart.Source}: {browser.SelectedPart.ManufacturerPartNumber}";}}

    private async void ManufacturerModels_Click(object sender,RoutedEventArgs e)
    {
        var d=new OpenFileDialog{Filter="Модели производителя (*.lib;*.cir;*.spice;*.mod;*.step;*.stp)|*.lib;*.cir;*.spice;*.mod;*.step;*.stp|Все файлы (*.*)|*.*",Multiselect=true};if(d.ShowDialog(DialogOwner)!=true)return;
        var added=0;foreach(var path in d.FileNames){try{var model=await _manufacturerModels.ImportAsync(path);if(_selected is not null)ManufacturerModelLibraryService.Attach(model,_selected.Part);Document.ManufacturerModels.Add(model);added++;}catch(Exception ex){MessageBox.Show(DialogOwner,$"{System.IO.Path.GetFileName(path)}: {ex.Message}","Импорт модели",MessageBoxButton.OK,MessageBoxImage.Warning);}}
        StatusText.Text=$"Импортировано моделей производителя: {added}";PopulateInspector();UpdateAnalysis();
    }

    private void OpenPcb_Click(object sender,RoutedEventArgs e){if(!_context.TryNavigate("pcb"))new PcbEditorWindow(_context){Owner=this}.ShowDialog();}

    private void Templates_Click(object sender,RoutedEventArgs e)
    {
        var service=new SchematicTemplateService();var gallery=new TemplateGalleryWindow(service.Templates){Owner=DialogOwner};
        if(gallery.ShowDialog()!=true||gallery.SelectedTemplateId is null)return;
        service.Apply(gallery.SelectedTemplateId,Document);SelectComponent(null);RenderSheet();UpdateAnalysis();EmptyStatus();
    }

    private void CreatePart_Click(object sender,RoutedEventArgs e)
    {
        var designer=new ComponentDesignerWindow{Owner=DialogOwner};if(designer.ShowDialog()!=true||designer.CreatedPart is null)return;
        Document.ImportedParts.Add(designer.CreatedPart);_library.Add(designer.CreatedPart);RefreshCategories();RefreshLibrary();StatusText.Text=$"Создан компонент: {designer.CreatedPart.Name}";
    }

    private void NgSpice_Click(object sender,RoutedEventArgs e)
    {
        if(Document.Components.Count==0){MessageBox.Show(DialogOwner,"Сначала добавьте компоненты или выберите готовую схему.","ngspice",MessageBoxButton.OK,MessageBoxImage.Information);return;}
        new NgSpiceWindow(Document,_projectName){Owner=DialogOwner}.ShowDialog();
    }

    private void Demo_Click(object sender,RoutedEventArgs e)
    {
        Document.Components.Clear();Document.Wires.Clear();
        SchematicComponent Add(string id,string reference,string value,double x,double y){var p=_library.First(v=>v.Id==id);var c=new SchematicComponent{Part=p,Reference=reference,Value=value,X=x,Y=y};Document.Components.Add(c);return c;}
        var vin=Add("vsource","V1","12",80,230);var gnd=Add("ground","GND1","0",80,390);var r1=Add("resistor","R1","100k",280,140);var r2=Add("resistor","R2","22k",280,310);var q1=Add("npn","Q1","BC847",520,210);var rc=Add("resistor","R3","2.2k",520,70);var cin=Add("capacitor","C1","100n",80,140);var cout=Add("capacitor","C2","1u",720,210);var load=Add("resistor","R4","10k",900,210);
        void W(SchematicComponent a,string ap,SchematicComponent b,string bp)=>Document.Wires.Add(new(){FromComponentId=a.Id,FromPinNumber=ap,ToComponentId=b.Id,ToPinNumber=bp});
        W(vin,"+",r1,"1");W(r1,"2",q1,"1");W(q1,"1",r2,"1");W(r2,"2",gnd,"1");W(vin,"+",rc,"1");W(rc,"2",q1,"3");W(q1,"2",gnd,"1");W(cin,"2",q1,"1");W(q1,"3",cout,"1");W(cout,"2",load,"1");W(load,"2",gnd,"1");W(vin,"-",gnd,"1");
        SelectComponent(null);RenderSheet();StatusText.Text="Загружен демонстрационный транзисторный усилитель";
    }
    private void New_Click(object sender,RoutedEventArgs e){if(MessageBox.Show(DialogOwner,"Очистить электрическую схему?","Новая схема",MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes){Document.Components.Clear();Document.Wires.Clear();SelectComponent(null);RenderSheet();}}
    private void Delete_Click(object sender,RoutedEventArgs e){if(_selected is null)return;var id=_selected.Id;Document.Wires.Where(w=>w.FromComponentId==id||w.ToComponentId==id).ToList().ForEach(w=>Document.Wires.Remove(w));Document.Components.Remove(_selected);SelectComponent(null);RenderSheet();}
    private void Rotate_Click(object sender,RoutedEventArgs e){if(_selected is null)return;_selected.Rotation=(_selected.Rotation+90)%360;RenderSheet();}
    private void Erc_Click(object sender,RoutedEventArgs e){var issues=_erc.Check(Document);ErcList.ItemsSource=issues;AnalysisTabs.SelectedIndex=1;StatusText.Text=issues.Count==0?"ERC: ошибок не обнаружено":$"ERC: {issues.Count} замечаний, {issues.Count(i=>i.Severity=="ERROR")} ошибок";}
    private void ExportSpice_Click(object sender,RoutedEventArgs e){var text=_spiceService.Generate(Document,_projectName);NetlistText.Text=text;AnalysisTabs.SelectedIndex=0;var d=new SaveFileDialog{Filter="SPICE netlist (*.cir;*.spice)|*.cir;*.spice|Все файлы (*.*)|*.*",FileName="circuit.cir"};if(d.ShowDialog(DialogOwner)==true){System.IO.File.WriteAllText(d.FileName,text);StatusText.Text="SPICE netlist экспортирован";}}
    private void OpenDatasheet_Click(object sender,RoutedEventArgs e){if(_selected is null||string.IsNullOrWhiteSpace(_selected.Part.DatasheetUrl)){MessageBox.Show(DialogOwner,"Для компонента не задана ссылка на документацию.","Документация");return;}try{Process.Start(new ProcessStartInfo(_selected.Part.DatasheetUrl){UseShellExecute=true});}catch(Exception ex){MessageBox.Show(DialogOwner,ex.Message,"Не удалось открыть ссылку");}}

    private void UpdateAnalysis(){NetlistText.Text=_spiceService.Generate(Document,_projectName);}
    private void EmptyStatus(){StatusText.Text=$"Компонентов: {Document.Components.Count} · проводников: {Document.Wires.Count} · импортировано: {Document.ImportedParts.Count}";}
    protected override void OnPreviewKeyDown(KeyEventArgs e){base.OnPreviewKeyDown(e);if(e.Key==Key.Escape){_wireStart=null;ConnectionHint.Text="";RenderSheet();}if(e.Key==Key.Delete&&Keyboard.FocusedElement is not TextBox)Delete_Click(this,new RoutedEventArgs());if(e.Key==Key.R&&Keyboard.Modifiers.HasFlag(ModifierKeys.Control)){Rotate_Click(this,new RoutedEventArgs());e.Handled=true;}}

    private static double Snap(double value)=>Math.Round(value/10)*10;
    private static Point AbsolutePinPoint(SchematicComponent c,PartPin p){var rel=RelativePinPoint(c.Part,p);return new(c.X+rel.X,c.Y+rel.Y);}
    private static Point RelativePinPoint(ElectronicPartDefinition part,PartPin pin){var group=part.Pins.Where(p=>p.Side==pin.Side).ToList();var index=Math.Max(0,group.FindIndex(p=>p.Number==pin.Number));var fraction=(index+1.0)/(group.Count+1);return pin.Side switch{PinSide.Left=>new(0,18+fraction*64),PinSide.Right=>new(ComponentWidth,18+fraction*64),PinSide.Top=>new(42+fraction*66,0),_=>new(42+fraction*66,ComponentHeight)};}
    private static Point PinLineEnd(PinSide side,Point p)=>side switch{PinSide.Left=>new(43,p.Y),PinSide.Right=>new(107,p.Y),PinSide.Top=>new(p.X,29),_=>new(p.X,71)};
    private sealed record PinHandle(SchematicComponent Component,PartPin Pin);

    private sealed class ArcPlaceholder : Shape
    {
        private readonly double _x,_y,_w,_h; public ArcPlaceholder(double x,double y,double w,double h,Brush stroke){_x=x;_y=y;_w=w;_h=h;Stroke=stroke;StrokeThickness=1.8;IsHitTestVisible=false;}
        protected override Geometry DefiningGeometry { get { var figure=new PathFigure{StartPoint=new Point(_x,_y+_h/2)};figure.Segments.Add(new ArcSegment(new Point(_x+_w,_y+_h/2),new Size(_w/2,_h/2),0,false,SweepDirection.Clockwise,true));return new PathGeometry([figure]); } }
    }
}
