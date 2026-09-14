using System.Collections.ObjectModel;

namespace RadioTwin.Models;

/// <summary>Shared live project state used by every engineering workspace.</summary>
public sealed class WorkspaceContext
{
    public WorkspaceContext(
        string projectName,
        ObservableCollection<ComponentNode> nodes,
        ObservableCollection<Connection> connections,
        ObservableCollection<ScenarioState> scenarios,
        SchematicDocument schematic,
        PcbDocument pcb,
        Assembly3DDocument assembly,
        TestBenchDocument? testBench = null)
    {
        ProjectName = projectName;
        Nodes = nodes;
        Connections = connections;
        Scenarios = scenarios;
        Schematic = schematic;
        Pcb = pcb;
        Assembly = assembly;
        TestBench = testBench ?? new TestBenchDocument();
    }

    public string ProjectName { get; set; }
    public ObservableCollection<ComponentNode> Nodes { get; }
    public ObservableCollection<Connection> Connections { get; }
    public ObservableCollection<ScenarioState> Scenarios { get; }
    public SchematicDocument Schematic { get; }
    public PcbDocument Pcb { get; }
    public Assembly3DDocument Assembly { get; }
    public TestBenchDocument TestBench { get; }
    public Action<string>? Navigate { get; set; }

    public bool TryNavigate(string workspace)
    {
        if (Navigate is null) return false;
        Navigate(workspace);
        return true;
    }

    public static WorkspaceContext Standalone(string projectName, SchematicDocument schematic, PcbDocument? pcb = null, Assembly3DDocument? assembly = null) =>
        new(projectName, [], [], [], schematic, pcb ?? new PcbDocument(), assembly ?? new Assembly3DDocument());
}

public interface IWorkspaceLifecycle
{
    void ActivateWorkspace();
    void DeactivateWorkspace();
}
