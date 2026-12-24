using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Eeid;

// Text and links a customer sees. The same details fill the theme, the footer and the custom page.
internal sealed record BrandDetails(string Organization,string Help="",string Privacy="",string Terms="")
{
    internal string Initial=>Organization.FirstOrDefault(char.IsLetterOrDigit) is var c && c!=default?char.ToUpperInvariant(c).ToString():"·";
    internal string Issue()
    {
        if(string.IsNullOrWhiteSpace(Organization) || Organization.Length>60 || Organization.Any(char.IsControl))return "Enter an organization name of up to 60 characters.";
        foreach(var (label,link) in new[]{("help",Help),("privacy",Privacy),("terms",Terms)})
            if(link!="" && (!Uri.TryCreate(link,UriKind.Absolute,out var uri) || uri.Scheme!="https" || uri.UserInfo!="" || link.Length>500 || link.Any(char.IsWhiteSpace)))
                return $"Use a full https:// address for the {label} page, or leave it empty.";
        return "";
    }
}

internal sealed partial record ModernTheme
{
    // Entra rejects custom HTML over 25 KiB, so pictures inside the page have to be small.
    internal const int PageLimit=25*1024;
    internal string Page(BrandDetails details)
    {
        using var reader=new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(SidePanel?"Modern.sign-in-page.html":"Modern.sign-in-centered.html")!);
        string Safe(string value)=>WebUtility.HtmlEncode(value.Replace("{organization}",details.Organization));
        string Link(string url,string text)=>url==""?"":$"\n    <a href=\"{WebUtility.HtmlEncode(url)}\">{text}</a>";
        string Data(string type,byte[] data)=>$"data:image/{type};base64,{Convert.ToBase64String(data)}";
        // Pictures travel inside the page. If a browser blocks them, the name and page color remain.
        string Logo(bool dark)
        {
            // The sharpest size that leaves room for the rest. A logo too detailed even at normal size becomes the name.
            var image=new[]{3,2,1}.Select(scale=>Banner(dark,scale)).FirstOrDefault(data=>data.Length<=4*1024);
            return image==null?$"<span class=\"{(dark?"night":"day")}\">{Safe(details.Organization)}</span>":
                $"<img class=\"logo {(dark?"night":"day")}\" alt=\"{Safe(details.Organization)}\" src=\"{Data("png",image)}\">";
        }
        var values=new Dictionary<string,string>{["ORGANIZATION"]=Safe(details.Organization),["HEADLINE"]=Safe(Kit.Headline),["MESSAGE"]=Safe(Kit.Message),
            ["BRAND"]=Mark==null?$"<span class=\"mark\"><svg viewBox=\"0 0 24 24\" aria-hidden=\"true\"><path fill=\"none\" stroke=\"currentColor\" stroke-width=\"2\" stroke-linecap=\"round\" d=\"M8 11V8a4 4 0 0 1 8 0v3\"/><rect x=\"5\" y=\"10.5\" width=\"14\" height=\"9.5\" rx=\"2\" fill=\"currentColor\"/></svg></span>{Safe(details.Organization)}":
                Images?.LogoDark==null || SidePanel || Night?Logo(SidePanel || Night):Logo(false)+Logo(true),
            ["HELP"]=details.Help==""?"":$"\n  <nav class=\"help\" aria-label=\"Support\"><a href=\"{WebUtility.HtmlEncode(details.Help)}\">Get help signing in</a></nav>\n",
            ["LINKS"]=Link(details.Privacy,"Privacy")+Link(details.Terms,"Terms of use"),
            ["PSTART"]=PanelStart,["PMID"]=PanelMid,["PEND"]=PanelEnd,["PTEXT"]=PanelText,["PICON"]=Shade.Mix("#FFFFFF",PanelEnd,.35),
            ["PAGE"]=LightPage,["CARD"]=LightCard,["TEXT"]=LightText,["MUTED"]=LightMuted,["LINE"]=Shade.Mix(LightText,LightPage,.84),["LINK"]=LightRamp[6],["TILE"]=LightRamp[7],
            ["DPAGE"]=DarkPage,["DCARD"]=DarkCard,["DTEXT"]=DarkText,["DMUTED"]=DarkMuted,["DLINE"]=Shade.Mix(DarkCard,DarkText,.12),["DLINK"]=DarkRamp[10],
            ["RADIUS"]=CardRadius+"px"};
        if(Night)foreach(var key in new[]{"PAGE","CARD","TEXT","MUTED","LINE","LINK"})values[key]=values["D"+key];
        values["SCHEME"]=Night?"dark":"light dark";
        // One pass, so a value that looks like a placeholder is never expanded.
        string template=reader.ReadToEnd();
        string Fill()=>Regex.Replace(template,@"\{\{([A-Z]+)\}\}",m=>values[m.Groups[1].Value]);
        if(SidePanel)return Fill();
        values["ART"]=values["DART"]="";
        // Whatever space is left goes to the artwork: a softer, smaller copy that the page stretches.
        int room=(PageLimit-Encoding.UTF8.GetByteCount(Fill())-200)/(Night?1:2)*3/4;
        string Art(bool dark)=>BrandPhoto.Shrink(Background(dark),room) is {} small?$"url(\"{Data("jpeg",small)}\")":"none";
        values["ART"]=Art(false);
        values["DART"]=Night?"":$"        --art: {Art(true)};\n";
        return Fill();
    }

    // A local look at the page with a stand-in for Microsoft's box. Never upload this version.
    internal string PagePreview(BrandDetails details)=>Page(details).Replace("<div id=\"sisuBox\"></div>",$$"""
        <div id="sisuBox"><style>
        .demo{padding:40px;font-size:14px}.demo h2{margin:0 0 6px;font-size:24px;font-weight:600;text-align:center}.demo p{margin:0 0 22px;color:var(--muted);text-align:center}
        .demo div{padding:9px 12px;border:1px solid {{(Night?DarkBorder:LightBorder)}};border-radius:{{ControlRadius}}px;color:var(--muted)}.demo b{display:block;margin:20px 0;padding:9px;border-radius:{{ControlRadius}}px;background:{{(Night?DarkRamp[6]:LightRamp[7])}};color:#fff;text-align:center;font-weight:600}
        @media (prefers-color-scheme:dark){.demo div{border-color:{{DarkBorder}}}.demo b{background:{{DarkRamp[6]}} } }
        .demo u{color:var(--link)}.demo small{display:block;margin-top:24px;padding-top:14px;border-top:1px dashed var(--line);color:var(--muted);text-align:center}
        </style><section class="demo" aria-label="Preview placeholder"><h2>Sign in</h2><p>{{WebUtility.HtmlEncode(Kit.Help)}}</p>
        <div>{{WebUtility.HtmlEncode(Kit.Hint)}}</div><b>Next</b><span>No account? <u>Create one</u></span><small>Preview only. Microsoft adds the real sign-in box here.</small></section></div>
        """);

    static Brush Paint(string hex)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));

    // Someone's own photo comes first, then the style's image. Null means the style is drawn.
    BrandPhoto? Photo(bool dark)=>(dark?Images?.BackgroundDark??Images?.Background?.Dimmed():Images?.Background??Images?.BackgroundDark)??StyleArt.Photo(Kit.Style,dark);

    // Entra allows 300 KB. Artwork is drawn from the brand colors, photos were fitted when they were chosen.
    internal byte[] Background(bool dark)
    {
        return Photo(dark)?.Data??BrandPhoto.Fit(Render(StyleArt.Paint(this,dark || Night),StyleArt.Width,StyleArt.Height));
    }

    // A small picture for the gallery and the image list.
    internal BitmapSource Thumbnail(bool dark,int width)
    {
        if(Photo(dark) is {} photo)return photo.Preview;
        var visual=StyleArt.Paint(this,dark || Night);
        double scale=width/(double)StyleArt.Width;
        visual.Transform=new ScaleTransform(scale,scale);
        return Render(visual,width,(int)Math.Round(StyleArt.Height*scale));
    }

    // Entra allows 245 x 36 pixels. A plate keeps a transparent logo visible unless a second logo covers dark mode.
    internal byte[] Banner(bool dark,int scale)
    {
        var mark=dark?Images?.LogoDark??Mark:Mark;
        if(mark==null)return Lock(36*scale);
        bool plate=mark.Transparent && (Images?.LogoDark==null || mark.Light!=(dark || Night));
        double high=36*scale,pad=plate?4*scale:0,fit=Math.Min((high-2*pad)/mark.Image.PixelHeight,(245*scale-4*pad)/mark.Image.PixelWidth);
        double width=mark.Image.PixelWidth*fit,tall=mark.Image.PixelHeight*fit,edge=2*pad;
        return Draw((int)Math.Ceiling(width+2*edge),(int)high,dc=>{
            if(plate)dc.DrawRoundedRectangle(Paint(mark.Light?PanelStart:"#FFFFFF"),null,new(0,0,width+2*edge,high),6*scale,6*scale);
            dc.DrawImage(mark.Image,new(edge,(high-tall)/2,width,tall));
        },new PngBitmapEncoder());
    }

    internal byte[] Square()
    {
        var mark=Images?.Square??Mark;
        for(int size=240;;size-=40)
        {
            var data=mark==null?Lock(size):Draw(size,size,dc=>{
                double room=size*(mark.Transparent?.8:1),fit=Math.Min(room/mark.Image.PixelWidth,room/mark.Image.PixelHeight),w=mark.Image.PixelWidth*fit,h=mark.Image.PixelHeight*fit;
                if(mark.Transparent)dc.DrawRoundedRectangle(Paint(mark.Light?PanelStart:"#FFFFFF"),null,new(0,0,size,size),size*.15,size*.15);
                dc.DrawImage(mark.Image,new((size-w)/2,(size-h)/2,w,h));
            },new PngBitmapEncoder());
            // Entra accepts square logos up to 10 KB.
            if(data.Length<10*1024 || size<=80)return data;
        }
    }

    // A plain lock says "sign in" for any organization until a logo replaces it.
    byte[] Lock(int size)=>Draw(size,size,dc=>{
        double u=size/24d;
        dc.DrawRoundedRectangle(Paint(LightRamp[7]),null,new(0,0,size,size),size*.27,size*.27);
        dc.DrawGeometry(null,new Pen(Brushes.White,1.9*u){StartLineCap=PenLineCap.Round,EndLineCap=PenLineCap.Round},Geometry.Parse(FormattableString.Invariant($"M{8.4*u},{11*u} L{8.4*u},{8.6*u} A{3.6*u},{3.6*u} 0 0 1 {15.6*u},{8.6*u} L{15.6*u},{11*u}")));
        dc.DrawRoundedRectangle(Brushes.White,null,new(6.2*u,10.8*u,11.6*u,8*u),1.7*u,1.7*u);
        dc.DrawEllipse(Paint(LightRamp[7]),null,new(12*u,14.8*u),1.35*u,1.35*u);
    },new PngBitmapEncoder());

    static byte[] Draw(int width,int height,Action<DrawingContext> paint,BitmapEncoder encoder)
    {
        var visual=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
        using(var dc=visual.RenderOpen())paint(dc);
        encoder.Frames.Add(BitmapFrame.Create(Render(visual,width,height)));
        using var stream=new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    static RenderTargetBitmap Render(Visual visual,int width,int height)
    {
        var image=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    // Everything needed to rebuild the theme by hand in Entra. Always a new folder, so earlier edits are safe.
    internal string SaveKit(string parent,BrandDetails details)
    {
        string name="EEID-"+Look.Name.Replace(' ','-'),folder=Path.Combine(parent,name);
        for(int copy=2;Directory.Exists(folder) || File.Exists(folder);copy++)folder=Path.Combine(parent,$"{name}-{copy}");
        Directory.CreateDirectory(folder);
        void Write(string file,byte[] data)=>File.WriteAllBytes(Path.Combine(folder,file),data);
        Write("brand.txt",Encoding.UTF8.GetBytes(Kit.Write(details)));
        Write("styling.json",Encoding.UTF8.GetBytes(Tokens()));
        Write("sign-in-page.html",Encoding.UTF8.GetBytes(Page(details)));
        Write("background-light.jpg",Background(false));
        Write("background-dark.jpg",Background(true));
        Write("banner-logo-light.png",Banner(false,1));
        Write("banner-logo-dark.png",Banner(true,1));
        Write("square-logo.png",Square());
        return folder;
    }
}

// Images people supply. Anything left out is drawn from the style and colors.
internal sealed record BrandImages(BrandLogo? Logo=null,BrandLogo? LogoDark=null,BrandLogo? Square=null,BrandPhoto? Background=null,BrandPhoto? BackgroundDark=null);

// A background cropped to 1920 x 1080 and kept under Entra's 300 KB limit.
internal sealed record BrandPhoto(byte[] Data,BitmapSource Preview)
{
    BrandPhoto? dimmed;
    internal static BrandPhoto Open(string path)
    {
        if(new FileInfo(path).Length>40*1024*1024)throw new InvalidDataException("Choose a photo smaller than 40 MB.");
        var image=BrandLogo.Decode(path,"Choose a PNG or JPEG photo.");
        if(image.PixelWidth<1280 || image.PixelHeight<720)throw new InvalidDataException("Choose a photo of at least 1280 x 720 pixels. 1920 x 1080 or larger looks best.");
        return From(image);
    }

    internal static BrandPhoto From(BitmapSource image,double shade=0)
    {
        double fit=Math.Max(StyleArt.Width/(double)image.PixelWidth,StyleArt.Height/(double)image.PixelHeight),w=image.PixelWidth*fit,h=image.PixelHeight*fit;
        var visual=new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
        using(var dc=visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White,null,new(0,0,StyleArt.Width,StyleArt.Height));
            dc.DrawImage(image,new((StyleArt.Width-w)/2,(StyleArt.Height-h)/2,w,h));
            if(shade>0)dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(255*shade),6,9,14)),null,new(0,0,StyleArt.Width,StyleArt.Height));
        }
        var full=new RenderTargetBitmap(StyleArt.Width,StyleArt.Height,96,96,PixelFormats.Pbgra32);
        full.Render(visual);
        var data=Fit(full);
        return new(data,Small(data));
    }

    internal static BrandPhoto Stored(byte[] data)=>new(data,Small(data));

    // Used in dark mode when only one photo was supplied.
    internal BrandPhoto Dimmed()=>dimmed??=From(BitmapFrame.Create(new MemoryStream(Data),BitmapCreateOptions.None,BitmapCacheOption.OnLoad),.55);

    static BitmapSource Small(byte[] data)
    {
        var image=new BitmapImage();
        image.BeginInit();
        image.CacheOption=BitmapCacheOption.OnLoad;
        image.DecodePixelWidth=480;
        image.StreamSource=new MemoryStream(data);
        image.EndInit();
        image.Freeze();
        return image;
    }

    // The largest copy that fits, or null when there is no room for a useful one.
    internal static byte[]? Shrink(byte[] data,int limit)
    {
        var image=BitmapFrame.Create(new MemoryStream(data),BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        foreach(int width in new[]{960,800,640,560,480,400,320,240})
        {
            double fit=width/(double)image.PixelWidth;
            var visual=new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual,BitmapScalingMode.HighQuality);
            int high=(int)Math.Round(image.PixelHeight*fit);
            using(var dc=visual.RenderOpen())dc.DrawImage(image,new(0,0,width,high));
            var copy=new RenderTargetBitmap(width,high,96,96,PixelFormats.Pbgra32);
            copy.Render(visual);
            foreach(int quality in new[]{75,65,55})
            {
                var encoder=new JpegBitmapEncoder{QualityLevel=quality};
                encoder.Frames.Add(BitmapFrame.Create(copy));
                using var stream=new MemoryStream();
                encoder.Save(stream);
                if(stream.Length<=limit)return stream.ToArray();
            }
        }
        return null;
    }

    internal static byte[] Fit(BitmapSource image,int limit=290*1024)
    {
        for(int quality=92;;quality-=6)
        {
            // Very detailed photos lose size before they lose more quality.
            var source=quality>=56?image:new TransformedBitmap(image,new ScaleTransform(2/3d,2/3d));
            var encoder=new JpegBitmapEncoder{QualityLevel=quality>=56?quality:quality+22};
            encoder.Frames.Add(BitmapFrame.Create(source));
            using var stream=new MemoryStream();
            encoder.Save(stream);
            if(stream.Length<=limit || quality<=10)return stream.ToArray();
        }
    }
}

internal sealed record BrandLogo(BitmapSource Image,bool Transparent,bool Light)
{
    internal static BrandLogo Open(string path)
    {
        if(new FileInfo(path).Length>5*1024*1024)throw new InvalidDataException("Choose a logo smaller than 5 MB.");
        var image=Decode(path,"Choose a PNG or JPEG logo.");
        if(image.PixelWidth is <16 or >6000 || image.PixelHeight is <16 or >6000)throw new InvalidDataException("Choose a logo between 16 and 6000 pixels on each side.");
        return Inspect(image);
    }

    internal static BitmapSource Decode(string path,string refusal)
    {
        try
        {
            using var stream=File.OpenRead(path);
            return BitmapDecoder.Create(stream,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad).Frames[0];
        }
        catch(Exception e) when(e is NotSupportedException or FileFormatException or ArgumentException or OverflowException or System.Runtime.InteropServices.COMException)
            {throw new InvalidDataException(refusal);}
    }

    internal static BrandLogo Inspect(BitmapSource image)
    {
        // A small copy is enough to tell whether the logo has a clear background and light artwork.
        double fit=Math.Min(1,64d/Math.Max(image.PixelWidth,image.PixelHeight));
        var small=new FormatConvertedBitmap(new TransformedBitmap(image,new ScaleTransform(Math.Max(fit,1d/image.PixelWidth),Math.Max(fit,1d/image.PixelHeight))),PixelFormats.Bgra32,null,0);
        var pixels=new byte[small.PixelWidth*small.PixelHeight*4];
        small.CopyPixels(pixels,small.PixelWidth*4,0);
        double clear=0,weight=0,light=0;
        for(int i=0;i<pixels.Length;i+=4)
        {
            double alpha=pixels[i+3]/255d;
            if(alpha<.5)clear++;
            weight+=alpha;
            light+=alpha*(.0722*pixels[i]+.7152*pixels[i+1]+.2126*pixels[i+2])/255;
        }
        image.Freeze();
        return new(image,clear>pixels.Length/4*.02,weight>0 && light/weight>.75);
    }
}
