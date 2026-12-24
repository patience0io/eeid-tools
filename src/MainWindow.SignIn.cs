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
            usable>0?(total==usable?"":$"{usable} of {total} linked applications support browser testing."):
            inventory!.Issues.ContainsKey(Graph.Apps)?"App links are incomplete. Check Application.Read.All and refresh.":
            total>0?"No linked app has a usable sign-in method. Check redirects and assignment in Entra.":
            row.Fields.GetValueOrDefault("Applications")!="None listed"?"Linked apps could not be resolved. Refresh inventory.":
            helpDesk?"No app is linked. Ask someone with Full administration access to set up a test app for this flow.":
            "No app is linked. Set up a test app, then refresh to test this flow.";
        FlowTestNote.Text=note;
        FlowTestNote.Visibility=note.Length>0?Visibility.Visible:Visibility.Collapsed;
        TestUserFlow.ToolTip=TestUserFlow.IsEnabled?"Choose an application linked to this flow.":note;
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
        FlowAppTitle.Text=flow.Name;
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
        if(InventoryList.SelectedItem is not InventoryItem app || !LiveApp(app) || app.SignIns.Length==0)return;
        SelectSignInApp(app);
        DisplaySignIn();
    }

    void DisplaySignIn()
    {
        var tenant=inventory!.Tenant;
        SignInTenant.Text=$"{tenant.Name}   ·   {tenant.Id}";
        SignInHeading.Text=testingFlow==null?"Test sign-in":"Test user flow";
        FlowAppPicker.Visibility=testingFlow==null?Visibility.Collapsed:Visibility.Visible;
        SignInApp.Visibility=SignInFlow.Visibility=testingFlow==null?Visibility.Visible:Visibility.Collapsed;
        privateBrowser=PrivateBrowser.Default();
        PrivateSignIn.IsEnabled=privateBrowser!=null;
        PrivateSignIn.ToolTip=privateBrowser==null?"Copy the link into a private window instead.":"Open a private window in "+privateBrowser.Name;
        SignInPrivacy.Text=privateBrowser==null?"Private launch is unavailable for the detected browser. Copy the link and paste it into a private window.":
            $"Your default browser is {privateBrowser.Name}. Private windows can share a session. Close all existing private windows first for a fresh test.";
        Shell.IsEnabled=false;
        SignInDialog.Visibility=Visibility.Visible;
        SignInScroll.ScrollToTop();
        if(testingFlow==null)CloseSignIn.Focus();else FlowSignInApps.Focus();
    }

    void SelectSignInApp(InventoryItem app)
    {
        testingApp=app;
        SignInApp.Text=app.Name;
        SignInClient.Text=(testingFlow==null?$"Client ID   {app.Id}":"")+(app.Fields.GetValueOrDefault("Assignment required")=="true"?
            testingFlow==null?"   ·   Assignment required":"Assignment required. Use an assigned test account.":"");
        SignInClient.Margin=testingFlow==null?new Thickness(0,4,0,0):new Thickness(0,4,0,10);
        if(testingFlow!=null && SignInClient.Text.Length==0) SignInClient.Text="Choose an application to test this flow.";
        var flows=app.Related.Where(i=>i.Area==Graph.Flows).Select(i=>i.Name).ToArray();
        SignInFlow.Text=inventory!.Issues.ContainsKey(Graph.Flows)?"User flow coverage unavailable. Verify the association in Entra.":
            flows.Length>0?"User flow   ·   "+string.Join(", ",flows):"No linked user flow found. Check the association before testing customer sign-in.";
        SignInRoutes.ItemsSource=app.SignIns;
        SignInRoutes.SelectedIndex=0;
        SingleMethod.Text=app.SignIns[0].Label;
        SingleMethod.Visibility=app.SignIns.Length==1?Visibility.Visible:Visibility.Collapsed;
        SignInRoutes.Visibility=app.SignIns.Length>1?Visibility.Visible:Visibility.Collapsed;
    }

    void RouteChanged(object sender,SelectionChangedEventArgs e)
    {
        if(SignInRoutes.SelectedItem is not SignInRoute route || testingApp==null)return;
        SignInResult.Text="";
        SignInEndpoint.Text=route.Endpoint;
        string? acs=testingApp.Kind=="SAML"?testingApp.Fields.GetValueOrDefault("Reply URLs"):null;
        SignInReturn.Text=route.Redirect!=null?"Redirect   →   "+route.Redirect:
            !string.IsNullOrEmpty(acs)?"Registered SAML replies   ·   "+acs:"";
        SignInReturn.Visibility=SignInReturn.Text==""?Visibility.Collapsed:Visibility.Visible;
        SignInNote.Text=route.Guidance+(testingApp.Kind=="SAML"?" Use a synthetic test account.":"");
    }

    void LaunchSignIn(object sender,RoutedEventArgs e)
    {
        if(!LiveApp(testingApp) || SignInRoutes.SelectedItem is not SignInRoute route ||
            !testingApp!.SignIns.Contains(route) || route.TenantId!=graph!.Tenant.Id ||
            !Guid.TryParse(testingApp.Id,out var id) || id!=route.ClientId)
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
        if(e.Key==Key.Escape && !SignInRoutes.IsDropDownOpen){HideSignIn();e.Handled=true;}
    }

    void DismissSignIn(object sender,RoutedEventArgs e)=>HideSignIn();

    void HideSignIn()
    {
        SignInDialog.Visibility=Visibility.Collapsed;
        var returnTo=testingFlow==null?TestSignIn:TestUserFlow;
        testingFlow=null;
        FlowSignInApps.ItemsSource=null;
        FlowAppTitle.Text="";
        testingApp=null;
        SignInRoutes.ItemsSource=null;
        SingleMethod.Text=SignInTenant.Text=SignInApp.Text=SignInClient.Text=SignInFlow.Text=SignInEndpoint.Text=SignInReturn.Text=SignInResult.Text="";
        Shell.IsEnabled=true;
        returnTo.Focus();
    }
}
