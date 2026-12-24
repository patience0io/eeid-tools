using Eeid.Archive;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Eeid;

// The apps in a snapshot are there to compare. Recovery never creates or changes an app.
internal static class AppList
{
    static readonly string[] Kept=["Enabled","Assignment required","User flows","Event listeners","Audience","Reported SSO mode","Web redirects","SPA redirects",
        "Public client redirects","Reply URLs","Identifier URIs","Login URL","Logout URL","App roles","Exposed API scopes","Requested API permissions","Group claims",
        "Public client fallback","Native authentication APIs","ID token implicit grant","Access token implicit grant","Application template"];

    internal static JsonArray Build(IEnumerable<InventoryItem> apps)=>new([..apps.Where(a=>!a.SystemApp && !a.ToolApp && Guid.TryParse(a.Id,out _) && a.Name.Trim()!="").OrderBy(a=>a.Id,StringComparer.Ordinal).Select(a=>new JsonObject{
        ["id"]=a.Id,["name"]=a.Name,["kind"]=a.Kind,["settings"]=new JsonObject(Kept.Where(k=>a.Fields.GetValueOrDefault(k)is {Length:>0}).Select(k=>KeyValuePair.Create(k,(JsonNode?)Portable(k,a.Fields[k]))))})]);

    // Role and scope IDs differ between tenants. Their names are what an app checks.
    static string Portable(string field,string value)=>field is "App roles" or "Exposed API scopes"?string.Join("\n",value.Split('\n').Select(l=>l.Split(" · ")[0])):value;

    internal static IEnumerable<ConfigChange> Compare(JsonArray from,JsonArray to,bool same)
    {
        ConfigChange Row(string setting,string? now,string? then)=>new(Areas.Apps,setting,now,then,now==then?"Same":then==null?"Preserve":"Manual");
        string Key(JsonNode? app)=>app![same?"id":"name"]!.ToString().Trim();
        var left=from.ToLookup(Key,StringComparer.OrdinalIgnoreCase);
        var right=to.ToLookup(Key,StringComparer.OrdinalIgnoreCase);
        foreach(var key in left.Concat(right).Select(g=>g.Key).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase))
        {
            if(left[key].Count()>1 || right[key].Count()>1){yield return new(Areas.Apps,key,$"{right[key].Count()} apps with this name",$"{left[key].Count()} apps with this name","Manual");continue;}
            var a=left[key].SingleOrDefault();
            var b=right[key].SingleOrDefault();
            string name=(a??b)!["name"]!.ToString(),kind=(a??b)!["kind"]!.ToString();
            if(a==null || b==null){yield return Row(name,b==null?null:kind,a==null?null:kind);continue;}
            var changed=new[]{"name","kind"}.Select(f=>Row(name+" / "+(f=="name"?"Name":"Sign-in type"),b[f]!.ToString(),a[f]!.ToString()))
                .Concat(Kept.Select(k=>Row(name+" / "+k,b["settings"]![k]?.ToString(),a["settings"]![k]?.ToString()))).Where(r=>r.Action!="Same").ToArray();
            if(changed.Length==0)yield return Row(name,kind,kind);
            foreach(var row in changed)yield return row;
        }
    }
}

public record ConfigChange(Areas Area,string Setting,string? Before,string? After,string Action)
{
    internal Delta? Operation {get;init;}
    public bool SameTenant {get;init;}
    public string Result {get;set;}="";
    public bool Writable=>Action is "Update" or "Create basic" or "Upload" or "Create locale" or "Create flow" or "Add attribute";

    // What the page shows. Before is the destination, After is the snapshot.
    public string Section=>Area switch{Areas.Branding=>"Company branding",Areas.Flows=>"User flows",Areas.Authentication=>"Email codes",_=>"Apps"};
    public string Comparison=>Action=="Same"?"Same":Before==null?SameTenant?"Removed":"Missing":After==null?SameTenant?"Added":"Extra":SameTenant?"Changed":"Different";
    public string Plan=>Action switch{"Same"=>"Already the same","Preserve"=>"Stays as it is","Manual"=>"Change it in Entra","Update"=>"Will be changed","Upload"=>"Will be uploaded",_=>"Will be created"};
    internal static string Count(string plan)=>plan switch{"Change it in Entra"=>"to change in Entra","Stays as it is"=>"left as they are",_=>plan.ToLowerInvariant()};
    public string Tone=>Action=="Same" || Action=="Preserve"?"Plain":Writable?"Good":"Warn";
    public string Look=>Comparison switch{"Same"=>"Plain","Added" or "Extra"=>"Good",_=>"Warn"};
    public string Label
    {
        get
        {
            int at=Setting.LastIndexOf(" / ",StringComparison.Ordinal);
            return at<0?Words(Setting):Setting[..at]+"  ›  "+Words(Setting[(at+3)..]);
        }
    }
    public string Now=>Short(Before,After);
    public string Then=>Short(After,Before);

    static readonly Dictionary<string,string> Names=new(){["displayName"]="Name",["onInteractiveAuthFlowStart"]="Sign-up",["onAttributeCollection"]="Sign-up questions",
        ["onAuthenticationMethodLoadStart"]="Sign-in methods",["onUserCreateStart"]="Account creation",["conditions"]="Linked apps",["allowExternalIdToUseEmailOtp"]="Codes for customers",
        ["customCSS"]="Custom CSS",["isSignUpAllowed"]="Sign-up allowed",["userTypeToCreate"]="User type"};
    static string Words(string name)=>Names.GetValueOrDefault(name)??(Regex.IsMatch(name,@"\A[a-z]+([A-Z][a-z]*)*\z")?
        Regex.Replace(char.ToUpperInvariant(name[0])+name[1..],"(?<=[a-z])[A-Z]",m=>" "+m.Value.ToLowerInvariant()):name);

    static JsonNode? Read(string? value)
    {
        if(value==null)return null;
        if(value.StartsWith('{') || value.StartsWith('['))
            try{return JsonNode.Parse(value);}catch(JsonException){}
        return JsonValue.Create(value);
    }

    // Every place where two values differ, with its path.
    internal List<(string Path,JsonNode? Now,JsonNode? Then)> Differences(string root)
    {
        List<(string,JsonNode?,JsonNode?)> found=[];
        void Walk(string path,JsonNode? left,JsonNode? right)
        {
            if(JsonNode.DeepEquals(left,right))return;
            if(left is JsonObject a && right is JsonObject b)
                foreach(var key in a.Select(p=>p.Key).Union(b.Select(p=>p.Key)))Walk(path+"."+key,a[key],b[key]);
            else if(left is JsonArray from && right is JsonArray to)
                for(int i=0;i<Math.Max(from.Count,to.Count);i++)Walk($"{path}[{i}]",i<from.Count?from[i]:null,i<to.Count?to[i]:null);
            else found.Add((path,left,right));
        }
        Walk(root,Read(Before),Read(After));
        return found;
    }

    // Large settings are shown by their first differences instead of raw JSON.
    string Short(string? value,string? other)
    {
        if(value==null)return "—";
        // The ID alone says nothing when the other side has no such item.
        if(other==null && Guid.TryParse(value,out _))return "Exists";
        if(Regex.Match(value,@"\A(\S+) · (\d+) bytes · ([0-9A-F]{64})\z") is {Success:true} file)
            return $"{file.Groups[1].Value.Split('/')[1].ToUpperInvariant()} file, {Math.Max(1,int.Parse(file.Groups[2].Value)/1024):N0} KB ({file.Groups[3].Value[..6]})";
        if(Read(value) is not (JsonObject or JsonArray))return value;
        if(value==other)return "Same details";
        if(other==null)return Summary(Read(value));
        var parts=Differences("");
        bool now=ReferenceEquals(value,Before);
        var lines=parts.Take(3).Select(p=>$"{Place(p.Path)}: {Summary(now?p.Now:p.Then)}");
        return string.Join("\n",lines)+(parts.Count>3?$"\nand {parts.Count-3} more":"");
    }

    static string Place(string path)
    {
        var parts=Regex.Matches(path,@"([A-Za-z_][A-Za-z0-9_]*)|\[(\d+)\]").Select(m=>m.Groups[2].Success?(int.Parse(m.Groups[2].Value)+1).ToString():m.Value).ToArray();
        // The last name, with the list it sits in: "inputs 2, label".
        int list=Array.FindLastIndex(parts,p=>char.IsDigit(p[0]));
        if(list<1)return Words(parts[^1]);
        string item=Words(parts[list-1])+" "+parts[list];
        return list==parts.Length-1?item:item+", "+Words(parts[^1]).ToLowerInvariant();
    }

    static string Summary(JsonNode? node)=>node switch
    {
        null=>"—",
        JsonObject o=>new[]{"displayName","label","name","attribute","id"}.Select(k=>o[k]).OfType<JsonValue>().FirstOrDefault()?.ToString()??(o.Count==1?$"{Words(o.First().Key)}: {Summary(o.First().Value)}":$"{o.Count} settings"),
        JsonArray a=>a.Count==0?"None":string.Join(", ",a.Take(4).Select(Summary))+(a.Count>4?$" and {a.Count-4} more":""),
        _=>node.ToString() is "true"?"Yes":node.ToString() is "false"?"No":node.ToString()
    };
}
