// Shared allowlist and change planner for desktop and exported PowerShell.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using static Eeid.Archive.Snapshot;

namespace Eeid.Archive;

public sealed record Delta(string Area,string Setting,string? Before,string? After,string Action,
    string? Path=null,string? Method=null,string? Payload=null,string? MediaType=null);

public sealed class Restore
{
    readonly List<Delta> changes=new();
    readonly bool same;
    readonly string root;
    Restore(JsonObject from,JsonObject to)
    {
        var target=Guid.Parse(Value(to["tenantId"]));
        same=Guid.Parse(Value(from["tenantId"]))==target;
        root=$"organization/{target}/branding";
    }

    public static Delta[] Compare(string source,string destination,string[] areas)
    {
        var a=Parse(source);
        var b=Parse(destination);
        var plan=new Restore(a,b);
        foreach (var area in areas.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var key=area.ToLowerInvariant();
            if (a[key]==null) continue;
            Require(b[key]!=null,"The destination is missing "+key+".");
            switch (key)
            {
                case "branding": plan.Brand(a[key]!,b[key]!); break;
                case "flows": plan.UserFlows(a[key]!.AsArray(),b[key]!.AsArray()); break;
                case "authentication": plan.Policy(a[key]!.AsObject(),b[key]!.AsObject()); break;
                default: throw new System.IO.InvalidDataException("Unknown section.");
            }
        }
        return plan.changes.ToArray();
    }

    static JsonNode? Strip(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            var result=new JsonObject();
            foreach (var (k,v) in obj.OrderBy(p=>p.Key,StringComparer.Ordinal))
                if (!k.Contains("@odata.") && !k.EndsWith("RelativeUrl",StringComparison.Ordinal)) result[k]=Strip(v);
            return result;
        }
        if (node is JsonArray array) return new JsonArray(array.Select(Strip).ToArray());
        return node?.DeepClone();
    }
    static string? Show(JsonNode? n)=>n is JsonValue ? n.ToString() : n?.ToJsonString();
    void Diff(string area,string setting,JsonNode? old,JsonNode? next,string path,JsonObject? body)
    {
        if (old==null && next==null) return;
        bool equal=JsonNode.DeepEquals(old,next);
        string action=equal ? "Same" : next==null ? "Preserve" : body==null ? "Manual" : "Update";
        changes.Add(new(area,setting,Show(old),Show(next),action,action=="Update" ? path : null,
            action=="Update" ? "PATCH" : null,action=="Update" ? body!.ToJsonString() : null));
    }

    static readonly string[] TextKeys={"backgroundColor","headerBackgroundColor","signInPageText","usernameHintText",
        "customCannotAccessYourAccountText","customForgotMyPasswordText","customPrivacyAndCookiesText","customTermsOfUseText"};
    static readonly string[] UrlKeys={"customAccountResetCredentialsUrl","customPrivacyAndCookiesUrl","customTermsOfUseUrl"};
    bool BrandField(string key,JsonNode? value)
    {
        if (value is JsonValue scalar && scalar.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
        {
            if (TextKeys.Contains(key)) return true;
            return same && UrlKeys.Contains(key) && Uri.TryCreate(text,UriKind.Absolute,out var uri)
                && uri.Scheme=="https" && uri.UserInfo=="";
        }
        if (value is not JsonObject obj || obj.Count==0) return false;
        return key switch {
            "loginPageLayoutConfiguration"=>obj.All(p=>p.Key=="layoutTemplateType" ? Value(p.Value) is "default" or "verticalSplit" :
                p.Key is "isHeaderShown" or "isFooterShown" && IsBool(p.Value)),
            "loginPageTextVisibilitySettings"=>obj.All(p=>p.Key is "hideAccountResetCredentials" or "hideCannotAccessYourAccount"
                or "hideForgotMyPassword" or "hidePrivacyAndCookies" or "hideResetItNow" or "hideTermsOfUse" && IsBool(p.Value)),
            "contentCustomization"=>obj.All(p=>p.Key is "registrationCampaign" or "attributeCollection" &&
                p.Value is JsonArray entries && entries.Count>0 && entries.All(e=>e is JsonObject item && item.Count==2 &&
                    IsString(item["key"]) && IsString(item["value"]))),
            _=>false
        };
    }
    static bool IsString(JsonNode? v)=>v is JsonValue s && s.TryGetValue<string>(out _);
    static bool IsBool(JsonNode? v)=>v is JsonValue s && s.TryGetValue<bool>(out _);
    static IEnumerable<string> Fields(JsonObject a,JsonObject b)=>a.Select(p=>p.Key).Union(b.Select(p=>p.Key))
        .Where(k=>!k.Contains("@odata.") && k!="id").OrderBy(k=>k,StringComparer.Ordinal);

    void Brand(JsonNode from,JsonNode to)
    {
        var src=Locales(from);
        var dst=Locales(to);
        foreach (var locale in src.Keys.Union(dst.Keys,StringComparer.OrdinalIgnoreCase).OrderBy(k=>k,StringComparer.Ordinal))
        {
            var title=locale=="0" ? "Default" : locale;
            var path=locale=="0" ? root : root+"/localizations/"+locale;
            bool exists=dst.TryGetValue(locale,out var current);
            if (!src.TryGetValue(locale,out var desired))
            {
                changes.Add(new("Branding",title,"Configured",null,"Preserve"));
                continue;
            }
            bool create=!exists && locale!="0" && dst.ContainsKey("0");
            if (create) changes.Add(new("Branding",title,null,"New localization","Create locale",root+"/localizations",
                "POST",new JsonObject {["id"]=locale}.ToJsonString()));
            if (!exists && !create) changes.Add(new("Branding",title,null,"Set up default branding in Entra","Manual"));
            current ??=new JsonObject();
            foreach (var field in Fields(desired,current))
            {
                if (field=="cdnList" || field.EndsWith("RelativeUrl",StringComparison.Ordinal) || Streams.Contains(field)) continue;
                var value=BrandValue(desired[field]);
                var before=BrandValue(current[field]);
                Diff("Branding",title+" / "+field,before,value,path,
                    (exists || create) && BrandField(field,value) ? new JsonObject{[field]=value!.DeepClone()} : null);
            }
            foreach (string field in Streams)
            {
                JsonNode? Asset(JsonNode b)=>b["assets"]!.AsArray().FirstOrDefault(f=>Locale(f!["locale"])==locale && Value(f["field"])==field);
                var file=Asset(from);
                var old=Asset(to);
                if (file==null && old==null) continue;
                string? Info(JsonNode? f)=>f==null ? null : $"{f["contentType"]} · {f["size"]} bytes · {f["sha256"]}";
                var action=file==null ? "Preserve" : Info(old)==Info(file) ? "Same" :
                    (!same && field=="customCSS") || (!exists && !create) ? "Manual" : "Upload";
                changes.Add(action=="Upload"
                    ? new("Branding",title+" / "+field,Info(old),Info(file),action,root+"/localizations/"+locale+"/"+field,
                        "PUT",Value(file!["base64"]),Value(file["contentType"]))
                    : new("Branding",title+" / "+field,Info(old),Info(file),action));
            }
        }
    }

    static JsonNode? BrandValue(JsonNode? node)
    {
        var value=Strip(node);
        if (value is JsonObject obj)
            foreach (var (key,item) in obj.ToArray())
                if (item==null || item is JsonArray {Count:0}) obj.Remove(key);
        return value;
    }

    static string[] Providers(JsonNode flow)=>(flow["onAuthenticationMethodLoadStart"]?["identityProviders"] as JsonArray
        ?? new JsonArray()).Select(p=>Value(p?["id"])).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
    static bool BuiltIn(string[] ids)=>ids.Length==1 && ids[0] is "EmailOtpSignup-OAUTH" or "EmailPassword-OAUTH";
    static JsonObject FlowBody()=>new(){["@odata.type"]=FlowType};

    void UserFlows(JsonArray from,JsonArray to)
    {
        var targets=to.Select(n=>n!.AsObject()).ToList();
        var used=new HashSet<string>();
        string Name(JsonNode? n)=>Value(n!["displayName"]);
        bool Matches(JsonNode? a,JsonNode? b)=>string.Equals(Name(a),Name(b),StringComparison.OrdinalIgnoreCase);
        foreach (var flow in from.Select(n=>n!.AsObject()).OrderBy(n=>Value(n["id"]),StringComparer.Ordinal))
        {
            var name=Name(flow);
            var named=targets.Where(t=>Matches(t,flow)).ToArray();
            var target=same ? targets.SingleOrDefault(t=>Guid.Parse(Value(t["id"]))==Guid.Parse(Value(flow["id"]))) :
                named.Length==1 ? named[0] : null;
            if (from.Count(f=>Matches(f,flow))>1 || named.Any(t=>t!=target))
            {
                changes.Add(new("Flows",name,"Conflicting name or object ID","Verify target manually","Manual"));
                continue;
            }
            var ids=Providers(flow);
            var signUp=flow["onInteractiveAuthFlowStart"]?["isSignUpAllowed"];
            if (target==null)
            {
                bool basic=BuiltIn(ids) && IsBool(signUp);
                var body=FlowBody();
                body["displayName"]=name;
                if (IsString(flow["description"])) body["description"]=Value(flow["description"]);
                body["onAuthenticationMethodLoadStart"]=new JsonObject {
                    ["@odata.type"]="#microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp",
                    ["identityProviders"]=new JsonArray(new JsonObject {["id"]=ids.FirstOrDefault()})};
                body["onInteractiveAuthFlowStart"]=Interactive(signUp);
                var collection=Strip(flow["onAttributeCollection"]);
                var sourcePage=collection?["attributeCollectionPage"];
                var createAction="Create basic";
                if (basic && CompatiblePages(sourcePage,sourcePage) && collection?["attributes"] is JsonArray fields &&
                    fields.Count>0 && fields.All(PortableAttribute) && AttributeSet(fields).SetEquals(PageIds(sourcePage!)))
                {
                    var attributes=new JsonArray();
                    foreach (var attribute in fields)
                    {
                        var definition=new JsonObject();
                        foreach (string field in new[]{"id","displayName","description","userFlowAttributeType","dataType"})
                            if (IsString(attribute![field])) definition[field]=Value(attribute[field]);
                        attributes.Add(definition);
                    }
                    body["onAttributeCollection"]=new JsonObject{
                        ["@odata.type"]="#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",
                        ["attributes"]=attributes,["attributeCollectionPage"]=sourcePage!.DeepClone()};
                    createAction="Create flow";
                }
                changes.Add(new("Flows",name,null,basic ? body.ToJsonString() : "Configure identity providers manually",
                    basic ? createAction : "Manual",basic ? Flows : null,basic ? "POST" : null,basic ? body.ToJsonString() : null));
                foreach (var field in Fields(flow,new JsonObject()).Where(k=>!body.ContainsKey(k) && flow[k]!=null))
                    Diff("Flows",name+" / "+field,null,Strip(flow[field]),"",null);
                continue;
            }
            var id=Guid.Parse(Value(target["id"]));
            used.Add(id.ToString());
            var path=Flows+"/"+id;
            var previous=Providers(target);
            bool compatible=ids.Length>0 && ids.SequenceEqual(previous) && (same || BuiltIn(ids));
            foreach (var key in Fields(flow,target))
            {
                var old=Strip(target[key]);
                var next=Strip(flow[key]);
                var body=FlowBody();
                bool write=false;
                switch (key)
                {
                    case "displayName":
                    case "description":
                        write=IsString(next) && !string.IsNullOrWhiteSpace(Value(next));
                        body[key]=next?.DeepClone();
                        break;
                    case "onInteractiveAuthFlowStart":
                        write=compatible && IsBool(signUp) && next is JsonObject interactive && interactive.Count==1;
                        body[key]=Interactive(signUp);
                        break;
                    case "onAttributeCollection":
                        var page=next?["attributeCollectionPage"];
                        var before=old?["attributeCollectionPage"];
                        var desiredFields=next?["attributes"] as JsonArray ?? new JsonArray();
                        var currentFields=old?["attributes"] as JsonArray ?? new JsonArray();
                        var currentIds=AttributeSet(currentFields);
                        var desiredIds=AttributeSet(desiredFields);
                        if (compatible && desiredFields.Count==desiredIds.Count)
                        {
                            foreach (var attr in desiredFields.Where(PortableAttribute))
                            {
                                var attrId=Value(attr!["id"]);
                                if (currentIds.Contains(attrId)) continue;
                                var link=new JsonObject {["@odata.id"]="https://graph.microsoft.com/v1.0/identity/userFlowAttributes/"+attrId};
                                changes.Add(new("Flows",name+" / "+attrId,null,"Add attribute, then preview layout again","Add attribute",
                                    path+"/microsoft.graph.externalUsersSelfServiceSignUpEventsFlow/onAttributeCollection/microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp/attributes/$ref",
                                    "POST",link.ToJsonString()));
                            }
                        }
                        if (compatible && currentIds.SetEquals(desiredIds) && CompatiblePages(page,before))
                        {
                            write=true;
                            body[key]=new JsonObject {["@odata.type"]="#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",
                                ["attributeCollectionPage"]=page!.DeepClone()};
                            old=before;
                            next=page;
                            if (!JsonNode.DeepEquals(currentFields,desiredFields))
                                Diff("Flows",name+" / attribute definitions",currentFields,desiredFields,path,null);
                        }
                        break;
                }
                Diff("Flows",name+" / "+key,old,next,path,write ? body : null);
            }
        }
        foreach (var t in targets.Where(t=>!used.Contains(Guid.Parse(Value(t["id"])).ToString())))
            changes.Add(new("Flows",Name(t),Value(t["id"]),null,"Preserve"));
    }

    static JsonObject Interactive(JsonNode? value)=>new() {
        ["@odata.type"]="#microsoft.graph.onInteractiveAuthFlowStartExternalUsersSelfServiceSignUp",
        ["isSignUpAllowed"]=value?.DeepClone()};

    bool PortableAttribute(JsonNode? attribute)
    {
        var id=Value(attribute?["id"]);
        if (!System.Text.RegularExpressions.Regex.IsMatch(id,@"\A[a-zA-Z][a-zA-Z0-9_]{0,255}\z")) return false;
        if (id.StartsWith("extension_",StringComparison.OrdinalIgnoreCase)) return same;
        return Value(attribute?["userFlowAttributeType"])=="builtIn";
    }

    static HashSet<string> AttributeSet(JsonArray fields)=>fields.Select(f=>Value(f?["id"])).ToHashSet(StringComparer.Ordinal);
    static IEnumerable<string> PageIds(JsonNode page)=>page["views"]!.AsArray()
        .SelectMany(v=>v!["inputs"]!.AsArray()).Select(input=>Value(input!["attribute"]));

    bool CompatiblePages(JsonNode? page,JsonNode? before)
    {
        string[]? Attributes(JsonNode? p)
        {
            if (p is not JsonObject o || o.Count!=1 || p["views"] is not JsonArray views || views.Count==0) return null;
            var attrs=new List<string>();
            foreach (var v in views)
            {
                if (v is not JsonObject view || view.Any(x=>x.Key is not ("title" or "description" or "inputs")) ||
                    view["inputs"] is not JsonArray inputs || inputs.Count==0) return null;
                foreach (var input in inputs)
                {
                    if (input is not JsonObject item || item.Any(x=>x.Key is not ("attribute" or "label" or "inputType" or
                        "defaultValue" or "hidden" or "editable" or "writeToDirectory" or "required" or "validationRegEx" or "options"))) return null;
                    var attr=Value(item["attribute"]);
                    if (attr=="" || (!same && attr.StartsWith("extension_",StringComparison.OrdinalIgnoreCase))) return null;
                    if (item["options"] is JsonNode options && (options is not JsonArray choices ||
                        choices.Any(choice=>choice is not JsonObject pair || pair.Any(k=>k.Key is not ("label" or "value"))))) return null;
                    attrs.Add(attr);
                }
            }
            return attrs.OrderBy(a=>a,StringComparer.Ordinal).ToArray();
        }
        return Attributes(page) is {} a && Attributes(before) is {} b && a.SequenceEqual(b) && a.Distinct().Count()==a.Length;
    }

    void Policy(JsonObject from,JsonObject to)
    {
        foreach (var key in Fields(from,to))
        {
            var next=Strip(from[key]);
            bool writable=to[key]!=null && key is "state" or "allowExternalIdToUseEmailOtp" &&
                (Value(next) is "enabled" or "disabled" || key!="state" && Value(next)=="default");
            Diff("Authentication",key,Strip(to[key]),next,Email,writable ?
                new JsonObject {["@odata.type"]="#microsoft.graph.emailAuthenticationMethodConfiguration",[key]=next!.DeepClone()} : null);
        }
    }
}
