using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Eeid;

// Walks through a custom URL domain. It writes one local file on request and changes nothing in Entra, Azure or DNS.
public partial class DomainGuide : UserControl
{
    static readonly HttpClient web=new(new SocketsHttpHandler{AllowAutoRedirect=false}){Timeout=TimeSpan.FromSeconds(20)};
    readonly CancellationTokenSource closing=new();

    internal DomainGuide(MainWindow owner,string host,string subdomain,string tenant)
    {
        InitializeComponent();
        Resources.MergedDictionaries.Add(owner.Resources);
        const string number="Segoe UI Semibold";
        Needs.ItemsSource=new GuideStep[]{
            new("\uE774","A domain you control","You need to add TXT and CNAME records at your DNS provider."),
            new("\uE72E","Access to Entra and Azure","Domain Name Administrator in the external tenant. Contributor on a resource group in any Azure subscription."),
            new("\uE823","A test period","Existing sessions do not move to the new hostname, and passkeys are tied to the hostname where they were created.")};
        VerifySteps.ItemsSource=new GuideStep[]{
            new("1","Add and verify the domain","In your external tenant, open Domain names → Custom domain names → Add. Enter the full hostname. Add the TXT record it shows, then choose Verify.",number),
            new("2","Remove the verification TXT record","A hostname with a CNAME can't have other records. Delete this TXT once Entra shows Verified.",number),
            new("3","Make it a sign-in domain","Open Domain names → Custom URL domains → Add custom URL domain and select the hostname.",number)};
        DnsSteps.ItemsSource=new GuideStep[]{
            new("\uE7BA","Turn off any DNS proxy","For example, set Cloudflare records to DNS only. Remove other records with the same name first."),
            new("\uE823","Wait for Approved","In Azure, open Front Door → Domains. Wait for validation to show Approved and for the certificate. This can take minutes or a few hours.")};
        TestSteps.ItemsSource=new GuideStep[]{
            new("1","Try one test app","Run a user flow in Entra. Replace the ciamlogin.com host in the address with your hostname and finish a sign-in.",number),
            new("2","Upload your full page","In your theme, add sign-in-page.html under Custom HTML and choose Apply. Check light, dark and phone layouts.",number),
            new("3","Move your apps together","Change each app's authority. Add the redirect address below to Google, Facebook, Apple and other providers.",number)};
        Host.Text=host;Subdomain.Text=subdomain;TenantId.Text=tenant;
        Draw();
    }

    internal DomainPlan Plan=>DomainPlan.From(Host.Text,Subdomain.Text,TenantId.Text);

    void Draw()
    {
        if(Next==null)return;
        var plan=Plan;
        var issue=plan.Issue();
        bool ready=issue=="";
        Feedback.Text=Host.Text.Trim()=="" && Pages.SelectedIndex==0?"":issue;
        foreach(TabItem tab in Pages.Items)tab.IsEnabled=ready || tab==Pages.Items[0];
        Next.IsEnabled=ready || Pages.SelectedIndex==4;
        Next.Content=Pages.SelectedIndex==4?"Done":"Next   →";
        if(!ready)return;
        VerifyRecord.ItemsSource=plan.Verify;
        Commands.ItemsSource=plan.Commands;
        Records.ItemsSource=plan.Records;
        Addresses.ItemsSource=plan.Addresses;
    }

    void ChangePlan(object sender,TextChangedEventArgs e)
    {
        if(CheckResult==null)return;
        CheckResult.Text="Reads a public address on your hostname. No sign-in and no changes.";
        Draw();
    }

    void ChangePage(object sender,SelectionChangedEventArgs e)
    {
        if(e.Source!=Pages || Next==null)return;
        Draw();
        (Pages.Template?.FindName("PageScroll",Pages) as ScrollViewer)?.ScrollToTop();
    }

    void NextPage(object sender,RoutedEventArgs e)
    {
        if(Pages.SelectedIndex==4)CloseGuide(sender,e);else Pages.SelectedIndex++;
    }

    void CopyValue(object sender,RoutedEventArgs e)
    {
        try{Clipboard.SetText((string)((Button)sender).Tag);Feedback.Text="Copied.";}
        catch(System.Runtime.InteropServices.ExternalException){Feedback.Text="Clipboard unavailable. Select the text and copy it.";}
    }

    void SaveTemplate(object sender,RoutedEventArgs e)
    {
        var picker=new SaveFileDialog{Filter="Bicep file|*.bicep",FileName=DomainPlan.File};
        if(picker.ShowDialog(Window.GetWindow(this))!=true)return;
        try
        {
            File.WriteAllText(picker.FileName,DomainPlan.Template());
            Feedback.Text=Path.GetFileName(picker.FileName)==DomainPlan.File?"Saved. Open PowerShell in that folder.":$"Saved. The commands expect the name {DomainPlan.File}.";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Feedback.Text="Could not save the file. Check folder access.";}
    }

    async void CheckDomain(object sender,RoutedEventArgs e)
    {
        CheckHost.IsEnabled=false;
        CheckResult.Text="Checking…";
        try{Show(await Plan.Check(web,closing.Token));}
        catch(OperationCanceledException){}
        finally{CheckHost.IsEnabled=true;}
    }

    internal void Show((bool Ready,string Message) result)
    {
        CheckResult.Text=result.Message;
        CheckResult.Foreground=new SolidColorBrush(result.Ready?Color.FromRgb(0x12,0x6C,0x69):Color.FromRgb(0x89,0x51,0x14));
    }

    internal void ShowGuide(MainWindow owner)
    {
        var dialog=new Window{
            Owner=owner,Content=this,Title="Custom domain guide",
            Width=760,Height=730,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false,
            ResizeMode=ResizeMode.NoResize,WindowStyle=WindowStyle.None,AllowsTransparency=true,Background=Brushes.Transparent
        };
        dialog.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;dialog.Close();}};
        dialog.Closed+=(_,_)=>closing.Cancel();
        dialog.ContentRendered+=(_,_)=>Host.Focus();
        owner.FitDialog(dialog);
        dialog.ShowDialog();
    }

    void DragHeader(object sender,MouseButtonEventArgs e)
    {
        if(e.LeftButton==MouseButtonState.Pressed)Window.GetWindow(this)?.DragMove();
    }

    void CloseGuide(object sender,RoutedEventArgs e)=>Window.GetWindow(this)?.Close();

    void OpenDocs(object sender,RoutedEventArgs e)
    {
        try{Process.Start(new ProcessStartInfo("https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-custom-url-domain"){UseShellExecute=true});}
        catch(Exception){Feedback.Text="Could not open Microsoft Learn.";}
    }
}

public partial class MainWindow
{
    // Kept for this session and tenant, so the guide can be closed while DNS catches up.
    (Guid? Tenant,string Host,string Subdomain,string TenantId) domainDraft=(null,"","","");

    void OpenDomainGuide(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        var guide=NewDomainGuide();
        guide.ShowGuide(this);
        domainDraft=(graph?.Tenant.Id,guide.Host.Text,guide.Subdomain.Text,guide.TenantId.Text);
    }

    internal DomainGuide NewDomainGuide()
    {
        if(domainDraft.Host!="" && domainDraft.Tenant==graph?.Tenant.Id)return new(this,domainDraft.Host,domainDraft.Subdomain,domainDraft.TenantId);
        var authority=graph?.LabAuthority;
        return new(this,"",authority==null?"":new Uri(authority).Host.Split('.')[0],graph?.Tenant.Id.ToString()??"");
    }
}
