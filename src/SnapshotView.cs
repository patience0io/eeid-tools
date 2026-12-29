using Eeid.Archive;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Eeid;

// A readable list of the apps, to compare. An import uses their full settings instead.
internal static class AppList
{
    internal const string Groups="Assigned groups",People="People assigned directly",Methods="Sign-in methods",SignUp="Sign-up allowed",Asked="API permissions",Granted="Permissions granted to the app",
        Delegated="Permissions granted for people",Credentials="Certificates and secrets",Mfa="MFA",Policies="MFA policies",Extensions="Custom extensions";
    // These need a request of their own. A file only holds them when they were read.
    static readonly string[] Extras=[Groups,People,Methods,SignUp,Asked,Granted,Delegated,Credentials,Mfa,Policies,Extensions];
    static readonly string[] Kept=["Deactivated","Theme",..Extras,..Early];
    // Every file has these. Files from version 1.0 have nothing else, and don't say so.
    static string[] Early=>["Enabled","Assignment required","User flows","Event listeners","Audience","Reported SSO mode","Web redirects","SPA redirects",
        "Public client redirects","Reply URLs","Identifier URIs","Login URL","Logout URL","App roles","Exposed API scopes","Requested API permissions","Group claims",
        "Public client fallback","Native authentication APIs","ID token implicit grant","Access token implicit grant","Application template"];

    internal static JsonArray Build(IEnumerable<InventoryItem> apps,Dictionary<string,AppExtra>? extras=null,Dictionary<string,string>? issues=null,bool one=false)=>
        new([..apps.Where(a=>!a.SystemApp && (one || !a.ToolApp) && Guid.TryParse(a.Id,out _) && a.Name.Trim()!="").OrderBy(a=>a.Id,StringComparer.Ordinal).Select(a=>Describe(a,extras?.GetValueOrDefault(a.Id),issues,one))]);

    static JsonNode Describe(InventoryItem app,AppExtra? extra,Dictionary<string,string>? issues,bool one)
    {
        JsonObject settings=[],unread=[];
        List<string> holds=[];
        foreach(var key in Kept)
        {
            string? reason=null,value=null;
            if(Extras.Contains(key)){if(extra?.Settings.TryGetValue(key,out value)!=true && extra?.Unread.TryGetValue(key,out reason)!=true)continue;}
            else
            {
                if(key=="Theme" && !app.Fields.ContainsKey(key))continue;
                value=app.Fields.GetValueOrDefault(key);
                if(value=="Unavailable")reason=(key switch{"User flows"=>new[]{Graph.Flows},"Event listeners"=>[Graph.Listeners],_=>[Graph.Themes,Graph.ThemeLinks]})
                    .Select(a=>issues?.GetValueOrDefault(a)).FirstOrDefault(i=>i!=null) is {} issue?issue+".":"Entra didn’t answer as expected.";
            }
            if(reason!=null){unread[key]=reason;continue;}
            holds.Add(key);
            if(value is {Length:>0})settings[key]=Portable(key,value);
        }
        var row=new JsonObject{["id"]=app.Id,["name"]=app.Name,["kind"]=app.Kind,["settings"]=settings,["holds"]=new JsonArray([..holds.Select(h=>(JsonNode?)h)])};
        if(unread.Count>0)row["unread"]=unread;
        if(app.Shortened.Length>0)row["shortened"]=new JsonArray([..app.Shortened.Select(s=>(JsonNode?)s)]);
        if(one)row["about"]=new JsonObject(new[]{("Owner",(string?)MainWindow.OwnerOf(app)),("Owner tenant",app.Fields.GetValueOrDefault("Owner tenant")),("App registration",app.Fields.GetValueOrDefault("Application object")),("Enterprise app",app.Fields.GetValueOrDefault("Enterprise object")),
            ("Registration name",app.Fields.GetValueOrDefault("Registration name")),("Enterprise app name",app.Fields.GetValueOrDefault("Enterprise name"))}.Where(p=>p.Item2 is {Length:>0}).Select(p=>KeyValuePair.Create(p.Item1,(JsonNode?)p.Item2)));
        return row;
    }

    // The settings that were read for an app, empty ones included.
    internal static HashSet<string> Holds(JsonNode app)=>app["holds"] is JsonArray list?[..list.Select(k=>k!.ToString())]:[..Early];

    // Settings that couldn't be read when the snapshot was saved.
    internal static string[] Gaps(TenantConfig snapshot)=>JsonNode.Parse(snapshot.Json)!["apps"] is JsonArray apps?[..apps.SelectMany(a=>(a!["unread"] as JsonObject)?.Select(p=>p.Key)??[]).Distinct()]:[];

    // Pairs of the same app. With one app in a file, only that app matters.
    static IEnumerable<(string Key,JsonNode[] From,JsonNode[] To)> Pairs(JsonArray from,JsonArray to,bool same,bool oneFrom,bool oneTo)
    {
        string Key(JsonNode? app)=>app![same?"id":"name"]!.ToString().Trim();
        if(oneFrom && oneTo){yield return((from.FirstOrDefault()??to.FirstOrDefault())?["name"]?.ToString()??"",[..from.OfType<JsonNode>()],[..to.OfType<JsonNode>()]);yield break;}
        var left=from.OfType<JsonNode>().ToLookup(Key,StringComparer.OrdinalIgnoreCase);
        var right=to.OfType<JsonNode>().ToLookup(Key,StringComparer.OrdinalIgnoreCase);
        foreach(var key in (oneFrom?left:oneTo?right:left.Concat(right)).Select(g=>g.Key).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase))
            yield return(key,[..left[key]],[..right[key]]);
    }

    static string[] Shared(JsonNode a,JsonNode b)
    {
        var both=Holds(a);
        both.IntersectWith(Holds(b));
        // The names say the same as the IDs, and are the same in every tenant.
        if(both.Contains(Asked))both.Remove("Requested API permissions");
        return [..Kept.Where(both.Contains)];
    }

    // What only one side knows. It is named instead of shown as a difference.
    internal static string[] Skipped(JsonArray from,JsonArray to,bool same,bool oneFrom,bool oneTo)=>[..Pairs(from,to,same,oneFrom,oneTo).Where(p=>p.From.Length==1 && p.To.Length==1)
        .SelectMany(p=>{
            var all=Holds(p.From[0]);
            all.SymmetricExceptWith(Holds(p.To[0]));
            foreach(var side in new[]{p.From[0],p.To[0]})if(side["unread"] is JsonObject gaps)all.UnionWith(gaps.Select(g=>g.Key));
            return all;
        }).Distinct().Where(Kept.Contains).OrderBy(k=>Array.IndexOf(Kept,k))];

    // Role and scope IDs differ between tenants. Their names are what an app checks.
    static string Portable(string field,string value)=>field is "App roles" or "Exposed API scopes"?string.Join("\n",value.Split('\n').Select(l=>l.Split(" · ")[0])):value;

    internal static IEnumerable<ConfigChange> Compare(JsonArray from,JsonArray to,bool same,bool oneFrom=false,bool oneTo=false)
    {
        ConfigChange Row(string setting,string? now,string? then)=>new(Areas.Apps,setting,now,then,now==then?"Same":then==null?"Preserve":"Manual");
        foreach(var (key,left,right) in Pairs(from,to,same,oneFrom,oneTo))
        {
            if(left.Length>1 || right.Length>1){yield return new(Areas.Apps,key,$"{right.Length} apps with this name",$"{left.Length} apps with this name","Manual");continue;}
            var a=left.SingleOrDefault();
            var b=right.SingleOrDefault();
            if(a==null && b==null)continue;
            string name=(a??b)!["name"]!.ToString(),kind=(a??b)!["kind"]!.ToString();
            if(a==null || b==null){yield return Row(name,b==null?null:kind,a==null?null:kind);continue;}
            var changed=new[]{"name","kind"}.Select(f=>Row(name+" / "+(f=="name"?"Name":"Sign-in type"),b[f]!.ToString(),a[f]!.ToString()))
                .Concat(Shared(a,b).Select(k=>Row(name+" / "+k,b["settings"]![k]?.ToString(),a["settings"]![k]?.ToString()))).Where(r=>r.Action!="Same").ToArray();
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
    // Why it failed, or what is missing.
    public string Problem {get;set;}="";
    // Whether this change is part of the import. Taking something away starts off.
    public bool Chosen {get;set;}=true;
    public bool Writable=>Operation?.Method!=null;
    public bool Picked=>Writable && Chosen;
    // Sections of the import page, in this order.
    internal static readonly string[] Groups=["Add","Change","By hand in Entra","Extra here. Tick to take it away","Only in this tenant. Stays as it is","Already the same"];
    public string Group=>Groups[Action switch{"Same"=>5,"Preserve"=>4,"Remove"=>3,_ when !Writable=>2,"Update" or "Upload"=>1,_=>0}];
    // What happens with the reason, and what came of it.
    public string Happens=>Plan+(Operation?.Note is {Length:>0} why?"\n"+why:"");
    public string Outcome=>Result+(Problem==""?"":"\n"+Problem);
    public string Note=>Problem!=""?Problem:Operation?.Note??"";

    // What the page shows. Before is the destination, After is the snapshot.
    public string Section=>Area switch{Areas.Branding=>"Company branding",Areas.Flows=>"User flows",Areas.Authentication=>"Email codes",Areas.Attributes=>"Custom attributes",Areas.Providers=>"Identity providers",
        Areas.Groups=>"Groups",Areas.Extensions=>"Extensions",Areas.Themes=>"Themes",Areas.Mfa=>"MFA and sign-in",_=>"Apps"};
    public string Comparison=>Action=="Same"?"Same":Before==null?SameTenant?"Removed":"Missing":After==null?SameTenant?"Added":"Extra":SameTenant?"Changed":"Different";
    public string Plan=>Action switch{"Same"=>"Already the same","Preserve"=>"Stays as it is","Manual"=>"Change it in Entra","Update"=>"Will be changed","Upload"=>"Will be uploaded","Add" or "Add attribute"=>"Will be added","Remove"=>Chosen?"Will be removed":"Extra here",_=>"Will be created"};
    internal static string Count(string plan)=>plan switch{"Change it in Entra"=>"to change in Entra","Stays as it is"=>"left as they are","Extra here"=>"extra here",_=>plan.ToLowerInvariant()};
    public string Tone=>Action=="Same" || Action=="Preserve"?"Plain":Writable && Action!="Remove"?"Good":"Warn";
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
        if(value=="enabledForReportingButNotEnforced")return "Report-only";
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
