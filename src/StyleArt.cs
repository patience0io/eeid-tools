using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Eeid;

// Backgrounds for each style at 1920 x 1080. Some are drawn from the brand's own colors, others are
// images stored with the app. Interest stays at the edges because the sign-in box covers the middle.
internal static class StyleArt
{
    internal const int Width=1920,Height=1080;
    static Color C(string hex,double alpha=1){var c=(Color)ColorConverter.ConvertFromString(hex);c.A=(byte)Math.Round(255*alpha);return c;}
    static Brush B(string hex,double alpha=1)=>new SolidColorBrush(C(hex,alpha));
    static Brush Fade(Point from,Point to,params (string hex,double at)[] stops)=>
        new LinearGradientBrush(new GradientStopCollection(stops.Select(s=>new GradientStop(C(s.hex),s.at))),from,to){MappingMode=BrushMappingMode.Absolute};
    static Rect All=>new(0,0,Width,Height);

    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,BrandPhoto?> photos=new();

    // The stored image for a style, already cropped and under Entra's 300 KB limit. Null when the style is drawn.
    internal static BrandPhoto? Photo(string style,bool dark)=>photos.GetOrAdd($"Modern.{style}-{(dark?"dark":"light")}.jpg",name=>{
        using var source=System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if(source==null)return null;
        using var copy=new System.IO.MemoryStream();
        source.CopyTo(copy);
        return BrandPhoto.Stored(copy.ToArray());
    });

    internal static DrawingVisual Paint(ModernTheme theme,bool dark)
    {
        var root=new DrawingVisual();
        switch(theme.Kit.Style)
        {
            case "minimal":Minimal(root,theme,dark);break;
            case "aurora":Aurora(root,theme);break;
            default:Waves(root,theme,dark);break;
        }
        return root;
    }

    static void Layer(DrawingVisual root,Action<DrawingContext> paint,double blur=0,double opacity=1)
    {
        var visual=new DrawingVisual{Opacity=opacity};
        if(blur>0)visual.Effect=new BlurEffect{Radius=blur,RenderingBias=RenderingBias.Quality};
        using(var dc=visual.RenderOpen())paint(dc);
        root.Children.Add(visual);
    }

    // Fine grain removes banding from large gradients and gives paper and concrete some texture.
    static readonly System.Collections.Concurrent.ConcurrentDictionary<double,BitmapSource> grain=new();
    static void Grain(DrawingVisual root,double strength)
    {
        var tile=grain.GetOrAdd(strength,Noise);
        Layer(root,dc=>dc.DrawRectangle(new ImageBrush(tile){TileMode=TileMode.Tile,ViewportUnits=BrushMappingMode.Absolute,Viewport=new(0,0,512,512)},null,All));
    }

    static BitmapSource Noise(double strength)
    {
        const int size=512;
        var random=new Random(11);
        var pixels=new byte[size*size*4];
        for(int i=0;i<pixels.Length;i+=4)
        {
            double value=random.NextDouble()+random.NextDouble()-1;
            byte alpha=(byte)(Math.Abs(value)*strength*255),tone=(byte)(value>0?alpha:0);
            pixels[i]=pixels[i+1]=pixels[i+2]=tone;pixels[i+3]=alpha;
        }
        var tile=BitmapSource.Create(size,size,96,96,PixelFormats.Pbgra32,null,pixels,size*4);
        tile.Freeze();
        return tile;
    }

    static void Waves(DrawingVisual root,ModernTheme t,bool dark)
    {
        string start=dark?Shade.Mix(t.PanelStart,"#000000",.35):t.PanelStart,mid=dark?Shade.Mix(t.PanelMid,"#000000",.4):t.PanelMid,end=dark?Shade.Mix(t.PanelEnd,"#000000",.45):t.PanelEnd;
        Layer(root,dc=>{
            dc.DrawRectangle(Fade(new(0,0),new(Width,Height),(start,0),(mid,.52),(end,1)),null,All);
            foreach(var (color,path) in new[]{
                ("#0DFFFFFF","M0,640 C340,480 620,540 960,670 S1610,830 1920,640 L1920,1080 0,1080Z"),
                ("#0FFFFFFF","M0,800 C290,690 620,670 960,800 S1630,900 1920,770 L1920,1080 0,1080Z"),
                ("#47000000","M0,940 C360,830 650,860 985,940 S1610,1020 1920,910 L1920,1080 0,1080Z")})
                dc.DrawGeometry(new SolidColorBrush((Color)ColorConverter.ConvertFromString(color)),null,Geometry.Parse(path));
        });
        Grain(root,.012);
    }

    // One soft gradient and nothing else.
    static void Minimal(DrawingVisual root,ModernTheme t,bool dark)
    {
        string from=dark?t.DarkPage:t.LightPage,to=dark?Shade.At(t.Kit.PanelEnd,.026,.4):Shade.Mix(t.LightPage,t.Kit.PanelEnd,.2);
        Layer(root,dc=>dc.DrawRectangle(Fade(new(480,0),new(1440,Height),(from,0),(to,1)),null,All));
        Grain(root,.008);
    }

    static void Aurora(DrawingVisual root,ModernTheme t)
    {
        string night=Shade.At(t.Kit.PanelStart,.0045,.62),blue=Shade.At(t.Kit.PanelEnd,.30,.9),violet=Shade.At(t.Kit.Button,.20,.85);
        Layer(root,dc=>{
            dc.DrawRectangle(Fade(new(0,0),new(Width,Height),(Shade.Mix(night,"#000000",.25),0),(night,.6),(Shade.At(t.Kit.PanelStart,.011,.7),1)),null,All);
            dc.DrawRectangle(new RadialGradientBrush(C(violet,.42),C(violet,0)){Center=new(.02,1.02),GradientOrigin=new(.02,1.02),RadiusX=.42,RadiusY=.6},null,All);
            dc.DrawRectangle(new RadialGradientBrush(C(blue,.30),C(blue,0)){Center=new(1.02,.18),GradientOrigin=new(1.02,.18),RadiusX=.42,RadiusY=.75},null,All);
        });
        Geometry Line(double shift)
        {
            var line=new StreamGeometry();
            using var g=line.Open();
            for(int x=-60;x<=Width+60;x+=12)
            {
                double f=(x+60)/(Width+120d);
                var p=new Point(x,1010-760/(1+Math.Exp(-9*(f-.80)))-95*Math.Sin(f*Math.PI*1.15)-shift*(.25+1.5*f*f)-26*Math.Sin(f*7+shift*.012));
                if(x==-60)g.BeginFigure(p,false,false);else g.LineTo(p,true,true);
            }
            return line;
        }
        Brush Glow(double alpha)=>new LinearGradientBrush(new GradientStopCollection{new(C(violet,0),0),new(C(violet,alpha),.22),new(C(violet,alpha*.8),.55),new(C(blue,alpha),.86),new(C(blue,alpha*.5),1)},new(0,0),new(Width,0)){MappingMode=BrushMappingMode.Absolute};
        Layer(root,dc=>dc.DrawGeometry(null,new Pen(Glow(.55),70),Line(0)),110);
        Layer(root,dc=>dc.DrawGeometry(null,new Pen(Glow(.8),14),Line(0)),26);
        Layer(root,dc=>{
            for(int i=1;i<30;i++)dc.DrawGeometry(null,new Pen(Glow(.30*(1-i/30d)),1.3),Line(i*9));
            dc.DrawGeometry(null,new Pen(Glow(1),3.2),Line(0));
        });
        Layer(root,dc=>dc.DrawGeometry(null,new Pen(new LinearGradientBrush(new GradientStopCollection{new(C("#FFFFFF",0),.35),new(C("#FFFFFF",.75),.8),new(C("#FFFFFF",0),1)},new(0,0),new(Width,0)){MappingMode=BrushMappingMode.Absolute},1.3),Line(0)));
        Grain(root,.014);
    }
}
