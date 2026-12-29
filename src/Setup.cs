// What a backup holds beyond branding, user flows and email codes. Also embedded in the PowerShell exports. Keep compatible with .NET 8.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using static Eeid.Archive.Snapshot;

namespace Eeid.Archive;

// One kind of object: where it is read, and the permission for that.
public sealed record SetupPart(string Key,string Area,string Title,string Scope);

public static class Setup
{
    public static readonly SetupPart[] Parts={
        new("attributes","attributes","Custom attributes","IdentityUserFlow.Read.All"),
        new("groups","groups","Groups","GroupMember.Read.All"),
        new("providers","providers","Identity providers","IdentityProvider.Read.All"),
        new("applications","apps","Apps","Application.Read.All"),
        new("claims","claims","Claims and NameID","Policy.ReadWrite.ApplicationConfiguration"),
        new("extensions","extensions","Custom extensions","CustomAuthenticationExtension.Read.All"),
        new("listeners","extensions","Event listeners","EventListener.Read.All"),
        new("themes","themes","Themes","OrganizationalBranding.Read.All"),
        new("locations","mfa","Named locations","Policy.Read.All"),
        new("policies","mfa","Conditional Access policies","Policy.Read.All"),
        new("security","mfa","Security defaults","Policy.Read.All"),
        new("methods","mfa","Sign-in method switches","Policy.Read.AuthenticationMethod"),
        new("usernames","mfa","Usernames","SignInIdentifier.Read.All")};

    // Other parts point at these by ID, so their names are kept too. They are what a match in another tenant is based on.
    static readonly (string Kind,string Title,string Scope,string Path,string[] Areas)[] Names={
        ("applications","Names of apps","Application.Read.All","applications?$select=appId,displayName&$top=999",new[]{"apps","claims","flows","themes","extensions","mfa","attributes"}),
        ("groups","Names of groups","GroupMember.Read.All","groups?$select=id,displayName&$top=999",new[]{"apps","mfa"}),
        ("attributes","Names of custom attributes","IdentityUserFlow.Read.All","identity/userFlowAttributes",new[]{"flows"}),
        ("providers","Names of identity providers","IdentityProvider.Read.All","identity/identityProviders",new[]{"flows"})};

    public const string ThemeEvent="onPageRenderStartListener",MicrosoftTenant="f8cdef31-a31e-4b4a-93e4-5f571e91255a",CustomTemplate="8adf8e6e-67b2-4cf2-a259-e3dc5476c621";
    public static readonly string[] ThemeFiles=Streams.Concat(new[]{"backgroundImageDark","bannerLogoDark","designTokens","fluentConfig"}).ToArray();
    const string AppFields="id,appId,displayName,description,notes,signInAudience,identifierUris,web,spa,publicClient,isFallbackPublicClient,defaultRedirectUri,groupMembershipClaims,"+
        "optionalClaims,api,appRoles,requiredResourceAccess,info,tags,samlMetadataUrl,serviceManagementReference,applicationTemplateId,keyCredentials,passwordCredentials";
    const string ServiceFields="id,appId,displayName,accountEnabled,appRoleAssignmentRequired,servicePrincipalType,preferredSingleSignOnMode,loginUrl,logoutUrl,notificationEmailAddresses,"+
        "samlSingleSignOnSettings,tags,notes,description,appOwnerOrganizationId,applicationTemplateId,appRoles";
    // What an import compares and sets.
    public static readonly string[] AppSettings="displayName,description,notes,signInAudience,identifierUris,web,spa,publicClient,isFallbackPublicClient,defaultRedirectUri,groupMembershipClaims,optionalClaims,api,appRoles,requiredResourceAccess,info,tags,samlMetadataUrl,serviceManagementReference,nativeAuthenticationApisEnabled".Split(',');
    public static readonly string[] ServiceSettings="accountEnabled,appRoleAssignmentRequired,preferredSingleSignOnMode,loginUrl,notificationEmailAddresses,samlSingleSignOnSettings,tags,notes,description".Split(',');

    public static bool Store(string name)=>name.StartsWith("b2c-extensions-app",StringComparison.OrdinalIgnoreCase);
    public static bool OwnTool(string name)=>name.StartsWith("EEID Tools",StringComparison.OrdinalIgnoreCase);
    // Every app that is only there to try a sign-in. Names from version 1.0.0 still count.
    public static bool TestApp(string name)=>new[]{"User Sign-In (","SSO Test App (","User Flow Validation - ","Sign-in Preview - "}.Any(n=>name.StartsWith("EEID Tools - "+n,StringComparison.Ordinal));
    // Entra shows the steps of a user flow as listeners too. They come and go with the flow, and can't be made on their own.
    static bool PartOfFlow(JsonNode? listener)=>Value(listener?["authenticationEventsFlowId"])!="";
    // The part of a custom attribute's ID that is the same in every tenant.
    public static string AttributeName(string id)=>Regex.Replace(id,@"\Aextension_[0-9a-fA-F]{32}_","");

    static string Why(string code,string scope)=>code is "401" or "403"?$"Check {scope} and your Entra role.":
        code is "400" or "404" or "501"?"This tenant doesn’t offer it.":"Entra didn’t answer as expected. Try again.";

    // Leaves out what belongs to one answer or can't be set. The type stays, because Graph needs it back.
    static JsonNode? Plain(JsonNode? node)
    {
        if (node is JsonArray list) return new JsonArray(list.Select(Plain).ToArray());
        if (node is not JsonObject obj) return node?.DeepClone();
        var result=new JsonObject();
        foreach (var (key,value) in obj)
            if (key=="@odata.type" || !key.Contains("@odata.")) result[key]=Plain(value);
        return result;
    }

    // What follows ? or # in an address can hold a key. It is cut off, and the setting is named so that it is never written back like this.
    static JsonNode? Shorten(JsonNode? node,Action cut)
    {
        if (node is JsonArray list) return new JsonArray(list.Select(n=>Shorten(n,cut)).ToArray());
        if (node is JsonObject obj)
        {
            var result=new JsonObject();
            foreach (var (key,value) in obj) result[key]=Shorten(value,cut);
            return result;
        }
        if (node is JsonValue v && v.TryGetValue<string>(out var text) && Regex.IsMatch(text,@"\Ahttps?://",RegexOptions.IgnoreCase) && text.IndexOfAny(new[]{'?','#'}) is >0 and var at)
        {
            cut();
            return JsonValue.Create(text.Substring(0,at));
        }
        return node?.DeepClone();
    }

    static JsonObject Shorten(JsonObject item)
    {
        var result=new JsonObject();
        var cut=new List<string>();
        foreach (var (key,value) in item) result[key]=Shorten(value,()=>{if (!cut.Contains(key)) cut.Add(key);});
        if (cut.Count>0) result["shortened"]=new JsonArray(cut.Select(c=>(JsonNode?)c).ToArray());
        return result;
    }

    public static async Task Capture(JsonObject doc,string[] areas,Func<string,string,Task<string>> read,string client="")
    {
        bool Wants(string area)=>areas.Contains(area,StringComparer.OrdinalIgnoreCase);
        var setup=new JsonObject();
        var index=new JsonObject();
        var coverage=new JsonArray();
        string tenant=Value(doc["tenantId"]);
        if (client!="") doc["toolClient"]=client;

        async Task<(JsonNode? Node,string Issue)> One(string scope,string path)
        {
            string text=await read("try "+scope,path);
            return text.StartsWith('!')?(null,Why(text.Substring(1),scope)):(JsonNode.Parse(text),"");
        }
        async Task<(List<JsonObject> Items,string Issue)> List(string scope,string path)
        {
            const string root="https://graph.microsoft.com/";
            string prefix=root+(path.StartsWith("beta/")?"":"v1.0/"),endpoint=path.Split('?')[0];
            var seen=new HashSet<string>();
            var items=new List<JsonObject>();
            while (seen.Add(path))
            {
                var (page,issue)=await One(scope,path);
                if (page==null) return (new(),issue);
                foreach (var item in page["value"]!.AsArray()) items.Add(item!.DeepClone().AsObject());
                if (page["@odata.nextLink"]==null) return (items,"");
                string next=Value(page["@odata.nextLink"]);
                Require(next.StartsWith(prefix+endpoint+"?",StringComparison.Ordinal),"Unexpected configuration page.");
                path=next.Substring(prefix.Length);
            }
            throw new System.IO.InvalidDataException("Repeated configuration page.");
        }
        void Cover(string key,string title,string issue)=>coverage.Add(new JsonObject{["part"]=key,["title"]=title,["state"]=issue==""?"Saved":"Couldn’t be read",["reason"]=issue});
        string Scope(string key)=>Parts.Single(p=>p.Key==key).Scope;
        void Keep(string key,IEnumerable<JsonObject> items,string issue)
        {
            Cover(key,Parts.Single(p=>p.Key==key).Title,issue);
            if (issue=="") setup[key]=new JsonArray(items.OrderBy(i=>Value(i["id"]),StringComparer.Ordinal).Select(i=>(JsonNode?)i).ToArray());
        }
        // A few at a time keeps a large tenant quick. In a script every read finishes before the next one starts.
        static async Task Each<T>(IEnumerable<T> all,Func<T,Task> run)
        {
            foreach (var part in all.Select((item,i)=>(item,i)).GroupBy(p=>p.i/6)) await Task.WhenAll(part.Select(p=>run(p.item)));
        }

        var org=(await One("Organization.Read.All","organization?$select=id,verifiedDomains")).Node?["value"]?[0]?["verifiedDomains"] as JsonArray;
        doc["domain"]=Value((org?.FirstOrDefault(d=>d?["isInitial"]?.ToString()=="true") ?? org?.FirstOrDefault(d=>d?["isDefault"]?.ToString()=="true"))?["name"]);

        foreach (var (kind,title,scope,path,uses) in Names)
        {
            if (!uses.Any(Wants)) continue;
            var (items,issue)=await List(scope,path);
            if (issue!="") {Cover("names:"+kind,title,issue);continue;}
            if (kind=="attributes") items.RemoveAll(i=>Value(i["userFlowAttributeType"])!="custom");
            index[kind]=new JsonArray(items.Select(i=>(JsonNode?)new JsonObject{["id"]=Value(i[kind=="applications"?"appId":"id"]),["name"]=Value(i["displayName"])}).ToArray());
        }

        if (Wants("attributes"))
        {
            var (items,issue)=await List(Scope("attributes"),"identity/userFlowAttributes");
            Keep("attributes",items.Where(i=>Value(i["userFlowAttributeType"])=="custom").Select(i=>Plain(i)!.AsObject()),issue);
        }
        if (Wants("groups"))
        {
            var (items,issue)=await List(Scope("groups"),"groups?$select=id,displayName,description,mailNickname,groupTypes,mailEnabled,securityEnabled,isAssignableToRole,visibility,onPremisesSyncEnabled&$top=999");
            Keep("groups",items.Select(i=>Plain(i)!.AsObject()),issue);
        }
        if (Wants("providers"))
        {
            var (items,issue)=await List(Scope("providers"),"identity/identityProviders");
            Keep("providers",items.Where(i=>!Local(Value(i["id"]))).Select(i=>{
                var item=Plain(i)!.AsObject();
                item.Remove("clientSecret");
                item.Remove("certificateData");
                return item;
            }),issue);
        }
        if (Wants("apps") || Wants("claims")) await Apps();
        if (Wants("extensions"))
        {
            var (items,issue)=await List(Scope("extensions"),"identity/customAuthenticationExtensions");
            Keep("extensions",items.Select(i=>Shorten(Plain(i)!.AsObject())),issue);
            (items,issue)=await List(Scope("listeners"),"identity/authenticationEventListeners");
            Keep("listeners",items.Where(i=>!Value(i["@odata.type"]).EndsWith(ThemeEvent) && !PartOfFlow(i)).Select(i=>Plain(i)!.AsObject()),issue);
        }
        if (Wants("themes")) await Themes();
        if (Wants("mfa"))
        {
            var (items,issue)=await List(Scope("locations"),"identity/conditionalAccess/namedLocations");
            Keep("locations",items.Select(i=>Plain(i)!.AsObject()),issue);
            (items,issue)=await List(Scope("policies"),"identity/conditionalAccess/policies");
            Keep("policies",items.Select(i=>Plain(i)!.AsObject()),issue);
            async Task Single(string key,string path,Func<JsonNode,IEnumerable<JsonObject>> pick)
            {
                var (node,problem)=await One(Scope(key),path);
                Keep(key,node==null?Array.Empty<JsonObject>():pick(node),problem);
            }
            await Single("security","policies/identitySecurityDefaultsEnforcementPolicy",n=>new[]{new JsonObject{["id"]="defaults",["isEnabled"]=n["isEnabled"]?.DeepClone()}});
            await Single("methods","policies/authenticationMethodsPolicy",n=>(n["authenticationMethodConfigurations"] as JsonArray ?? new()).Where(m=>!Value(m!["id"]).Equals("Email",StringComparison.OrdinalIgnoreCase)).Select(m=>Plain(m)!.AsObject()));
            await Single("usernames","beta/identity/signInIdentifiers/Username",n=>new[]{new JsonObject{["id"]="Username",["type"]=Value(n["@odata.type"]),["isEnabled"]=n["isEnabled"]?.DeepClone()}});
        }
        if (setup.Count>0) doc["setup"]=setup;
        if (index.Count>0) doc["index"]=index;
        if (coverage.Count>0) doc["coverage"]=coverage;

        async Task Apps()
        {
            string scope=Scope("applications");
            var (apps,issue)=await List(scope,"applications?$select="+AppFields+",nativeAuthenticationApisEnabled&$top=999");
            if (issue=="This tenant doesn’t offer it.") (apps,issue)=await List(scope,"applications?$select="+AppFields+"&$top=999");
            var (services,problem)=await List(scope,"servicePrincipals?$select="+ServiceFields+"&$top=999");
            if (issue=="") issue=problem;
            if (issue!="") {Keep("applications",Array.Empty<JsonObject>(),issue);if (Wants("claims")) Cover("claims","Claims and NameID",issue);return;}
            var byClient=services.GroupBy(s=>Value(s["appId"]),StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
            var rows=new List<JsonObject>();
            foreach (var app in apps)
            {
                string id=Value(app["appId"]),name=Value(app["displayName"]);
                if (Store(name) || OwnTool(name) && !TestApp(name) || id.Equals(client,StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add(Describe(id,name,app,byClient.TryGetValue(id,out var own)?own:null));
                byClient.Remove(id);
            }
            // Apps that another organization registered have only their local settings here.
            foreach (var service in byClient.Values)
                if (Value(service["servicePrincipalType"])=="Application" && Guid.TryParse(Value(service["appOwnerOrganizationId"]),out var home) && home!=Guid.Parse(MicrosoftTenant) && home!=Guid.Parse(tenant) &&
                    home!=Guid.Parse("72f988bf-86f1-41af-91ab-2d7cd011db47"))
                    rows.Add(Describe(Value(service["appId"]),Value(service["displayName"]),null,service));
            var issues=new Dictionary<string,string>();
            void Note(string part,string text){lock(issues) issues[part]=text;}
            await Each(rows,async row=>{
                if (row["service"] is JsonObject service)
                {
                    string root="servicePrincipals/"+Value(service["id"]);
                    if (Wants("apps"))
                    {
                        var (assigned,trouble)=await List(scope,root+"/appRoleAssignedTo?$select=id,principalId,principalDisplayName,principalType,appRoleId&$top=999");
                        if (trouble!="") {row["groupsUnread"]=true;Note("assignments",trouble);}
                        // People are only counted. Their names stay out of this file.
                        row["people"]=assigned.Count(g=>Value(g["principalType"])=="User");
                        row["groups"]=new JsonArray(assigned.Where(g=>Value(g["principalType"])=="Group").OrderBy(g=>Value(g["principalId"]),StringComparer.Ordinal).ThenBy(g=>Value(g["appRoleId"]),StringComparer.Ordinal).Select(g=>
                            (JsonNode?)new JsonObject{["id"]=Value(g["id"]),["group"]=Value(g["principalId"]),["name"]=Value(g["principalDisplayName"]),["role"]=Value(g["appRoleId"])}).ToArray());
                    }
                    if (Wants("claims"))
                    {
                        string text=await read("try "+Scope("claims"),"beta/"+root+"/claimsPolicy");
                        // No policy of its own is an answer too.
                        if (text=="!404") row["claims"]=null;
                        else if (text.StartsWith('!')) {Note("claims",Why(text.Substring(1),Scope("claims")));}
                        else
                        {
                            var node=JsonNode.Parse(text);
                            var policy=Plain(node?["value"] is JsonArray list?list.FirstOrDefault():node?["value"] ?? node) as JsonObject;
                            policy?.Remove("id");
                            row["claims"]=policy;
                        }
                    }
                }
                if (row["app"] is JsonObject && row["credentials"]!.AsArray().Any(c=>Value(c!["kind"])=="Certificate"))
                {
                    var (node,_)=await One(scope,$"applications/{Value(row["object"])}?$select=keyCredentials");
                    // Only the public half of a certificate that the app proves itself with. Private keys are never returned by Graph.
                    row["certificates"]=new JsonArray((node?["keyCredentials"] as JsonArray ?? new()).Where(k=>Value(k!["type"])=="AsymmetricX509Cert" && Value(k["usage"])=="Verify" && Value(k["key"])!="")
                        .Select(k=>(JsonNode?)new JsonObject{["name"]=Value(k!["displayName"]),["public"]=Value(k["key"]),["ends"]=Value(k["endDateTime"])}).ToArray());
                }
            });
            if (Wants("apps"))
            {
                Keep("applications",rows,"");
                if (issues.TryGetValue("assignments",out var why)) Cover("assignments","Assigned groups of some apps",why);
            }
            else setup["applications"]=new JsonArray(rows.OrderBy(r=>Value(r["id"]),StringComparer.Ordinal).Select(r=>(JsonNode?)r).ToArray());
            if (Wants("claims")) Cover("claims","Claims and NameID",issues.TryGetValue("claims",out var reason)?reason:"");
        }

        static JsonObject Describe(string id,string name,JsonObject? app,JsonObject? service)
        {
            var row=new JsonObject{["id"]=id,["name"]=name};
            var cut=new List<string>();
            JsonObject Pick(JsonObject from,IEnumerable<string> fields,string prefix)
            {
                var kept=new JsonObject();
                foreach (var field in fields) if (from[field]!=null) kept[field]=Plain(from[field]);
                kept=Shorten(kept);
                if (kept["shortened"] is JsonArray some) cut.AddRange(some.Select(s=>prefix+s));
                kept.Remove("shortened");
                return kept;
            }
            if (app!=null)
            {
                row["object"]=Value(app["id"]);
                row["template"]=Value(app["applicationTemplateId"]);
                var settings=Pick(app,AppSettings,"app.");
                if (settings["info"] is JsonObject info) info.Remove("logoUrl");
                row["app"]=settings;
                IEnumerable<JsonNode?> Keys(string field,string kind)=>(app[field] as JsonArray ?? new()).Select(k=>(JsonNode?)new JsonObject{["name"]=Value(k!["displayName"]),["kind"]=kind,["ends"]=Value(k["endDateTime"])});
                row["credentials"]=new JsonArray(Keys("passwordCredentials","Secret").Concat(Keys("keyCredentials","Certificate")).ToArray());
            }
            if (service!=null)
            {
                var settings=Pick(service,ServiceSettings,"service.");
                settings["id"]=Value(service["id"]);
                if (app==null && service["appRoles"] is JsonArray roles) row["roles"]=Plain(roles);
                row["service"]=settings;
            }
            if (cut.Count>0) row["shortened"]=new JsonArray(cut.Select(c=>(JsonNode?)c).ToArray());
            return row;
        }

        async Task Themes()
        {
            string root=$"beta/organization/{tenant}/branding/themes",scope=Scope("themes");
            var (themes,issue)=await List(scope,root);
            // A tenant without themes can answer 404 instead of an empty list.
            if (issue=="This tenant doesn’t offer it.") issue="";
            var (uses,problem)=issue==""?await List("EventListener.Read.All","beta/identity/authenticationEventListeners?$filter="+Uri.EscapeDataString($"isOf('microsoft.graph.{ThemeEvent}')")):(new(),"");
            var rows=new List<JsonObject>();
            foreach (var theme in themes)
            {
                string id=Value(theme["id"]),place=$"{root}/{id}/localizations";
                var row=new JsonObject{["id"]=id,["name"]=Value(theme["name"]),["isDefaultTheme"]=theme["isDefaultTheme"]?.ToString()=="true"};
                var (locales,trouble)=await List(scope,place);
                if (trouble!="" && trouble!="This tenant doesn’t offer it.") {issue=trouble;break;}
                var languages=new JsonArray();
                var files=new JsonArray();
                foreach (var entry in locales)
                {
                    string locale=Locale(entry["locale"] ?? entry["id"]);
                    var settings=new JsonObject();
                    foreach (var (key,value) in Plain(entry)!.AsObject())
                        if (value!=null && key is not ("id" or "locale" or "cdnList" or "@odata.type") && !key.EndsWith("RelativeUrl",StringComparison.Ordinal) && !ThemeFiles.Contains(key)) settings[key]=value.DeepClone();
                    var short_=Shorten(settings);
                    languages.Add(new JsonObject{["locale"]=locale,["settings"]=short_});
                    foreach (var field in ThemeFiles)
                    {
                        string encoded=await read("part",$"{place}/{locale}/{field}");
                        if (encoded=="") continue;
                        var bytes=Convert.FromBase64String(encoded);
                        files.Add(new JsonObject{["locale"]=locale,["field"]=field,["contentType"]=ThemeType(field,bytes),["size"]=bytes.Length,["sha256"]=Hash(bytes),["base64"]=Convert.ToBase64String(bytes)});
                    }
                }
                row["languages"]=languages;
                row["files"]=files;
                var use=uses.FirstOrDefault(u=>Value(u["handler"]?["brandingTheme"]?["id"]).Equals(id,StringComparison.OrdinalIgnoreCase));
                row["listener"]=Value(use?["id"]);
                row["apps"]=new JsonArray((use?["conditions"]?["applications"]?["includeApplications"] as JsonArray ?? new()).Select(a=>Value(a!["appId"])).OrderBy(a=>a,StringComparer.Ordinal).Select(a=>(JsonNode?)a).ToArray());
                rows.Add(row);
            }
            Keep("themes",rows,issue);
            if (issue=="" && problem!="") Cover("themeapps","Which apps use a theme",problem);
        }
    }

    // Whether a file has something for an area. The scripts ask this before they compare.
    public static bool Holds(string json,string area)
    {
        var doc=JsonNode.Parse(json)!;
        if (area is "branding" or "flows" or "authentication") return doc[area]!=null;
        if (area=="claims") return (doc["setup"]?["applications"] as JsonArray ?? new()).Any(a=>a!.AsObject().ContainsKey("claims"));
        return Parts.Any(p=>p.Area==area && doc["setup"]?[p.Key]!=null);
    }

    public static bool Local(string provider)=>provider is "EmailPassword-OAUTH" or "EmailOtpSignup-OAUTH";

    static string ThemeType(string field,byte[] bytes)
    {
        if (field is "designTokens" or "fluentConfig") return "application/json";
        try {return Mime(field is "backgroundImageDark" or "bannerLogoDark"?"bannerLogo":field,bytes);}
        catch (Exception) {return "application/octet-stream";}
    }

    internal static void Validate(JsonObject doc)
    {
        if (doc["setup"] is not JsonNode setup) return;
        foreach (var (key,items) in setup.AsObject())
        {
            Require(Parts.Any(p=>p.Key==key),"This backup has a part that this version doesn’t know. Update the app.");
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in items!.AsArray()) Require(Regex.IsMatch(Value(item!["id"]),@"\A[A-Za-z0-9_.~-]{1,200}\z") && seen.Add(Value(item["id"])),"Invalid or repeated ID in "+key+".");
        }
        foreach (var theme in setup["themes"] as JsonArray ?? new())
            foreach (var file in theme!["files"]!.AsArray())
            {
                Locale(file!["locale"]);
                var bytes=Convert.FromBase64String(Value(file["base64"]));
                Require(ThemeFiles.Contains(Value(file["field"])) && Hash(bytes)==Value(file["sha256"]) && ThemeType(Value(file["field"]),bytes)==Value(file["contentType"]),"A theme file failed the integrity check.");
            }
        foreach (var app in setup["applications"] as JsonArray ?? new()) Require(Guid.TryParse(Value(app!["id"]),out _) && Value(app["name"]).Trim()!="","Invalid app ID or name.");
    }
}
