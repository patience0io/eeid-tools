using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace Eeid;

// What the buttons below a step do. Without an action, the main button opens the next step.
internal sealed record GuideMove(string Text,Action? Run=null,string Other="",Action? OtherRun=null);

// One question per screen. A step either draws its own content or shows an existing page.
internal sealed class GuideScreen(string name,string question,string hint,Action<StackPanel>? draw=null)
{
    internal string Name=>name;
    internal string Question=>question;
    internal string Hint=>hint;
    internal Action<StackPanel>? Draw=>draw;
    internal Func<bool> Included {get;init;}=()=>true;
    // Explains what is still needed before the next step. Null means ready.
    internal Func<string?> Needs {get;init;}=()=>null;
    internal Func<Task<bool>>? Leave {get;init;}
    internal FrameworkElement? Page {get;init;}
    internal Action? Enter {get;init;}
    internal string Next {get;init;}="Continue   →";
    // Used by wizards that show every step beside the page.
    internal string Group {get;init;}="";
    internal Func<string>? Title {get;init;}
    internal Func<bool> Done {get;init;}=()=>false;
    internal string[] Contains {get;init;}=[];
    internal Func<GuideMove>? Move {get;init;}
}

internal sealed class GuidePlan(string area,string title,GuideScreen[] screens)
{
    internal string Area=>area;
    internal string Title=>title;
    internal GuideScreen[] Included=>screens.Where(s=>s.Included()).ToArray();
    internal GuideScreen Current=screens[0];
    // A step can stop applying while it is open, because its question was answered.
    internal GuideScreen? After(GuideScreen screen)=>screens.SkipWhile(s=>s!=screen).Skip(1).FirstOrDefault(s=>s.Included());
    // Steps are listed beside the page. A step stays locked until every step before it is done.
    internal bool Rail {get;init;}
    internal Func<string> Note {get;init;}=()=>"";
    // Runs before each drawing, so finished steps follow the latest tenant data.
    internal Action? Drawing {get;init;}
    internal Func<bool> CanRestart {get;init;}=()=>false;
    internal GuideScreen? Waiting(GuideScreen screen)=>!Rail || screen.Done()?null:Included.TakeWhile(s=>s!=screen).FirstOrDefault(s=>!s.Done());
    internal Func<AccessNeed?> Need {get;init;}=()=>null;
    internal Action Closed {get;init;}=()=>{};
    // Tenant data was cleared or read again.
    internal Action<bool> TenantChanged {get;init;}=_=>{};
}

public partial class MainWindow
{
    static readonly Brush Ink=Frozen("#162F42"),Muted=Frozen("#52677C"),Teal=Frozen("#126C69"),Pale=Frozen("#E7F5F2"),
        Edge=Frozen("#D6E1EA"),Amber=Frozen("#6B4305"),AmberFill=Frozen("#FFF3D9"),Track=Frozen("#D3DFE8");
    static readonly FontFamily Icons=new("Segoe MDL2 Assets");
    GuidePlan? guide;
    readonly List<(FrameworkElement Item,Panel Home,int Index)> borrowed=[];
    FrameworkElement[] GuidePages=>[GuidePage,Workflow,UpdatePage,GroupPage,ReportPage,ConfigPage];

    static SolidColorBrush Frozen(string color)
    {
        var brush=(SolidColorBrush)new BrushConverter().ConvertFrom(color)!;
        brush.Freeze();
        return brush;
    }

    void OpenGuide(GuidePlan plan)
    {
        guide=plan;
        SetupArea.Text=plan.Area.ToUpperInvariant();
        SetupTitle.Text=plan.Title;
        GuideExit.Content=plan.Rail?"Save and exit":"Exit setup";
        GuideRail.Visibility=GuideCount.Visibility=plan.Rail?Visibility.Visible:Visibility.Collapsed;
        GuideSteps.Visibility=plan.Rail?Visibility.Collapsed:Visibility.Visible;
        GuideRestart.Visibility=Visibility.Collapsed;
        Home.Visibility=Visibility.Collapsed;
        GuideBar.Visibility=Visibility.Visible;
        // A first step that doesn't apply is skipped.
        ShowScreen(plan.Included.Contains(plan.Current)?plan.Current:plan.Included.First());
    }

    void CloseGuide()
    {
        if(guide==null)return;
        var plan=guide;
        guide=null;
        ReturnBorrowed();
        GuideBar.Visibility=GuidePage.Visibility=ConfigPage.Visibility=Visibility.Collapsed;
        GuideBody.Children.Clear();
        FrameHostedPages(false);
        plan.Closed();
    }

    // Existing pages keep their own controls. The setup bar replaces their headers and file pickers.
    void FrameHostedPages(bool framed)
    {
        var classic=framed?Visibility.Collapsed:Visibility.Visible;
        foreach(var part in new FrameworkElement[]{WorkflowHeader,Mapping,NoticeBar,UpdateHeader,UpdateFileBar,UpdateNote,GroupHeader,GroupSettingsPanel,GroupBanner,GroupSummary,GroupScript,GroupApply})
            part.Visibility=classic;
        foreach(var part in new FrameworkElement[]{WorkflowPrevious,UpdatePrevious,GroupPrevious,GroupNext,GroupCounts})
            part.Visibility=framed?Visibility.Visible:Visibility.Collapsed;
    }

    void ShowScreen(GuideScreen screen)
    {
        if(guide==null)return;
        guide.Current=screen;
        Log.Info("Page",$"{Log.Plain(guide.Title)} > {Log.Plain(screen.Name)}");
        ReturnBorrowed();
        FrameHostedPages(true);
        var page=screen.Page??GuidePage;
        foreach(var other in GuidePages)other.Visibility=other==page?Visibility.Visible:Visibility.Collapsed;
        GuideHosted.Text=screen.Page==null?"":screen.Hint;
        GuideHosted.Visibility=screen.Page==null?Visibility.Collapsed:Visibility.Visible;
        if(screen.Page==null)
        {
            GuideQuestion.Text=screen.Question;
            GuideHint.Text=screen.Hint;
            GuideHint.Visibility=screen.Hint==""?Visibility.Collapsed:Visibility.Visible;
            GuideScroll.ScrollToTop();
        }
        DrawScreen();
        screen.Enter?.Invoke();
        UpdateAccess();
    }

    // Checks look at a page without pressing every button before it.
    internal GuideScreen? OpenStep=>guide?.Current;
    internal void ShowStep(string name)=>ShowScreen(guide!.Included.Last(s=>s.Name==name));

    internal void DrawScreen()
    {
        if(guide==null)return;
        guide.Drawing?.Invoke();
        if(guide.Rail)DrawRail();else DrawSteps();
        var screen=guide.Current;
        if(screen.Page!=null)return;
        string focused=Keyboard()is {} current?AutomationProperties.GetName(current):"";
        ReturnBorrowed();
        GuideBody.Children.Clear();
        if(guide.Waiting(screen) is {} first)DrawLocked(screen,first);
        else
        {
            if(screen.Title!=null)GuideQuestion.Text=screen.Title();
            screen.Draw?.Invoke(GuideBody);
        }
        CheckScreen();
        if(focused=="")return;
        // Keep keyboard users on the choice they just made.
        GuideBody.UpdateLayout();
        FindNamed(GuideBody,focused)?.Focus();
    }

    DependencyObject? Keyboard()=>System.Windows.Input.Keyboard.FocusedElement is FrameworkElement element && GuideBody.IsAncestorOf(element)?element:null;

    static UIElement? FindNamed(DependencyObject parent,string name)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is Control control && AutomationProperties.GetName(control)==name)return control;
            if(FindNamed(child,name) is {} found)return found;
        }
        return null;
    }

    internal void CheckScreen()
    {
        if(guide==null)return;
        var screen=guide.Current;
        var first=guide.Waiting(screen);
        var need=first==null?screen.Needs():null;
        var move=first==null?screen.Move?.Invoke():new($"Go to {first.Name}   →");
        GuideNext.Content=move?.Text??screen.Next;
        GuideNext.IsEnabled=GroupNext.IsEnabled=need==null;
        GuideOther.Content=move?.Other;
        GuideOther.Visibility=string.IsNullOrEmpty(move?.Other)?Visibility.Collapsed:Visibility.Visible;
        GuideNeeds.Text=need??"";
        GuideBack.Visibility=guide.Included[0]==screen?Visibility.Collapsed:Visibility.Visible;
    }

    // Shows what a later step contains and what it is waiting for. Nothing on it can be changed yet.
    void DrawLocked(GuideScreen screen,GuideScreen first)
    {
        GuideQuestion.Text=screen.Question;
        var steps=guide!.Included;
        var text=new StackPanel();
        text.Children.Add(new TextBlock{Text="Locked",FontSize=16,FontWeight=FontWeights.SemiBold});
        text.Children.Add(new TextBlock{Text=$"Finish step {Array.IndexOf(steps,first)+1}, {first.Name}, to open this one.",Foreground=Muted,LineHeight=20,Margin=new Thickness(0,3,0,0)});
        var row=new DockPanel();
        row.Children.Add(IconTile("\uE72E"));
        row.Children.Add(text);
        GuideBody.Children.Add(new Border{Background=Frozen("#F1F6F9"),CornerRadius=new CornerRadius(10),Padding=new Thickness(16,14,16,14),Child=row});
        if(screen.Contains.Length==0)return;
        Heading(GuideBody,"In this step",20);
        foreach(var line in screen.Contains)
        {
            var item=new DockPanel{Margin=new Thickness(0,0,0,6)};
            item.Children.Add(new TextBlock{Text="•",Width=18,Foreground=Muted});
            item.Children.Add(new TextBlock{Text=line,Foreground=Muted,LineHeight=20});
            GuideBody.Children.Add(item);
        }
    }

    void DrawRail()
    {
        bool focused=RailSteps.IsKeyboardFocusWithin;
        RailSteps.Children.Clear();
        var steps=guide!.Included;
        string group="";
        Button? here=null;
        for(int i=0;i<steps.Length;i++)
        {
            var step=steps[i];
            var first=guide.Waiting(step);
            bool now=step==guide.Current,done=step.Done();
            if(step.Group!=group)RailSteps.Children.Add(new TextBlock{Text=group=step.Group,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=Muted,Margin=new Thickness(10,i==0?8:12,0,3)});
            var mark=new TextBlock{Text=done?"\uE73E":first!=null?"\uE72E":(i+1).ToString(),Width=26,VerticalAlignment=VerticalAlignment.Center,
                FontSize=done || first!=null?13:14,FontWeight=FontWeights.SemiBold,Foreground=now?Brushes.White:done?Teal:Muted};
            if(done || first!=null)mark.FontFamily=Icons;
            var row=new DockPanel();
            row.Children.Add(mark);
            row.Children.Add(new TextBlock{Text=step.Name,Foreground=now?Brushes.White:first!=null?Muted:Ink,FontWeight=now?FontWeights.SemiBold:FontWeights.Normal,
                TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis});
            var button=new Button{Style=(Style)FindResource("GuideStepButton"),Tag=step,Margin=new Thickness(0,1,0,1),
                Content=new Border{CornerRadius=new CornerRadius(7),Padding=new Thickness(10,8,8,8),Background=now?SelectedEntry:Brushes.Transparent,Child=row},
                ToolTip=first!=null?$"Locked until {first.Name} is done":null};
            AutomationProperties.SetName(button,$"Step {i+1} of {steps.Length}: {step.Name}{(done?", complete":first!=null?", locked":"")}{(now?", current":"")}");
            button.Click+=(_,_)=>{if(running==null)ShowScreen(step);};
            RailSteps.Children.Add(button);
            if(now)here=button;
        }
        int at=Array.IndexOf(steps,guide.Current);
        GuideCount.Text=$"STEP {at+1} OF {steps.Length}     /     {guide.Current.Group.ToUpperInvariant()}";
        RailNote.Text=guide.Note();
        GuideRestart.Visibility=guide.CanRestart()?Visibility.Visible:Visibility.Collapsed;
        if(!focused || here==null)return;
        RailSteps.UpdateLayout();
        here.Focus();
    }

    void DrawSteps()
    {
        GuideSteps.Children.Clear();
        var steps=guide!.Included;
        int at=Array.IndexOf(steps,guide.Current);
        for(int i=0;i<steps.Length;i++)
        {
            var step=steps[i];
            GuideSteps.Children.Add(StepButton(step,step.Name,i,steps.Length,i<at,i==at,i<at,()=>ShowScreen(step)));
        }
    }

    // A hosted page shows results for one tenant, so return to the step before it.
    void TenantChangedInGuide(bool cleared)
    {
        if(cleared)ForgetMailbox();
        ForgetJobs();
        LearnUsernames();
        if(guide is not {} plan)return;
        plan.TenantChanged(cleared);
        if(guide!=plan)return;
        var steps=plan.Included;
        int at=Array.IndexOf(steps,plan.Current);
        while(at>0 && steps[at].Page!=null)at--;
        ShowScreen(steps[Math.Max(0,at)]);
    }

    async void GuideForward(object sender,RoutedEventArgs e)
    {
        if(guide is not {} plan || running!=null)return;
        var screen=plan.Current;
        if(plan.Waiting(screen) is {} first){ShowScreen(first);return;}
        if(screen.Needs()!=null)return;
        if(screen.Move?.Invoke().Run is {} run){run();return;}
        if(screen.Leave!=null && !await screen.Leave())
        {
            if(guide==plan)CheckScreen();
            return;
        }
        if(guide!=plan || plan.Current!=screen)return;
        if(plan.After(screen) is {} next)ShowScreen(next);
        else Back(sender,e);
    }

    void GuideSideways(object sender,RoutedEventArgs e)
    {
        if(guide!=null && running==null && guide.Waiting(guide.Current)==null)guide.Current.Move?.Invoke().OtherRun?.Invoke();
    }

    void GuideBackward(object sender,RoutedEventArgs e)
    {
        if(guide==null || running!=null)return;
        var steps=guide.Included;
        int at=Array.IndexOf(steps,guide.Current);
        if(at>0)ShowScreen(steps[at-1]);
    }

    // Uses an existing control inside a step and puts it back afterwards.
    void Borrow(FrameworkElement item,Panel target)
    {
        var home=(Panel)item.Parent;
        borrowed.Add((item,home,home.Children.IndexOf(item)));
        home.Children.Remove(item);
        target.Children.Add(item);
    }

    void ReturnBorrowed()
    {
        for(int i=borrowed.Count-1;i>=0;i--)
        {
            var (item,home,index)=borrowed[i];
            (item.Parent as Panel)?.Children.Remove(item);
            home.Children.Insert(index,item);
        }
        borrowed.Clear();
    }

    // ---- Building blocks shared by every guided setup ----

    Panel CardGrid(StackPanel body,int count)
    {
        var grid=new UniformGrid{Columns=count,Margin=new Thickness(-6,-6,-6,0)};
        body.Children.Add(grid);
        return grid;
    }

    void Choice(Panel body,string icon,string title,string detail,bool chosen,Action pick,string note="",bool warn=false,bool offered=true)=>
        Place(body,Card(new RadioButton{Style=(Style)FindResource("BrandChoice"),GroupName=Guid.NewGuid().ToString("N"),IsChecked=chosen,IsEnabled=offered},icon,title,detail,note,warn,pick));

    // A smaller card, for pages with several questions. The detail says what the answer means.
    void Answer(Panel body,string title,string detail,bool chosen,Action pick)
    {
        var card=Card(new RadioButton{Style=(Style)FindResource("BrandChoice"),GroupName=Guid.NewGuid().ToString("N"),IsChecked=chosen,Padding=new Thickness(14,10,12,11)},
            "",title,detail,"",false,pick);
        ((TextBlock)((StackPanel)((DockPanel)card.Content).Children[0]).Children[0]).FontSize=15;
        Place(body,card);
    }

    void Option(Panel body,string icon,string title,string detail,bool chosen,Action<bool> pick,string note="",bool warn=false,bool offered=true)
    {
        var box=new CheckBox{Style=(Style)FindResource("CheckChoice"),IsChecked=chosen,IsEnabled=offered};
        Place(body,Card(box,icon,title,detail,note,warn,()=>pick(box.IsChecked==true)));
    }

    static void Place(Panel body,FrameworkElement card)
    {
        card.Margin=body is UniformGrid?new Thickness(6):new Thickness(0,0,0,10);
        body.Children.Add(card);
    }

    ToggleButton Card(ToggleButton card,string icon,string title,string detail,string note,bool warn,Action pick,Border[]? tags=null)
    {
        var text=new StackPanel{Margin=new Thickness(0,0,24,0)};
        var name=new TextBlock{Text=title,FontSize=16,FontWeight=FontWeights.SemiBold,Foreground=Ink};
        if(tags is not {Length:>0})text.Children.Add(name);
        else
        {
            var line=new WrapPanel();
            line.Children.Add(name);
            foreach(var tag in tags){tag.Margin=new Thickness(10,0,0,0);line.Children.Add(tag);}
            text.Children.Add(line);
        }
        if(detail!="")text.Children.Add(new TextBlock{Text=detail,Foreground=Muted,LineHeight=20,Margin=new Thickness(0,3,0,0)});
        if(note!="")text.Children.Add(new TextBlock{Text=note,FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=warn?Amber:Teal,Margin=new Thickness(0,6,0,0)});
        var row=new DockPanel();
        if(icon!="")row.Children.Add(IconTile(icon));
        row.Children.Add(text);
        card.Content=row;
        AutomationProperties.SetName(card,title);
        AutomationProperties.SetHelpText(card,string.Join(" ",(tags??[]).Select(t=>((TextBlock)t.Child).Text+".").Append(detail).Append(note).Where(t=>t!="")));
        card.Click+=(_,_)=>{pick();DrawScreen();};
        return card;
    }

    static Border IconTile(string icon,double size=40)
    {
        var tile=new Border{Background=Frozen("#DBF0EC"),CornerRadius=new CornerRadius(10),Width=size,Height=size,Margin=new Thickness(0,0,14,0),VerticalAlignment=VerticalAlignment.Top,
            Child=new TextBlock{FontFamily=Icons,Text=icon,FontSize=size/2,Foreground=Teal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
        DockPanel.SetDock(tile,Dock.Left);
        return tile;
    }

    static TextBlock Heading(Panel body,string text,double top=18)
    {
        var block=new TextBlock{Text=text,FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,top,0,8)};
        body.Children.Add(block);
        return block;
    }

    static TextBlock Words(Panel body,string text,bool muted=true,double top=0)
    {
        var block=new TextBlock{Text=text,Foreground=muted?Muted:Ink,LineHeight=21,Margin=new Thickness(0,top,0,8)};
        body.Children.Add(block);
        return block;
    }

    // Text with **bold** words and [links](target). A target is a web address or a name in links.
    TextBlock Rich(Panel body,string text,bool muted=false,double top=0,Dictionary<string,Action>? links=null)
    {
        var block=new TextBlock{Foreground=muted?Muted:Ink,LineHeight=21,Margin=new Thickness(0,top,0,8)};
        int at=0;
        foreach(Match part in Regex.Matches(text,@"\*\*(.+?)\*\*|\[(.+?)\]\((.+?)\)"))
        {
            if(part.Index>at)block.Inlines.Add(new Run(text[at..part.Index]));
            at=part.Index+part.Length;
            if(part.Groups[1].Success){block.Inlines.Add(new Run(part.Groups[1].Value){FontWeight=FontWeights.SemiBold,Foreground=Ink});continue;}
            string target=part.Groups[3].Value;
            var link=new Hyperlink(new Run(part.Groups[2].Value)){Foreground=Teal,Tag=target};
            if(target.StartsWith("https://"))link.ToolTip=target;
            link.Click+=(_,_)=>{if(links?.GetValueOrDefault(target) is {} run)run();else OpenWeb(target);};
            block.Inlines.Add(link);
        }
        if(at<text.Length)block.Inlines.Add(new Run(text[at..]));
        body.Children.Add(block);
        return block;
    }

    void Numbered(Panel body,Dictionary<string,Action>? links,params string[] lines)
    {
        for(int i=0;i<lines.Length;i++)NumberedStep(body,i+1,lines[i],links,6);
    }

    // A numbered step. More can be added below its text.
    StackPanel NumberedStep(Panel body,int number,string text,Dictionary<string,Action>? links=null,double below=14)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,0,below)};
        var badge=new Border{Width=26,Height=26,CornerRadius=new CornerRadius(13),Background=Pale,Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Top,
            Child=new TextBlock{Text=number.ToString(),FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Teal,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
        DockPanel.SetDock(badge,Dock.Left);
        row.Children.Add(badge);
        var inside=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        Rich(inside,text,links:links).Margin=new Thickness(0,2,0,2);
        row.Children.Add(inside);
        body.Children.Add(row);
        return inside;
    }

    void OpenWeb(string url)
    {
        try{using var browser=System.Diagnostics.Process.Start(new ProcessStartInfo(url){UseShellExecute=true});}
        catch(Exception){Status.Text="Open "+url+" in your browser.";}
    }

    static readonly Style NoteStyle=new(typeof(Border)){Triggers={new Trigger{Property=CompactView.TightProperty,Value=true,Setters={new Setter(VisibilityProperty,Visibility.Collapsed)}}}};

    static void Tip(Panel body,string text,bool warn=false)
    {
        var note=new Border{Background=warn?AmberFill:Pale,CornerRadius=new CornerRadius(8),Padding=new Thickness(14,10,14,10),Margin=new Thickness(0,14,0,0),
            Child=new TextBlock{Text=text,Foreground=warn?Amber:Frozen("#164F55"),LineHeight=20}};
        if(!warn)
        {
            // Warnings always stay on the page.
            note.SetValue(CompactView.NoteProperty,text);
            note.Style=NoteStyle;
        }
        body.Children.Add(note);
    }

    Button Action(Panel body,string text,Action run,bool quiet=true)
    {
        var button=new Button{Content=text,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,8,6)};
        button.Style=(Style)(quiet?Resources["Quiet"]:Resources[typeof(Button)]);
        button.Click+=(_,_)=>run();
        body.Children.Add(button);
        return button;
    }

    static WrapPanel Actions(Panel body,double top=6)
    {
        var row=new WrapPanel{Margin=new Thickness(0,top,0,0)};
        body.Children.Add(row);
        return row;
    }

    // Label on the left, control on the right, with an optional state mark.
    static void Row(Panel body,string label,string detail,FrameworkElement control,bool? ok=null)
    {
        var grid=new Grid{Margin=new Thickness(0,0,0,10)};
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(26)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1.15,GridUnitType.Star)});
        if(ok!=null)grid.Children.Add(new TextBlock{Text=ok==true?"\uE73E":"\uE7BA",FontFamily=Icons,FontSize=15,Foreground=ok==true?Teal:Frozen("#9A6204"),VerticalAlignment=VerticalAlignment.Center});
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(ok==null?-26:0,0,14,0)};
        text.Children.Add(new TextBlock{Text=label,FontWeight=FontWeights.SemiBold});
        if(detail!="")text.Children.Add(new TextBlock{Text=detail,FontSize=13,Foreground=Muted});
        Grid.SetColumn(text,1);
        Grid.SetColumn(control,2);
        control.VerticalAlignment=VerticalAlignment.Center;
        if(string.IsNullOrEmpty(AutomationProperties.GetName(control)))AutomationProperties.SetName(control,label);
        grid.Children.Add(text);
        grid.Children.Add(control);
        body.Children.Add(grid);
    }

    // A second view of an existing list, so detection and validation stay in one place.
    ComboBox Mirror(ComboBox source)
    {
        var box=new ComboBox{ItemsSource=source.ItemsSource??source.Items.OfType<ComboBoxItem>().Select(i=>i.Content).ToArray(),SelectedIndex=source.SelectedIndex,Margin=new Thickness(0)};
        AutomationProperties.SetName(box,AutomationProperties.GetName(source));
        box.SelectionChanged+=(_,_)=>{
            if(source.SelectedIndex==box.SelectedIndex)return;
            source.SelectedIndex=box.SelectedIndex;
            DrawScreen();
        };
        return box;
    }

    // Typing only updates the answer. Redrawing here would move the cursor.
    TextBox Input(string name,string value,Action<string> set,string hint="")
    {
        var box=new TextBox{Text=value,ToolTip=hint==""?null:hint,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(box,name);
        box.TextChanged+=(_,_)=>{set(box.Text.Trim());CheckScreen();};
        return box;
    }

    ComboBox Pick(string name,IEnumerable<string> items,string? chosen,Action<string> set)
    {
        var box=new ComboBox{ItemsSource=items.ToArray(),SelectedItem=chosen,Margin=new Thickness(0),VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(box,name);
        box.SelectionChanged+=(_,_)=>{if(box.SelectedItem is string item){set(item);DrawScreen();}};
        return box;
    }

    static Border FileSummary(string name,string detail,string icon="\uE9F9")
    {
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        text.Children.Add(new TextBlock{Text=name,FontWeight=FontWeights.SemiBold,FontSize=15,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis});
        text.Children.Add(new TextBlock{Text=detail,Foreground=Muted,FontSize=13,Margin=new Thickness(0,2,0,0)});
        var row=new DockPanel();
        row.Children.Add(IconTile(icon));
        row.Children.Add(text);
        return new Border{Background=Frozen("#F4F9FA"),BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(14,12,14,12),Child=row};
    }

    // Shows which columns a file needs, with an example row.
    static void ColumnPreview(Panel body,IEnumerable<(string Name,string Example,string Meaning)> columns,string first="Column",string second="Example",string third="What goes in it")
    {
        var table=new Grid();
        table.ColumnDefinitions.Add(new(){Width=new GridLength(170)});
        table.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        table.ColumnDefinitions.Add(new(){Width=new GridLength(1.35,GridUnitType.Star)});
        void Cell(int row,int column,string text,bool head=false)
        {
            var cell=new Border{BorderBrush=Frozen("#E6EEF3"),BorderThickness=new Thickness(0,0,0,1),Background=head?Frozen("#F1F6F9"):Brushes.Transparent,Padding=new Thickness(12,7,12,7),
                Child=new TextBlock{Text=text,FontSize=13,Foreground=head?Muted:column==0?Ink:Frozen("#405970"),FontWeight=head||column==0?FontWeights.SemiBold:FontWeights.Normal}};
            Grid.SetRow(cell,row);
            Grid.SetColumn(cell,column);
            table.Children.Add(cell);
        }
        table.RowDefinitions.Add(new());
        Cell(0,0,first,true);Cell(0,1,second,true);Cell(0,2,third,true);
        int index=1;
        foreach(var (name,example,meaning) in columns)
        {
            table.RowDefinitions.Add(new());
            Cell(index,0,name);Cell(index,1,example);Cell(index,2,meaning);
            index++;
        }
        body.Children.Add(new Border{BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Child=table});
    }
}
