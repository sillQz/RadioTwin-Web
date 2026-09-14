namespace RadioTwin.Models;

public static class SchematicLibrary
{
    private static PartPin Pin(string number, string name, PinSide side, PinElectricalType type = PinElectricalType.Passive) =>
        new() { Number = number, Name = name, Side = side, ElectricalType = type };

    public static IReadOnlyList<ElectronicPartDefinition> BuiltIn { get; } =
    [
        Part("resistor", "Резистор", "Пассивные", "R", "Resistor", "R", "#F0B35A", "10k", "R", "R_0603_1608Metric", [Pin("1","1",PinSide.Left), Pin("2","2",PinSide.Right)]),
        Part("capacitor", "Конденсатор", "Пассивные", "C", "Capacitor", "C", "#5FB9D4", "100n", "C", "C_0603_1608Metric", [Pin("1","1",PinSide.Left), Pin("2","2",PinSide.Right)]),
        Part("capacitor_polar", "Полярный конденсатор", "Пассивные", "C", "CapacitorPolar", "C+", "#5FB9D4", "10u", "C", "C_0805_2012Metric", [Pin("1","+",PinSide.Left), Pin("2","−",PinSide.Right)]),
        Part("inductor", "Катушка индуктивности", "Пассивные", "L", "Inductor", "L", "#9B7BFF", "10u", "L", "L_0603_1608Metric", [Pin("1","1",PinSide.Left), Pin("2","2",PinSide.Right)]),
        Part("diode", "Диод", "Полупроводники", "D", "Diode", "▶|", "#EF7B63", "1N4148", "D", "D_SOD-123", [Pin("1","A",PinSide.Left), Pin("2","K",PinSide.Right)]),
        Part("led", "Светодиод", "Полупроводники", "D", "Led", "LED", "#FF6577", "LED", "D", "LED_0603_1608Metric", [Pin("1","A",PinSide.Left), Pin("2","K",PinSide.Right)]),
        Part("npn", "Транзистор NPN", "Полупроводники", "Q", "Npn", "NPN", "#E077D1", "BC847", "Q", "SOT-23", [Pin("1","B",PinSide.Left,PinElectricalType.Input), Pin("2","E",PinSide.Bottom), Pin("3","C",PinSide.Top)]),
        Part("pnp", "Транзистор PNP", "Полупроводники", "Q", "Pnp", "PNP", "#E077D1", "BC857", "Q", "SOT-23", [Pin("1","B",PinSide.Left,PinElectricalType.Input), Pin("2","E",PinSide.Top), Pin("3","C",PinSide.Bottom)]),
        Part("nmos", "MOSFET N-канальный", "Полупроводники", "Q", "Nmos", "NMOS", "#E077D1", "2N7002", "M", "SOT-23", [Pin("1","G",PinSide.Left,PinElectricalType.Input), Pin("2","S",PinSide.Bottom), Pin("3","D",PinSide.Top)]),
        Part("opamp", "Операционный усилитель", "Аналоговые ИС", "U", "OpAmp", "ОУ", "#768CFF", "LM358", "X", "SOIC-8", [Pin("1","OUT",PinSide.Right,PinElectricalType.Output), Pin("2","−",PinSide.Left,PinElectricalType.Input), Pin("3","+",PinSide.Left,PinElectricalType.Input), Pin("4","V−",PinSide.Bottom,PinElectricalType.PowerInput), Pin("8","V+",PinSide.Top,PinElectricalType.PowerInput)]),
        Part("vsource", "Источник напряжения", "Источники", "V", "VoltageSource", "V", "#7FC86B", "5", "V", "", [Pin("+","+",PinSide.Top,PinElectricalType.PowerOutput), Pin("-","−",PinSide.Bottom,PinElectricalType.PowerOutput)]),
        Part("isource", "Источник тока", "Источники", "I", "CurrentSource", "I", "#7FC86B", "1m", "I", "", [Pin("+","+",PinSide.Top,PinElectricalType.PowerOutput), Pin("-","−",PinSide.Bottom,PinElectricalType.PowerOutput)]),
        Part("ground", "Земля", "Питание", "GND", "Ground", "⏚", "#42D9B7", "0", "", "", [Pin("1","GND",PinSide.Top,PinElectricalType.PowerInput)]),
        Part("connector2", "Разъём 2 контакта", "Разъёмы", "J", "Connector", "J2", "#8292AA", "Conn_01x02", "X", "PinHeader_1x02_P2.54mm_Vertical", [Pin("1","1",PinSide.Left,PinElectricalType.Bidirectional), Pin("2","2",PinSide.Right,PinElectricalType.Bidirectional)]),
        Part("rfport", "ВЧ-порт", "ВЧ и СВЧ", "P", "RfPort", "50Ω", "#2F91FF", "50", "P", "SMA_Amphenol_132134_Vertical", [Pin("1","RF",PinSide.Left,PinElectricalType.Bidirectional), Pin("2","GND",PinSide.Bottom,PinElectricalType.PowerInput)]),
        Part("transmission_line", "Линия передачи", "ВЧ и СВЧ", "TL", "TransmissionLine", "TL", "#2F91FF", "Z0=50 TD=1n", "T", "", [Pin("1","IN+",PinSide.Left), Pin("2","IN−",PinSide.Left), Pin("3","OUT+",PinSide.Right), Pin("4","OUT−",PinSide.Right)])
    ];

    private static ElectronicPartDefinition Part(string id, string name, string category, string prefix, string kind, string symbol, string color, string value, string spice, string footprint, List<PartPin> pins) =>
        new() { Id=id, Name=name, Category=category, Prefix=prefix, SymbolKind=kind, Symbol=symbol, Color=color, DefaultValue=value, SpiceModel=spice, Footprint=footprint, Description=$"{name} · {footprint}", Pins=pins };
}
