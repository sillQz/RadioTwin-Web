using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;

namespace RadioTwin.Avalonia;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow(new AppState());
            var workspace = desktop.Args?.FirstOrDefault(arg => arg.StartsWith("--workspace=", StringComparison.OrdinalIgnoreCase))?.Split('=',2)[1];
            if (!string.IsNullOrWhiteSpace(workspace)) window.ShowWorkspace(workspace);
            desktop.MainWindow = window;
        }
        else if(ApplicationLifetime is ISingleViewApplicationLifetime singleView)
            singleView.MainView=new MainView(new AppState());
        base.OnFrameworkInitializationCompleted();
    }
}
