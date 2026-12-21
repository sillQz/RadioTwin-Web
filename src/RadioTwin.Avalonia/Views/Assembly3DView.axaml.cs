using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RadioTwin.Avalonia.Controls;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.Avalonia.Views;

public partial class Assembly3DView : UserControl
{
    private readonly AppState _state;
    private readonly AssemblyEngineeringService _engineering = new();
    private readonly EnclosureDesignService _design = new();
    private readonly StepFacetedExportService _step = new();
    private readonly AssemblySceneService _scene = new();
    private AssemblyTestResult? _result;
    private AssemblySceneObject? _selectedObject;
    private bool _refreshingScene;

    public Assembly3DView() : this(new AppState()) { }

    public Assembly3DView(AppState state)
    {
        InitializeComponent();
        _state = state;
        DataContext = state;
        PackageKindBox.ItemsSource=Enum.GetValues<ComponentPackageKind>().Select(ComponentModel3DService.KindName).ToList();
        if (state.Pcb.Footprints.Count == 0 && state.Schematic.Components.Count > 0)
            new PcbEcoService().Synchronize(state.Schematic, state.Pcb);
        if (state.Assembly.Standoffs.Count == 0) _design.CreateCornerStandoffs(state.Assembly, state.Pcb);
        TemplateBox.ItemsSource = _design.Templates;
        TemplateBox.SelectedIndex = 0;
        CutoutFaceBox.SelectedIndex = 0;
        CutoutShapeBox.SelectedIndex = 0;
        ShadingBox.SelectedIndex = (int)state.Assembly.ShadingMode;
        GridBox.IsChecked = state.Assembly.ShowGrid;
        AxesBox.IsChecked = state.Assembly.ShowAxes;
        OutlinesBox.IsChecked = state.Assembly.ShowOutlines;
        Viewport.SelectionChanged += (_, id) => SelectSceneObject(id, false);
        Viewport.SceneChanged += (_, _) => { LoadObjectEditor(); RefreshSummary(); };
        Viewport.ToolChanged += (_, _) => UpdateToolButtons(Viewport.Tool);
        new ComponentModel3DService().Synchronize(_state.Pcb,_state.Assembly);
        LoadEditor();
        RefreshScene();
        Evaluate();
        SetTool(SceneTransformTool.Select);
    }

    public async void RefreshFromProject()
    {
        await SynchronizeLinkedModelsAsync(false);
        LoadEditor();
        RefreshScene();
    }

    private void AddBox_Click(object? sender, RoutedEventArgs e) =>
        AddPrimitive(ScenePrimitiveKind.Box);
    private void AddCylinder_Click(object? sender, RoutedEventArgs e) =>
        AddPrimitive(ScenePrimitiveKind.Cylinder);
    private void AddSphere_Click(object? sender, RoutedEventArgs e) =>
        AddPrimitive(ScenePrimitiveKind.Sphere);

    private void AddPrimitive(ScenePrimitiveKind kind)
    {
        var value = _scene.AddPrimitive(_state.Assembly, kind);
        RefreshScene(value);
        Evaluate();
        _state.Status = $"Создан 3D-объект «{value.Name}».";
    }

    private async void ImportModel_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Импорт 3D-модели корпуса или механического объекта",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("3D-модели OBJ / STEP") { Patterns = ["*.obj", "*.step", "*.stp"] },
                new FilePickerFileType("Wavefront OBJ") { Patterns = ["*.obj"] },
                new FilePickerFileType("STEP") { Patterns = ["*.step", "*.stp"] }
            ]
        });
        if (files.Count == 0) return;
        try
        {
            ImportStatusText.Text = "Импорт и построение mesh-preview…";
            var asEnclosure = ImportAsEnclosureBox.IsChecked == true;
            var result = await _scene.ImportAsync(files[0].Path.LocalPath, _state.Assembly,
                asEnclosure ? SceneObjectRole.Enclosure : SceneObjectRole.Mechanical);
            if (asEnclosure) _scene.UseAsEnclosure(_state.Assembly, result.Object);
            RefreshScene(result.Object);
            LoadEditor();
            Evaluate();
            ImportStatusText.Text =
                $"{result.Object.Name}: {result.Vertices:N0} vertices · {result.Triangles:N0} triangles · {result.Format}" +
                (string.IsNullOrWhiteSpace(result.Warning) ? "" : $"\n{result.Warning}");
            _state.Status = asEnclosure
                ? "Импортированная геометрия сразу заменила визуал корпуса."
                : "3D-модель добавлена в сцену.";
        }
        catch (Exception ex)
        {
            ImportStatusText.Text = "Ошибка импорта: " + ex.Message;
            _state.Status = "Ошибка импорта 3D: " + ex.Message;
        }
    }

    private async void SyncModels_Click(object? sender, RoutedEventArgs e) =>
        await SynchronizeLinkedModelsAsync(true);

    private async Task SynchronizeLinkedModelsAsync(bool reportEmpty)
    {
        var log = await _scene.SynchronizeComponentModelsAsync(_state.Pcb, _state.Assembly);
        RefreshScene();
        Evaluate();
        if (log.Count > 0)
        {
            ImportStatusText.Text = string.Join("\n", log.Take(8));
            _state.Status = $"Синхронизировано 3D-моделей компонентов: {log.Count}.";
        }
        else if (reportEmpty)
        {
            ImportStatusText.Text = "Все устанавливаемые компоненты имеют 3D-модели. Для точной формы назначьте модель производителя.";
            _state.Status = "3D-сборка обновлена.";
        }
    }

    private void SceneObjectList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingScene) return;
        SelectSceneObject((SceneObjectList.SelectedItem as AssemblySceneObject)?.Id, true);
    }

    private void SelectSceneObject(string? id, bool updateViewport)
    {
        _selectedObject = _state.Assembly.SceneObjects.FirstOrDefault(x => x.Id == id);
        _state.Assembly.SelectedSceneObjectId = _selectedObject?.Id ?? "";
        _refreshingScene = true;
        SceneObjectList.SelectedItem = _selectedObject;
        _refreshingScene = false;
        if (updateViewport) Viewport.SelectObject(id);
        LoadObjectEditor();
        ViewportStatusText.Text = _selectedObject is null
            ? "MMB/Alt+ЛКМ — орбита · Shift+MMB/ПКМ — панорама · колесо — zoom"
            : _selectedObject.IsLocked
                ? $"{_selectedObject.Name} · двойной щелчок — приблизить"
                : "G/R/S · перетащите ось · Ctrl — шаг · Esc — отмена";
    }

    private void RefreshScene(AssemblySceneObject? preferred = null)
    {
        var id = preferred?.Id ?? _selectedObject?.Id ?? _state.Assembly.SelectedSceneObjectId;
        _refreshingScene = true;
        SceneObjectList.ItemsSource = null;
        SceneObjectList.ItemsSource = new object[]
            {
                "▣ Параметрический корпус",
                $"▤ PCB-сборка · {_state.Pcb.Footprints.Count(x => !x.IsOrphaned)} footprints",
                "◈ Камера · активный вид"
            }
            .Concat(_state.Assembly.SceneObjects.Cast<object>()).ToList();
        _selectedObject = _state.Assembly.SceneObjects.FirstOrDefault(x => x.Id == id);
        SceneObjectList.SelectedItem = _selectedObject;
        _refreshingScene = false;
        _state.Assembly.SelectedSceneObjectId = _selectedObject?.Id ?? "";
        Viewport.SelectObject(_selectedObject?.Id);
        LoadObjectEditor();
        RefreshSummary();
    }

    private void ApplyObject_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedObject is null) return;
        if(!string.IsNullOrEmpty(_selectedObject.LinkedFootprintId))
        {_state.Status="Положение компонента задаётся через редактор компонента и PCB.";return;}
        _selectedObject.Name = string.IsNullOrWhiteSpace(ObjectNameBox.Text)
            ? _selectedObject.Name
            : ObjectNameBox.Text.Trim();
        _selectedObject.Role = (SceneObjectRole)Math.Clamp(ObjectRoleBox.SelectedIndex, 0, 4);
        _selectedObject.X = Parse(ObjectXBox.Text, _selectedObject.X);
        _selectedObject.Y = Parse(ObjectYBox.Text, _selectedObject.Y);
        _selectedObject.Z = Parse(ObjectZBox.Text, _selectedObject.Z);
        _selectedObject.RotationX = Parse(ObjectRxBox.Text, _selectedObject.RotationX);
        _selectedObject.RotationY = Parse(ObjectRyBox.Text, _selectedObject.RotationY);
        _selectedObject.RotationZ = Parse(ObjectRzBox.Text, _selectedObject.RotationZ);
        _selectedObject.ScaleX = Clamp(ObjectSxBox.Text, .001, 1000, _selectedObject.ScaleX);
        _selectedObject.ScaleY = Clamp(ObjectSyBox.Text, .001, 1000, _selectedObject.ScaleY);
        _selectedObject.ScaleZ = Clamp(ObjectSzBox.Text, .001, 1000, _selectedObject.ScaleZ);
        _selectedObject.SizeX = Clamp(ObjectSizeXBox.Text, .001, 100_000, _selectedObject.SizeX);
        _selectedObject.SizeY = Clamp(ObjectSizeYBox.Text, .001, 100_000, _selectedObject.SizeY);
        _selectedObject.SizeZ = Clamp(ObjectSizeZBox.Text, .001, 100_000, _selectedObject.SizeZ);
        _selectedObject.ColorHex = NormalizeColor(ObjectColorBox.Text, _selectedObject.ColorHex);
        _selectedObject.Opacity = Clamp(ObjectOpacityBox.Text, 0, 1, _selectedObject.Opacity);
        _selectedObject.IsVisible = ObjectVisibleBox.IsChecked == true;
        _selectedObject.IsLocked = ObjectLockedBox.IsChecked == true;
        if (_selectedObject.ReplacesParametricEnclosure)
            _scene.UseAsEnclosure(_state.Assembly, _selectedObject);
        RefreshScene(_selectedObject);
        Evaluate();
        _state.Status = $"Трансформация {_selectedObject.Name} применена.";
    }

    private void ResetObject_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedObject is null || _selectedObject.IsLocked) return;
        _selectedObject.X = _selectedObject.Y = 0;
        _selectedObject.Z = _selectedObject.SizeZ / 2;
        _selectedObject.RotationX = _selectedObject.RotationY = _selectedObject.RotationZ = 0;
        _selectedObject.ScaleX = _selectedObject.ScaleY = _selectedObject.ScaleZ = 1;
        RefreshScene(_selectedObject);
        Evaluate();
    }

    private void DuplicateObject_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedObject is null) return;
        var clone = _scene.Duplicate(_state.Assembly, _selectedObject);
        RefreshScene(clone);
        Evaluate();
    }

    private void DeleteObject_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedObject is null || _selectedObject.IsLocked) return;
        var replaced = _selectedObject.ReplacesParametricEnclosure;
        _state.Assembly.SceneObjects.Remove(_selectedObject);
        if (replaced) _state.Assembly.Enclosure.ShowLid = true;
        _selectedObject = null;
        RefreshScene();
        Evaluate();
        _state.Status = "3D-объект удалён.";
    }

    private void UseAsEnclosure_Click(object? sender, RoutedEventArgs e)
    {
        if (_selectedObject is null) return;
        _scene.UseAsEnclosure(_state.Assembly, _selectedObject);
        _selectedObject.Opacity = Math.Min(_selectedObject.Opacity, .48);
        LoadEditor();
        RefreshScene(_selectedObject);
        Evaluate();
        _state.Status = "Выбранная mesh-геометрия используется как визуал и габарит корпуса.";
    }

    private void LoadObjectEditor()
    {
        var value = _selectedObject;
        LoadPackageEditor();
        var enabled = value is not null;
        ObjectNameBox.IsEnabled = ObjectRoleBox.IsEnabled = enabled;
        ObjectNameBox.Text = value?.Name ?? "";
        ObjectRoleBox.SelectedIndex = value is null ? 0 : (int)value.Role;
        ObjectXBox.Text = F(value?.X ?? 0); ObjectYBox.Text = F(value?.Y ?? 0); ObjectZBox.Text = F(value?.Z ?? 0);
        ObjectRxBox.Text = F(value?.RotationX ?? 0); ObjectRyBox.Text = F(value?.RotationY ?? 0);
        ObjectRzBox.Text = F(value?.RotationZ ?? 0);
        ObjectSxBox.Text = F(value?.ScaleX ?? 1); ObjectSyBox.Text = F(value?.ScaleY ?? 1);
        ObjectSzBox.Text = F(value?.ScaleZ ?? 1);
        ObjectSizeXBox.Text = F(value?.SizeX ?? 0); ObjectSizeYBox.Text = F(value?.SizeY ?? 0);
        ObjectSizeZBox.Text = F(value?.SizeZ ?? 0);
        ObjectColorBox.Text = value?.ColorHex ?? "";
        ObjectOpacityBox.Text = F(value?.Opacity ?? 1);
        ObjectVisibleBox.IsChecked = value?.IsVisible ?? false;
        ObjectLockedBox.IsChecked = value?.IsLocked ?? false;
        ObjectMeshInfoText.Text = value is null
            ? "Выберите объект в Outliner или непосредственно во viewport."
            : $"{value.Kind} · {value.VertexCount:N0} vertices · {value.TriangleCount:N0} triangles" +
              (string.IsNullOrWhiteSpace(value.SourcePath) ? "" : $"\n{value.SourceFormat}: {value.SourcePath}") +
              (string.IsNullOrWhiteSpace(value.ImportWarning) ? "" : $"\n⚠ {value.ImportWarning}");
    }

    private PcbFootprint? SelectedFootprint => _state.Pcb.Footprints.FirstOrDefault(f=>f.Id==_selectedObject?.LinkedFootprintId);

    private void LoadPackageEditor()
    {
        if(PackageEditor is null)return;
        var f=SelectedFootprint;PackageEditor.IsVisible=f is not null;
        MechanicalEditor.IsVisible=f is null;
        if(f is null)return;
        var p=ComponentModel3DService.Profile(f);
        PackageQualityText.Text=_selectedObject?.ModelQuality;
        PackageKindBox.SelectedIndex=(int)(f.Package3D??new()).Kind;
        PackageLengthBox.Text=F(p.Length);PackageWidthBox.Text=F(p.Width);PackageHeightBox.Text=F(p.Height);
        PackageXBox.Text=F(f.X);PackageYBox.Text=F(f.Y);PackageRotationBox.Text=F(f.Rotation);
        PackageSideBox.SelectedIndex=f.Side=="B.Cu"?1:0;
        PackageKindBox.IsEnabled=PackageLengthBox.IsEnabled=PackageWidthBox.IsEnabled=PackageHeightBox.IsEnabled=_selectedObject?.IsGeneratedComponent==true;
    }

    private void ApplyPackage_Click(object? sender,RoutedEventArgs e)
    {
        var f=SelectedFootprint;if(f is null)return;
        var x=Parse(PackageXBox.Text,double.NaN);var y=Parse(PackageYBox.Text,double.NaN);var angle=Parse(PackageRotationBox.Text,double.NaN);
        var length=Parse(PackageLengthBox.Text,double.NaN);var width=Parse(PackageWidthBox.Text,double.NaN);var height=Parse(PackageHeightBox.Text,double.NaN);
        if(!new[]{x,y,angle,length,width,height}.All(double.IsFinite)||length<=0||width<=0||height<=0||length>1000||width>1000||height>1000)
        {_state.Status="Введите конечные числа; размеры корпуса должны быть в диапазоне 0…1000 мм и больше нуля.";return;}
        f.X=x;f.Y=y;f.Rotation=angle%360;f.Side=PackageSideBox.SelectedIndex==1?"B.Cu":"F.Cu";
        new PcbTrackAttachmentService().UpdateAnchoredEndpoints(_state.Pcb, f);
        if(_selectedObject?.IsGeneratedComponent==true)
        {
            f.Package3D??=new();f.Package3D.Kind=(ComponentPackageKind)Math.Clamp(PackageKindBox.SelectedIndex,0,10);
            f.Package3D.BodyLength=length;f.Package3D.BodyWidth=width;f.Package3D.BodyHeight=height;
        }
        _state.Assembly.LastMultiphysicsResult=null;
        new ComponentModel3DService().Synchronize(_state.Pcb,_state.Assembly);
        RefreshScene();Evaluate();_state.Status=$"{f.Reference}: PCB и 3D обновлены. Мультифизику необходимо пересчитать.";
    }

    private void OpenComponentPcb_Click(object? sender,RoutedEventArgs e)
    {if(SelectedFootprint is {} f)_state.RequestCrossProbe("pcb",f.SchematicComponentId);}
    private void Bottom_Click(object? sender,RoutedEventArgs e)=>Viewport.SetCameraPreset(ViewportCameraPreset.Bottom);
    private void AssemblyDisplay_Click(object? sender,RoutedEventArgs e)
    {
        _state.Assembly.ShowEnclosure=EnclosureVisibleBox.IsChecked==true;
        _state.Assembly.ShowComponentLabels=LabelsVisibleBox.IsChecked==true;
        Viewport.SetScene(_state.Pcb,_state.Assembly,_result);
    }
    private void SelectTool_Click(object? sender, RoutedEventArgs e) => SetTool(SceneTransformTool.Select);
    private void MoveTool_Click(object? sender, RoutedEventArgs e) => SetTool(SceneTransformTool.Move);
    private void RotateTool_Click(object? sender, RoutedEventArgs e) => SetTool(SceneTransformTool.Rotate);
    private void ScaleTool_Click(object? sender, RoutedEventArgs e) => SetTool(SceneTransformTool.Scale);

    private void SetTool(SceneTransformTool tool)
    {
        Viewport.SetTool(tool);
        UpdateToolButtons(tool);
    }

    private void UpdateToolButtons(SceneTransformTool tool)
    {
        SelectToolButton.Classes.Set("accent", tool == SceneTransformTool.Select);
        MoveToolButton.Classes.Set("accent", tool == SceneTransformTool.Move);
        RotateToolButton.Classes.Set("accent", tool == SceneTransformTool.Rotate);
        ScaleToolButton.Classes.Set("accent", tool == SceneTransformTool.Scale);
    }

    private void Perspective_Click(object? sender, RoutedEventArgs e) =>
        Viewport.SetCameraPreset(ViewportCameraPreset.Perspective);
    private void Top_Click(object? sender, RoutedEventArgs e) =>
        Viewport.SetCameraPreset(ViewportCameraPreset.Top);
    private void Front_Click(object? sender, RoutedEventArgs e) =>
        Viewport.SetCameraPreset(ViewportCameraPreset.Front);
    private void Right_Click(object? sender, RoutedEventArgs e) =>
        Viewport.SetCameraPreset(ViewportCameraPreset.Right);
    private void Frame_Click(object? sender, RoutedEventArgs e) => Viewport.FrameSelection();
    private void ResetView_Click(object? sender, RoutedEventArgs e) => Viewport.ResetView();

    private void Shading_Changed(object? sender, SelectionChangedEventArgs e)
    {
        if (Viewport is null) return;
        _state.Assembly.ShadingMode = (ViewportShadingMode)Math.Clamp(ShadingBox.SelectedIndex, 0, 3);
        _state.Assembly.VisualMode = _state.Assembly.ShadingMode == ViewportShadingMode.Thermal
            ? "Thermal"
            : "Realistic";
        Viewport.SetVisualMode(_state.Assembly.VisualMode);
        Viewport.SetScene(_state.Pcb, _state.Assembly, _result);
    }

    private void ViewportOption_Click(object? sender, RoutedEventArgs e)
    {
        _state.Assembly.ShowGrid = GridBox.IsChecked == true;
        _state.Assembly.ShowAxes = AxesBox.IsChecked == true;
        _state.Assembly.ShowOutlines = OutlinesBox.IsChecked == true;
        Viewport.SetScene(_state.Pcb, _state.Assembly, _result);
    }

    private void ApplyTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (TemplateBox.SelectedItem is not EnclosureTemplate template) return;
        foreach (var item in _state.Assembly.SceneObjects) item.ReplacesParametricEnclosure = false;
        _design.ApplyTemplate(template, _state.Assembly, _state.Pcb);
        LoadEditor();
        Evaluate();
        _state.Status = $"Применён корпус: {template.Name}.";
    }

    private void ApplyCase_Click(object? sender, RoutedEventArgs e)
    {
        var box = _state.Assembly.Enclosure;
        box.Name = string.IsNullOrWhiteSpace(CaseNameBox.Text) ? "Пользовательский корпус" : CaseNameBox.Text.Trim();
        box.Style = EnclosureStyle.Custom;
        box.Width = Clamp(WidthBox.Text, 30, 1000, box.Width);
        box.Depth = Clamp(DepthBox.Text, 30, 1000, box.Depth);
        box.Height = Clamp(HeightBox.Text, 10, 500, box.Height);
        box.Wall = Clamp(WallBox.Text, .8, 20, box.Wall);
        box.CornerRadius = Clamp(RadiusBox.Text, 0, 100, box.CornerRadius);
        box.VentArea = Clamp(VentBox.Text, 0, 100000, box.VentArea);
        box.ColorHex = NormalizeColor(ColorBox.Text, box.ColorHex);
        box.Material = MaterialBox.SelectedIndex switch
        {
            0 => EnclosureMaterial.Abs,
            1 => EnclosureMaterial.Polycarbonate,
            3 => EnclosureMaterial.Steel,
            _ => EnclosureMaterial.Aluminum
        };
        box.BoardOffsetX = Clamp(BoardOffsetXBox.Text, -box.Width / 2, box.Width / 2, box.BoardOffsetX);
        box.BoardOffsetY = Clamp(BoardOffsetYBox.Text, -box.Depth / 2, box.Depth / 2, box.BoardOffsetY);
        box.ShowLid = ShowLidBox.IsChecked == true;
        box.ExplodedView = ExplodedBox.IsChecked == true;
        _state.Assembly.BoardElevation = Clamp(BoardElevationBox.Text, box.Wall, box.Height - 2,
            _state.Assembly.BoardElevation);
        Evaluate();
    }

    private void FitBoard_Click(object? sender, RoutedEventArgs e)
    {
        _design.FitToBoard(_state.Assembly, _state.Pcb);
        LoadEditor();
        Evaluate();
        _state.Status = "Корпус подогнан под PCB и высоту компонентов.";
    }

    private void Standoffs_Click(object? sender, RoutedEventArgs e)
    {
        _design.CreateCornerStandoffs(_state.Assembly, _state.Pcb);
        LoadEditor();
        Evaluate();
        _state.Status = "Созданы четыре монтажные стойки.";
    }

    private void AddCutout_Click(object? sender, RoutedEventArgs e)
    {
        var cutout = new EnclosureCutout
        {
            Name = string.IsNullOrWhiteSpace(CutoutNameBox.Text) ? "Вырез" : CutoutNameBox.Text.Trim(),
            Face = (EnclosureFace)Math.Clamp(CutoutFaceBox.SelectedIndex, 0, 5),
            Shape = (EnclosureCutoutShape)Math.Clamp(CutoutShapeBox.SelectedIndex, 0, 1),
            X = Parse(CutoutXBox.Text),
            Z = Parse(CutoutZBox.Text, 10),
            Width = Clamp(CutoutWidthBox.Text, .5, 500, 12),
            Height = Clamp(CutoutHeightBox.Text, .5, 500, 8),
            Diameter = Clamp(CutoutDiameterBox.Text, .5, 500, 8)
        };
        _state.Assembly.Cutouts.Add(cutout);
        CutoutNameBox.Text = "";
        LoadEditor();
        Evaluate();
        _state.Status = $"Добавлен вырез: {cutout.Name}.";
    }

    private void DeleteCutout_Click(object? sender, RoutedEventArgs e)
    {
        if (CutoutList.SelectedItem is not EnclosureCutout cutout) return;
        _state.Assembly.Cutouts.Remove(cutout);
        LoadEditor();
        Evaluate();
        _state.Status = "Вырез удалён.";
    }

    private void Evaluate_Click(object? sender, RoutedEventArgs e)
    {
        _engineering.ApplyPreset(_state.Assembly.Environment,
            (WeatherPreset)Math.Max(0, WeatherBox.SelectedIndex));
        Evaluate();
    }

    private void Short_Click(object? sender, RoutedEventArgs e)
    {
        var first = _state.Pcb.Footprints.FirstOrDefault(x => !x.IsOrphaned);
        if (first is null) return;
        _state.Assembly.Environment.ShortCircuit = true;
        _state.Assembly.Environment.ShortFootprintId = first.Id;
        Evaluate();
    }

    private void Reset_Click(object? sender, RoutedEventArgs e)
    {
        _state.Assembly.Environment.ShortCircuit = false;
        _state.Assembly.Environment.ShortFootprintId = "";
        Evaluate();
    }

    private void OpenMultiphysics_Click(object? sender, RoutedEventArgs e) =>
        _state.RequestCrossProbe("solvers", "");

    private void Evaluate()
    {
        new ComponentModel3DService().Synchronize(_state.Pcb,_state.Assembly);
        _result = _engineering.Evaluate(_state.Pcb, _state.Schematic, _state.Assembly);
        Viewport.SetScene(_state.Pcb, _state.Assembly, _result);
        ResultStatus.Text = _result.Status;
        ResultStatus.Foreground = Brush.Parse(_result.Status.Contains("АВАР", StringComparison.OrdinalIgnoreCase)
            ? "#FF6577"
            : _result.Status.Contains("ПРЕД", StringComparison.OrdinalIgnoreCase) ? "#F0B35A" : "#42D9B7");
        HotspotText.Text = $"{_result.HotspotTemperatureC:F1} °C";
        ThermalText.Text =
            $"плата {_result.BoardTemperatureC:F1} °C\nкорпус {_result.EnclosureTemperatureC:F1} °C";
        ShortText.Text = _result.ShortCurrentA > 0 ? $"{_result.ShortCurrentA:F1} A" : "не обнаружено";
        var coupled = _state.Assembly.LastMultiphysicsResult;
        MultiphysicsText.Text = coupled is null
            ? "ещё не выполнен"
            : $"{coupled.Status} · {coupled.HotspotTemperatureC:F1} °C · {coupled.MaximumStressMpa:F1} МПа · EMC {coupled.EmcMarginDb:+0.0;-0.0;0.0} dB\nКонденсация: запас {coupled.CondensationMarginC:F1} °C · {coupled.CalculatedAt:g}";
        ExplanationText.Text = _result.Explanation;
        RefreshSummary();
        _state.Status = "3D / CAE: " + _result.Status;
    }

    private void LoadEditor()
    {
        var box = _state.Assembly.Enclosure;
        EnclosureVisibleBox.IsChecked=_state.Assembly.ShowEnclosure;
        LabelsVisibleBox.IsChecked=_state.Assembly.ShowComponentLabels;
        CaseNameBox.Text = box.Name;
        WidthBox.Text = F(box.Width); DepthBox.Text = F(box.Depth); HeightBox.Text = F(box.Height);
        WallBox.Text = F(box.Wall); RadiusBox.Text = F(box.CornerRadius); VentBox.Text = F(box.VentArea);
        BoardElevationBox.Text = F(_state.Assembly.BoardElevation);
        BoardOffsetXBox.Text = F(box.BoardOffsetX); BoardOffsetYBox.Text = F(box.BoardOffsetY);
        ColorBox.Text = box.ColorHex;
        MaterialBox.SelectedIndex = box.Material switch
        {
            EnclosureMaterial.Abs => 0,
            EnclosureMaterial.Polycarbonate => 1,
            EnclosureMaterial.Steel => 3,
            _ => 2
        };
        ShowLidBox.IsChecked = box.ShowLid;
        ExplodedBox.IsChecked = box.ExplodedView;
        CutoutList.ItemsSource = null;
        CutoutList.ItemsSource = _state.Assembly.Cutouts;
        RefreshSummary();
    }

    private void RefreshSummary()
    {
        if (CaseTitleText is null) return;
        var fitted=_state.Pcb.Footprints.Count(f=>f.IsFitted&&!f.IsOrphaned);
        var models=_state.Assembly.SceneObjects.Where(o=>!string.IsNullOrEmpty(o.LinkedFootprintId)).ToList();
        var estimated=models.Count(o=>o.IsGeneratedComponent);
        CoverageText.Text=$"3D: {models.Count}/{fitted} компонентов · параметрических {estimated}";
        var box = _state.Assembly.Enclosure;
        var issues = _design.Validate(_state.Assembly, _state.Pcb).Concat(new ComponentModel3DService().Audit(_state.Pcb,_state.Assembly)).ToList();
        var replacement = _state.Assembly.SceneObjects.FirstOrDefault(x =>
            x.IsVisible && x.ReplacesParametricEnclosure);
        CaseTitleText.Text = replacement?.Name ?? box.Name;
        CaseText.Text =
            $"{box.Width:F1} × {box.Depth:F1} × {box.Height:F1} мм · стенка {box.Wall:F1} мм\n" +
            $"{MaterialName(box.Material)} · {_state.Assembly.Standoffs.Count} стойки · {_state.Assembly.Cutouts.Count} вырезов" +
            (replacement is null ? "" : "\nMesh-корпус активен; параметрический корпус скрыт.");
        AssemblyTree.ItemsSource = new[]
        {
            $"▣ Корпус · {(replacement is null ? box.Style : "Imported mesh")}",
            $"  ├ Параметрические панели · {(replacement is null ? "видимы" : "скрыты")}",
            $"  ├ Стойки · {_state.Assembly.Standoffs.Count}",
            $"  └ Вырезы · {_state.Assembly.Cutouts.Count}",
            $"▤ PCB · {_state.Pcb.Width:F1}×{_state.Pcb.Height:F1} мм · Z {_state.Assembly.BoardElevation:F1}",
            $"  ├ Footprints · {_state.Pcb.Footprints.Count(x => !x.IsOrphaned)}",
            $"  └ 3D-модели · {_state.Assembly.SceneObjects.Count(x => x.Role == SceneObjectRole.Component)}",
            $"◇ Сцена · {_state.Assembly.SceneObjects.Count} объектов · {_state.Assembly.SceneObjects.Sum(x => x.TriangleCount):N0} triangles"
        };
        CaseValidationText.Text = issues.Count == 0
            ? "✓ Проверки габаритов пройдены; точные пересечения требуют CAD-ядра"
            : string.Join("\n", issues.Select(x => "⚠ " + x));
        CaseValidationText.Foreground = Brush.Parse(issues.Count == 0 ? "#42D9B7" : "#F0B35A");
    }

    private async void ExportStep_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Экспорт STEP",
            SuggestedFileName = "RadioTwin-assembly.step",
            FileTypeChoices = [new FilePickerFileType("STEP faceted B-Rep") { Patterns = ["*.step", "*.stp"] }]
        });
        if (file is null) return;
        try
        {
            await _step.ExportAsync(file.Path.LocalPath, _state.Pcb, _state.Assembly);
            _state.Status = "STEP экспортирован вместе с объектами сцены.";
        }
        catch (Exception ex) { _state.Status = "Ошибка STEP: " + ex.Message; }
    }

    private async void ExportObj_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Экспорт OBJ",
            SuggestedFileName = "RadioTwin-assembly.obj",
            FileTypeChoices = [new FilePickerFileType("Wavefront OBJ") { Patterns = ["*.obj"] }]
        });
        if (file is null) return;
        try
        {
            await _engineering.ExportObjAsync(file.Path.LocalPath, _state.Pcb, _state.Assembly);
            _state.Status = "OBJ экспортирован вместе с объектами сцены.";
        }
        catch (Exception ex) { _state.Status = "Ошибка OBJ: " + ex.Message; }
    }

    private static double Clamp(string? text, double min, double max, double fallback) =>
        Math.Clamp(Parse(text, fallback), min, max);
    private static double Parse(string? text, double fallback = 0) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : fallback;
    private static string F(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
    private static string NormalizeColor(string? value, string fallback)
    {
        try
        {
            var color = Color.Parse(value ?? "");
            return $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        }
        catch { return fallback; }
    }
    private static string MaterialName(EnclosureMaterial material) => material switch
    {
        EnclosureMaterial.Abs => "ABS",
        EnclosureMaterial.Polycarbonate => "Поликарбонат",
        EnclosureMaterial.Steel => "Сталь",
        _ => "Алюминий"
    };
}
