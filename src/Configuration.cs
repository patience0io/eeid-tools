using System.IO;
using System.Text.Json;
using Eeid.Archive;

namespace Eeid;

// All is what recovery can write. Apps are only compared.
[Flags]
public enum Areas { None=0, Branding=1, Flows=2, Authentication=4, Apps=8, All=7, Everything=15 }

// Provider IDs Entra uses for its two local sign-in methods.
internal static class FlowSpec { internal const string Password="EmailPassword-OAUTH",Otp="EmailOtpSignup-OAUTH"; }

// A snapshot of one tenant. The JSON is kept exactly as it was captured, so saving and loading never changes it.
public sealed record TenantConfig(Guid TenantId,string TenantName,DateTimeOffset Captured,Areas Included,string Json,string Inventory)
{
    public string Serialize()=>Json;
    // The app's name when the file holds only that app. Empty when it wasn't found. Null for a snapshot of the tenant.
    public string? OnlyApp {get;init;}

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
                found.Add(brand["default"]==null?"No company branding":$"Company branding in {Count(locales,"language")} with {Count(files,"file")}");
            }
            if(doc["authentication"]!=null)found.Add("Email codes");
            if(doc["apps"] is {} apps)found.Add(only is {Length:>0}?"Only the app "+only:Count(apps.AsArray().Count,"app"));
            return new(Guid.Parse(doc["tenantId"]!.ToString()),doc["tenantName"]!.ToString(),
                DateTimeOffset.TryParse(doc["capturedUtc"]?.ToString(),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.RoundtripKind,out var at)?at:default,
                (brand==null?0:Areas.Branding)|(flows==null?0:Areas.Flows)|(doc["authentication"]==null?0:Areas.Authentication)|(doc["apps"]==null?0:Areas.Apps),text,string.Join("  ·  ",found)){OnlyApp=only};
        }
        catch(Exception e) when(e is JsonException or InvalidOperationException or FormatException or ArgumentException or NullReferenceException or KeyNotFoundException)
        { throw new InvalidDataException("This isn’t a snapshot this app can read. Choose a file that was saved here."); }
    }
    static string Count(int n,string name)=>n==1?"1 "+name:$"{n} {name}s";
}

public record ConfigPlan(TenantConfig Source, TenantConfig Target, Areas Selected, ConfigChange[] Rows)
{
    // App settings that only one side knows, so they say nothing about a difference.
    internal string[] Skipped {get;init;}=[];
    public Areas Writes => Rows.Where(r=>r.Writable).Aggregate(Areas.None,(a,r)=>a|r.Area);

    public static ConfigPlan Compare(TenantConfig source, TenantConfig target, Areas selected)
    {
        selected&=source.Included;
        if(selected==Areas.None || (target.Included & selected)!=selected)
            throw new InvalidDataException("Choose settings that both snapshots contain. A missing part is never treated as empty.");
        bool same=source.TenantId==target.TenantId;
        var rows=Restore.Compare(source.Json,target.Json,Graph.SectionNames(selected)).Select(d=>new ConfigChange(Enum.Parse<Areas>(d.Area),d.Setting,d.Before,d.After,d.Action){Operation=d,SameTenant=same});
        if(!selected.HasFlag(Areas.Apps))return new(source,target,selected,rows.ToArray());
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

    internal async Task<TenantConfig> Capture(Areas selected, CancellationToken ct, Areas write = Areas.None, AppChoice? only = null)
    {
        if (selected == Areas.None) throw new InvalidDataException("Choose at least one section.");
        var scopes = new List<string>{"Organization.Read.All"};
        if (write.HasFlag(Areas.Branding)) scopes.Add("OrganizationalBranding.ReadWrite.All");
        if (selected.HasFlag(Areas.Flows)) scopes.Add(write.HasFlag(Areas.Flows) ? "EventListener.ReadWrite.All" : "EventListener.Read.All");
        if (selected.HasFlag(Areas.Authentication)) scopes.Add(write.HasFlag(Areas.Authentication) ? "Policy.ReadWrite.AuthenticationMethod" : "Policy.Read.AuthenticationMethod");
        if (authorize != null) await authorize(scopes.ToArray(),ct);
        await VerifyTenant(ct);
        System.Text.Json.Nodes.JsonArray? apps=null;
        if(selected.HasFlag(Areas.Apps))
            apps=await ReadApps(only,ct);
        string json=await Snapshot.Capture(Tenant.Id,Tenant.Name,SectionNames(selected),
            (kind,path)=>ReadSnapshot(kind,path,ct),apps);
        if(only==null)return TenantConfig.Parse(json);
        var doc=System.Text.Json.Nodes.JsonNode.Parse(json)!;
        doc["onlyApp"]=true;
        return TenantConfig.Parse(doc.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default){WriteIndented=true}));
    }

    public async Task ApplyConfig(ConfigPlan plan, CancellationToken ct)
    {
        if (plan.Target.TenantId!=Tenant.Id || plan.Writes==Areas.None || plan.Rows.Any(r=>r.Result!=""))
            throw new InvalidDataException("Compare with the connected tenant first.");
        var live = await Capture(plan.Selected,ct,plan.Writes);
        var again = ConfigPlan.Compare(plan.Source,live,plan.Selected);
        if (!again.Rows.SequenceEqual(plan.Rows)) throw new InvalidDataException("The tenant changed since you compared. Check again.");
        foreach (var row in plan.Rows.Where(r=>r.Writable)) row.Result="Not run";
        await ApplySnapshot(plan,ct);
    }
}
