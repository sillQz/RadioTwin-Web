using RadioTwin.Models;

namespace RadioTwin.Services;

/// <summary>
/// Reduced-order coupled electro-thermal-fluid-structural-EMC solver used for
/// early design exploration. The coupling is iterative and all fields share the
/// same PCB-aligned finite-difference grid.
/// </summary>
public sealed class MultiphysicsSolver
{
    private readonly SimulationEngine _rfEngine = new();

    public MultiphysicsResult Solve(
        PcbDocument pcb,
        SchematicDocument schematic,
        Assembly3DDocument assembly,
        IReadOnlyList<ComponentNode> nodes,
        IReadOnlyList<Connection> connections,
        IReadOnlyList<ScenarioState> scenarios,
        TestBenchDocument? bench = null,
        CancellationToken cancellationToken = default)
    {
        _ = schematic;
        var study = assembly.MultiphysicsStudy ??= new MultiphysicsStudy();
        MultiphysicsStudyService.EnsureBoundaryConditions(study, assembly.Environment);
        var cols = Math.Clamp(study.MeshColumns, 12, 120);
        var rows = Math.Clamp(study.MeshRows, 8, 80);
        var count = cols * rows;
        var ambient = Boundary(study, BoundaryConditionKind.AmbientTemperature, assembly.Environment.AmbientTemperature);
        var inlet = Math.Max(0, Math.Max(assembly.Environment.WindSpeed * .12,
            Math.Max(study.ForcedAirVelocity, Boundary(study, BoundaryConditionKind.AirInlet, 0))));
        var acceleration = Math.Max(0, Math.Max(study.AccelerationG,
            Boundary(study, BoundaryConditionKind.Acceleration, study.AccelerationG)));
        var pressure = Math.Max(0, Math.Max(study.ExternalPressurePa,
            Boundary(study, BoundaryConditionKind.ExternalPressure, study.ExternalPressurePa)));
        var planeWave = Math.Max(0, Boundary(study, BoundaryConditionKind.EmPlaneWave, 0));
        var heatFlux = Math.Max(0, Boundary(study, BoundaryConditionKind.HeatFlux, 0));
        var active = pcb.Footprints.Where(x => !x.IsOrphaned && x.IsFitted).ToList();
        var componentCells = active.ToDictionary(x => x.Id, x => Cell(x.X, x.Y, pcb, cols, rows));
        var temperature = Enumerable.Repeat(ambient, count).ToArray();
        var velocity = new double[count];
        var potential = new double[count];
        var displacement = new double[count];
        var stress = new double[count];
        var emField = new double[count];
        var source = new double[count];
        var result = new MultiphysicsResult { StudyName = study.Name };
        var transientSteps = study.Transient
            ? Math.Clamp((int)Math.Ceiling(Math.Max(0, study.DurationSeconds) / Math.Max(.01, study.TimeStepSeconds)) + 1, 2, 120)
            : 1;
        var dt = Math.Max(.01, study.TimeStepSeconds);
        var powerLoss = Severity(scenarios, "powerLoss");
        var overheat = Severity(scenarios, "overheat");
        var componentFailure = Severity(scenarios, "componentFailure");
        var interference = Severity(scenarios, "interference");
        var antennaDamage = Severity(scenarios, "antennaDamage");
        var basePowers = active.ToDictionary(x => x.Id, AssemblyEngineeringService.EstimatePower);
        var supply = Math.Max(.1, assembly.Environment.SupplyVoltage * (1 - .82 * powerLoss));
        var previousVoltage = supply;
        var previousVelocity = inlet;
        var previousDisplacement = 0d;
        var converged = false;
        var finalResidual = double.PositiveInfinity;
        var iterationCount = 0;
        Dictionary<string, double> powers = [];
        double current = 0, totalPower = 0, maxVelocity = 0, pressureDrop = 0;
        double maxDisplacement = 0, maxStress = 0, resonanceMargin = 0;
        double shielding = 0, emcMargin = 0, frequencyDrift = 0, coupledSnr = -120, coupledBer = .5;
        var dewPoint = DewPoint(ambient, assembly.Environment.Humidity);
        var ingress = assembly.Environment.Precipitation <= 0 ? 0
            : assembly.Environment.Precipitation * Math.Max(0, assembly.Enclosure.VentArea) / 900.0
              * (assembly.Enclosure.ShowLid ? .22 : 1);

        for (var step = 0; step < transientSteps; step++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var time = study.Transient ? Math.Min(study.DurationSeconds, step * dt) : 0;
            var ramp = study.Transient ? 1 - Math.Exp(-(time + dt) / Math.Max(.2, Math.Min(8, study.DurationSeconds / 4))) : 1;
            var maxIterations = Math.Clamp(study.MaxCouplingIterations, 2, 100);
            converged = false;
            result.CouplingHistory.Clear();

            for (var iteration = 1; iteration <= maxIterations; iteration++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                iterationCount = iteration;
                var oldTemperature = (double[])temperature.Clone();
                var oldPotential = (double[])potential.Clone();
                var oldVelocity = (double[])velocity.Clone();
                var oldDisplacement = (double[])displacement.Clone();

                Array.Clear(source);
                powers = new Dictionary<string, double>(active.Count);
                totalPower = 0;
                foreach (var footprint in active)
                {
                    var index = componentCells[footprint.Id];
                    var basePower = basePowers[footprint.Id];
                    var failureFactor = componentFailure > 0 && active.IndexOf(footprint) == 0 ? 1 + 2.5 * componentFailure : 1;
                    var thermalFactor = Math.Max(.35, 1 + study.PowerTemperatureCoefficient * (temperature[index] - 25));
                    var power = basePower * failureFactor * thermalFactor * (1 + .8 * overheat);
                    powers[footprint.Id] = power;
                    totalPower += power;
                    Deposit(source, index % cols, index / cols, cols, rows, power);
                }

                if (active.Count == 0)
                {
                    totalPower = Math.Max(.15, nodes.Where(x => x.Enabled).Sum(x => Math.Max(.02, x.Get("power", .08))));
                    Deposit(source, cols / 2, rows / 2, cols, rows, totalPower);
                }
                if (assembly.Environment.ShortCircuit)
                {
                    var shortCurrent = supply / Math.Max(.01, assembly.Environment.SourceResistance + assembly.Environment.ShortResistance);
                    var shortPower = Math.Min(120, shortCurrent * shortCurrent * Math.Max(.01, assembly.Environment.ShortResistance));
                    totalPower += shortPower;
                    var shortCell = active.FirstOrDefault(x => x.Id == assembly.Environment.ShortFootprintId) is { } shortFp
                        ? componentCells[shortFp.Id]
                        : (active.Count > 0 ? componentCells[active[0].Id] : count / 2);
                    Deposit(source, shortCell % cols, shortCell / cols, cols, rows, shortPower);
                }
                if (heatFlux > 0)
                {
                    var fluxPower = heatFlux * Math.Max(.0001, pcb.Width * pcb.Height / 1_000_000.0);
                    totalPower += fluxPower;
                    for (var i = 0; i < count; i++) source[i] += fluxPower / count;
                }
                var solarAbsorptivity = assembly.Enclosure.Material == EnclosureMaterial.Aluminum ? .35 : .72;
                var solarPower = Math.Max(0, assembly.Environment.SolarIrradiance)
                    * Math.Max(.0001, assembly.Enclosure.Width * assembly.Enclosure.Depth / 1_000_000.0)
                    * solarAbsorptivity;
                for (var i = 0; i < count; i++) source[i] += solarPower / count;

                current = totalPower / Math.Max(.25, previousVoltage);
                var targetVoltage = Math.Max(.1, supply - current * Math.Max(0, assembly.Environment.SourceResistance));
                previousVoltage = Lerp(previousVoltage, targetVoltage, .58);
                for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    var busDrop = .035 * previousVoltage * (x / (double)Math.Max(1, cols - 1));
                    var thermalDrop = Math.Max(0, temperature[y * cols + x] - 70) * .0008 * previousVoltage;
                    potential[y * cols + x] = Math.Max(0, previousVoltage - busDrop - thermalDrop);
                }

                var meanDelta = Math.Max(0, temperature.Average() - ambient);
                var naturalVelocity = .045 * Math.Sqrt(meanDelta);
                var targetVelocity = Math.Max(inlet, naturalVelocity) * (1 + Math.Max(0, assembly.Enclosure.VentArea) / 1800.0);
                previousVelocity = Lerp(previousVelocity, targetVelocity, .52);
                for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    var plume = Math.Max(0, temperature[y * cols + x] - ambient) * .004;
                    var inletProfile = .72 + .28 * Math.Sin(Math.PI * (y + .5) / rows);
                    velocity[y * cols + x] = Math.Max(0, previousVelocity * inletProfile + plume);
                }
                maxVelocity = velocity.Max();
                pressureDrop = pressure + .5 * 1.184 * maxVelocity * maxVelocity * (1.4 + Math.Max(0, 160 - assembly.Enclosure.VentArea) / 160.0);

                SolveTemperature(temperature, source, velocity, cols, rows, ambient, study, pcb, ramp, dt);
                SolveStructure(temperature, displacement, stress, cols, rows, ambient, acceleration, pressureDrop, study, pcb, assembly);
                maxDisplacement = displacement.Max();
                maxStress = stress.Max();
                previousDisplacement = maxDisplacement;
                var naturalFrequency = Math.Max(8, 165 * Math.Pow(Math.Max(.4, pcb.Thickness) / 1.6, 1.45)
                    * Math.Pow(80 / Math.Max(20, Math.Max(pcb.Width, pcb.Height)), 1.65));
                resonanceMargin = 100 * Math.Abs(naturalFrequency - Math.Max(.1, study.VibrationFrequencyHz)) / Math.Max(.1, study.VibrationFrequencyHz);

                var openingArea = Math.Max(0, assembly.Enclosure.VentArea) + assembly.Cutouts.Sum(CutoutArea);
                var enclosureArea = Math.Max(1, 2 * (assembly.Enclosure.Width * assembly.Enclosure.Depth
                    + assembly.Enclosure.Width * assembly.Enclosure.Height + assembly.Enclosure.Depth * assembly.Enclosure.Height));
                var materialShield = assembly.Enclosure.Material switch
                {
                    EnclosureMaterial.Steel => 68d,
                    EnclosureMaterial.Aluminum => 58d,
                    EnclosureMaterial.Polycarbonate => 7d,
                    _ => 4d
                };
                var aperturePenalty = 20 * Math.Log10(1 + Math.Max(1, study.EmcFrequencyMhz) * Math.Sqrt(openingArea + 1) / 180);
                var condensationMargin = temperature.Average() - dewPoint;
                var moisturePenalty = Math.Max(0, 2 - condensationMargin) * 1.5 + ingress * .65;
                shielding = Math.Max(0, materialShield - aperturePenalty - 18 * antennaDamage - moisturePenalty);
                var unshieldedEmission = 42 + 10 * Math.Log10(Math.Max(.02, totalPower))
                    + 12 * Math.Log10(1 + Math.Max(.01, study.SwitchingFrequencyMhz)) + 22 * interference + planeWave;
                var maximumEmission = unshieldedEmission - shielding;
                emcMargin = study.ImmunityLimitDbuvm - maximumEmission;
                for (var y = 0; y < rows; y++)
                for (var x = 0; x < cols; x++)
                {
                    var edge = Math.Min(Math.Min(x, cols - 1 - x), Math.Min(y, rows - 1 - y));
                    var leakage = Math.Exp(-edge / Math.Max(1, Math.Min(cols, rows) * .12));
                    emField[y * cols + x] = maximumEmission - 9 + 9 * leakage + 2 * source[y * cols + x];
                }

                var hotspot = temperature.Max();
                frequencyDrift = study.OscillatorTemperaturePpmC2 * Math.Pow(hotspot - 25, 2)
                    + maxDisplacement / Math.Max(1, Math.Max(pcb.Width, pcb.Height)) * 18_000;
                var rf = _rfEngine.Evaluate(nodes, connections, scenarios, time);
                coupledSnr = rf.SnrDb - Math.Max(0, -emcMargin) * .28 - Math.Abs(frequencyDrift) * .0018
                    - Math.Max(0, hotspot - 85) * .045;
                coupledBer = Math.Clamp(Math.Max(rf.Ber, .5 * Erfc(Math.Sqrt(Math.Pow(10, coupledSnr / 10)))), 1e-12, .5);

                var tempResidual = MaxDifference(temperature, oldTemperature);
                var voltageResidual = MaxDifference(potential, oldPotential);
                var velocityResidual = MaxDifference(velocity, oldVelocity);
                var displacementResidual = MaxDifference(displacement, oldDisplacement);
                finalResidual = Math.Max(Math.Max(tempResidual / Math.Max(.001, study.ConvergenceTolerance), voltageResidual / .01),
                    Math.Max(velocityResidual / .01, displacementResidual / .002));
                result.CouplingHistory.Add(new(iteration, tempResidual, voltageResidual, velocityResidual, displacementResidual, finalResidual));
                if (iteration >= 3 && tempResidual <= study.ConvergenceTolerance && voltageResidual <= .01
                    && velocityResidual <= .01 && displacementResidual <= .002)
                {
                    converged = true;
                    break;
                }
            }

            result.Timeline.Add(new(time, previousVoltage, current, temperature.Max(), maxVelocity, maxStress, emcMargin, coupledSnr));
        }

        result.Converged = converged;
        result.CouplingIterations = iterationCount;
        result.FinalResidual = finalResidual;
        result.SupplyVoltage = previousVoltage;
        result.TotalCurrentA = current;
        result.TotalPowerW = totalPower;
        result.HotspotTemperatureC = temperature.Max();
        result.MaximumAirVelocityMs = maxVelocity;
        result.PressureDropPa = pressureDrop;
        result.DewPointC = dewPoint;
        result.CondensationMarginC = temperature.Average() - dewPoint;
        result.EstimatedIngressMlPerHour = ingress;
        result.MaximumDisplacementMm = maxDisplacement;
        result.MaximumStressMpa = maxStress;
        result.ResonanceMarginPercent = resonanceMargin;
        result.FrequencyDriftPpm = frequencyDrift;
        result.ShieldingEffectivenessDb = shielding;
        result.EmcMarginDb = emcMargin;
        result.CoupledSnrDb = coupledSnr;
        result.CoupledBer = coupledBer;
        AddFields(result, study.EnabledDomains, cols, rows, temperature, velocity, potential, displacement, stress, emField);
        AddComponents(result, active, componentCells, powers, temperature, displacement, stress, emField, previousVoltage);
        SetConfidence(result, active, pcb, study, bench);
        SetStatus(result);
        assembly.LastMultiphysicsResult = result;
        return result;
    }

    private static void SolveTemperature(double[] temperature, double[] source, double[] velocity, int cols, int rows,
        double ambient, MultiphysicsStudy study, PcbDocument pcb, double ramp, double dt)
    {
        var next = new double[temperature.Length];
        var conductivity = Math.Clamp(study.PcbThermalConductivity, .05, 50);
        var k = .8 + conductivity * 1.5 + Math.Max(0, pcb.Stackup.Count(x => x.Kind == "Copper")) * .08;
        var transientAlpha = study.Transient ? Math.Clamp(dt / (7 + dt), .025, .65) : .72;
        for (var sweep = 0; sweep < 28; sweep++)
        {
            for (var y = 0; y < rows; y++)
            for (var x = 0; x < cols; x++)
            {
                var i = y * cols + x;
                var left = temperature[y * cols + Math.Max(0, x - 1)];
                var right = temperature[y * cols + Math.Min(cols - 1, x + 1)];
                var top = temperature[Math.Max(0, y - 1) * cols + x];
                var bottom = temperature[Math.Min(rows - 1, y + 1) * cols + x];
                var h = .25 + .8 * Math.Sqrt(Math.Max(0, velocity[i]));
                var heatGain = source[i] * 34 * ramp;
                var target = (k * (left + right + top + bottom) + h * ambient + heatGain) / (4 * k + h);
                next[i] = Lerp(temperature[i], target, transientAlpha);
            }
            (temperature, next) = (next, temperature);
        }
        // The local variable can point at the alternate buffer after an even/odd change;
        // 28 sweeps is even, therefore the caller's original array contains the final values.
    }

    private static void SolveStructure(double[] temperature, double[] displacement, double[] stress, int cols, int rows,
        double ambient, double acceleration, double pressureDrop, MultiphysicsStudy study, PcbDocument pcb, Assembly3DDocument assembly)
    {
        var span = Math.Max(1, Math.Max(pcb.Width, pcb.Height));
        var thickness = Math.Max(.4, pcb.Thickness);
        var alpha = Math.Max(1, study.PcbExpansionPpmC) * 1e-6;
        var modulusMpa = Math.Max(.1, study.PcbElasticModulusGpa) * 1000;
        var fixedSupports = study.BoundaryConditions.Count(x => x.Enabled && x.Kind == BoundaryConditionKind.FixedSupport);
        var supportFactor = 1 / Math.Max(1, Math.Sqrt(Math.Max(1, fixedSupports)));
        var vibrationRatio = acceleration * Math.Pow(Math.Max(.1, study.VibrationFrequencyHz) / 50, 1.15);
        for (var y = 0; y < rows; y++)
        for (var x = 0; x < cols; x++)
        {
            var i = y * cols + x;
            var nx = 2 * x / (double)Math.Max(1, cols - 1) - 1;
            var ny = 2 * y / (double)Math.Max(1, rows - 1) - 1;
            var shape = Math.Max(0, (1 - nx * nx) * (1 - ny * ny));
            var delta = temperature[i] - ambient;
            var thermal = alpha * delta * span * .34;
            var dynamic = .0048 * vibrationRatio * Math.Pow(span / 80, 2.1) / Math.Pow(thickness / 1.6, 2.2);
            var pressureDeflection = pressureDrop * 1e-5 * Math.Pow(span / 80, 2) / Math.Pow(thickness / 1.6, 2);
            displacement[i] = Math.Max(0, (thermal + dynamic + pressureDeflection) * shape * supportFactor);
            var gradient = Math.Abs(delta - NeighborAverage(temperature, x, y, cols, rows));
            stress[i] = Math.Max(0, modulusMpa * alpha * gradient * .55 + displacement[i] * modulusMpa * thickness / (span * span) * 3
                + pressureDrop * Math.Max(.1, assembly.Enclosure.Width / 100) * .0015);
        }
    }

    private static void AddFields(MultiphysicsResult result, PhysicsDomain domains, int cols, int rows,
        double[] temperature, double[] velocity, double[] potential, double[] displacement, double[] stress, double[] emField)
    {
        void Add(MultiphysicsFieldKind kind, string name, string unit, double[] values) =>
            result.Fields.Add(new MultiphysicsField { Kind = kind, Name = name, Unit = unit, Columns = cols, Rows = rows, Values = (double[])values.Clone() });
        if (domains.HasFlag(PhysicsDomain.Thermal)) Add(MultiphysicsFieldKind.Temperature, "Температура", "°C", temperature);
        if (domains.HasFlag(PhysicsDomain.Fluid)) Add(MultiphysicsFieldKind.AirVelocity, "Скорость воздуха", "м/с", velocity);
        if (domains.HasFlag(PhysicsDomain.Electrical)) Add(MultiphysicsFieldKind.ElectricPotential, "Электрический потенциал", "В", potential);
        if (domains.HasFlag(PhysicsDomain.Structural))
        {
            Add(MultiphysicsFieldKind.Displacement, "Перемещение", "мм", displacement);
            Add(MultiphysicsFieldKind.Stress, "Эквивалентное напряжение", "МПа", stress);
        }
        if (domains.HasFlag(PhysicsDomain.RfEmc)) Add(MultiphysicsFieldKind.EmField, "ЭМ-поле", "dBµV/m", emField);
    }

    private static void AddComponents(MultiphysicsResult result, IReadOnlyList<PcbFootprint> active,
        IReadOnlyDictionary<string, int> cells, IReadOnlyDictionary<string, double> powers,
        double[] temperature, double[] displacement, double[] stress, double[] emField, double voltage)
    {
        foreach (var footprint in active)
        {
            var i = cells[footprint.Id];
            var power = powers.GetValueOrDefault(footprint.Id);
            result.Components.Add(new MultiphysicsComponentState(footprint.Id, footprint.Reference, voltage,
                power / Math.Max(.1, voltage), power, temperature[i], displacement[i], stress[i], emField[i],
                temperature[i] > 125 || stress[i] > 180 || emField[i] > 80));
        }
    }

    private static void SetConfidence(MultiphysicsResult result, IReadOnlyList<PcbFootprint> active, PcbDocument pcb,
        MultiphysicsStudy study, TestBenchDocument? bench)
    {
        var geometryRatio = active.Count == 0 ? 0 : active.Count(x => !string.IsNullOrWhiteSpace(x.Model3DPath)) / (double)active.Count;
        var materialCompleteness = pcb.Stackup.Count > 0 ? 1 : .55;
        var numerical = result.Converged ? 18 : 7;
        var data = Math.Min(12, geometryRatio * 7 + materialCompleteness * 5);
        var sampleCount = bench?.Measurements.Count ?? 0;
        var calibration = study.UseBenchCalibration && sampleCount >= 30
            ? Math.Max(0, 12 - Math.Clamp(study.BenchCalibrationErrorPercent, 0, 30) * .35)
            : Math.Min(4, sampleCount / 10.0);
        result.ConfidencePercent = Math.Clamp(55 + numerical + data + calibration, 0, 96.5);
        result.ConfidenceBasis = sampleCount >= 30 && study.UseBenchCalibration
            ? $"Численная сходимость, заполненность геометрии {geometryRatio:P0}, stackup и {sampleCount} стендовых измерений; заявленная ошибка калибровки {study.BenchCalibrationErrorPercent:F1}%."
            : $"Инженерная reduced-order модель: сеточная сходимость, геометрия {geometryRatio:P0}, материал stackup {(pcb.Stackup.Count > 0 ? "задан" : "оценён")}. Для доказательства 97% нужны ≥30 независимых стендовых измерений и валидационная выборка.";
    }

    private static void SetStatus(MultiphysicsResult result)
    {
        var failures = new List<string>();
        var warnings = new List<string>();
        if (!result.Converged) warnings.Add("итерационная связь не достигла допуска");
        if (result.HotspotTemperatureC > 125) failures.Add("перегрев выше 125 °C");
        else if (result.HotspotTemperatureC > 85) warnings.Add("малый тепловой запас");
        if (result.EmcMarginDb < -6) failures.Add("превышен EMC-лимит");
        else if (result.EmcMarginDb < 3) warnings.Add("малый EMC-запас");
        if (result.MaximumStressMpa > 180) failures.Add("механическое напряжение выше допуска");
        else if (result.MaximumStressMpa > 90 || result.MaximumDisplacementMm > .5) warnings.Add("значимая деформация платы");
        if (result.CoupledBer > .1) failures.Add("цифровой канал неработоспособен");
        else if (result.CoupledBer > .01) warnings.Add("высокая вероятность ошибки");
        if (result.CondensationMarginC < 0) failures.Add("расчётная конденсация внутри корпуса");
        else if (result.CondensationMarginC < 2) warnings.Add("риск конденсации");
        if (result.EstimatedIngressMlPerHour > 5) failures.Add("значительное проникновение осадков");
        else if (result.EstimatedIngressMlPerHour > 1) warnings.Add("возможное проникновение влаги");
        result.Status = failures.Count > 0 ? "ОТКАЗ" : warnings.Count > 0 ? "ПРЕДУПРЕЖДЕНИЕ" : "НОРМА";
        var reasons = failures.Concat(warnings).ToList();
        result.Explanation = reasons.Count == 0
            ? "Связанные электрические, тепловые, потоковые, механические и EMC-показатели находятся в инженерных допусках."
            : string.Join("; ", reasons) + ".";
    }

    private static (int x, int y) Coordinates(double x, double y, PcbDocument pcb, int cols, int rows) =>
        (Math.Clamp((int)Math.Round(x / Math.Max(.001, pcb.Width) * (cols - 1)), 0, cols - 1),
         Math.Clamp((int)Math.Round(y / Math.Max(.001, pcb.Height) * (rows - 1)), 0, rows - 1));

    private static int Cell(double x, double y, PcbDocument pcb, int cols, int rows)
    {
        var p = Coordinates(x, y, pcb, cols, rows);
        return p.y * cols + p.x;
    }

    private static void Deposit(double[] values, int x, int y, int cols, int rows, double value)
    {
        for (var dy = -2; dy <= 2; dy++)
        for (var dx = -2; dx <= 2; dx++)
        {
            var xx = Math.Clamp(x + dx, 0, cols - 1);
            var yy = Math.Clamp(y + dy, 0, rows - 1);
            var weight = Math.Exp(-(dx * dx + dy * dy) / 2.4);
            values[yy * cols + xx] += value * weight;
        }
    }

    private static double NeighborAverage(double[] values, int x, int y, int cols, int rows) =>
        (values[y * cols + Math.Max(0, x - 1)] + values[y * cols + Math.Min(cols - 1, x + 1)]
        + values[Math.Max(0, y - 1) * cols + x] + values[Math.Min(rows - 1, y + 1) * cols + x]) / 4;
    private static double MaxDifference(double[] a, double[] b)
    {
        var max = 0d;
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++) max = Math.Max(max, Math.Abs(a[i] - b[i]));
        return max;
    }
    private static double Boundary(MultiphysicsStudy study, BoundaryConditionKind kind, double fallback) =>
        study.BoundaryConditions.FirstOrDefault(x => x.Enabled && x.Kind == kind)?.Value ?? fallback;
    private static double Severity(IReadOnlyList<ScenarioState> scenarios, string key) =>
        scenarios.FirstOrDefault(x => x.Enabled && x.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.Severity / 100 ?? 0;
    private static double CutoutArea(EnclosureCutout value) => value.Shape == EnclosureCutoutShape.Circle
        ? Math.PI * value.Diameter * value.Diameter / 4 : value.Width * value.Height;
    private static double Lerp(double a, double b, double t) => a + (b - a) * Math.Clamp(t, 0, 1);
    private static double Erfc(double x)
    {
        var z = Math.Abs(x); var t = 1 / (1 + .5 * z);
        var value = t * Math.Exp(-z * z - 1.26551223 + t * (1.00002368 + t * (.37409196 + t * (.09678418 + t * (-.18628806 + t * (.27886807 + t * (-1.13520398 + t * (1.48851587 + t * (-.82215223 + t * .17087277)))))))));
        return x >= 0 ? value : 2 - value;
    }
    private static double DewPoint(double temperatureC, double humidityPercent)
    {
        var humidity = Math.Clamp(humidityPercent, 1, 100);
        const double a = 17.62, b = 243.12;
        var gamma = Math.Log(humidity / 100) + a * temperatureC / (b + temperatureC);
        return b * gamma / (a - gamma);
    }
}

public static class MultiphysicsStudyService
{
    public static void EnsureBoundaryConditions(MultiphysicsStudy study, EnvironmentTestSettings environment)
    {
        if (study.BoundaryConditions.Count > 0) return;
        study.BoundaryConditions.Add(new MultiphysicsBoundaryCondition { Name = "Окружающий воздух", Kind = BoundaryConditionKind.AmbientTemperature, Region = "Корпус", Value = environment.AmbientTemperature, Unit = "°C" });
        study.BoundaryConditions.Add(new MultiphysicsBoundaryCondition { Name = "Вход воздушного потока", Kind = BoundaryConditionKind.AirInlet, Region = "Вентиляционные отверстия", Value = study.ForcedAirVelocity, Unit = "м/с" });
        study.BoundaryConditions.Add(new MultiphysicsBoundaryCondition { Name = "Крепления платы", Kind = BoundaryConditionKind.FixedSupport, Region = "Стойки корпуса", Value = 1, Unit = "" });
        study.BoundaryConditions.Add(new MultiphysicsBoundaryCondition { Name = "Вибрационное ускорение", Kind = BoundaryConditionKind.Acceleration, Region = "Корпус", Value = study.AccelerationG, Unit = "g" });
        study.BoundaryConditions.Add(new MultiphysicsBoundaryCondition { Name = "Внешнее ЭМ-поле", Kind = BoundaryConditionKind.EmPlaneWave, Region = "Корпус", Value = 0, Unit = "dBµV/m" });
    }

    public static void ApplyPreset(MultiphysicsPreset preset, MultiphysicsStudy study, Assembly3DDocument assembly)
    {
        study.Name = preset switch
        {
            MultiphysicsPreset.HotDay => "Жаркий день — естественное охлаждение",
            MultiphysicsPreset.ForcedCooling => "Принудительное охлаждение",
            MultiphysicsPreset.Vibration => "Вибрационная нагрузка",
            MultiphysicsPreset.RainAndIngress => "Дождь и внешнее давление",
            MultiphysicsPreset.EmcStress => "Электромагнитная совместимость",
            MultiphysicsPreset.PowerFault => "Авария питания и короткое замыкание",
            _ => "Лабораторный рабочий режим"
        };
        var env = assembly.Environment;
        (env.AmbientTemperature, env.Humidity, env.WindSpeed, env.SolarIrradiance, env.Precipitation,
            study.ForcedAirVelocity, study.ExternalPressurePa, study.AccelerationG, study.VibrationFrequencyHz) = preset switch
        {
            MultiphysicsPreset.HotDay => (45, 25, .2, 950, 0, 0, 0, 1, 50),
            MultiphysicsPreset.ForcedCooling => (35, 35, .2, 250, 0, 4.5, 0, 1, 50),
            MultiphysicsPreset.Vibration => (25, 45, .2, 0, 0, .3, 0, 12, 120),
            MultiphysicsPreset.RainAndIngress => (12, 96, 8, 80, 18, 0, 3500, 1, 50),
            MultiphysicsPreset.EmcStress => (25, 45, .2, 0, 0, .2, 0, 1, 50),
            MultiphysicsPreset.PowerFault => (30, 50, .2, 0, 0, .2, 0, 1, 50),
            _ => (25, 45, .2, 0, 0, 0, 0, 1, 50)
        };
        env.ShortCircuit = preset == MultiphysicsPreset.PowerFault;
        study.EmcFrequencyMhz = preset == MultiphysicsPreset.EmcStress ? 2400 : 433;
        study.ImmunityLimitDbuvm = preset == MultiphysicsPreset.EmcStress ? 60 : 80;
        EnsureBoundaryConditions(study, env);
        foreach (var condition in study.BoundaryConditions)
        {
            condition.Value = condition.Kind switch
            {
                BoundaryConditionKind.AmbientTemperature => env.AmbientTemperature,
                BoundaryConditionKind.AirInlet => study.ForcedAirVelocity,
                BoundaryConditionKind.Acceleration => study.AccelerationG,
                BoundaryConditionKind.ExternalPressure => study.ExternalPressurePa,
                BoundaryConditionKind.EmPlaneWave => preset == MultiphysicsPreset.EmcStress ? 35 : 0,
                _ => condition.Value
            };
        }
    }
}
