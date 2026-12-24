using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Eeid;

// Green is fine, amber needs a look and red is broken. Facts without a verdict stay grey.
internal enum Tone { Plain, Good, Warn, Bad }

internal static class Chips
{
    static SolidColorBrush Paint(string color)
    {
        var brush=(SolidColorBrush)new BrushConverter().ConvertFrom(color)!;
        brush.Freeze();
        return brush;
    }

    static readonly (Brush Back,Brush Ink,Brush Edge)[] Colors=[
        (Paint("#EEF3F7"),Paint("#3A5568"),Paint("#D3DFE8")),
        (Paint("#E2F3EF"),Paint("#0F5E5B"),Paint("#B5DCD5")),
        (Paint("#FFF3D9"),Paint("#6B4305"),Paint("#EFD6A0")),
        (Paint("#FCE8E6"),Paint("#97231B"),Paint("#F0BFBA"))];

    internal static Border Make(string text,Tone tone=Tone.Plain,string? hint=null)
    {
        var (back,ink,edge)=Colors[(int)tone];
        return new(){
            CornerRadius=new CornerRadius(11),Background=back,BorderBrush=edge,BorderThickness=new Thickness(1),Padding=new Thickness(9,2,9,3),
            VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Left,ToolTip=hint,Tag=tone,
            Child=new TextBlock{Text=text,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=ink,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis}};
    }
}

public partial class MainWindow
{
    // Four task cards in a row need a wide page.
    void FitCards(object sender,SizeChangedEventArgs e)
    {
        var grid=(System.Windows.Controls.Primitives.UniformGrid)sender;
        int columns=e.NewSize.Width<900?2:grid.Children.Count%3==0?3:4;
        if(grid.Columns!=columns)grid.Columns=columns;
    }

    // A section that opens and closes. The app remembers what was left open.
    internal void KeepFold(Expander fold,string key,bool open=true,bool problem=false)
    {
        // Opened by a problem, not by the person, so that isn't remembered.
        fold.IsExpanded=problem || display.Folds.GetValueOrDefault(key,open);
        void Keep(object sender,RoutedEventArgs e)
        {
            // Sections can sit inside each other, and these events bubble.
            if(e.OriginalSource!=fold)return;
            display.Folds[key]=fold.IsExpanded;
            display.Save();
        }
        fold.Expanded+=Keep;
        fold.Collapsed+=Keep;
    }

    // Says what is inside, so a closed section still answers the question. A problem opens it.
    internal Expander Fold(Panel body,string key,string title,object? note,Action<StackPanel> draw,bool open=false,bool problem=false,bool inner=false)
    {
        var inside=new StackPanel();
        var fold=new Expander{Style=(Style)FindResource(inner?"InnerFold":"Fold"),Header=title,Content=inside};
        SayInside(fold,note);
        draw(inside);
        KeepFold(fold,key,open,problem);
        body.Children.Add(fold);
        return fold;
    }

    static void SayInside(Expander fold,object? note)
    {
        fold.Tag=note;
        AutomationProperties.SetName(fold,fold.Header+(note switch{string text when text!=""=>", "+text,Border{Child:TextBlock words}=>", "+words.Text,_=>""}));
    }

    // One link above the sections that closes them all, or opens them again.
    void FoldAll(Panel sections)
    {
        static IEnumerable<Expander> Under(DependencyObject parent)=>LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
            .SelectMany(c=>c is Expander fold?Under(fold).Prepend(fold):Under(c));
        var folds=Under(sections).ToArray();
        var link=new Button{Style=(Style)FindResource("LinkButton"),HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,0,0,4)};
        void Say()=>link.Content=folds.Any(f=>f.IsExpanded)?"Collapse all":"Open all";
        link.Click+=(_,_)=>{
            bool open=!folds.Any(f=>f.IsExpanded);
            foreach(var fold in folds)fold.IsExpanded=open;
        };
        foreach(var fold in folds){fold.Expanded+=(_,_)=>Say();fold.Collapsed+=(_,_)=>Say();}
        Say();
        sections.Children.Insert(0,link);
    }
}
