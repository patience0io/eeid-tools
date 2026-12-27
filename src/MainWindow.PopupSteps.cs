using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace Eeid;

// One question on a page of a pop-up.
internal sealed class PopupStep(string name,Func<string> question,Func<string> hint,FrameworkElement page)
{
    internal string Name=>name;
    internal string Question=>question();
    internal string Hint=>hint();
    internal FrameworkElement Page=>page;
    internal Func<bool> Included {get;init;}=()=>true;
    // Explains what is still needed. Later pages stay closed until then.
    internal Func<string?> Needs {get;init;}=()=>null;
    // Already answered. Moving on passes over it, and the step bar can still open it.
    internal Func<bool> Settled {get;init;}=()=>false;
}

public partial class MainWindow
{
    // Shows the pages of a pop-up one at a time, with the same step bar as the guided setups.
    internal sealed class PopupSteps(MainWindow window,Panel bar,TextBlock question,TextBlock hint,ScrollViewer view,PopupStep[] all,Action changed)
    {
        internal PopupStep Current {get;private set;}=all[0];
        internal PopupStep[] Included=>[..all.Where(s=>s.Included())];
        internal string[] Names=>[..Included.Select(s=>s.Name)];
        internal bool First=>Before()==null;
        internal PopupStep? Blocked=>Included.TakeWhile(s=>s!=Current).FirstOrDefault(s=>s.Needs()!=null);

        PopupStep? Before()=>Included.TakeWhile(s=>s!=Current).LastOrDefault(s=>!s.Settled());
        bool Reachable(PopupStep step)=>Included.TakeWhile(s=>s!=step).All(s=>s.Needs()==null);

        internal void Start(FrameworkElement? page=null)=>Go(page==null?Included.FirstOrDefault(s=>!s.Settled())??Included[^1]:all.Single(s=>s.Page==page));

        internal void Go(PopupStep step)
        {
            Current=step;
            view.ScrollToTop();
            Draw();
        }

        internal void Next()
        {
            var later=Included.SkipWhile(s=>s!=Current).Skip(1).ToArray();
            if(later.Length>0)Go(later.FirstOrDefault(s=>!s.Settled())??later[^1]);
        }

        internal bool Back()
        {
            if(Before() is not {} step)return false;
            Go(step);
            return true;
        }

        internal void Draw()
        {
            foreach(var step in all)step.Page.Visibility=step==Current?Visibility.Visible:Visibility.Collapsed;
            question.Text=Current.Question;
            hint.Text=Current.Hint;
            hint.Visibility=hint.Text==""?Visibility.Collapsed:Visibility.Visible;
            bar.Children.Clear();
            var steps=Included;
            int at=Array.IndexOf(steps,Current);
            for(int i=0;i<steps.Length;i++)
            {
                var step=steps[i];
                bool open=Reachable(step);
                bar.Children.Add(window.StepButton(step,step.Name,i,steps.Length,i<at || i!=at && open && step.Settled(),i==at,i!=at && open,()=>{if(window.running==null)Go(step);}));
            }
            changed();
        }
    }

    Button StepButton(object step,string name,int index,int count,bool done,bool now,bool open,Action click)
    {
        var content=new StackPanel{Margin=new Thickness(0,0,index==count-1?0:8,0)};
        content.Children.Add(new Border{Height=4,CornerRadius=new CornerRadius(2),Background=done||now?Teal:Track});
        content.Children.Add(new TextBlock{Margin=new Thickness(0,7,0,0),FontSize=13,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,
            Text=(done?"✓":(index+1).ToString())+"   "+name,Foreground=now?Ink:done?Teal:Muted,FontWeight=now?FontWeights.SemiBold:FontWeights.Normal});
        var button=new Button{Style=(Style)FindResource("GuideStepButton"),Content=content,IsEnabled=open,Tag=step};
        AutomationProperties.SetName(button,$"Step {index+1} of {count}: {name}"+(now?", current":done?", complete":""));
        button.Click+=(_,_)=>click();
        return button;
    }

    sealed class Describe(Func<object,string> text):IValueConverter
    {
        public object Convert(object value,Type type,object parameter,CultureInfo culture)=>value==null?"":text(value);
        public object ConvertBack(object value,Type type,object parameter,CultureInfo culture)=>throw new NotSupportedException();
    }

    // Shows the entries of a list as cards with a title and a short note.
    void Cards(ListBox list,Func<object,string> title,Func<object,string>? note=null)
    {
        var panel=new FrameworkElementFactory(typeof(StackPanel));
        var name=new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty,new Binding{Converter=new Describe(title),Mode=BindingMode.OneWay});
        name.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        name.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
        panel.AppendChild(name);
        if(note!=null)
        {
            var detail=new FrameworkElementFactory(typeof(TextBlock));
            detail.SetBinding(TextBlock.TextProperty,new Binding{Converter=new Describe(note),Mode=BindingMode.OneWay});
            detail.SetValue(TextBlock.FontSizeProperty,13d);
            detail.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);
            detail.SetValue(TextBlock.ForegroundProperty,Muted);
            detail.SetValue(MarginProperty,new Thickness(0,3,0,0));
            panel.AppendChild(detail);
        }
        list.ItemTemplate=new DataTemplate{VisualTree=panel};
        var style=new Style(typeof(ListBoxItem),(Style)FindResource("ChoiceItem"));
        style.Setters.Add(new Setter(AutomationProperties.NameProperty,new Binding{Converter=new Describe(title),Mode=BindingMode.OneWay}));
        list.ItemContainerStyle=style;
    }

    // One line of a summary: what it is on the left, the value on the right.
    static void Fact(Panel body,string label,string value)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,0,9)};
        row.Children.Add(new TextBlock{Text=label,Width=140,Foreground=Muted});
        row.Children.Add(new TextBlock{Text=value,FontWeight=FontWeights.SemiBold});
        body.Children.Add(row);
    }
}
