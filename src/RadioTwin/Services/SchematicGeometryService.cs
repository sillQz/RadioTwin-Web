using RadioTwin.Models;

namespace RadioTwin.Services;

public readonly record struct SchematicGeometryPoint(double X, double Y);
public readonly record struct SchematicGeometryBounds(double Width, double Height);

public static class SchematicGeometryService
{
    public static SchematicGeometryBounds Bounds(double width, double height, double rotationDegrees)
    {
        var points = Corners(width, height).Select(p => Rotate(p, width, height, rotationDegrees)).ToList();
        return new(points.Max(p => p.X) - points.Min(p => p.X), points.Max(p => p.Y) - points.Min(p => p.Y));
    }

    public static SchematicGeometryPoint PinPosition(SchematicComponent component, PartPin pin,
        double width, double height)
    {
        var sameSide = component.Part.Pins.Where(x => x.Side == pin.Side).ToList();
        var index = sameSide.FindIndex(x => ReferenceEquals(x, pin));
        if (index < 0) index = sameSide.FindIndex(x => x.Number == pin.Number);
        index = Math.Max(0, index);
        var fraction = (index + 1d) / (Math.Max(1, sameSide.Count) + 1d);
        var local = pin.Side switch
        {
            PinSide.Left => new SchematicGeometryPoint(0, height * fraction),
            PinSide.Right => new SchematicGeometryPoint(width, height * fraction),
            PinSide.Top => new SchematicGeometryPoint(width * fraction, 0),
            _ => new SchematicGeometryPoint(width * fraction, height)
        };
        var rotated = Rotate(local, width, height, component.Rotation);
        var corners = Corners(width, height).Select(p => Rotate(p, width, height, component.Rotation)).ToList();
        var minX = corners.Min(p => p.X);
        var minY = corners.Min(p => p.Y);
        return new(component.X + rotated.X - minX, component.Y + rotated.Y - minY);
    }

    private static IReadOnlyList<SchematicGeometryPoint> Corners(double width, double height) =>
    [
        new(0, 0), new(width, 0), new(width, height), new(0, height)
    ];

    private static SchematicGeometryPoint Rotate(SchematicGeometryPoint point, double width, double height,
        double rotationDegrees)
    {
        var angle = rotationDegrees * Math.PI / 180d;
        var cos = Math.Cos(angle);
        var sin = Math.Sin(angle);
        var dx = point.X - width / 2d;
        var dy = point.Y - height / 2d;
        return new(width / 2d + dx * cos - dy * sin, height / 2d + dx * sin + dy * cos);
    }
}
