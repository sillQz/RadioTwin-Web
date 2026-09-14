using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using RadioTwin.Services;

namespace RadioTwin.Avalonia.Controls;

public sealed class WaveformPlot : Control
{
    private IReadOnlyList<NgSpiceSeries> _series = [];
    private static readonly IBrush[] Colors = [Brush.Parse("#42D9B7"),Brush.Parse("#5FB9D4"),Brush.Parse("#F0B35A"),Brush.Parse("#E077D1"),Brush.Parse("#FF6577")];

    public void SetSeries(IReadOnlyList<NgSpiceSeries> series)
    {
        _series=series.Where(item=>item.Values.Count>0).Take(5).ToList();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);context.FillRectangle(Brush.Parse("#071019"),Bounds);
        var plot=new Rect(32,18,Math.Max(1,Bounds.Width-48),Math.Max(1,Bounds.Height-42));
        var gridPen=new Pen(Brush.Parse("#1B3044"),1);
        for(var i=0;i<=5;i++){var x=plot.X+plot.Width*i/5;var y=plot.Y+plot.Height*i/5;context.DrawLine(gridPen,new Point(x,plot.Y),new Point(x,plot.Bottom));context.DrawLine(gridPen,new Point(plot.X,y),new Point(plot.Right,y));}
        if(_series.Count==0)return;
        var values=_series.SelectMany(item=>item.Values.Where(double.IsFinite)).ToList();if(values.Count==0)return;
        var min=values.Min();var max=values.Max();if(Math.Abs(max-min)<1e-15){min-=1;max+=1;}
        for(var index=0;index<_series.Count;index++)
        {
            var points=_series[index].Values; if(points.Count<2)continue;var geometry=new StreamGeometry();
            using(var stream=geometry.Open())
            {
                for(var i=0;i<points.Count;i++){var x=plot.X+plot.Width*i/Math.Max(1,points.Count-1);var y=plot.Bottom-(points[i]-min)/(max-min)*plot.Height;if(i==0)stream.BeginFigure(new Point(x,y),false);else stream.LineTo(new Point(x,y));}stream.EndFigure(false);
            }
            context.DrawGeometry(null,new Pen(Colors[index%Colors.Length],1.8),geometry);
        }
    }
}
