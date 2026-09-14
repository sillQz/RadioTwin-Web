using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;

namespace RadioTwin;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog("Unobserved task", args.Exception);
            args.SetObserved();
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            WriteCrashLog("Fatal runtime", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()));
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs args)
    {
        var logPath = WriteCrashLog("UI command", args.Exception);
        args.Handled = true;
        try
        {
            MessageBox.Show(MainWindow,
                $"Операция не выполнена: {args.Exception.Message}\n\nПрограмма продолжит работу. Диагностика сохранена:\n{logPath}",
                "RadioTwin — ошибка операции", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch
        {
            // The application may already be shutting down; the log is still preserved.
        }
    }

    private static string WriteCrashLog(string source, Exception exception)
    {
        try
        {
            var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RadioTwin", "logs");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, $"radiotwin-{DateTime.Now:yyyyMMdd}.log");
            var text = $"[{DateTimeOffset.Now:O}] {source}{Environment.NewLine}{exception}{Environment.NewLine}{new string('-', 72)}{Environment.NewLine}";
            File.AppendAllText(path, text, new UTF8Encoding(false));
            return path;
        }
        catch
        {
            return "журнал недоступен";
        }
    }
}
