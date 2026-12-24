using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Eeid;

internal record GuideStep(string Icon,string Title,string Detail,string Font="Segoe MDL2 Assets");

public partial class RequirementsGuide : UserControl
{
    readonly bool username;
    readonly Companion? companion;
    readonly MainWindow main;
    readonly Graph? directory;
    Guid? client;
    SignInReview? shown;
    CancellationTokenSource? checking;

    // The same window describes one of the companion apps.
    internal RequirementsGuide(MainWindow owner,Companion app)
    {
        InitializeComponent();
        Resources.MergedDictionaries.Add(owner.Resources);
        main=owner;
        companion=app;
        Eyebrow.Text="COMPANION APP     /     OPEN SOURCE";
        GuideTitle.Text=app.Name;
        Dismiss.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,"Close");
        Heading2.Text=app.Question;
        Passkeys.ItemsSource=app.Steps;
        Tip2.Inlines.Clear();
        Tip2.Inlines.Add(new System.Windows.Documents.Bold(new System.Windows.Documents.Run(app.Lead)));
        Tip2.Inlines.Add("   "+app.Tip);
        OnlyPage(SecondTab);
    }

    void OnlyPage(TabItem page)
    {
        foreach(TabItem tab in Pages.Items)tab.Visibility=Visibility.Collapsed;
        Pages.Tag="Single";
        Pages.SelectedItem=page;
    }

    void OpenPortal(object sender,RoutedEventArgs e)=>new RequirementsGuide(main,Companion.Portal).ShowGuide(Window.GetWindow(this)??main);

    internal RequirementsGuide(MainWindow owner,Graph? directory,Guid? client,bool username=false,bool passkeys=false)
    {
        InitializeComponent();
        Resources.MergedDictionaries.Add(owner.Resources);
        this.directory=directory;
        this.client=client;
        main=owner;
        this.username=username;
        if(username){ConfigureUsername();return;}
        Methods.ItemsSource=new GuideStep[]{
            new("\uE72E","Password  →  Email code, SMS or authenticator app",
                "Turn on the methods for your customers in Entra, under Authentication methods."),
            new("\uE715","Email one-time passcode  →  SMS or authenticator app",
                "An email code can’t count twice. Test one of the others before switching to email OTP."),
            new("\uE716","Social or federated account  →  Check the provider",
                "Email codes, SMS and authenticator apps can work. Test your provider with the app. These accounts can’t use External ID passkeys.")
        };
        Passkeys.ItemsSource=new GuideStep[]{
            new("\uE77B","Start with a local password account",
                "Customers who sign in with an email code or a social account can’t use them yet."),
            new("\uE774","Set up your own sign-in domain",
                "A passkey works only on the custom URL domain where it was created."),
            new("\uE8D7","Give customers a page to manage them",
                "Microsoft has no built-in page for this. Account Portal is a ready-made one you host."),
            new("\uE73E","Complete MFA before registering",
                "Customers pass another second factor first, so test that one before passkeys.")
        };
        Pilot.ItemsSource=new GuideStep[]{
            new("1","Create the policy in report-only mode",
                "Nobody is asked for anything new. In an external tenant a policy includes all users, so leave out your emergency accounts.","Segoe UI Semibold"),
            new("2","Read the sign-in logs",
                "Sign in to your apps, then see who would be asked for MFA. Check that every app’s customers have a second factor they can use.","Segoe UI Semibold"),
            new("3","Turn it on and sign in again",
                "Test each customer sign-in method. Check the app, the policy result and the MFA result in the logs.","Segoe UI Semibold")
        };
        SecondTab.Visibility=Visibility.Collapsed;
        if(passkeys)
        {
            GuideTitle.Text="Passkeys for customers";
            Ready.Visibility=Visibility.Visible;
            OnlyPage(SecondTab);
            return;
        }
        if(directory==null)ReviewTab.Visibility=Visibility.Collapsed;
        else
        {
            Tenant.Text=directory.Tenant.Name;
            var apps=main.CustomerApps.Select(a=>new AppEntry(a.Id,a.Name)).ToList();
            if(client is {} asked && apps.All(a=>a.Id!=asked))apps.Insert(0,new(asked,asked.ToString()));
            if(client==null)apps.Insert(0,new(Guid.Empty,"Choose an app"));
            AppChoice.ItemsSource=apps;
            AppChoice.SelectedValue=client??Guid.Empty;
            AppRow.Visibility=apps.Count>1 || client!=null?Visibility.Visible:Visibility.Collapsed;
            NameTarget();
            Pages.SelectedItem=ReviewTab;
            main.KeepFold(FactorFold,"review.factors");
            main.KeepFold(PolicyFold,"review.policies");
            if(main.KnownPolicies is {} known)Present(known);
        }
    }

    sealed record AppEntry(Guid Id,string Name);

    void NameTarget()=>Target.Text="Tenant  ·  "+directory!.Tenant.Id+(client.HasValue?"\nClient ID  ·  "+client:"");

    void ChangeApp(object sender,SelectionChangedEventArgs e)
    {
        if(AppChoice.SelectedValue is not Guid id || directory==null)return;
        client=id==Guid.Empty?null:id;
        NameTarget();
        if(shown!=null)Present(shown);
    }

    void ShowVerdict(SignInReview result)
    {
        Verdict.Visibility=client.HasValue && (result.Raw!=null || !result.Complete)?Visibility.Visible:Visibility.Collapsed;
        if(Verdict.Visibility!=Visibility.Visible)return;
        var found=result.For(client!.Value);
        string? blocked=found.Blocked(result.Methods,main.StartsWithCode(client!.Value));
        VerdictTitle.Text=found.Title;
        VerdictDetail.Text=found.Detail;
        VerdictWarning.Text=blocked??"";
        VerdictWarning.Visibility=blocked==null?Visibility.Collapsed:Visibility.Visible;
        bool good=found.Answer==MfaAnswer.Required && blocked==null,unknown=found.Answer==MfaAnswer.Unknown;
        VerdictIcon.Text=good?"\uE73E":unknown?"\uE9CE":"\uE7BA";
        static SolidColorBrush Paint(string color)=>(SolidColorBrush)new BrushConverter().ConvertFrom(color)!;
        VerdictIcon.Foreground=Paint(good?"#126C69":unknown?"#52677C":"#9A6204");
        Verdict.Background=Paint(good?"#DDF2EE":unknown?"#EEF4F8":"#FFF3D9");
    }

    void OpenPasskeys(object sender,RoutedEventArgs e)=>
        new RequirementsGuide(main,null,null,passkeys:true).ShowGuide(Window.GetWindow(this)??main);

    internal void ShowGuide(Window owner)
    {
        var dialog=new Window{
            Owner=owner,Content=this,Title=GuideTitle.Text,
            Width=716,MinHeight=Pages.Tag==null?640:560,SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
            ResizeMode=ResizeMode.NoResize,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent
        };
        dialog.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;dialog.Close();}};
        dialog.Closing+=(_,args)=>{
            if(checking==null)return;
            args.Cancel=true;
            checking.Cancel();
        };
        dialog.ContentRendered+=(_,_)=>{if(!((TabItem)Pages.SelectedItem).Focus())Done.Focus();};
        main.FitDialog(dialog);
        dialog.ShowDialog();
    }

    void DragHeader(object sender,MouseButtonEventArgs e)
    {
        if(e.LeftButton==MouseButtonState.Pressed)Window.GetWindow(this)?.DragMove();
    }

    void CloseGuide(object sender,RoutedEventArgs e)=>Window.GetWindow(this)?.Close();

    void ChangePage(object sender,SelectionChangedEventArgs e)
    {
        if(e.Source!=Pages || Docs==null)return;
        Docs.Content=companion!=null?"Open on GitHub  ↗":username?"Username documentation  ↗":Pages.SelectedIndex==1?"Passkey setup and sample  ↗":"MFA documentation  ↗";
        (Pages.Template?.FindName("PageScroll",Pages) as ScrollViewer)?.ScrollToTop();
    }

    void OpenDocs(object sender,RoutedEventArgs e)
    {
        var page=username?"how-to-sign-in-alias":Pages.SelectedIndex==1?"how-to-sign-in-with-passkey":"how-to-multifactor-authentication-customers";
        try{Process.Start(new ProcessStartInfo(companion?.Url??"https://learn.microsoft.com/en-us/entra/external-id/customers/"+page){UseShellExecute=true});}
        catch(Exception){Docs.Content="Couldn’t open the browser. Retry  ↗";}
    }

    async void CheckPolicy(object sender,RoutedEventArgs e)
    {
        if(checking!=null || directory==null)return;
        using var source=new CancellationTokenSource();
        checking=source;
        Check.IsEnabled=false;
        Done.Content="Cancel";
        CheckIntro.Visibility=FactorFold.Visibility=PolicyFold.Visibility=Verdict.Visibility=Visibility.Collapsed;
        shown=null;
        Policies.ItemsSource=MethodStates.ItemsSource=null;
        PolicySummary.Text="";
        ReviewStatus.Text="Checking method settings and Conditional Access…";
        try
        {
            var result=await directory.Requirements(client,source.Token);
            source.Token.ThrowIfCancellationRequested();
            main.KeepPolicies(directory,result);
            Present(result);
        }
        catch(OperationCanceledException){ReviewStatus.Text="Review canceled. No changes made.";}
        catch(Exception){ReviewStatus.Text="Couldn’t verify this tenant. Check your connection and access, then retry.";}
        finally
        {
            checking=null;
            Check.IsEnabled=true;
            Done.Content="Done";
            if(MethodStates.ItemsSource==null)CheckIntro.Visibility=Visibility.Visible;
        }
    }

    internal void Present(SignInReview result)
    {
        shown=result;
        ShowVerdict(result);
        var policies=result.Raw?.Select(p=>Graph.DescribePolicy(p,client)).OfType<PolicyEvidence>().ToList()??result.Policies;
        CheckIntro.Visibility=Visibility.Collapsed;
        Check.Content="Check again";
        ReviewStatus.Text="Policy settings alone can’t confirm enrollment or enforcement.";
        MethodStates.ItemsSource=result.Methods.Select(m=>State(m.Name,m.State switch{
            "enabled for all"=>Chips.Make("On",Tone.Good),
            "enabled · check targeting"=>Chips.Make("On for some",Tone.Warn,"Not everyone is included. Check the targets in Entra."),
            "codes not allowed"=>Chips.Make("Codes off",Tone.Warn,"Customers type a code, and this method doesn’t allow codes yet."),
            "disabled"=>Chips.Make("Off"),_=>Chips.Make("Not checked")})).ToArray();
        int ready=result.Methods.Count(m=>m.State.StartsWith("enabled"));
        FactorFold.Tag=ready==0?"None on":$"{ready} on";
        DefaultsRow.Content=State("Security defaults",result.Defaults switch{true=>Chips.Make("On"),false=>Chips.Make("Off"),_=>Chips.Make("Not checked")});
        PolicyFold.Tag=!result.Complete?"Not complete":policies.Count==0?"None ask for MFA":policies.Count==1?"1 asks for MFA":policies.Count+" ask for MFA";
        FactorFold.Visibility=PolicyFold.Visibility=Visibility.Visible;
        Policies.ItemsSource=policies;
        PolicySummary.Text=!result.Complete?"Incomplete policy review. Check Policy.Read.All and your Entra role.":
            policies.Count==0?"No MFA or authentication strength policy was found.":"";
        PolicySummary.Visibility=PolicySummary.Text==""?Visibility.Collapsed:Visibility.Visible;
        Caveat.Visibility=policies.Count==0?Visibility.Collapsed:Visibility.Visible;
    }

    // One setting on a line: its name, then a chip.
    static DockPanel State(string name,Border chip)
    {
        var row=new DockPanel{Margin=new Thickness(0,3,18,3)};
        DockPanel.SetDock(chip,Dock.Right);
        row.Children.Add(chip);
        row.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center});
        System.Windows.Automation.AutomationProperties.SetName(row,name+", "+((TextBlock)chip.Child).Text);
        return row;
    }
}
