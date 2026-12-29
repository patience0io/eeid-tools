using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Eeid;

// A whole tenant in memory that answers like Graph does, so an export can be damaged, imported and compared.
sealed partial class SimTenant : HttpMessageHandler
{
    public readonly Guid Id;
    public readonly string Name,Domain,Store;
    readonly Dictionary<string,JsonArray> lists=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,JsonObject> claims=[];
    readonly Dictionary<string,JsonArray> assigned=[];
    readonly Dictionary<string,(string Type,byte[] Bytes)> files=[];
    readonly HashSet<string> young=[];
    public readonly List<string> Writes=[];
    // Text that must never reach this tenant, such as the IDs of another one.
    public readonly List<string> Foreign=[];
    // Answers with this status when the "METHOD path" matches.
    public (string Pattern,int Status)? Refuse;
    public bool Slow;
    // Who is signed in, and whether the preview of the sign-in pages is on.
    public string Me="";
    public bool Modern;
    // Graph shows and changes the preview only with the broad permission, as a real tenant did on 27 December 2026.
    public bool HideModern;
    public readonly HashSet<string> Allowed=[];
    // Graph wants the images of a theme's language gone before the language.
    public bool ImagesFirst;
    // An answer that gets lost, once for each match.
    public string? Lose;
    // Links to an app that Graph confirms and then doesn't keep.
    public int Forget;
    JsonObject? branding;
    readonly JsonArray languages=[];
    public JsonObject Email=new(){["id"]="Email",["state"]="enabled",["allowExternalIdToUseEmailOtp"]="enabled",["includeTargets"]=new JsonArray()};
    public JsonObject Security=new(){["id"]="x",["isEnabled"]=false};
    public JsonObject Usernames=new(){["@odata.type"]="#microsoft.graph.usernameSignInIdentifier",["name"]="Username",["isEnabled"]=true};
    public JsonArray Methods=[new JsonObject{["@odata.type"]="#microsoft.graph.fido2AuthenticationMethodConfiguration",["id"]="Fido2",["state"]="enabled"}];
    public int Sent;
    // Every Graph server knows the new objects now.
    public void Settle(){lock(lists)young.Clear();}

    public const string Apps="applications",Services="servicePrincipals",Groups="groups",Attributes="identity/userFlowAttributes",Providers="identity/identityProviders",Flows="identity/authenticationEventsFlows",
        Extensions="identity/customAuthenticationExtensions",Listeners="identity/authenticationEventListeners",Policies="identity/conditionalAccess/policies",Locations="identity/conditionalAccess/namedLocations",Themes="themes";

    public SimTenant(string id,string name,string domain)
    {
        Id=Guid.Parse(id);Name=name;Domain=domain;
        foreach(var key in new[]{Apps,Services,Groups,Attributes,Providers,Flows,Extensions,Listeners,Policies,Locations,Themes,Users})lists[key]=[];
        var store=Add(Apps,new(){["displayName"]="b2c-extensions-app. Do not modify. Used by AADB2C for storing user data."});
        Store=store["appId"]!.ToString().Replace("-","");
        foreach(var builtIn in new[]{"email","givenName","surname"})lists[Attributes].Add(new JsonObject{["id"]=builtIn,["displayName"]=builtIn,["userFlowAttributeType"]="builtIn",["dataType"]="string"});
        lists[Providers].Add(new JsonObject{["@odata.type"]="#microsoft.graph.builtInIdentityProvider",["id"]=FlowSpec.Password,["displayName"]="Email with password"});
        lists[Providers].Add(new JsonObject{["@odata.type"]="#microsoft.graph.builtInIdentityProvider",["id"]="EmailOtpSignup-OAUTH",["displayName"]="Email one-time passcode"});
    }

    public JsonArray this[string key]=>lists[key];
    public JsonObject One(string key,string name)=>lists[key].OfType<JsonObject>().Single(i=>(i["displayName"]??i["name"])!.ToString()==name);
    public void Remove(string key,string name){var item=One(key,name);lists[key].Remove(item);}
    public string Attribute(string name)=>$"extension_{Store}_{name}";
    public Graph Connect(string client="")
    {
        var graph=new Graph(new HttpClient(new Graph.Watch(this)),_=>Task.FromResult("mock"),Id){ChangeWait=TimeSpan.FromMilliseconds(1),ConnectedClient=client==""?Guid.Empty:Guid.Parse(client)};
        graph.authorize=(scopes,_)=>{Allowed.UnionWith(scopes);return Task.CompletedTask;};
        return graph;
    }

    public JsonObject Add(string key,JsonObject item)
    {
        item=item.DeepClone().AsObject();
        if(key==Attributes)
        {
            item["id"]=Attribute(item["displayName"]!.ToString().Replace(" ",""));
            item["userFlowAttributeType"]="custom";
        }
        else if(key==Providers)item["id"]=item["identityProviderType"]!=null?item["identityProviderType"]+"-OAUTH":Guid.NewGuid()+"-OAUTH";
        else item["id"]??=Guid.NewGuid().ToString();
        if(key==Apps)item["appId"]??=Guid.NewGuid().ToString();
        if(key==Services)
        {
            var app=lists[Apps].OfType<JsonObject>().FirstOrDefault(a=>a["appId"]!.ToString()==item["appId"]!.ToString());
            item["displayName"]??=app?["displayName"]?.ToString();
            item["servicePrincipalType"]="Application";
            item["appOwnerOrganizationId"]??=Id.ToString();
            item["accountEnabled"]??=true;
            item["appRoles"]??=app?["appRoles"]?.DeepClone();
        }
        if(key==Flows)
        {
            item["priority"]??=500;
            ((item["conditions"]??=new JsonObject())["applications"]??=new JsonObject())["includeApplications"]??=new JsonArray();
            if(item["onAttributeCollection"]==null)
                item["onAttributeCollection"]=new JsonObject{["@odata.type"]="#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",["attributes"]=new JsonArray(Field("email")),
                    ["attributeCollectionPage"]=new JsonObject{["views"]=new JsonArray(new JsonObject{["title"]=null,["description"]=null,["inputs"]=new JsonArray(Input("email","Email address"))})}};
        }
        if(key==Themes)item["isDefaultTheme"]??=false;
        lists[key].Add(item);
        return item;
    }
    JsonObject Field(string id){var a=lists[Attributes].OfType<JsonObject>().Single(x=>x["id"]!.ToString()==id);return a.DeepClone().AsObject();}
    public static JsonObject Input(string attribute,string label,bool required=true)=>new(){["attribute"]=attribute,["label"]=label,["inputType"]="text",["defaultValue"]=null,["hidden"]=attribute=="email",["editable"]=true,
        ["writeToDirectory"]=true,["required"]=required,["validationRegEx"]=null,["options"]=new JsonArray()};
    public JsonObject AddFlow(string name,string[] methods,string[] apps,params (string Attribute,string Label)[] asked)
    {
        (string Attribute,string Label)[] all=[("email","Email address"),..asked];
        return Add(Flows,new(){["@odata.type"]="#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow",["displayName"]=name,["description"]=name+" sign-in",["priority"]=500,
            ["onInteractiveAuthFlowStart"]=new JsonObject{["@odata.type"]="#microsoft.graph.onInteractiveAuthFlowStartExternalUsersSelfServiceSignUp",["isSignUpAllowed"]=true},
            ["onAuthenticationMethodLoadStart"]=new JsonObject{["@odata.type"]="#microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp",["identityProviders"]=new JsonArray([..methods.Select(m=>(JsonNode?)new JsonObject{["id"]=m})])},
            ["onAttributeCollection"]=new JsonObject{["@odata.type"]="#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",["attributes"]=new JsonArray([..all.Select(a=>(JsonNode?)Field(a.Attribute))]),
                ["attributeCollectionPage"]=new JsonObject{["views"]=new JsonArray(new JsonObject{["title"]="About you",["description"]=null,["inputs"]=new JsonArray([..all.Select(a=>(JsonNode?)Input(a.Attribute,a.Label,a.Attribute=="email"))])})}},
            ["conditions"]=new JsonObject{["applications"]=new JsonObject{["includeApplications"]=new JsonArray([..apps.Select(a=>(JsonNode?)new JsonObject{["appId"]=a})])}}});
    }
    public void Assign(string service,string group,string role="00000000-0000-0000-0000-000000000000")
    {
        if(!assigned.TryGetValue(service,out var list))assigned[service]=list=[];
        list.Add(new JsonObject{["id"]=Convert.ToBase64String(Guid.NewGuid().ToByteArray()).TrimEnd('=').Replace('/','_').Replace('+','-'),["principalId"]=group,["principalDisplayName"]=(Pick(Groups,group)??Pick(Users,group))!["displayName"]!.ToString(),["principalType"]=Pick(Groups,group)!=null?"Group":"User",["appRoleId"]=role});
    }
    public JsonArray Assigned(string service)=>assigned.TryGetValue(service,out var list)?list:[];
    public void Claims(string service,JsonObject? policy){if(policy==null)claims.Remove(service);else claims[service]=policy;}
    public JsonObject? Claims(string service)=>claims.GetValueOrDefault(service);
    public void File(string theme,string locale,string field,string type,byte[] bytes)=>files[$"{theme}/{locale}/{field}"]=(type,bytes);
    public int Files=>files.Count;
    public JsonObject? Brand {get=>branding;set=>branding=value;}
    public JsonArray Languages=>languages;

    static HttpResponseMessage Say(int status,JsonNode? body=null)=>new((HttpStatusCode)status){Content=new StringContent(body?.ToJsonString()??"",Encoding.UTF8,"application/json")};
    static HttpResponseMessage Error(int status,string message)=>Say(status,new JsonObject{["error"]=new JsonObject{["code"]=status==404?"Request_ResourceNotFound":"Request_BadRequest",["message"]=message}});
    static HttpResponseMessage Listed(JsonArray items)=>Say(200,new JsonObject{["value"]=items.DeepClone()});

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        string path=Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
        bool beta=path.StartsWith("/beta/");
        path=path[(beta?6:6)..].TrimStart('/');
        string method=request.Method.Method;
        byte[] raw=request.Content==null?[]:await request.Content.ReadAsByteArrayAsync(ct);
        string body=Encoding.UTF8.GetString(raw);
        Interlocked.Increment(ref Sent);
        lock(lists)
        {
            if(method!="GET")
            {
                Writes.Add(method+" "+path);
                if((path+body).Contains("{{"))throw new Exception("A placeholder was sent: "+method+" "+path+" "+body);
                if(Foreign.FirstOrDefault(f=>(path+body).Contains(f,StringComparison.OrdinalIgnoreCase)) is {} leak)throw new Exception($"Something of the other tenant was sent ({leak}): {method} {path} {body}");
            }
            if(Refuse is {} no && Regex.IsMatch(method+" "+path,no.Pattern))return Error(no.Status,"Refused for a check.");
            var sent=request.Content?.Headers.ContentType?.MediaType=="application/json" && body!=""?JsonNode.Parse(body)!.AsObject():null;
            if(Lose is {} lost && Regex.IsMatch(method+" "+path,lost)){Lose=null;Answer(method,path,beta,request,sent,raw).Dispose();throw new HttpRequestException("The answer was lost.");}
            return Answer(method,path,beta,request,sent,raw);
        }
    }

    HttpResponseMessage Answer(string method,string path,bool beta,HttpRequestMessage request,JsonObject? body,byte[] raw)
    {
        if(path=="organization")return Say(200,new JsonObject{["value"]=new JsonArray(new JsonObject{["id"]=Id.ToString(),["displayName"]=Name,["tenantType"]="CIAM",["verifiedDomains"]=new JsonArray(new JsonObject{["name"]=Domain,["isInitial"]=true,["isDefault"]=true})})});
        if(path.StartsWith($"organization/{Id}/branding"))return Branding(method,path[$"organization/{Id}/branding".Length..].Trim('/'),request,body,raw);
        if(path==$"organization/{Id}")
        {
            // Naming the setting is what makes the request fail.
            bool hidden=HideModern && !Allowed.Contains("Directory.AccessAsUser.All");
            if(method=="PATCH" && hidden)return Error(403,"Insufficient privileges to complete the operation.");
            if(method=="GET" && hidden)return Error(404,"Resource '' does not exist or one of its queried reference-property objects are not present.");
            if(method=="PATCH")Modern=body!["isFluentBrandingEnabled"]!.GetValue<bool>();
            return method=="PATCH"?new(HttpStatusCode.NoContent):Say(200,new JsonObject{["isFluentBrandingEnabled"]=Modern});
        }
        if(path=="me")return Me==""?Error(403,"No profile."):Say(200,new JsonObject{["id"]=Me});
        if(path=="policies/identitySecurityDefaultsEnforcementPolicy")
        {
            if(method!="PATCH")return Say(200,Security.DeepClone());
            if(lists[Policies].Any(p=>p!["state"]?.ToString()=="enabled"))return Error(400,"Conditional Access policies are on.");
            Merge(Security,body!);
            return new(HttpStatusCode.NoContent);
        }
        if(path=="policies/authenticationMethodsPolicy")return Say(200,new JsonObject{["authenticationMethodConfigurations"]=new JsonArray([..Methods.Append(Email).Select(m=>m!.DeepClone())])});
        if(path.StartsWith("policies/authenticationMethodsPolicy/authenticationMethodConfigurations/"))
        {
            string id=path.Split('/')[^1];
            var item=id.Equals("email",StringComparison.OrdinalIgnoreCase)?Email:Methods.OfType<JsonObject>().Single(m=>m["id"]!.ToString()==id);
            if(method=="PATCH")Merge(item,body!);
            return method=="PATCH"?new(HttpStatusCode.NoContent):Say(200,item.DeepClone());
        }
        if(path=="identity/signInIdentifiers/Username")
        {
            if(method=="PATCH")Merge(Usernames,body!);
            return method=="PATCH"?new(HttpStatusCode.NoContent):Say(200,Usernames.DeepClone());
        }
        if(People(method,path,beta,request,body) is {} answer)return answer;
        // Collections that have objects of their own below them.
        if(Regex.Match(path,@"^servicePrincipals/([^/]+)/(appRoleAssignedTo|claimsPolicy)(?:/(.+))?$") is {Success:true} below)
        {
            string service=below.Groups[1].Value;
            if(!lists[Services].Any(s=>s!["id"]!.ToString()==service))return Error(404,"No such service principal.");
            if(below.Groups[2].Value=="claimsPolicy")
            {
                if(method=="PUT"){claims[service]=body!;return new(HttpStatusCode.NoContent);}
                return claims.TryGetValue(service,out var policy)?Say(200,policy.DeepClone()):Error(404,"No claims policy.");
            }
            if(method=="GET")return Listed(Assigned(service));
            if(method=="DELETE"){Assigned(service).Remove(Assigned(service).Single(a=>a!["id"]!.ToString()==below.Groups[3].Value));return new(HttpStatusCode.NoContent);}
            if(Pick(Groups,body!["principalId"]!.ToString())==null && Pick(Users,body["principalId"]!.ToString())==null)return Error(404,"No such group.");
            Assign(service,body!["principalId"]!.ToString(),body["appRoleId"]!.ToString());
            return Say(201,body.DeepClone());
        }
        if(Regex.Match(path,@"^identity/authentication(EventsFlows|EventListeners)/([^/]+)/(.+)$") is {Success:true} nested)
        {
            string key=nested.Groups[1].Value=="EventsFlows"?Flows:Listeners;
            var item=Pick(key,nested.Groups[2].Value);
            return item==null?Error(404,"No such item."):Nested(method,key,item,nested.Groups[3].Value,body);
        }
        string? list=lists.Keys.Where(k=>k!=Themes).OrderByDescending(k=>k.Length).FirstOrDefault(k=>path==k || path.StartsWith(k+"/") || path.StartsWith(k+"("));
        if(list==null)throw new Exception("Unknown path: "+method+" "+path);
        if(path==list)
        {
            if(method=="GET")
            {
                var items=lists[list];
                if(list==Listeners && request.RequestUri!.Query.Contains("isOf"))items=new([..items.Where(i=>i!["@odata.type"]!.ToString().EndsWith("onPageRenderStartListener")).Select(i=>i!.DeepClone())]);
                else if(list==Listeners && !beta)items=new([..items.Where(i=>!i!["@odata.type"]!.ToString().EndsWith("onPageRenderStartListener")).Select(i=>i!.DeepClone()),..FlowEvents()]);
                return Listed(items);
            }
            if(Wrong(list,body!) is {} wrong)return Error(400,wrong);
            if(list==Listeners && body!["authenticationEventsFlowId"]!=null)return Error(400,"This event belongs to a user flow.");
            var made=Add(list,body!);
            made.Remove("clientSecret");
            if(Slow)young.Add(made[list==Apps?"appId":"id"]!.ToString());
            return Say(201,made.DeepClone());
        }
        string idText=path[(list.Length+1)..].TrimEnd(')');
        if(idText.StartsWith("appId="))idText=idText[7..^1];
        // Another Graph server may not know a new object yet.
        if(young.Remove(idText))return Error(404,"Not here yet.");
        var found=Pick(list,idText);
        if(found==null)return Error(404,"No such item.");
        if(method=="GET")return Say(200,found.DeepClone());
        if(method=="DELETE")
        {
            if(Needed(list,found) is {} needed)return Error(400,needed);
            Delete(list,found);
            return new(HttpStatusCode.NoContent);
        }
        if(Wrong(list,body!) is {} bad)return Error(400,bad);
        body!.Remove("clientSecret");
        Merge(found,body);
        return new(HttpStatusCode.NoContent);
    }

    JsonObject? Pick(string key,string id)=>lists[key].OfType<JsonObject>().FirstOrDefault(i=>i["id"]!.ToString()==id || key is Apps or Services && i["appId"]!.ToString()==id);
    static void Merge(JsonObject item,JsonObject body)
    {
        foreach(var (key,value) in body.ToArray())
            if(value is JsonObject next && item[key] is JsonObject now)Merge(now,next);
            else item[key]=value?.DeepClone();
    }

    // Entra shows every step of a user flow as a listener too. They come and go with the flow.
    IEnumerable<JsonNode?> FlowEvents()=>lists[Flows].SelectMany(f=>new[]{"onAttributeCollection","onAuthenticationMethodLoadStart","onInteractiveAuthFlowStart","onUserCreateStart"}.Select(step=>(JsonNode?)new JsonObject{
        ["@odata.type"]=$"#microsoft.graph.{step}Listener",["id"]=$"{step}-{f!["id"]}",["displayName"]=null,["authenticationEventsFlowId"]=f["id"]!.ToString(),["conditions"]=f["conditions"]!.DeepClone(),
        ["handler"]=new JsonObject{["@odata.type"]=$"#microsoft.graph.{step}ExternalUsersSelfServiceSignUp"}}));

    // Why something can't be deleted yet.
    string? Needed(string list,JsonObject item)
    {
        string id=item["id"]!.ToString();
        if(list==Users && (admins.Contains(id) || id==Me))throw new Exception("An administrator was deleted.");
        if(list==Apps && item["displayName"]!.ToString().StartsWith("b2c-extensions-app"))throw new Exception("The app with the custom attributes was deleted.");
        if(list is Providers or Attributes && lists[Flows].Any(f=>f!.ToJsonString().Contains($"\"{id}\"")))return "A user flow uses it.";
        if(list==Locations && item["isTrusted"]?.GetValue<bool>()==true)return "A trusted location can't be deleted.";
        if(list==Extensions && lists[Listeners].Any(l=>l!.ToJsonString().Contains(id)))return "A listener uses it.";
        return null;
    }

    string? Wrong(string list,JsonObject body)
    {
        // Every ID in a rule must be one of this tenant.
        bool Known(string kind,string id)=>lists[kind].Any(i=>i![kind==Apps?"appId":"id"]!.ToString()==id);
        if(list==Policies)
        {
            foreach(var key in new[]{"includeGroups","excludeGroups"})foreach(var id in body["conditions"]?["users"]?[key] as JsonArray??[])if(!Known(Groups,id!.ToString()))return "Unknown group "+id;
            foreach(var key in new[]{"includeLocations","excludeLocations"})foreach(var id in body["conditions"]?["locations"]?[key] as JsonArray??[])if(Guid.TryParse(id!.ToString(),out _) && !Known(Locations,id.ToString()))return "Unknown location "+id;
        }
        if(list==Listeners || list==Flows)foreach(var app in body["conditions"]?["applications"]?["includeApplications"] as JsonArray??[])if(!Known(Apps,app!["appId"]!.ToString()))return "Unknown app "+app["appId"];
        if(list==Listeners && body["handler"]?["customExtension"]?["id"] is {} extension && !Known(Extensions,extension.ToString()))return "Unknown extension";
        if(list==Flows)
        {
            foreach(var provider in body["onAuthenticationMethodLoadStart"]?["identityProviders"] as JsonArray??[])if(!Known(Providers,provider!["id"]!.ToString()))return "Unknown provider "+provider["id"];
            foreach(var view in body["onAttributeCollection"]?["attributeCollectionPage"]?["views"] as JsonArray??[])foreach(var input in view!["inputs"]!.AsArray())if(!Known(Attributes,input!["attribute"]!.ToString()))return "Unknown attribute "+input["attribute"];
        }
        if(list==Services && body["appId"] is {} client && !Known(Apps,client.ToString()))return "Unknown app";
        if(list==Apps && body["api"]?["preAuthorizedApplications"] is JsonArray trusted && trusted.Any(t=>!Known(Apps,t!["appId"]!.ToString())))return "Unknown pre-authorized app";
        return null;
    }

    HttpResponseMessage Nested(string method,string key,JsonObject item,string rest,JsonObject? body)
    {
        rest=rest.Replace("microsoft.graph.externalUsersSelfServiceSignUpEventsFlow/","");
        const string apps="conditions/applications/includeApplications";
        string Reference()=>Uri.UnescapeDataString(body!["@odata.id"]!.ToString().Split('/')[^1]);
        if(rest.StartsWith(apps))
        {
            var list=item["conditions"]!["applications"]!["includeApplications"]!.AsArray();
            if(method=="GET")return Listed(list);
            if(method=="DELETE")
            {
                var gone=list.FirstOrDefault(a=>a!["appId"]!.ToString()==rest[(apps.Length+1)..]);
                if(gone==null)return Error(404,"Not linked.");
                list.Remove(gone);
                return new(HttpStatusCode.NoContent);
            }
            string id=body!["appId"]!.ToString();
            if(Pick(Apps,id)==null)return Error(404,"No such app.");
            if(key==Flows && lists[Flows].Any(f=>f!["conditions"]!["applications"]!["includeApplications"]!.AsArray().Any(a=>a!["appId"]!.ToString()==id)))return Error(400,"The app is in another flow.");
            if(Forget>0)Forget--;
            else list.Add(new JsonObject{["appId"]=id});
            return Say(201,new JsonObject{["appId"]=id});
        }
        if(rest.StartsWith("onAuthenticationMethodLoadStart/"))
        {
            var list=item["onAuthenticationMethodLoadStart"]!["identityProviders"]!.AsArray();
            if(method=="GET")return Listed(list);
            if(method=="POST")
            {
                if(Pick(Providers,Reference())==null)return Error(400,"Unknown provider.");
                list.Add(new JsonObject{["id"]=Reference()});
            }
            else list.Remove(list.Single(p=>p!["id"]!.ToString()==rest.Split('/')[^2]));
            return new(HttpStatusCode.NoContent);
        }
        if(rest.StartsWith("onAttributeCollection/"))
        {
            var fields=item["onAttributeCollection"]!["attributes"]!.AsArray();
            if(method=="GET")return Listed(fields);
            var inputs=item["onAttributeCollection"]!["attributeCollectionPage"]!["views"]![0]!["inputs"]!.AsArray();
            if(method=="POST")
            {
                if(Pick(Attributes,Reference())==null)return Error(400,"Unknown attribute.");
                fields.Add(Field(Reference()));
                inputs.Add(Input(Reference(),"Default label",false));
            }
            else
            {
                string id=rest.Split('/')[^2];
                if(fields.Count==1)return Error(400,"The last attribute can't be removed.");
                fields.Remove(fields.Single(f=>f!["id"]!.ToString()==id));
                inputs.Remove(inputs.Single(f=>f!["attribute"]!.ToString()==id));
            }
            return new(HttpStatusCode.NoContent);
        }
        throw new Exception("Unknown path below an item: "+method+" "+rest);
    }

    HttpResponseMessage Branding(string method,string rest,HttpRequestMessage request,JsonObject? body,byte[] raw)
    {
        if(rest.StartsWith("themes"))return Theme(method,rest["themes".Length..].Trim('/'),body,raw,request);
        if(rest=="")
        {
            if(branding==null)return Error(404,"No branding.");
            if(method=="PATCH"){Merge(branding,body!);return new(HttpStatusCode.NoContent);}
            if(method=="DELETE")
            {
                if(branding.Any(p=>p.Key.EndsWith("RelativeUrl") && p.Value!=null))return Error(400,"Remove the images first.");
                if(request.Headers.GetValues("Accept-Language").Single()!="0")return Error(400,"Which language?");
                branding=null;
                return new(HttpStatusCode.NoContent);
            }
            return Say(200,branding.DeepClone());
        }
        string[] parts=rest.Split('/');
        if(parts.Length==1)
        {
            if(method=="POST"){branding??=new(){["id"]="0"};languages.Add(body!.DeepClone());return Say(201,body);}
            return Listed(new([(JsonNode?)new JsonObject{["id"]="0"},..languages.Select(l=>l!.DeepClone())]));
        }
        var item=parts[1]=="0"?branding:languages.OfType<JsonObject>().FirstOrDefault(l=>l["id"]!.ToString()==parts[1]);
        if(item==null)return Error(404,"No such language.");
        if(parts.Length==3)
        {
            string key=$"branding/{parts[1]}/{parts[2]}";
            if(method=="PUT"){files[key]=(request.Content!.Headers.ContentType!.MediaType!,raw);item[parts[2]+"RelativeUrl"]="x/"+parts[2];return new(HttpStatusCode.NoContent);}
            if(method=="DELETE"){files.Remove(key);item[parts[2]+"RelativeUrl"]=null;return new(HttpStatusCode.NoContent);}
            return files.TryGetValue(key,out var file)?new(HttpStatusCode.OK){Content=new ByteArrayContent(file.Bytes)}:Error(404,"No file.");
        }
        if(method=="DELETE"){languages.Remove(item);return new(HttpStatusCode.NoContent);}
        if(method=="PATCH"){Merge(item,body!);return new(HttpStatusCode.NoContent);}
        return Say(200,item.DeepClone());
    }

    HttpResponseMessage Theme(string method,string rest,JsonObject? body,byte[] raw,HttpRequestMessage request)
    {
        if(rest=="")
        {
            if(method=="GET")return Listed(new([..lists[Themes].Select(t=>(JsonNode?)new JsonObject{["id"]=t!["id"]!.ToString(),["name"]=t["name"]!.ToString(),["isDefaultTheme"]=t["isDefaultTheme"]!.DeepClone()})]));
            if(lists[Themes].Count>=5)return Error(400,"Five themes at most.");
            var made=Add(Themes,body!);
            if(Slow)young.Add(made["id"]!.ToString());
            return Say(201,made.DeepClone());
        }
        string[] parts=rest.Split('/');
        if(young.Remove(parts[0]))return Error(404,"Not here yet.");
        var theme=Pick(Themes,parts[0]);
        if(theme==null)return Error(404,"No such theme.");
        if(parts.Length==1 && method=="DELETE")
        {
            if(lists[Listeners].Any(l=>l!.ToJsonString().Contains(parts[0])))return Error(400,"An app uses this theme.");
            // What a real tenant answered on 27 December 2026.
            if(theme["languages"] is JsonArray {Count:>0} linked)return Error(400,$"{theme["name"]} has {linked.Count} localizations linked to it.");
            lists[Themes].Remove(theme);
            return new(HttpStatusCode.NoContent);
        }
        var places=(theme["languages"]??=new JsonArray()).AsArray();
        if(parts.Length==2)
        {
            if(method=="GET")return Listed(places);
            var entry=body!.DeepClone().AsObject();
            entry["locale"]=request.Headers.GetValues("Accept-Language").Single();
            places.Add(entry);
            return Say(201,entry.DeepClone());
        }
        var language=places.OfType<JsonObject>().FirstOrDefault(l=>l["locale"]?.ToString()==parts[2]);
        if(parts.Length==3)
        {
            if(method!="DELETE")return Error(405,"Not needed for a check.");
            if(language==null)return Error(404,"No such language.");
            if(ImagesFirst && language.Any(p=>p.Key.EndsWith("RelativeUrl") && p.Value!=null))return Error(400,"Delete the images first.");
            places.Remove(language);
            return new(HttpStatusCode.NoContent);
        }
        string key=$"{parts[0]}/{parts[2]}/{parts[3]}";
        if(method=="DELETE"){files.Remove(key);if(language!=null)language[parts[3]+"RelativeUrl"]=null;return new(HttpStatusCode.NoContent);}
        if(method=="PUT"){if(language!=null)language[parts[3]+"RelativeUrl"]="x/"+parts[3];files[key]=(request.Content!.Headers.ContentType!.MediaType!,raw);return new(HttpStatusCode.NoContent);}
        return files.TryGetValue(key,out var file)?new(HttpStatusCode.OK){Content=new ByteArrayContent(file.Bytes)}:Error(404,"No file.");
    }
}
