// Also embedded verbatim in standalone PowerShell exports. Keep compatible with .NET 8.
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Eeid.Archive;

public static class Snapshot
{
    public const string Flows="identity/authenticationEventsFlows";
    public const string Email="policies/authenticationMethodsPolicy/authenticationMethodConfigurations/email";
    public const string FlowType="#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow";
    public static readonly string[] Streams={"backgroundImage","bannerLogo","squareLogo","squareLogoDark","headerLogo","favicon","customCSS"};
    static readonly string[] Secrets={"clientSecret","secret","secretText","password","token","accessToken","refreshToken","privateKey","keyCredentials","passwordCredentials","authorization","apiKey","clientAssertion","privateKeyData","clientCertificatePrivateKey"};
    public static string Hash(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    public static string Value(JsonNode? node)
    {
        Require(node is null or JsonValue,"A value has an unexpected type.");
        return node is JsonValue value?value.TryGetValue<string>(out var text)?text:value.ToString():"";
    }
    public static void Require(bool condition,string error)
    {
        if (!condition) throw new InvalidDataException(error);
    }

    static void Clean(JsonNode? node)
    {
        if (node is JsonArray list) foreach (var item in list) Clean(item);
        if (node is not JsonObject obj) return;
        foreach (var (key,value) in obj.ToArray())
        {
            if (Secrets.Contains(key,StringComparer.OrdinalIgnoreCase) || key.EndsWith("@odata.mediaReadLink",StringComparison.OrdinalIgnoreCase)
                || key.EndsWith("@odata.mediaEditLink",StringComparison.OrdinalIgnoreCase)) obj.Remove(key);
            else Clean(value);
        }
    }

    public static string Locale(JsonNode? id)
    {
        var locale=Value(id);
        if (locale=="default") return "0";
        Require(Regex.IsMatch(locale,@"\A(0|[a-zA-Z]{2,8}(-[a-zA-Z0-9]{1,8}){0,5})\z"),"Invalid branding locale.");
        return locale;
    }

    public static string Mime(string field,byte[] bytes)
    {
        Require(Streams.Contains(field) && bytes.Length>0 && bytes.Length<=8*1024*1024,"Invalid branding stream or size.");
        if (field=="customCSS")
        {
            Require(bytes.Length<=25*1024 && !bytes.Contains((byte)0),"Invalid custom CSS.");
            _=new UTF8Encoding(false,true).GetString(bytes);
            return "text/css";
        }
        if (bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})) return "image/png";
        if (bytes.AsSpan().StartsWith(new byte[]{255,216,255})) return "image/jpeg";
        if (field=="favicon" && bytes.AsSpan().StartsWith(new byte[]{0,0,1,0})) return "image/x-icon";
        throw new InvalidDataException("Unexpected image format for "+field+".");
    }

    public static async Task<string> Capture(Guid tenant,string name,string[] areas,Func<string,string,Task<string>> read,JsonArray? appList=null,string client="")
    {
        var doc=new JsonObject {["version"]=3,["tenantId"]=tenant.ToString(),["tenantName"]=name,
            ["capturedUtc"]=DateTimeOffset.UtcNow.ToString("O"),["graphVersion"]="v1.0"};
        async Task<JsonObject> Get(string path)
        {
            var node=JsonNode.Parse(await read("get",path))!.AsObject();
            return node["value"] as JsonObject ?? node;
        }
        async Task<JsonArray> List(string path)
        {
            const string prefix="https://graph.microsoft.com/v1.0/";
            string endpoint=path;
            var seen=new HashSet<string>();
            var items=new JsonArray();
            while (seen.Add(path))
            {
                var page=JsonNode.Parse(await read("get",path))!;
                foreach (var item in page["value"]!.AsArray()) items.Add(item!.DeepClone());
                if (page["@odata.nextLink"]==null) return items;
                string next=Value(page["@odata.nextLink"]);
                Require(next.StartsWith(prefix+endpoint+"?",StringComparison.Ordinal) ||
                    next.StartsWith(prefix+endpoint+"/?",StringComparison.Ordinal),"Unexpected configuration page.");
                path=next.Substring(prefix.Length);
            }
            throw new InvalidDataException("Repeated configuration page.");
        }
        if (areas.Contains("branding",StringComparer.OrdinalIgnoreCase))
        {
            string root=$"organization/{tenant}/branding";
            var def=JsonNode.Parse(await read("default",root))?.AsObject();
            var locales=new JsonArray();
            var assets=new JsonArray();
            doc["branding"]=new JsonObject {["default"]=def,["localizations"]=locales,["assets"]=assets};
            if (def!=null)
            {
                async Task CaptureFiles(string locale,JsonObject item)
                {
                    foreach (string field in Streams)
                    {
                        bool advertised=!string.IsNullOrWhiteSpace(Value(item[field+"RelativeUrl"])) ||
                            item[field+"@odata.mediaReadLink"]!=null;
                        if (!advertised && item.ContainsKey(field+"RelativeUrl")) continue;
                        string path=$"{root}/localizations/{locale}/{field}";
                        string encoded=await read(advertised ? "asset" : "probe",path);
                        if (encoded=="" && !advertised) continue;
                        var bytes=Convert.FromBase64String(encoded);
                        assets.Add(new JsonObject {["locale"]=locale,["field"]=field,["contentType"]=Mime(field,bytes),
                            ["size"]=bytes.Length,["sha256"]=Hash(bytes),["base64"]=Convert.ToBase64String(bytes)});
                    }
                }
                foreach (var entry in await List(root+"/localizations"))
                {
                    var locale=Locale(entry!["id"]);
                    if (locale=="0")
                    {
                        foreach (var pair in entry.AsObject())
                            if (def[pair.Key]==null && pair.Value!=null) def[pair.Key]=pair.Value.DeepClone();
                        continue;
                    }
                    var item=await Get(root+"/localizations/"+locale);
                    Require(Locale(item["id"])==locale,"Unexpected localization returned by Graph.");
                    locales.Add(item.DeepClone());
                    await CaptureFiles(locale,item);
                }
                await CaptureFiles("0",def);
            }
        }
        if (areas.Contains("flows",StringComparer.OrdinalIgnoreCase))
        {
            var flows=new JsonArray();
            foreach (var entry in await List(Flows))
            {
                if (Value(entry!["@odata.type"])!=FlowType) continue;
                Guid id=Guid.Parse(Value(entry["id"]));
                var flow=await Get(Flows+"/"+id);
                Require(Guid.Parse(Value(flow["id"]))==id,"Unexpected flow returned by Graph.");
                string resource=Flows+"/"+id;
                string typed=resource+"/microsoft.graph.externalUsersSelfServiceSignUpEventsFlow";
                async Task Relationship(JsonNode parent,string field,string path)
                {
                    if (parent[field] is JsonArray && parent[field+"@odata.nextLink"]==null) return;
                    parent[field]=await List(path);
                    parent.AsObject().Remove(field+"@odata.nextLink");
                }
                var methods=flow["onAuthenticationMethodLoadStart"] ??=new JsonObject();
                await Relationship(methods,"identityProviders",typed+"/onAuthenticationMethodLoadStart/microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp/identityProviders");
                if (flow["onAttributeCollection"] is JsonObject attributes)
                    await Relationship(attributes,"attributes",typed+"/onAttributeCollection/microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp/attributes");
                var conditions=flow["conditions"] ??=new JsonObject();
                var apps=conditions["applications"] ??=new JsonObject();
                await Relationship(apps,"includeApplications",resource+"/conditions/applications/includeApplications");
                flows.Add(flow.DeepClone());
            }
            doc["flows"]=flows;
        }
        if (areas.Contains("authentication",StringComparer.OrdinalIgnoreCase))
            doc["authentication"]=(await Get(Email)).DeepClone();
        await Setup.Capture(doc,areas,read,client);
        Clean(doc);
        if (appList!=null) doc["apps"]=appList;
        Validate(doc);
        return doc.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default){WriteIndented=true});
    }

    public static JsonObject Parse(string text)
    {
        var doc=JsonNode.Parse(text)!.AsObject();
        Validate(doc);
        return doc;
    }

    static void Validate(JsonObject doc)
    {
        Require(doc["version"]?.GetValue<int>() is 2 or 3 && doc["graphVersion"]?.ToString()=="v1.0" &&
            Guid.TryParse(Value(doc["tenantId"]),out var tenant) && tenant!=Guid.Empty &&
            !string.IsNullOrWhiteSpace(Value(doc["tenantName"])) && !Value(doc["tenantName"]).Any(char.IsControl) &&
            DateTimeOffset.TryParse(Value(doc["capturedUtc"]),out _) &&
            (doc["branding"]!=null || doc["flows"]!=null || doc["authentication"]!=null || doc["apps"]!=null || doc["setup"]!=null),"Not a backup this tool can read. Save a new one.");
        // A plan marks what it fills in later like this. A file must never bring such a mark along.
        Require(!Regex.IsMatch(doc.ToJsonString(),@"\{\{(new|secret|unless):"),"This backup holds text that isn’t allowed.");
        Setup.Validate(doc);
        if (doc["branding"] is JsonNode brand)
        {
            var locales=Locales(brand);
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in brand["assets"]!.AsArray())
            {
                var locale=Locale(file!["locale"]);
                string field=Value(file["field"]);
                Require(locales.ContainsKey(locale) && seen.Add(locale+"/"+field),"Duplicate asset or missing locale.");
                var bytes=Convert.FromBase64String(Value(file["base64"]));
                Require(Mime(field,bytes)==Value(file["contentType"]) && bytes.Length==file["size"]!.GetValue<int>()
                    && Hash(bytes)==Value(file["sha256"]),"Branding file failed integrity check.");
            }
            foreach (var (locale,item) in locales)
                foreach (var field in Streams)
                    if (!string.IsNullOrWhiteSpace(Value(item[field+"RelativeUrl"])))
                        Require(seen.Contains(locale+"/"+field),"Missing branding asset: "+locale+"/"+field);
        }
        if (doc["flows"] is JsonNode flows)
        {
            var ids=new HashSet<Guid>();
            foreach (var f in flows.AsArray())
                Require(Value(f!["@odata.type"])==FlowType && Guid.TryParse(Value(f["id"]),out var id) && id!=Guid.Empty &&
                    ids.Add(id) && !string.IsNullOrWhiteSpace(Value(f["displayName"])) && !Value(f["displayName"]).Any(char.IsControl),
                    "Invalid flow ID, name or type.");
        }
        if (doc["authentication"]!=null) _=doc["authentication"]!.AsObject();
        if (doc["apps"] is JsonNode apps)
        {
            var ids=new HashSet<Guid>();
            foreach (var app in apps.AsArray())
                Require(Guid.TryParse(Value(app!["id"]),out var id) && ids.Add(id) && !string.IsNullOrWhiteSpace(Value(app["name"])) &&
                    app["kind"]!=null && app["settings"]!.AsObject().All(p=>p.Value is JsonValue v && v.TryGetValue<string>(out _)),"Invalid app ID, name or settings.");
        }
    }

    public static Dictionary<string,JsonObject> Locales(JsonNode brand)
    {
        var map=new Dictionary<string,JsonObject>(StringComparer.OrdinalIgnoreCase);
        if (brand["default"] is JsonNode def) map.Add("0",def.AsObject());
        foreach (var item in brand["localizations"]!.AsArray())
        {
            var locale=Locale(item!["id"]);
            Require(locale!="0" && map.TryAdd(locale,item.AsObject()),"Duplicate branding locale.");
        }
        return map;
    }
}
