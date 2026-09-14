using System.Collections.ObjectModel;
using System.Windows;
using RadioTwin.Models;

namespace RadioTwin;

public partial class ComponentDesignerWindow : Window
{
    private readonly ObservableCollection<PartPin> _pins =
    [
        new() { Number="1", Name="IN", Side=PinSide.Left, ElectricalType=PinElectricalType.Input },
        new() { Number="2", Name="OUT", Side=PinSide.Right, ElectricalType=PinElectricalType.Output }
    ];
    public ElectronicPartDefinition? CreatedPart { get; private set; }
    public ComponentDesignerWindow()
    {
        InitializeComponent();
        KindBox.ItemsSource=new[]{"Generic","Resistor","Capacitor","Inductor","Diode","Led","Npn","Pnp","Nmos","OpAmp","Connector","RfPort"}; KindBox.SelectedIndex=0;
        ElectricalColumn.ItemsSource=Enum.GetValues<PinElectricalType>(); SideColumn.ItemsSource=Enum.GetValues<PinSide>(); PinsGrid.ItemsSource=_pins;
    }
    private void AddPin_Click(object sender,RoutedEventArgs e)=>_pins.Add(new PartPin{Number=(_pins.Count+1).ToString(),Name="PIN"+(_pins.Count+1),Side=_pins.Count%2==0?PinSide.Left:PinSide.Right});
    private void RemovePin_Click(object sender,RoutedEventArgs e){if(PinsGrid.SelectedItem is PartPin pin)_pins.Remove(pin);}
    private void Cancel_Click(object sender,RoutedEventArgs e)=>DialogResult=false;
    private void Save_Click(object sender,RoutedEventArgs e)
    {
        if(string.IsNullOrWhiteSpace(NameBox.Text)||string.IsNullOrWhiteSpace(PrefixBox.Text)||_pins.Count==0){MessageBox.Show(this,"Укажите название, обозначение и хотя бы один вывод.","Компонент",MessageBoxButton.OK,MessageBoxImage.Information);return;}
        CreatedPart=new ElectronicPartDefinition{Id="custom_"+Guid.NewGuid().ToString("N"),Name=NameBox.Text.Trim(),Category=CategoryBox.Text.Trim(),Prefix=PrefixBox.Text.Trim().ToUpperInvariant(),SymbolKind=KindBox.SelectedItem?.ToString()??"Generic",Symbol=PrefixBox.Text.Trim().ToUpperInvariant(),Color="#42D9B7",Description=$"{ManufacturerBox.Text} {MpnBox.Text}".Trim(),Manufacturer=ManufacturerBox.Text.Trim(),ManufacturerPartNumber=MpnBox.Text.Trim(),Footprint=FootprintBox.Text.Trim(),DefaultValue=ValueBox.Text.Trim(),SpiceModel=SpiceBox.Text.Trim(),Source="RadioTwin · пользовательский",Pins=_pins.Select(p=>new PartPin{Number=p.Number,Name=p.Name,ElectricalType=p.ElectricalType,Side=p.Side}).ToList()};
        DialogResult=true;
    }
}
