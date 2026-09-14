using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using RadioTwin.Models;

namespace RadioTwin.Avalonia.Controls;

public sealed class MultiphysicsFieldView : Control
{
    private MultiphysicsField? _field;
    private PcbDocument? _pcb;
    private int _probe = -1;
    private Rect _plot;

    public event EventHandler<string>? ProbeChanged;

    public MultiphysicsFieldView()
    {
        ClipToBounds = true;
        PointerMoved += OnPointerMoved;
        PointerExited += (_, _) => { _probe = -1; InvalidateVisual(); };
    }

    public void SetField(MultiphysicsField? field, PcbDocument? pcb)
    {
        _field = field;
        _pcb = pcb;
        _probe = -1;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brush.Parse("#071019"), Bounds);
        _plot = new Rect(42, 36, Math.Max(1, Bounds.Width - 120), Math.Max(1, Bounds.Height - 72));
        if (_field is null || _field.Values.Length == 0)
        {
            Text(context, "Запустите связанный расчёт, чтобы увидеть физические поля", new Point(28, 28), 14, "#8FA3BA");
            DrawEmptyGrid(context);
            return;
        }

        var min = _field.Minimum;
        var max = _field.Maximum;
        var range = Math.Max(1e-12, max - min);
        var cellWidth = _plot.Width / _field.Columns;
        var cellHeight = _plot.Height / _field.Rows;
        for (var y = 0; y < _field.Rows; y++)
        for (var x = 0; x < _field.Columns; x++)
        {
            var i = y * _field.Columns + x;
            var normalized = Math.Clamp((_field.Values[i] - min) / range, 0, 1);
            context.FillRectangle(new SolidColorBrush(Palette(_field.Kind, normalized)),
                new Rect(_plot.X + x * cellWidth, _plot.Y + y * cellHeight, cellWidth + .6, cellHeight + .6));
        }

        context.DrawRectangle(null, new Pen(Brush.Parse("#7390A8"), 1.2), _plot);
        DrawBoardFeatures(context);
        DrawLegend(context, min, max);
        Text(context, _field.Name.ToUpperInvariant(), new Point(_plot.X, 11), 11, "#DCEBFA", FontWeight.SemiBold);
        Text(context, $"{_field.Columns} × {_field.Rows} узлов", new Point(_plot.Right - 112, 12), 10, "#8FA3BA");

        if (_probe >= 0 && _probe < _field.Values.Length)
        {
            var x = _probe % _field.Columns;
            var y = _probe / _field.Columns;
            var rect = new Rect(_plot.X + x * cellWidth, _plot.Y + y * cellHeight, cellWidth, cellHeight);
            context.DrawRectangle(null, new Pen(Brushes.White, 1.7), rect);
        }
    }

    private void DrawBoardFeatures(DrawingContext context)
    {
        if (_pcb is null || _field is null) return;
        foreach (var footprint in _pcb.Footprints.Where(x => !x.IsOrphaned && x.IsFitted))
        {
            var size = RadioTwin.Services.AssemblyEngineeringService.ComponentSize(footprint);
            var x = _plot.X + footprint.X / Math.Max(.01, _pcb.Width) * _plot.Width;
            var y = _plot.Y + footprint.Y / Math.Max(.01, _pcb.Height) * _plot.Height;
            var w = Math.Max(4, size.X / Math.Max(.01, _pcb.Width) * _plot.Width);
            var h = Math.Max(3, size.Y / Math.Max(.01, _pcb.Height) * _plot.Height);
            context.DrawRectangle(Brush.Parse("#181B2233"), new Pen(Brush.Parse("#D6E5F3AA"), .7),
                new Rect(x - w / 2, y - h / 2, w, h), 1, 1);
        }
    }

    private void DrawLegend(DrawingContext context, double min, double max)
    {
        if (_field is null) return;
        var legend = new Rect(_plot.Right + 24, _plot.Y, 15, _plot.Height);
        const int steps = 80;
        for (var i = 0; i < steps; i++)
        {
            var t = 1 - i / (double)(steps - 1);
            context.FillRectangle(new SolidColorBrush(Palette(_field.Kind, t)),
                new Rect(legend.X, legend.Y + i * legend.Height / steps, legend.Width, legend.Height / steps + 1));
        }
        context.DrawRectangle(null, new Pen(Brush.Parse("#617A90"), 1), legend);
        Text(context, $"{max:F2}", new Point(legend.Right + 7, legend.Y - 6), 9, "#C9D7E5");
        Text(context, $"{(min + max) / 2:F2}", new Point(legend.Right + 7, legend.Center.Y - 7), 9, "#9FB1C3");
        Text(context, $"{min:F2}", new Point(legend.Right + 7, legend.Bottom - 14), 9, "#C9D7E5");
        Text(context, _field.Unit, new Point(legend.Right + 7, legend.Bottom + 7), 9, "#42D9B7", FontWeight.SemiBold);
    }

    private void DrawEmptyGrid(DrawingContext context)
    {
        var pen = new Pen(Brush.Parse("#172A3C"), 1);
        for (var i = 0; i <= 12; i++)
        {
            var x = _plot.X + _plot.Width * i / 12;
            context.DrawLine(pen, new Point(x, _plot.Y), new Point(x, _plot.Bottom));
        }
        for (var i = 0; i <= 8; i++)
        {
            var y = _plot.Y + _plot.Height * i / 8;
            context.DrawLine(pen, new Point(_plot.X, y), new Point(_plot.Right, y));
        }
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_field is null || !_plot.Contains(e.GetPosition(this))) return;
        var point = e.GetPosition(this);
        var x = Math.Clamp((int)((point.X - _plot.X) / _plot.Width * _field.Columns), 0, _field.Columns - 1);
        var y = Math.Clamp((int)((point.Y - _plot.Y) / _plot.Height * _field.Rows), 0, _field.Rows - 1);
        _probe = y * _field.Columns + x;
        var px = _pcb is null ? x : x / (double)Math.Max(1, _field.Columns - 1) * _pcb.Width;
        var py = _pcb is null ? y : y / (double)Math.Max(1, _field.Rows - 1) * _pcb.Height;
        ProbeChanged?.Invoke(this, $"Пробник: X {px:F1} мм · Y {py:F1} мм · {_field.Values[_probe]:F3} {_field.Unit}");
        InvalidateVisual();
    }

    private static Color Palette(MultiphysicsFieldKind kind, double t)
    {
        var stops = kind switch
        {
            MultiphysicsFieldKind.Temperature => new[] { "#193C7A", "#1DB4C8", "#70D36B", "#F1C453", "#F25353" },
            MultiphysicsFieldKind.AirVelocity => new[] { "#111D42", "#245CB8", "#28C7C1", "#D6EF73" },
            MultiphysicsFieldKind.ElectricPotential => new[] { "#36216D", "#6154C9", "#40BCD2", "#F2D36A" },
            MultiphysicsFieldKind.Displacement => new[] { "#17283C", "#3777B7", "#64D1B0", "#FFD36A" },
            MultiphysicsFieldKind.Stress => new[] { "#142E4A", "#2D9AC1", "#F0C65A", "#E8505B" },
            _ => new[] { "#21143D", "#6A32A8", "#D047A7", "#F29A55", "#FFF07A" }
        };
        var scaled = Math.Clamp(t, 0, 1) * (stops.Length - 1);
        var index = Math.Min(stops.Length - 2, (int)scaled);
        var local = scaled - index;
        var a = Color.Parse(stops[index]);
        var b = Color.Parse(stops[index + 1]);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * local), (byte)(a.G + (b.G - a.G) * local), (byte)(a.B + (b.B - a.B) * local));
    }

    private static void Text(DrawingContext context, string value, Point point, double size, string color, FontWeight? weight = null)
    {
        var text = new FormattedText(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Inter", FontStyle.Normal, weight ?? FontWeight.Normal), size, Brush.Parse(color));
        context.DrawText(text, point);
    }
}

public sealed class MultiphysicsConvergenceView : Control
{
    private IReadOnlyList<MultiphysicsCouplingIteration> _points = [];
    public void SetHistory(IReadOnlyList<MultiphysicsCouplingIteration> points) { _points = points; InvalidateVisual(); }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brush.Parse("#09131D"), Bounds);
        var plot = new Rect(34, 12, Math.Max(1, Bounds.Width - 48), Math.Max(1, Bounds.Height - 30));
        var grid = new Pen(Brush.Parse("#1B3044"), 1);
        for (var i = 0; i <= 4; i++)
        {
            var y = plot.Y + plot.Height * i / 4;
            context.DrawLine(grid, new Point(plot.X, y), new Point(plot.Right, y));
        }
        if (_points.Count < 2) return;
        var finite = _points.Select(x => Math.Log10(Math.Max(1e-6, x.GlobalResidual))).ToList();
        var min = Math.Min(-3, finite.Min());
        var max = Math.Max(1, finite.Max());
        var geometry = new StreamGeometry();
        using (var stream = geometry.Open())
        {
            for (var i = 0; i < finite.Count; i++)
            {
                var x = plot.X + plot.Width * i / Math.Max(1, finite.Count - 1);
                var y = plot.Bottom - (finite[i] - min) / Math.Max(1e-9, max - min) * plot.Height;
                if (i == 0) stream.BeginFigure(new Point(x, y), false); else stream.LineTo(new Point(x, y));
            }
            stream.EndFigure(false);
        }
        context.DrawGeometry(null, new Pen(Brush.Parse("#42D9B7"), 2), geometry);
    }
}
