using System.Windows;
using RadioTwin.Services;

namespace RadioTwin;

public partial class TemplateGalleryWindow : Window
{
    public string? SelectedTemplateId { get; private set; }
    public TemplateGalleryWindow(IReadOnlyList<SchematicTemplateInfo> templates)
    {
        InitializeComponent(); TemplateList.ItemsSource=templates; TemplateList.SelectedIndex=0;
        TemplateList.MouseDoubleClick += (_,_) => Create_Click(this,new RoutedEventArgs());
    }
    private void Create_Click(object sender,RoutedEventArgs e){if(TemplateList.SelectedItem is not SchematicTemplateInfo item)return;SelectedTemplateId=item.Id;DialogResult=true;}
    private void Cancel_Click(object sender,RoutedEventArgs e)=>DialogResult=false;
}
