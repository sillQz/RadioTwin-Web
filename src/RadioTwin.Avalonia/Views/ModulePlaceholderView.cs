using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace RadioTwin.Avalonia.Views;

public sealed class ModulePlaceholderView : UserControl
{
    public ModulePlaceholderView(string key, AppState state)
    {
        var names = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        {
            ["schematic"]="Схемотехника и ngspice",["pcb"]="Редактор печатной платы",["rf"]="RF / СВЧ",
            ["3d"]="3D-сборка",["analysis"]="Инженерный анализ",["solvers"]="Центр решателей",["testbench"]="Испытательный стенд"
        };
        Content = new Grid
        {
            Children =
            {
                new StackPanel
                {
                    HorizontalAlignment=HorizontalAlignment.Center, VerticalAlignment=VerticalAlignment.Center, Spacing=10,
                    Children =
                    {
                        new TextBlock { Text="◇",FontSize=48,Foreground=Brush.Parse("#42D9B7"),HorizontalAlignment=HorizontalAlignment.Center },
                        new TextBlock { Text=names.GetValueOrDefault(key,key),FontSize=25,FontWeight=FontWeight.SemiBold,HorizontalAlignment=HorizontalAlignment.Center },
                        new TextBlock { Text="Модуль подключён к общему RadioTwin.Core и переносится в Avalonia-оболочку.",Foreground=Brush.Parse("#8FA3BA"),HorizontalAlignment=HorizontalAlignment.Center }
                    }
                }
            }
        };
        DataContext = state;
    }
}
