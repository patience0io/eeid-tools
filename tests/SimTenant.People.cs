using System.Net;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

// People, who belongs where, and what Entra keeps after a delete.
sealed partial class SimTenant
{
    public const string Users="users";
    public readonly List<(string Kind,JsonObject Item)> Bin=[];
    readonly Dictionary<string,HashSet<string>> members=[];
    readonly HashSet<string> admins=[];
    public HashSet<string> Members(string group)=>members.TryGetValue(group,out var list)?list:members[group]=[];
    // Custom attributes that an app added, by name and type.
    public readonly List<(string Name,string Type)> Custom=[];

    public JsonObject Person(string name,string email,string kind="emailAddress",Action<JsonObject>? more=null,bool admin=false)
    {
        var item=new JsonObject{["displayName"]=name,["userType"]="Member",["accountEnabled"]=true,["createdDateTime"]="2026-01-05T08:00:00Z",["mail"]=email,
            ["identities"]=new JsonArray(new JsonObject{["signInType"]=kind,["issuer"]=kind=="federated"?"mail":Domain,["issuerAssignedId"]=email},
                new JsonObject{["signInType"]="userPrincipalName",["issuer"]=Domain,["issuerAssignedId"]=Guid.NewGuid()+"@"+Domain})};
        more?.Invoke(item);
        item=Add(Users,item);
        if(admin)admins.Add(item["id"]!.ToString());
        return item;
    }

    public void Promote(string person)=>admins.Add(person);

    public void Delete(string list,JsonObject item)
    {
        lists[list].Remove(item);
        if(list is not (Users or Groups or Apps or Services))return;
        item["deletedDateTime"]=DateTimeOffset.UtcNow.AddDays(-2).ToString("O");
        Bin.Add((list,item));
        // Entra deletes the enterprise app along with its app.
        if(list==Apps && lists[Services].OfType<JsonObject>().FirstOrDefault(s=>s["appId"]!.ToString()==item["appId"]!.ToString()) is {} service)Delete(Services,service);
    }

    // What each request to restore something said.
    public readonly List<string> Restores=[];
    // Contact emails are unique, and an old one stays in proxyAddresses.
    static string[] Contacts(JsonObject user)=>[..(user["proxyAddresses"]?.AsArray().Select(a=>a!.ToString())??[]).Append(user["mail"]?.ToString()??"").Where(a=>a!="").Distinct(StringComparer.OrdinalIgnoreCase)];
    bool Held(IEnumerable<string> contacts)=>lists[Users].OfType<JsonObject>().SelectMany(Contacts).Intersect(contacts,StringComparer.OrdinalIgnoreCase).Any();
    HttpResponseMessage Reserved()=>Error(400,"Another object with the same value for property proxyAddresses already exists.");

    static string[] Addresses(JsonObject user)=>[..user["identities"]!.AsArray().Where(i=>i!["signInType"]!.ToString()!="userPrincipalName").Select(i=>i!["issuer"]+"|"+i["issuerAssignedId"])];

    HttpResponseMessage? People(string method,string path,bool beta,HttpRequestMessage request,JsonObject? body)
    {
        if(path=="$batch")
            return Say(200,new JsonObject{["responses"]=new JsonArray([..body!["requests"]!.AsArray().Select(r=>
            {
                string url=r!["url"]!.ToString().TrimStart('/');
                string verb=r["method"]!.ToString();
                if(verb!="GET")Writes.Add(verb+" "+url);
                using var answer=Refuse is {} no && Regex.IsMatch(verb+" "+url.Split('?')[0],no.Pattern)?Error(no.Status,"Refused for a check."):Answer(verb,url.Split('?')[0],beta,new(HttpMethod.Get,"https://graph.microsoft.com/v1.0/"+url),null,[]);
                string text=answer.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                return (JsonNode?)new JsonObject{["id"]=r["id"]!.ToString(),["status"]=(int)answer.StatusCode,["body"]=text==""?null:JsonNode.Parse(text)};
            })])});
        if(path.StartsWith("applications(") && path.EndsWith("/extensionProperties"))
            return Listed(new([..Custom.Select(c=>(JsonNode?)new JsonObject{["name"]=Attribute(c.Name),["dataType"]=c.Type,["targetObjects"]=new JsonArray("User")})]));
        if(Regex.Match(path,@"^directory/deletedItems/microsoft\.graph\.(user|group|application|servicePrincipal)$") is {Success:true} bin)
            return Listed(new([..Bin.Where(b=>b.Kind==bin.Groups[1].Value+"s").Select(b=>(JsonNode?)b.Item.DeepClone())]));
        if(Regex.Match(path,"^directory/deletedItems/([^/]+)/restore$") is {Success:true} back)
        {
            var kept=Bin.FirstOrDefault(b=>b.Item["id"]!.ToString()==back.Groups[1].Value);
            if(kept.Item==null)return Error(404,"Not kept.");
            if(kept.Kind==Users && lists[Users].OfType<JsonObject>().SelectMany(Addresses).Intersect(Addresses(kept.Item)).Any())return Error(400,"The proxy address is used by another object.");
            Restores.Add(body?.ToJsonString()??"");
            if(kept.Kind==Users && Held(Contacts(kept.Item)))
            {
                if(body?["autoReconcileProxyConflict"]?.GetValue<bool>()!=true)return Reserved();
                kept.Item["proxyAddresses"]=new JsonArray([..Contacts(kept.Item).Where(a=>!Held([a])).Select(a=>(JsonNode?)a)]);
            }
            Bin.Remove(kept);
            kept.Item.Remove("deletedDateTime");
            lists[kept.Kind].Add(kept.Item);
            return Say(200,kept.Item.DeepClone());
        }
        if(Regex.Match(path,@"^groups/([^/]+)/(transitiveMembers/microsoft\.graph\.user|members/\$ref)$") is {Success:true} group)
        {
            if(Pick(Groups,group.Groups[1].Value)==null)return Error(404,"No such group.");
            var list=Members(group.Groups[1].Value);
            if(method=="GET")return Listed(new([..list.Select(id=>(JsonNode?)new JsonObject{["id"]=id})]));
            string who=body!["@odata.id"]!.ToString().Split('/')[^1];
            if(young.Remove(who) || Pick(Users,who)==null)return Error(404,"No such person.");
            return list.Add(who)?new(HttpStatusCode.NoContent):Error(400,"One or more added object references already exist.");
        }
        if(Regex.Match(path,"^users/([^/]+)/(memberOf|transitiveMemberOf)$") is {Success:true} belongs)
        {
            string id=belongs.Groups[1].Value;
            var list=members.Where(m=>m.Value.Contains(id)).Select(m=>(JsonNode?)new JsonObject{["@odata.type"]="#microsoft.graph.group",["id"]=m.Key}).ToList();
            if(admins.Contains(id))list.Add(new JsonObject{["@odata.type"]="#microsoft.graph.directoryRole",["id"]=Guid.NewGuid().ToString()});
            return Listed(new([..list]));
        }
        if(path!=Users)return null;
        if(method=="GET")
        {
            string query=Uri.UnescapeDataString(request.RequestUri!.Query);
            var found=lists[Users].OfType<JsonObject>();
            if(Regex.Match(query,"issuerAssignedId eq '(.+?)' and i/issuer eq '(.+?)'") is {Success:true} asked)
                found=found.Where(u=>Addresses(u).Contains(asked.Groups[2].Value+"|"+asked.Groups[1].Value,StringComparer.OrdinalIgnoreCase));
            else if(query.Contains("$filter"))throw new Exception("Unknown filter: "+query);
            return Listed(new([..found.Select(u=>(JsonNode?)u.DeepClone())]));
        }
        if(lists[Users].OfType<JsonObject>().SelectMany(Addresses).Intersect(Addresses(body!),StringComparer.OrdinalIgnoreCase).Any())return Error(400,"Another object with the same value for property identities already exists.");
        if(body!["mail"]?.ToString() is {} contact && Held([contact]))return Reserved();
        if(body["identities"]!.AsArray().Any(i=>i!["signInType"]!.ToString()=="userPrincipalName"))return Error(400,"Sign-in names can't be copied.");
        if(body["identities"]!.AsArray().Any(i=>i!["signInType"]!.ToString()!="federated" && (i["issuer"]!.ToString()!=Domain || body["passwordProfile"]?["password"]==null)))return Error(400,"A local account needs this tenant and a password.");
        foreach(var key in body.Select(p=>p.Key).Where(k=>k.StartsWith("extension_")))if(!Custom.Any(c=>Attribute(c.Name)==key))return Error(400,"Unknown extension property "+key);
        var made=body.DeepClone().AsObject();
        made.Remove("passwordProfile");
        made["userType"]="Member";
        made["createdDateTime"]=DateTimeOffset.UtcNow.ToString("O");
        made=Add(Users,made);
        if(Slow)young.Add(made["id"]!.ToString());
        return Say(201,made.DeepClone());
    }
}
