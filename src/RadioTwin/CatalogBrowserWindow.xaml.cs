using System.Windows;
using System.Windows.Controls;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin;

public partial class CatalogBrowserWindow : Window
{
    private readonly ExternalCatalogService _service = new();
    public ElectronicPartDefinition? SelectedPart { get; private set; }
    private bool IsDigiKey => ProviderBox.SelectedIndex == 1;

    public CatalogBrowserWindow(){InitializeComponent();}

    private void Provider_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(KeyLabel is null)return;KeyLabel.Text=IsDigiKey?"DigiKey Client ID":"Mouser API key";TokenPanel.Visibility=IsDigiKey?Visibility.Visible:Visibility.Collapsed;
    }
    private async void Search_Click(object sender,RoutedEventArgs e)
    {
        if(string.IsNullOrWhiteSpace(QueryBox.Text)){StatusText.Text="Введите поисковый запрос";return;}SearchButton.IsEnabled=false;StatusText.Text="Выполняется запрос…";
        try{var results=IsDigiKey?await _service.SearchDigiKeyAsync(QueryBox.Text,KeyBox.Password,TokenBox.Password):await _service.SearchMouserAsync(QueryBox.Text,KeyBox.Password);ResultsGrid.ItemsSource=results;StatusText.Text=$"Найдено: {results.Count}";}
        catch(Exception ex){MessageBox.Show(this,ex.Message,"Ошибка каталога",MessageBoxButton.OK,MessageBoxImage.Error);StatusText.Text="Запрос не выполнен";}finally{SearchButton.IsEnabled=true;}
    }
    private void Result_Changed(object sender,SelectionChangedEventArgs e)=>AddButton.IsEnabled=ResultsGrid.SelectedItem is CatalogSearchResult;
    private void Add_Click(object sender,RoutedEventArgs e)
    {
        if(ResultsGrid.SelectedItem is not CatalogSearchResult result)return;var inferred=Infer(result);
        SelectedPart=new ElectronicPartDefinition{Id="catalog_"+Guid.NewGuid().ToString("N"),Name=string.IsNullOrWhiteSpace(result.PartNumber)?result.Description:result.PartNumber,Category=string.IsNullOrWhiteSpace(result.Category)?"Каталог поставщика":result.Category,Prefix=inferred.Prefix,SymbolKind=inferred.Kind,Symbol=inferred.Symbol,Color=inferred.Color,Description=result.Description,Manufacturer=result.Manufacturer,ManufacturerPartNumber=result.PartNumber,DefaultValue=result.PartNumber,Footprint="Требуется назначить",SpiceModel=inferred.Spice,DatasheetUrl=result.DatasheetUrl,Source=result.Provider,Pins=inferred.Pins};DialogResult=true;
    }
    private static (string Prefix,string Kind,string Symbol,string Color,string Spice,List<PartPin> Pins) Infer(CatalogSearchResult r)
    {
        var text=(r.Description+" "+r.Category).ToLowerInvariant();
        List<PartPin> Two()=>[new(){Number="1",Name="1",Side=PinSide.Left},new(){Number="2",Name="2",Side=PinSide.Right}];
        if(text.Contains("resistor"))return("R","Resistor","R","#F0B35A","R",Two());
        if(text.Contains("capacitor"))return("C","Capacitor","C","#5FB9D4","C",Two());
        if(text.Contains("inductor"))return("L","Inductor","L","#9B7BFF","L",Two());
        if(text.Contains("diode"))return("D","Diode","▶|","#EF7B63","D",Two());
        if(text.Contains("transistor")||text.Contains("mosfet"))return("Q",text.Contains("mosfet")?"Nmos":"Npn",text.Contains("mosfet")?"NMOS":"NPN","#E077D1",text.Contains("mosfet")?"M":"Q",[new(){Number="1",Name="G/B",Side=PinSide.Left,ElectricalType=PinElectricalType.Input},new(){Number="2",Name="S/E",Side=PinSide.Bottom},new(){Number="3",Name="D/C",Side=PinSide.Top}]);
        return("U","Generic","▭","#768CFF","X",Two());
    }
    private void Cancel_Click(object sender,RoutedEventArgs e)=>DialogResult=false;
}
