using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using System.Globalization;
using RadioTwin.Models;
using RadioTwin.Services;

namespace RadioTwin.Avalonia.Controls;

public enum SceneTransformTool { Select, Move, Rotate, Scale }

public sealed class AssemblyViewport : Control
{
    private readonly AssemblyDepthRenderer _depthRenderer=new();
    private PcbDocument? _pcb;
    private Assembly3DDocument? _assembly;
    private AssemblyTestResult? _result;
    private readonly List<(Rect Bounds, AssemblySceneObject Object)> _hitRegions = [];
    private Point _last;
    private Point _dragStart;
    private bool _dragging;
    private string _interaction = "";
    private double _yaw = -28, _pitch = 52, _zoom = 1, _panX, _panY;
    private double _startX, _startY, _startZ, _startRx, _startRy, _startRz;
    private double _startSx, _startSy, _startSz;
    private string _visualMode = "Realistic";
    private SceneTransformTool _tool = SceneTransformTool.Select;
    private double _lastScale = 1;

    public event EventHandler<string?>? SelectionChanged;
    public event EventHandler? SceneChanged;

    public AssemblyViewport()
    {
        DetachedFromVisualTree += (_,_)=>_depthRenderer.Dispose();
        ClipToBounds = true;
        Focusable = true;
        PointerPressed += OnPointerPressed;
        PointerReleased += OnPointerReleased;
        PointerMoved += OnPointerMoved;
        PointerWheelChanged += (_, e) =>
        {
            _zoom = Math.Clamp(_zoom * Math.Pow(1.12, e.Delta.Y), .15, 8);
            InvalidateVisual();
            e.Handled = true;
        };
        DoubleTapped += (_, _) => FrameSelection();
        KeyDown += OnKeyDown;
    }

    public SceneTransformTool Tool => _tool;
    public string? SelectedObjectId => _assembly?.SelectedSceneObjectId;

    public void SetScene(PcbDocument pcb, Assembly3DDocument assembly, AssemblyTestResult? result = null)
    {
        _pcb = pcb;
        _assembly = assembly;
        _result = result;
        _visualMode = assembly.VisualMode;
        InvalidateVisual();
    }

    public void SetVisualMode(string mode) { _visualMode = mode; InvalidateVisual(); }
    public void SetTool(SceneTransformTool tool) { _tool = tool; InvalidateVisual(); }

    public void SelectObject(string? id)
    {
        if (_assembly is null) return;
        _assembly.SelectedSceneObjectId = id ?? "";
        SelectionChanged?.Invoke(this, id);
        InvalidateVisual();
    }

    public void ResetView()
    {
        _yaw = -28;
        _pitch = 52;
        _zoom = 1;
        _panX = _panY = 0;
        if (_assembly is not null) _assembly.CameraPreset = ViewportCameraPreset.Perspective;
        InvalidateVisual();
    }

    public void SetCameraPreset(ViewportCameraPreset preset)
    {
        if (_assembly is not null) _assembly.CameraPreset = preset;
        (_yaw, _pitch) = preset switch
        {
            ViewportCameraPreset.Front => (0, 90),
            ViewportCameraPreset.Back => (180, 90),
            ViewportCameraPreset.Left => (-90, 90),
            ViewportCameraPreset.Right => (90, 90),
            ViewportCameraPreset.Top => (0, 0),
            ViewportCameraPreset.Bottom => (0, 180),
            _ => (-28, 52)
        };
        InvalidateVisual();
    }

    public void FrameSelection()
    {
        if (_assembly is null) return;
        var selected = _assembly.SceneObjects.FirstOrDefault(x => x.Id == _assembly.SelectedSceneObjectId);
        if (selected is null) { ResetView(); return; }
        var largest = Math.Max(selected.SizeX * selected.ScaleX,
            Math.Max(selected.SizeY * selected.ScaleY, selected.SizeZ * selected.ScaleZ));
        _zoom = Math.Clamp(95 / Math.Max(1, largest), .35, 5);
        _panX = -selected.X * _lastScale;
        _panY = selected.Y * _lastScale;
        InvalidateVisual();
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Focus();
        var point = e.GetPosition(this);
        var properties = e.GetCurrentPoint(this).Properties;
        _last = _dragStart = point;
        _dragging = true;

        if (properties.IsMiddleButtonPressed || e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            _interaction = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "pan" : "orbit";
        else if (properties.IsRightButtonPressed)
            _interaction = "pan";
        else
        {
            var hit = _hitRegions.LastOrDefault(x => x.Bounds.Contains(point)).Object;
            SelectObject(hit?.Id);
            if (hit is not null && !hit.IsLocked)
            {
                _interaction = _tool switch
                {
                    SceneTransformTool.Move => "move",
                    SceneTransformTool.Rotate => "rotate",
                    SceneTransformTool.Scale => "scale",
                    _ => ""
                };
                CaptureStart(hit);
            }
            else _interaction = "";
        }
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        var changed = _interaction is "move" or "rotate" or "scale";
        _dragging = false;
        _interaction = "";
        e.Pointer.Capture(null);
        if (changed) SceneChanged?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging) return;
        var point = e.GetPosition(this);
        var dx = point.X - _last.X;
        var dy = point.Y - _last.Y;
        if (_interaction == "orbit")
        {
            _yaw += dx * .42;
            _pitch = Math.Clamp(_pitch + dy * .32, -179, 179);
        }
        else if (_interaction == "pan")
        {
            _panX += dx;
            _panY += dy;
        }
        else if (_assembly?.SceneObjects.FirstOrDefault(x => x.Id == _assembly.SelectedSceneObjectId) is { } value)
        {
            var totalX = point.X - _dragStart.X;
            var totalY = point.Y - _dragStart.Y;
            if (_interaction == "move")
            {
                value.X = _startX + totalX / Math.Max(.05, _lastScale);
                value.Y = _startY - totalY / Math.Max(.05, _lastScale);
            }
            else if (_interaction == "rotate")
            {
                value.RotationZ = _startRz + totalX * .55;
                value.RotationX = _startRx + totalY * .35;
                value.RotationY = _startRy;
            }
            else if (_interaction == "scale")
            {
                var factor = Math.Clamp(Math.Exp((totalX - totalY) * .008), .02, 50);
                value.ScaleX = _startSx * factor;
                value.ScaleY = _startSy * factor;
                value.ScaleZ = _startSz * factor;
            }
        }
        _last = point;
        InvalidateVisual();
        e.Handled = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.G) SetTool(SceneTransformTool.Move);
        else if (e.Key == Key.R) SetTool(SceneTransformTool.Rotate);
        else if (e.Key == Key.S) SetTool(SceneTransformTool.Scale);
        else if (e.Key == Key.Q) SetTool(SceneTransformTool.Select);
        else if (e.Key is Key.NumPad1) SetCameraPreset(ViewportCameraPreset.Front);
        else if (e.Key is Key.NumPad3) SetCameraPreset(ViewportCameraPreset.Right);
        else if (e.Key is Key.NumPad7) SetCameraPreset(ViewportCameraPreset.Top);
        else return;
        e.Handled = true;
    }

    private void CaptureStart(AssemblySceneObject value)
    {
        _startX = value.X; _startY = value.Y; _startZ = value.Z;
        _startRx = value.RotationX; _startRy = value.RotationY; _startRz = value.RotationZ;
        _startSx = value.ScaleX; _startSy = value.ScaleY; _startSz = value.ScaleZ;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(Brush.Parse("#050B11"), new Rect(Bounds.Size));
        DrawBackdrop(context);
        _hitRegions.Clear();
        if (_pcb is null || _assembly is null) return;

        var enclosure = _assembly.Enclosure;
        var sceneExtent = _assembly.SceneObjects.Where(x => x.IsVisible)
            .Select(x => Math.Max(Math.Abs(x.X) + x.SizeX * x.ScaleX / 2,
                Math.Max(Math.Abs(x.Y) + x.SizeY * x.ScaleY / 2, Math.Abs(x.Z) + x.SizeZ * x.ScaleZ / 2)))
            .DefaultIfEmpty(0).Max();
        var modelWidth = Math.Max(Math.Max(enclosure.Width, _pcb.Width), sceneExtent * 2) * 1.55;
        var modelDepth = Math.Max(Math.Max(enclosure.Depth, _pcb.Height), sceneExtent * 2) * 1.75;
        var scale = Math.Min(Bounds.Width / Math.Max(120, modelWidth),
            Bounds.Height / Math.Max(95, modelDepth)) * _zoom;
        _lastScale = scale;

        Point Project(double x, double y, double z)
        {
            var camera = Camera(x, y, z);
            return new Point(Bounds.Width / 2 + camera.X * scale + _panX,
                Bounds.Height / 2 + camera.Y * scale + enclosure.Height * .18 * scale + _panY);
        }

        if (_assembly.ShowGrid) DrawFloor(context, Project, Math.Max(enclosure.Width, sceneExtent * 2),
            Math.Max(enclosure.Depth, sceneExtent * 2));
        DrawUnifiedAssembly(context, Project);
        if(_assembly.ShowEnclosure)DrawCutouts(context,Project,enclosure,_assembly.Cutouts);
        if (_assembly.ShowAxes) DrawAxes(context, Project);
        DrawOverlay(context);
    }

    private void DrawUnifiedAssembly(DrawingContext context,Func<double,double,double,Point> project)
    {
        if(_pcb is null||_assembly is null)return;
        var objects=AssemblyGeometryService.Objects(_pcb,_assembly)
            .Where(v=>_assembly.ShowEnclosure || (!v.Name.StartsWith("Enclosure ")&&!v.ReplacesParametricEnclosure&&v.Role!=SceneObjectRole.Enclosure)).ToList();
        var triangles=new List<RasterTriangle>();
        var wire=_assembly.ShadingMode==ViewportShadingMode.Wireframe;
        var thermal=_assembly.ShadingMode==ViewportShadingMode.Thermal;
        foreach(var value in objects)
        {
            var selected=value.Id==_assembly.SelectedSceneObjectId;
            var mesh=SceneGeometryService.Mesh(value);
            var vertices=mesh.Vertices.Select(p=>SceneGeometryService.Transform(value,p)).ToArray();
            var temperature=_assembly.LastMultiphysicsResult?.Components.FirstOrDefault(c=>c.FootprintId==value.LinkedFootprintId)?.TemperatureC
                ?? _result?.Components.FirstOrDefault(c=>c.FootprintId==value.LinkedFootprintId)?.TemperatureC;
            for(var i=0;i+2<mesh.Indices.Count;i+=3)
            {
                var ia=mesh.Indices[i];var ib=mesh.Indices[i+1];var ic=mesh.Indices[i+2];
                if(ia<0||ib<0||ic<0||ia>=vertices.Length||ib>=vertices.Length||ic>=vertices.Length)continue;
                var a=vertices[ia];var b=vertices[ib];var c=vertices[ic];
                var nx=(b.Y-a.Y)*(c.Z-a.Z)-(b.Z-a.Z)*(c.Y-a.Y);
                var ny=(b.Z-a.Z)*(c.X-a.X)-(b.X-a.X)*(c.Z-a.Z);
                var nz=(b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X);
                var normal=Math.Sqrt(nx*nx+ny*ny+nz*nz); if(normal<1e-10)continue;
                var color=TryColor(value.TriangleColors.Count>i/3?value.TriangleColors[i/3]:value.ColorHex,Color.Parse("#7898A8"));
                if(_assembly.ShadingMode==ViewportShadingMode.Solid)color=Color.Parse("#91A4B2");
                if(thermal&&temperature is not null)
                {var t=Math.Clamp((temperature.Value-25)/100,0,1);color=Color.FromRgb((byte)(40+215*t),(byte)(185-135*t),(byte)(210-170*t));}
                var light=.43+.57*Math.Abs((nx*.25-ny*.45+nz*.86)/normal);
                color=Color.FromArgb((byte)Math.Clamp(value.Opacity*255,0,255),(byte)Math.Clamp(color.R*light,0,255),(byte)Math.Clamp(color.G*light,0,255),(byte)Math.Clamp(color.B*light,0,255));
                triangles.Add(new(project(a.X,a.Y,a.Z),project(b.X,b.Y,b.Z),project(c.X,c.Y,c.Z),
                    Camera(a.X,a.Y,a.Z).Depth,Camera(b.X,b.Y,b.Z).Depth,Camera(c.X,c.Y,c.Z).Depth,color));
            }
        }
        if(wire)foreach(var t in triangles)
            DrawFace(context,[t.A,t.B,t.C],Brushes.Transparent,Brush.Parse("#8BA5B2"),.7);
        else _depthRenderer.Render(context,(int)Math.Ceiling(Bounds.Width),(int)Math.Ceiling(Bounds.Height),triangles);
        foreach(var value in objects.Where(o=>_assembly.SceneObjects.Contains(o)).OrderBy(o=>Camera(o.X,o.Y,o.Z).Depth))
        {
            var bounds=ObjectBounds(project,value);_hitRegions.Add((bounds.Inflate(3),value));
            if(value.Id==_assembly.SelectedSceneObjectId)
            {
                context.DrawRectangle(null,new Pen(Brush.Parse("#FFB84D"),1.5,dashStyle:DashStyle.Dash),bounds.Inflate(3));
                if(!value.IsLocked)DrawGizmo(context,project,value);
            }
            if(_assembly.ShowComponentLabels&&!string.IsNullOrEmpty(value.LinkedFootprintId))
            {
                var reference=_pcb.Footprints.FirstOrDefault(f=>f.Id==value.LinkedFootprintId)?.Reference??"";
                var label=new FormattedText(reference,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,Typeface.Default,10,Brush.Parse("#D9E4DB"));
                context.DrawText(label,new Point(bounds.Center.X-label.Width/2,bounds.Top-13));
            }
        }
    }
    private (double X, double Y, double Depth) Camera(double x, double y, double z)
    {
        var yaw = _yaw * Math.PI / 180;
        var pitch = _pitch * Math.PI / 180;
        var xr = x * Math.Cos(yaw) - y * Math.Sin(yaw);
        var yr = x * Math.Sin(yaw) + y * Math.Cos(yaw);
        var yp = yr * Math.Cos(pitch) - z * Math.Sin(pitch);
        var depth = yr * Math.Sin(pitch) + z * Math.Cos(pitch);
        return (xr, yp, depth);
    }

    private static Rect ObjectBounds(Func<double, double, double, Point> project, AssemblySceneObject value)
    {
        var source=value.Kind==ScenePrimitiveKind.ImportedMesh&&value.Vertices.Count>0
            ? value.Vertices
            : SceneGeometryService.Mesh(value).Vertices;
        IEnumerable<ScenePoint3D> points=source
            .Where((_,i)=>i%Math.Max(1,source.Count/2000)==0).Select(x=>SceneGeometryService.Transform(value,x));
        var projected = points.Select(x => project(x.X, x.Y, x.Z)).ToList();
        if (projected.Count == 0) return new Rect();
        var minX = projected.Min(x => x.X); var maxX = projected.Max(x => x.X);
        var minY = projected.Min(x => x.Y); var maxY = projected.Max(x => x.Y);
        return new Rect(minX, minY, Math.Max(2, maxX - minX), Math.Max(2, maxY - minY));
    }

    private void DrawGizmo(DrawingContext context, Func<double, double, double, Point> project,
        AssemblySceneObject value)
    {
        var origin = project(value.X, value.Y, value.Z);
        var length = Math.Max(8, Math.Max(value.SizeX, Math.Max(value.SizeY, value.SizeZ)) * .7);
        var x = project(value.X + length, value.Y, value.Z);
        var y = project(value.X, value.Y + length, value.Z);
        var z = project(value.X, value.Y, value.Z + length);
        context.DrawLine(new Pen(Brush.Parse("#F15B6C"), 3), origin, x);
        context.DrawLine(new Pen(Brush.Parse("#4ED69F"), 3), origin, y);
        context.DrawLine(new Pen(Brush.Parse("#4F8DFF"), 3), origin, z);
        context.DrawEllipse(Brush.Parse("#F15B6C"), null, x, 4, 4);
        context.DrawEllipse(Brush.Parse("#4ED69F"), null, y, 4, 4);
        context.DrawEllipse(Brush.Parse("#4F8DFF"), null, z, 4, 4);
    }

    private void DrawOverlay(DrawingContext context)
    {
        var triangles = _assembly?.SceneObjects.Where(x => x.IsVisible).Sum(x => x.TriangleCount) ?? 0;
        var text = new FormattedText(
            $"{_assembly?.CameraPreset}  |  {_assembly?.ShadingMode}  |  objects {_assembly?.SceneObjects.Count ?? 0}  |  tris {triangles:N0}",
            CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface.Default, 11,
            Brush.Parse("#9FB2C4"));
        context.DrawRectangle(Brush.Parse("#B008111A"), null, new Rect(10, 10, text.Width + 20, 27), 5, 5);
        context.DrawText(text, new Point(20, 17));
    }

    private void DrawBackdrop(DrawingContext context)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#0B1620"), 0),
                new GradientStop(Color.Parse("#050A0F"), 1)
            ]
        };
        context.FillRectangle(brush, new Rect(Bounds.Size));
    }

    private static void DrawFloor(DrawingContext context, Func<double, double, double, Point> p,
        double width, double depth)
    {
        var extent = Math.Max(50, Math.Max(width, depth) * .9);
        var step = Math.Max(5, Math.Round(extent / 10 / 5) * 5);
        for (var value = -extent; value <= extent; value += step)
        {
            var major = Math.Abs(value % (step * 5)) < .001;
            var pen = new Pen(new SolidColorBrush(Color.FromArgb(major ? (byte)65 : (byte)28, 100, 140, 160)),
                major ? 1.2 : .7);
            context.DrawLine(pen, p(-extent, value, 0), p(extent, value, 0));
            context.DrawLine(pen, p(value, -extent, 0), p(value, extent, 0));
        }
    }

    private static void DrawCutouts(DrawingContext context, Func<double, double, double, Point> p,
        Enclosure3DSettings box, IEnumerable<EnclosureCutout> cutouts)
    {
        foreach (var cutout in cutouts)
        {
            var width = cutout.Shape == EnclosureCutoutShape.Circle ? cutout.Diameter : cutout.Width;
            var height = cutout.Shape == EnclosureCutoutShape.Circle ? cutout.Diameter : cutout.Height;
            IReadOnlyList<Point> points = cutout.Face switch
            {
                EnclosureFace.Front =>
                [
                    p(cutout.X-width/2,-box.Depth/2-.05,cutout.Z-height/2),
                    p(cutout.X+width/2,-box.Depth/2-.05,cutout.Z-height/2),
                    p(cutout.X+width/2,-box.Depth/2-.05,cutout.Z+height/2),
                    p(cutout.X-width/2,-box.Depth/2-.05,cutout.Z+height/2)
                ],
                EnclosureFace.Back =>
                [
                    p(cutout.X-width/2,box.Depth/2+.05,cutout.Z-height/2),
                    p(cutout.X+width/2,box.Depth/2+.05,cutout.Z-height/2),
                    p(cutout.X+width/2,box.Depth/2+.05,cutout.Z+height/2),
                    p(cutout.X-width/2,box.Depth/2+.05,cutout.Z+height/2)
                ],
                EnclosureFace.Left =>
                [
                    p(-box.Width/2-.05,cutout.X-width/2,cutout.Z-height/2),
                    p(-box.Width/2-.05,cutout.X+width/2,cutout.Z-height/2),
                    p(-box.Width/2-.05,cutout.X+width/2,cutout.Z+height/2),
                    p(-box.Width/2-.05,cutout.X-width/2,cutout.Z+height/2)
                ],
                EnclosureFace.Right =>
                [
                    p(box.Width/2+.05,cutout.X-width/2,cutout.Z-height/2),
                    p(box.Width/2+.05,cutout.X+width/2,cutout.Z-height/2),
                    p(box.Width/2+.05,cutout.X+width/2,cutout.Z+height/2),
                    p(box.Width/2+.05,cutout.X-width/2,cutout.Z+height/2)
                ],
                _ =>
                [
                    p(cutout.X-width/2,-height/2,box.Height+.1),
                    p(cutout.X+width/2,-height/2,box.Height+.1),
                    p(cutout.X+width/2,height/2,box.Height+.1),
                    p(cutout.X-width/2,height/2,box.Height+.1)
                ]
            };
            DrawFace(context, points, new SolidColorBrush(Color.FromArgb(150, 5, 13, 20)),
                Brush.Parse("#65E8C9"), 1.6);
        }
    }

    private static void DrawAxes(DrawingContext context, Func<double, double, double, Point> p)
    {
        var origin = p(0, 0, 0);
        context.DrawLine(new Pen(Brush.Parse("#F15B6C"), 2), origin, p(14, 0, 0));
        context.DrawLine(new Pen(Brush.Parse("#4ED69F"), 2), origin, p(0, 14, 0));
        context.DrawLine(new Pen(Brush.Parse("#4F8DFF"), 2), origin, p(0, 0, 14));
    }

    private static void DrawFace(DrawingContext context, IReadOnlyList<Point> points, IBrush fill,
        IBrush stroke, double width = 1)
    {
        if (points.Count < 3) return;
        var geometry = new StreamGeometry();
        using (var stream = geometry.Open())
        {
            stream.BeginFigure(points[0], true);
            foreach (var point in points.Skip(1)) stream.LineTo(point);
            stream.EndFigure(true);
        }
        context.DrawGeometry(fill, width > 0 ? new Pen(stroke, width) : null, geometry);
    }

    private static Color TryColor(string value, Color fallback)
    {
        try { return Color.Parse(value); }
        catch { return fallback; }
    }
}
