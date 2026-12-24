using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using Microsoft.Win32;

namespace Eeid;

internal static class Username
{
    internal static bool Valid(string value)=>Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z");
    internal static (string? Before,object[] Identities) Prepare(JsonElement profile,string domain,string username)
    {
        var ids=profile.GetProperty("identities").EnumerateArray().ToArray();
        string Field(JsonElement i,string field)=>i.GetProperty(field).GetString()??"";
        var aliases=ids.Where(i=>Field(i,"signInType").Equals("userName",StringComparison.OrdinalIgnoreCase)).ToArray();
        if(!Valid(username) || aliases.Length>1 || ids.Length!=aliases.Length+2 ||
            ids.Count(i=>Field(i,"signInType")=="emailAddress")!=1 ||
            ids.Count(i=>Field(i,"signInType")=="userPrincipalName")!=1 ||
            ids.Any(i=>!Field(i,"issuer").Equals(domain,StringComparison.OrdinalIgnoreCase) || Field(i,"issuerAssignedId")==""))
            throw new InvalidDataException("Requires a local password account without additional providers.");
        return (aliases.Length==0?null:Field(aliases[0],"issuerAssignedId"),
            [..ids.Except(aliases).Cast<object>(),new{signInType="userName",issuer=domain,issuerAssignedId=username}]);
    }
}

public sealed partial class Graph
{
    internal Task<Guid?> UsernameOwner(string name,CancellationToken ct)=>Lookup(name,Tenant.Issuer,ct);
    internal async Task<string> UsernamePolicy(CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","SignInIdentifier.Read.All"],ct);
        await VerifyTenant(ct);
        var policy=await Send("identity/signInIdentifiers/Username",ct,beta:true);
        return policy.GetProperty("isEnabled").GetBoolean()?"Enabled":"Disabled";
    }
}

public partial class MainWindow
{
    void ShowUsername(object sender,RoutedEventArgs e)=>
        new RequirementsGuide(this,helpDesk || running!=null?null:graph,null,username:true).ShowGuide(this);

    internal string ExportUsernamePolicy(Window owner,Graph directory)
    {
        if(graph!=directory || helpDesk)return "Reconnect with a Full administration registration.";
        var picker=ScriptDialog("EEID-UsernamePolicy.ps1");
        if(picker.ShowDialog(owner)!=true)return "Export canceled.";
        try
        {
            File.WriteAllText(picker.FileName,ScriptExport.Template("UsernamePolicy").Replace("__TENANT__",directory.Tenant.Id.ToString()));
            Status.Text="Saved "+picker.FileName;
            return "Saved. Run without flags to preview. Enabling requires -Apply and tenant confirmation.";
        }
        catch(Exception){return "Cannot write the policy script. Check folder permissions.";}
    }
}

public partial class RequirementsGuide
{
    void ConfigureUsername()
    {
        Eyebrow.Text="SIGN-IN IDENTIFIERS     /     PREVIEW";
        GuideTitle.Text="Set up username sign-in";
        Docs.Content="Username documentation  ↗";
        ReviewTab.Visibility=PasskeyNote.Visibility=Visibility.Collapsed;
        string[] tabs=["Tenant policy","Sign-up flow","Customer accounts"];
        for(int i=0;i<tabs.Length;i++)((System.Windows.Controls.TabItem)Pages.Items[i]).Header=tabs[i];
        Heading1.Text="Allow customers to sign in with a username";
        Methods.ItemsSource=new GuideStep[]{
            new("\uE77B","Start with a local password account","Keep the email address for sign-in and recovery. Email OTP and federated accounts aren’t eligible."),
            new("\uE713","Open Sign-in identifiers","In the Entra admin center, go to Entra ID → External Identities → Sign-in identifiers."),
            new("\uE8D7","Review the username rules","Check existing patterns before enabling Username. This setting applies across the tenant.")
        };
        Tip1.Text=directory==null?"Enabling the policy won’t assign usernames. Continue to Sign-up flow or Customer accounts.":
            $"{directory.Tenant.Name}  ·  {directory.Tenant.Id}\nThe optional beta check uses SignInIdentifier.Read.All. Saving a script changes nothing.";
        UsernameActions.Visibility=directory==null?Visibility.Collapsed:Visibility.Visible;
        AliasStatus.Text="Policy not checked";
        Heading2.Text="Collect a username during sign-up";
        Passkeys.ItemsSource=new GuideStep[]{
            new("1","Choose a password flow","Open External Identities → User flows and choose the sign-up flow linked to your customer app.","Segoe UI Semibold"),
            new("2","Add the Username field","Under User attributes, select Username. Check the label, order and validation on the sign-up form.","Segoe UI Semibold"),
            new("3","Check what customers see","Set the branding hint to “Email or username”. Run the flow with a test account and try both identifiers.","Segoe UI Semibold")
        };
        Tip2.Text="Already assigning usernames by CSV? You can skip collection on the sign-up form.";
        Heading3.Text="Assign usernames under Users";
        Pilot.ItemsSource=new GuideStep[]{
            new("\uE8FA","New customers","Choose Create users, then Email and password. Tick Username on the Details step to add its column."),
            new("\uE70F","Existing customers","Choose Update profiles. Match by ID or email and map Username separately. Leave a cell blank to preserve the existing username."),
            new("\uE73E","Check for conflicts","Review duplicates before applying. Use Find users to confirm the saved values, for one person or in a report.")
        };
        Tip3.Text="CSV example   ·   alex_1     Use 1–64 letters or digits. Hyphens and underscores are allowed after the first character. Tenant rules may be stricter.";
    }

    async void ReadUsername(object sender,RoutedEventArgs e)
    {
        if(directory==null || checking!=null)return;
        using var source=new CancellationTokenSource();
        checking=source;
        SaveAlias.IsEnabled=CheckAlias.IsEnabled=false;
        Done.Content="Cancel";
        AliasStatus.Text="Reading policy…";
        try
        {
            var result=await directory.UsernamePolicy(source.Token);
            source.Token.ThrowIfCancellationRequested();
            AliasStatus.Text="Username sign-in  ·  "+result;
        }
        catch(OperationCanceledException){AliasStatus.Text="Check canceled.";}
        catch(Exception){AliasStatus.Text="Unverified. Check beta support, consent and policy administrator access.";}
        finally{checking=null;Done.Content="Done";SaveAlias.IsEnabled=CheckAlias.IsEnabled=true;}
    }

    void ExportUsername(object sender,RoutedEventArgs e)
    {
        if(directory!=null && checking==null)AliasStatus.Text=main.ExportUsernamePolicy(Window.GetWindow(this),directory);
    }
}
