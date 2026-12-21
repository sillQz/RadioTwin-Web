using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace RadioTwin.Avalonia.Controls;

internal readonly record struct RasterTriangle(Point A,Point B,Point C,double Za,double Zb,double Zc,Color Color);

/// <summary>Orthographic software depth buffer; opaque surfaces occlude per pixel, transparent surfaces blend behind them.</summary>
internal sealed class AssemblyDepthRenderer : IDisposable
{
    private WriteableBitmap? _bitmap;
    private byte[] _pixels=[];
    private float[] _depth=[];
    private int _width,_height;

    public void Update(int width, int height, IReadOnlyList<RasterTriangle> triangles, double scale)
    {
        if(width<1||height<1)return;
        if(_bitmap is null||_width!=width||_height!=height)
        {
            _bitmap?.Dispose();_width=width;_height=height;
            _bitmap=new(new PixelSize(width,height),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
            _pixels=new byte[width*height*4];_depth=new float[width*height];
        }
        Array.Clear(_pixels);Array.Fill(_depth,float.NegativeInfinity);
        foreach(var triangle in triangles)
            if (triangle.Color.A == 255) Rasterize(triangle, false, scale);
        foreach(var triangle in triangles.Where(t=>t.Color.A>0&&t.Color.A<255).OrderBy(t=>(t.Za+t.Zb+t.Zc)/3))
            Rasterize(triangle,true,scale);
        using(var buffer=_bitmap.Lock())
            for(var y=0;y<height;y++)Marshal.Copy(_pixels,y*width*4,buffer.Address+y*buffer.RowBytes,width*4);
    }

    public void Draw(DrawingContext context, Size size)
    {
        if (_bitmap is not null) context.DrawImage(_bitmap, new Rect(size));
    }

    private void Rasterize(RasterTriangle t,bool blend,double scale)
    {
        if (scale != 1)
            t = t with { A = ToBuffer(t.A), B = ToBuffer(t.B), C = ToBuffer(t.C) };
        Point ToBuffer(Point point) => new(point.X * scale, point.Y * scale);
        var area=Edge(t.A,t.B,t.C.X,t.C.Y);if(!double.IsFinite(area)||Math.Abs(area)<1e-8)return;
        var invArea = 1 / area;
        var minX=Math.Max(0,(int)Math.Floor(Math.Min(t.A.X,Math.Min(t.B.X,t.C.X))));
        var maxX=Math.Min(_width-1,(int)Math.Ceiling(Math.Max(t.A.X,Math.Max(t.B.X,t.C.X))));
        var minY=Math.Max(0,(int)Math.Floor(Math.Min(t.A.Y,Math.Min(t.B.Y,t.C.Y))));
        var maxY=Math.Min(_height-1,(int)Math.Ceiling(Math.Max(t.A.Y,Math.Max(t.B.Y,t.C.Y))));
        var da = (t.C.Y - t.B.Y) * invArea;
        var db = (t.A.Y - t.C.Y) * invArea;
        for(var y=minY;y<=maxY;y++)
        {
            var a = Edge(t.B,t.C,minX+.5,y+.5)*invArea;
            var b = Edge(t.C,t.A,minX+.5,y+.5)*invArea;
            for(var x=minX;x<=maxX;x++,a+=da,b+=db)
            {
            var c=1-a-b;
            if(a<0||b<0||c<0)continue;
            var z=a*t.Za+b*t.Zb+c*t.Zc;var index=y*_width+x;
            if(z<_depth[index]-0.00001)continue;
            var p=index*4;
            if(!blend){_depth[index]=(float)z;_pixels[p]=t.Color.B;_pixels[p+1]=t.Color.G;_pixels[p+2]=t.Color.R;_pixels[p+3]=255;}
            else
            {
                var alpha=t.Color.A/255d;var remain=1-alpha;
                _pixels[p]=(byte)(t.Color.B*alpha+_pixels[p]*remain);
                _pixels[p+1]=(byte)(t.Color.G*alpha+_pixels[p+1]*remain);
                _pixels[p+2]=(byte)(t.Color.R*alpha+_pixels[p+2]*remain);
                _pixels[p+3]=(byte)(t.Color.A+_pixels[p+3]*remain);
            }
            }
        }
    }
    private static double Edge(Point a,Point b,double x,double y)=>(x-a.X)*(b.Y-a.Y)-(y-a.Y)*(b.X-a.X);
    public void Dispose(){_bitmap?.Dispose();_bitmap=null;_pixels=[];_depth=[];}
}
