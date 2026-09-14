using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Browser;
using Avalonia.Fonts.Inter;
using RadioTwin.Avalonia;

[assembly:SupportedOSPlatform("browser")]

internal static class Program
{
    public static Task Main(string[] args)=>AppBuilder.Configure<App>()
        .WithInterFont()
        .StartBrowserAppAsync("out",new BrowserPlatformOptions
        {
            PreferFileDialogPolyfill=false
        });
}
