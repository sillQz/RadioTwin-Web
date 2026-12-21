using System.Globalization;
using System.Text.RegularExpressions;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record DcBranch(string ComponentId, string Reference, double Voltage, double Current, double Power);

public sealed record DcOperatingPoint(
    IReadOnlyDictionary<string, double> Voltages,
    IReadOnlyList<DcBranch> Branches,
    IReadOnlyList<string> Warnings,
    string? Error)
{
    public bool Success => Error is null;
}

public sealed class CircuitOperatingPointService
{
    private static readonly Regex ValuePattern = new(
        @"^(?<number>[+-]?(?:\d+(?:[.,]\d*)?|[.,]\d+)(?:[eE][+-]?\d+)?)\s*(?<unit>[a-zA-ZµμΩ]*)$");

    public DcOperatingPoint Solve(SchematicDocument schematic)
    {
        var hierarchy = new SchematicHierarchyService();
        var nets = hierarchy.AnnotateNets(schematic);
        var devices = new List<Device>();
        var warnings = new List<string>();
        DcOperatingPoint Failure(string message) => new(new Dictionary<string, double>(), [], warnings, message);
        foreach (var (_, component) in hierarchy.AllComponents(schematic))
        {
            var variant = hierarchy.OverrideFor(schematic, component.Id);
            if (!variant.IsFitted || component.Part.SymbolKind == "Ground") continue;
            var kind = component.Part.SymbolKind;
            var pins = component.Part.Pins;
            if (kind == "Connector")
            {
                warnings.Add($"{component.Reference}: внешняя нагрузка разъёма не учтена.");
                continue;
            }
            if (kind is not ("Resistor" or "Capacitor" or "CapacitorPolar" or "Inductor" or "VoltageSource" or "CurrentSource") || pins.Count != 2)
                return Failure($"{component.Reference}: для «{component.Part.Name}» нужен SPICE-расчёт с моделью компонента.");

            var nominal = new[] { variant.AlternateValue, component.Value, component.Part.DefaultValue }
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
            var unit = kind switch
            {
                "Resistor" => "Ω", "Capacitor" or "CapacitorPolar" => "F", "Inductor" => "H",
                "VoltageSource" => "V", _ => "A"
            };
            if (!TryValue(nominal, unit, out var value) ||
                ((kind is "Resistor" or "Capacitor" or "CapacitorPolar" or "Inductor") && value <= 0))
                return Failure($"{component.Reference}: проверьте значение «{nominal}». Ожидается число в {unit}, например 4.7k или 1e-6.");
            devices.Add(new(component, kind, value, nets[$"{component.Id}:{pins[0].Number}"], nets[$"{component.Id}:{pins[1].Number}"]));
        }
        if (devices.Count == 0) return Failure("В схеме нет установленных элементов для DC-расчёта.");
        const string ground = "GND";
        var nodeNames = devices.SelectMany(x => new[] { x.Positive, x.Negative })
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (!nodeNames.Contains(ground, StringComparer.OrdinalIgnoreCase)) return Failure("Добавьте опорный узел GND.");
        var neighbors = nodeNames.ToDictionary(x => x, _ => new List<string>(), StringComparer.OrdinalIgnoreCase);
        foreach (var device in devices.Where(x => x.Kind is "Resistor" or "Inductor" or "VoltageSource"))
        {
            neighbors[device.Positive].Add(device.Negative);
            neighbors[device.Negative].Add(device.Positive);
        }
        var reachable = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ground };
        var pending = new Queue<string>();
        pending.Enqueue(ground);
        while (pending.TryDequeue(out var net))
            foreach (var neighbor in neighbors[net])
                if (reachable.Add(neighbor)) pending.Enqueue(neighbor);
        var floating = nodeNames.Where(x => !reachable.Contains(x)).ToArray();
        if (floating.Length > 0)
            return Failure("Нет DC-пути к GND у узлов: " + string.Join(", ", floating.Take(8)));

        var index = nodeNames.Where(x => !x.Equals(ground, StringComparison.OrdinalIgnoreCase))
            .Select((name, i) => (name, i)).ToDictionary(x => x.name, x => x.i, StringComparer.OrdinalIgnoreCase);
        var constraints = devices.Where(d => d.Kind is "VoltageSource" or "Inductor").ToList();
        var size = index.Count + constraints.Count;
        if (size > 350) return Failure("Для схемы такого размера воспользуйтесь настольным SPICE-расчётом.");
        var matrix = new double[size, size + 1];
        int Node(string name) => index.GetValueOrDefault(name, -1);
        void Stamp(int row, int column, double value)
        {
            if (row >= 0 && column >= 0) matrix[row, column] += value;
        }
        var constraintRows = new Dictionary<string, int>();
        var next = index.Count;
        foreach (var device in devices)
        {
            var p = Node(device.Positive);
            var n = Node(device.Negative);
            switch (device.Kind)
            {
                case "Resistor":
                    var g = 1 / device.Value;
                    Stamp(p, p, g); Stamp(n, n, g); Stamp(p, n, -g); Stamp(n, p, -g);
                    break;
                case "CurrentSource":
                    Stamp(p, size, -device.Value); Stamp(n, size, device.Value);
                    break;
                case "VoltageSource":
                case "Inductor":
                    var row = next++;
                    constraintRows[device.Component.Id] = row;
                    Stamp(p, row, 1); Stamp(n, row, -1);
                    Stamp(row, p, 1); Stamp(row, n, -1);
                    Stamp(row, size, device.Kind == "Inductor" ? 0 : device.Value);
                    break;
            }
        }
        var solution = SolveLinearSystem(matrix, size);
        if (solution is null)
            return Failure("DC-решение не единственно или несовместимо. Проверьте короткое замыкание источника и контуры идеальных источников или катушек.");

        var voltages = index.ToDictionary(x => x.Key, x => solution[x.Value], StringComparer.OrdinalIgnoreCase);
        voltages[ground] = 0;
        var branches = new List<DcBranch>();
        foreach (var device in devices)
        {
            var voltage = voltages[device.Positive] - voltages[device.Negative];
            var current = device.Kind switch
            {
                "Resistor" => voltage / device.Value,
                "CurrentSource" => device.Value,
                "VoltageSource" or "Inductor" => solution[constraintRows[device.Component.Id]],
                _ => 0
            };
            var power = voltage * current;
            if (!double.IsFinite(power) || !double.IsFinite(voltage) || !double.IsFinite(current))
                return Failure("Результат выходит за числовой диапазон. Проверьте номиналы.");
            branches.Add(new(device.Component.Id, device.Component.Reference, voltage, current, power));
            var limit = device.Component.Part.Properties.FirstOrDefault(x => x.Name.Equals("MaxPower", StringComparison.OrdinalIgnoreCase));
            if (limit is not null &&
                (TryValue(limit.Value + limit.Unit, "W", out var maxPower) || TryValue(limit.Value, "W", out maxPower)) &&
                maxPower > 0 && power > maxPower)
                warnings.Add($"{device.Component.Reference}: {power:G4} Вт выше допустимых {maxPower:G4} Вт (MaxPower).");
        }
        return new(voltages, branches, warnings, null);
    }

    private static double[]? SolveLinearSystem(double[,] a, int size)
    {
        for (var row = 0; row < size; row++)
        {
            var norm = 0d;
            for (var col = 0; col < size; col++) norm = Math.Max(norm, Math.Abs(a[row, col]));
            if (norm == 0 || !double.IsFinite(norm)) return null;
            for (var col = 0; col <= size; col++) a[row, col] /= norm;
        }
        for (var col = 0; col < size; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < size; row++)
                if (Math.Abs(a[row, col]) > Math.Abs(a[pivot, col])) pivot = row;
            if (Math.Abs(a[pivot, col]) < 1e-14) return null;
            for (var k = col; k <= size; k++)
                (a[col, k], a[pivot, k]) = (a[pivot, k], a[col, k]);
            for (var row = col + 1; row < size; row++)
            {
                var factor = a[row, col] / a[col, col];
                for (var k = col + 1; k <= size; k++) a[row, k] -= factor * a[col, k];
            }
        }
        var result = new double[size];
        for (var row = size - 1; row >= 0; row--)
        {
            var value = a[row, size];
            for (var col = row + 1; col < size; col++) value -= a[row, col] * result[col];
            result[row] = value / a[row, row];
            if (!double.IsFinite(result[row])) return null;
        }
        return result;
    }

    private static bool TryValue(string? text, string unit, out double value)
    {
        value = 0;
        var input = (text ?? "").Trim();
        if (input.StartsWith("DC ", StringComparison.OrdinalIgnoreCase)) input = input[3..].TrimStart();
        var match = ValuePattern.Match(input);
        if (!match.Success || !double.TryParse(match.Groups["number"].Value.Replace(',', '.'),
                NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
        var suffix = match.Groups["unit"].Value;
        if (unit == "Ω" && suffix.EndsWith("Ohm", StringComparison.OrdinalIgnoreCase)) suffix = suffix[..^3];
        else if (suffix.EndsWith(unit, StringComparison.OrdinalIgnoreCase))
        {
            // Lowercase f on a capacitor is also the SPICE femto prefix.
            if (!(unit == "F" && suffix == "f")) suffix = suffix[..^unit.Length];
        }
        var factor = suffix switch
        {
            "" => 1d, "T" or "t" => 1e12, "G" or "g" => 1e9, "M" => 1e6,
            "k" or "K" => 1e3, "m" => 1e-3, "u" or "U" or "µ" or "μ" => 1e-6,
            "n" or "N" => 1e-9, "p" or "P" => 1e-12, "f" => 1e-15,
            _ => suffix.Equals("meg", StringComparison.OrdinalIgnoreCase) ? 1e6 : double.NaN
        };
        value *= factor;
        return double.IsFinite(value);
    }

    private sealed record Device(SchematicComponent Component, string Kind, double Value, string Positive, string Negative);
}
