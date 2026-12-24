using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

internal enum MfaApproach { None, Defaults, UnlessExcluded, IfIncluded, Own }

// A policy this app created. Apps are the ones left out, or the ones that need MFA, depending on the policy.
internal sealed record MfaPolicy(string Id,string Name,string State,Guid[] Apps,Guid[] Accounts)
{
    internal bool On=>State=="On";
}

// How MFA is set up for the whole tenant. A policy counts as this app's own only when its name and every setting match,
// so one that somebody reworked in Entra is never edited here.
internal sealed record MfaSetup(bool? Defaults,MfaPolicy[] Ours,string[] Others,string[] Enabled,string[] Reworked)
{
    internal const string Everywhere="EEID Tools - Require MFA unless excluded",Chosen="EEID Tools - Require MFA for chosen apps",Admins="EEID Tools - Require MFA for admin portals";
    const string Portals="MicrosoftAdminPortals";

    internal MfaPolicy? Policy(string name)=>Ours.FirstOrDefault(p=>p.Name==name);
    internal MfaApproach Active=>Policy(Everywhere)?.On==true?MfaApproach.UnlessExcluded:Policy(Chosen)?.On==true?MfaApproach.IfIncluded:
        Others.Length>0?MfaApproach.Own:Defaults==true?MfaApproach.Defaults:MfaApproach.None;
    // Created, but not switched over to yet.
    internal bool Waiting(MfaApproach approach)=>Names(approach) is {Length:>0} names && names.All(n=>Policy(n) is {State:"Report only"});
    // The one approach to switch to next. Null when nothing waits, both do, or this app's policy is already in charge.
    internal MfaApproach? Ready=>Active is MfaApproach.UnlessExcluded or MfaApproach.IfIncluded || Waiting(MfaApproach.UnlessExcluded)==Waiting(MfaApproach.IfIncluded)?null:
        Waiting(MfaApproach.UnlessExcluded)?MfaApproach.UnlessExcluded:MfaApproach.IfIncluded;
    internal static string[] Names(MfaApproach approach)=>approach switch{MfaApproach.UnlessExcluded=>[Everywhere],MfaApproach.IfIncluded=>[Admins,Chosen],_=>[]};
    // Two readings are the same only when nothing that matters for a switch changed in between.
    internal string Stamp=>JsonSerializer.Serialize(new{Defaults,Ours=Ours.OrderBy(p=>p.Id).Select(p=>new{p.Id,p.State,Apps=p.Apps.Order(),Accounts=p.Accounts.Order()}),Enabled=Enabled.Order()});

    internal static MfaSetup Read(IEnumerable<JsonElement> policies,bool? defaults)
    {
        var all=policies.ToArray();
        List<(JsonElement Raw,MfaPolicy Policy)> ours=[];
        List<string> reworked=[];
        string[] names=[Everywhere,Chosen,Admins];
        foreach(var group in all.Where(p=>names.Contains(MfaRule.Text(p,"displayName"))).GroupBy(p=>MfaRule.Text(p,"displayName")))
            if(group.Count()==1 && Match(group.Single()) is {} policy)ours.Add((group.Single(),policy));
            else reworked.Add(group.Key);
        var rest=all.Where(p=>ours.All(o=>o.Policy.Id!=MfaRule.Text(p,"id"))).ToArray();
        static string Name(JsonElement policy)=>MfaRule.Text(policy,"displayName") is {Length:>0} name?name:"Unnamed policy";
        return new(defaults,[..ours.Select(o=>o.Policy)],[..rest.Where(p=>MfaRule.Read(p,Guid.Empty)?.State=="On").Select(Name)],
            [..rest.Where(p=>MfaRule.Text(p,"state")=="enabled").Select(Name)],[..reworked]);
    }

    // Null when any setting differs from what this app creates.
    static MfaPolicy? Match(JsonElement policy)
    {
        string name=MfaRule.Text(policy,"displayName"),id=MfaRule.Text(policy,"id");
        if(id=="" || MfaRule.Read(policy,Guid.Empty) is not {Everyone:true,Limits.Length:0,Optional:false} rule || rule.State is "Unknown")return null;
        var grant=MfaRule.Part(policy,"grantControls");
        if(!MfaRule.List(grant,"builtInControls").SequenceEqual(["mfa"]) || MfaRule.Part(grant,"authenticationStrength").ValueKind==JsonValueKind.Object || MfaRule.List(grant,"termsOfUse").Length>0)return null;
        var when=MfaRule.Part(policy,"conditions");
        var who=MfaRule.Part(when,"users");
        if(!MfaRule.List(who,"includeUsers").SequenceEqual(["All"]) || MfaRule.List(who,"excludeGroups").Length+MfaRule.List(who,"excludeRoles").Length>0 || MfaRule.Part(who,"excludeGuestsOrExternalUsers").ValueKind==JsonValueKind.Object)return null;
        var apps=MfaRule.Part(when,"applications");
        if(MfaRule.Part(apps,"applicationFilter").ValueKind==JsonValueKind.Object || MfaRule.List(apps,"includeUserActions").Length+MfaRule.List(apps,"includeAuthenticationContextClassReferences").Length>0)return null;
        string[] include=MfaRule.List(apps,"includeApplications"),exclude=MfaRule.List(apps,"excludeApplications");
        static Guid[]? Ids(string[] items)=>items.All(i=>Guid.TryParse(i,out _))?[..items.Select(Guid.Parse)]:null;
        if(Ids(MfaRule.List(who,"excludeUsers")) is not {} accounts)return null;
        var listed=name==Everywhere?include.SequenceEqual(["All"])?Ids(exclude):null:
            exclude.Length>0?null:name==Admins?include.SequenceEqual([Portals])?[]:null:include.SequenceEqual(["None"])?[]:include.Length==0?null:Ids(include);
        return listed==null?null:new(id,name,rule.State,listed,accounts);
    }

    internal static object Applications(string name,Guid[] apps)=>name==Everywhere?new{includeApplications=new[]{"All"},excludeApplications=apps.Select(a=>a.ToString()).ToArray()}:
        new{includeApplications=name==Admins?[Portals]:apps.Length==0?["None"]:apps.Select(a=>a.ToString()).ToArray(),excludeApplications=Array.Empty<string>()};

    // Basic permissions no longer keep a browser, mobile or desktop app out of a policy for all resources.
    static readonly HashSet<string> Basic=["37f7f235-527c-4136-accd-4a02d197296e","7427e0e9-2fba-42fe-b0c0-848c9e6a8182","14dad69e-099b-42c9-810b-d002981feec1",
        "64a6cdd6-aab1-4aaf-94b8-3cc8405e90d0","e1fe6dd8-ba31-4d61-89e7-88639da4683d","ba47897c-39ec-4d83-8086-ee8256fa737d"];
    static readonly HashSet<string> Directory=["e1fe6dd8-ba31-4d61-89e7-88639da4683d","a154be20-db9c-4678-8ab7-66f6cc099a59","b340eb25-3456-403f-be2f-af7a0d370277",
        "ba47897c-39ec-4d83-8086-ee8256fa737d","b89f9189-71a5-4e70-b041-9887f0bc7e4a","bc024368-1153-4739-b217-4326f2e966d0","f6a3db3e-f7e8-4ed2-a414-557c8c9830be"];
    static readonly Guid MicrosoftGraph=Guid.Parse("00000003-0000-0000-c000-000000000000");

    // Why leaving this app out might not work. Null when nothing points to a problem.
    internal static string? ExclusionLimit(InventoryItem app)
    {
        bool Has(string field)=>app.Fields.GetValueOrDefault(field) is {Length:>0} text && text!="None listed" && text!="Unavailable";
        var asked=app.Parts.Permissions.Where(p=>!p.Application).ToArray();
        bool browser=Has("SPA redirects"),native=Has("Public client redirects");
        if((browser || native) && asked.All(p=>p.Api==MicrosoftGraph && Basic.Contains(p.Id.ToString())))
            return "This is a single-page, mobile or desktop app that only requests basic permissions. Microsoft now asks for MFA in such apps even when they are excluded, so this may have no effect.";
        if(Has("Web redirects") && asked.Any(p=>p.Api==MicrosoftGraph && Directory.Contains(p.Id.ToString())))
            return "This app also requests directory data, such as User.Read. Microsoft now asks for MFA when an excluded app reads it, so people may still be asked.";
        return null;
    }
}

// Alarm means MFA might not be asked for anywhere, and somebody has to look in Entra now.
internal sealed record MfaResult(bool Done,string Title,string Detail,bool Alarm=false);

public sealed partial class Graph
{
    internal static readonly string[] MfaPolicyScopes=["Organization.Read.All","Policy.Read.All","Application.Read.All","Policy.ReadWrite.ConditionalAccess"];
    internal static readonly string[] MfaSwitchScopes=[..MfaPolicyScopes,"Policy.ReadWrite.SecurityDefaults"];
    // Entra needs a moment between related changes.
    static readonly TimeSpan MfaPause=TimeSpan.FromSeconds(3);
    const string CaPolicies="identity/conditionalAccess/policies",DefaultsPath="policies/identitySecurityDefaultsEnforcementPolicy";

    async Task<MfaSetup> ReadMfa(CancellationToken ct)
    {
        List<JsonElement> policies=[];
        await foreach(var policy in Pages(CaPolicies,ct))policies.Add(policy);
        return MfaSetup.Read(policies,(await Send(DefaultsPath,ct)).GetProperty("isEnabled").GetBoolean());
    }

    // For reading back something that was already sent. Null when Entra can't be read.
    async Task<MfaSetup?> TryReadMfa()
    {
        try{return await ReadMfa(CancellationToken.None);}
        catch(Exception){return null;}
    }

    async Task<MfaSetup> FreshMfa(MfaSetup shown,string[] scopes,CancellationToken ct)
    {
        if(authorize!=null)await authorize(scopes,ct);
        await VerifyTenant(ct);
        var now=await ReadMfa(ct);
        if(now.Stamp!=shown.Stamp)throw new InvalidDataException("The policies or security defaults changed in Entra. Nothing was sent. The page now shows the latest settings, so check them and try again.");
        ct.ThrowIfCancellationRequested();
        return now;
    }

    // Creates this app's policies in report-only mode, or updates them while they are still waiting.
    internal async Task SaveMfa(MfaSetup shown,MfaApproach approach,Guid[] apps,Guid[] accounts,CancellationToken ct)
    {
        var names=MfaSetup.Names(approach);
        if(names.Length==0 || approach==MfaApproach.IfIncluded && apps.Length==0)throw new InvalidDataException("Choose an option and at least one app.");
        var now=await FreshMfa(shown,MfaPolicyScopes,ct);
        if(now.Reworked.FirstOrDefault(names.Contains) is {} taken)throw new InvalidDataException($"“{taken}” was changed in Entra, or exists twice. Rename or delete it there, then try again.");
        if(names.Any(n=>now.Policy(n)?.On==true))throw new InvalidDataException("This policy is already on.");
        string? lost=null;
        foreach(var name in names)
        {
            Guid[] listed=name==MfaSetup.Admins?[]:apps;
            var conditions=new{clientAppTypes=new[]{"all"},applications=MfaSetup.Applications(name,listed),users=new{includeUsers=new[]{"All"},excludeUsers=accounts.Select(a=>a.ToString()).ToArray()}};
            const string state="enabledForReportingButNotEnforced";
            try
            {
                if(now.Policy(name) is {} waiting)await Send($"{CaPolicies}/{waiting.Id}",ct,new{state,conditions},HttpMethod.Patch);
                else await Send(CaPolicies,ct,new{displayName=name,state,conditions,grantControls=new{@operator="OR",builtInControls=new[]{"mfa"}}});
            }
            // The policy may exist even when the answer was lost, so look before anyone tries again.
            catch(Exception e) when(e is HttpRequestException or JsonException or TaskCanceledException && e is not NotSentException){lost=name;break;}
        }
        for(int look=0;;look++)
        {
            if(look>0)await Pause(MfaPause,CancellationToken.None);
            var after=await TryReadMfa();
            if(after!=null && names.All(n=>after.Policy(n) is {State:"Report only"} p && p.Accounts.ToHashSet().SetEquals(accounts) && (n==MfaSetup.Admins || p.Apps.ToHashSet().SetEquals(apps))))return;
            if(look==2)throw new InvalidDataException(lost!=null?$"The connection was lost while saving “{lost}”. Nobody is asked for anything new. Check the policies again before you retry.":
                "The policy was sent, but the app can’t see it in Entra yet. Check again in a minute before you retry.");
        }
    }

    // Sends one change and reads it back. Null means Entra shows the new value.
    async Task<string?> Turn(string path,object body,Func<JsonElement,bool> done)
    {
        string problem="";
        for(int attempt=0;attempt<4;attempt++)
        {
            if(attempt>0)await Pause(MfaPause,CancellationToken.None);
            bool final=false;
            problem="";
            try{await Send(path,CancellationToken.None,body,HttpMethod.Patch);}
            catch(GraphError e)
            {
                problem=$"HTTP {e.Status}{e.Reason}";
                final=e.Status is 401 or 403 or 404;
                if(e.Wait is {} wait)await Pause(wait<TimeSpan.FromSeconds(20)?wait:TimeSpan.FromSeconds(20),CancellationToken.None);
            }
            catch(Exception){problem="the connection was lost";}
            for(int look=0;look<3;look++)
            {
                if(look>0)await Pause(MfaPause,CancellationToken.None);
                try{if(done(await Send(path,CancellationToken.None)))return null;}
                catch(Exception){if(problem=="")problem="the new setting couldn’t be read back";}
                if(problem!="")break;
            }
            if(problem=="")problem="Entra still shows the old setting";
            if(final)break;
        }
        return problem;
    }

    Task<string?> TurnDefaults(bool on)=>Turn(DefaultsPath,new{isEnabled=on},v=>v.GetProperty("isEnabled").GetBoolean()==on);
    Task<string?> TurnPolicy(MfaPolicy policy,string state)=>Turn($"{CaPolicies}/{policy.Id}",new{state},v=>MfaRule.Text(v,"state")==state);
    const string Watching="enabledForReportingButNotEnforced",OpenDefaults="In Entra, go to Entra ID, Overview, Properties, then Manage security defaults.";

    // Switches the whole tenant. Once the first change is sent this always runs to the end, so MFA isn't left off half way.
    internal async Task<MfaResult> SwitchMfa(MfaSetup shown,MfaApproach target,CancellationToken ct)
    {
        MfaSetup now;
        now=await FreshMfa(shown,MfaSwitchScopes,ct);
        return target==MfaApproach.Defaults?await BackToDefaults(now):await SwitchToPolicies(now,target);
    }

    async Task<MfaResult> SwitchToPolicies(MfaSetup now,MfaApproach target)
    {
        var names=MfaSetup.Names(target);
        if(names.Length==0 || names.Any(n=>now.Policy(n)==null))throw new InvalidDataException("Create the policy first. Nothing was changed.");
        var wanted=names.Select(n=>now.Policy(n)!).ToArray();
        var old=now.Ours.Where(p=>p.On && !names.Contains(p.Name)).ToArray();
        static string Quote(MfaPolicy policy)=>$"“{policy.Name}”";
        if(now.Defaults==true && await TurnDefaults(false) is {} refused)
            // The answer might be wrong, so make sure they are on.
            return await TurnDefaults(true) is not {} unsure?new(false,"Nothing changed",$"Security defaults couldn’t be turned off ({refused}). They are still on, and the policy still only reports."):
                new(false,"Check security defaults now",$"The app can’t tell if security defaults are on ({unsure}). {OpenDefaults} Turn them on if they are off.",true);
        List<MfaPolicy> turned=[];
        foreach(var policy in wanted.Where(p=>!p.On))
        {
            turned.Add(policy);
            if(await TurnPolicy(policy,"enabled") is not {} problem)continue;
            string? stuck=null;
            foreach(var undo in turned)if(await TurnPolicy(undo,Watching) is {} left)stuck=$"{Quote(undo)}: {left}";
            string what=$"{Quote(policy)} couldn’t be turned on ({problem}). ";
            if(now.Defaults!=true)return new(false,stuck==null?"Nothing changed":"Check the policy in Entra",what+(stuck==null?old.Length>0?$"{Quote(old[0])} is still on.":now.Others.Length>0?"Your own policies are still on.":"Nothing asked for MFA before, and that is still so.":
                $"The app can’t tell if it is on now ({stuck})."),stuck!=null);
            return await TurnDefaults(true) is not {} open?new(false,"The switch was undone",what+"Security defaults are back on, so the tenant is protected as before."):
                new(false,"Nothing may be asking for MFA",what+$"Security defaults couldn’t be turned back on ({open}). {OpenDefaults} Turn them on now.",true);
        }
        string? leftover=null;
        foreach(var policy in old)if(await TurnPolicy(policy,"disabled") is {} problem)leftover=$" {Quote(policy)} is still on too ({problem}). Turn it off in Entra.";
        return new(true,target==MfaApproach.IfIncluded?"The chosen apps need MFA now":wanted[0].Apps.Length==0?"Every app needs MFA now":"Apps need MFA now, except those you left out",
            $"{(now.Defaults==true?"Security defaults are off, and the":"The")} {(names.Length==1?"policy is":"two policies are")} on. The app read this back from Entra. It can take a few minutes to reach every sign-in."+leftover);
    }

    async Task<MfaResult> BackToDefaults(MfaSetup now)
    {
        if(now.Enabled.Length>0)throw new InvalidDataException($"Entra doesn’t allow security defaults while a policy is on. Turn off {string.Join(", ",now.Enabled.Take(3).Select(n=>$"“{n}”"))}{(now.Enabled.Length>3?$" and {now.Enabled.Length-3} more":"")} in Entra first. Nothing was changed.");
        if(now.Defaults==true)return new(true,"Security defaults are on","They were already on. Nothing was changed.");
        List<MfaPolicy> paused=[];
        async Task<string?> Restore()
        {
            string? problem=null;
            foreach(var policy in paused)problem=await TurnPolicy(policy,"enabled")??problem;
            return problem;
        }
        foreach(var policy in now.Ours.Where(p=>p.On))
        {
            paused.Add(policy);
            if(await TurnPolicy(policy,Watching) is not {} problem)continue;
            return await Restore() is not {} stuck?new(false,"Nothing changed",$"“{policy.Name}” couldn’t be paused ({problem}). It is still on."):
                new(false,"Check the policy in Entra",$"The app can’t tell if “{policy.Name}” is still on ({stuck}). Open it in Entra and turn it on.",true);
        }
        if(await TurnDefaults(true) is not {} refused)return new(true,"Security defaults are on again",paused.Count==0?"Entra shows the new setting.":"This app’s policy only reports now. Entra shows the new settings.");
        if(paused.Count==0)return new(false,"Nothing changed",$"Security defaults couldn’t be turned on ({refused}).");
        return await Restore() is not {} open?new(false,"The switch was undone",$"Security defaults couldn’t be turned on ({refused}). The policy is on again, so the tenant is protected as before."):
            new(false,"Nothing may be asking for MFA",$"Security defaults couldn’t be turned on ({refused}), and the policy couldn’t be turned on again ({open}). {OpenDefaults} Turn them on now.",true);
    }

    // Adds or removes one app in the policy that is on. Everything else about the policy stays as it was.
    internal async Task SetAppMfa(MfaSetup shown,Guid app,bool required,CancellationToken ct)
    {
        var now=await FreshMfa(shown,MfaPolicyScopes,ct);
        string name=now.Active switch{MfaApproach.UnlessExcluded=>MfaSetup.Everywhere,MfaApproach.IfIncluded=>MfaSetup.Chosen,_=>throw new InvalidDataException("This app’s policy isn’t on. Nothing was changed.")};
        var policy=now.Policy(name)!;
        bool listed=name==MfaSetup.Chosen?required:!required;
        if(policy.Apps.Contains(app)==listed)return;
        Guid[] apps=listed?[..policy.Apps,app]:[..policy.Apps.Where(a=>a!=app)];
        bool lost=false;
        try{await Send($"{CaPolicies}/{policy.Id}",ct,new{conditions=new{applications=MfaSetup.Applications(name,apps)}},HttpMethod.Patch);}
        catch(Exception e) when(e is HttpRequestException or JsonException or TaskCanceledException && e is not NotSentException){lost=true;}
        for(int look=0;;look++)
        {
            if(look>0)await Pause(MfaPause,CancellationToken.None);
            var after=(await TryReadMfa())?.Policy(name);
            if(after is {On:true} && after.Id==policy.Id && after.Apps.ToHashSet().SetEquals(apps) && after.Accounts.ToHashSet().SetEquals(policy.Accounts))return;
            if(look==2)throw new InvalidDataException(lost?"The connection was lost. Check the policy again to see if it changed.":"The change was sent, but the app can’t see it in Entra yet. Check again in a minute.");
        }
    }
}
