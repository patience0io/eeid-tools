using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Eeid;

// The Minimal view. Pages keep one layout, and this pulls it together: less space, smaller titles and no friendly notes.
// Everything it changes is remembered, so the Full view comes back exactly as it was.
internal sealed class CompactView
{
    // Inherited, so a style can also change something other than spacing.
    public static readonly DependencyProperty TightProperty=DependencyProperty.RegisterAttached("Tight",typeof(bool),typeof(CompactView),
        new FrameworkPropertyMetadata(false,FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetTight(DependencyObject item)=>(bool)item.GetValue(TightProperty);
    public static void SetTight(DependencyObject item,bool value)=>item.SetValue(TightProperty,value);

    // A note that explains more than you need every time. The Minimal view moves its text to the ? beside the title.
    public static readonly DependencyProperty NoteProperty=DependencyProperty.RegisterAttached("Note",typeof(string),typeof(CompactView));

    // A picture of something else, such as an email. Its sizes are part of what it shows.
    public static readonly DependencyProperty FixedProperty=DependencyProperty.RegisterAttached("Fixed",typeof(bool),typeof(CompactView));
    public static void SetFixed(DependencyObject item,bool value)=>item.SetValue(FixedProperty,value);

    // Code works out this margin after each layout. Pulling it together as well would never come to rest.
    public static readonly DependencyProperty PlacedProperty=DependencyProperty.RegisterAttached("Placed",typeof(bool),typeof(CompactView));
    public static void SetPlaced(DependencyObject item,bool value)=>item.SetValue(PlacedProperty,value);

    sealed class Kept
    {
        internal readonly Dictionary<DependencyProperty,(object Local,object Tight)> Values=[];
    }

    readonly ConditionalWeakTable<DependencyObject,Kept> kept=[];
    readonly FrameworkElement root;
    readonly DependencyObject[] skip;
    readonly List<string> notes=[];
    bool on;
    // The notes on the page right now.
    internal event Action<string[]>? Notes;
    string[] told=[];

    internal CompactView(FrameworkElement root,params DependencyObject[] skip)=>(this.root,this.skip)=(root,skip);

    internal bool On
    {
        get=>on;
        set
        {
            if(on==value)return;
            on=value;
            SetTight(root,value);
            if(value)
            {
                root.SetValue(TextElement.FontSizeProperty,13d);
                root.LayoutUpdated+=Pull;
                Pull(null,EventArgs.Empty);
            }
            else
            {
                root.LayoutUpdated-=Pull;
                root.ClearValue(TextElement.FontSizeProperty);
                Restore();
                told=[];
            }
        }
    }

    internal void Refresh()=>Pull(null,EventArgs.Empty);

    // Runs after each layout, before anything is drawn. A page that is new or changed is pulled together without a flicker.
    void Pull(object? sender,EventArgs e)
    {
        notes.Clear();
        Walk(root);
        if(notes.SequenceEqual(told))return;
        told=[..notes];
        Notes?.Invoke(told);
    }

    void Walk(DependencyObject item)
    {
        if(skip.Contains(item) || (bool)item.GetValue(FixedProperty))return;
        if(item.GetValue(NoteProperty) is string note){notes.Add(note);return;}
        // A hidden page is pulled together when it shows.
        if(item is UIElement {Visibility:Visibility.Collapsed})return;
        if(item is FrameworkElement element)
        {
            if(!(bool)element.GetValue(PlacedProperty))Set(element,FrameworkElement.MarginProperty,v=>Space((Thickness)v));
            Set(element,FrameworkElement.MinHeightProperty,v=>(double)v is >=30 and <=60?Math.Round((double)v*.82):v);
            if(element is Control)
            {
                // A button stays easy to hit.
                bool button=element is System.Windows.Controls.Primitives.ButtonBase;
                Set(element,Control.PaddingProperty,v=>Space((Thickness)v,button?.58:.45));
                Set(element,Control.FontSizeProperty,v=>Letters((double)v,false));
            }
            else if(element is Border tile)
            {
                Set(tile,Border.PaddingProperty,v=>Space((Thickness)v));
                // The square behind an icon.
                if(kept.TryGetValue(tile,out var before) && before.Values.ContainsKey(FrameworkElement.WidthProperty) || tile.Width==tile.Height && tile.Width is >=34 and <=60)
                {
                    Set(tile,FrameworkElement.WidthProperty,v=>Math.Round((double)v*.72));
                    Set(tile,FrameworkElement.HeightProperty,v=>Math.Round((double)v*.72));
                }
            }
            else if(element is TextBlock text)
            {
                bool icon=text.FontFamily.Source.Contains("MDL2");
                Set(text,TextBlock.FontSizeProperty,v=>Letters((double)v,icon));
                Set(text,TextBlock.LineHeightProperty,v=>(double)v>16?Math.Max(17,(double)v-3):v);
            }
        }
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)Walk(VisualTreeHelper.GetChild(item,i));
    }

    static Thickness Space(Thickness t,double tall=.45)
    {
        static double Less(double v,double by)=>Math.Abs(v)<4?v:Math.Round(v*by*2)/2;
        return new(Less(t.Left,.62),Less(t.Top,tall),Less(t.Right,.62),Less(t.Bottom,tall));
    }

    // Titles shrink the most, and small text not at all.
    static double Letters(double size,bool icon)=>icon?(size>16?Math.Round(size*.8):size):size>16?Math.Round(15+(size-16)*.3):size>=14?size-1:size;

    void Set(DependencyObject item,DependencyProperty property,Func<object,object> tighter)
    {
        var from=DependencyPropertyHelper.GetValueSource(item,property);
        // Defaults and inherited values have nothing to pull together. A bound value follows its source.
        if(from.BaseValueSource<=BaseValueSource.Inherited || from.IsExpression || from.IsAnimated)return;
        object now=item.GetValue(property);
        var values=kept.GetOrCreateValue(item).Values;
        if(values.TryGetValue(property,out var known) && Equals(known.Tight,now))return;
        object tight=tighter(now);
        if(Equals(tight,now))
        {
            values.Remove(property);
            return;
        }
        // Code can set a new value while the page is tight. Then that is the one to go back to.
        values[property]=(from.BaseValueSource==BaseValueSource.Local?now:DependencyProperty.UnsetValue,tight);
        item.SetValue(property,tight);
    }

    void Restore()
    {
        foreach(var (item,values) in kept)
            foreach(var (property,value) in values.Values)
            {
                if(!Equals(item.ReadLocalValue(property),value.Tight))continue;
                if(value.Local==DependencyProperty.UnsetValue)item.ClearValue(property);
                else item.SetValue(property,value.Local);
            }
        kept.Clear();
    }
}

public partial class MainWindow
{
    static readonly string[] Views=["Full view","Minimal view"];
    internal CompactView compact=null!;
    // Notes from the page of a guide, shown by the ? next to its question.
    const string NotesTip="Full view shows these on the page. Change it at the bottom of the window.";

    internal bool Minimal=>compact.On;

    void SetupView()
    {
        compact=new((FrameworkElement)Content,ShellPanel,BuildMock);
        compact.Notes+=DrawNotes;
        PageView.ItemsSource=Views;
        PageView.SelectedIndex=display.Minimal?1:0;
        PageView.SelectionChanged+=(_,_)=>{
            if(PageView.SelectedIndex<0)return;
            display.Minimal=PageView.SelectedIndex==1;
            compact.On=display.Minimal;
            PlaceNotices();
            display.Save();
        };
        compact.On=display.Minimal;
        PlaceNotices();
    }

    void DrawNotes(string[] notes)
    {
        GuideNotes.Visibility=notes.Length>0?Visibility.Visible:Visibility.Collapsed;
        if(notes.Length>0)GuideNotes.Show(new("Good to know",string.Join("\n\n",notes),NotesTip));
    }

    // The two notices on Branding take a lot of room. In the Minimal view they are in the ? and the More menu.
    void PlaceNotices()
    {
        bool brand=currentPage==NavBranding,overview=currentPage==NavOverview,apps=currentPage==NavApplications && !helpDesk;
        ModernBanner.Visibility=CompanyStrip.Visibility=brand && !Minimal?Visibility.Visible:Visibility.Collapsed;
        MoreActions.Visibility=overview && !helpDesk || apps || brand && Minimal?Visibility.Visible:Visibility.Collapsed;
        foreach(var item in new FrameworkElement[]{MoreLine,MoreCoverage,MoreTenant,MoreScript})item.Visibility=overview?Visibility.Visible:Visibility.Collapsed;
        MoreSnapshots.Visibility=overview || apps?Visibility.Visible:Visibility.Collapsed;
        MoreDeleted.Visibility=apps?Visibility.Visible:Visibility.Collapsed;
        foreach(var item in new[]{MoreModern,MoreCompany,MoreCompanyHelp})item.Visibility=brand?Visibility.Visible:Visibility.Collapsed;
        MoreModern.Header=ModernState==true?"Modernized sign-in is on…":"Try the modernized sign-in…";
        if(!brand)return;
        PageHelp.Topic=HelpTopic.Branding;
        if(Minimal)PageHelp.Show(new(ModernTitle.Text,ModernNote.Text+"\n\nCompany branding: "+CompanyState.Text+". "+CompanyBrandNote.Text,"Open both from the More menu."));
    }
}
