using Avalonia.Controls;

namespace RadioTwin.Avalonia;

public sealed class MainWindow : Window
{
    private readonly MainView _mainView;
    public MainWindow() : this(new AppState()) { }
    public MainWindow(AppState state)
    {
        Title="RadioTwin Avalonia";Width=1500;Height=920;MinWidth=1240;MinHeight=760;
        _mainView=new MainView(state);Content=_mainView;
    }
    public void ShowWorkspace(string key)=>_mainView.ShowWorkspace(key);
}
