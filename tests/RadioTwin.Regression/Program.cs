using System.Collections.ObjectModel;
using System.IO.Compression;
using System.Text;
using RadioTwin.Models;
using RadioTwin.Services;

var passed = 0;
Run("Schematic rotation transforms pins", TestSchematicRotation);
Run("PCB anchors follow footprint", TestPcbAnchors);
Run("PCB DRC detects detached route", TestPcbDrc);
Run("Schematic synchronizes system model", TestSystemSync);
Run("Addressable failure affects selected node", TestTargetedFailure);
Run("DC divider voltages, currents, powers and assembly variant", TestCircuitDc);
Run("DC rejects floating nets and inconsistent ideal sources", TestCircuitErrors);
Run("3D package body dimensions and surface materials", TestPackageGeometry);
Run("Board substrate and mask contain real openings", TestBoardGeometry);
Run("Schematic parts list groups repeated designators", TestPartsList);
await RunAsync("Manufacturing archive exports copper, both masks, PTH and NPTH", TestManufacturingArchive);
await RunAsync("Bench CSV and protocol are stream-safe", TestBenchStreams);
Console.WriteLine($"RadioTwin regression: {passed} passed");
return;

void Run(string name, Action test)
{
    test(); passed++; Console.WriteLine("PASS " + name);
}

async Task RunAsync(string name, Func<Task> test)
{
    await test(); passed++; Console.WriteLine("PASS " + name);
}

static void Require(bool condition, string message)
{
    if (!condition) throw new InvalidOperationException(message);
}

static PcbDocument FabricationBoard()
{
    var board = new PcbDocument { Width = 40, Height = 30 };
    board.FabricationFeatures.Add(new() { X = 5, Y = 6, Diameter = 3.2 });
    board.FabricationFeatures.Add(new() { X = 20, Y = 15, Diameter = 2, Layer = "F.Mask" });
    board.Vias.Add(new() { X = 30, Y = 10, Diameter = .8, Drill = .4 });
    board.Tracks.Add(new() { StartX = 12, StartY = 12, EndX = 30, EndY = 10, NetName = "N1" });
    return board;
}

static void TestBoardGeometry()
{
    var board = FabricationBoard();
    var parts = AssemblyGeometryService.Objects(board, new Assembly3DDocument(), boardOnly: true);
    var substrate = parts.Single(x => x.Name == "PCB");
    var mask = parts.Single(x => x.Name == "F.Mask");
    Require(parts.All(x => !x.Name.StartsWith("Enclosure")), "board view contains enclosure");
    Require(!HasSurfaceAt(substrate, 5, 6), "NPTH centre must remain open through the substrate");
    Require(!HasSurfaceAt(substrate, 30, 10), "plated via centre must remain open");
    Require(HasSurfaceAt(substrate, 20, 15), "mask-only opening must not cut FR4");
    Require(!HasSurfaceAt(mask, 20, 15), "mask-only opening is filled");
    Require(HasSurfaceAt(mask, 24, 15), "mask missing outside the opening");
    Require(!HasSurfaceAt(mask, 30, 10), "via opening missing from mask");

    bool HasSurfaceAt(AssemblySceneObject mesh, double x, double y)
    {
        x -= board.Width / 2; y -= board.Height / 2;
        var top = mesh.Vertices.Max(p => p.Z);
        for (var i = 0; i < mesh.TriangleIndices.Count; i += 3)
        {
            var a = mesh.Vertices[mesh.TriangleIndices[i]];
            var b = mesh.Vertices[mesh.TriangleIndices[i + 1]];
            var c = mesh.Vertices[mesh.TriangleIndices[i + 2]];
            if (a.Z != top || b.Z != top || c.Z != top) continue;
            double Cross(ScenePoint3D p, ScenePoint3D q) => (q.X-p.X)*(y-p.Y)-(q.Y-p.Y)*(x-p.X);
            var ab = Cross(a,b); var bc = Cross(b,c); var ca = Cross(c,a);
            if ((ab >= 0 && bc >= 0 && ca >= 0) || (ab <= 0 && bc <= 0 && ca <= 0)) return true;
        }
        return false;
    }
}

static void TestPartsList()
{
    var schematic = new SchematicDocument();
    new SchematicTemplateService().Apply("divider", schematic);
    var result = new BomService().Generate(schematic);
    var row = result.Rows.Single(r => r.Value == "10k");
    Require(row.Quantity == 2 && row.References.Contains("R1") && row.References.Contains("R2"),
        "identical resistors should be grouped in the parts list");
}

static async Task TestManufacturingArchive()
{
    var board = FabricationBoard();
    await using var memory = new MemoryStream();
    var summary = await new ManufacturingExportService().ExportZipAsync(memory, "Fixture", board);
    Require(summary.GerberFiles == 5 && summary.DrillHits == 2, "wrong Gerber or drill count");
    memory.Position = 0;
    using var zip = new ZipArchive(memory, ZipArchiveMode.Read, leaveOpen: true);
    string Contents(string suffix)
    {
        using var entry = zip.Entries.Single(x => x.Name.EndsWith(suffix, StringComparison.Ordinal)).Open();
        using var reader = new StreamReader(entry);
        return reader.ReadToEnd();
    }
    Require(Contents("NPTH.drl").Contains("C3.2") && Contents("NPTH.drl").Contains("X5Y6"),
        "mount hole must appear in the unplated drill file");
    Require(Contents("-PTH.drl").Contains("X30Y10") && !Contents("-PTH.drl").Contains("X5Y6"),
        "via must be separate from the mechanical hole");
    Require(Contents("F_Mask.gbr").Contains("X0021000000Y0015000000D02*") &&
            !Contents("B_Mask.gbr").Contains("X0021000000Y0015000000D02*"), "custom opening on wrong side");
    Require(Contents("F_Cu.gbr").Contains("X0012000000Y0012000000D02*"), "track not exported");
    board.Tracks.Add(new() { StartX = 1, StartY = 6, EndX = 10, EndY = 6, NetName = "CLASH" });
    Require(new PcbDesignService().Check(board).Any(x => x.Code == "PCB036"), "NPTH/copper collision must trigger DRC");
}

static void TestCircuitDc()
{
    var schematic = new SchematicDocument();
    new SchematicTemplateService().Apply("divider", schematic);
    var r2 = schematic.Components.Single(x => x.Reference == "R2");
    r2.Part = new ElectronicPartDefinition
    {
        SymbolKind = "Resistor", Pins = r2.Part.Pins,
        Properties = [new PartProperty { Name = "MaxPower", Value = "3", Unit = "mW" }]
    };
    var solver = new CircuitOperatingPointService();
    var result = solver.Solve(schematic);
    Require(result.Success, result.Error ?? "");
    Require(result.Voltages.Values.Any(x => Math.Abs(x - 6) < 1e-8), "midpoint must be 6 V");
    var load = result.Branches.Single(x => x.Reference == "R2");
    Near(load.Current, .0006, "load current");
    Near(load.Power, .0036, "load power");
    Near(result.Branches.Sum(x => x.Power), 0, "power balance");
    Require(result.Warnings.Any(x => x.StartsWith("R2:")), "expected power warning");
    new SchematicHierarchyService().OverrideFor(schematic, r2.Id, create: true).AlternateValue = "20 kΩ";
    var variant = solver.Solve(schematic);
    Near(variant.Branches.Single(x => x.Reference == "R2").Voltage, 8, "variant voltage");
}

static void TestCircuitErrors()
{
    var schematic = new SchematicDocument();
    new SchematicTemplateService().Apply("divider", schematic);
    var source = schematic.Components.Single(x => x.Reference == "V1");
    var ground = schematic.Components.Single(x => x.Part.SymbolKind == "Ground");
    var solver = new CircuitOperatingPointService();
    var isolated = new SchematicComponent
    {
        Reference = "R9", Value = "1k", Part = schematic.Components.Single(x => x.Reference == "R1").Part
    };
    schematic.Components.Add(isolated);
    Require(solver.Solve(schematic).Error?.Contains("DC-пути") == true, "floating DC net must be rejected");
    schematic.Components.Remove(isolated);
    schematic.Wires.Add(new SchematicWire
    {
        FromComponentId = source.Id, FromPinNumber = "+", ToComponentId = ground.Id, ToPinNumber = "1"
    });
    Require(!solver.Solve(schematic).Success, "shorted ideal voltage source must be rejected");
}

static void TestPackageGeometry()
{
    var chip = new PcbFootprint { Reference = "R1", Name = "R_0603",
        Package3D = new ComponentPackage3D { BodyLength = 1.6, BodyWidth = .8, BodyHeight = .55 } };
    var mesh = new ComponentModel3DService().Build(chip);
    Near(mesh.SizeX, 1.6, "chip length");
    Near(mesh.SizeY, .8, "chip width");
    Require(mesh.TriangleColors.Count == mesh.TriangleIndices.Count / 3, "one material per triangle");
    Require(mesh.TriangleColors.Distinct().Count() >= 3, "body, metallization and identification mark");
}

static void Near(double actual, double expected, string message, double tolerance = 1e-6) =>
    Require(Math.Abs(actual - expected) <= tolerance, $"{message}: {actual} != {expected}");

static SchematicComponent Component(string id, string reference, string name, string symbolKind, double x)
{
    return new SchematicComponent
    {
        Id = id, Reference = reference, Value = name, X = x, Y = 40,
        Part = new ElectronicPartDefinition
        {
            Name = name, SymbolKind = symbolKind, Symbol = "X", Footprint = "TEST",
            Pins =
            [
                new PartPin { Number = "1", Name = "IN", Side = PinSide.Left, ElectricalType = PinElectricalType.Input },
                new PartPin { Number = "2", Name = "OUT", Side = PinSide.Right, ElectricalType = PinElectricalType.Output }
            ]
        }
    };
}

static void TestSchematicRotation()
{
    var component = Component("u1", "U1", "Amplifier", "Amplifier", 100);
    component.Y = 200;
    var pin = component.Part.Pins[0];
    var before = SchematicGeometryService.PinPosition(component, pin, 142, 78);
    component.Rotation = 90;
    var after = SchematicGeometryService.PinPosition(component, pin, 142, 78);
    var bounds = SchematicGeometryService.Bounds(142, 78, component.Rotation);
    Near(bounds.Width, 78, "rotated width"); Near(bounds.Height, 142, "rotated height");
    Require(Math.Abs(after.X - before.X) > 10 || Math.Abs(after.Y - before.Y) > 10,
        "pin remained at its pre-rotation position");
}

static (PcbDocument Pcb, PcbFootprint First, PcbTrack Track) Board()
{
    var pcb = new PcbDocument();
    var first = new PcbFootprint { Id = "f1", Reference = "U1", Name = "TEST", X = 10, Y = 10,
        Pads = [new PcbPad { Number = "1", NetName = "N1", OffsetX = 0, OffsetY = 0 }] };
    var second = new PcbFootprint { Id = "f2", Reference = "U2", Name = "TEST", X = 30, Y = 10,
        Pads = [new PcbPad { Number = "1", NetName = "N1", OffsetX = 0, OffsetY = 0 }] };
    var track = new PcbTrack { Id = "t1", NetName = "N1", Layer = "F.Cu", StartX = 10, StartY = 10, EndX = 30, EndY = 10,
        StartFootprintId = first.Id, StartPadNumber = "1", EndFootprintId = second.Id, EndPadNumber = "1" };
    pcb.Footprints.Add(first); pcb.Footprints.Add(second); pcb.Tracks.Add(track);
    return (pcb, first, track);
}

static void TestPcbAnchors()
{
    var (pcb, first, track) = Board();
    first.X = 16; first.Y = 13; first.Rotation = 90;
    var changed = new PcbTrackAttachmentService().UpdateAnchoredEndpoints(pcb, first);
    Require(changed == 1, "expected one endpoint update");
    Near(track.StartX, 16, "track start X"); Near(track.StartY, 13, "track start Y");
}

static void TestPcbDrc()
{
    var (pcb, _, track) = Board();
    track.StartX += 4;
    var issues = new PcbDesignService().Check(pcb);
    Require(issues.Any(x => x.Code == "PCB032" && x.Severity == "ERROR"),
        "detached anchored endpoint was not reported as an error");
}

static (ObservableCollection<ComponentNode> Nodes, ObservableCollection<Connection> Connections,
    ObservableCollection<ScenarioState> Scenarios) SyncedModel()
{
    var source = Component("src", "G1", "RF Generator", "Generator", 10);
    source.Part.Properties.Add(new PartProperty { Name = "frequency", Value = "915" });
    source.Part.Properties.Add(new PartProperty { Name = "level", Value = "12" });
    var amplifier = Component("amp", "U1", "LNA Amplifier", "Amplifier", 250);
    var schematic = new SchematicDocument(); schematic.Components.Add(source); schematic.Components.Add(amplifier);
    schematic.Wires.Add(new SchematicWire { FromComponentId = source.Id, FromPinNumber = "2", ToComponentId = amplifier.Id, ToPinNumber = "1" });
    var nodes = new ObservableCollection<ComponentNode>(); var connections = new ObservableCollection<Connection>();
    var scenarios = new ObservableCollection<ScenarioState>
        { new() { Key = "componentFailure", Name = "Failure" } };
    var report = new SystemModelSyncService().Synchronize(schematic, nodes, connections, scenarios);
    Require(report.Components == 2 && report.Connections == 1, "wrong synchronized model size");
    return (nodes, connections, scenarios);
}

static void TestSystemSync()
{
    var (nodes, connections, scenarios) = SyncedModel();
    Require(nodes.Any(x => x.Id == "src" && x.Type == "source" && Math.Abs(x.Get("frequency") - 915) < .01),
        "source properties were not mapped");
    Require(nodes.Any(x => x.Id == "amp" && x.Type == "amplifier"), "amplifier type was not inferred");
    Require(connections.Single().FromId == "src" && connections.Single().ToId == "amp", "signal direction was not inferred");
    Require(scenarios[0].TargetNodeId == "amp", "failure target was not assigned to an engineering block");
}

static void TestTargetedFailure()
{
    var (nodes, connections, scenarios) = SyncedModel();
    scenarios[0].Enabled = true; scenarios[0].Severity = 100; scenarios[0].TargetNodeId = "amp"; scenarios[0].TargetReference = "U1";
    var result = new SimulationEngine().Evaluate(nodes.ToList(), connections.ToList(), scenarios.ToList(), 1);
    Require(result.FailedNodeIds.SetEquals(["amp"]), "failure was not limited to the selected node");
    Require(result.Health == "ОТКАЗ" && result.Detail.Contains("U1"), "failure result does not identify selected reference");
}

static async Task TestBenchStreams()
{
    const string csv = "timestamp,source,scenario,severity,signal_dbm,snr_db,ber,temperature_c,power_factor\n2026-01-01T00:00:00Z,fixture,baseline,0,-55,23,1e-6,31,0.98\n";
    var service = new TestBenchService();
    await using var input = new MemoryStream(Encoding.UTF8.GetBytes(csv));
    var rows = await service.ImportCsvAsync(input, "fixture.csv");
    Require(rows.Count == 1 && rows[0].Source == "fixture" && Math.Abs(rows[0].SnrDb - 23) < .01, "CSV stream import failed");
    await using var output = new MemoryStream();
    await service.ExportProtocolAsync(output, new TestBenchDocument());
    var protocol = Encoding.UTF8.GetString(output.ToArray());
    Require(protocol.Contains("RadioTwinTestBenchProtocol") && protocol.Contains("GatewayUrl"), "protocol stream export failed");
}
