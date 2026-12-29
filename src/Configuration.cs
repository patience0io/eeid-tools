using System.IO;
using System.Text.Json;
using Eeid.Archive;

namespace Eeid;

// All is what files from before version 1.2 can put back.
[Flags]
public enum Areas { None=0, Branding=1, Flows=2, Authentication=4, Apps=8, All=7, Attributes=16, Providers=32, Groups=64, Extensions=128, Themes=256, Mfa=512, Claims=1024, Everything=2047 }

// Provider IDs Entra uses for its two local sign-in methods.
internal static class FlowSpec { internal const string Password="EmailPassword-OAUTH",Otp="EmailOtpSignup-OAUTH"; }

// A snapshot of one tenant. The JSON is kept exactly as it was captured, so saving and loading never changes it.
public sealed record TenantConfig(Guid TenantId,string TenantName,DateTimeOffset Captured,Areas Included,string Json,string Inventory)
{
    public string Serialize()=>Json;
    // The app's name when the file holds only that app. Empty when it wasn't found. Null for a snapshot of the tenant.
    public string? OnlyApp {get;init;}
    // What an import can put back. Older files hold apps only to compare them.
    public Areas Restorable {get;init;}
    // Parts that couldn't be read when the file was saved, with the reason.
    public (string Title,string Reason)[] Gaps {get;init;}=[];

    public static TenantConfig Parse(string text)
    {
        try
        {
            using(var plain=JsonDocument.Parse(text,new JsonDocumentOptions{AllowDuplicateProperties=false}))
                if(plain.RootElement.ValueKind!=JsonValueKind.Object)throw new JsonException();
            var doc=Snapshot.Parse(text);
            var brand=doc["branding"];
            var flows=doc["flows"]?.AsArray();
            var found=new List<string>();
            string? only=doc["onlyApp"]?.ToString()=="true" && doc["apps"] is System.Text.Json.Nodes.JsonArray {Count:<2} single?single.FirstOrDefault()?["name"]?.ToString()??"":null;
            if(flows!=null)found.Add(Count(flows.Count,"user flow"));
            if(brand!=null)
            {
                int locales=Snapshot.Locales(brand).Count,files=brand["assets"]!.AsArray().Count;
                found.Add(brand["default"]==null?"No company branding":$"Company branding in {Count(locales,"language")}"+(files==0?"":$" with {Count(files,"file")}"));
            }
            if(doc["authentication"]!=null)found.Add("Email codes");
            var setup=doc["setup"] as System.Text.Json.Nodes.JsonObject;
            int Many(string part)=>(setup?[part] as System.Text.Json.Nodes.JsonArray)?.Count??0;
            // The list to compare leaves out test apps. The full settings have them.
            if(doc["apps"] is {} apps)found.Add(only is {Length:>0}?"Only the app "+only:Count(Math.Max(apps.AsArray().Count,Many("applications")),"app"));
            bool Has(string part)=>setup?[part]!=null;
            foreach(var (part,name) in new[]{("themes","theme"),("attributes","custom attribute"),("providers","identity provider"),("groups","group"),("extensions","custom extension"),("policies","Conditional Access policy")})
                if(Has(part))found.Add(name=="Conditional Access policy" && Many(part)!=1?$"{Many(part)} Conditional Access policies":Count(Many(part),name));
            var gaps=(doc["coverage"] as System.Text.Json.Nodes.JsonArray??[]).Where(c=>c!["reason"]?.ToString() is {Length:>0}).Select(c=>(c!["title"]!.ToString(),c["reason"]!.ToString())).ToArray();
            bool claims=(doc["coverage"] as System.Text.Json.Nodes.JsonArray??[]).Any(c=>c!["part"]?.ToString()=="claims" && c["reason"]?.ToString()=="");
            var more=(Has("attributes")?Areas.Attributes:0)|(Has("providers")?Areas.Providers:0)|(Has("groups")?Areas.Groups:0)|(Has("extensions") || Has("listeners")?Areas.Extensions:0)|(Has("themes")?Areas.Themes:0)|
                (Has("policies") || Has("locations") || Has("methods") || Has("security") || Has("usernames")?Areas.Mfa:0)|(claims?Areas.Claims:0);
            var old=(brand==null?0:Areas.Branding)|(flows==null?0:Areas.Flows)|(doc["authentication"]==null?0:Areas.Authentication);
            bool rawApps=(doc["coverage"] as System.Text.Json.Nodes.JsonArray??[]).Any(c=>c!["part"]?.ToString()=="applications" && c["reason"]?.ToString()=="");
            return new(Guid.Parse(doc["tenantId"]!.ToString()),doc["tenantName"]!.ToString(),
                DateTimeOffset.TryParse(doc["capturedUtc"]?.ToString(),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var at)?at:default,
                old|more|(doc["apps"]==null?0:Areas.Apps),text,string.Join("  ·  ",found)){OnlyApp=only,Gaps=gaps,Restorable=old|more|(rawApps?Areas.Apps:0)};
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or FormatException or ArgumentException or NullReferenceException or KeyNotFoundException)
        { throw new InvalidDataException("This isn’t a backup this app can read. Choose a file that was saved here."); }
    }
    static string Count(int n,string name)=>n==1?"1 "+name:$"{n} {name}s";
}

public record ConfigPlan(TenantConfig Source, TenantConfig Target, Areas Selected, ConfigChange[] Rows)
{
    // App settings that only one side knows, so they say nothing about a difference.
    internal string[] Skipped {get;init;}=[];
    public Areas Writes => Rows.Where(r=>r.Picked).Aggregate(Areas.None,(a,r)=>a|r.Area);
    internal string? Answers {get;init;}
    // Whether the rows can be sent. A comparison only reads.
    internal bool Import {get;init;}
    // The IDs of what an import made, by the name the plan gave them.
    internal Dictionary<string,string> Made {get;}=new(StringComparer.OrdinalIgnoreCase);
    // A backup with everything set up as it was before the import.
    internal IEnumerable<(string Key,string Label)> Secrets=>Rows.Where(r=>r.Picked && r.Operation?.Secret!=null).SelectMany(r=>Steps.Needs(r.Operation!,"secret").Select(k=>(k,r.Operation!.Secret!)));

    // What a change needs comes along, and what needs it goes away with it.
    internal void Pick(ConfigChange row,bool on)
    {
        if(!row.Writable || row.Chosen==on)return;
        row.Chosen=on;
        if(on)
        {
            var needs=Steps.Needs(row.Operation!);
            foreach(var other in Rows.Where(r=>r.Operation?.Key is {} key && needs.Contains(key)))Pick(other,true);
        }
        else if(row.Operation!.Key is {} made)
            foreach(var other in Rows.Where(r=>r.Writable && r.Chosen && Steps.Needs(r.Operation!).Contains(made)))Pick(other,false);
    }

    // Everything that is sent, so a second look at the tenant can be compared with the first.
    internal string Stamp()=>string.Join("\n",Rows.Select(r=>string.Join("|",new[]{r.Area.ToString(),r.Setting,r.Before,r.After,r.Action,r.Operation?.Path,r.Operation?.Method,r.Operation?.Payload}.Concat(r.Operation?.Follow.Select(f=>f.Path+f.Payload)??[]))));

    public static ConfigPlan Compare(TenantConfig source, TenantConfig target, Areas selected,string? answers=null,bool import=false)
    {
        selected&=import?source.Restorable:source.Included;
        const Areas strict=Areas.All|Areas.Apps;
        if(selected==Areas.None || (target.Included & selected & strict)!=(selected & strict))
            throw new InvalidDataException("Choose settings that both files contain. A missing part is never treated as empty.");
        bool same=source.TenantId==target.TenantId;
        var rows=Restore.Compare(source.Json,target.Json,Graph.SectionNames(import?selected:selected&~Areas.Apps),answers).Select(d=>new ConfigChange(Enum.Parse<Areas>(d.Area),d.Setting,d.Before,d.After,d.Action){Operation=d,SameTenant=same,Chosen=!d.Optional});
        if(import || !selected.HasFlag(Areas.Apps))return new(source,target,selected,rows.ToArray()){Answers=answers,Import=import};
        System.Text.Json.Nodes.JsonArray from=Snapshot.Parse(source.Json)["apps"]!.AsArray(),to=Snapshot.Parse(target.Json)["apps"]!.AsArray();
        bool oneFrom=source.OnlyApp!=null,oneTo=target.OnlyApp!=null;
        rows=rows.Concat(AppList.Compare(from,to,same,oneFrom,oneTo).Select(r=>r with{SameTenant=same}));
        return new(source,target,selected,rows.ToArray()){Skipped=AppList.Skipped(from,to,same,oneFrom,oneTo)};
    }
}

public sealed partial class Graph
{
    const string FlowPath = Snapshot.Flows, FlowType = Snapshot.FlowType;
    const string EmailPath = Snapshot.Email;
    string BrandPath => $"organization/{Tenant.Id}/branding";

    internal async Task<TenantConfig> Capture(Areas selected, CancellationToken ct, string[]? writes = null, AppChoice? only = null)
    {
        if (selected == Areas.None) throw new InvalidDataException("Choose at least one section.");
        var scopes = new List<string>{"Organization.Read.All"};
        if (selected.HasFlag(Areas.Flows)) scopes.Add("EventListener.Read.All");
        if (selected.HasFlag(Areas.Authentication)) scopes.Add("Policy.Read.AuthenticationMethod");
        if (writes != null) scopes = [..scopes.Where(s => !writes.Contains(s.Replace(".Read.", ".ReadWrite."))), ..writes.Where(w => !scopes.Contains(w))];
        if (authorize != null) await authorize(scopes.ToArray(),ct);
        await VerifyTenant(ct);
        System.Text.Json.Nodes.JsonArray? apps=null;
        if(selected.HasFlag(Areas.Apps))
            apps=await ReadApps(only,ct);
        // A report about one app only needs that app's own list.
        string json=await Snapshot.Capture(Tenant.Id,Tenant.Name,only==null?SectionNames(selected):[],
            (kind,path)=>ReadSnapshot(kind,path,ct),apps,ConnectedClient==Guid.Empty?"":ConnectedClient.ToString());
        if(only==null)return TenantConfig.Parse(json);
        var doc=System.Text.Json.Nodes.JsonNode.Parse(json)!;
        doc["onlyApp"]=true;
        return TenantConfig.Parse(doc.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default){WriteIndented=true}));
    }

    // The permissions for exactly the changes that were chosen.
    internal static string[] WriteScopes(IEnumerable<ConfigChange> rows)=>[..rows.Where(r=>r.Picked).SelectMany(r=>r.Operation!.Follow.Prepend(r.Operation!)).SelectMany(d=>ScopesFor(d.Path!)).Distinct()];

    static string[] ScopesFor(string path)=>path.StartsWith("beta/")?ScopesFor(path[5..]):
        path.EndsWith("/claimsPolicy")?["Policy.ReadWrite.ApplicationConfiguration"]:
        path.Contains("/appRoleAssignedTo")?["AppRoleAssignment.ReadWrite.All","Application.Read.All"]:
        path.StartsWith("applications") || path.StartsWith("servicePrincipals")?["Application.ReadWrite.All"]:
        path.StartsWith("groups")?["Group.ReadWrite.All"]:
        path.StartsWith("organization/")?["OrganizationalBranding.ReadWrite.All"]:
        path.StartsWith("identity/userFlowAttributes")?["IdentityUserFlow.ReadWrite.All"]:
        path.StartsWith("identity/identityProviders")?["IdentityProvider.ReadWrite.All"]:
        path.StartsWith("identity/customAuthenticationExtensions")?["CustomAuthenticationExtension.ReadWrite.All"]:
        path.StartsWith("identity/conditionalAccess/")?["Policy.Read.All","Policy.ReadWrite.ConditionalAccess"]:
        path.StartsWith("identity/signInIdentifiers")?["SignInIdentifier.ReadWrite.All"]:
        path.StartsWith("policies/authenticationMethodsPolicy")?["Policy.ReadWrite.AuthenticationMethod"]:["EventListener.ReadWrite.All"];

    // Secrets are only in memory, and only for as long as the import runs.
    public async Task ApplyConfig(ConfigPlan plan, CancellationToken ct,IReadOnlyDictionary<string,string>? secrets=null,Action<int,int>? progress=null)
    {
        if (plan.Target.TenantId!=Tenant.Id || plan.Writes==Areas.None || plan.Rows.Any(r=>r.Result!=""))
            throw new InvalidDataException("Compare with the connected tenant first.");
        if (plan.Secrets.FirstOrDefault(s=>secrets?.GetValueOrDefault(s.Key) is not {Length:>0}) is {Key:not null} open)
            throw new InvalidDataException($"Enter the {open.Label} first.");
        var live = await Capture(plan.Selected,ct,WriteScopes(plan.Rows));
        var again = ConfigPlan.Compare(plan.Source,live,plan.Selected,plan.Answers,true);
        if (again.Stamp()!=plan.Stamp()) throw new InvalidDataException("The tenant changed since you compared. Check again.");
        foreach (var row in plan.Rows.Where(r=>r.Picked)) row.Result="Not run";
        await ApplySnapshot(plan,secrets??new Dictionary<string,string>(),progress,ct);
    }
}
