using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.Avalonia.Views;

public sealed class TestBenchView : UserControl
{
    private readonly AppState _state;
    private readonly TestBenchService _service = new();
    private readonly TextBox _host = new();
    private readonly TextBox _port = new();
    private readonly TextBox _gateway = new();
    private readonly ComboBox _scenario = new();
    private readonly Slider _severity = new() { Minimum = 0, Maximum = 100, Value = 50, Width = 220 };
    private readonly TextBlock _severityText = new() { Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBox _idn = new();
    private readonly TextBox _signal = new();
    private readonly TextBox _snr = new();
    private readonly TextBox _ber = new();
    private readonly TextBox _temperature = new();
    private readonly TextBox _powerFactor = new();
    private readonly TextBox _timeout = new();
    private readonly TextBlock _connection = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _sampleCount = MetricValue();
    private readonly TextBlock _coverage = MetricValue();
    private readonly TextBlock _reliability = MetricValue();
    private readonly TextBlock _verdict = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brush.Parse("#A9B9CC"), LineHeight = 21 };
    private readonly ItemsControl _measurements = new();
    private readonly Button _tcpButton = new() { Content = "Снять по TCP/SCPI", Classes = { "accent" } };

    public TestBenchView(AppState state)
    {
        _state = state;
        DataContext = state;
        LoadEditors();
        _severity.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty) _severityText.Text = $"{_severity.Value:F0}%";
        };
        _tcpButton.IsEnabled = !OperatingSystem.IsBrowser();
        if (OperatingSystem.IsBrowser()) _tcpButton.Content = "Raw TCP недоступен в браузере";
        _tcpButton.Click += AcquireTcp_Click;
        Content = BuildLayout();
        RefreshReport();
    }

    public void RefreshFromProject()
    {
        LoadEditors();
        RefreshReport();
    }

    private Control BuildLayout()
    {
        var title = new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Испытательный стенд", FontSize = 27, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = "Реальные измерения → калибровка цифрового двойника → статистическая валидация", Classes = { "muted" }, Margin = new Thickness(0, 5, 0, 0) }
            }
        };
        var endpoint = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,100,3*") };
        endpoint.Children.Add(Labeled("IP / имя прибора", _host, 0));
        endpoint.Children.Add(Labeled("TCP порт", _port, 1, new Thickness(10, 0, 0, 0)));
        endpoint.Children.Add(Labeled("URL локального HTTP-шлюза", _gateway, 2, new Thickness(10, 0, 0, 0)));

        var scenarioGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*,Auto") };
        scenarioGrid.Children.Add(Labeled("Сценарий измерения", _scenario, 0));
        var severityPanel = new StackPanel { Margin = new Thickness(10, 0, 0, 0) };
        severityPanel.Children.Add(new TextBlock { Text = "Тяжесть воздействия", Classes = { "muted" }, FontSize = 10 });
        var severityRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        severityRow.Children.Add(_severity); severityRow.Children.Add(_severityText); severityPanel.Children.Add(severityRow);
        scenarioGrid.Children.Add(severityPanel); Grid.SetColumn(severityPanel, 1);
        var connectionStatus = new StackPanel { Margin = new Thickness(14, 0, 0, 0), Width = 270 };
        connectionStatus.Children.Add(new TextBlock { Text = "СОСТОЯНИЕ", Classes = { "muted" }, FontSize = 10 });
        connectionStatus.Children.Add(_connection); scenarioGrid.Children.Add(connectionStatus); Grid.SetColumn(connectionStatus, 2);

        var actions = new WrapPanel { ItemHeight = 36, ItemWidth = double.NaN };
        actions.Children.Add(_tcpButton);
        actions.Children.Add(ActionButton("Снять через HTTP-шлюз", AcquireGateway_Click, true));
        actions.Children.Add(ActionButton("Импорт CSV", ImportCsv_Click));
        actions.Children.Add(ActionButton("Экспорт протокола", ExportProtocol_Click));
        actions.Children.Add(ActionButton("Очистить измерения", Clear_Click));

        var protocolGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        protocolGrid.Children.Add(Labeled("*IDN?", _idn, 0));
        protocolGrid.Children.Add(Labeled("Signal, dBm", _signal, 1, new Thickness(10, 0, 0, 0)));
        protocolGrid.Children.Add(Labeled("SNR, dB", _snr, 2, new Thickness(10, 0, 0, 0)));
        var protocolGrid2 = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,120") };
        protocolGrid2.Children.Add(Labeled("BER", _ber, 0));
        protocolGrid2.Children.Add(Labeled("Температура, °C", _temperature, 1, new Thickness(10, 0, 0, 0)));
        protocolGrid2.Children.Add(Labeled("Коэффициент питания", _powerFactor, 2, new Thickness(10, 0, 0, 0)));
        protocolGrid2.Children.Add(Labeled("Таймаут, мс", _timeout, 3, new Thickness(10, 0, 0, 0)));

        var metrics = new UniformGrid { Columns = 3 };
        metrics.Children.Add(MetricCard("ИЗМЕРЕНИЙ", _sampleCount));
        metrics.Children.Add(MetricCard("ПОКРЫТИЕ МОДЕЛИ", _coverage));
        metrics.Children.Add(MetricCard("НАДЁЖНОСТЬ 97%", _reliability));

        var measurementCard = Card(new StackPanel
        {
            Children =
            {
                new TextBlock { Text = "Последние измерения", FontSize = 16, FontWeight = FontWeight.SemiBold },
                new ScrollViewer { MaxHeight = 260, Margin = new Thickness(0, 10, 0, 0), Content = _measurements }
            }
        });
        var root = new StackPanel { Margin = new Thickness(26), Spacing = 16 };
        root.Children.Add(title);
        root.Children.Add(Card(new StackPanel { Spacing = 12, Children = { new TextBlock { Text = "Подключение прибора", FontSize = 16, FontWeight = FontWeight.SemiBold }, endpoint, scenarioGrid, actions } }));
        root.Children.Add(Card(new StackPanel { Spacing = 10, Children = { new TextBlock { Text = "Профиль команд SCPI", FontSize = 16, FontWeight = FontWeight.SemiBold }, protocolGrid, protocolGrid2, new TextBlock { Text = "Desktop подключается к LAN-прибору напрямую. Web-версия работает через локальный tools/radiotwin-bench-gateway.py; это ограничение безопасности браузера, а не модели RadioTwin.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap } } }));
        root.Children.Add(metrics);
        root.Children.Add(Card(new StackPanel { Spacing = 8, Children = { new TextBlock { Text = "Результат валидации", FontSize = 16, FontWeight = FontWeight.SemiBold }, _verdict } }));
        root.Children.Add(measurementCard);
        return new ScrollViewer { Content = root };
    }

    private async void AcquireTcp_Click(object? sender, RoutedEventArgs e) => await AcquireAsync(false);
    private async void AcquireGateway_Click(object? sender, RoutedEventArgs e) => await AcquireAsync(true);

    private async Task AcquireAsync(bool gateway)
    {
        try
        {
            ApplyEditors();
            SetBusy(true, gateway ? "HTTP-шлюз: запрос к стенду…" : "TCP/SCPI: опрос прибора…");
            var scenario = _scenario.SelectedItem?.ToString() ?? "baseline";
            var measurement = gateway
                ? await _service.AcquireGatewayAsync(_state.TestBench.GatewayUrl, _state.TestBench.Host, _state.TestBench.Port, scenario, _severity.Value, _state.TestBench.Scpi)
                : await _service.AcquireScpiAsync(_state.TestBench.Host, _state.TestBench.Port, scenario, _severity.Value, _state.TestBench.Scpi);
            _state.TestBench.Measurements.Add(measurement);
            _state.TestBench.Transport = gateway ? "HTTP Gateway" : "TCP/SCPI";
            _state.TestBench.LastConnectionStatus = $"{measurement.Source} · {measurement.Timestamp.ToLocalTime():HH:mm:ss} · OK";
            _state.Status = "Получено реальное измерение: " + measurement.Source;
            RefreshReport();
        }
        catch (Exception ex)
        {
            _state.TestBench.LastConnectionStatus = "Ошибка: " + ex.Message;
            _state.Status = _state.TestBench.LastConnectionStatus;
            RefreshReport();
        }
        finally { SetBusy(false, _state.TestBench.LastConnectionStatus); }
    }

    private async void ImportCsv_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider ?? throw new PlatformNotSupportedException("Файловый диалог недоступен.");
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Импорт измерений стенда", AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("CSV измерения") { Patterns = ["*.csv", "*.txt"], MimeTypes = ["text/csv", "text/plain"] }]
            });
            if (files.Count == 0) return;
            await using var stream = await files[0].OpenReadAsync();
            var imported = await _service.ImportCsvAsync(stream, files[0].Name);
            foreach (var measurement in imported) _state.TestBench.Measurements.Add(measurement);
            _state.TestBench.Transport = "CSV";
            _state.TestBench.LastConnectionStatus = $"CSV: добавлено {imported.Count} измерений";
            _state.Status = _state.TestBench.LastConnectionStatus;
            RefreshReport();
        }
        catch (Exception ex) { _state.TestBench.LastConnectionStatus = "Ошибка CSV: " + ex.Message; RefreshReport(); }
    }

    private async void ExportProtocol_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            ApplyEditors();
            var storage = TopLevel.GetTopLevel(this)?.StorageProvider ?? throw new PlatformNotSupportedException("Файловый диалог недоступен.");
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Экспорт протокола стенда", SuggestedFileName = "radiotwin-bench-protocol.json",
                FileTypeChoices = [new FilePickerFileType("JSON protocol") { Patterns = ["*.json"], MimeTypes = ["application/json"] }]
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            await _service.ExportProtocolAsync(stream, _state.TestBench);
            _state.Status = "Протокол испытательного стенда экспортирован";
        }
        catch (Exception ex) { _state.Status = "Ошибка экспорта протокола: " + ex.Message; }
    }

    private void Clear_Click(object? sender, RoutedEventArgs e)
    {
        _state.TestBench.Measurements.Clear();
        _state.TestBench.LastConnectionStatus = "Измерения очищены";
        RefreshReport();
    }

    private void LoadEditors()
    {
        var bench = _state.TestBench;
        bench.Scpi ??= new ScpiBenchProfile();
        _host.Text = bench.Host; _port.Text = bench.Port.ToString(CultureInfo.InvariantCulture); _gateway.Text = bench.GatewayUrl;
        _scenario.ItemsSource = new[] { "baseline" }.Concat(_state.Scenarios.Select(x => x.Key)).Distinct().ToList(); _scenario.SelectedIndex = 0;
        _idn.Text = bench.Scpi.IdnCommand; _signal.Text = bench.Scpi.SignalCommand; _snr.Text = bench.Scpi.SnrCommand; _ber.Text = bench.Scpi.BerCommand;
        _temperature.Text = bench.Scpi.TemperatureCommand; _powerFactor.Text = bench.Scpi.PowerFactorCommand; _timeout.Text = bench.Scpi.TimeoutMilliseconds.ToString(CultureInfo.InvariantCulture);
        _severityText.Text = $"{_severity.Value:F0}%"; _connection.Text = bench.LastConnectionStatus;
    }

    private void ApplyEditors()
    {
        var bench = _state.TestBench;
        bench.Host = string.IsNullOrWhiteSpace(_host.Text) ? "127.0.0.1" : _host.Text.Trim();
        bench.Port = int.TryParse(_port.Text, out var port) ? Math.Clamp(port, 1, 65535) : 5025;
        bench.GatewayUrl = string.IsNullOrWhiteSpace(_gateway.Text) ? "http://127.0.0.1:5088/api/measure" : _gateway.Text.Trim();
        bench.Scpi.IdnCommand = _idn.Text?.Trim() ?? ""; bench.Scpi.SignalCommand = Required(_signal, "MEAS:SIGNAL_DBM?"); bench.Scpi.SnrCommand = Required(_snr, "MEAS:SNR_DB?");
        bench.Scpi.BerCommand = Required(_ber, "MEAS:BER?"); bench.Scpi.TemperatureCommand = Required(_temperature, "MEAS:TEMP_C?"); bench.Scpi.PowerFactorCommand = Required(_powerFactor, "MEAS:POWER_FACTOR?");
        bench.Scpi.TimeoutMilliseconds = int.TryParse(_timeout.Text, out var timeout) ? Math.Clamp(timeout, 250, 120000) : 5000;
    }

    private void RefreshReport()
    {
        _state.SynchronizeEngineeringModel();
        var report = _service.Validate(_state.Context(), _state.TestBench.Measurements.ToList());
        _connection.Text = _state.TestBench.LastConnectionStatus;
        _sampleCount.Text = report.TotalSamples.ToString(CultureInfo.InvariantCulture);
        _coverage.Text = report.TotalSamples == 0 ? "—" : $"{report.ModelCoverageLower97 * 100:F1}%";
        _reliability.Text = report.TotalSamples == 0 ? "—" : $"{report.ReliabilityLower97 * 100:F1}%";
        _verdict.Text = report.Verdict;
        _measurements.ItemsSource = _state.TestBench.Measurements.OrderByDescending(x => x.Timestamp).Take(100).Select(x =>
            $"{x.Timestamp.ToLocalTime():yyyy-MM-dd HH:mm:ss} · {x.Source} · {x.ScenarioKey} {x.Severity:F0}% · SNR {x.SnrDb:F1} dB · BER {x.Ber:0.00E+0} · {x.TemperatureC:F1} °C").ToList();
    }

    private void SetBusy(bool busy, string text) { _tcpButton.IsEnabled = !busy && !OperatingSystem.IsBrowser(); _connection.Text = text; }
    private static string Required(TextBox box, string fallback) => string.IsNullOrWhiteSpace(box.Text) ? fallback : box.Text.Trim();
    private static TextBlock MetricValue() => new() { FontSize = 22, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 6, 0, 0) };
    private static Border MetricCard(string name, TextBlock value) => new() { Classes = { "card" }, Margin = new Thickness(0, 0, 9, 0), Child = new StackPanel { Children = { new TextBlock { Text = name, Classes = { "muted" }, FontSize = 10 }, value } } };
    private static Border Card(Control child) => new() { Classes = { "card" }, Child = child };
    private static Button ActionButton(string text, EventHandler<RoutedEventArgs> handler, bool accent = false) { var button = new Button { Content = text, Margin = new Thickness(0, 0, 8, 8) }; if (accent) button.Classes.Add("accent"); button.Click += handler; return button; }
    private static StackPanel Labeled(string label, Control control, int column, Thickness? margin = null)
    {
        var panel = new StackPanel { Margin = margin ?? default };
        panel.Children.Add(new TextBlock { Text = label, Classes = { "muted" }, FontSize = 10 }); panel.Children.Add(control); Grid.SetColumn(panel, column); return panel;
    }
}
