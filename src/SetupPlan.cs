// Plans how a backup is put back, or copied to another tenant. Also embedded in the PowerShell import. Keep compatible with .NET 8.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Eeid.Archive.Snapshot;

namespace Eeid.Archive;

// What someone answered about another tenant. Secrets are never part of it, so it can be saved and used again.
public sealed class Answers
{
    public Dictionary<string,string> Addresses {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    // "groups:<ID in the file>" to the ID to use here. Empty means: make a new one.
    public Dictionary<string,string> Matches {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string,string> ClientIds {get;set;}=new(StringComparer.OrdinalIgnoreCase);
    public string[] Emergency {get;set;}=Array.Empty<string>();

    public static Answers Parse(string json)
    {
        var doc=JsonNode.Parse(json)!.AsObject();
        Require(Value(doc["kind"])=="eeid-answers" && doc["version"]?.GetValue<int>()==1,"This isn’t a file with saved answers.");
        var result=new Answers();
        void Fill(string key,Dictionary<string,string> into)
        {
            foreach (var (name,value) in doc[key] as JsonObject ?? new()) into[name]=Value(value);
        }
        Fill("addresses",result.Addresses);
        Fill("matches",result.Matches);
        Fill("clientIds",result.ClientIds);
        result.Emergency=(doc["emergency"] as JsonArray ?? new()).Select(Value).Where(v=>Guid.TryParse(v,out _)).ToArray();
        return result;
    }

    public string Serialize()
    {
        static JsonObject Map(Dictionary<string,string> from)=>new(from.OrderBy(p=>p.Key,StringComparer.Ordinal).Select(p=>KeyValuePair.Create(p.Key,(JsonNode?)p.Value)));
        return new JsonObject{["kind"]="eeid-answers",["version"]=1,["addresses"]=Map(Addresses),["matches"]=Map(Matches),["clientIds"]=Map(ClientIds),
            ["emergency"]=new JsonArray(Emergency.Select(e=>(JsonNode?)e).ToArray())}.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default){WriteIndented=true});
    }
}

// A match that needs a person: two groups with one name, for example.
public sealed record Unclear(string Kind,string Id,string Name,(string Id,string Name)[] Choices);

// Changes refer to objects that an earlier change makes. The ID is filled in once it exists.
public static class Steps
{
    // Where Entra lists the apps of a link, and the app that has to be in that list. Null for any other change.
    public static string[]? Link(Delta change,IDictionary<string,string> made)
    {
        const string list="/conditions/applications/includeApplications";
        if (change.Method!="POST" || change.Payload==null) return null;
        if (change.Path!.EndsWith(list)) return new[]{Fill(change.Path,made,false),Value(JsonNode.Parse(Fill(change.Payload,made,true))!["appId"])};
        if (change.Key?.StartsWith("themeuse:")!=true || !made.TryGetValue("new:"+change.Key,out var id)) return null;
        return new[]{change.Path+"/"+id+list,Value(JsonNode.Parse(Fill(change.Payload,made,true))!["conditions"]!["applications"]!["includeApplications"]![0]!["appId"])};
    }

    static readonly Regex Token=new(@"\{\{(new|secret):([^{}]+)\}\}");
    static IEnumerable<Delta> All(Delta change)=>change.Follow.Prepend(change);

    public static string[] Needs(Delta change,string kind="new")
    {
        var own=All(change).Where(d=>d.Key!=null).Select(d=>d.Key!).ToHashSet();
        return All(change).SelectMany(d=>Token.Matches(d.Path+" "+d.Payload).Select(m=>(Kind:m.Groups[1].Value,Key:m.Groups[2].Value)))
            .Where(t=>t.Kind==kind && (kind!="new" || !own.Contains(t.Key))).Select(t=>t.Key).Distinct().ToArray();
    }

    public static string Fill(string text,IDictionary<string,string> made,bool json)=>Token.Replace(text,m=>
        made.TryGetValue(m.Groups[1].Value+":"+m.Groups[2].Value,out var value)?json?JsonEncodedText.Encode(value).ToString():Uri.EscapeDataString(value):
            throw new System.IO.InvalidDataException("Something this change needs wasn’t made."));

    // Questions that were taken off the flow a moment ago are left out of its page too.
    public static string Layout(string payload,ICollection<string> gone)
    {
        if (!payload.Contains("{{unless:")) return payload;
        var doc=JsonNode.Parse(payload)!;
        foreach (var view in doc["onAttributeCollection"]!["attributeCollectionPage"]!["views"]!.AsArray())
        {
            var inputs=view!["inputs"]!.AsArray();
            foreach (var input in inputs.ToArray())
            {
                var match=Regex.Match(Value(input!["attribute"]),@"\A\{\{unless:([^{}]+)\}\}(.+)\z");
                if (!match.Success) continue;
                if (gone.Contains(match.Groups[1].Value)) inputs.Remove(input);
                else input["attribute"]=match.Groups[2].Value;
            }
        }
        return doc.ToJsonString();
    }
}

public sealed partial class Restore
{
    const string AnyGuid=@"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}",AnyAttribute=@"extension_[0-9a-fA-F]{32}_[A-Za-z0-9_]+";
    static readonly Regex References=new(AnyAttribute+"|"+AnyGuid);
    readonly Dictionary<string,string> ids=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,(string Kind,string Name)> named=new(StringComparer.OrdinalIgnoreCase);
    readonly List<Unclear> unclear=new();
    readonly HashSet<string> areas;
    readonly Answers? answers;
    readonly JsonObject source,target;
    readonly bool only;
    // Roles and scopes can have other IDs in the other tenant. Their names decide.
    readonly Dictionary<string,string> roleIds=new(StringComparer.OrdinalIgnoreCase);

    static JsonArray Items(JsonObject doc,string part)=>doc["setup"]?[part] as JsonArray ?? new();
    static bool Has(JsonObject doc,string part)=>doc["setup"]?[part] is JsonArray;
    static JsonObject? ById(JsonArray list,string? id)=>id==null?null:list.OfType<JsonObject>().FirstOrDefault(i=>Value(i["id"]).Equals(id,StringComparison.OrdinalIgnoreCase));
    static string NameOf(JsonNode item)=>Value(item["displayName"] ?? item["name"]) is {Length:>0} name?name:Value(item["id"]);
    static string Title(string kind)=>kind switch{"applications"=>"app","groups"=>"group","attributes"=>"custom attribute","providers"=>"identity provider","extensions"=>"custom extension","locations"=>"named location",_=>"item"};

    // Null when the file doesn't say what the tenant has.
    static List<(string Id,string Name)>? Known(JsonObject doc,string kind)
    {
        var list=new List<(string,string)>();
        bool known=false;
        foreach (var items in new[]{doc["index"]?[kind] as JsonArray,doc["setup"]?[kind] as JsonArray})
        {
            if (items==null) continue;
            known=true;
            foreach (var item in items)
            {
                string id=Value(item!["id"]);
                if (list.Any(i=>i.Item1.Equals(id,StringComparison.OrdinalIgnoreCase))) continue;
                // A social provider has the same ID everywhere, and a custom attribute the same ending.
                list.Add((id,kind=="attributes"?Setup.AttributeName(id):kind=="providers" && id.EndsWith("-OAUTH")?id:NameOf(item)));
            }
        }
        return known?list:null;
    }

    void Match()
    {
        foreach (var kind in new[]{"applications","groups","attributes","providers","locations","extensions","themes","policies"})
        {
            if (Known(source,kind) is not {} from) continue;
            var to=Known(target,kind);
            foreach (var (id,name) in from) named[id]=(kind,name);
            // A provider is matched by its ID, but people know it by its name.
            if (kind=="providers") foreach (var item in new[]{source["index"]?[kind],source["setup"]?[kind]}.OfType<JsonArray>().SelectMany(i=>i)) named[Value(item!["id"])]=(kind,NameOf(item));
            if (to==null)
            {
                // Without a list there is nothing to compare with. In the same tenant the ID is still right.
                if (same) foreach (var (id,_) in from) ids[kind+":"+id]=id;
                continue;
            }
            var taken=same?from.Select(f=>f.Id).Where(id=>to.Any(t=>t.Id.Equals(id,StringComparison.OrdinalIgnoreCase))).ToHashSet(StringComparer.OrdinalIgnoreCase):new HashSet<string>();
            foreach (var (id,name) in from)
            {
                string key=kind+":"+id;
                if (kind=="applications" && Stays(id)) continue;
                if (taken.Contains(id)) {ids[key]=id;continue;}
                if (answers!=null && answers.Matches.TryGetValue(key,out var chosen))
                {
                    if (chosen!="" && to.Any(t=>t.Id.Equals(chosen,StringComparison.OrdinalIgnoreCase))) ids[key]=chosen;
                    if (chosen=="" || ids.ContainsKey(key)) continue;
                }
                var found=to.Where(t=>t.Name.Trim().Equals(name.Trim(),StringComparison.OrdinalIgnoreCase) && !taken.Contains(t.Id)).ToArray();
                bool twin=from.Count(f=>f.Name.Trim().Equals(name.Trim(),StringComparison.OrdinalIgnoreCase) && !taken.Contains(f.Id))>1;
                if (found.Length==1 && !twin) ids[key]=found[0].Id;
                else if (found.Length>0 && kind is "applications" or "groups") {if (found.Length>0) unclear.Add(new(kind,id,name,found));}
            }
        }
        foreach (var app in Items(source,"applications"))
        {
            string service=Value(app!["service"]?["id"]);
            if (service=="") continue;
            named[service]=("principals",NameOf(app));
            if (Target("applications",Value(app["id"])) is {} twin && Value(ById(Items(target,"applications"),twin)?["service"]?["id"]) is {Length:>0} there) ids["principals:"+service]=there;
            else if (same && !Has(target,"applications")) ids["principals:"+service]=service;
        }
    }

    // A test app belongs to its own tenant. It only goes along when it is the one app that someone chose.
    bool Stays(string client)=>!same && named.TryGetValue(client,out var what) && what.Kind=="applications" && Setup.TestApp(what.Name) && !Value(source["only"]).Equals(client,StringComparison.OrdinalIgnoreCase);

    void NoApp(string area,string label,string what,string client)
    {
        string name=named.TryGetValue(client,out var known)?known.Name:client;
        bool held=!Has(source,"applications") || ById(Items(source,"applications"),client)!=null;
        ByHand(area,label,null,what,IsUnclear("applications",client)?"More than one app has this name. Say which one to use.":held?Lacks(new[]{"the app "+name}):
            "The app isn’t here. This backup doesn’t hold its settings. Bring it back if Entra still keeps it, or make one with the same name. Then import again.");
        changes[^1]=changes[^1] with{Missing=client};
    }

    string? Target(string kind,string id)=>ids.TryGetValue(kind+":"+id,out var there)?there:null;
    bool IsUnclear(string kind,string id)=>unclear.Any(u=>u.Kind==kind && u.Id.Equals(id,StringComparison.OrdinalIgnoreCase));

    // Replaces every ID that means something else in this tenant. What can't be replaced is named, and the change is left to a person.
    JsonNode? Translate(JsonNode? node,ISet<string> missing)
    {
        if (node is JsonArray list) return new JsonArray(list.Select(n=>Translate(n,missing)).ToArray());
        if (node is JsonObject obj)
        {
            var result=new JsonObject();
            foreach (var (key,value) in obj) result[key]=Translate(value,missing);
            return result;
        }
        if (node is not JsonValue leaf || !leaf.TryGetValue<string>(out var text)) return node?.DeepClone();
        return JsonValue.Create(References.Replace(text,m=>
        {
            if (!named.TryGetValue(m.Value,out var what))
            {
                if (!same && m.Value.StartsWith("extension_",StringComparison.OrdinalIgnoreCase)) missing.Add("the custom attribute "+Setup.AttributeName(m.Value));
                return m.Value;
            }
            if (Target(what.Kind,m.Value) is {} there) return there;
            missing.Add($"the {Title(what.Kind=="principals"?"applications":what.Kind)} {what.Name}");
            return m.Value;
        }));
    }

    // What someone reads says the name of a new object, not the mark that stands for its ID.
    string? Readable(string? text)=>text==null?null:Regex.Replace(text,@"\{\{new:([a-z]+):([^{}]+)\}\}",m=>
        (named.TryGetValue(m.Groups[2].Value,out var what)?what.Name:Title(m.Groups[1].Value))+" (new)");

    static string Lacks(IEnumerable<string> missing)=>"Needs "+string.Join(", ",missing.Take(3))+(missing.Count()>3?$" and {missing.Count()-3} more":"")+", which isn’t here. Import that too, or create it first.";

    // Empty texts, empty lists and values that aren't set mean the same.
    static JsonNode? Slim(JsonNode? node)
    {
        if (node is JsonArray list) return list.Count==0?null:new JsonArray(list.Select(Slim).ToArray());
        if (node is JsonValue v && v.TryGetValue<string>(out var text) && text=="") return null;
        if (node is not JsonObject obj) return node?.DeepClone();
        var result=new JsonObject();
        foreach (var (key,value) in obj.OrderBy(p=>p.Key,StringComparer.Ordinal))
            if (key!="@odata.type" && Slim(value) is {} kept) result[key]=kept;
        return result.Count==0?null:result;
    }

    // A list where the order says nothing.
    static JsonNode? Sorted(JsonNode? node)
    {
        if (node is JsonArray list) return new JsonArray(list.Select(Sorted).OrderBy(n=>n?.ToJsonString(),StringComparer.Ordinal).ToArray());
        if (node is not JsonObject obj) return node?.DeepClone();
        var result=new JsonObject();
        foreach (var (key,value) in obj) result[key]=Sorted(value);
        return result;
    }

    void Change(string area,string setting,JsonNode? old,JsonNode? next,int step,string path,JsonNode body,string? by=null,string? note=null,string method="PATCH")
    {
        var before=Slim(old);
        var after=Slim(next);
        if (before==null && after==null) return;
        bool equal=JsonNode.DeepEquals(Sorted(before),Sorted(after));
        string action=equal?"Same":next==null?"Preserve":by!=null?"Manual":"Update";
        changes.Add(new(area,setting,Show(before),Show(after),action,action=="Update"?path:null,action=="Update"?method:null,action=="Update"?body.ToJsonString():null){Step=step,Note=action=="Manual"?by:action=="Update"?note:null});
    }

    void ByHand(string area,string setting,string? before,string? after,string why)=>changes.Add(new(area,setting,before,after,"Manual"){Note=why});
    void Extra(string area,string setting,string what)
    {
        if (!only) changes.Add(new(area,setting,what,null,"Preserve"));
    }

    // Every part that both sides know. A part that this tenant didn't show is named instead of treated as empty.
    bool Ready(string part,string area)
    {
        if (!Has(source,part)) return false;
        if (Has(target,part)) return true;
        if (Items(source,part).Count>0)
            ByHand(area,Setup.Parts.Single(p=>p.Key==part).Title,"Couldn’t be read",Items(source,part).Count+" in the backup",Issue(target,part) ?? "This tenant’s settings couldn’t be read.");
        return false;
    }

    static string? Issue(JsonObject doc,string part)=>(doc["coverage"] as JsonArray)?.FirstOrDefault(c=>Value(c!["part"])==part) is {} row && Value(row["reason"]) is {Length:>0} why?why:null;

    void Attributes()
    {
        const string area="Attributes";
        if (!Ready("attributes",area)) return;
        var there=Items(target,"attributes");
        string store=(Known(target,"applications")?.FirstOrDefault(a=>Setup.Store(a.Name)).Id ?? "").Replace("-","");
        if (store=="" && there.Count>0) store=Regex.Match(Value(there[0]!["id"]),"[0-9a-fA-F]{32}").Value;
        foreach (var item in Items(source,"attributes").OfType<JsonObject>())
        {
            string id=Value(item["id"]),name=Setup.AttributeName(id),label=Value(item["displayName"]);
            if (ById(there,Target("attributes",id)) is {} now)
            {
                if (Value(now["dataType"])!=Value(item["dataType"])) ByHand(area,name+" / dataType",Value(now["dataType"]),Value(item["dataType"]),"The type of a custom attribute can’t be changed. Make a new one with another name.");
                Change(area,name+" / description",now["description"],item["description"],10,"identity/userFlowAttributes/"+Value(now["id"]),new JsonObject{["description"]=item["description"]?.DeepClone()});
                if (changes.Count==0 || !changes[^1].Setting.StartsWith(name+" / ")) changes.Add(new(area,name,Value(now["dataType"]),Value(item["dataType"]),"Same"));
                continue;
            }
            // Entra makes the ID from the name, without its spaces.
            var body=new JsonObject{["displayName"]=label.Replace(" ","")==name?label:name,["description"]=Value(item["description"]) is {Length:>0} text?text:label,["dataType"]=Value(item["dataType"])};
            changes.Add(new(area,name,null,Value(item["dataType"]),"Create","identity/userFlowAttributes","POST",body.ToJsonString()){Step=10,Key="attributes:"+id});
            ids["attributes:"+id]=store!=""?$"extension_{store}_{name}":$"{{{{new:attributes:{id}}}}}";
        }
        foreach (var item in there.Where(t=>!ids.ContainsValue(Value(t!["id"])))) Extra(area,Setup.AttributeName(Value(item!["id"])),Value(item["dataType"]));
    }

    static bool PlainGroup(JsonObject g)=>g["securityEnabled"]?.ToString()=="true" && g["mailEnabled"]?.ToString()!="true" && g["isAssignableToRole"]?.ToString()!="true" && g["onPremisesSyncEnabled"]?.ToString()!="true" &&
        (g["groupTypes"] as JsonArray ?? new()).Count==0;

    void Groups()
    {
        const string area="Groups";
        if (!Ready("groups",area)) return;
        var there=Items(target,"groups");
        foreach (var item in Items(source,"groups").OfType<JsonObject>())
        {
            string id=Value(item["id"]),name=NameOf(item);
            if (IsUnclear("groups",id)) {ByHand(area,name,"More than one group has this name","Group","Say which group to use on the page before this one.");continue;}
            var missing=new SortedSet<string>();
            var about=Translate(item["description"],missing);
            string? by=!PlainGroup(item)?"Only cloud security groups without admin roles can be changed here.":missing.Count>0?Lacks(missing):null;
            if (ById(there,Target("groups",id)) is {} now)
            {
                string path="groups/"+Value(now["id"]);
                int at=changes.Count;
                Change(area,name+" / displayName",now["displayName"],item["displayName"],20,path,new JsonObject{["displayName"]=name},by);
                Change(area,name+" / description",now["description"],about,20,path,new JsonObject{["description"]=about?.DeepClone()},by);
                if (changes.Skip(at).All(c=>c.Action=="Same")) {changes.RemoveRange(at,changes.Count-at);changes.Add(new(area,name,"Group","Group","Same"));}
                else changes.RemoveAll(c=>c.Setting==name+" / displayName" && c.Action=="Same");
                continue;
            }
            if (by!=null) {ByHand(area,name,null,"Group",by);continue;}
            string alias=Regex.Replace(Value(item["mailNickname"]),"[^A-Za-z0-9._-]","") is {Length:>0} nick?nick:"group"+id.Substring(0,8);
            var body=new JsonObject{["displayName"]=name,["mailEnabled"]=false,["mailNickname"]=alias,["securityEnabled"]=true};
            if (Value(about) is {Length:>0} text) body["description"]=text;
            changes.Add(new(area,name,null,"Security group without members","Create","groups","POST",body.ToJsonString()){Step=20,Key="groups:"+id});
            ids["groups:"+id]=$"{{{{new:groups:{id}}}}}";
        }
        int extra=there.Count(t=>!ids.ContainsValue(Value(t!["id"])));
        if (extra>0) Extra(area,extra==1?"1 other group":extra+" other groups","Not in the backup");
    }

    void Providers()
    {
        const string area="Providers",path="identity/identityProviders";
        if (!Ready("providers",area)) return;
        var there=Items(target,"providers");
        foreach (var item in Items(source,"providers").OfType<JsonObject>())
        {
            string id=Value(item["id"]),name=NameOf(item),type=Value(item["@odata.type"]);
            bool social=type.EndsWith("socialIdentityProvider") && !(name+Value(item["identityProviderType"])).Contains("Apple");
            string own=answers!=null && answers.ClientIds.TryGetValue(id,out var other) && other!=""?other:Value(item["clientId"]);
            if (ById(there,Target("providers",id)) is {} now)
            {
                Change(area,name+" / displayName",now["displayName"],item["displayName"],15,path+"/"+id,new JsonObject{["@odata.type"]=type,["displayName"]=name},social?null:"Change this provider in Entra.");
                // Every tenant normally has a registration of its own at the provider.
                if (same || answers?.ClientIds.ContainsKey(id)==true)
                {
                    int at=changes.Count;
                    Change(area,name+" / clientId",now["clientId"],JsonValue.Create(own),15,path+"/"+id,new JsonObject{["@odata.type"]=type,["clientId"]=own,["clientSecret"]=$"{{{{secret:providers:{id}}}}}"},social?null:"Change this provider in Entra.");
                    if (changes.Count>at && changes[^1].Action=="Update") changes[^1]=changes[^1] with{Secret=name+" client secret"};
                }
                continue;
            }
            if (!social) {ByHand(area,name,null,"Identity provider","This kind of provider can only be added in Entra. Do that first, then import its user flows.");continue;}
            var body=new JsonObject{["@odata.type"]="#microsoft.graph.socialIdentityProvider",["displayName"]=name,["identityProviderType"]=Value(item["identityProviderType"]),["clientId"]=own,["clientSecret"]=$"{{{{secret:providers:{id}}}}}"};
            changes.Add(new(area,name,null,Value(item["identityProviderType"]),"Create",path,"POST",body.ToJsonString()){Step=15,Key="providers:"+id,Secret=name+" client secret"});
            ids["providers:"+id]=id;
        }
        foreach (var item in there.Where(t=>!ids.ContainsKey("providers:"+Value(t!["id"])))) Extra(area,NameOf(item!),"Identity provider");
    }

    // ---- Apps ----

    static JsonNode? Without(JsonNode? node,params string[] keys)
    {
        var copy=node?.DeepClone();
        if (copy is JsonObject obj) foreach (var key in keys) obj.Remove(key);
        return copy;
    }

    // Keeps what this tenant has in addition, because a role or scope in use must not disappear. Same names get this tenant's IDs.
    JsonArray Merge(string app,JsonNode? wanted,JsonNode? now,bool write)
    {
        var have=(now as JsonArray ?? new()).OfType<JsonObject>().ToArray();
        var result=new JsonArray();
        foreach (var role in (wanted as JsonArray ?? new()).OfType<JsonObject>())
        {
            var copy=role.DeepClone().AsObject();
            string id=Value(role["id"]);
            var twin=have.FirstOrDefault(h=>Value(h["id"]).Equals(id,StringComparison.OrdinalIgnoreCase)) ?? have.FirstOrDefault(h=>Value(role["value"])!="" && Value(h["value"])==Value(role["value"]));
            if (twin!=null) {copy["id"]=Value(twin["id"]);roleIds[app+"/"+id]=Value(twin["id"]);}
            copy.Remove("origin");
            result.Add(copy);
        }
        if (write) foreach (var other in have.Where(h=>!result.Any(r=>Value(r!["id"]).Equals(Value(h["id"]),StringComparison.OrdinalIgnoreCase)))) result.Add(Without(other,"origin"));
        return result;
    }

    JsonNode? Merged(string app,string field,JsonNode? wanted,JsonNode? now,bool write)
    {
        if (field=="appRoles") return wanted==null?null:Merge(app,wanted,now,write);
        if (field!="api" || wanted is not JsonObject) return wanted?.DeepClone();
        var api=wanted.DeepClone().AsObject();
        api["oauth2PermissionScopes"]=Merge(app,wanted["oauth2PermissionScopes"],now?["oauth2PermissionScopes"],write);
        return api;
    }

    // Permissions on an API of your own point at its scopes, which can have other IDs here.
    JsonNode? Permissions(JsonNode? node)
    {
        var copy=node?.DeepClone();
        foreach (var api in copy as JsonArray ?? new())
            foreach (var access in api!["resourceAccess"] as JsonArray ?? new())
                if (roleIds.TryGetValue(Value(api["resourceAppId"])+"/"+Value(access!["id"]),out var here)) access["id"]=here;
        return copy;
    }

    void Applications()
    {
        const string area="Apps";
        if (!Ready("applications",area)) return;
        var there=Items(target,"applications");
        var apps=Items(source,"applications").OfType<JsonObject>().Where(a=>!Stays(Value(a["id"]))).ToArray();
        int tests=Items(source,"applications").Count-apps.Length;
        if (tests>0) ByHand(area,"Test apps",null,tests+" in the backup","Test apps aren’t copied to another tenant. Make new ones with Test user sign-in.");
        string tool=Value(target["toolClient"]);
        bool Skipped(JsonObject app)=>IsUnclear("applications",Value(app["id"])) || tool!="" && Target("applications",Value(app["id"]))?.Equals(tool,StringComparison.OrdinalIgnoreCase)==true;
        // IDs come first, because apps point at each other.
        foreach (var app in apps)
        {
            string id=Value(app["id"]);
            var now=ById(there,Target("applications",id));
            Merge(id,app["app"]?["appRoles"] ?? app["roles"],now?["app"]?["appRoles"] ?? now?["roles"],false);
            Merge(id,app["app"]?["api"]?["oauth2PermissionScopes"],now?["app"]?["api"]?["oauth2PermissionScopes"],false);
            if (now==null && Creatable(app) && !Skipped(app))
            {
                ids["applications:"+id]=$"{{{{new:applications:{id}}}}}";
                if (Value(app["service"]?["id"]) is {Length:>0} service) ids["principals:"+service]=$"{{{{new:principals:{id}}}}}";
            }
        }
        foreach (var app in apps)
        {
            string id=Value(app["id"]),name=NameOf(app);
            var now=ById(there,Target("applications",id));
            if (Skipped(app)) {ByHand(area,name,IsUnclear("applications",id)?"More than one app has this name":"This app’s own registration",Kind(app),IsUnclear("applications",id)?"Say which app to use on the page before this one.":"It is never changed from a backup.");continue;}
            if (now==null) NewApp(app,id,name);
            else SameApp(app,now,id,name);
            Assignments(app,now,id,name);
        }
        foreach (var other in there.Where(t=>!ids.Any(p=>p.Key.StartsWith("applications:") && p.Value.Equals(Value(t!["id"]),StringComparison.OrdinalIgnoreCase)))) Extra(area,NameOf(other!),Kind(other!));
    }

    static bool Creatable(JsonObject app)=>app["app"] is JsonObject && Value(app["template"]) is "" or Setup.CustomTemplate;
    static string Kind(JsonNode app)=>Value(app["service"]?["preferredSingleSignOnMode"])=="saml"?"SAML app":app["app"]==null?"App from another organization":"App";
    static bool Cut(JsonObject? app,string field)=>(app?["shortened"] as JsonArray ?? new()).Any(s=>Value(s)==field);
    const string CutNote="This address had something after ? that isn’t kept in backups, because it can be a secret. Enter it in Entra.";

    void NewApp(JsonObject app,string id,string name)
    {
        const string area="Apps";
        if (!Creatable(app)) {ByHand(area,name,null,Kind(app),app["app"]==null?"Another organization owns this app. Add it from there.":"This app comes from the Entra gallery. Add it from the gallery first, then import again.");return;}
        var wanted=app["app"]!.AsObject();
        // These can point at other apps or at the new client ID, so they follow once every app exists.
        string[] later={"identifierUris","requiredResourceAccess","nativeAuthenticationApisEnabled","defaultRedirectUri","samlMetadataUrl"};
        var body=new JsonObject();
        foreach (var field in Setup.AppSettings)
        {
            if (later.Contains(field) || Cut(app,"app."+field) || Slim(wanted[field])==null) continue;
            var missing=new SortedSet<string>();
            var value=field=="api"?Without(wanted[field],"preAuthorizedApplications","knownClientApplications"):wanted[field];
            var ready=Translate(value,missing);
            if (missing.Count>0) ByHand(area,name+" / "+field,null,Show(Slim(value)),Lacks(missing));
            else body[field]=Drop(ready);
        }
        var keys=new JsonArray();
        foreach (var key in app["certificates"] as JsonArray ?? new())
            if (!DateTimeOffset.TryParse(Value(key!["ends"]),System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,out var ends) || ends>DateTimeOffset.UtcNow)
                keys.Add(new JsonObject{["type"]="AsymmetricX509Cert",["usage"]="Verify",["key"]=Value(key["public"]),["displayName"]=Value(key["name"])});
        if (keys.Count>0) body["keyCredentials"]=keys;
        var follow=new List<Delta>();
        if (app["service"] is JsonObject service)
        {
            var enterprise=new JsonObject{["appId"]=$"{{{{new:applications:{id}}}}}"};
            if (Slim(service["tags"])!=null) enterprise["tags"]=service["tags"]!.DeepClone();
            follow.Add(new(area,name+" / Enterprise app",null,null,"Create","servicePrincipals","POST",enterprise.ToJsonString()){Key="principals:"+id});
            var rest=new JsonObject();
            foreach (var field in Setup.ServiceSettings) if (field!="tags" && !Cut(app,"service."+field) && Slim(service[field])!=null) rest[field]=Drop(service[field]!.DeepClone());
            if (rest.Count>0) follow.Add(new(area,name+" / Enterprise app settings",null,null,"Update",$"servicePrincipals/{{{{new:principals:{id}}}}}","PATCH",rest.ToJsonString()));
        }
        changes.Add(new(area,name,null,Kind(app)+" with a new client ID","Create","applications","POST",body.ToJsonString()){Step=40,Key="applications:"+id,Take="appId",Follow=follow.ToArray(),
            Note=(app["credentials"] as JsonArray ?? new()).Any(c=>Value(c!["kind"])=="Secret")?"Needs a new secret afterwards.":null});
        var links=new JsonObject();
        foreach (var field in later.Append("api"))
        {
            var value=field=="api"?wanted["api"]:wanted[field];
            if (Slim(value)==null || field=="api" && Slim(value!["preAuthorizedApplications"])==null && Slim(value["knownClientApplications"])==null) continue;
            var missing=new SortedSet<string>();
            var ready=Translate(field=="requiredResourceAccess"?Permissions(value):value,missing);
            if (Cut(app,"app."+field) || missing.Count>0) ByHand(area,name+" / "+field,null,Show(Slim(value)),missing.Count>0?Lacks(missing):CutNote);
            else links[field]=Drop(ready);
        }
        if (links.Count>0)
            changes.Add(new(area,name+" / API permissions and identifiers",null,Show(links),"Update",$"applications(appId='{{{{new:applications:{id}}}}}')","PATCH",links.ToJsonString()){Step=42});
        foreach (var cut in (app["shortened"] as JsonArray ?? new()).Select(Value).Where(c=>!later.Contains(c.Substring(c.IndexOf('.')+1)))) ByHand(area,name+" / "+cut.Substring(cut.IndexOf('.')+1),null,"Shortened address",CutNote);
    }

    // Graph takes null for a value that isn't set, but not for every nested one.
    static JsonNode? Drop(JsonNode? node)
    {
        if (node is JsonArray list) return new JsonArray(list.Select(Drop).ToArray());
        if (node is not JsonObject obj) return node?.DeepClone();
        var result=new JsonObject();
        foreach (var (key,value) in obj) if (value!=null) result[key]=Drop(value);
        return result;
    }

    void SameApp(JsonObject app,JsonObject now,string id,string name)
    {
        const string area="Apps";
        int at=changes.Count;
        string there=Value(now["id"]);
        void Compare(string part,string field,int step,string path)
        {
            var wanted=app[part]?[field];
            var current=now[part]?[field];
            var missing=new SortedSet<string>();
            // A setting that isn't in the backup stays as it is.
            if (wanted==null) return;
            var shown=Translate(field=="requiredResourceAccess"?Permissions(wanted):Merged(id,field,wanted,current,false),missing);
            var compared=field is "appRoles" or "api"?Common(field,shown,current):current?.DeepClone();
            var send=Translate(field=="requiredResourceAccess"?Permissions(wanted):Merged(id,field,wanted,current,true),new HashSet<string>());
            string? by=Cut(app,part+"."+field) || Cut(now,part+"."+field)?CutNote:missing.Count>0?Lacks(missing):null;
            Change(area,name+" / "+field,compared,shown,step,path,new JsonObject{[field]=Drop(send)},by);
        }
        if (app["app"]!=null && now["app"]!=null) foreach (var field in Setup.AppSettings) Compare("app",field,42,$"applications(appId='{there}')");
        if (app["service"]!=null)
        {
            if (Value(now["service"]?["id"]) is {Length:>0} service) foreach (var field in Setup.ServiceSettings) Compare("service",field,43,"servicePrincipals/"+service);
            else
            {
                changes.Add(new(area,name+" / Enterprise app",null,"Lets people sign in to the app here","Create","servicePrincipals","POST",new JsonObject{["appId"]=there}.ToJsonString()){Step=43,Key="principals:"+id});
                ids["principals:"+Value(app["service"]!["id"])]=$"{{{{new:principals:{id}}}}}";
            }
        }
        if (changes.Skip(at).All(c=>c.Action=="Same")) {changes.RemoveRange(at,changes.Count-at);changes.Add(new(area,name,Kind(now),Kind(app),"Same"));}
        else changes.RemoveAll(c=>c.Action=="Same" && c.Area==area && c.Setting.StartsWith(name+" / ",StringComparison.Ordinal));
    }

    // Roles and scopes that only this tenant has are kept, so they aren't a difference.
    static JsonNode? Common(string field,JsonNode? wanted,JsonNode? now)
    {
        static JsonArray Keep(JsonNode? list,JsonNode? wanted)=>new((list as JsonArray ?? new()).Where(i=>(wanted as JsonArray ?? new()).Any(w=>Value(w!["id"]).Equals(Value(i!["id"]),StringComparison.OrdinalIgnoreCase))).Select(i=>Without(i,"origin")).ToArray());
        if (field=="appRoles") return Keep(now,wanted);
        if (now is not JsonObject) return now?.DeepClone();
        var copy=now.DeepClone();
        copy["oauth2PermissionScopes"]=Keep(now["oauth2PermissionScopes"],wanted?["oauth2PermissionScopes"]);
        return copy;
    }

    void Assignments(JsonObject app,JsonObject? now,string id,string name)
    {
        const string area="Apps";
        if (app["groupsUnread"]!=null || now?["groupsUnread"]!=null) {ByHand(area,name+" / Assigned groups","Couldn’t be read",null,"Check the assigned groups in Entra.");return;}
        if (app["service"]==null || Target("principals",Value(app["service"]!["id"])) is not {} service) return;
        var have=(now?["groups"] as JsonArray ?? new()).OfType<JsonObject>().ToList();
        foreach (var item in (app["groups"] as JsonArray ?? new()).OfType<JsonObject>())
        {
            string group=Value(item["name"]),role=Value(item["role"]);
            if (roleIds.TryGetValue(id+"/"+role,out var here)) role=here;
            string label=name+" / Group "+group;
            if (Target("groups",Value(item["group"])) is not {} principal)
            {
                ByHand(area,label,null,"Assigned",IsUnclear("groups",Value(item["group"]))?"More than one group has this name. Say which one to use.":Lacks(new[]{"the group "+group}));
                continue;
            }
            if (have.FirstOrDefault(h=>Value(h["group"]).Equals(principal,StringComparison.OrdinalIgnoreCase) && Value(h["role"]).Equals(role,StringComparison.OrdinalIgnoreCase)) is {} match) {have.Remove(match);continue;}
            changes.Add(new(area,label,null,"Assigned","Add",$"servicePrincipals/{service}/appRoleAssignedTo","POST",new JsonObject{["principalId"]=principal,["resourceId"]=service,["appRoleId"]=role}.ToJsonString()){Step=45});
        }
        foreach (var extra in have) if (!only)
            changes.Add(new(area,name+" / Group "+Value(extra["name"]),"Assigned",null,"Remove",$"servicePrincipals/{service}/appRoleAssignedTo/{Uri.EscapeDataString(Value(extra["id"]))}","DELETE"){Step=45,Optional=true,Note="Its members can lose access to the app."});
    }

    void Claims()
    {
        const string area="Claims";
        foreach (var app in Items(source,"applications").OfType<JsonObject>().Where(a=>a.ContainsKey("claims")))
        {
            string id=Value(app["id"]),name=NameOf(app);
            var now=ById(Items(target,"applications"),Target("applications",id));
            var wanted=app["claims"];
            if (now!=null && !now.ContainsKey("claims")) {if (wanted!=null) ByHand(area,name,"Couldn’t be read",Show(Slim(wanted)),Issue(target,"claims") ?? "Compare the claims of this app in Entra.");continue;}
            if (wanted==null) {if (now?["claims"]!=null) Extra(area,name,"Claims of its own");continue;}
            var missing=new SortedSet<string>();
            var ready=Translate(wanted,missing);
            string? by=missing.Count>0?Lacks(missing):Target("principals",Value(app["service"]?["id"]))==null?"The app isn’t here yet. Import it too.":null;
            Change(area,name+" / Claims",now?["claims"],ready,46,$"beta/servicePrincipals/{Target("principals",Value(app["service"]?["id"]))}/claimsPolicy",Drop(ready)!,by,"Decides which ID the app gets. Test one sign-in afterwards.","PUT");
        }
    }

    // ---- Extensions and listeners ----

    void Extensions()
    {
        const string area="Extensions",path="identity/customAuthenticationExtensions";
        if (Ready("extensions",area))
        {
            var there=Items(target,"extensions");
            foreach (var item in Items(source,"extensions").OfType<JsonObject>())
            {
                string id=Value(item["id"]),name=NameOf(item);
                bool cut=Cut(item,"endpointConfiguration");
                var missing=new SortedSet<string>();
                var ready=Translate(Without(item,"id","shortened","createdDateTime"),missing)!.AsObject();
                if (ById(there,Target("extensions",id)) is {} now)
                {
                    foreach (var field in ready.Select(p=>p.Key).Where(k=>k!="@odata.type"))
                        Change(area,name+" / "+field,now[field],ready[field],50,path+"/"+Value(now["id"]),new JsonObject{["@odata.type"]=Value(item["@odata.type"]),[field]=ready[field]?.DeepClone()},
                            field=="endpointConfiguration" && (cut || Cut(now,field))?CutNote:missing.Count>0?Lacks(missing):null);
                    continue;
                }
                if (missing.Count>0) {ByHand(area,name,null,"Custom extension",Lacks(missing));continue;}
                if (!same && answers==null) {ByHand(area,name,null,"Custom extension","It calls an address outside Entra. Check that address in the app before copying.");continue;}
                if (cut) ready["endpointConfiguration"]!["targetUrl"]=$"{{{{secret:extensions:{id}}}}}";
                changes.Add(new(area,name,null,Value(item["endpointConfiguration"]?["targetUrl"]) is {Length:>0} url?url:"Custom extension","Create",path,"POST",Drop(ready)!.ToJsonString()){Step=50,Key="extensions:"+id,
                    Secret=cut?"Full address of "+name:null,Note="Its app also needs permission to receive these calls. Check that in Entra."});
                ids["extensions:"+id]=$"{{{{new:extensions:{id}}}}}";
            }
            foreach (var item in there.Where(t=>!ids.ContainsValue(Value(t!["id"])))) Extra(area,NameOf(item!),"Custom extension");
        }
        if (!Ready("listeners",area)) return;
        const string root="identity/authenticationEventListeners";
        static string Called(JsonNode? listener)=>Value(listener?["handler"]?["customExtension"]?["id"]);
        static string[] Apps(JsonNode? listener)=>(listener?["conditions"]?["applications"]?["includeApplications"] as JsonArray ?? new()).Select(a=>Value(a!["appId"])).ToArray();
        var left=Items(target,"listeners").OfType<JsonObject>().ToList();
        foreach (var item in Items(source,"listeners").OfType<JsonObject>())
        {
            string kind=Value(item["@odata.type"]).Split('.').Last();
            string extension=Called(item),label=Regex.Replace(kind,"Listener$","")+(named.TryGetValue(extension,out var what)?" › "+what.Name:"");
            var missing=new SortedSet<string>();
            var own=Without(item,"id")!;
            if (own["conditions"]?["applications"]?["includeApplications"] is JsonArray uses && uses.Count>0)
            {
                foreach (var app in uses.Where(a=>Stays(Value(a!["appId"]))).ToArray()) uses.Remove(app);
                if (uses.Count==0) continue;
            }
            var ready=Translate(own,missing)!.AsObject();
            var now=(same?left.FirstOrDefault(l=>Value(l["id"])==Value(item["id"])):null) ?? left.FirstOrDefault(l=>Value(l["@odata.type"])==Value(item["@odata.type"]) && Called(l).Equals(Called(ready),StringComparison.OrdinalIgnoreCase) && (Called(ready)!="" || Apps(l).Intersect(Apps(ready)).Any()));
            if (now!=null)
            {
                left.Remove(now);
                foreach (var app in Apps(ready).Except(Apps(now),StringComparer.OrdinalIgnoreCase))
                    if (Unknown(app)) ByHand(area,label,null,"Used by an app",Lacks(missing));
                    else changes.Add(new(area,label+" / App "+AppName(app),null,"Runs for this app","Add",$"{root}/{Value(now["id"])}/conditions/applications/includeApplications","POST",
                        new JsonObject{["@odata.type"]="#microsoft.graph.authenticationConditionApplication",["appId"]=app}.ToJsonString()){Step=60});
                if (!only) foreach (var app in Apps(now).Except(Apps(ready),StringComparer.OrdinalIgnoreCase))
                    changes.Add(new(area,label+" / App "+AppName(app),"Runs for this app",null,"Remove",$"{root}/{Value(now["id"])}/conditions/applications/includeApplications/{app}","DELETE"){Step=60,Optional=true});
                if (Value(now["handler"]?["@odata.type"])!=Value(ready["handler"]?["@odata.type"]) || Called(now)!=Called(ready)) ByHand(area,label,Show(Slim(now["handler"])),Show(Slim(ready["handler"])),"Change what this event calls in Entra.");
                else if (Apps(now).Length==Apps(ready).Length && !Apps(now).Except(Apps(ready),StringComparer.OrdinalIgnoreCase).Any()) changes.Add(new(area,label,"Event listener","Event listener","Same"));
                continue;
            }
            if (missing.Count>0) {ByHand(area,label,null,"Event listener",Lacks(missing));continue;}
            changes.Add(new(area,label,null,"Event listener","Create",root,"POST",Drop(ready)!.ToJsonString()){Step=60});
        }
        foreach (var other in left) Extra(area,Regex.Replace(Value(other["@odata.type"]).Split('.').Last(),"Listener$",""),"Event listener");
    }

    // An app that Translate had to leave as it was.
    bool Unknown(string app)=>named.TryGetValue(app,out var what) && what.Kind=="applications" && Target("applications",app)==null;
    string AppName(string client)
    {
        var token=Regex.Match(client,@"\A\{\{new:applications:(.+)\}\}\z");
        if (token.Success && named.TryGetValue(token.Groups[1].Value,out var made)) return made.Name;
        return Known(target,"applications")?.FirstOrDefault(a=>a.Id.Equals(client,StringComparison.OrdinalIgnoreCase)).Name is {Length:>0} name?name:named.TryGetValue(client,out var what)?what.Name:client;
    }

    // ---- Themes ----

    void Themes()
    {
        const string area="Themes",listeners="beta/identity/authenticationEventListeners";
        if (!Ready("themes",area)) return;
        string place=$"beta/organization/{Value(target["tenantId"])}/branding/themes";
        var there=Items(target,"themes");
        int room=5-there.Count;
        foreach (var theme in Items(source,"themes").OfType<JsonObject>())
        {
            string id=Value(theme["id"]),name=NameOf(theme);
            var files=theme["files"]!.AsArray().OfType<JsonObject>().ToArray();
            static string Info(JsonNode f)=>$"{f["contentType"]} · {f["size"]} bytes · {f["sha256"]}";
            var now=ById(there,Target("themes",id));
            bool css=!same && files.Any(f=>Value(f["field"])=="customCSS");
            if (now==null)
            {
                if (room<=0) {ByHand(area,name,null,"Theme","A tenant can have five themes. Remove one in Entra first.");continue;}
                if (!same && answers==null) {ByHand(area,name,null,"Theme","It can hold web addresses. Use the app to check them before copying.");continue;}
                room--;
                string root=$"{place}/{{{{new:themes:{id}}}}}/localizations";
                var follow=new List<Delta>();
                foreach (var language in theme["languages"]!.AsArray().OfType<JsonObject>().OrderBy(l=>Value(l["locale"])=="0"?0:1))
                    follow.Add(new(area,name+" / "+Value(language["locale"]),null,null,"Create",root,"POST",Without(language["settings"],"shortened")!.ToJsonString()){Language=Value(language["locale"])});
                foreach (var file in files.Where(f=>(same || Value(f["field"])!="customCSS") && Value(f["contentType"])!="application/octet-stream"))
                    follow.Add(new(area,name+" / "+Value(file["field"]),null,null,"Upload",$"{root}/{Value(file["locale"])}/{Value(file["field"])}","PUT",Value(file["base64"]),Value(file["contentType"])){Language=Value(file["locale"])});
                changes.Add(new(area,name,null,$"Theme with {(files.Length==1?"1 file":files.Length+" files")}","Create",place,"POST",new JsonObject{["name"]=name}.ToJsonString()){Step=65,Key="themes:"+id,Follow=follow.ToArray(),
                    Note=theme["isDefaultTheme"]?.ToString()=="true"?"It was the default theme. The new one isn’t. Change that in Entra.":null});
                ids["themes:"+id]=$"{{{{new:themes:{id}}}}}";
            }
            else
            {
                int at=changes.Count;
                foreach (var language in theme["languages"]!.AsArray().OfType<JsonObject>())
                {
                    string locale=Value(language["locale"]);
                    var current=now["languages"]!.AsArray().OfType<JsonObject>().FirstOrDefault(l=>Value(l["locale"])==locale);
                    Change(area,name+" / "+(locale=="0"?"Settings":locale),current?["settings"],language["settings"],65,"",new JsonObject(),"Change the colors, texts and links of this theme in Entra.");
                }
                foreach (var file in files)
                {
                    var current=now["files"]!.AsArray().OfType<JsonObject>().FirstOrDefault(f=>Value(f["locale"])==Value(file["locale"]) && Value(f["field"])==Value(file["field"]));
                    if (current!=null && Value(current["sha256"])==Value(file["sha256"])) continue;
                    if (!same && Value(file["field"])=="customCSS" || Value(file["contentType"])=="application/octet-stream") {ByHand(area,name+" / "+Value(file["field"]),current==null?null:Info(current),Info(file),"Check this file, then upload it in Entra.");continue;}
                    changes.Add(new(area,name+" / "+Value(file["field"]),current==null?null:Info(current),Info(file),"Upload",$"{place}/{Value(now["id"])}/localizations/{Value(file["locale"])}/{Value(file["field"])}","PUT",Value(file["base64"]),Value(file["contentType"])){Step=65,Language=Value(file["locale"])});
                }
                changes.RemoveAll(c=>c.Area==area && c.Action=="Same" && c.Setting.StartsWith(name+" / "));
                if (changes.Count==at) changes.Add(new(area,name,"Theme","Theme","Same"));
            }
            if (css && now==null) ByHand(area,name+" / customCSS",null,"Custom CSS","CSS from another tenant isn’t copied. Check it, then upload it in Entra.");
            string use=Value(now?["listener"]);
            foreach (var client in theme["apps"]!.AsArray().Select(Value))
            {
                if (Stays(client)) continue;
                string label=name+" / App "+(named.TryGetValue(client,out var what)?what.Name:client);
                if (Target("applications",client) is not {} app) {NoApp(area,label,"Uses this theme",client);continue;}
                var other=there.FirstOrDefault(t=>t!["apps"]!.AsArray().Any(a=>Value(a).Equals(app,StringComparison.OrdinalIgnoreCase)));
                if (other!=null && now!=null && Value(other["id"])==Value(now["id"])) continue;
                if (other!=null) {ByHand(area,label,"Uses "+NameOf(other),"Uses this theme","The app has another theme now. Change it on the app’s page.");continue;}
                var link=new JsonObject{["@odata.type"]="#microsoft.graph.authenticationConditionApplication",["appId"]=app};
                if (use!="") {changes.Add(new(area,label,null,"Uses this theme","Add",$"{listeners}/{use}/conditions/applications/includeApplications","POST",link.ToJsonString()){Step=67});continue;}
                changes.Add(new(area,label,null,"Uses this theme","Add",listeners,"POST",new JsonObject{["@odata.type"]="#microsoft.graph."+Setup.ThemeEvent,["priority"]=500,
                    ["handler"]=new JsonObject{["@odata.type"]="#microsoft.graph.onPageRenderStartBrandingOverrideHandler",["brandingTheme"]=new JsonObject{["id"]=Target("themes",id),["name"]=name}},
                    ["conditions"]=new JsonObject{["applications"]=new JsonObject{["includeAllApplications"]=false,["includeApplications"]=new JsonArray(link)}}}.ToJsonString()){Step=66,Key="themeuse:"+id});
                use=$"{{{{new:themeuse:{id}}}}}";
            }
        }
        foreach (var item in there.Where(t=>!ids.ContainsValue(Value(t!["id"])))) Extra(area,NameOf(item!),"Theme");
    }

    // ---- MFA and sign-in methods ----

    void Mfa()
    {
        const string area="Mfa",root="identity/conditionalAccess/";
        if (Ready("locations",area))
        {
            var there=Items(target,"locations");
            foreach (var item in Items(source,"locations").OfType<JsonObject>())
            {
                string id=Value(item["id"]),name=NameOf(item);
                var body=Without(item,"id","createdDateTime","modifiedDateTime","deletedDateTime")!;
                if (ById(there,Target("locations",id)) is {} now)
                    Change(area,"Named location "+name,Without(now,"id","createdDateTime","modifiedDateTime","deletedDateTime"),body,70,root+"namedLocations/"+Value(now["id"]),Drop(body)!);
                else
                {
                    changes.Add(new(area,"Named location "+name,null,Show(Slim(body)),"Create",root+"namedLocations","POST",Drop(body)!.ToJsonString()){Step=70,Key="locations:"+id});
                    ids["locations:"+id]=$"{{{{new:locations:{id}}}}}";
                }
            }
        }
        if (Ready("policies",area))
        {
            var there=Items(target,"policies");
            foreach (var item in Items(source,"policies").OfType<JsonObject>()) Policy(area,root+"policies",item,ById(there,Target("policies",Value(item["id"]))));
            foreach (var item in there.Where(t=>!ids.ContainsValue(Value(t!["id"])))) Extra(area,"Policy "+NameOf(item!),"Conditional Access policy");
        }
        if (Ready("security",area))
        {
            JsonNode? On(JsonObject doc)=>Items(doc,"security").FirstOrDefault()?["isEnabled"];
            Change(area,"Security defaults",On(target),On(source),0,"",new JsonObject(),"Use Set up MFA under Sign-in. It switches without a gap.");
        }
        if (Ready("methods",area))
            foreach (var item in Items(source,"methods").OfType<JsonObject>())
            {
                string id=Value(item["id"]);
                if (ById(Items(target,"methods"),id) is not {} now) continue;
                Change(area,"Sign-in method "+id,now["state"],item["state"],80,"policies/authenticationMethodsPolicy/authenticationMethodConfigurations/"+id,new JsonObject{["@odata.type"]=Value(item["@odata.type"]),["state"]=Value(item["state"])});
                var missing=new SortedSet<string>();
                if (Has(source,"applications") || source["index"]?["groups"]!=null || same)
                    Change(area,$"Sign-in method {id} / Settings",Without(now,"id","state"),Translate(Without(item,"id","state"),missing),0,"",new JsonObject(),"Change who can use it, and its options, in Entra.");
            }
        if (Ready("usernames",area) && Items(source,"usernames").FirstOrDefault() is JsonObject wanted && Items(target,"usernames").FirstOrDefault() is JsonObject current)
            Change(area,"Sign in with a username",current["isEnabled"],wanted["isEnabled"],80,"beta/identity/signInIdentifiers/Username",new JsonObject{["@odata.type"]=Value(current["type"]),["name"]="Username",["isEnabled"]=true},
                wanted["isEnabled"]?.ToString()=="true"?null:"People who sign in with a username would be locked out. Turn it off in Entra if you are sure.");
    }

    const string ReportOnly="enabledForReportingButNotEnforced";

    void Policy(string area,string path,JsonObject item,JsonObject? now)
    {
        string id=Value(item["id"]),name="Policy "+NameOf(item);
        var missing=new SortedSet<string>();
        JsonObject Rules(JsonObject from,bool translate)
        {
            var copy=Without(from,"id","createdDateTime","modifiedDateTime","deletedDateTime","templateId","state","displayName","partialEnablementStrategy")!.AsObject();
            // A strength is only referred to. Its own settings come along when it is read.
            if (copy["grantControls"]?["authenticationStrength"] is JsonObject strength) copy["grantControls"]!["authenticationStrength"]=new JsonObject{["id"]=Value(strength["id"])};
            if (copy["grantControls"] is JsonObject grant) foreach (var key in grant.Select(p=>p.Key).Where(k=>k.Contains('@') && k!="@odata.type").ToArray()) grant.Remove(key);
            if (copy["conditions"]?["users"] is JsonObject who && !same)
                foreach (var key in new[]{"includeUsers","excludeUsers"})
                    if (who[key] is JsonArray people)
                    {
                        if (translate && key=="includeUsers" && people.Any(p=>Guid.TryParse(Value(p),out _))) missing.Add("the people it names");
                        who[key]=new JsonArray(people.Where(p=>!Guid.TryParse(Value(p),out _)).Select(p=>p?.DeepClone()).ToArray());
                    }
            return translate?Translate(copy,missing)!.AsObject():copy;
        }
        var wanted=Rules(item,true);
        string strengthId=Value(wanted["grantControls"]?["authenticationStrength"]?["id"]);
        if (!same && strengthId!="" && !strengthId.StartsWith("00000000-0000-0000-0000-")) missing.Add("a custom authentication strength");
        if (now==null)
        {
            if (missing.Count>0) {ByHand(area,name,null,"Conditional Access policy",Lacks(missing));return;}
            var body=Drop(wanted)!.AsObject();
            body["displayName"]=NameOf(item);
            body["state"]=Value(item["state"])=="disabled"?"disabled":ReportOnly;
            if (answers!=null && answers.Emergency.Length>0)
            {
                var users=(body["conditions"] ??=new JsonObject())["users"] as JsonObject;
                if (users==null) body["conditions"]!["users"]=users=new JsonObject();
                var left=users["excludeUsers"] as JsonArray ?? new JsonArray();
                users["excludeUsers"]=new JsonArray(left.Select(Value).Union(answers.Emergency,StringComparer.OrdinalIgnoreCase).Select(u=>(JsonNode?)u).ToArray());
            }
            changes.Add(new(area,name,null,Value(item["state"])=="disabled"?"Off":"Report-only","Create",path,"POST",body.ToJsonString()){Step=75,Key="policies:"+id,Note=Value(item["state"])=="enabled"?"It was on. It starts in report-only, so nobody is locked out. Turn it on in Entra after checking.":null});
            return;
        }
        string state=Value(now["state"]);
        string? by=state=="enabled"?"This policy is on, and a mistake can lock people out. Change it in Entra.":missing.Count>0?Lacks(missing):null;
        int at=changes.Count;
        var current=Rules(now,false);
        foreach (var key in new[]{"conditions","grantControls","sessionControls"})
            Change(area,name+" / "+key,current[key],wanted[key],75,path+"/"+Value(now["id"]),new JsonObject{[key]=Drop(wanted[key])},by);
        string next=Value(item["state"]);
        if (state==next) {}
        else if (state=="disabled" && next!="disabled") changes.Add(new(area,name+" / state","disabled",ReportOnly,"Update",path+"/"+Value(now["id"]),"PATCH",new JsonObject{["state"]=ReportOnly}.ToJsonString()){Step=75,Note="Turn it on in Entra after checking."});
        else ByHand(area,name+" / state",state,next,next=="enabled"?"Turn it on in Entra after checking who it would affect.":"Turning this off weakens sign-in. Do it in Entra if you are sure.");
        changes.RemoveAll(c=>c.Action=="Same" && c.Setting.StartsWith(name+" / "));
        if (changes.Count==at) changes.Add(new(area,name,"Conditional Access policy","Conditional Access policy","Same"));
    }

    // ---- What differs in another tenant ----

    static readonly string[] MicrosoftHosts={".microsoftonline.com",".microsoft.com",".ciamlogin.com",".b2clogin.com",".windows.net",".azure.com",".onmicrosoft.com",".windowsazure.com",".office.com"};

    // Every address outside Microsoft that the chosen parts use, with where it is used.
    public static Dictionary<string,string[]> Addresses(string json,string[] areas)
    {
        var doc=Parse(json);
        var found=new Dictionary<string,HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        void Walk(JsonNode? node,string where)
        {
            if (node is JsonArray list) foreach (var item in list) Walk(item,where);
            else if (node is JsonObject obj) foreach (var (key,value) in obj) {if (key is not ("base64" or "coverage" or "index")) Walk(value,where);}
            else if (node is JsonValue v && v.TryGetValue<string>(out var text) && Place(text) is {} place)
            {
                if (!found.TryGetValue(place,out var uses)) found[place]=uses=new();
                uses.Add(where);
            }
        }
        bool Wants(string area)=>areas.Contains(area,StringComparer.OrdinalIgnoreCase);
        if (Wants("branding")) Walk(doc["branding"],"Company branding");
        if (Wants("apps")) foreach (var app in Items(doc,"applications")) {Walk(app!["app"],NameOf(app));Walk(app["service"],NameOf(app));}
        if (Wants("extensions")) foreach (var item in Items(doc,"extensions")) Walk(item,NameOf(item!));
        if (Wants("themes")) foreach (var item in Items(doc,"themes")) Walk(item!["languages"],"Theme "+NameOf(item));
        return found.OrderBy(p=>p.Key,StringComparer.OrdinalIgnoreCase).ToDictionary(p=>p.Key,p=>p.Value.OrderBy(v=>v,StringComparer.CurrentCultureIgnoreCase).ToArray(),StringComparer.OrdinalIgnoreCase);
    }

    static string? Place(string text)
    {
        var match=Regex.Match(text,@"\A(?:https?|api)://([A-Za-z0-9.-]+\.[A-Za-z]{2,}|localhost)(:\d+)?(?=[/?#]|\z)",RegexOptions.IgnoreCase);
        if (!match.Success) return null;
        string host=match.Groups[1].Value;
        return MicrosoftHosts.Any(h=>host.EndsWith(h,StringComparison.OrdinalIgnoreCase))?null:(host+match.Groups[2].Value).ToLowerInvariant();
    }

    // Uses the answers on a copy of the backup, so that a second import finds nothing left to do.
    static JsonObject Localize(JsonObject from,JsonObject to,Answers? answers)
    {
        string old=Value(from["tenantId"]),next=Value(to["tenantId"]);
        if (old.Equals(next,StringComparison.OrdinalIgnoreCase) && (answers==null || answers.Addresses.Count==0)) return from;
        var copy=from.DeepClone().AsObject();
        string domain=Value(from["domain"]),here=Value(to["domain"]);
        static string First(string d)=>d.Split('.')[0];
        bool swap=domain.EndsWith(".onmicrosoft.com",StringComparison.OrdinalIgnoreCase) && here.EndsWith(".onmicrosoft.com",StringComparison.OrdinalIgnoreCase);
        string Text(string text)
        {
            text=Regex.Replace(text,Regex.Escape(old),next,RegexOptions.IgnoreCase);
            if (swap)
            {
                text=Regex.Replace(text,@"(?<![A-Za-z0-9.-])"+Regex.Escape(domain)+@"(?![A-Za-z0-9-])",here,RegexOptions.IgnoreCase);
                text=Regex.Replace(text,@"(?<![A-Za-z0-9.-])"+Regex.Escape(First(domain))+@"\.ciamlogin\.com",First(here)+".ciamlogin.com",RegexOptions.IgnoreCase);
            }
            if (answers!=null && Place(text) is {} place && answers.Addresses.TryGetValue(place,out var other) && other!="")
            {
                int at=text.IndexOf("://",StringComparison.Ordinal)+3;
                text=text.Substring(0,at)+other+text.Substring(at+place.Length);
            }
            return text;
        }
        void Walk(JsonNode? node)
        {
            if (node is JsonArray list)
                for (int i=0;i<list.Count;i++) {if (list[i] is JsonValue v && v.TryGetValue<string>(out var s)) {if (Text(s)!=s) list[i]=Text(s);} else Walk(list[i]);}
            else if (node is JsonObject obj)
                foreach (var (key,value) in obj.ToArray())
                    if (key is "base64" or "public" or "sha256") continue;
                    else if (value is JsonValue v && v.TryGetValue<string>(out var s)) {if (Text(s)!=s) obj[key]=Text(s);}
                    else Walk(value);
        }
        foreach (var part in new[]{"setup","branding","flows"}) Walk(copy[part]);
        return copy;
    }

    // One app with only what it needs. The rest of the backup is left out.
    public static string Focus(string json,string client)
    {
        var doc=Parse(json);
        var setup=doc["setup"] as JsonObject ?? new();
        static bool Is(JsonNode? a,string b)=>Value(a).Equals(b,StringComparison.OrdinalIgnoreCase);
        void Keep(JsonNode? list,Func<JsonNode,bool> wanted)
        {
            if (list is not JsonArray items) return;
            foreach (var item in items.ToArray()) if (!wanted(item!)) items.Remove(item);
        }
        void OnlyApp(JsonNode? list,Func<JsonNode,string>? id=null)=>Keep(list,a=>(id==null?Value(a["appId"]):id(a)).Equals(client,StringComparison.OrdinalIgnoreCase));
        var apps=new HashSet<string>(StringComparer.OrdinalIgnoreCase){client};
        // APIs of your own that the app calls come along.
        foreach (var api in Items(doc,"applications").FirstOrDefault(a=>Is(a!["id"],client))?["app"]?["requiredResourceAccess"] as JsonArray ?? new()) apps.Add(Value(api!["resourceAppId"]));
        Keep(setup["applications"],a=>apps.Contains(Value(a["id"])));
        if (doc["flows"] is JsonArray flows)
        {
            Keep(flows,f=>(f["conditions"]?["applications"]?["includeApplications"] as JsonArray ?? new()).Any(a=>Is(a!["appId"],client)));
            foreach (var flow in flows) OnlyApp(flow!["conditions"]?["applications"]?["includeApplications"]);
        }
        Keep(setup["listeners"],l=>(l["conditions"]?["applications"]?["includeApplications"] as JsonArray ?? new()).Any(a=>Is(a!["appId"],client)));
        foreach (var listener in Items(doc,"listeners")) OnlyApp(listener!["conditions"]?["applications"]?["includeApplications"]);
        Keep(setup["themes"],t=>t["apps"]!.AsArray().Any(a=>Is(a,client)));
        foreach (var theme in Items(doc,"themes")) OnlyApp(theme!["apps"],a=>Value(a));
        foreach (var part in new[]{"locations","policies","security","methods","usernames"}) setup.Remove(part);
        doc.Remove("branding");
        doc.Remove("authentication");
        doc.Remove("apps");
        string used=(doc["flows"]?.ToJsonString() ?? "")+Items(doc,"applications").ToJsonString()+Items(doc,"listeners").ToJsonString();
        Keep(setup["groups"],g=>used.Contains(Value(g["id"]),StringComparison.OrdinalIgnoreCase));
        used+=Items(doc,"groups").ToJsonString();
        foreach (var part in new[]{"attributes","providers","extensions"}) Keep(setup[part],i=>used.Contains(Value(i["id"]),StringComparison.OrdinalIgnoreCase));
        doc["only"]=client;
        return doc.ToJsonString();
    }

    public static Unclear[] Ambiguous(string source,string destination,string[] areas,string? answers=null)=>Plan(source,destination,areas,answers).unclear.ToArray();
}
