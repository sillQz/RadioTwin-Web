using System.Globalization;
using System.Text;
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

public partial class SchematicView : UserControl
{
    private const double CardWidth = 142, CardHeight = 78;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly AppState _state;
    private readonly SchematicTemplateService _templates = new();
    private readonly SpiceNetlistService _netlists = new();
    private readonly NgSpiceService _ngspice = new();
    private readonly CircuitOperatingPointService _dc = new();
    private readonly PcbEcoService _eco = new();
    private readonly SchematicProfessionalErcService _erc = new();
    private readonly SchematicHierarchyService _hierarchy = new();
    private readonly BomService _bom = new();
    private readonly SchematicAnnotationService _annotation = new();
    private readonly PcbConstraintService _constraints = new();
    private readonly PcbEcoTransactionService _ecoTransactions = new();
    private readonly DesignCrossProbeService _crossProbe = new();
    private readonly Stack<string> _undo = [];
    private readonly Stack<string> _redo = [];
    private SchematicComponent? _selected;
    private PinTarget? _wireStart;
    private Border? _dragCard;
    private Point _dragStart;
    private double _originX, _originY;
    private string? _dragBefore;
    private bool _dragMoved;
    private bool _refreshingNavigation;
    private PcbEcoResult? _pendingEco;
    private PcbEcoTransaction? _lastEcoTransaction;

    private System.Collections.ObjectModel.ObservableCollection<SchematicComponent> ActiveComponents =>
        _hierarchy.Components(_state.Schematic);
    private System.Collections.ObjectModel.ObservableCollection<SchematicWire> ActiveWires =>
        _hierarchy.Wires(_state.Schematic);
    private System.Collections.ObjectModel.ObservableCollection<SchematicPort> ActivePorts =>
        _hierarchy.Ports(_state.Schematic);
    private System.Collections.ObjectModel.ObservableCollection<SchematicNetLabel> ActiveNetLabels =>
        _hierarchy.NetLabels(_state.Schematic);
    private System.Collections.ObjectModel.ObservableCollection<SchematicBus> ActiveBuses =>
        _hierarchy.Buses(_state.Schematic);
    private System.Collections.ObjectModel.ObservableCollection<SchematicBusEntry> ActiveBusEntries =>
        _hierarchy.BusEntries(_state.Schematic);
    private System.Collections.ObjectModel.ObservableCollection<SchematicPinDirective> ActivePinDirectives =>
        _hierarchy.PinDirectives(_state.Schematic);

    public SchematicView() : this(new AppState()) { }

    public SchematicView(AppState state)
    {
        InitializeComponent();
        _state = state;
        DataContext = state;
        _hierarchy.EnsureDefaults(state.Schematic);
        TemplateList.ItemsSource = _templates.Templates;
        TemplateList.SelectedIndex = 0;
        ComponentList.ItemsSource = SchematicLibrary.BuiltIn;
        ComponentList.SelectedIndex = 0;
        PortDirectionBox.SelectedIndex = 2;
        LabelScopeBox.SelectedIndex = 0;
        ConstraintClassBox.ItemsSource = new[] { "Default", "Power", "RF", "Differential" };
        ConstraintClassBox.SelectedIndex = 0;
        if (!_hierarchy.AllComponents(state.Schematic).Any()) _templates.Apply("divider", state.Schematic);
        KeyDown += OnKeyDown;
        RefreshNavigation();
        Render();
        UpdateHistoryButtons();
    }

    private void ApplyTemplate_Click(object? sender, RoutedEventArgs e)
    {
        if (TemplateList.SelectedItem is not SchematicTemplateInfo template) return;
        SaveUndo();
        var temporary = new SchematicDocument();
        _templates.Apply(template.Id, temporary);
        ActiveComponents.Clear();
        ActiveWires.Clear();
        ActivePorts.Clear();
        ActiveNetLabels.Clear();
        ActiveBuses.Clear();
        ActiveBusEntries.Clear();
        ActivePinDirectives.Clear();
        foreach (var component in temporary.Components) ActiveComponents.Add(component);
        foreach (var wire in temporary.Wires) ActiveWires.Add(wire);
        Select(null);
        _state.SynchronizeEngineeringModel();
        _state.Status = $"Создана схема «{template.Name}» на активном листе";
        Render();
        RefreshNavigation();
    }

    private void AddComponent_Click(object? sender, RoutedEventArgs e)
    {
        if (ComponentList.SelectedItem is not ElectronicPartDefinition part) return;
        SaveUndo();
        var index = ActiveComponents.Count;
        var component = new SchematicComponent
        {
            Part = part,
            Reference = NextReference(part.Prefix),
            Value = part.DefaultValue,
            X = 180 + index % 5 * 165,
            Y = 90 + index / 5 * 115
        };
        ActiveComponents.Add(component);
        Select(component);
        _state.SynchronizeEngineeringModel();
        Render();
        RefreshBom();
        _state.Status = $"Добавлен компонент {component.Reference}";
    }

    private string NextReference(string prefix)
    {
        var used = _hierarchy.AllComponents(_state.Schematic).Select(x => x.Component.Reference)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 1;; i++)
        {
            var value = prefix + i;
            if (!used.Contains(value)) return value;
        }
    }

    private void CardPressed(Border card, SchematicComponent component, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(card).Properties.IsLeftButtonPressed) return;
        Focus();
        Select(component);
        _dragCard = card;
        _dragStart = e.GetPosition(SheetCanvas);
        _originX = component.X;
        _originY = component.Y;
        _dragBefore = Snapshot();
        _dragMoved = false;
        e.Pointer.Capture(card);
        e.Handled = true;
    }

    private void CardMoved(SchematicComponent component, PointerEventArgs e)
    {
        if (_dragCard is null || e.Pointer.Captured != _dragCard) return;
        var point = e.GetPosition(SheetCanvas);
        var bounds = CardBounds(component);
        component.X = Math.Clamp(Math.Round((_originX + point.X - _dragStart.X) / 10) * 10, 0,
            SheetCanvas.Width - bounds.Width);
        component.Y = Math.Clamp(Math.Round((_originY + point.Y - _dragStart.Y) / 10) * 10, 0,
            SheetCanvas.Height - bounds.Height);
        Canvas.SetLeft(_dragCard, component.X);
        Canvas.SetTop(_dragCard, component.Y);
        _dragMoved |= Math.Abs(component.X - _originX) > .1 || Math.Abs(component.Y - _originY) > .1;
        UpdateInspector();
        e.Handled = true;
    }

    private void CardReleased(PointerReleasedEventArgs e)
    {
        if (_dragCard is null) return;
        e.Pointer.Capture(null);
        if (_dragMoved && _dragBefore is not null) PushUndo(_dragBefore);
        _dragCard = null;
        _dragBefore = null;
        if (_dragMoved) _state.SynchronizeEngineeringModel();
        Render();
        e.Handled = true;
    }

    private void PinPressed(PinTarget target, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint((Control)e.Source!).Properties.IsLeftButtonPressed) return;
        e.Handled = true;
        Focus();
        if (_wireStart is null)
        {
            _wireStart = target;
            _state.Status = $"Провод: {target.Component.Reference}.{target.Pin.Number} → выберите второй вывод";
            Render();
            return;
        }
        if (_wireStart.Component.Id == target.Component.Id && _wireStart.Pin.Number == target.Pin.Number)
        {
            _wireStart = null;
            Render();
            return;
        }
        var duplicate = ActiveWires.Any(w =>
            w.FromComponentId == _wireStart.Component.Id && w.FromPinNumber == _wireStart.Pin.Number &&
            w.ToComponentId == target.Component.Id && w.ToPinNumber == target.Pin.Number ||
            w.ToComponentId == _wireStart.Component.Id && w.ToPinNumber == _wireStart.Pin.Number &&
            w.FromComponentId == target.Component.Id && w.FromPinNumber == target.Pin.Number);
        if (!duplicate)
        {
            SaveUndo();
            ActiveWires.Add(new SchematicWire
            {
                FromComponentId = _wireStart.Component.Id,
                FromPinNumber = _wireStart.Pin.Number,
                ToComponentId = target.Component.Id,
                ToPinNumber = target.Pin.Number
            });
        }
        _wireStart = null;
        if (!duplicate) _state.SynchronizeEngineeringModel();
        Render();
        _state.Status = duplicate ? "Такое соединение уже существует" : "Провод добавлен";
    }

    private void ApplyProperties_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var reference = ReferenceBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(reference)) return;
        SaveUndo();
        _selected.Reference = reference;
        _selected.Value = ValueBox.Text?.Trim() ?? "";
        _state.SynchronizeEngineeringModel();
        Render();
        RefreshBom();
        _state.Status = "Свойства компонента обновлены";
    }

    private void Rotate_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        SaveUndo();
        var oldBounds = CardBounds(_selected);
        var centerX = _selected.X + oldBounds.Width / 2;
        var centerY = _selected.Y + oldBounds.Height / 2;
        _selected.Rotation = (_selected.Rotation + 90) % 360;
        var newBounds = CardBounds(_selected);
        _selected.X = Math.Clamp(Math.Round((centerX - newBounds.Width / 2) / 10) * 10, 0,
            SheetCanvas.Width - newBounds.Width);
        _selected.Y = Math.Clamp(Math.Round((centerY - newBounds.Height / 2) / 10) * 10, 0,
            SheetCanvas.Height - newBounds.Height);
        _state.SynchronizeEngineeringModel();
        Render();
        _state.Status = $"{_selected.Reference}: поворот {_selected.Rotation:F0}° · выводы и провода перестроены";
    }

    private void Delete_Click(object? sender, RoutedEventArgs e) => DeleteSelected();

    private void DeleteSelected()
    {
        if (_selected is null) return;
        SaveUndo();
        var id = _selected.Id;
        foreach (var wire in ActiveWires.Where(w => w.FromComponentId == id || w.ToComponentId == id).ToList())
            ActiveWires.Remove(wire);
        foreach (var port in ActivePorts.Where(x => x.ComponentId == id).ToList()) ActivePorts.Remove(port);
        foreach (var label in ActiveNetLabels.Where(x => x.ComponentId == id).ToList()) ActiveNetLabels.Remove(label);
        foreach (var entry in ActiveBusEntries.Where(x => x.ComponentId == id).ToList()) ActiveBusEntries.Remove(entry);
        foreach (var directive in ActivePinDirectives.Where(x => x.ComponentId == id).ToList())
            ActivePinDirectives.Remove(directive);
        ActiveComponents.Remove(_selected);
        Select(null);
        _state.SynchronizeEngineeringModel();
        Render();
        RefreshNavigation();
        _state.Status = "Компонент удалён; ECO пометит прежний footprint архивным";
    }

    private void Erc_Click(object? sender, RoutedEventArgs e) => RunErc();

    private void RunErc()
    {
        var issues = _erc.Check(_state.Schematic);
        IssueList.ItemsSource = issues;
        var errors = issues.Count(i => i.Severity == "ERROR");
        var warnings = issues.Count(i => i.Severity == "WARN");
        var sheets = _hierarchy.GetSheets(_state.Schematic);
        var sheet = sheets.FirstOrDefault(x => x.Id == _state.Schematic.ActiveSheetId);
        var nets = _hierarchy.AnnotateNets(_state.Schematic).Values.Distinct(StringComparer.OrdinalIgnoreCase).Count();
        SheetSummary.Text =
            $"{sheet?.Path ?? _state.Schematic.Name} · {ActiveComponents.Count} компонентов · {ActiveWires.Count} соединений · {nets} цепей · ERC {errors}/{warnings}";
    }

    private void AddSheet_Click(object? sender, RoutedEventArgs e)
    {
        SaveUndo();
        var sheet = _hierarchy.AddSheet(_state.Schematic, NewSheetNameBox.Text ?? "");
        NewSheetNameBox.Text = "";
        Select(null);
        RefreshNavigation();
        Render();
        _state.Status = $"Создан и открыт иерархический лист «{sheet.Name}»";
    }

    private void DeleteSheet_Click(object? sender, RoutedEventArgs e)
    {
        if (_state.Schematic.ActiveSheetId == _state.Schematic.Id)
        {
            _state.Status = "Корневой лист удалить нельзя";
            return;
        }
        SaveUndo();
        _hierarchy.RemoveSheet(_state.Schematic, _state.Schematic.ActiveSheetId);
        Select(null);
        RefreshNavigation();
        Render();
        _state.Status = "Иерархический лист удалён";
    }

    private void Annotate_Click(object? sender, RoutedEventArgs e)
    {
        SaveUndo();
        var result = _annotation.Annotate(_state.Schematic);
        Render();
        RefreshNavigation();
        _state.Status = "Автоаннотация: " + result;
    }

    private void SheetList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingNavigation || SheetList.SelectedItem is not SchematicSheetInfo sheet) return;
        _state.Schematic.ActiveSheetId = sheet.Id;
        _wireStart = null;
        Select(null);
        RefreshNavigation();
        Render();
        _state.Status = $"Открыт лист: {sheet.Path}";
    }

    private void AddPort_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            _state.Status = "Сначала выберите компонент, к выводу которого относится порт";
            return;
        }
        var pin = PortPinBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(pin)) pin = _selected.Part.Pins.FirstOrDefault()?.Number;
        if (string.IsNullOrWhiteSpace(pin) || _selected.Part.Pins.All(x => x.Number != pin))
        {
            _state.Status = "Указанный вывод отсутствует у выбранного компонента";
            return;
        }
        var name = PortNameBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        SaveUndo();
        ActivePorts.Add(new SchematicPort
        {
            Name = name,
            GlobalNetName = name,
            ComponentId = _selected.Id,
            PinNumber = pin,
            Direction = PortDirectionBox.SelectedIndex switch
            {
                0 => HierarchicalPortDirection.Input,
                1 => HierarchicalPortDirection.Output,
                3 => HierarchicalPortDirection.Power,
                _ => HierarchicalPortDirection.Bidirectional
            }
        });
        RefreshNavigation();
        Render();
        _state.Status = $"Порт {name} связан с {_selected.Reference}.{pin} на всех листах";
    }

    private void DeletePort_Click(object? sender, RoutedEventArgs e)
    {
        if (PortList.SelectedItem is not SchematicPort port) return;
        SaveUndo();
        ActivePorts.Remove(port);
        RefreshNavigation();
        Render();
    }

    private PartPin? SelectedNetworkPin()
    {
        if (_selected is null)
        {
            _state.Status = "Выберите компонент и его вывод.";
            return null;
        }
        return NetworkPinBox.SelectedItem as PartPin ?? _selected.Part.Pins.FirstOrDefault();
    }

    private void AddNetLabel_Click(object? sender, RoutedEventArgs e)
    {
        var pin = SelectedNetworkPin();
        var name = LabelNameBox.Text?.Trim();
        if (_selected is null || pin is null || string.IsNullOrWhiteSpace(name)) return;
        SaveUndo();
        ActiveNetLabels.Add(new SchematicNetLabel
        {
            Name = name,
            Scope = LabelScopeBox.SelectedIndex switch
            {
                1 => NetLabelScope.Hierarchical,
                2 => NetLabelScope.Global,
                _ => NetLabelScope.Local
            },
            ComponentId = _selected.Id,
            PinNumber = pin.Number
        });
        LabelNameBox.Text = "";
        RefreshNetworks();
        Render();
        _state.Status = $"Метка {name} добавлена к {_selected.Reference}.{pin.Number}.";
    }

    private void DeleteNetLabel_Click(object? sender, RoutedEventArgs e)
    {
        if (LabelList.SelectedItem is not SchematicNetLabel label) return;
        SaveUndo();
        ActiveNetLabels.Remove(label);
        RefreshNetworks();
        Render();
    }

    private void AddNoConnect_Click(object? sender, RoutedEventArgs e) =>
        AddPinDirective(SchematicPinDirectiveKind.NoConnect);
    private void AddPowerFlag_Click(object? sender, RoutedEventArgs e) =>
        AddPinDirective(SchematicPinDirectiveKind.PowerFlag);
    private void AddTestPoint_Click(object? sender, RoutedEventArgs e) =>
        AddPinDirective(SchematicPinDirectiveKind.TestPoint);

    private void AddPinDirective(SchematicPinDirectiveKind kind)
    {
        var pin = SelectedNetworkPin();
        if (_selected is null || pin is null) return;
        if (ActivePinDirectives.Any(x => x.ComponentId == _selected.Id && x.PinNumber == pin.Number &&
                                         x.Kind == kind)) return;
        SaveUndo();
        ActivePinDirectives.Add(new SchematicPinDirective
            { ComponentId = _selected.Id, PinNumber = pin.Number, Kind = kind });
        RefreshNetworks();
        Render();
        _state.Status = $"{kind}: {_selected.Reference}.{pin.Number}.";
    }

    private void DeletePinDirective_Click(object? sender, RoutedEventArgs e)
    {
        if (PinDirectiveList.SelectedItem is not SchematicPinDirective directive) return;
        SaveUndo();
        ActivePinDirectives.Remove(directive);
        RefreshNetworks();
        Render();
    }

    private void AddBus_Click(object? sender, RoutedEventArgs e)
    {
        var name = BusNameBox.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        var start = int.TryParse(BusStartBox.Text, out var parsedStart) ? parsedStart : 0;
        var end = int.TryParse(BusEndBox.Text, out var parsedEnd) ? parsedEnd : 7;
        if (Math.Abs(end - start) > 1023)
        {
            _state.Status = "Шина ограничена 1024 линиями.";
            return;
        }
        SaveUndo();
        var y = Math.Clamp(500 + ActiveBuses.Count * 28, 100, SheetCanvas.Height - 25);
        var bus = new SchematicBus { Name = name, StartIndex = start, EndIndex = end, Y1 = y, Y2 = y };
        ActiveBuses.Add(bus);
        RefreshNetworks(bus);
        Render();
        _state.Status = $"Создана шина {bus.DisplayName}.";
    }

    private void BusList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingNavigation) return;
        RefreshBusMembers();
    }

    private void AddBusEntry_Click(object? sender, RoutedEventArgs e)
    {
        var pin = SelectedNetworkPin();
        if (_selected is null || pin is null || BusList.SelectedItem is not SchematicBus bus ||
            BusMemberBox.SelectedItem is not string member) return;
        SaveUndo();
        foreach (var existing in ActiveBusEntries.Where(x =>
                     x.ComponentId == _selected.Id && x.PinNumber == pin.Number).ToList())
            ActiveBusEntries.Remove(existing);
        ActiveBusEntries.Add(new SchematicBusEntry
        {
            BusId = bus.Id,
            MemberName = member,
            ComponentId = _selected.Id,
            PinNumber = pin.Number
        });
        RefreshNetworks(bus);
        Render();
        _state.Status = $"{_selected.Reference}.{pin.Number} подключён к {member}.";
    }

    private void DeleteBusEntry_Click(object? sender, RoutedEventArgs e)
    {
        if (BusEntryList.SelectedItem is not SchematicBusEntry entry) return;
        SaveUndo();
        ActiveBusEntries.Remove(entry);
        RefreshNetworks();
        Render();
    }

    private void DeleteBus_Click(object? sender, RoutedEventArgs e)
    {
        if (BusList.SelectedItem is not SchematicBus bus) return;
        SaveUndo();
        foreach (var entry in ActiveBusEntries.Where(x => x.BusId == bus.Id).ToList())
            ActiveBusEntries.Remove(entry);
        ActiveBuses.Remove(bus);
        RefreshNetworks();
        Render();
    }

    private void VariantBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingNavigation || VariantBox.SelectedItem is not AssemblyVariant variant) return;
        _state.Schematic.ActiveVariantId = variant.Id;
        RefreshBom();
    }

    private void AddVariant_Click(object? sender, RoutedEventArgs e)
    {
        SaveUndo();
        _bom.AddVariant(_state.Schematic, NewVariantNameBox.Text ?? "");
        NewVariantNameBox.Text = "";
        RefreshNavigation();
        _state.Status = "Создан новый независимый вариант сборки";
    }

    private void ApplyVariantOverride_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            _state.Status = "Выберите компонент для настройки варианта";
            return;
        }
        SaveUndo();
        var value = _hierarchy.OverrideFor(_state.Schematic, _selected.Id, create: true);
        value.IsFitted = FittedBox.IsChecked == true;
        value.AlternateValue = VariantValueBox.Text?.Trim() ?? "";
        value.AlternatePartNumber = VariantPartNumberBox.Text?.Trim() ?? "";
        value.AlternateFootprint = VariantFootprintBox.Text?.Trim() ?? "";
        RefreshBom();
        _state.Status = value.IsFitted
            ? $"{_selected.Reference}: параметры варианта применены"
            : $"{_selected.Reference}: DNP — не устанавливать";
    }

    private void ShowPartsList_Click(object? sender, RoutedEventArgs e)
    {
        RefreshBom();
        InspectorTabs.SelectedItem = PartsListTab;
    }

    private async void ExportBom_Click(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        if (top is null) return;
        try
        {
            var file = await top.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Экспорт перечня элементов варианта сборки",
                SuggestedFileName = "RadioTwin-Parts.csv",
                FileTypeChoices = [new FilePickerFileType("CSV") { Patterns = ["*.csv"], MimeTypes = ["text/csv"] }]
            });
            if (file is null) return;
            await using var output = await file.OpenWriteAsync();
            if (output.CanSeek) output.SetLength(0);
            await using var writer = new StreamWriter(output, new UTF8Encoding(true));
            await writer.WriteAsync(_bom.ExportCsv(_state.Schematic));
            await writer.FlushAsync();
            _state.Status = "Перечень элементов сохранён: " + file.Name;
        }
        catch (Exception ex) { _state.Status = "Ошибка экспорта перечня: " + ex.Message; }
    }

    private void RefreshNavigation()
    {
        _refreshingNavigation = true;
        var sheets = _hierarchy.GetSheets(_state.Schematic);
        SheetList.ItemsSource = sheets;
        SheetList.SelectedItem = sheets.FirstOrDefault(x => x.Id == _state.Schematic.ActiveSheetId);
        PortList.ItemsSource = ActivePorts;
        VariantBox.ItemsSource = _state.Schematic.Variants;
        VariantBox.SelectedItem = _state.Schematic.Variants
            .FirstOrDefault(x => x.Id == _state.Schematic.ActiveVariantId);
        _refreshingNavigation = false;
        RefreshBom();
        RefreshConstraints();
        RefreshNetworks();
    }

    private void RefreshNetworks(SchematicBus? preferredBus = null)
    {
        if (BusList is null) return;
        var previousBusId = preferredBus?.Id ?? (BusList.SelectedItem as SchematicBus)?.Id;
        _refreshingNavigation = true;
        LabelList.ItemsSource = ActiveNetLabels;
        PinDirectiveList.ItemsSource = ActivePinDirectives;
        BusList.ItemsSource = ActiveBuses;
        BusList.SelectedItem = ActiveBuses.FirstOrDefault(x => x.Id == previousBusId) ?? ActiveBuses.FirstOrDefault();
        BusEntryList.ItemsSource = ActiveBusEntries;
        _refreshingNavigation = false;
        RefreshBusMembers();
    }

    private void RefreshBusMembers()
    {
        var selected = BusMemberBox.SelectedItem?.ToString();
        var members = BusList.SelectedItem is SchematicBus bus
            ? SchematicHierarchyService.ExpandBusMembers(bus)
            : [];
        BusMemberBox.ItemsSource = members;
        BusMemberBox.SelectedItem = members.FirstOrDefault(x =>
            string.Equals(x, selected, StringComparison.OrdinalIgnoreCase)) ?? members.FirstOrDefault();
    }

    private void RefreshBom()
    {
        if (BomList is null) return;
        var result = _bom.Generate(_state.Schematic);
        BomList.ItemsSource = result.Rows;
        BomSummary.Text =
            $"{result.VariantName}: {result.FittedComponents} устанавливается · {result.DnpComponents} DNP · {result.Rows.Count} позиций";
        if (_selected is null)
        {
            FittedBox.IsChecked = true;
            VariantValueBox.Text = VariantPartNumberBox.Text = VariantFootprintBox.Text = "";
            return;
        }
        var value = _hierarchy.OverrideFor(_state.Schematic, _selected.Id);
        FittedBox.IsChecked = value.IsFitted;
        VariantValueBox.Text = value.AlternateValue;
        VariantPartNumberBox.Text = value.AlternatePartNumber;
        VariantFootprintBox.Text = value.AlternateFootprint;
    }

    private void Undo_Click(object? sender, RoutedEventArgs e) => Undo();
    private void Redo_Click(object? sender, RoutedEventArgs e) => Redo();
    private string Snapshot() => JsonSerializer.Serialize(_state.Schematic, JsonOptions);
    private void SaveUndo() => PushUndo(Snapshot());
    private void PushUndo(string snapshot) { _undo.Push(snapshot); _redo.Clear(); UpdateHistoryButtons(); }
    private void Undo() { if (_undo.Count == 0) return; _redo.Push(Snapshot()); Restore(_undo.Pop()); }
    private void Redo() { if (_redo.Count == 0) return; _undo.Push(Snapshot()); Restore(_redo.Pop()); }

    private void Restore(string snapshot)
    {
        _state.Schematic = JsonSerializer.Deserialize<SchematicDocument>(snapshot, JsonOptions) ??
                           new SchematicDocument();
        _hierarchy.EnsureDefaults(_state.Schematic);
        _wireStart = null;
        Select(null);
        RefreshNavigation();
        Render();
        UpdateHistoryButtons();
        _state.Status = "История схемы восстановлена";
    }

    private void UpdateHistoryButtons()
    {
        UndoButton.IsEnabled = _undo.Count > 0;
        RedoButton.IsEnabled = _redo.Count > 0;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Z) { Undo(); e.Handled = true; }
        else if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Y) { Redo(); e.Handled = true; }
        else if (e.Key == Key.Delete) { DeleteSelected(); e.Handled = true; }
        else if (e.Key == Key.Escape && _wireStart is not null)
        {
            _wireStart = null;
            Render();
            e.Handled = true;
        }
    }

    private void GeneratePcb_Click(object? sender, RoutedEventArgs e)
    {
        _pendingEco = _eco.Preview(_state.Schematic, _state.Pcb);
        RefreshEco();
        InspectorTabs.SelectedItem = EcoTab;
        _state.Status = _pendingEco.HasBlockingConflicts
            ? $"ECO: обнаружены блокирующие конфликты — {_pendingEco.Conflicts.Count}"
            : "ECO подготовлен: проверьте список и нажмите «Применить»";
    }

    private void ApplyEco_Click(object? sender, RoutedEventArgs e)
    {
        var preview = _eco.Preview(_state.Schematic, _state.Pcb);
        if (preview.HasBlockingConflicts)
        {
            _pendingEco = preview;
            RefreshEco();
            _state.Status = "ECO не применён: устраните блокирующие конфликты";
            return;
        }
        var transaction = _ecoTransactions.Apply(_state.Schematic, _state.Pcb);
        if (transaction.Result.HasBlockingConflicts)
        {
            _pendingEco = transaction.Result;
            RefreshEco();
            _state.Status = "ECO не применён: проект изменился после предпросмотра";
            return;
        }
        _lastEcoTransaction = transaction;
        _pendingEco = transaction.Result;
        RefreshEco();
        _state.Status = "ECO применён транзакционно: " + transaction.Result;
    }

    private void DiscardEco_Click(object? sender, RoutedEventArgs e)
    {
        _pendingEco = null;
        RefreshEco();
        _state.Status = "Предпросмотр ECO сброшен; PCB не изменена";
    }

    private void RefreshEco()
    {
        if (EcoList is null) return;
        if (_pendingEco is null)
        {
            EcoSummary.Text = "Нажмите «ECO → PCB», чтобы рассчитать изменения без изменения платы.";
            EcoList.ItemsSource = Array.Empty<object>();
            ApplyEcoButton.IsEnabled = false;
            LastTransactionText.Text = _lastEcoTransaction?.ToString() ?? "Применённых ECO в этой сессии нет.";
            RollbackEcoButton.IsEnabled = _lastEcoTransaction is { IsRolledBack: false };
            return;
        }
        EcoSummary.Text = _pendingEco.HasBlockingConflicts
            ? $"БЛОКИРОВКА · конфликтов {_pendingEco.Conflicts.Count} · PCB не изменена"
            : _pendingEco.ToString();
        EcoList.ItemsSource = _pendingEco.Conflicts.Cast<object>().Concat(_pendingEco.Changes).ToList();
        ApplyEcoButton.IsEnabled = !_pendingEco.HasBlockingConflicts;
        LastTransactionText.Text = _lastEcoTransaction?.ToString() ?? "Предпросмотр ещё не применён.";
        RollbackEcoButton.IsEnabled = _lastEcoTransaction is { IsRolledBack: false };
    }

    private void RollbackEco_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastEcoTransaction is null) return;
        if (!_ecoTransactions.TryRollback(_lastEcoTransaction, _state.Pcb, out var restored, out var reason))
        {
            _state.Status = "Откат ECO заблокирован: " + reason;
            LastTransactionText.Text = reason;
            return;
        }
        _state.Pcb = restored;
        _pendingEco = null;
        RefreshEco();
        _state.Status = "ECO отменён: " + reason;
    }

    private void CrossProbeToPcb_Click(object? sender, RoutedEventArgs e)
    {
        if (_selected is null) return;
        var net = _hierarchy.AnnotateNets(_state.Schematic)
            .FirstOrDefault(x => x.Key.StartsWith(_selected.Id + ":", StringComparison.Ordinal)).Value ?? "";
        _state.RequestCrossProbe("pcb", _selected.Id, net);
    }

    public void CrossProbeFromPcb(string schematicComponentId, string netName = "")
    {
        var match = _crossProbe.FindOnSchematic(_state.Schematic, schematicComponentId, netName);
        if (match is null)
        {
            _state.Status = "Связанный компонент схемы не найден";
            return;
        }
        _state.Schematic.ActiveSheetId = match.SheetId;
        RefreshNavigation();
        Render();
        Select(match.Component);
        _state.Status = $"Кросс-пробинг PCB → схема: {match.Component.Reference}" +
                        (string.IsNullOrWhiteSpace(match.NetName) ? "" : $" · {match.NetName}");
    }

    private void ConstraintNet_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshingNavigation) return;
        LoadConstraint();
    }

    private void ApplyConstraint_Click(object? sender, RoutedEventArgs e)
    {
        var net = ConstraintNetBox.SelectedItem?.ToString()?.Trim();
        if (string.IsNullOrWhiteSpace(net)) return;
        SaveUndo();
        var item = _state.Schematic.NetConstraints.FirstOrDefault(x =>
            string.Equals(x.NetName, net, StringComparison.OrdinalIgnoreCase));
        if (item is null)
        {
            item = new SchematicNetConstraint { NetName = net };
            _state.Schematic.NetConstraints.Add(item);
        }
        item.NetClassName = ConstraintClassBox.SelectedItem?.ToString() ?? "Default";
        item.IsCritical = CriticalNetBox.IsChecked == true;
        item.MaxLengthMm = ParseConstraint(MaxLengthBox.Text);
        item.TargetImpedanceOhm = ParseConstraint(ImpedanceBox.Text);
        item.DifferentialMateNet = MateNetBox.Text?.Trim() ?? "";
        item.LengthToleranceMm = Math.Max(.01, ParseConstraint(LengthToleranceBox.Text, .5));
        _constraints.Propagate(_state.Schematic, _state.Pcb);
        RefreshConstraints();
        _state.Status = $"Ограничения цепи {net} переданы в PCB";
    }

    private void DeleteConstraint_Click(object? sender, RoutedEventArgs e)
    {
        if (ConstraintList.SelectedItem is not SchematicNetConstraint item) return;
        SaveUndo();
        _state.Schematic.NetConstraints.Remove(item);
        _constraints.Propagate(_state.Schematic, _state.Pcb);
        RefreshConstraints();
    }

    private void ConstraintList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ConstraintList.SelectedItem is not SchematicNetConstraint item) return;
        ConstraintNetBox.SelectedItem = ConstraintNetBox.ItemsSource?.Cast<string>()
            .FirstOrDefault(x => string.Equals(x, item.NetName, StringComparison.OrdinalIgnoreCase));
        LoadConstraint(item);
    }

    private void RefreshConstraints()
    {
        if (ConstraintNetBox is null) return;
        _refreshingNavigation = true;
        var selected = ConstraintNetBox.SelectedItem?.ToString();
        var nets = _hierarchy.AnnotateNets(_state.Schematic).Values
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
        ConstraintNetBox.ItemsSource = nets;
        ConstraintNetBox.SelectedItem = nets.FirstOrDefault(x =>
            string.Equals(x, selected, StringComparison.OrdinalIgnoreCase)) ?? nets.FirstOrDefault();
        ConstraintList.ItemsSource = _state.Schematic.NetConstraints;
        _refreshingNavigation = false;
        LoadConstraint();
    }

    private void LoadConstraint(SchematicNetConstraint? item = null)
    {
        var net = ConstraintNetBox.SelectedItem?.ToString() ?? "";
        item ??= _state.Schematic.NetConstraints.FirstOrDefault(x =>
            string.Equals(x.NetName, net, StringComparison.OrdinalIgnoreCase));
        ConstraintClassBox.SelectedItem = item?.NetClassName ?? "Default";
        CriticalNetBox.IsChecked = item?.IsCritical ?? false;
        MaxLengthBox.Text = item is { MaxLengthMm: > 0 }
            ? item.MaxLengthMm.ToString("0.###", CultureInfo.InvariantCulture)
            : "";
        ImpedanceBox.Text = item is { TargetImpedanceOhm: > 0 }
            ? item.TargetImpedanceOhm.ToString("0.###", CultureInfo.InvariantCulture)
            : "";
        MateNetBox.Text = item?.DifferentialMateNet ?? "";
        LengthToleranceBox.Text = (item?.LengthToleranceMm ?? .5).ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static double ParseConstraint(string? text, double fallback = 0) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? Math.Max(0, value)
            : fallback;

    private async void RunSpice_Click(object? sender, RoutedEventArgs e)
    {
        var document = ActiveDocument();
        if (document.Components.Count == 0) { SpiceStatus.Text = "Схема пуста"; return; }
        var analysis = AnalysisBox.SelectedIndex switch
        {
            1 => SpiceAnalysisOptions.Transient(),
            2 => SpiceAnalysisOptions.Ac(),
            _ => SpiceAnalysisOptions.OperatingPoint()
        };
        var netlist = _netlists.Generate(document, _state.ProjectName, analysis);
        NetlistBox.Text = netlist;
        try
        {
            RunButton.IsEnabled = false;
            SpiceStatus.Text = "ngspice выполняет расчёт…";
            var result = await _ngspice.RunAsync(netlist);
            if (result.Success)
            {
                Plot.SetSeries(result.Series);
                var values = string.Join(" · ", result.Series.Where(s => s.Values.Count > 0).Take(4)
                    .Select(s => $"{s.Name}={s.Final:G4}"));
                SpiceStatus.Text =
                    $"Успешно · {result.Duration.TotalMilliseconds:F0} мс · {result.Series.Count} каналов\n{values}";
                _state.Status = "Расчёт ngspice завершён";
            }
            else SpiceStatus.Text = "Ошибка ngspice:\n" + result.Log;
        }
        catch (Exception ex) { SpiceStatus.Text = "Ошибка запуска: " + ex.Message; }
        finally { RunButton.IsEnabled = true; }
    }

    private void ShowDc_Click(object? sender, RoutedEventArgs e)
    {
        InspectorTabs.SelectedItem = DcTab;
        ShowDcValues.IsChecked = true;
        Render();
    }

    private void DcOverlay_Click(object? sender, RoutedEventArgs e) => Render();

    private DcOperatingPoint UpdateDcResults()
    {
        var result = _dc.Solve(_state.Schematic);
        DcStatus.Text = result.Error ?? $"{result.Voltages.Count} узлов · {result.Branches.Count} элементов. U и I направлены от первого вывода ко второму. P < 0: элемент отдаёт энергию.";
        var lines = result.Warnings.Select(warning => "⚠ " + warning).ToList();
        if (result.Success)
        {
            lines.Add("НАПРЯЖЕНИЯ УЗЛОВ ОТНОСИТЕЛЬНО GND");
            lines.AddRange(result.Voltages.OrderBy(x => x.Key).Select(x => $"{x.Key}  ·  {x.Value:G5} В"));
            lines.Add("ПАРАМЕТРЫ ЭЛЕМЕНТОВ");
            lines.AddRange(result.Branches.OrderBy(x => x.Reference).Select(x =>
                $"{x.Reference}  ·  {x.Voltage:G5} В  ·  {x.Current * 1000:G5} мА  ·  {x.Power * 1000:G5} мВт"));
        }
        DcResults.ItemsSource = lines;
        return result;
    }

    public void Render()
    {
        SheetCanvas.Children.Clear();
        var operatingPoint = UpdateDcResults();
        var dcOverlay = ShowDcValues.IsChecked == true && operatingPoint.Success;
        var dcNets = dcOverlay ? _hierarchy.AnnotateNets(_state.Schematic) : null;
        var branches = dcOverlay ? operatingPoint.Branches.ToDictionary(x => x.ComponentId) : null;
        var components = ActiveComponents;
        var wires = ActiveWires;
        var byId = components.ToDictionary(c => c.Id);
        foreach (var bus in ActiveBuses)
        {
            SheetCanvas.Children.Add(new Line
            {
                StartPoint = new Point(bus.X1, bus.Y1),
                EndPoint = new Point(bus.X2, bus.Y2),
                Stroke = Brush.Parse("#5FB9D4"),
                StrokeThickness = 6
            });
            var title = new TextBlock
            {
                Text = bus.DisplayName,
                Foreground = Brush.Parse("#8FDDF1"),
                Background = Brush.Parse("#0B1722"),
                FontWeight = FontWeight.Bold,
                FontSize = 11,
                Padding = new Thickness(5, 2)
            };
            Canvas.SetLeft(title, bus.X1 + 8);
            Canvas.SetTop(title, bus.Y1 - 27);
            SheetCanvas.Children.Add(title);
        }
        foreach (var entry in ActiveBusEntries)
        {
            var bus = ActiveBuses.FirstOrDefault(x => x.Id == entry.BusId);
            if (bus is null || !byId.TryGetValue(entry.ComponentId, out var component)) continue;
            var pin = component.Part.Pins.FirstOrDefault(x => x.Number == entry.PinNumber);
            if (pin is null) continue;
            var point = PinPosition(component, pin);
            var members = SchematicHierarchyService.ExpandBusMembers(bus);
            var memberIndex = Math.Max(0, members.ToList().FindIndex(x =>
                string.Equals(x, entry.MemberName, StringComparison.OrdinalIgnoreCase)));
            var fraction = (memberIndex + 1d) / (members.Count + 1d);
            var busPoint = new Point(bus.X1 + (bus.X2 - bus.X1) * fraction,
                bus.Y1 + (bus.Y2 - bus.Y1) * fraction);
            SheetCanvas.Children.Add(new Line
            {
                StartPoint = point,
                EndPoint = busPoint,
                Stroke = Brush.Parse("#8FDDF1"),
                StrokeThickness = 2
            });
            var memberText = new TextBlock
                { Text = entry.MemberName, Foreground = Brush.Parse("#8FDDF1"), FontSize = 9 };
            Canvas.SetLeft(memberText, busPoint.X + 4);
            Canvas.SetTop(memberText, busPoint.Y + 5);
            SheetCanvas.Children.Add(memberText);
        }
        foreach (var wire in wires)
        {
            if (!byId.TryGetValue(wire.FromComponentId, out var from) ||
                !byId.TryGetValue(wire.ToComponentId, out var to)) continue;
            var fromPin = from.Part.Pins.FirstOrDefault(p => p.Number == wire.FromPinNumber);
            var toPin = to.Part.Pins.FirstOrDefault(p => p.Number == wire.ToPinNumber);
            if (fromPin is null || toPin is null) continue;
            SheetCanvas.Children.Add(new Line
            {
                StartPoint = PinPosition(from, fromPin),
                EndPoint = PinPosition(to, toPin),
                Stroke = Brush.Parse("#42D9B7"),
                StrokeThickness = 2
            });
        }
        foreach (var component in components)
        {
            var selected = component.Id == _selected?.Id;
            var bounds = CardBounds(component);
            var card = new Border
            {
                Width = bounds.Width,
                Height = bounds.Height,
                CornerRadius = new CornerRadius(9),
                Background = Brush.Parse(selected ? "#193149" : "#132334"),
                BorderBrush = Brush.Parse(selected ? "#FFFFFF" : component.Part.Color),
                BorderThickness = new Thickness(selected ? 2.5 : 1.5),
                Padding = new Thickness(11),
                Child = CardContent(component)
            };
            card.PointerPressed += (_, e) => CardPressed(card, component, e);
            card.PointerMoved += (_, e) => CardMoved(component, e);
            card.PointerReleased += (_, e) => CardReleased(e);
            Canvas.SetLeft(card, component.X);
            Canvas.SetTop(card, component.Y);
            SheetCanvas.Children.Add(card);
            if (branches?.TryGetValue(component.Id, out var branch) == true)
            {
                var reading = new TextBlock
                {
                    Text = $"{branch.Voltage:G4} В · {branch.Current * 1000:G4} мА",
                    FontSize = 10, Foreground = Brush.Parse("#FFD083"), IsHitTestVisible = false
                };
                Canvas.SetLeft(reading, component.X + 4);
                Canvas.SetTop(reading, component.Y + bounds.Height + 4);
                SheetCanvas.Children.Add(reading);
                ToolTip.SetTip(card, $"{branch.Power * 1000:G5} мВт");
            }
            foreach (var pin in component.Part.Pins)
            {
                var point = PinPosition(component, pin);
                var active = _wireStart is not null && _wireStart.Component.Id == component.Id &&
                             _wireStart.Pin.Number == pin.Number;
                var handle = new Ellipse
                {
                    Width = 12,
                    Height = 12,
                    Fill = Brush.Parse(active ? "#FFFFFF" : "#42D9B7"),
                    Stroke = Brush.Parse("#071019"),
                    StrokeThickness = 2,
                    Cursor = new Cursor(StandardCursorType.Cross)
                };
                handle.PointerPressed += (_, e) => PinPressed(new PinTarget(component, pin), e);
                if (dcNets?.TryGetValue($"{component.Id}:{pin.Number}", out var net) == true &&
                    operatingPoint.Voltages.TryGetValue(net, out var voltage))
                    ToolTip.SetTip(handle, $"{pin.Number} · {net} · {voltage:G5} В");
                Canvas.SetLeft(handle, point.X - 6);
                Canvas.SetTop(handle, point.Y - 6);
                SheetCanvas.Children.Add(handle);
            }
        }
        foreach (var label in ActiveNetLabels)
        {
            if (!byId.TryGetValue(label.ComponentId, out var component)) continue;
            var pin = component.Part.Pins.FirstOrDefault(x => x.Number == label.PinNumber);
            if (pin is null) continue;
            var point = PinPosition(component, pin);
            var color = label.Scope switch
            {
                NetLabelScope.Global => "#F0B35A",
                NetLabelScope.Hierarchical => "#B69CFF",
                _ => "#42D9B7"
            };
            var badge = new Border
            {
                Background = Brush.Parse("#0B1722"),
                BorderBrush = Brush.Parse(color),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 2),
                Child = new TextBlock
                {
                    Text = label.Scope == NetLabelScope.Global ? $"◉ {label.Name}" :
                        label.Scope == NetLabelScope.Hierarchical ? $"↕ {label.Name}" : label.Name,
                    Foreground = Brush.Parse(color),
                    FontSize = 9,
                    FontWeight = FontWeight.SemiBold
                }
            };
            Canvas.SetLeft(badge, Math.Clamp(point.X + 10, 0, SheetCanvas.Width - 130));
            Canvas.SetTop(badge, Math.Clamp(point.Y - 12, 0, SheetCanvas.Height - 26));
            SheetCanvas.Children.Add(badge);
        }
        foreach (var directive in ActivePinDirectives)
        {
            if (!byId.TryGetValue(directive.ComponentId, out var component)) continue;
            var pin = component.Part.Pins.FirstOrDefault(x => x.Number == directive.PinNumber);
            if (pin is null) continue;
            var point = PinPosition(component, pin);
            var marker = new TextBlock
            {
                Text = directive.Kind switch
                {
                    SchematicPinDirectiveKind.NoConnect => "✕",
                    SchematicPinDirectiveKind.PowerFlag => "⚑",
                    _ => "TP"
                },
                Foreground = Brush.Parse(directive.Kind == SchematicPinDirectiveKind.NoConnect
                    ? "#FF6874" : directive.Kind == SchematicPinDirectiveKind.PowerFlag ? "#F0B35A" : "#5FB9D4"),
                FontWeight = FontWeight.Bold,
                FontSize = directive.Kind == SchematicPinDirectiveKind.TestPoint ? 8 : 16
            };
            Canvas.SetLeft(marker, point.X - 18);
            Canvas.SetTop(marker, point.Y - 20);
            SheetCanvas.Children.Add(marker);
        }
        NetlistBox.Text = _netlists.Generate(ActiveDocument(), _state.ProjectName);
        RunErc();
        UpdateInspector();
    }

    private SchematicDocument ActiveDocument() => new()
    {
        Id = _state.Schematic.ActiveSheetId,
        Name = _hierarchy.GetSheets(_state.Schematic)
            .FirstOrDefault(x => x.Id == _state.Schematic.ActiveSheetId)?.Path ?? _state.Schematic.Name,
        Components = ActiveComponents,
        Wires = ActiveWires,
        Ports = ActivePorts,
        NetLabels = ActiveNetLabels,
        Buses = ActiveBuses,
        BusEntries = ActiveBusEntries,
        PinDirectives = ActivePinDirectives,
        ImportedParts = _state.Schematic.ImportedParts,
        ManufacturerModels = _state.Schematic.ManufacturerModels
    };

    private static Grid CardContent(SchematicComponent component)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("36,*") };
        grid.Children.Add(new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(7),
            Background = Brush.Parse(component.Part.Color),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = component.Part.Symbol,
                Foreground = Brush.Parse("#071019"),
                FontWeight = FontWeight.Bold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        });
        var panel = new StackPanel { Spacing = 3, Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(panel, 1);
        panel.Children.Add(new TextBlock { Text = component.Reference, FontWeight = FontWeight.Bold, FontSize = 12 });
        panel.Children.Add(new TextBlock
            { Text = component.Value, Foreground = Brush.Parse("#9EB0C5"), FontSize = 10, TextWrapping = TextWrapping.Wrap });
        if (component.Rotation != 0)
            panel.Children.Add(new TextBlock
                { Text = $"↻ {component.Rotation:F0}°", Foreground = Brush.Parse("#5FB9D4"), FontSize = 8 });
        grid.Children.Add(panel);
        return grid;
    }

    private static Point PinPosition(SchematicComponent component, PartPin pin)
    {
        var point = SchematicGeometryService.PinPosition(component, pin, CardWidth, CardHeight);
        return new Point(point.X, point.Y);
    }

    private static SchematicGeometryBounds CardBounds(SchematicComponent component) =>
        SchematicGeometryService.Bounds(CardWidth, CardHeight, component.Rotation);

    private void Select(SchematicComponent? component)
    {
        if (_selected is not null) _selected.IsSelected = false;
        _selected = component;
        if (component is not null) component.IsSelected = true;
        UpdateInspector();
        RefreshBom();
    }

    private void UpdateInspector()
    {
        if (SelectedComponentText is null) return;
        SelectedComponentText.Text = _selected is null
            ? "Компонент не выбран"
            : $"{_selected.Reference} · {_selected.Part.Name}";
        ReferenceBox.Text = _selected?.Reference ?? "";
        ValueBox.Text = _selected?.Value ?? "";
        PositionText.Text = _selected is null
            ? "Выберите компонент на листе"
            : $"X {_selected.X:F0} · Y {_selected.Y:F0} · поворот {_selected.Rotation:F0}°";
        ReferenceBox.IsEnabled = ValueBox.IsEnabled = _selected is not null;
        if (_selected is not null && string.IsNullOrWhiteSpace(PortPinBox.Text))
            PortPinBox.Text = _selected.Part.Pins.FirstOrDefault()?.Number ?? "";
        var selectedPinNumber = (NetworkPinBox.SelectedItem as PartPin)?.Number;
        NetworkPinBox.ItemsSource = _selected?.Part.Pins ?? [];
        NetworkPinBox.SelectedItem = _selected?.Part.Pins.FirstOrDefault(x => x.Number == selectedPinNumber) ??
                                     _selected?.Part.Pins.FirstOrDefault();
        NetworkPinBox.IsEnabled = _selected is not null;
    }

    private sealed record PinTarget(SchematicComponent Component, PartPin Pin);
}
