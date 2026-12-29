using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Eeid;

// The card in the middle of the window while the app waits. It shows at once when someone has to go to the browser,
// and after a moment for everything else, so quick answers never make it flash.
public partial class MainWindow
{
    sealed class Wait
    {
        internal string Title="",Detail="",Live="",StopText="Stop",StepNote="",Left="";
        internal string[] Steps=[];
        internal int Step,Done,Total;
        internal bool Stopping,Slow;
        // Someone has to do something in the browser. The page is known once it is open.
        internal (string Title,string Detail,string Stop)? Browser;
        internal Uri? Page;
        // The answer is a problem. The card stays until it is closed.
        internal Action? Retry;
        internal bool Failed;
    }

    internal const string KeepOpen="Keep the app open. Stopping won’t undo changes.";
    internal TimeSpan WaitDelay {get;set;}=TimeSpan.FromMilliseconds(500);
    internal bool Working=>running!=null;
    Wait wait=new();
    IInputElement? focusBefore;
    long waitHidden;
    readonly DispatcherTimer waitSoon=new(),waitSlow=new(){Interval=TimeSpan.FromSeconds(12)};

    void SetupWaiting()
    {
        waitSoon.Tick+=(_,_)=>{waitSoon.Stop();if(running!=null)ShowWait();};
        waitSlow.Tick+=(_,_)=>{waitSlow.Stop();wait.Slow=true;DrawWait();};
        // Any change around it: the window, the PowerShell panel, or a dialog that opens or closes. A panel that
        // comes back at the height it had before reports no new size, so watching sizes isn't enough.
        CompactView.SetPlaced(WaitShade,true);
        CompactView.SetPlaced(WaitCard,true);
        WaitPanel.LayoutUpdated+=(_,_)=>{PlacePopups();PlaceWait();};
        // What a task reports at the bottom of the window also shows on the card.
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock)).AddValueChanged(Status,(_,_)=>{
            if(running==null || wait.Stopping)return;
            string said=Regex.Replace(Status.Text,@"\s{2,}"," ").TrimEnd('…');
            if(said==wait.Title || wait.Total>0)return;
            wait.Live=said;
            Moved();
        });
        Graph.Browser=page=>Dispatcher.InvokeAsync(()=>OnBrowser(page));
    }

    // "Creating the theme. This can take a minute…" becomes a title and a line below it.
    void StartWait(string message,string? detail,string? stop)
    {
        // One task right after another keeps the card where it is.
        bool still=WaitPanel.Visibility==Visibility.Visible || Environment.TickCount64-waitHidden<100;
        int end=message.IndexOf(". ",StringComparison.Ordinal);
        wait=new(){Title=(end<0?message:message[..end]).TrimEnd('…'),Detail=detail??(end<0?"":message[(end+2)..].TrimEnd('…')+"."),StopText=stop??"Stop"};
        if(!still)focusBefore=System.Windows.Input.Keyboard.FocusedElement;
        waitSlow.Stop();
        waitSlow.Start();
        if(still || WaitDelay==TimeSpan.Zero)ShowWait();
        else{waitSoon.Interval=WaitDelay;waitSoon.Stop();waitSoon.Start();}
    }

    void EndWait()
    {
        waitSoon.Stop();
        waitSlow.Stop();
        HideWait();
    }

    void ShowWait()
    {
        waitSoon.Stop();
        bool first=WaitPanel.Visibility!=Visibility.Visible;
        WaitPanel.Visibility=Visibility.Visible;
        DrawWait();
        PlaceWait();
        // Not every computer wants movement. Without it, the ring just stands still.
        bool moves=SystemParameters.ClientAreaAnimation && IsVisible;
        if(first && moves)
        {
            WaitPanel.BeginAnimation(OpacityProperty,new DoubleAnimation(0,1,TimeSpan.FromMilliseconds(160)));
            WaitTurn.BeginAnimation(RotateTransform.AngleProperty,new DoubleAnimation(0,360,TimeSpan.FromSeconds(1.1)){RepeatBehavior=RepeatBehavior.Forever});
        }
        // Typing in a PowerShell tab goes on.
        if(first && !ShellPanel.IsKeyboardFocusWithin)WaitCard.Focus();
    }

    void HideWait()
    {
        if(WaitPanel.Visibility!=Visibility.Visible)return;
        bool ours=WaitPanel.IsKeyboardFocusWithin;
        WaitPanel.Visibility=Visibility.Collapsed;
        WaitPanel.BeginAnimation(OpacityProperty,null);
        WaitTurn.BeginAnimation(RotateTransform.AngleProperty,null);
        waitHidden=Environment.TickCount64;
        if(ours && focusBefore is UIElement{IsVisible:true} back)
            _=Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>{if(running==null && back.IsEnabled && WaitPanel.Visibility!=Visibility.Visible)back.Focus();});
    }

    // The task said something new, so it isn't stuck.
    void Moved()
    {
        wait.Slow=false;
        waitSlow.Stop();
        waitSlow.Start();
        DrawWait();
    }

    // "Updating people, 120 of 500", with a bar.
    internal void Count(string title,int done,int total,string after="")
    {
        (wait.Title,wait.Done,wait.Total,wait.Steps)=(title,done,total,[]);
        Status.Text=$"{title}   {done:N0} of {total:N0}{after}";
        Moved();
    }

    // Reading a tenant takes a while, so each part gets a tick when it is done.
    internal void ReadSteps(string title,params string[] steps)
    {
        (wait.Title,wait.Detail,wait.Live,wait.Total,wait.Steps,wait.Step,wait.StepNote)=(title,"","",0,steps,0,"");
        Moved();
    }

    internal void ReadStep(int step,string note="")
    {
        (wait.Step,wait.StepNote)=(Math.Max(wait.Step,step),note);
        Moved();
    }

    // ---- The browser ----

    // Someone has to go on in the browser, so the card says so right away.
    void Browse(string title,string detail,string stop="Cancel")
    {
        (wait.Browser,wait.Page)=((title,detail,stop),null);
        waitSlow.Stop();
        ShowWait();
    }

    internal void OnBrowser(Uri? page)
    {
        if(running==null)return;
        if(page!=null)
        {
            // A task found out on its way that it needs a permission.
            if(wait.Browser==null)Browse("Approve access in your browser","Microsoft asks for the permission this needs. Nothing is granted until you accept.");
            wait.Page=page;
        }
        else
        {
            (wait.Browser,wait.Page)=(null,null);
            // Back from the browser. Windows may only light up the taskbar button.
            if(IsVisible)Activate();
        }
        Moved();
    }

    void OpenPageAgain(object sender,RoutedEventArgs e)
    {
        if(wait.Page is {} page)WaitCopied.Text=Graph.OpenPage(page)?"":"No browser could be opened. Copy the link instead.";
        ShowCopied();
    }

    void CopyPage(object sender,RoutedEventArgs e)
    {
        if(wait.Page is not {} page)return;
        try{Clipboard.SetText(page.AbsoluteUri);WaitCopied.Text="Copied. Paste it into the browser window you want to use.";}
        catch(System.Runtime.InteropServices.ExternalException){WaitCopied.Text="Couldn’t copy. Another program is using the clipboard.";}
        ShowCopied();
    }

    void ShowCopied()=>WaitCopied.Visibility=WaitCopied.Text==""?Visibility.Collapsed:Visibility.Visible;

    // ---- Problems and stopping ----

    // For a wait that someone was watching. It would be easy to miss at the bottom of the window.
    internal void ShowProblem(string title,string detail,Action retry)
    {
        const string known="Sign-in failed. ";
        wait=new(){Title=title,Detail=detail.StartsWith(known)?detail[known.Length..]:detail,Failed=true,Retry=retry,StopText="Close"};
        ShowWait();
        WaitRetry.Focus();
    }

    void Cancel(object sender, RoutedEventArgs e)
    {
        if(wait.Failed){HideWait();return;}
        StopRunning("Stopping. Waiting for requests already sent…");
    }

    void TryAgain(object sender,RoutedEventArgs e)
    {
        if(wait.Retry is not {} retry)return;
        HideWait();
        retry();
    }

    void StopRunning(string said)
    {
        if(running==null)return;
        // The text comes first, because a task can end right inside Cancel and has the last word.
        wait.Stopping=true;
        Status.Text=said;
        DrawWait();
        running.Cancel();
    }

    void WaitKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape || !Stop.IsEnabled)return;
        e.Handled=true;
        Cancel(this,e);
    }

    // ---- Drawing ----

    void DrawWait()
    {
        if(WaitPanel.Visibility!=Visibility.Visible)return;
        static Visibility If(bool shown)=>shown?Visibility.Visible:Visibility.Collapsed;
        var browser=wait.Stopping?null:wait.Browser;
        string before=WaitTitle.Text;
        WaitTitle.Text=wait.Stopping?"Stopping":browser?.Title??wait.Title;
        WaitDetail.Text=wait.Stopping?"Waiting for requests that were already sent.":browser?.Detail??wait.Detail;
        WaitDetail.Visibility=If(WaitDetail.Text!="");

        bool plain=browser==null && !wait.Stopping && !wait.Failed;
        WaitLive.Text=wait.Total>0?$"{wait.Done:N0} of {wait.Total:N0}"+(wait.Left==""?"":"\n"+wait.Left):wait.Live;
        WaitLive.Visibility=If(plain && wait.Steps.Length==0 && WaitLive.Text!="");
        Meter.Visibility=If(plain && wait.Total>0);
        (Meter.Maximum,Meter.Value)=(Math.Max(1,wait.Total),Math.Min(wait.Done,wait.Total));
        WaitSlow.Visibility=If(plain && wait.Slow);

        WaitSteps.Visibility=If(plain && wait.Steps.Length>0);
        WaitSteps.Children.Clear();
        for(int i=0;i<wait.Steps.Length;i++)
        {
            bool done=i<wait.Step,now=i==wait.Step;
            var row=new DockPanel{Margin=new Thickness(0,0,0,9)};
            row.Children.Add(new TextBlock{Text=done?"\uE73E":now?"\uE76C":"",FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=12,Width=26,Foreground=Teal,VerticalAlignment=VerticalAlignment.Center});
            if(now && wait.StepNote!="")
            {
                var note=new TextBlock{Text=wait.StepNote,FontSize=13,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(10,0,0,0)};
                DockPanel.SetDock(note,Dock.Right);
                row.Children.Add(note);
            }
            row.Children.Add(new TextBlock{Text=wait.Steps[i],Foreground=done || now?Ink:Muted,FontWeight=now?FontWeights.SemiBold:FontWeights.Normal,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis});
            WaitSteps.Children.Add(row);
        }

        WaitLinks.Visibility=If(browser!=null && wait.Page!=null);
        if(WaitLinks.Visibility!=Visibility.Visible)WaitCopied.Text="";
        ShowCopied();
        WaitArc.Visibility=If(!wait.Failed);
        WaitTrack.Stroke=wait.Failed?Frozen("#F3DFB4"):Frozen("#DCEBEA");
        WaitTrack.Fill=wait.Failed?Frozen("#FFF3D9"):Brushes.Transparent;
        WaitGlyph.Text=wait.Failed?"\uE7BA":"\uE774";
        WaitGlyph.Foreground=wait.Failed?Frozen("#9A6204"):Teal;
        WaitGlyph.Visibility=If(wait.Failed || browser!=null);
        WaitMark.Visibility=If(!wait.Failed && browser==null);
        Stop.Content=browser?.Stop??wait.StopText;
        Stop.IsEnabled=!wait.Stopping;
        WaitRetry.Visibility=If(wait.Failed && wait.Retry!=null);

        AutomationProperties.SetName(WaitCard,$"{WaitTitle.Text}. {WaitDetail.Text}".Trim());
        if(before!=WaitTitle.Text)(UIElementAutomationPeer.FromElement(WaitTitle)??UIElementAutomationPeer.CreatePeerForElement(WaitTitle))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    // The footer and the PowerShell panel stay free, unless a dialog already covers them.
    void PlaceWait()
    {
        if(WaitPanel.Visibility!=Visibility.Visible)return;
        bool covered=new UIElement[]{SignInDialog,DesignPanel,SnapshotPanel,AboutDialog,PreferencesDialog,AccessDialog,FlowDialog,ThemeDialog,ModernDialog,Login}.Any(d=>d.Visibility==Visibility.Visible);
        double below=covered?ScriptPopups.Max(p=>p.Margin.Bottom):Foot.ActualHeight+(ShellPanel.Visibility==Visibility.Visible?ShellPanel.ActualHeight:0);
        WaitShade.Margin=new Thickness(0,0,0,below);
        // With a tall PowerShell panel, the card may stand in front of it.
        bool fits=WaitCard.ActualHeight+32<=WaitPanel.ActualHeight-below;
        WaitCard.Margin=new Thickness(0,0,0,fits?below:0);
    }
}
