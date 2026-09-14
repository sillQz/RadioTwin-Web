using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using RadioTwin.Models;

namespace RadioTwin.Services;

public sealed record SceneImportResult(AssemblySceneObject Object, int Vertices, int Triangles,
    string Format, string Warning);

public sealed class AssemblySceneService
{
    private const int MaxVertices = 80_000;
    private const int MaxTriangles = 160_000;

    public AssemblySceneObject AddPrimitive(Assembly3DDocument document, ScenePrimitiveKind kind)
    {
        var index = document.SceneObjects.Count(x => x.Kind == kind) + 1;
        var value = new AssemblySceneObject
        {
            Name = $"{PrimitiveName(kind)} {index}",
            Kind = kind,
            Role = SceneObjectRole.Mechanical,
            Z = kind == ScenePrimitiveKind.Sphere ? 10 : 5,
            SizeX = kind == ScenePrimitiveKind.Sphere ? 20 : 24,
            SizeY = kind == ScenePrimitiveKind.Sphere ? 20 : 18,
            SizeZ = kind == ScenePrimitiveKind.Cylinder ? 24 : kind == ScenePrimitiveKind.Sphere ? 20 : 10,
            ColorHex = kind switch
            {
                ScenePrimitiveKind.Cylinder => "#D8A54B",
                ScenePrimitiveKind.Sphere => "#668CD8",
                _ => "#8298A7"
            }
        };
        document.SceneObjects.Add(value);
        document.SelectedSceneObjectId = value.Id;
        return value;
    }

    public async Task<SceneImportResult> ImportAsync(string path, Assembly3DDocument document,
        SceneObjectRole role = SceneObjectRole.Mechanical, CancellationToken cancellationToken = default)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var value = extension == ".obj"
            ? await ImportObjAsync(path, cancellationToken)
            : extension is ".step" or ".stp"
                ? await ImportStepAsync(path, cancellationToken)
                : throw new NotSupportedException("Поддерживаются OBJ, STEP и STP.");
        value.Role = role;
        document.SceneObjects.Add(value);
        document.SelectedSceneObjectId = value.Id;
        return new(value, value.Vertices.Count, value.TriangleCount, value.SourceFormat, value.ImportWarning);
    }

    public void UseAsEnclosure(Assembly3DDocument document, AssemblySceneObject value)
    {
        foreach (var item in document.SceneObjects) item.ReplacesParametricEnclosure = false;
        value.Role = SceneObjectRole.Enclosure;
        value.ReplacesParametricEnclosure = true;
        value.Opacity = Math.Min(value.Opacity, .48);
        value.X = 0;
        value.Y = 0;
        value.Z = value.SizeZ * value.ScaleZ / 2;
        var box = document.Enclosure;
        box.Name = value.Name;
        box.Style = EnclosureStyle.Custom;
        box.Width = Math.Max(1, value.SizeX * value.ScaleX);
        box.Depth = Math.Max(1, value.SizeY * value.ScaleY);
        box.Height = Math.Max(1, value.SizeZ * value.ScaleZ);
        box.ShowLid = false;
    }

    public AssemblySceneObject Duplicate(Assembly3DDocument document, AssemblySceneObject source)
    {
        var clone = new AssemblySceneObject
        {
            Name = source.Name + " copy",
            Kind = source.Kind,
            Role = source.Role,
            X = source.X + 5,
            Y = source.Y + 5,
            Z = source.Z,
            RotationX = source.RotationX,
            RotationY = source.RotationY,
            RotationZ = source.RotationZ,
            ScaleX = source.ScaleX,
            ScaleY = source.ScaleY,
            ScaleZ = source.ScaleZ,
            SizeX = source.SizeX,
            SizeY = source.SizeY,
            SizeZ = source.SizeZ,
            ColorHex = source.ColorHex,
            Opacity = source.Opacity,
            SourcePath = source.SourcePath,
            SourceFormat = source.SourceFormat,
            ImportWarning = source.ImportWarning,
            Vertices = source.Vertices.Select(x => new ScenePoint3D(x.X, x.Y, x.Z)).ToList(),
            TriangleColors = source.TriangleColors.ToList(),
            ModelQuality = source.ModelQuality,
            TriangleIndices = source.TriangleIndices.ToList()
        };
        document.SceneObjects.Add(clone);
        document.SelectedSceneObjectId = clone.Id;
        return clone;
    }

    public async Task<IReadOnlyList<string>> SynchronizeComponentModelsAsync(PcbDocument pcb,
        Assembly3DDocument document, CancellationToken cancellationToken = default)
    {
        var log = new List<string>();
        foreach (var footprint in pcb.Footprints.Where(x => !x.IsOrphaned && x.IsFitted && !string.IsNullOrWhiteSpace(x.Model3DPath)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = document.SceneObjects.FirstOrDefault(x => x.LinkedFootprintId == footprint.Id && !x.IsGeneratedComponent);
            if (existing is not null && string.Equals(existing.SourcePath, footprint.Model3DPath, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                var result = await ImportAsync(footprint.Model3DPath, document, SceneObjectRole.Component, cancellationToken);
                result.Object.Name = $"{footprint.Reference} · {Path.GetFileNameWithoutExtension(footprint.Model3DPath)}";
                result.Object.LinkedFootprintId = footprint.Id;
                foreach(var old in document.SceneObjects.Where(x=>x!=result.Object&&x.LinkedFootprintId==footprint.Id).ToList()) document.SceneObjects.Remove(old);
                log.Add($"{footprint.Reference}: импортирована 3D-модель.");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                if(existing is not null) document.SceneObjects.Remove(existing);
                log.Add($"{footprint.Reference}: импорт недоступен ({ex.Message}); построена параметрическая модель.");
            }
        }
        foreach(var model in document.SceneObjects.Where(x=>!x.IsGeneratedComponent&&!string.IsNullOrEmpty(x.LinkedFootprintId)).ToList())
            if(pcb.Footprints.Any(f=>f.Id==model.LinkedFootprintId&&string.IsNullOrWhiteSpace(f.Model3DPath))) document.SceneObjects.Remove(model);
        new ComponentModel3DService().Synchronize(pcb,document);
        return log;
    }
    private static async Task<AssemblySceneObject> ImportObjAsync(string path, CancellationToken cancellationToken)
    {
        var vertices = new List<ScenePoint3D>();
        var indices = new List<int>();
        var truncated = false;
        foreach (var raw in await File.ReadAllLinesAsync(path, cancellationToken))
        {
            var line = raw.Trim();
            if (line.StartsWith("v ", StringComparison.Ordinal))
            {
                if (vertices.Count >= MaxVertices) { truncated = true; continue; }
                var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length >= 4 && Try(tokens[1], out var x) && Try(tokens[2], out var y) &&
                    Try(tokens[3], out var z))
                    vertices.Add(new ScenePoint3D(x, y, z));
            }
            else if (line.StartsWith("f ", StringComparison.Ordinal) && indices.Count / 3 < MaxTriangles)
            {
                var tokens = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();
                var face = tokens.Select(x => ParseObjIndex(x, vertices.Count)).Where(x => x >= 0).ToArray();
                for (var i = 1; i + 1 < face.Length && indices.Count / 3 < MaxTriangles; i++)
                    indices.AddRange([face[0], face[i], face[i + 1]]);
            }
        }
        if (vertices.Count < 3) throw new InvalidDataException("OBJ не содержит геометрии vertices.");
        var value = CreateImported(path, "OBJ", vertices, indices,
            truncated ? $"Геометрия ограничена {MaxVertices} vertices / {MaxTriangles} triangles." : "");
        if (indices.Count == 0)
        {
            AddBoundsBox(value);
            value.ImportWarning = "В OBJ отсутствуют faces; показан габаритный объём.";
        }
        return value;
    }

    private static async Task<AssemblySceneObject> ImportStepAsync(string path,
        CancellationToken cancellationToken)
    {
        var text = await File.ReadAllTextAsync(path, cancellationToken);
        var pointRegex = new Regex(
            @"#(?<id>\d+)\s*=\s*CARTESIAN_POINT\s*\([^,]*,\s*\(\s*(?<x>[-+0-9.Ee]+)\s*,\s*(?<y>[-+0-9.Ee]+)\s*,\s*(?<z>[-+0-9.Ee]+)\s*\)\s*\)",
            RegexOptions.IgnoreCase);
        var loopRegex = new Regex(@"POLY_LOOP\s*\([^,]*,\s*\((?<refs>[^)]*)\)\s*\)",
            RegexOptions.IgnoreCase);
        var vertices = new List<ScenePoint3D>();
        var idMap = new Dictionary<int, int>();
        foreach (Match match in pointRegex.Matches(text))
        {
            if (vertices.Count >= MaxVertices) break;
            if (!int.TryParse(match.Groups["id"].Value, out var id) ||
                !Try(match.Groups["x"].Value, out var x) || !Try(match.Groups["y"].Value, out var y) ||
                !Try(match.Groups["z"].Value, out var z)) continue;
            idMap[id] = vertices.Count;
            vertices.Add(new ScenePoint3D(x, y, z));
        }
        if (vertices.Count < 3)
            throw new InvalidDataException("STEP не содержит доступных CARTESIAN_POINT. Для точного B-Rep подключите OpenCascade.");
        var indices = new List<int>();
        foreach (Match match in loopRegex.Matches(text))
        {
            var face = Regex.Matches(match.Groups["refs"].Value, @"#(\d+)")
                .Select(x => int.Parse(x.Groups[1].Value, CultureInfo.InvariantCulture))
                .Where(idMap.ContainsKey).Select(id => idMap[id]).ToArray();
            for (var i = 1; i + 1 < face.Length && indices.Count / 3 < MaxTriangles; i++)
                indices.AddRange([face[0], face[i], face[i + 1]]);
        }
        var warning = indices.Count == 0
            ? "STEP B-Rep прочитан как габаритный preview. Точные NURBS/булевы операции требуют OpenCascade."
            : "Faceted STEP preview; NURBS-поверхности требуют OpenCascade.";
        var value = CreateImported(path, "STEP", vertices, indices, warning);
        if (indices.Count == 0) AddBoundsBox(value);
        return value;
    }

    private static AssemblySceneObject CreateImported(string path, string format, List<ScenePoint3D> vertices,
        List<int> indices, string warning)
    {
        var minX = vertices.Min(x => x.X); var maxX = vertices.Max(x => x.X);
        var minY = vertices.Min(x => x.Y); var maxY = vertices.Max(x => x.Y);
        var minZ = vertices.Min(x => x.Z); var maxZ = vertices.Max(x => x.Z);
        var centerX = (minX + maxX) / 2; var centerY = (minY + maxY) / 2; var centerZ = (minZ + maxZ) / 2;
        foreach (var point in vertices)
        {
            point.X -= centerX;
            point.Y -= centerY;
            point.Z -= centerZ;
        }
        return new AssemblySceneObject
        {
            Name = Path.GetFileNameWithoutExtension(path),
            Kind = ScenePrimitiveKind.ImportedMesh,
            SourcePath = Path.GetFullPath(path),
            SourceFormat = format,
            ImportWarning = warning,
            Vertices = vertices,
            TriangleIndices = indices,
            SizeX = Math.Max(.001, maxX - minX),
            SizeY = Math.Max(.001, maxY - minY),
            SizeZ = Math.Max(.001, maxZ - minZ),
            Z = Math.Max(.001, maxZ - minZ) / 2,
            ColorHex = "#7898A8"
        };
    }

    private static void AddBoundsBox(AssemblySceneObject value)
    {
        value.Vertices =
        [
            new(-value.SizeX/2,-value.SizeY/2,-value.SizeZ/2), new(value.SizeX/2,-value.SizeY/2,-value.SizeZ/2),
            new(value.SizeX/2,value.SizeY/2,-value.SizeZ/2), new(-value.SizeX/2,value.SizeY/2,-value.SizeZ/2),
            new(-value.SizeX/2,-value.SizeY/2,value.SizeZ/2), new(value.SizeX/2,-value.SizeY/2,value.SizeZ/2),
            new(value.SizeX/2,value.SizeY/2,value.SizeZ/2), new(-value.SizeX/2,value.SizeY/2,value.SizeZ/2)
        ];
        value.TriangleIndices =
        [
            0,2,1,0,3,2,4,5,6,4,6,7,0,1,5,0,5,4,1,2,6,1,6,5,
            2,3,7,2,7,6,3,0,4,3,4,7
        ];
    }

    private static int ParseObjIndex(string token, int vertexCount)
    {
        var value = token.Split('/')[0];
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index)) return -1;
        index = index < 0 ? vertexCount + index : index - 1;
        return index >= 0 && index < vertexCount ? index : -1;
    }

    private static bool Try(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string PrimitiveName(ScenePrimitiveKind kind) => kind switch
    {
        ScenePrimitiveKind.Cylinder => "Цилиндр",
        ScenePrimitiveKind.Sphere => "Сфера",
        _ => "Куб"
    };
}
