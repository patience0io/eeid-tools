using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

// The sign-in test for the help desk: choose an app and open it, the way a customer does.
public partial class MainWindow
{
    IInputElement? beforeTry;

    // Apps that customers use. Test and preview apps belong to the people who set up the sign-in.
    internal InventoryItem[] TryChoices=>(inventory?.In(Graph.Apps)??[]).Where(a=>a is {SystemApp:false,ToolApp:false,DesktopClient:false} && !Companion.IsTestApp(a.Name) &&
        a.Fields.GetValueOrDefault("Enabled")!="false" && !a.Deactivated).OrderBy(a=>StartOf(a)==null).ThenBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase).ThenBy(a=>a.Id).ToArray();
    internal static SignInRoute? StartOf(InventoryItem app)=>app.SignIns.FirstOrDefault(r=>r is {Way:SignInWay.Start,Redirect:null});

    void SetupTry()=>Cards(TryApps,o=>((InventoryItem)o).Name,o=>StartOf((InventoryItem)o)?.Endpoint??"No start address");

    void TrySignIn(InventoryItem? app=null)
    {
        if(running!=null)return;
        if(graph==null || inventory==null || refreshNeeded){Status.Text="Choose Refresh first, so the app knows your apps.";return;}
        var apps=TryChoices;
        beforeTry=System.Windows.Input.Keyboard.FocusedElement;
        privateBrowser=PrivateBrowser.Default();
        TryTenant.Text=graph.Tenant.Name;
        TryResult.Text="";
        TryApps.ItemsSource=apps;
        TryApps.SelectedItem=app!=null && apps.Contains(app)?app:apps.Length==1?apps[0]:null;
        TryQuestion.Text=apps.Length==0?"No app to test":"Which app?";
        Shell.IsEnabled=false;
        TryDialog.Visibility=Visibility.Visible;
        DrawTry();
        if(TryApps.SelectedItem is {} chosen)TryApps.ScrollIntoView(chosen);
        ((Control)(TryOpen.IsEnabled?TryOpen:apps.Length>0?TryApps:CloseTry)).Focus();
    }

    void DrawTry()
    {
        var app=TryApps.SelectedItem as InventoryItem;
        bool ready=app!=null && StartOf(app)!=null,unknown=app!=null && !ready;
        TryOpen.Visibility=TryCopy.Visibility=unknown?Visibility.Collapsed:Visibility.Visible;
        TryAsk.Visibility=unknown?Visibility.Visible:Visibility.Collapsed;
        TryOpen.IsEnabled=ready && privateBrowser!=null;
        TryCopy.IsEnabled=ready;
        TryOpen.ToolTip=ready && privateBrowser==null?"This browser can’t be opened in private mode from here. Copy the link instead.":null;
        TryNote.Text=TryApps.Items.Count==0?"There is no app here that customers sign in to.":
            unknown?"Entra doesn’t know where this app starts. Your administrator can add its home page address.":
            ready?"Sign in with a test customer. Close other private windows first, so nobody is still signed in."+(privateBrowser==null?" Copy the link and paste it in a private window.":""):
            "The app opens the way a customer opens it.";
    }

    void TryChosen(object sender,SelectionChangedEventArgs e){TryResult.Text="";if(TryDialog.Visibility==Visibility.Visible)DrawTry();}

    void TryLaunch(object sender,RoutedEventArgs e)
    {
        // The choice still has to belong to this tenant.
        if(TryApps.SelectedItem is not InventoryItem app || graph==null || inventory?.Items.Contains(app)!=true || StartOf(app) is not {} route || route.TenantId!=graph.Tenant.Id)return;
        try
        {
            if(sender==TryCopy)
            {
                Clipboard.SetText(route.CreateUrl());
                TryResult.Text="Link copied. Paste it in a private window.";
                return;
            }
            if(privateBrowser==null || privateBrowser!=PrivateBrowser.Default()){TryResult.Text="Your default browser changed. Copy the link instead.";return;}
            using var process=System.Diagnostics.Process.Start(privateBrowser.Open(route.CreateUrl()));
            HideTry();
            Status.Text="Continue in your browser. This app doesn’t see the sign-in or its result.";
        }
        catch(Exception){TryResult.Text=sender==TryCopy?"Clipboard unavailable. Try copying again.":"The browser didn’t open. Copy the link instead.";}
    }

    internal static string StartAddressRequest(InventoryItem app)=>
        $"Please add a home page address to this app, so the help desk can test its sign-in.\n\nApp: {app.Name}\nApplication (client) ID: {app.Id}\n\n"+
        "In the Microsoft Entra admin center, open App registrations and find this client ID. Under Branding & properties, fill in Home page URL with the address where customers start. It must begin with https:// and can’t be a redirect address. "+
        "For a SAML app, open Enterprise applications, the app, Single sign-on, and fill in Sign on URL.";

    void TryRequest(object sender,RoutedEventArgs e)
    {
        if(TryApps.SelectedItem is InventoryItem app)CopyText(StartAddressRequest(app),"Request copied. Send it to your administrator.",TryResult);
    }

    void DismissTry(object sender,RoutedEventArgs e)=>HideTry();
    void TryKeys(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;HideTry();}}

    void HideTry()
    {
        if(TryDialog.Visibility!=Visibility.Visible)return;
        TryDialog.Visibility=Visibility.Collapsed;
        TryApps.ItemsSource=null;
        Shell.IsEnabled=true;
        beforeTry?.Focus();
    }
}
