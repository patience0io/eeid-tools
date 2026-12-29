using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

internal static class Username
{
    internal static bool Valid(string value)=>Regex.IsMatch(value,@"\A[A-Za-z0-9][A-Za-z0-9_-]{0,63}\z");
    internal static (string? Before,object[] Identities) Prepare(JsonElement profile,string domain,string username)
    {
        var ids=profile.GetProperty("identities").EnumerateArray().ToArray();
        string Field(JsonElement i,string field)=>i.GetProperty(field).GetString()??"";
        var aliases=ids.Where(i=>Field(i,"signInType").Equals("userName",StringComparison.OrdinalIgnoreCase)).ToArray();
        // An email code next to the password doesn't matter for a username.
        var codes=ids.Where(i=>Field(i,"signInType")=="federated" && Field(i,"issuer")=="mail").ToArray();
        if(!Valid(username) || aliases.Length>1 || codes.Length>1 || ids.Length!=aliases.Length+codes.Length+2 ||
            ids.Count(i=>Field(i,"signInType")=="emailAddress")!=1 ||
            ids.Count(i=>Field(i,"signInType")=="userPrincipalName")!=1 ||
            ids.Except(codes).Any(i=>!Field(i,"issuer").Equals(domain,StringComparison.OrdinalIgnoreCase) || Field(i,"issuerAssignedId")==""))
            throw new InvalidDataException("Requires a local password account without additional providers.");
        return (aliases.Length==0?null:Field(aliases[0],"issuerAssignedId"),
            [..ids.Except(aliases).Cast<object>(),new{signInType="userName",issuer=domain,issuerAssignedId=username}]);
    }
}

public sealed partial class Graph
{
    internal Task<Guid?> UsernameOwner(string name,CancellationToken ct)=>Lookup(name,Tenant.Issuer,ct);
    const string UsernameSetting="identity/signInIdentifiers/Username";

    // Whether customers can sign in with a username. Without "ask", it never opens a sign-in or consent page.
    internal async Task<bool> UsernamesOn(bool ask,CancellationToken ct)
    {
        if(ask && authorize!=null)await authorize(["Organization.Read.All","SignInIdentifier.Read.All"],ct);
        await VerifyTenant(ct);
        return UsernameState(await Send(UsernameSetting,ct,beta:true));
    }

    static bool UsernameState(JsonElement policy)=>policy.TryGetProperty("name",out var name) && name.GetString()=="Username"?policy.GetProperty("isEnabled").GetBoolean():throw new InvalidDataException("Unexpected answer about usernames.");

    // Applies to the whole tenant. Sends only the switch, so nothing else about the setting is named.
    internal async Task TurnOnUsernames(CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","SignInIdentifier.ReadWrite.All"],ct);
        await VerifyTenant(ct);
        var before=await Send(UsernameSetting,ct,beta:true);
        if(UsernameState(before))return;
        string kind=before.TryGetProperty("@odata.type",out var type)?type.GetString()!:"#microsoft.graph.signInIdentifierBase";
        await Send(UsernameSetting,ct,new Dictionary<string,object>{["@odata.type"]=kind,["name"]="Username",["isEnabled"]=true},HttpMethod.Patch,true);
        for(int wait=0;!UsernameState(await Send(UsernameSetting,ct,beta:true));wait++)
        {
            if(wait==4)throw new InvalidDataException("Entra took the change but doesn’t show it yet. Check again in a minute.");
            await Task.Delay(TimeSpan.FromSeconds(1<<wait),ct);
        }
    }
}

public partial class MainWindow
{
    (Graph Source,bool On)? usernames;
    // Null until the app could look on this connection. It is never guessed.
    internal bool? Usernames=>usernames is {} known && known.Source==graph?known.On:null;
    bool CanSetUsernames=>graph!=null && !helpDesk;

    // Looks quietly, and only with access that is already there. Turned off is asked again, because someone may have changed it.
    internal void LearnUsernames()=>usernameCheck=ReadUsernames();
    Task usernameCheck=Task.CompletedTask;
    // The next page depends on the answer, so it waits for it.
    async Task<bool> UsernamesKnown(){await usernameCheck;return true;}

    async Task ReadUsernames()
    {
        if(graph is not {} directory || helpDesk || Usernames==true || !directory.Known("SignInIdentifier.Read.All","SignInIdentifier.ReadWrite.All"))return;
        try
        {
            using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(8));
            bool on=await directory.UsernamesOn(false,limit.Token);
            if(graph==directory)SetUsernames(on);
        }
        catch(Exception){/* It stays unknown, and the pages offer to check. */}
    }

    internal void SetUsernames(bool on)
    {
        if(graph==null)return;
        bool news=Usernames!=on;
        usernames=(graph,on);
        // Never under someone who is typing.
        if(news && running==null && guide?.Current.Name is "Details" or "Columns" && System.Windows.Input.Keyboard.FocusedElement is not TextBox)DrawScreen();
    }

    internal async Task CheckUsernames()
    {
        if(graph is not {} directory || running!=null)return;
        await Busy("Checking the username setting…",async ct=>{
            try
            {
                SetUsernames(await directory.UsernamesOn(true,ct));
                Status.Text=Usernames==true?"This tenant allows usernames.":"Usernames are turned off in this tenant.";
            }
            catch(Exception error) when(error is GraphError or InvalidDataException or KeyNotFoundException){Status.Text="The username setting couldn’t be read. Check it in Entra under External Identities → Sign-in identifiers.";}
        });
        if(guide!=null)DrawScreen();
    }

    internal async Task TurnOnUsernames()
    {
        if(graph is not {} directory || !CanSetUsernames || running!=null)return;
        if(!Confirm(directory.Tenant,"Turn on usernames?","Turn on usernames","Customers who have a username can sign in with it, next to their email address. This applies to every app in the tenant.\n\nNobody gets a username by this. If you set your own username rules in Entra, check them there."))return;
        await AllowUsernames();
    }

    internal async Task AllowUsernames()
    {
        if(graph is not {} directory || running!=null)return;
        await Busy("Turning on usernames…",async ct=>{
            try
            {
                await directory.TurnOnUsernames(ct);
                SetUsernames(true);
                Status.Text="Usernames are turned on. Try one customer before you create many.";
            }
            catch(GraphError error) when(error.Status is 401 or 403){Status.Text="Your account can’t change this. It needs the Authentication Policy Administrator role and the permission SignInIdentifier.ReadWrite.All.";}
            catch(InvalidDataException error){Status.Text=error.Message;}
        });
        if(guide!=null)DrawScreen();
    }

    // Under a form that could have a username. Nothing to say when they work.
    void UsernameNote(StackPanel body)
    {
        if(Usernames==true)return;
        string text=graph==null?"Usernames only work if the tenant allows them. The app checks that once you connect.":Usernames==false?"Customers of this tenant can’t sign in with a username yet."+(CanSetUsernames?" [Turn on usernames](on)":""):
            "The app hasn’t checked if this tenant allows usernames."+(CanSetUsernames?" [Check now](check)":"");
        Rich(body,text,true,6,new(){["on"]=()=>_=TurnOnUsernames(),["check"]=()=>_=CheckUsernames()}).FontSize=13;
    }

    // Above the columns of a file with usernames. A username that is stored while the setting is off fails at sign-in.
    void UsernameGate(StackPanel body,int people,string without,Action leaveOut)
    {
        if(graph==null || people==0 || Usernames==true)return;
        string who=people==1?"1 person":$"{people:N0} people";
        if(Usernames==null)
        {
            Tip(body,$"This file has usernames for {who}. The app hasn’t checked if this tenant allows them.",true);
            if(CanSetUsernames)Action(Actions(body,10),"Check now",()=>_=CheckUsernames());
        }
        else
        {
            Tip(body,$"This file has usernames for {who}, but usernames are turned off in this tenant. They would be saved, and signing in with them would fail.",true);
            var actions=Actions(body,10);
            if(CanSetUsernames)Action(actions,"Turn on usernames…",()=>_=TurnOnUsernames(),false);
            Action(actions,without,leaveOut);
        }
        body.Children.Add(new Border{Height=14});
    }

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
            Status.Text="Script saved. It shows a preview first.";
            ScriptSaved(picker.FileName);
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
            $"{directory.Tenant.Name}  ·  {directory.Tenant.Id}\nYou can turn usernames on here, or save a script that does it.";
        UsernameActions.Visibility=directory==null?Visibility.Collapsed:Visibility.Visible;
        AliasStatus.Text=main.Usernames switch{true=>"Usernames are turned on",false=>"Usernames are turned off",_=>"Not checked yet"};
        TurnOnAlias.Visibility=main.Usernames==false?Visibility.Visible:Visibility.Collapsed;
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
            new("\uE70F","Existing customers","Choose Update users. Match by ID or email and map Username separately. Leave a cell blank to preserve the existing username."),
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
            bool on=await directory.UsernamesOn(true,source.Token);
            source.Token.ThrowIfCancellationRequested();
            main.SetUsernames(on);
            AliasStatus.Text=on?"Usernames are turned on":"Usernames are turned off";
            TurnOnAlias.Visibility=on?Visibility.Collapsed:Visibility.Visible;
        }
        catch(OperationCanceledException){AliasStatus.Text="Check canceled.";}
        catch(Exception){AliasStatus.Text="Unverified. Check beta support, consent and policy administrator access.";}
        finally{checking=null;Done.Content="Done";SaveAlias.IsEnabled=CheckAlias.IsEnabled=true;}
    }

    // The main window confirms and shows the progress, so this one makes room.
    void TurnOnUsername(object sender,RoutedEventArgs e)
    {
        if(directory==null || checking!=null)return;
        CloseGuide(sender,e);
        _=main.TurnOnUsernames();
    }

    void ExportUsername(object sender,RoutedEventArgs e)
    {
        if(directory!=null && checking==null)AliasStatus.Text=main.ExportUsernamePolicy(Window.GetWindow(this),directory);
    }
}
