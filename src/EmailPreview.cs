using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Eeid;

// Draws an email inside the app, from the same parts as the one that is sent.
internal static class EmailPreview
{
    static SolidColorBrush Paint(string color){var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));brush.Freeze();return brush;}

    internal static FrameworkElement Draw(CustomerEmail email,bool dark)
    {
        var colors=email.Look.Colors();
        Brush page=Paint(dark?"#1A1A1A":"#F5F5F5"),card=Paint(dark?"#292929":"#FFFFFF"),line=Paint(dark?"#424242":"#E0E0E0"),strong=Paint(dark?"#FFFFFF":"#242424"),text=Paint(dark?"#E0E0E0":"#424242"),
            soft=Paint(dark?"#BDBDBD":"#616161"),link=Paint(colors[dark?"darkLink":"link"]),tint=Paint(colors[dark?"darkTint":"tint"]),edge=Paint(colors[dark?"darkTintBorder":"tintBorder"]),accent=Paint(colors["accent"]);
        TextBlock Words(string words,double size,double height,Brush ink,FontWeight? weight=null)=>new(){Text=words,FontSize=size,LineHeight=height,Foreground=ink,FontWeight=weight??FontWeights.Normal,TextWrapping=TextWrapping.Wrap};

        var body=new StackPanel{Margin=new Thickness(34,24,34,30)};
        var brand=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,22)};
        if(Logo(email.Look) is {} logo)
            brand.Children.Add(new Border{Background=Brushes.White,CornerRadius=new CornerRadius(6),Padding=dark?new Thickness(10,7,10,7):new Thickness(0),Margin=new Thickness(0,0,10,0),
                Child=new Image{Source=logo,Width=email.Look.LogoWidth,Height=email.Look.LogoHeight}});
        var name=Words(email.Look.Company==""?"Your organization":email.Look.Company,16,22,strong,FontWeights.SemiBold);
        name.VerticalAlignment=VerticalAlignment.Center;
        brand.Children.Add(name);
        body.Children.Add(brand);
        if(email.Title!="")body.Children.Add(Words(email.Title,25,33,strong,FontWeights.SemiBold));
        foreach(var part in email.Parts)
        {
            switch(part)
            {
                case EmailPart.Text p:
                    var pieces=CustomerEmail.Pieces(p.Words).ToArray();
                    var words=Words(p.Words,15,23,text);
                    if(pieces.Any(piece=>piece.Link))words.Inlines.Clear();
                    if(pieces.Any(piece=>piece.Link))foreach(var (piece,web) in pieces)words.Inlines.Add(web?new Run(piece){Foreground=link,TextDecorations=TextDecorations.Underline}:new Run(piece));
                    words.Margin=new Thickness(0,12,0,0);
                    body.Children.Add(words);
                    break;
                case EmailPart.Steps p:
                    var steps=new StackPanel{Margin=new Thickness(18,9,18,9)};
                    for(int i=0;i<p.Lines.Length;i++)
                    {
                        var row=new DockPanel{Margin=new Thickness(0,6,0,6)};
                        var number=Words((i+1).ToString(),15,22,link,FontWeights.Bold);
                        number.Width=24;
                        DockPanel.SetDock(number,Dock.Left);
                        row.Children.Add(number);
                        row.Children.Add(Words(p.Lines[i],15,22,strong));
                        steps.Children.Add(row);
                    }
                    body.Children.Add(new Border{Background=tint,BorderBrush=edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Margin=new Thickness(0,20,0,0),Child=steps});
                    break;
                case EmailPart.Button p:
                    body.Children.Add(new Border{Background=tint,BorderBrush=edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(22,10,22,11),Margin=new Thickness(0,22,0,0),
                        HorizontalAlignment=HorizontalAlignment.Left,Child=Words(p.Label,15,20,link,FontWeights.SemiBold)});
                    var address=Words("Or type this address: ",13,19,soft);
                    address.Inlines.Add(new Run(p.Link==""?"your app’s address":EmailLook.Short(p.Link)){Foreground=link,TextDecorations=TextDecorations.Underline});
                    address.Margin=new Thickness(0,10,0,0);
                    body.Children.Add(address);
                    break;
                case EmailPart.Notice p:
                    var note=new StackPanel{Margin=new Thickness(18,13,18,13)};
                    note.Children.Add(Words(p.Title,14,21,strong,FontWeights.SemiBold));
                    note.Children.Add(Words(p.Words,14,21,text));
                    body.Children.Add(new Border{BorderBrush=accent,BorderThickness=new Thickness(4,0,0,0),CornerRadius=new CornerRadius(4),Background=Paint(dark?"#333333":"#F5F5F5"),Margin=new Thickness(0,24,0,0),Child=note});
                    break;
            }
        }
        var stripe=new Border{Height=6,CornerRadius=new CornerRadius(11,11,0,0),Background=new LinearGradientBrush((Color)ColorConverter.ConvertFromString(colors["accent"]),(Color)ColorConverter.ConvertFromString(colors["accentLight"]),0)};
        DockPanel.SetDock(stripe,Dock.Top);
        var sheet=new DockPanel();
        sheet.Children.Add(stripe);
        sheet.Children.Add(body);
        var foot=Words($"This email is from {(email.Look.Company==""?"your organization":email.Look.Company)}.",12,18,soft);
        if(email.Look.Support!="")
        {
            foot.Inlines.Add(new LineBreak());
            foot.Inlines.Add(new Run("Need help? "));
            foot.Inlines.Add(new Run(email.Look.Support){Foreground=email.Look.Support.Contains('@') || email.Look.Support.StartsWith("https://")?link:soft});
        }
        foot.TextAlignment=TextAlignment.Center;
        foot.Margin=new Thickness(20,16,20,0);
        var all=new StackPanel{MaxWidth=560};
        all.Children.Add(new Border{Background=card,BorderBrush=line,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(12),Child=sheet});
        all.Children.Add(foot);
        var view=new Border{Background=page,CornerRadius=new CornerRadius(8),Padding=new Thickness(18,20,18,22),Child=all};
        // It is a picture of the email, so the Minimal view leaves its sizes alone.
        CompactView.SetFixed(view,true);
        return view;
    }

    static BitmapSource? Logo(EmailLook look)
    {
        if(look.Logo=="")return null;
        try{return BitmapFrame.Create(new MemoryStream(Convert.FromBase64String(look.Logo)),BitmapCreateOptions.None,BitmapCacheOption.OnLoad);}
        catch(Exception ex) when(ex is FormatException or NotSupportedException or FileFormatException){return null;}
    }

    internal const int LogoLimit=100_000;

    // Emails can't use pictures from the web reliably, so the logo travels inside. Twice the shown size keeps it sharp.
    internal static (string Png,int Width,int Height) ReadLogo(Stream file)
    {
        var image=BitmapFrame.Create(file,BitmapCreateOptions.None,BitmapCacheOption.OnLoad);
        if(image.PixelWidth<16 || image.PixelHeight<16)throw new InvalidDataException("This picture is too small for a logo.");
        for(double width=180,height=44;height>=22;width*=.85,height*=.85)
        {
            double shown=Math.Min(1,Math.Min(width/image.PixelWidth,height/image.PixelHeight)),drawn=Math.Min(1,shown*2);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(new TransformedBitmap(image,new ScaleTransform(drawn,drawn))));
            using var png=new MemoryStream();
            encoder.Save(png);
            if(png.Length<=LogoLimit)return (Convert.ToBase64String(png.ToArray()),Math.Max(1,(int)Math.Round(image.PixelWidth*shown)),Math.Max(1,(int)Math.Round(image.PixelHeight*shown)));
        }
        throw new InvalidDataException("This picture stays too large for an email. Choose a simpler one.");
    }
}
