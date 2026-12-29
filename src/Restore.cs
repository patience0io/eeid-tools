// Shared allowlist and change planner for desktop and exported PowerShell.
#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using static Eeid.Archive.Snapshot;

namespace Eeid.Archive;

public sealed record Delta(string Area,string Setting,string? Before,string? After,string Action,
    string? Path=null,string? Method=null,string? Payload=null,string? MediaType=null)
{
    // Lower steps run first, so that what others refer to exists.
    public int Step {get;init;}=30;
    // Names the ID this change creates, for the changes that need it.
    public string? Key {get;init;}
    public string Take {get;init;}="id";
    // Takes something away that isn't in the backup. Off until someone chooses it.
    public bool Optional {get;init;}
    public string? Note {get;init;}
    // The client ID of an app that isn't here, so its link can't be made.
    public string? Missing {get;init;}
    // What to ask for, because a backup never holds it.
    public string? Secret {get;init;}
    public string? Language {get;init;}
    // Sent right after this one, and only when it worked.
    public Delta[] Follow {get;init;}=Array.Empty<Delta>();
}

public sealed partial class Restore
{
    readonly List<Delta> changes=new();
    readonly bool same;
    readonly string root;
    Restore(JsonObject from,JsonObject to,string[] areas,Answers? answers)
    {
        this.answers=answers;
        this.areas=areas.Select(a=>a.ToLowerInvariant()).ToHashSet();
        source=Localize(from,to,answers);
        this.target=to;
        only=from["only"]!=null;
        var target=Guid.Parse(Value(to["tenantId"]));
        same=Guid.Parse(Value(from["tenantId"]))==target;
        root=$"organization/{target}/branding";
    }

    public static Delta[] Compare(string source,string destination,string[] areas,string? answers=null)=>
        Plan(source,destination,areas,answers).changes.OrderBy(c=>c.Step).ToArray();

    static Restore Plan(string source,string destination,string[] areas,string? answers)
    {
        var plan=new Restore(Parse(source),Parse(destination),areas,string.IsNullOrEmpty(answers)?null:Answers.Parse(answers));
        JsonObject a=plan.source,b=plan.target;
        plan.Match();
        // What others point at comes first, so that they know its ID.
        foreach (var key in new[]{"attributes","providers","groups","apps","claims","extensions","flows","themes","mfa","branding","authentication"}.Where(plan.areas.Contains))
        {
            if (key is "branding" or "flows" or "authentication")
            {
                if (a[key]==null) continue;
                Require(b[key]!=null,"The destination is missing "+key+".");
            }
            switch (key)
            {
                case "attributes": plan.Attributes(); break;
                case "providers": plan.Providers(); break;
                case "groups": plan.Groups(); break;
                case "apps": plan.Applications(); break;
                case "claims": plan.Claims(); break;
                case "extensions": plan.Extensions(); break;
                case "themes": plan.Themes(); break;
                case "mfa": plan.Mfa(); break;
                case "branding": plan.Brand(a[key]!,b[key]!); break;
                case "flows": plan.UserFlows(a[key]!.AsArray(),b[key]!.AsArray()); break;
                case "authentication": plan.Policy(a[key]!.AsObject(),b[key]!.AsObject()); break;
            }
        }
        for (int i=0;i<plan.changes.Count;i++) plan.changes[i]=plan.changes[i] with{Before=plan.Readable(plan.changes[i].Before),After=plan.Readable(plan.changes[i].After)};
        return plan;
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
            // Addresses from another tenant were reviewed when there are answers.
            return (same || answers!=null) && UrlKeys.Contains(key) && Uri.TryCreate(text,UriKind.Absolute,out var uri)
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
            // Adding a language also makes the default branding when there is none.
            bool create=!exists && (locale!="0" || src.Count>1);
            if (create && locale!="0") changes.Add(new("Branding",title,null,"New localization","Create locale",root+"/localizations",
                "POST",new JsonObject {["id"]=locale}.ToJsonString()){Step=29});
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

    static string[] MethodsOf(JsonNode flow)=>(flow["onAuthenticationMethodLoadStart"]?["identityProviders"] as JsonArray
        ?? new JsonArray()).Select(p=>Value(p?["id"])).OrderBy(id=>id,StringComparer.Ordinal).ToArray();
    static JsonArray LinkedApps(JsonNode? flow)=>flow?["conditions"]?["applications"]?["includeApplications"] as JsonArray ?? new JsonArray();
    static JsonObject FlowBody()=>new(){["@odata.type"]=FlowType};
    const string FlowCast="/microsoft.graph.externalUsersSelfServiceSignUpEventsFlow",
        MethodList=FlowCast+"/onAuthenticationMethodLoadStart/microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp/identityProviders",
        QuestionList=FlowCast+"/onAttributeCollection/microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp/attributes";

    void UserFlows(JsonArray from,JsonArray to)
    {
        var targets=to.Select(n=>n!.AsObject()).ToList();
        var used=new HashSet<string>();
        string Name(JsonNode? n)=>Value(n!["displayName"]);
        bool Matches(JsonNode? a,JsonNode? b)=>string.Equals(Name(a),Name(b),StringComparison.OrdinalIgnoreCase);
        bool SameId(JsonNode a,JsonNode b)=>Guid.Parse(Value(a["id"]))==Guid.Parse(Value(b["id"]));
        foreach (var flow in from.Select(n=>n!.AsObject()).OrderBy(n=>Value(n["id"]),StringComparer.Ordinal))
        {
            var name=Name(flow);
            var alike=targets.Where(t=>Matches(t,flow)).ToArray();
            var target=same ? targets.SingleOrDefault(t=>SameId(t,flow)) : null;
            // A flow that was made again has another ID, also in the same tenant.
            if (target==null && alike.Length==1 && !(same && from.Any(f=>f!=flow && SameId(f!,alike[0])))) target=alike[0];
            if (from.Count(f=>Matches(f,flow))>1 || alike.Any(t=>t!=target))
            {
                ByHand("Flows",name,"More than one flow has this name","User flow","Give the flows different names in Entra, then compare again.");
                continue;
            }
            var ids=MethodsOf(flow);
            var signUp=flow["onInteractiveAuthFlowStart"]?["isSignUpAllowed"];
            string key=target==null?$"{{{{new:flows:{Value(flow["id"])}}}}}":Guid.Parse(Value(target["id"])).ToString();
            string path=Flows+"/"+key;
            string Method(string id)=>named.TryGetValue(id,out var what)?what.Name:id;
            string? Provider(string id)=>Setup.Local(id) || !named.ContainsKey(id) && same?id:Target("providers",id);
            var usable=ids.Where(id=>Provider(id)!=null).ToArray();
            var fields=flow["onAttributeCollection"]?["attributes"] as JsonArray ?? new JsonArray();
            if (target==null)
            {
                bool basic=usable.Length>0 && ids.Count(Setup.Local)<2 && IsBool(signUp);
                if (!basic) {ByHand("Flows",name,null,"User flow",ids.Length==0?"The backup doesn’t say how people sign in to this flow.":"Its sign-in methods aren’t here yet. Import the identity providers too.");continue;}
                var body=FlowBody();
                body["displayName"]=name;
                if (IsString(flow["description"])) body["description"]=Value(flow["description"]);
                body["onAuthenticationMethodLoadStart"]=new JsonObject {
                    ["@odata.type"]="#microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp",
                    ["identityProviders"]=new JsonArray(usable.Select(id=>(JsonNode?)new JsonObject {["id"]=Provider(id)}).ToArray())};
                body["onInteractiveAuthFlowStart"]=Interactive(signUp);
                var sourcePage=Strip(flow["onAttributeCollection"])?["attributeCollectionPage"];
                var createAction="Create basic";
                if (PageOf(sourcePage) is {} asked && fields.Count>0 && fields.All(f=>Question(f)!=null) && AttributeSet(fields).SetEquals(asked))
                {
                    var attributes=new JsonArray();
                    foreach (var attribute in fields)
                    {
                        var definition=new JsonObject();
                        foreach (string field in new[]{"id","displayName","description","userFlowAttributeType","dataType"})
                            if (IsString(attribute![field])) definition[field]=field=="id"?Question(attribute):Value(attribute[field]);
                        attributes.Add(definition);
                    }
                    body["onAttributeCollection"]=new JsonObject{
                        ["@odata.type"]="#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",
                        ["attributes"]=attributes,["attributeCollectionPage"]=Renamed(sourcePage!)};
                    createAction="Create flow";
                }
                changes.Add(new("Flows",name,null,body.ToJsonString(),createAction,Flows,"POST",body.ToJsonString()){Step=55,Key="flows:"+Value(flow["id"])});
                if (createAction=="Create basic" && flow["onAttributeCollection"]!=null)
                    ByHand("Flows",name+" / onAttributeCollection",null,Show(Strip(flow["onAttributeCollection"])),"Some questions use an attribute that isn’t here. Import the custom attributes too, or add the questions in Entra.");
                foreach (var id in ids.Except(usable)) ByHand("Flows",name+" / Method "+Method(id),null,"Sign-in method",Lacks(new[]{"the identity provider "+Method(id)}));
                foreach (var field in Fields(flow,new JsonObject()).Where(k=>k!="conditions" && !body.ContainsKey(k) && k!="onAttributeCollection" && Slim(flow[k])!=null && !(k=="priority" && Show(flow[k])=="500") &&
                    // A new flow makes members on its own.
                    !(k=="onUserCreateStart" && Show(Slim(flow[k]))=="{\"userTypeToCreate\":\"member\"}")))
                    Diff("Flows",name+" / "+field,null,Strip(flow[field]),"",null);
                Links(flow,null,name,path,targets);
                continue;
            }
            used.Add(key);
            var previous=MethodsOf(target);
            // People can only use one kind of account. Changing that is a conversion, not a setting.
            bool compatible=ids.Length>0 && ids.Where(Setup.Local).SequenceEqual(previous.Where(Setup.Local));
            if (!compatible) ByHand("Flows",name+" / onAuthenticationMethodLoadStart",string.Join(", ",previous.Select(Method)),string.Join(", ",ids.Select(Method)),"The flow uses another kind of account now. Use Convert users, because everyone would need a new sign-in.");
            else
            {
                foreach (var id in ids.Where(id=>!Setup.Local(id)))
                    if (Provider(id) is not {} here) ByHand("Flows",name+" / Method "+Method(id),null,"Sign-in method",Lacks(new[]{"the identity provider "+Method(id)}));
                    else if (!previous.Contains(here,StringComparer.OrdinalIgnoreCase))
                        changes.Add(new("Flows",name+" / Method "+Method(id),null,"Sign-in method","Add",path+MethodList+"/$ref","POST",
                            new JsonObject{["@odata.id"]="https://graph.microsoft.com/v1.0/identity/identityProviders/"+Uri.EscapeDataString(here)}.ToJsonString()){Step=56});
                if (!only) foreach (var id in previous.Where(p=>!Setup.Local(p) && !ids.Select(Provider).Contains(p,StringComparer.OrdinalIgnoreCase)))
                    changes.Add(new("Flows",name+" / Method "+(Known(this.target,"providers")?.FirstOrDefault(p=>p.Id==id).Name ?? id),"Sign-in method",null,"Remove",path+MethodList+"/"+Uri.EscapeDataString(id)+"/$ref","DELETE"){Step=56,Optional=true,Note="People who only sign in this way can’t use the flow any more."});
            }
            foreach (var field in Fields(flow,target))
            {
                if (field is "conditions" or "onAuthenticationMethodLoadStart") continue;
                var old=Strip(target[field]);
                var next=Strip(flow[field]);
                var body=FlowBody();
                bool write=false;
                switch (field)
                {
                    case "displayName":
                    case "description":
                        write=IsString(next) && !string.IsNullOrWhiteSpace(Value(next));
                        body[field]=next?.DeepClone();
                        break;
                    case "onInteractiveAuthFlowStart":
                        write=compatible && IsBool(signUp) && next is JsonObject interactive && interactive.Count==1;
                        body[field]=Interactive(signUp);
                        break;
                    case "onAttributeCollection":
                        if (compatible && next!=null && Questions(flow,target,name,path)) continue;
                        break;
                }
                Diff("Flows",name+" / "+field,old,next,path,write ? body : null);
            }
            Links(flow,target,name,path,targets);
        }
        foreach (var t in targets.Where(t=>!used.Contains(Guid.Parse(Value(t["id"])).ToString()))) Extra("Flows",Name(t),Value(t["id"]));
    }

    // An app can be in one flow only, so a link that would move it is left to a person.
    void Links(JsonObject flow,JsonObject? now,string name,string path,List<JsonObject> flows)
    {
        const string list="/conditions/applications/includeApplications";
        var have=LinkedApps(now).Select(a=>Value(a!["appId"])).ToList();
        foreach (var client in LinkedApps(flow).Select(a=>Value(a!["appId"])))
        {
            if (Stays(client)) continue;
            string label=name+" / App "+(named.TryGetValue(client,out var what)?what.Name:client);
            // Files from before 1.2 don't name the apps. In the same tenant the ID is enough.
            string? app=what.Kind==null?same?client:null:Target("applications",client);
            if (app==null) {NoApp("Flows",label,"Uses this flow",client);continue;}
            if (have.RemoveAll(h=>h.Equals(app,StringComparison.OrdinalIgnoreCase))>0) continue;
            var other=flows.FirstOrDefault(f=>f!=now && LinkedApps(f).Any(a=>Value(a!["appId"]).Equals(app,StringComparison.OrdinalIgnoreCase)));
            if (other!=null) {ByHand("Flows",label,"Uses "+Value(other["displayName"]),"Uses this flow","The app is in another flow now. Change it on the app’s page.");continue;}
            changes.Add(new("Flows",label,null,"Uses this flow","Add",path+list,"POST",new JsonObject{["@odata.type"]="#microsoft.graph.authenticationConditionApplication",["appId"]=app}.ToJsonString()){Step=57});
        }
        if (!only) foreach (var app in have)
            changes.Add(new("Flows",name+" / App "+AppName(app),"Uses this flow",null,"Remove",path+list+"/"+app,"DELETE"){Step=54,Optional=true,Note="Nobody can sign in to the app until it is in a flow again."});
    }

    // Adds missing questions first, then sets the page. Entra gives a new question default settings, and the page corrects them.
    bool Questions(JsonObject flow,JsonObject now,string name,string path)
    {
        JsonNode? page=Strip(flow["onAttributeCollection"])?["attributeCollectionPage"],before=Strip(now["onAttributeCollection"])?["attributeCollectionPage"];
        var wanted=flow["onAttributeCollection"]?["attributes"] as JsonArray ?? new JsonArray();
        var have=AttributeSet(now["onAttributeCollection"]?["attributes"] as JsonArray ?? new JsonArray());
        if (PageOf(page) is not {} asked || before!=null && PageOf(before)==null || wanted.Any(w=>Question(w)==null) || !AttributeSet(wanted).SetEquals(asked)) return false;
        var ready=Renamed(page!);
        var keep=wanted.Select(w=>Question(w)!).ToHashSet(StringComparer.Ordinal);
        foreach (var id in keep.Where(k=>!have.Contains(k)))
            changes.Add(new("Flows",name+" / Question "+Setup.AttributeName(id),null,"Asked at sign-up","Add attribute",path+QuestionList+"/$ref","POST",
                new JsonObject {["@odata.id"]="https://graph.microsoft.com/v1.0/identity/userFlowAttributes/"+id}.ToJsonString()){Step=56});
        var extra=have.Where(h=>!keep.Contains(h)).ToArray();
        string flowId=Value(now["id"]);
        if (!only) foreach (var id in extra)
            changes.Add(new("Flows",name+" / Question "+Setup.AttributeName(id),"Asked at sign-up",null,"Remove",path+QuestionList+"/"+id+"/$ref","DELETE"){Step=56,Optional=true,Key=$"gone:{flowId}:{id}"});
        // Questions that stay for now keep their place on the page.
        var sent=ready.DeepClone();
        var rest=before?.DeepClone();
        foreach (var view in rest?["views"] as JsonArray ?? new JsonArray())
            foreach (var input in view!["inputs"]!.AsArray().ToArray())
            {
                string id=Value(input!["attribute"]);
                if (!extra.Contains(id)) continue;
                view["inputs"]!.AsArray().Remove(input);
                input["attribute"]=$"{{{{unless:gone:{flowId}:{id}}}}}{id}";
                sent["views"]!.AsArray()[^1]!["inputs"]!.AsArray().Add(input);
            }
        foreach (var view in (rest?["views"] as JsonArray ?? new JsonArray()).ToArray()) if (view!["inputs"]!.AsArray().Count==0) view.Parent!.AsArray().Remove(view);
        var body=FlowBody();
        body["onAttributeCollection"]=new JsonObject {["@odata.type"]="#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",["attributeCollectionPage"]=sent};
        Diff("Flows",name+" / onAttributeCollection",rest,ready,path,body);
        changes[^1]=changes[^1] with{Step=58};
        return true;
    }

    JsonNode Renamed(JsonNode page)
    {
        var copy=page.DeepClone();
        foreach (var view in copy["views"]!.AsArray()) foreach (var input in view!["inputs"]!.AsArray()) input!["attribute"]=Here(Value(input["attribute"]));
        return copy;
    }
    string? Here(string id)=>!id.StartsWith("extension_",StringComparison.OrdinalIgnoreCase)?id:named.ContainsKey(id)?Target("attributes",id):same?id:null;
    // The ID a question has in this tenant. Null when it can't be asked here.
    string? Question(JsonNode? attribute)
    {
        var id=Value(attribute?["id"]);
        return Regex.IsMatch(id,@"\A[a-zA-Z][a-zA-Z0-9_]{0,255}\z") && (id.StartsWith("extension_",StringComparison.OrdinalIgnoreCase) || Value(attribute?["userFlowAttributeType"])=="builtIn")?Here(id):null;
    }

    static JsonObject Interactive(JsonNode? value)=>new() {
        ["@odata.type"]="#microsoft.graph.onInteractiveAuthFlowStartExternalUsersSelfServiceSignUp",
        ["isSignUpAllowed"]=value?.DeepClone()};

    static HashSet<string> AttributeSet(JsonArray fields)=>fields.Select(f=>Value(f?["id"])).ToHashSet(StringComparer.Ordinal);
    // The questions on a page. Null when it holds something this version doesn't know, so it is never sent back.
    static string[]? PageOf(JsonNode? page)
    {
        if (page is not JsonObject o || o.Count!=1 || page["views"] is not JsonArray views || views.Count==0) return null;
        var asked=new List<string>();
        foreach (var v in views)
        {
            if (v is not JsonObject view || view.Any(x=>x.Key is not ("title" or "description" or "inputs")) ||
                view["inputs"] is not JsonArray inputs || inputs.Count==0) return null;
            foreach (var input in inputs)
            {
                if (input is not JsonObject item || item.Any(x=>x.Key is not ("attribute" or "label" or "inputType" or
                    "defaultValue" or "hidden" or "editable" or "writeToDirectory" or "required" or "validationRegEx" or "options"))) return null;
                if (Value(item["attribute"])=="") return null;
                if (item["options"] is JsonNode options && (options is not JsonArray choices ||
                    choices.Any(choice=>choice is not JsonObject pair || pair.Any(k=>k.Key is not ("label" or "value"))))) return null;
                asked.Add(Value(item["attribute"]));
            }
        }
        return asked.Distinct().Count()==asked.Count?asked.ToArray():null;
    }

    void Policy(JsonObject from,JsonObject to)
    {
        foreach (var key in Fields(from,to))
        {
            var next=Strip(from[key]);
            if (key is "includeTargets" or "excludeTargets" && same && next is JsonArray)
            {
                Change("Authentication",key,Strip(to[key]),next,30,Email,new JsonObject {["@odata.type"]="#microsoft.graph.emailAuthenticationMethodConfiguration",[key]=next.DeepClone()});
                continue;
            }
            bool writable=to[key]!=null && key is "state" or "allowExternalIdToUseEmailOtp" &&
                (Value(next) is "enabled" or "disabled" || key!="state" && Value(next)=="default");
            Diff("Authentication",key,Strip(to[key]),next,Email,writable ?
                new JsonObject {["@odata.type"]="#microsoft.graph.emailAuthenticationMethodConfiguration",[key]=next!.DeepClone()} : null);
        }
    }
}
