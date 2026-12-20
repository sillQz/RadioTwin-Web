using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed class SimulationEngine
{
    public SimulationResult Evaluate(
        IReadOnlyList<ComponentNode> nodes,
        IReadOnlyList<Connection> connections,
        IReadOnlyList<ScenarioState> scenarios,
        double time)
    {
        double S(string key) => scenarios.FirstOrDefault(s => s.Key == key && s.Enabled)?.Severity / 100.0 ?? 0;
        ScenarioState? Scenario(string key) => scenarios.FirstOrDefault(s => s.Key == key && s.Enabled);

        var source = nodes.FirstOrDefault(n => n.Type == "source" && n.Enabled);
        var signal = source?.Get("level", -120) ?? -120;
        var frequency = source?.Get("frequency", 100) ?? 100;
        var noise = -115.0;
        var maximumTemperature = 25.0;
        var distortion = 0.0;
        var receiverNoiseFigure = 0.0;
        var receiverChain = false;
        var failed = new HashSet<string>();
        var powerFactor = 1 - .95 * S("powerLoss");
        var path = BuildSignalPath(source?.Id, nodes, connections);
        var activeNodes = path.Count > 0 ? path : nodes.Where(n => n.Enabled).ToList();
        var failureScenario = Scenario("componentFailure");
        var componentFailure = S("componentFailure");
        var targetedFailure = failureScenario is null ? null :
            nodes.FirstOrDefault(x => x.Id == failureScenario.TargetNodeId) ??
            nodes.FirstOrDefault(x => x.Reference == failureScenario.TargetReference);
        var overheatScenario = Scenario("overheat");
        var targetedOverheat = overheatScenario is null ? null :
            nodes.FirstOrDefault(x => x.Id == overheatScenario.TargetNodeId) ??
            nodes.FirstOrDefault(x => x.Reference == overheatScenario.TargetReference);

        for (var index = 0; index < activeNodes.Count; index++)
        {
            var node = activeNodes[index];
            if (!node.Enabled)
            {
                failed.Add(node.Id);
                signal -= 80;
                continue;
            }

            var failureIndex = (int)(time / 4) % Math.Max(1, activeNodes.Count);
            var nodeFailed = componentFailure > 0 &&
                             (targetedFailure is not null ? node.Id == targetedFailure.Id : index == failureIndex);
            if (nodeFailed)
            {
                failed.Add(node.Id);
                if (node.Type == "power") powerFactor *= Math.Max(.02, 1 - componentFailure);
            }

            var localOverheat = targetedOverheat is null || targetedOverheat.Id == node.Id ? S("overheat") : 0;
            var heat = 35 * localOverheat + Math.Max(0, node.Get("power") * 1.4) + 2 * Math.Sin(time * .3 + index);
            maximumTemperature = Math.Max(maximumTemperature, node.Temperature + heat);

            switch (node.Type)
            {
                case "source":
                    signal = node.Get("level", -120);
                    frequency = node.Get("frequency", 100);
                    break;
                case "amplifier":
                    var gain = node.Get("gain") * powerFactor * (1 - Math.Max(0, maximumTemperature - 75) / 180);
                    signal += gain;
                    if (receiverChain) receiverNoiseFigure += node.Get("noiseFigure", 2);
                    var p1db = node.Get("p1db", 20);
                    if (signal > p1db || S("overload") > 0)
                    {
                        distortion += Math.Max(0, signal - p1db) + 18 * S("overload");
                        signal = Math.Min(signal, p1db + 2);
                    }
                    break;
                case "antenna":
                    signal += node.Get("gain") + 10 * Math.Log10(Math.Max(.01, node.Get("efficiency", 80) / 100));
                    break;
                case "channel":
                    signal -= node.Get("pathLoss", 80);
                    noise = Math.Max(noise, node.Get("noiseFloor", -105));
                    frequency += node.Get("doppler") / 1e6;
                    receiverChain = true;
                    break;
                case "filter":
                    var insertionLoss = node.Get("insertionLoss", 1.5);
                    signal -= insertionLoss;
                    if (receiverChain) receiverNoiseFigure += insertionLoss;
                    break;
                case "mixer":
                    signal -= node.Get("conversionLoss", 6);
                    if (receiverChain) receiverNoiseFigure += node.Get("noiseFigure", 7);
                    frequency = Math.Abs(frequency - node.Get("loFrequency", frequency));
                    break;
                case "adc":
                    var quantizationNoise = -6.02 * node.Get("bits", 12) - 1.76 + node.Get("fullScale", 10);
                    noise = Math.Max(noise, quantizationNoise);
                    if (signal > node.Get("fullScale", 10)) distortion += signal - node.Get("fullScale", 10);
                    break;
            }
            if (nodeFailed)
                signal -= node.Type is "source" or "power" ? 70 * componentFailure : 35 * componentFailure;
        }

        if (componentFailure > 0 && targetedFailure is not null && failed.Add(targetedFailure.Id))
        {
            signal -= targetedFailure.Type is "source" or "power" ? 70 * componentFailure : 12 * componentFailure;
            if (targetedFailure.Type == "power") powerFactor *= Math.Max(.02, 1 - componentFailure);
        }

        signal -= 48 * S("weakSignal");
        var antennaDamage = Scenario("antennaDamage");
        if (antennaDamage is not null)
        {
            var target = nodes.FirstOrDefault(x => x.Id == antennaDamage.TargetNodeId) ??
                         nodes.FirstOrDefault(x => x.Type == "antenna");
            if (target is not null) signal -= 24 * S("antennaDamage");
        }
        if (S("movement") > 0)
        {
            signal += 8 * S("movement") * Math.Sin(time * 2.3) + 4 * S("movement") * Math.Sin(time * .43);
            var velocity = 55 * S("movement");
            frequency += frequency * velocity / 299_792_458.0 * Math.Sin(time * .9);
        }
        var interference = S("interference");
        if (interference > 0) noise = Math.Max(noise, -96 + 40 * interference + 3 * Math.Sin(time));
        noise += Math.Max(0, maximumTemperature - 55) * .09;

        var snr = signal - noise - receiverNoiseFigure - distortion * .35;
        var ebN0Linear = Math.Pow(10, snr / 10);
        var ber = .5 * Erfc(Math.Sqrt(Math.Max(0, ebN0Linear))) + .12 * S("cyberattack") + .04 * S("overload");
        ber = Math.Clamp(ber, 1e-12, .5);

        var health = "НОРМА";
        var detail = "параметры в допуске";
        if (failed.Count > 0 || powerFactor < .3 || ber > .12)
        {
            health = "ОТКАЗ";
            var failedNames = string.Join(", ", nodes.Where(x => failed.Contains(x.Id))
                .Select(x => string.IsNullOrWhiteSpace(x.Reference) ? x.Name : x.Reference));
            detail = string.IsNullOrWhiteSpace(failedNames)
                ? "функция изделия нарушена"
                : $"функция изделия нарушена: отказ {failedNames}";
        }
        else if (snr < 10 || maximumTemperature > 75 || distortion > 6 || ber > .01)
        {
            health = "ДЕГРАДАЦИЯ";
            detail = "требуется анализ режима";
        }

        return new SimulationResult(signal, noise, snr, ber, maximumTemperature, frequency, distortion, powerFactor, health, detail, failed, interference);
    }

    private static double Erfc(double x)
    {
        var z=Math.Abs(x);var t=1/(1+.5*z);var value=t*Math.Exp(-z*z-1.26551223+t*(1.00002368+t*(.37409196+t*(.09678418+t*(-.18628806+t*(.27886807+t*(-1.13520398+t*(1.48851587+t*(-.82215223+t*.17087277)))))))));
        return x>=0?value:2-value;
    }

    private static List<ComponentNode> BuildSignalPath(string? sourceId, IReadOnlyList<ComponentNode> nodes, IReadOnlyList<Connection> connections)
    {
        var path = new List<ComponentNode>();
        var visited = new HashSet<string>();
        var id = sourceId;
        while (id is not null && visited.Add(id))
        {
            var node = nodes.FirstOrDefault(n => n.Id == id);
            if (node is not null) path.Add(node);
            id = connections.FirstOrDefault(e => e.FromId == id)?.ToId;
        }
        return path;
    }
}
