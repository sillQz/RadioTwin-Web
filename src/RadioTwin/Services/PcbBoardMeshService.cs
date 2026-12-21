using RadioTwin.Models;

namespace RadioTwin.Services;

public static class PcbBoardMeshService
{
    private sealed record Cut(double Left, double Right, IReadOnlyList<PcbPoint> Points);
    private readonly record struct Edge(PcbPoint A, PcbPoint B)
    {
        public double Y(double x) => A.Y + (B.Y - A.Y) * (x - A.X) / (B.X - A.X);
    }

    public static AssemblySceneObject Substrate(PcbDocument pcb, double x, double y, double z)
    {
        var holes = PcbFabricationService.Holes(pcb).Where(h =>
            double.IsFinite(h.X) && double.IsFinite(h.Y) &&
            h.X - h.Diameter / 2 >= 0 && h.X + h.Diameter / 2 <= pcb.Width &&
            h.Y - h.Diameter / 2 >= 0 && h.Y + h.Diameter / 2 <= pcb.Height)
            .Select(h => (h, contour: PcbFabricationService.Outline(new(h.X, h.Y, h.Diameter, h.Diameter, 0, true), 16)))
            .ToList();
        var board = Mesh("PCB", "#706A3E", pcb, x, y, z);
        var half = pcb.Thickness / 2;
        var contours = holes.Select(h => h.contour).ToArray();
        Surface(board, pcb, contours, half, "#7D7750");
        Surface(board, pcb, contours, -half, "#7D7750", true);
        Walls(board, pcb, [new(0, 0), new(pcb.Width, 0), new(pcb.Width, pcb.Height), new(0, pcb.Height)],
            half, "#AC9360");
        foreach (var (hole, contour) in holes)
            Walls(board, pcb, contour, half, hole.Plated ? "#BD9B57" : "#8A704A", true);
        return board;
    }

    public static AssemblySceneObject Mask(PcbDocument pcb, string side, double x, double y, double z)
    {
        var board = Mesh(side, "#20764F", pcb, x, y, z);
        var bottom = side == "B.Mask";
        var height = (bottom ? -1 : 1) * (pcb.Thickness / 2 + .009);
        var openings = PcbFabricationService.MaskOpenings(pcb, side)
            .Select(o => PcbFabricationService.Outline(o, 12)).ToArray();
        Surface(board, pcb, openings, height, bottom ? "#246E50" : "#237C50", bottom);
        return board;
    }

    private static AssemblySceneObject Mesh(string name, string color, PcbDocument pcb, double x, double y, double z) => new()
    {
        Name = name, ColorHex = color, Kind = ScenePrimitiveKind.ImportedMesh, X = x, Y = y, Z = z,
        SizeX = pcb.Width, SizeY = pcb.Height, SizeZ = pcb.Thickness, IsLocked = true
    };

    // Decompose the board face into X strips at contour vertices. Overlapping cuts are unioned per strip.
    private static void Surface(AssemblySceneObject mesh, PcbDocument pcb,
        IEnumerable<IReadOnlyList<PcbPoint>> contours, double z, string color, bool reverse = false)
    {
        var cuts = contours.Where(p => p.Count >= 3 && p.All(v => double.IsFinite(v.X) && double.IsFinite(v.Y)))
            .Select(p => new Cut(p.Min(v => v.X), p.Max(v => v.X), p))
            .Where(c => double.IsFinite(c.Left) && double.IsFinite(c.Right) && c.Right > 0 && c.Left < pcb.Width)
            .OrderBy(c => c.Left).ToList();
        var breaks = cuts.SelectMany(c => c.Points.Select(p => Math.Clamp(p.X, 0, pcb.Width)))
            .Concat([0, pcb.Width]).Distinct().Order().ToArray();
        var active = new List<Cut>();
        var next = 0;
        var baseEdge = new Edge(new(0, 0), new(pcb.Width, 0));
        var topEdge = new Edge(new(0, pcb.Height), new(pcb.Width, pcb.Height));
        for (var i = 1; i < breaks.Length; i++)
        {
            double left = breaks[i - 1], right = breaks[i], middle = (left + right) / 2;
            if (right - left < 1e-8) continue;
            while (next < cuts.Count && cuts[next].Left < middle) active.Add(cuts[next++]);
            active.RemoveAll(c => c.Right <= middle);
            var intervals = new List<(Edge Low, Edge High)>();
            foreach (var cut in active)
            {
                var hits = new List<Edge>(2);
                for (var j = 0; j < cut.Points.Count; j++)
                {
                    var a = cut.Points[j];
                    var b = cut.Points[(j + 1) % cut.Points.Count];
                    if (Math.Min(a.X, b.X) < middle && Math.Max(a.X, b.X) > middle) hits.Add(new(a, b));
                }
                if (hits.Count != 2) continue;
                var (low, high) = hits[0].Y(middle) < hits[1].Y(middle) ? (hits[0], hits[1]) : (hits[1], hits[0]);
                if (high.Y(middle) > 0 && low.Y(middle) < pcb.Height) intervals.Add((low, high));
            }
            var floor = baseEdge;
            foreach (var (low, high) in intervals.OrderBy(v => v.Low.Y(middle)))
            {
                if (low.Y(middle) > floor.Y(middle)) Strip(floor, low);
                if (high.Y(middle) > floor.Y(middle)) floor = high;
            }
            if (floor.Y(middle) < pcb.Height) Strip(floor, topEdge);

            void Strip(Edge low, Edge high)
            {
                double ClampY(double value) => Math.Clamp(value, 0, pcb.Height);
                var a = ClampY(low.Y(left)); var b = ClampY(low.Y(right));
                var c = Math.Max(b, ClampY(high.Y(right))); var d = Math.Max(a, ClampY(high.Y(left)));
                Quad(mesh, pcb, new(left, a, z), new(right, b, z), new(right, c, z), new(left, d, z), color, reverse);
            }
        }
    }

    private static void Walls(AssemblySceneObject mesh, PcbDocument pcb, IReadOnlyList<PcbPoint> contour,
        double half, string color, bool reverse = false)
    {
        for (var i = 0; i < contour.Count; i++)
        {
            var a = contour[i]; var b = contour[(i + 1) % contour.Count];
            Quad(mesh, pcb, new(a.X, a.Y, -half), new(b.X, b.Y, -half),
                new(b.X, b.Y, half), new(a.X, a.Y, half), color, reverse);
        }
    }

    private static void Quad(AssemblySceneObject mesh, PcbDocument pcb, ScenePoint3D a, ScenePoint3D b,
        ScenePoint3D c, ScenePoint3D d, string color, bool reverse)
    {
        var index = mesh.Vertices.Count;
        foreach (var p in new[] { a, b, c, d })
            mesh.Vertices.Add(new(p.X - pcb.Width / 2, p.Y - pcb.Height / 2, p.Z));
        mesh.TriangleIndices.AddRange(reverse
            ? [index, index + 2, index + 1, index, index + 3, index + 2]
            : [index, index + 1, index + 2, index, index + 2, index + 3]);
        mesh.TriangleColors.Add(color);
        mesh.TriangleColors.Add(color);
    }
}
