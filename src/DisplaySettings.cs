using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace Eeid;

// Page size, view and window position. Remembered on this computer only.
internal sealed class DisplaySettings
{
    internal static readonly double[] Sizes=[.8,.9,1,1.1,1.25];
    public double Scale {get;set;}=1;
    // Less space and fewer notes on every page.
    public bool Minimal {get;set;}
    public bool Maximized {get;set;}=true;
    // Left, top, width and height when the window isn't maximized.
    public double[]? Bounds {get;set;}
    // Sections that were opened or closed by hand.
    public Dictionary<string,bool> Folds {get;set;}=[];
    // Leaves out tools the connected app registration can't use.
    public bool HideTools {get;set;}
    // Full administration or Help desk. Empty until someone chose.
    public string? Role {get;set;}
    // Entra said no to changing a fax number.
    public bool FaxRefused {get;set;}
    // How high the PowerShell panel is when it is open.
    public double ShellHeight {get;set;}=250;
    // Tenants in the order they were first used, so each keeps its color.
    public List<Guid> Tenants {get;set;}=[];
    // Where jobs for each external tenant run. Names and IDs only, so the next visit finds them.
    public Dictionary<Guid,AzurePlace> Azure {get;set;}=[];
    // Where this person keeps SSO Test App.
    public string? TesterFolder {get;set;}
    // The welcome this person accepted. It covers the license.
    public int Welcomed {get;set;}
    // Whether to say when a newer version is out.
    public VersionSettings Versions {get;set;}=new();
    string? path;

    internal static DisplaySettings Open(string path)
    {
        DisplaySettings? saved=null;
        try{saved=JsonSerializer.Deserialize<DisplaySettings>(File.ReadAllText(path));}
        catch(Exception){ /* Missing or damaged settings only affect the window. */ }
        saved??=new();
        saved.path=path;
        saved.Folds??=[];
        saved.Tenants??=[];
        saved.Versions??=new();
        saved.Azure??=[];
        if(saved.Role is not (Product.Full or Product.Help))saved.Role=null;
        if(!Sizes.Contains(saved.Scale))saved.Scale=1;
        if(!(saved.ShellHeight is >=120 and <=2000))saved.ShellHeight=250;
        if(saved.Bounds is not {Length:4} b || !b.All(double.IsFinite) || b[2]<1 || b[3]<1)saved.Bounds=null;
        return saved;
    }

    // False when it couldn't be written. The next start then uses what was saved before.
    internal bool Save()
    {
        if(path==null)return true;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,JsonSerializer.Serialize(this));
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }

    // One size larger or smaller, stopping at either end.
    internal double Next(int step)=>Sizes[Math.Clamp(Array.IndexOf(Sizes,Scale)+step,0,Sizes.Length-1)];

    // Ignores a place whose title bar is on a screen that is no longer connected.
    internal Rect? Place(Rect screens)
    {
        if(Bounds is not [var left,var top,var width,var height])return null;
        var title=Rect.Intersect(new(left,top,width,40),screens);
        return title.IsEmpty || title.Width<120 || title.Height<30?null:new Rect(left,top,width,height);
    }
}

public partial class MainWindow
{
    const double SmallestWidth=930,SmallestHeight=700;
    readonly DisplaySettings display;

    void SetupDisplay()
    {
        PageSize.ItemsSource=DisplaySettings.Sizes.Select(s=>$"{s*100:0}%").ToArray();
        SetScale(display.Scale);
        PageSize.SelectionChanged+=(_,_)=>{
            if(PageSize.SelectedIndex<0)return;
            SetScale(DisplaySettings.Sizes[PageSize.SelectedIndex]);
            display.Save();
        };
        PreviewKeyDown+=ScaleKeys;
        var area=SystemParameters.WorkArea;
        Width=Math.Min(Width,area.Width);
        Height=Math.Min(Height,area.Height);
        if(display.Place(new(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight)) is {} place)
        {
            WindowStartupLocation=WindowStartupLocation.Manual;
            (Left,Top,Width,Height)=(place.Left,place.Top,place.Width,place.Height);
        }
        if(display.Maximized)WindowState=WindowState.Maximized;
        Closing+=(_,_)=>{
            var bounds=RestoreBounds;
            if(!bounds.IsEmpty)display.Bounds=[bounds.Left,bounds.Top,bounds.Width,bounds.Height];
            // A minimized window reopens the way it was before.
            if(WindowState!=WindowState.Minimized)display.Maximized=WindowState==WindowState.Maximized;
            display.Save();
        };
    }

    internal void SetScale(double scale)
    {
        display.Scale=scale;
        PageSize.SelectedIndex=Array.IndexOf(DisplaySettings.Sizes,scale);
        Zoom(this);
        // Never ask for more room than the screen has.
        MinWidth=Math.Min(SmallestWidth*scale,SystemParameters.WorkArea.Width);
        MinHeight=Math.Min(SmallestHeight*scale,SystemParameters.WorkArea.Height);
    }

    void Zoom(Window window)
    {
        if(window.Content is FrameworkElement content)
            content.LayoutTransform=display.Scale==1?Transform.Identity:new ScaleTransform(display.Scale,display.Scale);
    }

    // Pop-ups are drawn at the same size as the page.
    internal void FitDialog(Window dialog)
    {
        Zoom(dialog);
        var area=SystemParameters.WorkArea;
        if(!double.IsNaN(dialog.Width))dialog.Width=Math.Min(dialog.Width*display.Scale,area.Width);
        if(!double.IsNaN(dialog.Height))dialog.Height=Math.Min(dialog.Height*display.Scale,area.Height);
        if(dialog.SizeToContent!=SizeToContent.Height)return;
        // Grows with its content up to the height of the screen, and stays centered on the same spot.
        dialog.MinHeight=Math.Min(dialog.MinHeight*display.Scale,area.Height);
        dialog.MaxHeight=area.Height;
        dialog.SizeChanged+=(_,e)=>{
            if(!e.HeightChanged || e.PreviousSize.Height==0)return;
            double top=dialog.Top-(e.NewSize.Height-e.PreviousSize.Height)/2;
            bool main=area.Contains(new Point(dialog.Left+e.NewSize.Width/2,Math.Max(area.Top,dialog.Top)));
            dialog.Top=main?Math.Clamp(top,area.Top,Math.Max(area.Top,area.Bottom-e.NewSize.Height)):top;
        };
    }

    void ScaleKeys(object sender,KeyEventArgs e)
    {
        if(System.Windows.Input.Keyboard.Modifiers!=ModifierKeys.Control)return;
        double? next=e.Key switch{
            Key.OemPlus or Key.Add=>display.Next(1),
            Key.OemMinus or Key.Subtract=>display.Next(-1),
            Key.D0 or Key.NumPad0=>1,
            _=>null};
        if(next is not {} scale)return;
        e.Handled=true;
        PageSize.SelectedIndex=Array.IndexOf(DisplaySettings.Sizes,scale);
    }
}
