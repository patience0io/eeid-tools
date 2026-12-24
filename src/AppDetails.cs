using System.Text.Json;
using System.Text.Json.Nodes;

namespace Eeid;

// How people sign in to an app: what Entra reports, or what the app's own setup shows.
internal static class AppKind
{
    internal const string None="No sign-in set up",Unreported="Not reported";
    static readonly string[] Redirects=["Web redirects","SPA redirects","Public client redirects"];

    internal static (string Kind,string Why) Read(IReadOnlyDictionary<string,string> fields)
    {
        string Value(string key)=>fields.GetValueOrDefault(key)??"";
        string? reported=Value("Reported SSO mode") switch{"saml"=>"SAML","oidc"=>"OIDC","password"=>"Password","notsupported" or "linked"=>"Other",_=>null};
        if(reported!=null)return(reported,"Entra reports this sign-on mode.");
        if(Redirects.Any(k=>Value(k)!=""))return("OIDC","The app has redirect URLs. Entra doesn’t report a sign-on mode.");
        if(Flows(fields).Length>0)return("OIDC","The app is linked to a user flow. Entra doesn’t report a sign-on mode.");
        if(Value("ID token implicit grant").Equals("true",StringComparison.OrdinalIgnoreCase))return("OIDC","The app can receive ID tokens. Entra doesn’t report a sign-on mode.");
        return Guid.TryParse(Value("Application object"),out _)?(None,"The app has no redirect URLs and no user flow."):
            (Unreported,"Entra doesn’t say how this app signs people in, and its registration isn’t in this tenant.");
    }

    internal static string[] Flows(IReadOnlyDictionary<string,string> fields)=>
        (fields.GetValueOrDefault("User flows")??"").Split('\n',StringSplitOptions.RemoveEmptyEntries).Where(n=>n is not ("None listed" or "Unavailable")).ToArray();
}

// One certificate or secret. Entra stores a signing certificate as several entries, which count as one.
internal sealed record AppCredential(string Name,string Kind,DateTimeOffset? Starts,DateTimeOffset? Ends)
{
    internal bool Expired=>Ends<=DateTimeOffset.UtcNow;
    internal bool Soon=>!Expired && Ends<=DateTimeOffset.UtcNow.AddDays(30);

    static string Text(JsonNode? node,string key)=>node?[key] is JsonValue value?value.ToString():"";
    static DateTimeOffset? Date(JsonNode? node,string key)=>DateTimeOffset.TryParse(Text(node,key),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out var at)?at:null;

    internal static AppCredential[] Read(JsonNode? registration,JsonNode? enterprise,bool saml)
    {
        List<AppCredential> list=[];
        foreach(var (record,local) in new[]{(registration,true),(enterprise,false)})
        {
            List<string> certificates=[];
            foreach(var group in Items(record,"keyCredentials").GroupBy(c=>Text(c,"customKeyIdentifier") is {Length:>0} mark?mark:Text(c,"keyId")))
            {
                certificates.Add(group.Key);
                var one=group.First();
                list.Add(new(group.Select(c=>Text(c,"displayName")).FirstOrDefault(n=>n!="")??"",!local && saml?"Signing certificate":"Certificate",Date(one,"startDateTime"),group.Max(c=>Date(c,"endDateTime"))));
            }
            foreach(var secret in Items(record,"passwordCredentials"))
                if(Text(secret,"customKeyIdentifier") is not {Length:>0} mark || !certificates.Contains(mark))
                    list.Add(new(Text(secret,"displayName"),"Client secret",Date(secret,"startDateTime"),Date(secret,"endDateTime")));
        }
        return [..list.OrderBy(c=>c.Ends??DateTimeOffset.MaxValue)];
    }

    static IEnumerable<JsonNode> Items(JsonNode? record,string key)=>(record?[key] as JsonArray)?.OfType<JsonNode>()??[];
}

internal sealed record AppPermission(Guid Api,Guid Id,bool Application);
internal sealed record AppRight(string Name,string Value,bool On);

// Details used by the Apps page. They are read with the inventory and never saved with it.
internal sealed record AppParts(AppPermission[] Permissions,AppCredential[] Credentials,AppRight[] Roles,AppRight[] Scopes,string Why)
{
    internal static readonly AppParts Empty=new([],[],[],[],"");

    internal static AppParts Read(JsonNode? registration,JsonNode? enterprise,string kind,string why)
    {
        static IEnumerable<JsonNode> Items(JsonNode? node)=>(node as JsonArray)?.OfType<JsonNode>()??[];
        static string Text(JsonNode? node)=>node is JsonValue value?value.ToString():"";
        static bool On(JsonNode node)=>!Text(node["isEnabled"]).Equals("false",StringComparison.OrdinalIgnoreCase);
        List<AppPermission> asked=[];
        foreach(var api in Items(registration?["requiredResourceAccess"]))
            foreach(var access in Items(api["resourceAccess"]))
                if(Guid.TryParse(Text(api["resourceAppId"]),out var resource) && Guid.TryParse(Text(access["id"]),out var id))asked.Add(new(resource,id,Text(access["type"])=="Role"));
        return new([..asked.Distinct()],AppCredential.Read(registration,enterprise,kind=="SAML"),
            [..Items(registration?["appRoles"]).Select(r=>new AppRight(Text(r["displayName"]),Text(r["value"]),On(r)))],
            [..Items(registration?["api"]?["oauth2PermissionScopes"]).Select(s=>new AppRight(Text(s["adminConsentDisplayName"]),Text(s["value"]),On(s)))],why);
    }
}

// An API's own entry in the tenant. It names the permissions that apps list by ID.
internal sealed record ApiNames(Guid Object,string Name,Dictionary<Guid,(string Value,string Title)> Roles,Dictionary<Guid,(string Value,string Title)> Scopes);
internal sealed record RoleGrant(Guid Resource,Guid Role);
internal sealed record DelegatedGrant(Guid Resource,bool Everyone,string[] Scopes);
internal sealed record AccessCount(int Groups,int People,bool More)
{
    static string Count(int count,string one,string many)=>count==0?"":count==1?"1 "+one:$"{count:N0} {many}";
    internal string Text=>Groups+People==0?"Nobody is assigned yet, so nobody can sign in":
        string.Join(" and ",new[]{Count(Groups,"group","groups"),People==0?"":(More?"more than ":"")+Count(People,"person","people")}.Where(t=>t!=""))+" can sign in";
}

internal sealed record PermissionRow(string Name,string Title,bool Application,string Consent,Tone Tone);
internal sealed record PermissionGroup(string Api,string Note,PermissionRow[] Rows)
{
    // Application permissions come first because they work without a signed-in user.
    internal static PermissionGroup[] Build(AppPermission[] asked,Func<Guid,ApiNames?> api,RoleGrant[]? granted,DelegatedGrant[]? delegated,Func<Guid,ApiNames?> byObject)
    {
        List<(string Api,string Note,PermissionRow Row)> rows=[];
        foreach(var item in asked)
        {
            var names=api(item.Api);
            (string Value,string Title) found=("","");
            bool known=names!=null && (item.Application?names.Roles:names.Scopes).TryGetValue(item.Id,out found);
            var (consent,tone)=item.Application?
                granted==null?("Not checked",Tone.Plain):names!=null && granted.Contains(new(names.Object,item.Id))?("Granted",Tone.Good):("Not granted",Tone.Warn):
                delegated==null?("Requested",Tone.Plain):names==null || !known?("Not granted",Tone.Warn):Delegated(delegated,names.Object,found.Value);
            rows.Add((names?.Name??item.Api.ToString(),names==null?"Not found in this tenant":"",new(known?found.Value:item.Id.ToString(),known?found.Title:names==null?"":"Not found in this API",item.Application,consent,tone)));
        }
        // Consent can go further than what the app lists today.
        foreach(var extra in granted??[])
        {
            if(byObject(extra.Resource) is not {} names || asked.Any(a=>a.Application && a.Id==extra.Role && api(a.Api)?.Object==extra.Resource))continue;
            bool known=names.Roles.TryGetValue(extra.Role,out var found);
            rows.Add((names.Name,"",new(known?found.Value:extra.Role==Guid.Empty?"Default access":extra.Role.ToString(),(known?found.Title+". ":"")+"Granted, but the app doesn’t list it",true,"Granted",Tone.Good)));
        }
        return [..rows.GroupBy(r=>(r.Api,r.Note)).Select(g=>new PermissionGroup(g.Key.Api,g.Key.Note,[..g.Select(r=>r.Row).OrderBy(r=>!r.Application).ThenBy(r=>r.Name,StringComparer.OrdinalIgnoreCase)]))
            .OrderBy(g=>!g.Rows[0].Application).ThenBy(g=>g.Note!="").ThenBy(g=>g.Api,StringComparer.CurrentCultureIgnoreCase)];
    }

    static (string,Tone) Delegated(DelegatedGrant[] grants,Guid resource,string scope)
    {
        var mine=grants.Where(g=>g.Resource==resource && g.Scopes.Contains(scope,StringComparer.OrdinalIgnoreCase)).ToArray();
        int people=mine.Count(g=>!g.Everyone);
        return mine.Any(g=>g.Everyone)?("Granted",Tone.Good):people>0?(people==1?"For 1 person":$"For {people:N0} people",Tone.Plain):("Not granted",Tone.Warn);
    }
}

public sealed partial class Graph
{
    // A separate, silent client, so a background read never changes what the current task is allowed to do.
    Graph Reader(string scope)=>inventoryToken==null?this:new Graph(http,cancel=>inventoryToken(scope,cancel),expected){Tenant=Tenant};

    // Null when the API has no entry in this tenant.
    internal async Task<ApiNames?> ReadApi(Guid id,bool client,CancellationToken ct)
    {
        JsonElement item;
        try{item=await Reader("Application.Read.All").Send($"servicePrincipals{(client?$"(appId='{id}')":"/"+id)}?$select=id,appId,displayName,appRoles,oauth2PermissionScopes",ct);}
        catch(GraphError ex) when(ex.Status==404){return null;}
        static string Text(JsonElement part,string name)=>part.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()!:"";
        Dictionary<Guid,(string,string)> Names(string list,string title)
        {
            Dictionary<Guid,(string,string)> names=[];
            if(item.TryGetProperty(list,out var entries) && entries.ValueKind==JsonValueKind.Array)
                foreach(var entry in entries.EnumerateArray())
                    if(Guid.TryParse(Text(entry,"id"),out var key))names[key]=(Text(entry,"value") is {Length:>0} value?value:key.ToString(),Text(entry,title));
            return names;
        }
        return new(item.GetProperty("id").GetGuid(),Text(item,"displayName") is {Length:>0} name?name:id.ToString(),Names("appRoles","displayName"),Names("oauth2PermissionScopes","adminConsentDisplayName"));
    }

    internal async Task<RoleGrant[]> AppGrants(Guid enterprise,CancellationToken ct)
    {
        List<RoleGrant> grants=[];
        await foreach(var item in Reader("Application.Read.All").Pages($"servicePrincipals/{enterprise}/appRoleAssignments?$select=appRoleId,resourceId",ct))
            grants.Add(new(item.GetProperty("resourceId").GetGuid(),item.GetProperty("appRoleId").GetGuid()));
        return [..grants];
    }

    // Microsoft requires Directory.Read.All to list delegated consent, so this runs only when asked.
    internal async Task<DelegatedGrant[]> DelegatedGrants(Guid enterprise,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","Directory.Read.All"],ct);
        await VerifyTenant(ct);
        List<DelegatedGrant> grants=[];
        await foreach(var item in Pages($"servicePrincipals/{enterprise}/oauth2PermissionGrants",ct))
            grants.Add(new(item.GetProperty("resourceId").GetGuid(),item.GetProperty("consentType").GetString()=="AllPrincipals",
                (item.GetProperty("scope").GetString()??"").Split(' ',StringSplitOptions.RemoveEmptyEntries)));
        return [..grants];
    }

    internal async Task<AccessCount> CountAccess(Guid enterprise,CancellationToken ct)
    {
        const int Enough=1000;
        HashSet<Guid> groups=[],people=[];
        await foreach(var item in Reader("Application.Read.All").Pages($"servicePrincipals/{enterprise}/appRoleAssignedTo?$select=principalId,principalType",ct))
        {
            var kind=item.GetProperty("principalType").GetString();
            if(kind=="Group")groups.Add(item.GetProperty("principalId").GetGuid());
            else if(kind=="User")people.Add(item.GetProperty("principalId").GetGuid());
            if(people.Count>=Enough)return new(groups.Count,people.Count,true);
        }
        return new(groups.Count,people.Count,false);
    }
}
