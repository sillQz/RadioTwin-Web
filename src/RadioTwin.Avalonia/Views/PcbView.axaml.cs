using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.Avalonia.Views;

public partial class PcbView : UserControl
{
    private const double Scale = 10;
    private const double BoardMargin = 55;
    private readonly AppState _state;
    private readonly PcbDesignService _pcb = new();
    private readonly PcbEcoService _eco = new();
    private readonly ManufacturingExportService _manufacturing = new();
    private readonly PcbStackupService _stackup = new();
    private readonly PcbRouterService _router = new();
    private readonly CamDfmService _cam = new();
    private readonly PcbRuleService _rules = new();
    private readonly PcbConnectivityService _connectivity = new();
    private readonly PcbTrackAttachmentService _attachments = new();
    private readonly DesignCrossProbeService _crossProbe = new();
    private readonly Stack<string> _undo = [];
    private readonly Stack<string> _redo = [];
    private readonly JsonSerializerOptions _json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private PcbTool _tool = PcbTool.Select;
    private object? _selected;
    private PcbFootprint? _dragFootprint;
    private Point _dragOffset;
    private string? _dragSnapshot;
    private (double X, double Y)? _routePoint;
    private PcbPadAnchor? _routePointAnchor;
    private string _routeNet = "GND";
    private string _routeLayer = "F.Cu";
    private string? _routeSnapshot;
    private string? _zoneSnapshot;
    private Line? _routePreview;
    private readonly List<PcbPoint> _zonePoints = [];
    private Line? _zoneEdgePreview;
    private readonly ComponentModel3DService _componentMeshes = new();
    private readonly Assembly3DDocument _boardScene = new()
    {
        BoardElevation = 0, ShowEnclosure = false, ShowGrid = false, ShowAxes = false, ShowComponentLabels = true
    };
    private bool _board3D;
    private bool _previewDirty = true;
    private readonly Dictionary<PcbTrack, Line> _trackVisuals = [];
    private readonly Dictionary<PcbFootprint, List<(Control Control, PcbPad? Pad)>> _footprintVisuals = [];

    private enum PcbTool { Select, Route, Via, Zone, Fabrication }

    public PcbView() : this(new AppState()) { }

    public PcbView(AppState state)
    {
        InitializeComponent();
        _state = state;
        DataContext = state;
        _stackup.EnsureDefault(state.Pcb);
        _rules.EnsureDefaults(state.Pcb);
        LoadBoardFields();
        RefreshLayers();
        RefreshAdvancedPanel();
        if (state.Pcb.Footprints.Count == 0 && state.Schematic.Components.Count > 0)
            _eco.Synchronize(state.Schematic, state.Pcb);
        var migratedAnchors = _attachments.BindNearbyLegacyEndpoints(state.Pcb);
        if (migratedAnchors > 0) state.Status = $"PCB: восстановлено привязок дорожек к площадкам {migratedAnchors}";
        SetTool(PcbTool.Select);
        BoardViewport.SelectionChanged += (_, id) =>
        {
            var linked = _boardScene.SceneObjects.FirstOrDefault(x => x.Id == id)?.LinkedFootprintId;
            _selected = _state.Pcb.Footprints.FirstOrDefault(f => f.Id == linked);
            foreach (var footprint in _state.Pcb.Footprints) footprint.IsSelected = ReferenceEquals(footprint, _selected);
            UpdateInspector();
        };
        Render();
        CheckDrc();
    }

    private void SelectTool_Click(object? sender, RoutedEventArgs e) => SetTool(PcbTool.Select);
    private void RouteTool_Click(object? sender, RoutedEventArgs e) => SetTool(PcbTool.Route);
    private void ViaTool_Click(object? sender, RoutedEventArgs e) => SetTool(PcbTool.Via);
    private void ZoneTool_Click(object? sender, RoutedEventArgs e) => SetTool(PcbTool.Zone);
    private void FabricationTool_Click(object? sender, RoutedEventArgs e) => SetTool(PcbTool.Fabrication);
    private void BoardAppearance_Click(object? sender, RoutedEventArgs e) => RefreshBoardPreview();
    private void BoardTop_Click(object? sender, RoutedEventArgs e) => BoardViewport.SetCameraPreset(ViewportCameraPreset.Top);
    private void BoardBottom_Click(object? sender, RoutedEventArgs e) => BoardViewport.SetCameraPreset(ViewportCameraPreset.Bottom);
    private void BoardOrbit_Click(object? sender, RoutedEventArgs e) => BoardViewport.ResetView();

    private void SwitchBoardView_Click(object? sender, RoutedEventArgs e) => ShowBoardView(!_board3D);

    private void ShowBoardView(bool show3D)
    {
        if (show3D)
        {
            if (_routePoint is not null) FinishRoute(true);
            if (_zonePoints.Count >= 3) FinishPolygonZone(true);
        }
        _board3D = show3D;
        Layout2D.IsVisible = !show3D;
        Layout3D.IsVisible = show3D;
        if (show3D && _previewDirty) RefreshBoardPreview();
        if (!show3D) Render();
    }

    private void RefreshBoardPreview()
    {
        if (!_board3D) return;
        _boardScene.ShowSolderMask = MaskPreviewBox.IsChecked == true;
        // Dedicated preview objects preserve the main assembly's camera and selection.
        var imported = _state.Assembly.SceneObjects.Where(x => !x.IsGeneratedComponent &&
                     !string.IsNullOrWhiteSpace(x.LinkedFootprintId)).ToList();
        foreach (var old in _boardScene.SceneObjects.Where(x => !x.IsGeneratedComponent &&
                     imported.All(y => y.Id != x.Id)).ToList())
            _boardScene.SceneObjects.Remove(old);
        foreach (var model in imported)
        {
            var preview = _boardScene.SceneObjects.FirstOrDefault(x => x.LinkedFootprintId == model.LinkedFootprintId);
            if (preview is not null && !preview.IsGeneratedComponent && ReferenceEquals(preview.Vertices, model.Vertices)) continue;
            if (preview is not null) _boardScene.SceneObjects.Remove(preview);
            _boardScene.SceneObjects.Add(new AssemblySceneObject
            {
                Id = model.Id, Name = model.Name, LinkedFootprintId = model.LinkedFootprintId,
                Role = SceneObjectRole.Component, Kind = model.Kind, ColorHex = model.ColorHex,
                SizeX = model.SizeX, SizeY = model.SizeY, SizeZ = model.SizeZ, Opacity = model.Opacity,
                ScaleX = model.ScaleX, ScaleY = model.ScaleY, ScaleZ = model.ScaleZ,
                Vertices = model.Vertices, TriangleIndices = model.TriangleIndices, TriangleColors = model.TriangleColors
            });
        }
        _componentMeshes.Synchronize(_state.Pcb, _boardScene);
        foreach (var model in _boardScene.SceneObjects) model.IsVisible = PartsPreviewBox.IsChecked == true;
        _boardScene.SelectedSceneObjectId = _selected is PcbFootprint selected
            ? _boardScene.SceneObjects.FirstOrDefault(x => x.LinkedFootprintId == selected.Id)?.Id ?? ""
            : "";
        BoardViewport.SetScene(_state.Pcb, _boardScene, boardOnly: true);
        _previewDirty = false;
    }

    private void LoadBoardFields()
    {
        var doc = _state.Pcb;
        BoardWidthBox.Text = doc.Width.ToString("G", CultureInfo.InvariantCulture);
        BoardHeightBox.Text = doc.Height.ToString("G", CultureInfo.InvariantCulture);
        BoardThicknessBox.Text = doc.Thickness.ToString("G", CultureInfo.InvariantCulture);
        MaskExpansionBox.Text = doc.MaskExpansionMm.ToString("G", CultureInfo.InvariantCulture);
    }

    private void ApplyBoardSize_Click(object? sender, RoutedEventArgs e)
    {
        var doc = _state.Pcb;
        var width = Parse(BoardWidthBox.Text, double.NaN);
        var height = Parse(BoardHeightBox.Text, double.NaN);
        var thickness = Parse(BoardThicknessBox.Text, double.NaN);
        if (!(width is >= 1 and <= 1000 && height is >= 1 and <= 1000 && thickness is >= .1 and <= 20))
        { _state.Status = "Укажите ширину и высоту 1–1000 мм и толщину 0,1–20 мм."; return; }
        var layers = doc.Stackup.Where(x => x.IsEnabled).ToList();
        var dielectric = layers.Where(x => x.Kind == "Dielectric").ToList();
        var dielectricTotal = dielectric.Sum(x => x.ThicknessMm);
        var fixedThickness = layers.Except(dielectric).Sum(x => x.ThicknessMm);
        if (dielectricTotal <= 0 || thickness <= fixedThickness)
        { _state.Status = "Толщина платы должна оставлять место для диэлектрика в stackup."; return; }
        var before = Snapshot();
        doc.Width = width; doc.Height = height; doc.Thickness = thickness;
        foreach (var layer in dielectric) layer.ThicknessMm *= (thickness - fixedThickness) / dielectricTotal;
        CommitSnapshot(before); RefreshAdvancedPanel(); Render(); CheckDrc();
    }

    private void ApplyMask_Click(object? sender, RoutedEventArgs e)
    {
        var expansion = Parse(MaskExpansionBox.Text, double.NaN);
        if (!(expansion is >= 0 and <= 1))
        { _state.Status = "Припуск маски должен быть от 0 до 1 мм."; return; }
        var before = Snapshot();
        _state.Pcb.MaskExpansionMm = expansion;
        CommitSnapshot(before); Render(); CheckDrc();
    }
    private void ShowLayers_Click(object? sender, RoutedEventArgs e) => Render();
    private void LayerBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (LayerBadge is null) return;
        if (_routePoint is not null) _routeLayer = CurrentLayer;
        LayerBadge.Text = $"{CurrentLayer} · медный слой";
        LayerBadge.Foreground = Brush.Parse(LayerColor(CurrentLayer));
    }

    private void SetTool(PcbTool tool)
    {
        if (_board3D) ShowBoardView(false);
        _tool = tool;
        if (EditorRoot is null) return;
        SelectToolButton.Background = Brush.Parse(tool == PcbTool.Select ? "#245D55" : "#172639");
        RouteToolButton.Background = Brush.Parse(tool == PcbTool.Route ? "#245D55" : "#172639");
        ViaToolButton.Background = Brush.Parse(tool == PcbTool.Via ? "#245D55" : "#172639");
        ZoneToolButton.Background = Brush.Parse(tool == PcbTool.Zone ? "#245D55" : "#172639");
        ToolStatus.Text = tool switch
        {
            PcbTool.Select => "Выбор: перетащите footprint или выберите объект",
            PcbTool.Route => _routePoint is null ? "Дорожка: щёлкните площадку или точку старта" : $"Трассировка {_routeNet} на {_routeLayer}",
            PcbTool.Via => _routePoint is null ? "Via: щёлкните место установки" : "Via: установите переход — слой переключится автоматически",
            PcbTool.Fabrication => "Щёлкните на плате для установки отверстия или окна маски.",
            _ => "Полигональная зона: ЛКМ добавляет вершины, ПКМ завершает"
        };
        LayerBadge.Text = $"{CurrentLayer} · медный слой";
        LayerBadge.Foreground = Brush.Parse(LayerColor(CurrentLayer));
        EditorRoot.Focus();
    }

    private void Canvas_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        EditorRoot.Focus();
        var current = e.GetCurrentPoint(PcbCanvas);
        if (current.Properties.IsRightButtonPressed)
        {
            if (_zonePoints.Count >= 3) FinishPolygonZone(true);
            else if (_routePoint is not null) FinishRoute(true);
            else CancelTransient();
            e.Handled = true;
            return;
        }
        if (!current.Properties.IsLeftButtonPressed) return;
        var point = BoardPoint(e.GetPosition(PcbCanvas));
        if (!InsideBoard(point)) return;
        switch (_tool)
        {
            case PcbTool.Route: RouteCanvasClick(point); break;
            case PcbTool.Via: PlaceVia(point); break;
            case PcbTool.Zone: AddZoneVertex(point); break;
            case PcbTool.Fabrication: PlaceFabricationFeature(point); break;
            case PcbTool.Select: SelectObject(null); break;
        }
        e.Handled = true;
    }

    private void PlaceFabricationFeature((double X, double Y) point)
    {
        var feature = new PcbFabricationFeature
        {
            X = point.X, Y = point.Y, Diameter = Parse(FeatureDiameterBox.Text, double.NaN),
            Layer = FabricationLayerBox.SelectedIndex switch { 1 => "F.Mask", 2 => "B.Mask", _ => "Drill" }
        };
        if (!PcbFabricationService.IsValid(feature, _state.Pcb))
        { _state.Status = "Проверьте диаметр (от 0,1 мм) и отступ от края платы."; return; }
        var before = Snapshot();
        _state.Pcb.FabricationFeatures.Add(feature);
        CommitSnapshot(before); SelectObject(feature); CheckDrc();
    }

    private void Canvas_PointerMoved(object? sender, PointerEventArgs e)
    {
        var point = BoardPoint(e.GetPosition(PcbCanvas));
        CoordinateText.Text = InsideBoard(point) ? $"X {point.X:F2}  Y {point.Y:F2} мм · сетка {GridStep:F2}" : "X —  Y —";
        if (_dragFootprint is not null && e.GetCurrentPoint(PcbCanvas).Properties.IsLeftButtonPressed)
        {
            var x = Math.Clamp(Snap(point.X - _dragOffset.X), 0, _state.Pcb.Width);
            var y = Math.Clamp(Snap(point.Y - _dragOffset.Y), 0, _state.Pcb.Height);
            if (x == _dragFootprint.X && y == _dragFootprint.Y) return;
            _dragFootprint.X = x; _dragFootprint.Y = y;
            _attachments.UpdateAnchoredEndpoints(_state.Pcb, _dragFootprint);
            MoveFootprintVisuals(_dragFootprint);
            return;
        }
        if (_zonePoints.Count > 0) UpdateZoneEdgePreview(point);
        UpdateRoutePreview(point);
    }

    private void Canvas_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragFootprint is not null)
        {
            var moved = _dragFootprint;
            _dragFootprint = null;
            if (_dragSnapshot is not null) CommitSnapshot(_dragSnapshot);
            _dragSnapshot = null;
            e.Pointer.Capture(null);
            var attached = _state.Pcb.Tracks.Count(x => x.StartFootprintId == moved.Id || x.EndFootprintId == moved.Id);
            _state.Status = $"{moved.Reference}: X {moved.X:F2}, Y {moved.Y:F2} мм · обновлено привязанных дорожек {attached}";
            Render(); CheckDrc();
        }
    }

    private void Footprint_PointerPressed(PcbFootprint footprint, PointerPressedEventArgs e)
    {
        if (_tool != PcbTool.Select || !e.GetCurrentPoint(PcbCanvas).Properties.IsLeftButtonPressed) return;
        SelectObject(footprint);
        var point = BoardPoint(e.GetPosition(PcbCanvas));
        _dragOffset = new Point(point.X - footprint.X, point.Y - footprint.Y);
        _dragFootprint = footprint;
        _dragSnapshot = Snapshot();
        e.Pointer.Capture(PcbCanvas);
        e.Handled = true;
    }

    private void Pad_PointerPressed(PcbFootprint footprint, PcbPad pad, PointerPressedEventArgs e)
    {
        if (_tool != PcbTool.Route || !e.GetCurrentPoint(PcbCanvas).Properties.IsLeftButtonPressed) return;
        var pos = PcbDesignService.PadPosition(footprint, pad);
        var net = string.IsNullOrWhiteSpace(pad.NetName) ? NetName : pad.NetName;
        if (_routePoint is null)
        {
            _routeSnapshot = Snapshot();
            _routePoint = pos;
            _routePointAnchor = new(footprint.Id, pad.Number);
            _routeNet = net;
            _routeLayer = CurrentLayer;
            NetNameBox.Text = net;
            ApplyRuleToInputs(net);
            ToolStatus.Text = $"Трассировка {_routeNet}: ставьте углы или выберите конечную площадку";
        }
        else
        {
            if (!string.IsNullOrWhiteSpace(pad.NetName) && !string.Equals(pad.NetName, _routeNet, StringComparison.OrdinalIgnoreCase))
            {
                _state.Status = $"Нельзя соединить разные цепи: {_routeNet} и {pad.NetName}";
                e.Handled = true;
                return;
            }
            AddRouteSegment(pos, new(footprint.Id, pad.Number));
            FinishRoute(true);
        }
        Render(); UpdateRoutePreview(pos); e.Handled = true;
    }

    private void RouteCanvasClick((double X, double Y) point)
    {
        if (_routePoint is null)
        {
            _routeSnapshot = Snapshot();
            _routePoint = point;
            _routePointAnchor = null;
            _routeNet = NetName;
            _routeLayer = CurrentLayer;
            ApplyRuleToInputs(_routeNet);
        }
        else AddRouteSegment(point);
        ToolStatus.Text = $"Трассировка {_routeNet} на {_routeLayer} · ПКМ для завершения";
        Render(); CheckDrc();
    }

    private void AddRouteSegment((double X, double Y) end, PcbPadAnchor endAnchor = default)
    {
        if (_routePoint is null) return;
        var start = _routePoint.Value;
        if (Distance(start, end) < .01) return;
        var routed=_router.Route(_state.Pcb,new(start.X,start.Y),new(end.X,end.Y),_routeLayer,_routeNet,TrackWidth,_rules.RuleFor(_state.Pcb,_routeNet).Clearance,GridStep,PushAndShoveBox.IsChecked==true);
        if(DifferentialPairBox.IsChecked==true)
        {
            var negative=NegativeNet;var pair=_state.Pcb.DifferentialPairs.FirstOrDefault(x=>x.PositiveNet==_routeNet&&x.NegativeNet==negative&&x.Layer==_routeLayer);
            if(pair is null){pair=new(){Name=$"PAIR{_state.Pcb.DifferentialPairs.Count+1}",PositiveNet=_routeNet,NegativeNet=negative,Width=TrackWidth,Gap=PairGap,Layer=_routeLayer};_state.Pcb.DifferentialPairs.Add(pair);}
            var offset=_router.OffsetPair(routed.Points,TrackWidth+PairGap);AddTracks(offset.Positive,_routeNet,pair.Id,"+");AddTracks(offset.Negative,negative,pair.Id,"-");
        }
        else AddTracks(routed.Points,_routeNet,"","",_routePointAnchor,endAnchor.IsEmpty?null:endAnchor);
        if(routed.ShovedTracks>0)_state.Status=$"Push & Shove: смещено дорожек {routed.ShovedTracks}";else if(routed.UsedDetour)_state.Status="Маршрут проложен в обход препятствия";
        _routePoint = end;
        _routePointAnchor = endAnchor.IsEmpty ? null : endAnchor;
        CheckDrc();
    }

    private void AddTracks(IReadOnlyList<PcbPoint> points,string net,string pairId,string polarity,
        PcbPadAnchor? startAnchor=null,PcbPadAnchor? endAnchor=null)
    {
        for(var i=0;i<points.Count-1;i++)
        {
            var track=new PcbTrack{StartX=points[i].X,StartY=points[i].Y,EndX=points[i+1].X,EndY=points[i+1].Y,Width=TrackWidth,Layer=_routeLayer,NetName=net,DifferentialPairId=pairId,PairPolarity=polarity};
            if(i==0&&startAnchor is { } start&&!start.IsEmpty)_attachments.AnchorStart(track,start);
            if(i==points.Count-2&&endAnchor is { } end&&!end.IsEmpty)_attachments.AnchorEnd(track,end);
            _state.Pcb.Tracks.Add(track);
        }
    }

    private void PlaceVia((double X, double Y) point)
    {
        var independent = _routePoint is null;
        var before = independent ? Snapshot() : _routeSnapshot ?? Snapshot();
        if (!independent) AddRouteSegment(point);
        var next=NextCopperLayer(CurrentLayer);
        _state.Pcb.Vias.Add(new PcbVia { X = point.X, Y = point.Y, Diameter = ViaDiameter, Drill = ViaDrill, NetName = independent ? NetName : _routeNet,StartLayer=CurrentLayer,EndLayer=next });
        if (independent) CommitSnapshot(before);
        else
        {
            _routeLayer = next;
            LayerBox.SelectedItem = next;
            SetTool(PcbTool.Route);
        }
        _state.Status = $"Via {point.X:F2}; {point.Y:F2} мм · {(independent ? NetName : _routeNet)}";
        Render(); CheckDrc();
    }

    private void AddZoneVertex((double X, double Y) point)
    {
        if(_zonePoints.Count==0)_zoneSnapshot=Snapshot();
        if(_zonePoints.Count==0||PcbGeometry.Distance(_zonePoints[^1].X,_zonePoints[^1].Y,point.X,point.Y)>=GridStep/2)_zonePoints.Add(new(point.X,point.Y));
        ToolStatus.Text=$"Полигон: {_zonePoints.Count} вершин · ПКМ для завершения";Render();
    }

    private void UpdateZoneEdgePreview((double X, double Y) point)
    {
        if(_zoneEdgePreview is null||_zonePoints.Count==0)return;_zoneEdgePreview.StartPoint=Screen((_zonePoints[^1].X,_zonePoints[^1].Y));_zoneEdgePreview.EndPoint=Screen(point);
    }

    private void FinishPolygonZone(bool commit)
    {
        if(commit&&_zonePoints.Count>=3)
        {
            var minX=_zonePoints.Min(p=>p.X);var minY=_zonePoints.Min(p=>p.Y);var maxX=_zonePoints.Max(p=>p.X);var maxY=_zonePoints.Max(p=>p.Y);
            _state.Pcb.Zones.Add(new PcbCopperZone{X=minX,Y=minY,Width=maxX-minX,Height=maxY-minY,Layer=CurrentLayer,NetName=NetName,Clearance=ZoneClearance,Points=_zonePoints.Select(p=>new PcbPoint(p.X,p.Y)).ToList()});
            if(_zoneSnapshot is not null)CommitSnapshot(_zoneSnapshot);_state.Status=$"Полигональная зона {NetName}: {_zonePoints.Count} вершин";
        }
        _zonePoints.Clear();_zoneSnapshot=null;_zoneEdgePreview=null;Render();CheckDrc();
    }

    private void FinishRoute(bool commit)
    {
        if (_routePoint is null) return;
        if (commit && _routeSnapshot is not null) CommitSnapshot(_routeSnapshot);
        _routePoint = null; _routeSnapshot = null; _routePreview = null;
        _routePointAnchor = null;
        _state.Status = commit ? $"Дорожка {_routeNet} завершена" : "Трассировка отменена";
        SetTool(PcbTool.Route); Render(); CheckDrc();
    }

    private void CancelTransient()
    {
        if (_routePoint is not null && _routeSnapshot is not null)
        {
            Restore(_routeSnapshot); _routePoint = null; _routeSnapshot = null;
            _routePointAnchor = null;
        }
        _zonePoints.Clear(); _zoneEdgePreview=null; _zoneSnapshot=null; Render(); CheckDrc();
    }

    private void FinishRoute_Click(object? sender, RoutedEventArgs e)
    {
        if(_zonePoints.Count>=3)FinishPolygonZone(true);else FinishRoute(true);
    }

    private void Editor_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CancelTransient(); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.None) { RotateSelected(); e.Handled = true; }
        else if (e.Key == Key.Z && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { Undo(); e.Handled = true; }
        else if (e.Key == Key.Y && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { Redo(); e.Handled = true; }
    }

    private void Generate_Click(object? sender, RoutedEventArgs e)
    {
        var before = Snapshot();
        var result = _eco.Synchronize(_state.Schematic, _state.Pcb);
        var anchors = _attachments.BindNearbyLegacyEndpoints(_state.Pcb);
        CommitSnapshot(before);
        _state.Status = "ECO схема ↔ PCB: " + result + $" · привязок дорожек {anchors}";
        SelectObject(null); Render(); CheckDrc();
    }

    private void AutoRoute_Click(object? sender, RoutedEventArgs e)
    {
        var before = Snapshot(); _state.Pcb.Tracks.Clear();
        foreach (var pair in _pcb.GetRatsnest(_state.Pcb))
        {
            var route=_router.Route(_state.Pcb,new(pair.From.X,pair.From.Y),new(pair.To.X,pair.To.Y),CurrentLayer,pair.From.NetName,TrackWidth,_rules.RuleFor(_state.Pcb,pair.From.NetName).Clearance,GridStep,true);
            var oldLayer=_routeLayer;_routeLayer=CurrentLayer;
            AddTracks(route.Points,pair.From.NetName,"","",new(pair.From.Footprint.Id,pair.From.Pad.Number),new(pair.To.Footprint.Id,pair.To.Pad.Number));
            _routeLayer=oldLayer;
        }
        CommitSnapshot(before); _state.Status = $"Автотрасса: {_state.Pcb.Tracks.Count} сегментов"; Render(); CheckDrc();
    }

    private void Drc_Click(object? sender, RoutedEventArgs e) => CheckDrc();

    private async void Export_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this); if (top is null) return;
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Экспорт Gerber / Excellon", SuggestedFileName = "RadioTwin-Gerber.zip",
                FileTypeChoices = [new FilePickerFileType("ZIP") { Patterns = ["*.zip"], MimeTypes = ["application/zip"] }]
            });
            if (file is null) return;
            using var archive = new MemoryStream();
            var result = await _manufacturing.ExportZipAsync(archive, _state.ProjectName, _state.Pcb);
            archive.Position = 0;
            await using var target = await file.OpenWriteAsync();
            if (target.CanSeek) target.SetLength(0);
            await archive.CopyToAsync(target);
            _state.Status = $"Gerber: {result.GerberFiles} слоёв · {result.DrillHits} отверстий";
        }
        catch (Exception ex) { _state.Status = "Ошибка экспорта: " + ex.Message; }
    }

    private void Rotate_Click(object? sender, RoutedEventArgs e) => RotateSelected();
    private void Delete_Click(object? sender, RoutedEventArgs e) => DeleteSelected();
    private void Undo_Click(object? sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object? sender, RoutedEventArgs e) => Redo();

    private void CrossProbeToSchematic_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is not PcbFootprint footprint ||
            string.IsNullOrWhiteSpace(footprint.SchematicComponentId)) return;
        var net = footprint.Pads.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.NetName))?.NetName ?? "";
        _state.RequestCrossProbe("schematic", footprint.SchematicComponentId, net);
    }

    public void CrossProbeFromSchematic(string schematicComponentId, string netName = "")
    {
        var target = _crossProbe.FindOnPcb(_state.Pcb, schematicComponentId, netName);
        if (target is null)
        {
            _state.Status = "Связанный footprint не найден; сначала примените ECO";
            return;
        }
        var footprint = target.Footprint;
        SetTool(PcbTool.Select);
        SelectObject(footprint);
        if (!string.IsNullOrWhiteSpace(target.NetName))
        {
            NetNameBox.Text = target.NetName;
            ApplyRuleToInputs(target.NetName);
        }
        _state.Status = $"Кросс-пробинг схема → PCB: {footprint.Reference}" +
                        (string.IsNullOrWhiteSpace(target.NetName) ? "" : $" · {target.NetName}");
    }

    private void RotateSelected()
    {
        if (_selected is not PcbFootprint footprint) return;
        var before = Snapshot(); footprint.Rotation = (footprint.Rotation + 90) % 360;
        var attached=_attachments.UpdateAnchoredEndpoints(_state.Pcb,footprint);
        CommitSnapshot(before); Render(); CheckDrc(); UpdateInspector();
        _state.Status=$"{footprint.Reference}: поворот {footprint.Rotation:F0}° · обновлено концов дорожек {attached}";
    }

    private void DeleteSelected()
    {
        if (_selected is null) return;
        var before = Snapshot();
        switch (_selected)
        {
            case PcbFootprint f:
                foreach(var track in _state.Pcb.Tracks.Where(x=>x.StartFootprintId==f.Id||x.EndFootprintId==f.Id).ToList())_state.Pcb.Tracks.Remove(track);
                _state.Pcb.Footprints.Remove(f);
                break;
            case PcbTrack t: _state.Pcb.Tracks.Remove(t); break;
            case PcbVia v: _state.Pcb.Vias.Remove(v); break;
            case PcbCopperZone z: _state.Pcb.Zones.Remove(z); break;
            case PcbFabricationFeature feature: _state.Pcb.FabricationFeatures.Remove(feature); break;
        }
        CommitSnapshot(before); SelectObject(null); Render(); CheckDrc();
    }

    private void MoveLayer_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var before = Snapshot();
        switch (_selected)
        {
            case PcbFootprint f: f.Side = NextCopperLayer(f.Side); break;
            case PcbTrack t: t.Layer = NextCopperLayer(t.Layer); break;
            case PcbCopperZone z: z.Layer = NextCopperLayer(z.Layer); break;
            default: return;
        }
        CommitSnapshot(before); Render(); CheckDrc(); UpdateInspector();
    }

    private void Track_PointerPressed(PcbTrack track, PointerPressedEventArgs e) { if (_tool == PcbTool.Select) { SelectObject(track); e.Handled = true; } }
    private void Via_PointerPressed(PcbVia via, PointerPressedEventArgs e) { if (_tool == PcbTool.Select) { SelectObject(via); e.Handled = true; } }
    private void Zone_PointerPressed(PcbCopperZone zone, PointerPressedEventArgs e) { if (_tool == PcbTool.Select) { SelectObject(zone); e.Handled = true; } }

    private void SelectObject(object? value)
    {
        _selected = value;
        foreach (var footprint in _state.Pcb.Footprints) footprint.IsSelected = ReferenceEquals(footprint, value);
        UpdateInspector(); Render();
    }

    private void UpdateInspector()
    {
        CrossProbeButton.IsEnabled = _selected is PcbFootprint
                                     { SchematicComponentId.Length: > 0 };
        switch (_selected)
        {
            case PcbFootprint f: SelectedTitle.Text = $"{f.Reference} · {f.Name}"; SelectedDetails.Text = $"Footprint · {f.Side}\nX {f.X:F2}  Y {f.Y:F2} мм · {f.Rotation:F0}° · {f.Pads.Count} pads"; break;
            case PcbTrack t: SelectedTitle.Text = $"Дорожка · {t.NetName}"; SelectedDetails.Text = $"{t.Layer} · ширина {t.Width:F2} мм\n({t.StartX:F2}; {t.StartY:F2}) → ({t.EndX:F2}; {t.EndY:F2})\nЯкоря: {AnchorText(t.StartFootprintId,t.StartPadNumber)} → {AnchorText(t.EndFootprintId,t.EndPadNumber)}"; break;
            case PcbVia v: SelectedTitle.Text = $"Via · {v.NetName}"; SelectedDetails.Text = $"X {v.X:F2}  Y {v.Y:F2} мм\nØ {v.Diameter:F2} · сверло {v.Drill:F2} мм · сквозная"; break;
            case PcbCopperZone z: SelectedTitle.Text = $"Зона · {z.NetName}"; SelectedDetails.Text = $"{z.Layer} · {z.Width:F2} × {z.Height:F2} мм\nЗазор {z.Clearance:F2} мм"; break;
            case PcbFabricationFeature feature:
                SelectedTitle.Text = feature.Layer == "Drill" ? "Монтажное отверстие NPTH" : $"Окно маски · {feature.Layer}";
                SelectedDetails.Text = $"X {feature.X:F2}  Y {feature.Y:F2} мм · Ø {feature.Diameter:F2} мм";
                break;
            default: SelectedTitle.Text = "Ничего"; SelectedDetails.Text = "Выберите объект на плате"; break;
        }
    }

    private void IssueList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (IssueList.SelectedItem is not PcbDrcIssue issue || string.IsNullOrWhiteSpace(issue.ObjectId)) return;
        object? found = _state.Pcb.Footprints.FirstOrDefault(x => x.Id == issue.ObjectId)
                        ?? (object?)_state.Pcb.Tracks.FirstOrDefault(x => x.Id == issue.ObjectId)
                        ?? (object?)_state.Pcb.Vias.FirstOrDefault(x => x.Id == issue.ObjectId)
                        ?? (object?)_state.Pcb.Zones.FirstOrDefault(x => x.Id == issue.ObjectId)
                        ?? _state.Pcb.FabricationFeatures.FirstOrDefault(x => x.Id == issue.ObjectId);
        if (found is not null) SelectObject(found);
    }

    private void RefreshLayers(string? preferred=null)
    {
        var names=_stackup.CopperLayers(_state.Pcb).Select(x=>x.Name).ToList();var selected=preferred??(LayerBox.SelectedItem?.ToString());
        LayerBox.ItemsSource=names;LayerBox.SelectedItem=names.FirstOrDefault(x=>x==selected)??names.FirstOrDefault()??"F.Cu";
    }

    private void RefreshAdvancedPanel()
    {
        StackupList.ItemsSource=null;StackupList.ItemsSource=_state.Pcb.Stackup.OrderBy(x=>x.Order).ToList();
        var copper=_stackup.CopperLayers(_state.Pcb);StackupSummary.Text=$"{copper.Count} медных слоёв · {_state.Pcb.Thickness:F3} мм";
        CamPathBox.Text=_state.Pcb.CamDfm.ExecutablePath;CamArgumentsBox.Text=_state.Pcb.CamDfm.ArgumentsTemplate;
        CamStatus.Text=string.IsNullOrWhiteSpace(_state.Pcb.CamDfm.ExecutablePath)?"Ядро не настроено":_state.Pcb.CamDfm.EngineName;
        RefreshRulePanel();
    }

    private void RefreshRulePanel(string? preferred=null)
    {
        var names=_state.Pcb.NetClasses.Select(x=>x.Name).ToList();var selected=preferred??RuleClassBox.SelectedItem?.ToString()??"Default";RuleClassBox.ItemsSource=names;RuleClassBox.SelectedItem=names.FirstOrDefault(x=>x==selected)??"Default";LoadSelectedRule();
    }

    private void RuleClass_SelectionChanged(object? sender,SelectionChangedEventArgs e)=>LoadSelectedRule();

    private void LoadSelectedRule()
    {
        if(RuleWidthBox is null)return;var name=RuleClassBox.SelectedItem?.ToString()??"Default";var rule=_state.Pcb.NetClasses.FirstOrDefault(x=>x.Name==name);if(rule is null)return;
        RuleWidthBox.Text=rule.PreferredTrackWidth.ToString("0.###",CultureInfo.InvariantCulture);RuleMinWidthBox.Text=rule.MinimumTrackWidth.ToString("0.###",CultureInfo.InvariantCulture);RuleClearanceBox.Text=rule.Clearance.ToString("0.###",CultureInfo.InvariantCulture);RuleViaBox.Text=rule.ViaDiameter.ToString("0.###",CultureInfo.InvariantCulture);RuleDrillBox.Text=rule.ViaDrill.ToString("0.###",CultureInfo.InvariantCulture);RuleDiffGapBox.Text=rule.DifferentialGap.ToString("0.###",CultureInfo.InvariantCulture);
        var assigned=_rules.RuleFor(_state.Pcb,NetName);RuleStatus.Text=$"Цепь {NetName}: класс {assigned.Name}";
    }

    private void ApplyRule_Click(object? sender,RoutedEventArgs e)
    {
        var name=RuleClassBox.SelectedItem?.ToString();var rule=_state.Pcb.NetClasses.FirstOrDefault(x=>x.Name==name);if(rule is null)return;var before=Snapshot();rule.PreferredTrackWidth=Math.Max(.05,Parse(RuleWidthBox.Text,rule.PreferredTrackWidth));rule.MinimumTrackWidth=Math.Max(.05,Parse(RuleMinWidthBox.Text,rule.MinimumTrackWidth));rule.Clearance=Math.Max(.05,Parse(RuleClearanceBox.Text,rule.Clearance));rule.ViaDiameter=Math.Max(.2,Parse(RuleViaBox.Text,rule.ViaDiameter));rule.ViaDrill=Math.Max(.1,Parse(RuleDrillBox.Text,rule.ViaDrill));rule.DifferentialGap=Math.Max(.05,Parse(RuleDiffGapBox.Text,rule.DifferentialGap));CommitSnapshot(before);RuleStatus.Text=$"Класс {rule.Name} обновлён";RefreshRulePanel(rule.Name);CheckDrc();
    }

    private void AssignNetClass_Click(object? sender,RoutedEventArgs e)
    {
        var className=RuleClassBox.SelectedItem?.ToString()??"Default";var before=Snapshot();_rules.Assign(_state.Pcb,NetName,className);CommitSnapshot(before);ApplyRuleToInputs(NetName);RuleStatus.Text=$"Цепи {NetName} назначен класс {className}";CheckDrc();
    }

    private void ApplyRuleToInputs(string net)
    {
        var rule=_rules.RuleFor(_state.Pcb,net);TrackWidthBox.Text=rule.PreferredTrackWidth.ToString("0.###",CultureInfo.InvariantCulture);ViaDiameterBox.Text=rule.ViaDiameter.ToString("0.###",CultureInfo.InvariantCulture);ViaDrillBox.Text=rule.ViaDrill.ToString("0.###",CultureInfo.InvariantCulture);PairGapBox.Text=rule.DifferentialGap.ToString("0.###",CultureInfo.InvariantCulture);
    }

    private void AddLayer_Click(object? sender,RoutedEventArgs e)
    {
        var before=Snapshot();var layer=_stackup.AddInternalCopper(_state.Pcb);CommitSnapshot(before);RefreshLayers(layer.Name);RefreshAdvancedPanel();Render();CheckDrc();_state.Status=$"Добавлен слой {layer.Name}";
    }

    private void RemoveLayer_Click(object? sender,RoutedEventArgs e)
    {
        var before=Snapshot();if(!_stackup.RemoveLastInternalCopper(_state.Pcb))return;CommitSnapshot(before);RefreshLayers();RefreshAdvancedPanel();Render();CheckDrc();_state.Status="Последний внутренний слой удалён";
    }

    private async void PickCam_Click(object? sender,RoutedEventArgs e)
    {
        if(OperatingSystem.IsBrowser()){CamStatus.Text="WEB: внешнее CAM/DFM-ядро подключается через сервер расчётов.";CamStatus.Foreground=Brush.Parse("#F0B35A");return;}
        var top=TopLevel.GetTopLevel(this);if(top is null)return;var files=await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Выберите CAM/DFM executable",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("Executable"){Patterns=["*.exe","*.cmd","*.bat"]}]});if(files.Count==0)return;
        CamPathBox.Text=files[0].Path.LocalPath;_state.Pcb.CamDfm.ExecutablePath=CamPathBox.Text;_state.Pcb.CamDfm.EngineName=System.IO.Path.GetFileNameWithoutExtension(CamPathBox.Text);CamStatus.Text=$"Настроено: {_state.Pcb.CamDfm.EngineName}";
    }

    private async void RunCam_Click(object? sender,RoutedEventArgs e)
    {
        if(OperatingSystem.IsBrowser()){CamStatus.Text="WEB: запуск внешнего CAM/DFM требует сервер расчётов.";CamStatus.Foreground=Brush.Parse("#F0B35A");return;}
        var config=_state.Pcb.CamDfm;config.ExecutablePath=CamPathBox.Text??"";config.ArgumentsTemplate=CamArgumentsBox.Text??"\"{gerberZip}\"";var archive=System.IO.Path.Combine(System.IO.Path.GetTempPath(),$"RadioTwin-DFM-{Guid.NewGuid():N}.zip");
        try{CamStatus.Text="Экспорт Gerber и запуск ядра…";await _manufacturing.ExportZipAsync(archive,_state.ProjectName,_state.Pcb);var result=await _cam.RunAsync(config,archive);CamStatus.Text=result.TimedOut?"Тайм-аут CAM/DFM":result.Success?$"✓ Проверка пройдена · {result.Duration.TotalSeconds:F1} с":$"Ошибка CAM/DFM · exit {result.ExitCode}";CamStatus.Foreground=Brush.Parse(result.Success?"#42D9B7":"#FF6577");CamOutput.Text=(result.StandardOutput+Environment.NewLine+result.StandardError).Trim();_state.Status=CamStatus.Text;}
        catch(Exception ex){CamStatus.Text="CAM/DFM: "+ex.Message;CamStatus.Foreground=Brush.Parse("#FF6577");CamOutput.Text=ex.ToString();}
        finally{try{if(File.Exists(archive))File.Delete(archive);}catch{}}
    }

    private void CheckDrc()
    {
        var issues = _pcb.Check(_state.Pcb); IssueList.ItemsSource = issues;
        var errors = issues.Count(i => i.Severity == "ERROR"); var warnings = issues.Count(i => i.Severity == "WARN");
        DrcStatus.Text = errors == 0 ? $"✓ 0 ошибок · {warnings} предупреждений" : $"● {errors} ошибок · {warnings} предупреждений";
        DrcStatus.Foreground = Brush.Parse(errors == 0 ? "#42D9B7" : "#FF6577");
    }

    public void Render()
    {
        if (PcbCanvas is null) return;
        _previewDirty = true;
        if (_board3D) { RefreshBoardPreview(); return; }
        _trackVisuals.Clear();
        _footprintVisuals.Clear();
        PcbCanvas.Children.Clear(); var doc = _state.Pcb;
        PcbCanvas.Width = Math.Max(900, doc.Width * Scale + BoardMargin * 2); PcbCanvas.Height = Math.Max(620, doc.Height * Scale + BoardMargin * 2);
        var board = new Border { Width = doc.Width * Scale, Height = doc.Height * Scale, CornerRadius = new CornerRadius(7), Background = Brush.Parse("#0B4037"), BorderBrush = Brush.Parse("#42D9B7"), BorderThickness = new Thickness(2), IsHitTestVisible = false };
        Canvas.SetLeft(board, BoardMargin); Canvas.SetTop(board, BoardMargin); PcbCanvas.Children.Add(board);
        DrawGrid(doc);

        foreach (var zone in doc.Zones)
        {
            if (!Visible(zone.Layer)) continue;
            var selected = ReferenceEquals(_selected, zone);
            var shape = new Polygon { Points=new Points(PcbGeometry.ZonePoints(zone).Select(p=>Screen((p.X,p.Y)))),Fill=Brush.Parse(LayerFill(zone.Layer)),Stroke=Brush.Parse(selected?"#FFFFFF":LayerColor(zone.Layer)),StrokeThickness=selected?2:1,IsHitTestVisible=true };
            shape.PointerPressed += (_, e) => Zone_PointerPressed(zone, e);PcbCanvas.Children.Add(shape);
        }
        var connectivity = _connectivity.Analyze(doc);
        foreach (var pair in connectivity.Ratsnest) PcbCanvas.Children.Add(CreateLine(pair.From.X, pair.From.Y, pair.To.X, pair.To.Y, "#F0B35A", 1, .65, true));
        foreach (var track in doc.Tracks)
        {
            if (!Visible(track.Layer)) continue;
            var selected = ReferenceEquals(_selected, track);
            var line = CreateLine(track.StartX, track.StartY, track.EndX, track.EndY, selected ? "#FFFFFF" : LayerColor(track.Layer), Math.Max(selected ? 4 : 2, track.Width * Scale), ActiveOpacity(track.Layer), false);
            line.PointerPressed += (_, e) => Track_PointerPressed(track, e); PcbCanvas.Children.Add(line);
            _trackVisuals[track] = line;
        }
        foreach (var via in doc.Vias) DrawVia(via);
        foreach (var footprint in doc.Footprints) DrawFootprint(footprint);
        foreach (var feature in doc.FabricationFeatures.Where(f => double.IsFinite(f.Diameter) && f.Diameter > 0 &&
                     double.IsFinite(f.X) && double.IsFinite(f.Y)))
        {
            var diameter = feature.Diameter * Scale;
            var circle = new Ellipse
            {
                Width = diameter, Height = diameter,
                Fill = Brush.Parse(feature.Layer == "Drill" ? "#071019" : "#4066D6C1"),
                Stroke = Brush.Parse(ReferenceEquals(feature, _selected) ? "#FFFFFF" :
                    feature.Layer == "B.Mask" ? "#8DB2FF" : "#69DFC7"),
                StrokeThickness = 1.5
            };
            ToolTip.SetTip(circle, $"{feature.Layer} · Ø{feature.Diameter:G} мм");
            circle.PointerPressed += (_, e) =>
            {
                if (_tool != PcbTool.Select || !e.GetCurrentPoint(PcbCanvas).Properties.IsLeftButtonPressed) return;
                SelectObject(feature); e.Handled = true;
            };
            Canvas.SetLeft(circle, BoardMargin + feature.X * Scale - diameter / 2);
            Canvas.SetTop(circle, BoardMargin + feature.Y * Scale - diameter / 2);
            PcbCanvas.Children.Add(circle);
        }
        if (_routePoint is not null) { _routePreview = CreateLine(_routePoint.Value.X, _routePoint.Value.Y, _routePoint.Value.X, _routePoint.Value.Y, _routeLayer == "F.Cu" ? "#FF9AA5" : "#79B8FF", Math.Max(2, TrackWidth * Scale), .75, true); PcbCanvas.Children.Add(_routePreview); }
        if(_zonePoints.Count>0)
        {
            for(var i=0;i<_zonePoints.Count-1;i++)PcbCanvas.Children.Add(CreateLine(_zonePoints[i].X,_zonePoints[i].Y,_zonePoints[i+1].X,_zonePoints[i+1].Y,LayerColor(CurrentLayer),2,.9,true));
            foreach(var p in _zonePoints){var vertex=new Ellipse{Width=7,Height=7,Fill=Brush.Parse("#FFFFFF"),IsHitTestVisible=false};Canvas.SetLeft(vertex,BoardMargin+p.X*Scale-3.5);Canvas.SetTop(vertex,BoardMargin+p.Y*Scale-3.5);PcbCanvas.Children.Add(vertex);}
            _zoneEdgePreview=CreateLine(_zonePoints[^1].X,_zonePoints[^1].Y,_zonePoints[^1].X,_zonePoints[^1].Y,LayerColor(CurrentLayer),1,.7,true);PcbCanvas.Children.Add(_zoneEdgePreview);
        }

        BoardSizeText.Text = $"{doc.Width:F1} × {doc.Height:F1} × {doc.Thickness:F1} мм";
        PcbSummaryText.Text = $"{doc.Footprints.Count(x=>!x.IsOrphaned)} footprints · {doc.Footprints.Count(x=>x.IsOrphaned)} архивных · {doc.Tracks.Count} tracks\n{doc.Vias.Count} vias · {doc.Zones.Count} зон · {doc.DifferentialPairs.Count} diff pairs\n{doc.NetConstraints.Count} сквозных правил · {_stackup.CopperLayers(doc).Count} слоя · {connectivity.Ratsnest.Count} не разведено";
        ConnectivityStatus.Text=connectivity.TotalPadCount==0?"Нет электрических площадок":$"Связность: {connectivity.ConnectedPadCount}/{connectivity.TotalPadCount} pads · {connectivity.RoutedNetCount}/{connectivity.NetCount} цепей";
        ConnectivityStatus.Foreground=Brush.Parse(connectivity.Ratsnest.Count==0?"#42D9B7":"#F0B35A");
        LayerBadge.Text = $"{CurrentLayer} · медный слой";
        LayerBadge.Foreground = Brush.Parse(LayerColor(CurrentLayer));
        UpdateInspector();
    }

    private void DrawGrid(PcbDocument doc)
    {
        const double visualGrid = 2.5;
        for (double x = 0; x <= doc.Width; x += visualGrid) PcbCanvas.Children.Add(CreateLine(x, 0, x, doc.Height, "#6A958A", x % 10 == 0 ? 1 : .5, .18, true));
        for (double y = 0; y <= doc.Height; y += visualGrid) PcbCanvas.Children.Add(CreateLine(0, y, doc.Width, y, "#6A958A", y % 10 == 0 ? 1 : .5, .18, true));
    }

    private void DrawFootprint(PcbFootprint footprint)
    {
        if (!Visible(footprint.Side)) return;
        var card = new Border { Width = 92, Height = 54, Opacity=footprint.IsOrphaned?.55:1, CornerRadius = new CornerRadius(5), Background = Brush.Parse(footprint.IsOrphaned?"#351C25":footprint.IsSelected ? "#245D55" : "#17372F"), BorderBrush = Brush.Parse(footprint.IsOrphaned?"#FF6577":footprint.IsSelected ? "#FFFFFF" : "#D5C16B"), BorderThickness = new Thickness(footprint.IsSelected ? 2 : 1), Child = new TextBlock { Text = (footprint.IsOrphaned?"АРХИВ · ":"") + footprint.Reference + "\n" + footprint.Name, FontSize = 9, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center } };
        var visuals = _footprintVisuals[footprint] = [(card, null)];
        card.PointerPressed += (_, e) => Footprint_PointerPressed(footprint, e);
        Canvas.SetLeft(card, BoardMargin + footprint.X * Scale - card.Width / 2); Canvas.SetTop(card, BoardMargin + footprint.Y * Scale - card.Height / 2); PcbCanvas.Children.Add(card);
        foreach (var pad in footprint.Pads)
        {
            var pos = PcbDesignService.PadPosition(footprint, pad); var shape = new Ellipse { Width = Math.Max(7, pad.Width * Scale), Height = Math.Max(7, pad.Height * Scale), Fill = Brush.Parse("#D7A948"), Stroke = Brush.Parse("#FFF0B3"), StrokeThickness = 1 };
            shape.PointerPressed += (_, e) => Pad_PointerPressed(footprint, pad, e);
            Canvas.SetLeft(shape, BoardMargin + pos.X * Scale - shape.Width / 2); Canvas.SetTop(shape, BoardMargin + pos.Y * Scale - shape.Height / 2); PcbCanvas.Children.Add(shape);
            visuals.Add((shape, pad));
        }
    }

    private void MoveFootprintVisuals(PcbFootprint footprint)
    {
        if (_footprintVisuals.TryGetValue(footprint, out var visuals))
        foreach (var (control, pad) in visuals)
        {
            var position = Screen(pad is null ? (footprint.X, footprint.Y) : PcbDesignService.PadPosition(footprint, pad));
            Canvas.SetLeft(control, position.X - control.Width / 2);
            Canvas.SetTop(control, position.Y - control.Height / 2);
        }
        foreach (var track in _state.Pcb.Tracks)
        {
            if (track.StartFootprintId != footprint.Id && track.EndFootprintId != footprint.Id) continue;
            if (!_trackVisuals.TryGetValue(track, out var line)) continue;
            line.StartPoint = Screen((track.StartX, track.StartY));
            line.EndPoint = Screen((track.EndX, track.EndY));
        }
    }

    private void DrawVia(PcbVia via)
    {
        var selected = ReferenceEquals(_selected, via);
        var outer = new Ellipse { Width = Math.Max(8, via.Diameter * Scale), Height = Math.Max(8, via.Diameter * Scale), Fill = Brush.Parse("#D7A948"), Stroke = Brush.Parse(selected ? "#FFFFFF" : "#A56E1A"), StrokeThickness = selected ? 2 : 1 };
        outer.PointerPressed += (_, e) => Via_PointerPressed(via, e);
        Canvas.SetLeft(outer, BoardMargin + via.X * Scale - outer.Width / 2); Canvas.SetTop(outer, BoardMargin + via.Y * Scale - outer.Height / 2); PcbCanvas.Children.Add(outer);
        var hole = new Ellipse { Width = Math.Max(3, via.Drill * Scale), Height = Math.Max(3, via.Drill * Scale), Fill = Brush.Parse("#071019"), IsHitTestVisible = false };
        Canvas.SetLeft(hole, BoardMargin + via.X * Scale - hole.Width / 2); Canvas.SetTop(hole, BoardMargin + via.Y * Scale - hole.Height / 2); PcbCanvas.Children.Add(hole);
    }

    private void UpdateRoutePreview((double X, double Y) point)
    {
        if (_routePoint is null || _routePreview is null) return;
        _routePreview.StartPoint = Screen(_routePoint.Value); _routePreview.EndPoint = Screen(point);
    }

    private string Snapshot() => JsonSerializer.Serialize(_state.Pcb, _json);
    private void CommitSnapshot(string before) { if (before == Snapshot()) return; _undo.Push(before); _redo.Clear(); }
    private void Restore(string json) { _state.Pcb = JsonSerializer.Deserialize<PcbDocument>(json, _json) ?? new PcbDocument();_stackup.EnsureDefault(_state.Pcb);_rules.EnsureDefaults(_state.Pcb);_selected = null;LoadBoardFields();RefreshLayers();RefreshAdvancedPanel(); }
    private void Undo() { CancelRouteStateOnly(); if (_undo.Count == 0) return; _redo.Push(Snapshot()); Restore(_undo.Pop()); _state.Status = "Изменение PCB отменено"; Render(); CheckDrc(); }
    private void Redo() { CancelRouteStateOnly(); if (_redo.Count == 0) return; _undo.Push(Snapshot()); Restore(_redo.Pop()); _state.Status = "Изменение PCB повторено"; Render(); CheckDrc(); }
    private void CancelRouteStateOnly() { _routePoint = null; _routePointAnchor = null; _routeSnapshot = null; _zonePoints.Clear(); _zoneEdgePreview=null; }

    private (double X, double Y) BoardPoint(Point screen) => (Snap((screen.X - BoardMargin) / Scale), Snap((screen.Y - BoardMargin) / Scale));
    private bool InsideBoard((double X, double Y) p) => p.X >= 0 && p.Y >= 0 && p.X <= _state.Pcb.Width && p.Y <= _state.Pcb.Height;
    private static Point Screen((double X, double Y) p) => new(BoardMargin + p.X * Scale, BoardMargin + p.Y * Scale);
    private double Snap(double value) => Math.Round(value / GridStep) * GridStep;
    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
    private bool Visible(string layer) => ShowAllLayersBox.IsChecked == true || layer == CurrentLayer;
    private double ActiveOpacity(string layer) => ShowAllLayersBox.IsChecked == true && layer != CurrentLayer ? .55 : 1;
    private string CurrentLayer => LayerBox.SelectedItem switch { ComboBoxItem item=>item.Content?.ToString()??"F.Cu",string text=>text,_=>"F.Cu"};
    private double GridStep => Parse((GridBox.SelectedItem as ComboBoxItem)?.Content?.ToString(), .5);
    private double TrackWidth => Math.Max(.05, Parse(TrackWidthBox.Text, .25));
    private double ViaDiameter => Math.Max(.2, Parse(ViaDiameterBox.Text, .8));
    private double ViaDrill => Math.Max(.1, Parse(ViaDrillBox.Text, .4));
    private double ZoneClearance => Math.Max(0, Parse(ZoneClearanceBox.Text, .25));
    private string NetName => string.IsNullOrWhiteSpace(NetNameBox.Text) ? "Net-manual" : NetNameBox.Text.Trim();
    private string NegativeNet => string.IsNullOrWhiteSpace(NegativeNetBox.Text)?NetName+"-":NegativeNetBox.Text.Trim();
    private double PairGap => Math.Max(.05,Parse(PairGapBox.Text,.2));
    private string NextCopperLayer(string layer){var layers=_stackup.CopperLayers(_state.Pcb).Select(x=>x.Name).ToList();if(layers.Count==0)return layer;var index=layers.FindIndex(x=>x.Equals(layer,StringComparison.OrdinalIgnoreCase));return layers[(Math.Max(0,index)+1)%layers.Count];}
    private string AnchorText(string footprintId,string padNumber){if(string.IsNullOrWhiteSpace(footprintId))return"свободно";var footprint=_state.Pcb.Footprints.FirstOrDefault(x=>x.Id==footprintId);return footprint is null?$"удалено:{padNumber}":$"{footprint.Reference}.{padNumber}";}
    private static string LayerColor(string layer)=>layer switch{"F.Cu"=>"#FF6577","B.Cu"=>"#2F91FF","In1.Cu"=>"#C47AFF","In2.Cu"=>"#F0B35A",_=>"#42D9B7"};
    private static string LayerFill(string layer)=>layer switch{"F.Cu"=>"#3DFF6577","B.Cu"=>"#3D2F91FF","In1.Cu"=>"#3DC47AFF","In2.Cu"=>"#3DF0B35A",_=>"#3D42D9B7"};
    private static double Parse(string? value, double fallback) => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var result) || double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out result) ? result : fallback;
    private static Line CreateLine(double x1, double y1, double x2, double y2, string color, double width, double opacity, bool hitTestDisabled) => new() { StartPoint = new Point(BoardMargin + x1 * Scale, BoardMargin + y1 * Scale), EndPoint = new Point(BoardMargin + x2 * Scale, BoardMargin + y2 * Scale), Stroke = Brush.Parse(color), StrokeThickness = width, Opacity = opacity, IsHitTestVisible = !hitTestDisabled };
}
