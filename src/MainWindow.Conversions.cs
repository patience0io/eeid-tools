using System.Windows;
using System.Windows.Controls;
using System.IO;

namespace Eeid;

internal sealed record ChangePreset(SignInKind Kind,string Title,Goal? Migration,string? Subject=null)
{
    internal static readonly ChangePreset[] All=[
        new(SignInKind.Password,"Switch to local password",Goal.ToPassword),
        new(SignInKind.EmailOtp,"Switch to email one-time passcode",Goal.ToOtp),
        new(SignInKind.Workforce,"Switch to workforce Entra ID",null,"WorkforceObjectId"),
        new(SignInKind.CustomOidc,"Switch to custom OIDC provider",null,"ProviderSubject")
    ];

    internal string Sample=>$"ObjectId,Email,{Subject}\r\n22222222-2222-2222-2222-222222222222,alex@example.org,"+
        (Kind==SignInKind.Workforce?"11111111-1111-1111-1111-111111111111":"replace-with-verified-subject")+"\r\n";
}

public partial class MainWindow
{
    ChangePreset? SignInPreset=>Operation.SelectedItem as ChangePreset;
    bool Federating=>SignInPreset is {Migration:null};

    Federation PilotTarget()
    {
        if(graph==null || methods==null || methods.TenantId!=graph.Tenant.Id ||
           TargetProvider.SelectedItem is not SignInProvider provider || provider.Kind!=SignInPreset?.Kind ||
           TargetFlow.SelectedItem is not SignInFlow flow || !methods.Compatible(provider).Contains(flow))
            throw new InvalidDataException("Connect, check providers and choose a matching flow. Try Graph beta if issuer details are missing.");
        return new(methods.TenantId,flow.Id,provider,methods.Preview);
    }

    async Task CheckPilot()
    {
        ShowRows();
        if(rows.All(r=>r.Status!="Unchecked")){Status.Text="Resolve the mapping errors before checking this pilot.";return;}
        if(graph==null){Status.Text="Local validation only. Connect and check providers to verify sign-in evidence.";return;}
        var directory=graph;
        var target=PilotTarget();
        var input=file!;
        int subject=input.Column(SignInPreset!.Subject!);
        await Busy("Verifying the selected provider and user flow…",async ct=>{
            try { await directory.VerifyFederation(target,ct); }
            catch(Exception) when(!ct.IsCancellationRequested)
            {
                Status.Text="Could not verify tenant, provider or flow. Refresh providers and check delegated read permissions.";
                return;
            }
            await Runner.Waves(rows,r=>r.Status=="Unchecked",
                row=>directory.InspectFederation(target,row,input.Records[row.Person.Record-1][subject],ct),
                (done,total)=>Count("Reading sign-in identities",done,total),ct);
            ShowRows();
            Status.Text=ct.IsCancellationRequested?"Stopped. Run the read-only check again.":"Read only. Observations describe existing identities. No account changes.";
        });
    }

    void SavePilot()
    {
        try
        {
            var script=ScriptExport.Pilot(PilotTarget(),file!,Indexes[0],SignInPreset!);
            var dialog=ScriptDialog("EEID-FederationCheck.ps1");
            if(dialog.ShowDialog(this)!=true)return;
            var list=SaveList(dialog.FileName);
            File.WriteAllText(dialog.FileName,script);
            Status.Text="Script saved. It only reads. Keep the CSV with it.";
            ScriptSaved(dialog.FileName,("Csv",list));
        }
        catch(InvalidDataException ex){Status.Text=ex.Message;}
        catch(Exception){Status.Text="Could not save the read-only check. Verify the file and folder permissions.";}
    }

    void ResetTargets()
    {
        TargetProvider.ItemsSource=null;
        TargetFlow.ItemsSource=null;
        TargetFlow.Visibility=Visibility.Collapsed;
        FlowId.Visibility=Federating?Visibility.Collapsed:Visibility.Visible;
        FlowId.Clear();
        FindMethods.IsEnabled=graph!=null;
        TargetProvider.IsEnabled=false;
        ProviderHint.Visibility=Visibility.Visible;
        ProviderHint.Text=graph==null?"Connect to inspect tenant providers":"Choose Check providers";
        UsePreview.Visibility=Federating?Visibility.Visible:Visibility.Collapsed;
        if(!Federating)UsePreview.IsChecked=false;
        TargetProvider.ToolTip=graph==null?"Connect to inspect providers.":"Select Check providers to find matching flows.";
    }

    void RefreshTargets()
    {
        ResetTargets();
        if(SignInPreset==null || methods==null || graph?.Tenant.Id!=methods.TenantId)return;
        FlowId.Visibility=Visibility.Collapsed;
        TargetFlow.Visibility=Visibility.Visible;
        TargetProvider.ItemsSource=methods.Choices(SignInPreset.Kind);
        TargetProvider.IsEnabled=TargetProvider.Items.Count>0;
        ProviderHint.Visibility=TargetProvider.IsEnabled?Visibility.Collapsed:Visibility.Visible;
        ProviderHint.Text=methods.Status(SignInPreset.Kind);
        TargetProvider.ToolTip=null;
        if(TargetProvider.Items.Count==1)TargetProvider.SelectedIndex=0;
        else FlowStatus.Text=TargetProvider.Items.Count>1?"Choose a provider.":methods.Status(SignInPreset.Kind);
    }

    async void FindMethodsClick(object sender,RoutedEventArgs e)
    {
        ClearDiscovery();
        if(await LoadMethods(UsePreview.IsChecked==true))RefreshTargets();
        else FlowStatus.Text="Unable to verify. Check permissions.";
    }

    void SelectProvider(object sender,SelectionChangedEventArgs e)
    {
        TargetFlow.ItemsSource=null;
        FlowId.Clear();
        if(methods==null || TargetProvider.SelectedItem is not SignInProvider p)return;
        TargetFlow.ItemsSource=methods.Compatible(p);
        if(TargetFlow.Items.Count==1)TargetFlow.SelectedIndex=0;
        else FlowStatus.Text=TargetFlow.Items.Count>1?"Choose a matching flow.":"No verified flow for this provider.";
    }

    void SelectTargetFlow(object sender,SelectionChangedEventArgs e)
    {
        FlowId.Text=(TargetFlow.SelectedItem as SignInFlow)?.Id.ToString()??"";
        if(TargetFlow.SelectedItem!=null)FlowStatus.Text="Provider linked  ·  Verify with a test sign-in.";
    }
}
