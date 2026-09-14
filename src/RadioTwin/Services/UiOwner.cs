using System.Windows;

namespace RadioTwin.Services;

/// <summary>
/// Resolves the real visible owner for dialogs. Workspace windows are embedded
/// into MainWindow and their Window shells are intentionally never shown.
/// Using such a shell as Owner makes WPF throw InvalidOperationException.
/// </summary>
public static class UiOwner
{
    public static Window Resolve(Window fallback)
    {
        if (Application.Current?.MainWindow is { IsVisible: true } main)
            return main;

        return Application.Current?.Windows
                   .OfType<Window>()
                   .FirstOrDefault(window => window.IsVisible && window != fallback)
               ?? fallback;
    }
}
