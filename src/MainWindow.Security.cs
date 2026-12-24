using System.Text.Json;
using System.Windows;

namespace Eeid;

// Policies are kept as Graph returned them, so one read can answer for every app. Null when they could not be read.
internal record PolicyEvidence(string Header,string Details);
internal record MethodEvidence(string Name,string State);
internal record SignInReview(MethodEvidence[] Methods,List<PolicyEvidence> Policies,bool Complete,JsonElement[]? Raw=null,bool? Defaults=null)
{
    internal MfaVerdict For(Guid app)=>Raw==null?MfaVerdict.Unread:MfaVerdict.For(Raw,app,Defaults);
}

public sealed partial class Graph
{
    internal static PolicyEvidence? DescribePolicy(JsonElement policy,Guid? client)
    {
        static string[] List(JsonElement obj,string key)=>obj.TryGetProperty(key,out var a) && a.ValueKind==JsonValueKind.Array?
            a.EnumerateArray().Select(v=>v.GetString()??"?").ToArray():[];
        var grant=policy.GetProperty("grantControls");
        if(grant.ValueKind!=JsonValueKind.Object)return null;
        var controls=List(grant,"builtInControls");
        bool strength=grant.TryGetProperty("authenticationStrength",out var level) && level.ValueKind==JsonValueKind.Object;
        if(!controls.Contains("mfa") && !strength)return null;
        var conditions=policy.GetProperty("conditions");
        var apps=conditions.GetProperty("applications");
        var include=List(apps,"includeApplications");
        var exclude=List(apps,"excludeApplications");
        bool Explicit(string[] a)=>client.HasValue && a.Any(s=>Guid.TryParse(s,out var value) && value==client);
        string scope=Explicit(exclude)?"App excluded":Explicit(include)?"App listed":include.Contains("All")?"All resources":
            client.HasValue?"No explicit match • check filters":$"{include.Length} resource targets";
        var users=conditions.GetProperty("users");
        string state=policy.GetProperty("state").GetString() switch{
            "enabled"=>"Enabled","enabledForReportingButNotEnforced"=>"Report only","disabled"=>"Disabled",_=>"Unknown"};
        var mode=grant.TryGetProperty("operator",out var op)?op.GetString():"?";
        var factors=string.Join($" {mode} ",controls.Concat(strength?["authentication strength"]:Array.Empty<string>()));
        return new($"{policy.GetProperty("displayName").GetString()}  ·  {state}  ·  {scope}",
            $"Grant controls   /   {factors}\n"+
            $"Included  ·  Users {List(users,"includeUsers").Length}   Groups {List(users,"includeGroups").Length}\n"+
            $"Excluded  ·  Apps {exclude.Length}   Users {List(users,"excludeUsers").Length}   Groups {List(users,"excludeGroups").Length}");
    }

    // Null when the setting couldn't be read.
    internal async Task<bool?> SecurityDefaults(CancellationToken ct)
    {
        try{return (await Send("policies/identitySecurityDefaultsEnforcementPolicy",ct)).GetProperty("isEnabled").GetBoolean();}
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){return null;}
    }

    internal async Task<SignInReview> Requirements(Guid? client,CancellationToken ct)
    {
        await VerifyTenant(ct);
        MethodEvidence[] methods=[
            new("Email OTP",await PolicyState("email",ct)),
            new("SMS",await PolicyState("sms",ct)),
            new("Microsoft Authenticator",await PolicyState("microsoftAuthenticator",ct)),
            new("Other authenticator apps",await PolicyState("softwareOath",ct)),
            new("Passkeys (FIDO2)",await PolicyState("fido2",ct))];
        var evidence=new List<PolicyEvidence>();
        List<JsonElement> raw=[];
        try
        {
            if(authorize!=null)await authorize(["Organization.Read.All","Policy.Read.All"],ct);
            await VerifyTenant(ct);
            await foreach(var policy in Pages("identity/conditionalAccess/policies",ct))
            {
                raw.Add(policy);
                if(DescribePolicy(policy,client) is {} line)evidence.Add(line);
            }
            return new(methods,evidence,true,[..raw],await SecurityDefaults(ct));
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){return new(methods,evidence,false);}
    }
}

public partial class MainWindow
{
    void MfaHelp(object sender,RoutedEventArgs e)=>OpenRequirements(false);
    void ReviewMfa(object sender,RoutedEventArgs e)=>OpenRequirements(true);

    (Graph Directory,SignInReview Review)? mfaReview;
    internal SignInReview? KnownPolicies=>mfaReview is {} last && last.Directory==graph?last.Review:null;
    internal void KeepPolicies(Graph directory,SignInReview review)
    {
        if(directory!=graph)return;
        mfaReview=(directory,review);
        // The MFA filter answers from the same reading.
        if(OnApps && (appPicks.ContainsKey(AppFilters.Mfa) || FilterPane.Visibility==Visibility.Visible)){FilterInventory();return;}
        UpdateMfaStrip(InventoryList.SelectedItem as InventoryItem);
    }

    // Null until the policies were read. One read answers for every app.
    MfaVerdict? MfaFor(Guid app)=>KnownPolicies?.For(app);

    internal (Guid Id,string Name)[] CustomerApps=>Live?.In(Graph.Apps).Where(a=>!a.SystemApp && !a.DesktopClient && Guid.TryParse(a.Id,out _))
        .OrderBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase).Select(a=>(Guid.Parse(a.Id),a.Name)).ToArray()??[];
    // True when every flow linked to the app starts with an email code.
    internal bool StartsWithCode(Guid app)=>Live?.In(Graph.Apps).FirstOrDefault(a=>Guid.TryParse(a.Id,out var id) && id==app) is {} row &&
        AppFlows(row) is {Length:>0} flows && flows.All(f=>f.ProviderKeys.Contains(FlowSpec.Otp) && !f.ProviderKeys.Contains(FlowSpec.Password));

    void UpdateMfaStrip(InventoryItem? row)
    {
        bool show=!helpDesk && currentPage==NavApplications && LiveApp(row) && !row!.DesktopClient && Guid.TryParse(row.Id,out _);
        MfaStrip.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        var app=Guid.Parse(row!.Id);
        var found=MfaFor(app);
        var blocked=found?.Blocked(KnownPolicies!.Methods,StartsWithCode(app));
        var (text,tone,button,_)=MfaLine(row);
        MfaChip.Content=Chips.Make(text,tone,found?.Title);
        MfaDetail.Text=blocked??found?.Detail??"See if a policy asks for MFA in this app. One check answers for every app.";
        CheckMfa.Content=button;
        AppMfa.IsEnabled=KnownPolicies?.Raw!=null;
    }

    void CheckAppMfa(object sender,RoutedEventArgs e)
    {
        if(running==null && InventoryList.SelectedItem is InventoryItem row && Guid.TryParse(row.Id,out _))MfaLine(row).Run();
    }

    void ShowAppMfa(object sender,RoutedEventArgs e)
    {
        if(drawnApp is {} row && Guid.TryParse(row.Id,out var app))OpenRequirements(true,app);
    }

    async Task ReadPolicies()
    {
        if(graph is not {} directory)return;
        await Busy("Reading sign-in methods and Conditional Access…",async ct=>{
            var found=await directory.Requirements(null,ct);
            ct.ThrowIfCancellationRequested();
            KeepPolicies(directory,found);
            Status.Text=found.Raw==null?"The policies couldn’t be read. Check Policy.Read.All and your Entra role.":"Policies read. Nothing was changed.";
        });
    }

    void OpenRequirements(bool review,Guid? app=null)
    {
        var client=app??(AccessDialog.IsVisible?accessState?.Client:null);
        var guide=new RequirementsGuide(this,review && running==null?graph:null,client);
        guide.ShowGuide(this);
    }
}
