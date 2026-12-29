using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

public partial class MainWindow
{
    InventoryItem? testingApp;
    InventoryItem? testingFlow;
    PrivateBrowser? privateBrowser;

    bool LiveSelection(InventoryItem row)=>!refreshNeeded && graph!=null && inventory?.Tenant.Id==graph.Tenant.Id &&
        ReferenceEquals(row,InventoryList.SelectedItem) && inventory.Items.Any(i=>ReferenceEquals(i,row));

    bool LiveApp(InventoryItem? row)=>row is {Area:Graph.Apps,SystemApp:false} &&
        (currentPage==NavApplications && LiveSelection(row) ||
         currentPage==NavAuthentication && testingFlow!=null && LiveSelection(testingFlow) &&
         ReferenceEquals(row,FlowSignInApps.SelectedItem) && testingFlow.Related.Any(i=>ReferenceEquals(i,row)) &&
         inventory!.Items.Any(i=>ReferenceEquals(i,row)));

    InventoryItem[] TestableApps(InventoryItem flow)=>flow.Related.Where(a=>a is {Area:Graph.Apps,SystemApp:false,SignIns.Length:>0} &&
        inventory!.Items.Any(i=>ReferenceEquals(i,a))).Distinct().OrderBy(i=>i.Name).ThenBy(i=>i.Id).ToArray();

    void UpdateFlowTest(InventoryItem? row)
    {
        bool flow=currentPage==NavAuthentication && row?.Area==Graph.Flows;
        ValidateFlow.Visibility=flow && !helpDesk?Visibility.Visible:Visibility.Collapsed;
        ValidateFlow.IsEnabled=flow && LiveSelection(row!) && Guid.TryParse(row!.Id,out _);
        TestUserFlow.Visibility=flow?Visibility.Visible:Visibility.Collapsed;
        FlowTestNote.Visibility=Visibility.Collapsed;
        if(!flow)return;
        int total=row!.Related.Count(a=>a.Area==Graph.Apps),usable=TestableApps(row).Length;
        TestUserFlow.IsEnabled=ValidateFlow.IsEnabled && usable>0;
        var note=!ValidateFlow.IsEnabled?"Refresh inventory before testing.":
            usable>0?(total==usable?"":$"{usable} of {total} linked apps can be tested from here."):
            inventory!.Issues.ContainsKey(Graph.Apps)?"App links are incomplete. Check Application.Read.All and refresh.":
            total>0?"No linked app has a usable sign-in method. Check redirects and assignment in Entra.":
            row.Fields.GetValueOrDefault("Applications")!="None listed"?"Linked apps could not be resolved. Refresh inventory.":
            helpDesk?"No app is linked. Ask someone with Full administration access to set up a test app for it.":
            "No app is linked. A test app lets you try this flow anyway.";
        FlowTestNote.Text=note;
        FlowTestNote.Visibility=note.Length>0?Visibility.Visible:Visibility.Collapsed;
        TestUserFlow.ToolTip=TestUserFlow.IsEnabled?"Choose an app that uses this flow.":note;
        if(!TestUserFlow.IsEnabled && ValidateFlow.IsEnabled && !helpDesk)
            TestUserFlow.Visibility=Visibility.Collapsed;
    }

    void ShowFlowSignIn(object sender,RoutedEventArgs e)
    {
        if(currentPage!=NavAuthentication || InventoryList.SelectedItem is not InventoryItem {Area:Graph.Flows} flow ||
            !LiveSelection(flow))return;
        var apps=TestableApps(flow);
        if(apps.Length==0)return;
        testingFlow=flow;
        FlowSignInApps.ItemsSource=apps;
        FlowSignInApps.SelectedIndex=0;
        DisplaySignIn();
    }

    void FlowAppChanged(object sender,SelectionChangedEventArgs e)
    {
        if(FlowSignInApps.SelectedItem is InventoryItem app && LiveApp(app))SelectSignInApp(app);
    }

    void ShowSignIn(object sender,RoutedEventArgs e)
    {
        if(helpDesk){if(InventoryList.SelectedItem is InventoryItem row && LiveApp(row))TrySignIn(row);return;}
        if(InventoryList.SelectedItem is not InventoryItem app || !LiveApp(app) || !CanTest(app))return;
        SelectSignInApp(app);
        DisplaySignIn();
    }

    void DisplaySignIn()
    {
        var tenant=inventory!.Tenant;
        SignInTenant.Text=$"{tenant.Name}   ·   {tenant.Id}";
        privateBrowser=PrivateBrowser.Default();
        PrivateSignIn.IsEnabled=privateBrowser!=null;
        PrivateSignIn.ToolTip=privateBrowser==null?"Copy the link into a private window instead.":"Open a private window in "+privateBrowser.Name;
        SignInPrivacy.Text=privateBrowser==null?"Private launch is unavailable for the detected browser. Copy the link and paste it into a private window.":
            $"Your default browser is {privateBrowser.Name}. Private windows can share a session. Close all existing private windows first for a fresh test.";
        Shell.IsEnabled=false;
        SignInDialog.Visibility=Visibility.Visible;
        SignInResult.Text="";
        signInSteps.Start();
        SignInNext.Focus();
    }

    internal PopupSteps signInSteps=null!;
    SignInEnd? ChosenEnd=>SignInRoutes.SelectedItem as SignInEnd;

    void SetupSignIn()
    {
        Cards(FlowSignInApps,o=>((InventoryItem)o).Name,o=>AppNote((InventoryItem)o));
        Cards(SignInRoutes,o=>((SignInEnd)o).Label,o=>((SignInEnd)o).Note);
        signInSteps=new(this,SignInSteps,SignInQuestion,SignInHint,SignInScroll,[
            new("App",()=>"Which app do you want to sign in to?",()=>$"These apps use {testingFlow?.Name}.",FlowAppPicker)
                {Included=()=>FlowSignInApps.Items.Count>1,Needs=()=>testingApp==null || FlowSignInApps.SelectedItem==null?"Choose an app.":null},
            new("What to see",()=>"What do you want to see?",()=>"",SignInWayPage){Needs=()=>ChosenEnd==null && SignInRoutes.Items.Count==0?"Choose one.":null},
            new("Where it ends",()=>"Where should the sign-in end?",()=>"Entra sends the browser to this address after the sign-in.",SignInEnds)
                {Included=()=>SignInRoutes.Items.Count>1,Needs=()=>ChosenEnd==null?"Choose an address.":null},
            new("Sign in",()=>ChosenEnd is {Route:null}?"This needs a test app first":"Ready to sign in",
                ()=>ChosenEnd is {Route:null}?"The next page sets it up with the same user flow.":"Use a made-up customer. Signing up creates a real account.",SignInOpenPage)],DrawSignIn);
    }

    void DrawSignIn()
    {
        bool last=signInSteps.Current.Page==SignInOpenPage,ready=ChosenEnd?.Route!=null;
        static Visibility If(bool shown)=>shown?Visibility.Visible:Visibility.Collapsed;
        SignInContext.Visibility=If(signInSteps.Current.Page!=FlowAppPicker);
        SignInBack.Visibility=If(!signInSteps.First);
        SignInNext.Visibility=If(!last);
        SignInNext.IsEnabled=signInSteps.Current.Needs()==null;
        CopySignIn.Visibility=PrivateSignIn.Visibility=NormalSignIn.Visibility=If(last && ready);
        SetUpSignIn.Visibility=If(last && !ready);
        SignInTarget.Visibility=SignInPrivacy.Visibility=If(ready);
    }

    void SignInForward(object sender,RoutedEventArgs e)
    {
        if(signInSteps.Current.Needs()!=null)return;
        SignInResult.Text="";
        signInSteps.Next();
        if(signInSteps.Current.Page==SignInOpenPage)((Button)(SetUpSignIn.Visibility==Visibility.Visible?SetUpSignIn:PrivateSignIn.IsEnabled?PrivateSignIn:CopySignIn)).Focus();
    }

    void SignInBackward(object sender,RoutedEventArgs e)
    {
        SignInResult.Text="";
        signInSteps.Back();
        SignInNext.Focus();
    }

    static string AppNote(InventoryItem app)=>(IsSaml(app)?"SAML app":app.Kind=="OIDC"?"OIDC app":"App")+$"   ·   Client ID {app.Id}"+(app.Fields.GetValueOrDefault("Assignment required")=="true"?"   ·   Only for assigned people":"");

    // One way to try a sign-in, and the places where it can end.
    internal sealed record SignInCard(string Tag,string Title,string Detail,string Note,SignInEnd[] Ends);
    internal sealed record SignInEnd(string Label,SignInRoute? Route,string Note)
    {
        public override string ToString()=>Label;
    }

    internal static bool IsSaml(InventoryItem app)=>app.Kind=="SAML";
    InventoryItem? LinkedFlow(InventoryItem app)=>app.Related.FirstOrDefault(i=>i.Area==Graph.Flows && Guid.TryParse(i.Id,out _));
    // The pages belong to the user flow, so an app without a usable address can still show them.
    bool CanTest(InventoryItem app)=>app.SignIns.Length>0 || !helpDesk && app.Fields.GetValueOrDefault("Enabled")!="false" && LinkedFlow(app)!=null;

    internal SignInCard[] WaysFor(InventoryItem app)
    {
        SignInEnd[] Ends(SignInWay way)=>app.SignIns.Where(r=>r.Way==way).Select(r=>new SignInEnd(r.Label,r,r.Guidance)).ToArray();
        var flow=LinkedFlow(app);
        var pages=Ends(SignInWay.Pages).ToList();
        if(flow!=null && !app.SignIns.Any(r=>r.Redirect==Companion.PagesEnd || r.Way==SignInWay.Tester))
        {
            if(PagesApp(flow) is {} ready)
            {
                string look=ThemesOf(ready.App).FirstOrDefault()?.Name??PlainLook;
                pages.Add(new(Companion.PagesEnd+"   ·   with the preview app",ready.Route,$"Shows the same user flow through the preview app, with the preview app’s theme: {look}. "+SignInRoute.PagesNote));
            }
            else if(!helpDesk)pages.Add(new(Companion.PagesEnd+"   ·   set up a preview app first",null,
                "A small preview app shows this user flow and ends at a blank page. You set it up once per user flow, and your own app doesn’t change."));
        }
        List<SignInCard> cards=[];
        if(pages.Count>0)cards.Add(new("QUICK LOOK","Only the sign-in pages","See the user flow and theme.","Nothing to install",[..pages]));
        if(Ends(SignInWay.Start) is {Length:>0} start)cards.Add(new("WHOLE SIGN-IN","Start at the app","Sign in the way a customer does.","Best final check",start));
        var tester=Ends(SignInWay.Tester);
        if(tester.Length>0)cards.Add(new("FULL TEST","Every claim","Sign in and read what an app gets.","Needs SSO Test App",tester));
        if(Ends(SignInWay.MyApps) is {Length:>0} mine)cards.Add(new("SHORTCUT","Start from My Apps","Opens the app from Microsoft’s app list.","May use your work account",mine));
        if(tester.Length==0 && flow!=null && !helpDesk)cards.Add(new("FULL TEST","Every claim","Use a test app with the same user flow.","Needs SSO Test App",[new("",null,
            "SSO Test App signs in through the same user flow, with OIDC or SAML, and shows every claim. The next page helps you set it up. Your own app doesn’t change.")]));
        // For SAML, the quick look goes through another app, so the app’s own way comes first.
        return IsSaml(app)?[..cards.OrderBy(card=>card.Tag=="QUICK LOOK")]:[..cards];
    }

    void SelectSignInApp(InventoryItem app)
    {
        testingApp=app;
        SignInApp.Text=app.Name;
        SignInClient.Text=AppNote(app);
        var flows=app.Related.Where(i=>i.Area==Graph.Flows).Select(i=>i.Name).ToArray();
        SignInFlow.Text=inventory!.Issues.ContainsKey(Graph.Flows)?"The user flow couldn’t be read. Check it in Entra.":
            flows.Length>0?"User flow   ·   "+string.Join(", ",flows):"No user flow is linked, so customers can’t sign in yet.";
        SignInWays.Children.Clear();
        var cards=WaysFor(app);
        SignInWays.Columns=Math.Max(1,cards.Length);
        foreach(var card in cards)
        {
            var text=new StackPanel();
            text.Children.Add(new TextBlock{Text=card.Tag,Style=(Style)FindResource("Label")});
            text.Children.Add(new TextBlock{Text=card.Title,FontSize=16,FontWeight=FontWeights.SemiBold});
            text.Children.Add(new TextBlock{Text=card.Detail,FontSize=13,Foreground=Muted,Margin=new Thickness(0,4,0,6)});
            text.Children.Add(new TextBlock{Text=card.Note,FontSize=13,FontWeight=FontWeights.SemiBold,Foreground=Teal});
            var choice=new RadioButton{Style=(Style)FindResource("BrandChoice"),GroupName="SignInWay",Tag=card,Content=text,Padding=new Thickness(14,12,12,12),
                Margin=new Thickness(card==cards[0]?0:5,0,card==cards[^1]?0:5,0)};
            System.Windows.Automation.AutomationProperties.SetName(choice,card.Title);
            choice.Checked+=(_,_)=>PickWay(card);
            SignInWays.Children.Add(choice);
        }
        // Start with something that works right away.
        var first=cards.FirstOrDefault(card=>card.Ends.Any(end=>end.Route!=null))??cards.FirstOrDefault();
        foreach(RadioButton choice in SignInWays.Children)choice.IsChecked=ReferenceEquals(choice.Tag,first);
    }

    void PickWay(SignInCard card)
    {
        SignInRoutes.ItemsSource=card.Ends;
        SignInRoutes.SelectedIndex=0;
        signInSteps.Draw();
    }

    void RouteChanged(object sender,SelectionChangedEventArgs e)
    {
        if(testingApp==null)return;
        if(ChosenEnd is not {} end){signInSteps.Draw();return;}
        SignInResult.Text="";
        var route=end.Route;
        SignInEndpoint.Text=route?.Endpoint??"";
        string? acs=IsSaml(testingApp) && route?.Redirect==null?testingApp.Fields.GetValueOrDefault("Reply URLs"):null;
        SignInReturn.Text=route?.Redirect??acs??"";
        SignInReturnRow.Visibility=SignInReturn.Text==""?Visibility.Collapsed:Visibility.Visible;
        // The preview app can have another theme than the app itself.
        var shown=LinkedFlow(testingApp) is {} flow && PagesApp(flow) is {} pages && pages.Route==route?pages.App:testingApp;
        SignInTheme.Text=ThemeIssue!=null?"Couldn’t be read. Check it in Entra":ThemesOf(shown).FirstOrDefault()?.Name??PlainLook;
        SignInNote.Text=end.Note;
        signInSteps.Draw();
    }

    // The chosen way needs a test app first. Keep the user flow and the answers given so far.
    void SetUpFromSignIn(object sender,RoutedEventArgs e)
    {
        if(testingApp is not {} app || SignInRoutes.SelectedItem is not SignInEnd {Route:null} || LinkedFlow(app) is not {} flow)return;
        bool full=SignInWays.Children.OfType<RadioButton>().Any(c=>c.IsChecked==true && ((SignInCard)c.Tag).Tag=="FULL TEST");
        var from=testingFlow==null?TestSignIn:TestUserFlow;
        HideSignIn();
        OpenTest(from,flow.Id,full);
    }

    void LaunchSignIn(object sender,RoutedEventArgs e)
    {
        if(!LiveApp(testingApp) || SignInRoutes.SelectedItem is not SignInEnd {Route:{} route} || route.TenantId!=graph!.Tenant.Id ||
            // The route belongs to this app, or to the preview app of its user flow.
            new[]{testingApp,LinkedFlow(testingApp!) is {} flow?PagesApp(flow)?.App:null}.FirstOrDefault(a=>a?.SignIns.Contains(route)==true) is not {} owner ||
            !Guid.TryParse(owner.Id,out var id) || id!=route.ClientId)
        {
            HideSignIn();
            Status.Text="The tenant or application changed. Refresh inventory and select the application again.";
            return;
        }
        try
        {
            string url=route.CreateUrl();
            if(sender==CopySignIn)
            {
                Clipboard.SetText(url);
                SignInResult.Text="Sign-in link copied. Use it once in the browser of your choice.";
                return;
            }
            ProcessStartInfo start;
            if(sender==PrivateSignIn)
            {
                if(privateBrowser==null || privateBrowser!=PrivateBrowser.Default())
                {
                    SignInResult.Text="Check your default browser and reopen this dialog, or copy the link.";
                    return;
                }
                start=privateBrowser.Open(url);
            }
            else if(sender==NormalSignIn) start=new ProcessStartInfo(url){UseShellExecute=true};
            else return;
            using var process=System.Diagnostics.Process.Start(start);
            HideSignIn();
            Status.Text="Continue in your browser. This app doesn’t receive tokens or check the sign-in result.";
        }
        catch(Exception)
        {
            SignInResult.Text=sender==CopySignIn?"Unable to access the clipboard. Try again.":
                "Could not open the browser. Copy the link to launch it manually.";
        }
    }

    void SignInKeys(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.Escape){HideSignIn();e.Handled=true;}
    }

    void DismissSignIn(object sender,RoutedEventArgs e)=>HideSignIn();

    void HideSignIn()
    {
        SignInDialog.Visibility=Visibility.Collapsed;
        var returnTo=testingFlow==null?TestSignIn:TestUserFlow;
        testingFlow=null;
        FlowSignInApps.ItemsSource=null;
        testingApp=null;
        SignInRoutes.ItemsSource=null;
        SignInWays.Children.Clear();
        SignInTenant.Text=SignInApp.Text=SignInClient.Text=SignInFlow.Text=SignInEndpoint.Text=SignInReturn.Text=SignInTheme.Text=SignInResult.Text="";
        Shell.IsEnabled=true;
        returnTo.Focus();
    }
}
