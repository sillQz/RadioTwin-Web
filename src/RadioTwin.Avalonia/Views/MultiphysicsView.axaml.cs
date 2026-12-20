using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.Avalonia.Views;

public partial class MultiphysicsView : UserControl
{
    private readonly AppState _state;
    private readonly MultiphysicsSolver _solver = new();
    private MultiphysicsResult? _result;

    public MultiphysicsView() : this(new AppState()) { }

    public MultiphysicsView(AppState state)
    {
        InitializeComponent();
        _state = state;
        DataContext = state;
        PresetBox.ItemsSource = Enum.GetValues<MultiphysicsPreset>();
        PresetBox.SelectedItem = MultiphysicsPreset.Laboratory;
        BoundaryKindBox.ItemsSource = Enum.GetValues<BoundaryConditionKind>();
        BoundaryKindBox.SelectedItem = BoundaryConditionKind.AmbientTemperature;
        FieldView.ProbeChanged += (_, text) => ProbeText.Text = text;
        RefreshFromProject();
    }

    public void RefreshFromProject()
    {
        MultiphysicsStudyService.EnsureBoundaryConditions(_state.Assembly.MultiphysicsStudy, _state.Assembly.Environment);
        LoadStudyEditor();
        RefreshBoundaries();
        _result = _state.Assembly.LastMultiphysicsResult;
        if (_result is not null) ShowResult(_result);
    }

    private async void Run_Click(object? sender, RoutedEventArgs e) => await RunAsync();
    private void OpenPcb_Click(object? sender, RoutedEventArgs e) => _state.RequestCrossProbe("pcb", "");
    private void Open3D_Click(object? sender, RoutedEventArgs e)
    {
        _state.Assembly.ShadingMode = ViewportShadingMode.Thermal;
        _state.Assembly.VisualMode = "Thermal";
        _state.RequestCrossProbe("3d", "");
    }

    private async Task RunAsync()
    {
        try
        {
            ApplyStudyEditor();
            _state.SynchronizeEngineeringModel();
            if (_state.Pcb.Footprints.Count == 0 && _state.Schematic.Components.Count > 0)
                new PcbEcoService().Synchronize(_state.Schematic, _state.Pcb);
            RunButton.IsEnabled = false;
            RunButton.Content = "Сопряжение физических полей…";
            InputStatusText.Text = "Выполняется итерационный расчёт общей сетки…";
            _state.Status = "Мультифизика: итерационное сопряжение доменов";
            var result = await Task.Run(() => _solver.Solve(_state.Pcb, _state.Schematic, _state.Assembly,
                _state.Nodes.ToList(), _state.Connections.ToList(), _state.Scenarios.ToList(), _state.TestBench));
            _result = result;
            ShowResult(result);
            InputStatusText.Text = $"Расчёт завершён: {result.Fields.Count} полей · {result.CouplingIterations} итераций · {result.Status}.";
            _state.Status = $"Мультифизика · {result.Status} · hotspot {result.HotspotTemperatureC:F1} °C · EMC {result.EmcMarginDb:+0.0;-0.0;0.0} dB";
        }
        catch (Exception ex)
        {
            InputStatusText.Text = "Ошибка постановки задачи: " + ex.Message;
            _state.Status = "Ошибка мультифизического расчёта: " + ex.Message;
        }
        finally
        {
            RunButton.IsEnabled = true;
            RunButton.Content = "▶ Запустить связанный расчёт";
        }
    }

    private async void ApplyPreset_Click(object? sender, RoutedEventArgs e)
    {
        if (PresetBox.SelectedItem is not MultiphysicsPreset preset) return;
        MultiphysicsStudyService.ApplyPreset(preset, _state.Assembly.MultiphysicsStudy, _state.Assembly);
        LoadStudyEditor();
        RefreshBoundaries();
        if (preset == MultiphysicsPreset.PowerFault)
            _state.Assembly.Environment.ShortFootprintId = _state.Pcb.Footprints.FirstOrDefault()?.Id ?? "";
        await RunAsync();
    }

    private void Field_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (FieldBox.SelectedItem is MultiphysicsField field)
            FieldView.SetField(field, _state.Pcb);
    }

    private void Transient_Click(object? sender, RoutedEventArgs e)
    {
        DurationBox.IsEnabled = TimeStepBox.IsEnabled = TransientBox.IsChecked == true;
    }

    private void AddBoundary_Click(object? sender, RoutedEventArgs e)
    {
        if (BoundaryKindBox.SelectedItem is not BoundaryConditionKind kind) return;
        var unit = string.IsNullOrWhiteSpace(BoundaryUnitBox.Text) ? DefaultUnit(kind) : BoundaryUnitBox.Text.Trim();
        var value = ReadDouble(BoundaryValueBox, 0);
        _state.Assembly.MultiphysicsStudy.BoundaryConditions.Add(new MultiphysicsBoundaryCondition
        {
            Kind = kind,
            Name = string.IsNullOrWhiteSpace(BoundaryNameBox.Text) ? DefaultName(kind) : BoundaryNameBox.Text.Trim(),
            Region = string.IsNullOrWhiteSpace(BoundaryRegionBox.Text) ? "Корпус" : BoundaryRegionBox.Text.Trim(),
            Value = value,
            Unit = unit
        });
        RefreshBoundaries();
        _state.Status = "Граничное условие добавлено в мультифизическое исследование";
    }

    private void ToggleBoundary_Click(object? sender, RoutedEventArgs e)
    {
        if (BoundaryList.SelectedItem is not MultiphysicsBoundaryCondition condition) return;
        condition.Enabled = !condition.Enabled;
        RefreshBoundaries(condition);
    }

    private void DeleteBoundary_Click(object? sender, RoutedEventArgs e)
    {
        if (BoundaryList.SelectedItem is not MultiphysicsBoundaryCondition condition) return;
        _state.Assembly.MultiphysicsStudy.BoundaryConditions.Remove(condition);
        RefreshBoundaries();
    }

    private void LoadStudyEditor()
    {
        var study = _state.Assembly.MultiphysicsStudy;
        StudyNameBox.Text = study.Name;
        ElectricalBox.IsChecked = study.EnabledDomains.HasFlag(PhysicsDomain.Electrical);
        ThermalBox.IsChecked = study.EnabledDomains.HasFlag(PhysicsDomain.Thermal);
        FluidBox.IsChecked = study.EnabledDomains.HasFlag(PhysicsDomain.Fluid);
        StructuralBox.IsChecked = study.EnabledDomains.HasFlag(PhysicsDomain.Structural);
        EmcBox.IsChecked = study.EnabledDomains.HasFlag(PhysicsDomain.RfEmc);
        MeshColumnsBox.Text = study.MeshColumns.ToString(CultureInfo.InvariantCulture);
        MeshRowsBox.Text = study.MeshRows.ToString(CultureInfo.InvariantCulture);
        IterationsBox.Text = study.MaxCouplingIterations.ToString(CultureInfo.InvariantCulture);
        ToleranceBox.Text = study.ConvergenceTolerance.ToString("G", CultureInfo.InvariantCulture);
        TransientBox.IsChecked = study.Transient;
        DurationBox.Text = study.DurationSeconds.ToString("G", CultureInfo.InvariantCulture);
        TimeStepBox.Text = study.TimeStepSeconds.ToString("G", CultureInfo.InvariantCulture);
        AirVelocityBox.Text = study.ForcedAirVelocity.ToString("G", CultureInfo.InvariantCulture);
        PressureBox.Text = study.ExternalPressurePa.ToString("G", CultureInfo.InvariantCulture);
        AccelerationBox.Text = study.AccelerationG.ToString("G", CultureInfo.InvariantCulture);
        VibrationBox.Text = study.VibrationFrequencyHz.ToString("G", CultureInfo.InvariantCulture);
        EmcFrequencyBox.Text = study.EmcFrequencyMhz.ToString("G", CultureInfo.InvariantCulture);
        EmcLimitBox.Text = study.ImmunityLimitDbuvm.ToString("G", CultureInfo.InvariantCulture);
        CalibrationBox.IsChecked = study.UseBenchCalibration;
        DurationBox.IsEnabled = TimeStepBox.IsEnabled = study.Transient;
    }

    private void ApplyStudyEditor()
    {
        var study = _state.Assembly.MultiphysicsStudy;
        study.Name = string.IsNullOrWhiteSpace(StudyNameBox.Text) ? "Связанный рабочий режим" : StudyNameBox.Text.Trim();
        study.EnabledDomains = (ElectricalBox.IsChecked == true ? PhysicsDomain.Electrical : 0)
            | (ThermalBox.IsChecked == true ? PhysicsDomain.Thermal : 0)
            | (FluidBox.IsChecked == true ? PhysicsDomain.Fluid : 0)
            | (StructuralBox.IsChecked == true ? PhysicsDomain.Structural : 0)
            | (EmcBox.IsChecked == true ? PhysicsDomain.RfEmc : 0);
        if (study.EnabledDomains == PhysicsDomain.None) study.EnabledDomains = PhysicsDomain.All;
        study.MeshColumns = Math.Clamp(ReadInt(MeshColumnsBox, study.MeshColumns), 12, 120);
        study.MeshRows = Math.Clamp(ReadInt(MeshRowsBox, study.MeshRows), 8, 80);
        study.MaxCouplingIterations = Math.Clamp(ReadInt(IterationsBox, study.MaxCouplingIterations), 2, 100);
        study.ConvergenceTolerance = Math.Clamp(ReadDouble(ToleranceBox, study.ConvergenceTolerance), .001, 2);
        study.Transient = TransientBox.IsChecked == true;
        study.DurationSeconds = Math.Clamp(ReadDouble(DurationBox, study.DurationSeconds), .1, 3600);
        study.TimeStepSeconds = Math.Clamp(ReadDouble(TimeStepBox, study.TimeStepSeconds), .01, 300);
        study.ForcedAirVelocity = Math.Clamp(ReadDouble(AirVelocityBox, study.ForcedAirVelocity), 0, 80);
        study.ExternalPressurePa = Math.Clamp(ReadDouble(PressureBox, study.ExternalPressurePa), 0, 2_000_000);
        study.AccelerationG = Math.Clamp(ReadDouble(AccelerationBox, study.AccelerationG), 0, 500);
        study.VibrationFrequencyHz = Math.Clamp(ReadDouble(VibrationBox, study.VibrationFrequencyHz), .1, 50_000);
        study.EmcFrequencyMhz = Math.Clamp(ReadDouble(EmcFrequencyBox, study.EmcFrequencyMhz), .001, 100_000);
        study.ImmunityLimitDbuvm = Math.Clamp(ReadDouble(EmcLimitBox, study.ImmunityLimitDbuvm), 0, 250);
        study.UseBenchCalibration = CalibrationBox.IsChecked == true;
    }

    private void ShowResult(MultiphysicsResult result)
    {
        FieldBox.ItemsSource = result.Fields;
        FieldBox.SelectedItem = result.Field(MultiphysicsFieldKind.Temperature) ?? result.Fields.FirstOrDefault();
        FieldView.SetField(FieldBox.SelectedItem as MultiphysicsField, _state.Pcb);
        ConvergenceView.SetHistory(result.CouplingHistory);
        ConvergenceText.Text = result.Converged
            ? $"сошлось · {result.CouplingIterations} ит. · R {result.FinalResidual:F3}"
            : $"не сошлось · R {result.FinalResidual:F3}";
        RunSummaryText.Text = $"{result.StudyName} · {result.Fields.Count} полей · {result.CalculatedAt:HH:mm:ss}";
        StatusText.Text = result.Status;
        StatusText.Foreground = Brush.Parse(result.Status == "НОРМА" ? "#42D9B7" : result.Status == "ОТКАЗ" ? "#FF6577" : "#F0B35A");
        StatusCard.Background = Brush.Parse(result.Status == "НОРМА" ? "#102D2B" : result.Status == "ОТКАЗ" ? "#351923" : "#342B18");
        ExplanationText.Text = result.Explanation +
            $" Точка росы {result.DewPointC:F1} °C; запас до конденсации {result.CondensationMarginC:F1} °C; проникновение {result.EstimatedIngressMlPerHour:F2} мл/ч.";
        VoltageText.Text = $"{result.SupplyVoltage:F2} В";
        PowerText.Text = $"{result.TotalPowerW:F2} Вт";
        TemperatureText.Text = $"{result.HotspotTemperatureC:F1} °C";
        VelocityText.Text = $"{result.MaximumAirVelocityMs:F2} м/с";
        DisplacementText.Text = $"{result.MaximumDisplacementMm:F3} мм";
        StressText.Text = $"{result.MaximumStressMpa:F1} МПа";
        ShieldingText.Text = $"{result.ShieldingEffectivenessDb:F1} dB";
        EmcMarginText.Text = $"{result.EmcMarginDb:+0.0;-0.0;0.0} dB";
        SnrText.Text = $"{result.CoupledSnrDb:F1} dB";
        BerText.Text = result.CoupledBer.ToString("0.00E+0");
        ConfidenceBar.Value = result.ConfidencePercent;
        ConfidenceText.Text = $"{result.ConfidencePercent:F1}% · {result.ConfidenceBasis}";
        ComponentList.ItemsSource = result.Components.Select(x =>
            $"{(x.LimitExceeded ? "⚠" : "●")} {x.Reference} · {x.PowerW:F2} Вт · {x.TemperatureC:F1} °C · {x.StressMpa:F1} МПа").ToList();
        TimelineList.ItemsSource = result.Timeline.Select(x =>
            $"t {x.TimeSeconds,6:F1} с  ·  {x.SupplyVoltage,6:F2} В  ·  {x.HotspotTemperatureC,6:F1} °C  ·  EMC {x.EmcMarginDb,+6:F1} dB  ·  SNR {x.SignalSnrDb,6:F1} dB").ToList();
    }

    private void RefreshBoundaries(MultiphysicsBoundaryCondition? selected = null)
    {
        BoundaryList.ItemsSource = null;
        BoundaryList.ItemsSource = _state.Assembly.MultiphysicsStudy.BoundaryConditions;
        BoundaryList.SelectedItem = selected;
    }

    private static int ReadInt(TextBox box, int fallback) => int.TryParse(box.Text, NumberStyles.Integer,
        CultureInfo.InvariantCulture, out var value) ? value : fallback;
    private static double ReadDouble(TextBox box, double fallback)
    {
        var text = (box.Text ?? "").Trim().Replace(',', '.');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : fallback;
    }
    private static string DefaultUnit(BoundaryConditionKind kind) => kind switch
    {
        BoundaryConditionKind.AmbientTemperature => "°C",
        BoundaryConditionKind.AirInlet => "м/с",
        BoundaryConditionKind.HeatFlux => "Вт/м²",
        BoundaryConditionKind.Acceleration => "g",
        BoundaryConditionKind.ExternalPressure => "Па",
        BoundaryConditionKind.EmPlaneWave => "dBµV/m",
        _ => ""
    };
    private static string DefaultName(BoundaryConditionKind kind) => kind switch
    {
        BoundaryConditionKind.AmbientTemperature => "Температура среды",
        BoundaryConditionKind.AirInlet => "Вход воздуха",
        BoundaryConditionKind.HeatFlux => "Тепловой поток",
        BoundaryConditionKind.FixedSupport => "Жёсткое закрепление",
        BoundaryConditionKind.Acceleration => "Ускорение",
        BoundaryConditionKind.ExternalPressure => "Внешнее давление",
        _ => "Падающее ЭМ-поле"
    };
}
