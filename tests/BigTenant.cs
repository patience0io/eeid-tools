using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Eeid;

// A made-up tenant with any number of people. It keeps Microsoft's limits, and time runs faster than on the wall.
sealed partial class BigTenant:HttpMessageHandler
{
    internal sealed class User
    {
        internal required Guid Id;
        internal bool Local,Enabled=true;
        internal string? Mail,Upn;
        internal List<(string Type,string Issuer,string Value)> Ways=[];
        internal Dictionary<string,JsonNode?> More=[];
        internal bool Signed=true;
        // Entra refuses a password although the account was made with one.
        internal bool Stubborn;
        // So many reads still show the sign-ins from before the last change.
        internal int Lag,Behind;
        internal List<(string Type,string Issuer,string Value)> Old=[];
    }
    internal const string Domain="example.org";
    internal static readonly Guid Tenant=Guid.Parse("11111111-1111-1111-1111-111111111111");
    readonly object gate=new();
    readonly Dictionary<Guid,User> users=[];
    readonly Dictionary<string,Guid> owners=new(StringComparer.OrdinalIgnoreCase),mails=new(StringComparer.OrdinalIgnoreCase);
    readonly Queue<(DateTimeOffset At,int Count)> sent=[];
    readonly DateTimeOffset start=new(2026,1,5,8,0,0,TimeSpan.Zero);
    readonly System.Diagnostics.Stopwatch clock=System.Diagnostics.Stopwatch.StartNew();
    readonly Random dice=new(7);
    internal int Speed=200;
    // How long Entra takes, in its own time.
    internal double ReadTime=1.1,WriteTime=3.5;
    internal int Limit=3000,Room=int.MaxValue;
    // One in so many answers to a change gets lost, before or after Entra made it. Missed counts the changes in them.
    internal int Lose,Busy;
    internal bool SignedOut;
    // Answers to changes wait while this is on.
    internal volatile bool Frozen;
    internal Func<string,int?> Refuse=_=>null;
    // Addresses that only proxyAddresses of another account still holds. A search for mail or a sign-in doesn't find them.
    internal readonly HashSet<string> Reserved=new(StringComparer.OrdinalIgnoreCase);
    internal int Batches,Largest,Singles,Reads,Writes,Throttled,Lost,Missed,Pages;
    internal double Seconds=>clock.Elapsed.TotalSeconds*Speed;
    internal DateTimeOffset Now()=>start.AddSeconds(Seconds);
    internal int Count{get{lock(gate)return users.Count;}}
    internal User[] People{get{lock(gate)return [..users.Values];}}
    // Changes who an address belongs to, as if it had been moved before.
    internal void Forget(string way,Guid? to=null){lock(gate){if(to is {} id)owners[way]=id;else owners.Remove(way);}}
    internal User Get(Guid id){lock(gate)return users[id];}

    internal Graph Connect()=>new(new HttpClient(new Graph.Watch(this),false),_=>SignedOut?throw new Microsoft.Identity.Client.MsalUiRequiredException("x","x"):Task.FromResult("fake"),Tenant)
        {Pause=(wait,ct)=>Task.Delay(wait/Speed,ct),Now=Now};

    internal User Add(string email,bool local,string? username=null,bool code=false)
    {
        var user=new User{Id=Guid.NewGuid(),Local=local,Mail=email};
        user.Ways.Add(("userPrincipalName",Domain,user.Upn=user.Id.ToString("N")+"@"+Domain));
        if(!code)user.Ways.Add(("emailAddress",Domain,email));
        else user.Ways.Add(("federated","mail",email));
        if(username!=null)user.Ways.Add(("userName",Domain,username));
        lock(gate)Index(user);
        return user;
    }
    void Index(User user)
    {
        users[user.Id]=user;
        if(user.Mail!=null)mails[user.Mail]=user.Id;
        foreach(var way in user.Ways)owners[way.Issuer+"|"+way.Value]=user.Id;
    }

    static HttpResponseMessage Json(object data,int status=200)=>new((HttpStatusCode)status){Content=JsonContent.Create(data)};
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        string path=Uri.UnescapeDataString(request.RequestUri!.PathAndQuery)[6..];
        if(path.StartsWith("organization"))return Json(new{value=new[]{new{id=Tenant,displayName="Big",tenantType="CIAM",verifiedDomains=new[]{new{isDefault=true,name=Domain}},
            directorySizeQuota=new{used=Count,total=Math.Min(Room,2_000_000)}}}});
        var body=request.Content==null?null:JsonNode.Parse(await request.Content.ReadAsStringAsync(ct));
        if(!path.StartsWith("$batch"))
        {
            Interlocked.Increment(ref Singles);
            await Task.Delay(TimeSpan.FromSeconds((request.Method==HttpMethod.Get?ReadTime:WriteTime)/3/Speed),ct);
            var one=Do(request.Method.Method,path,body);
            if(one.Status==0)throw new HttpRequestException("lost");
            var answer=Json(one.Body??new JsonObject(),one.Status==204?204:one.Status);
            if(one.Status==204)answer.Content=null;
            if(one.Status==429)answer.Headers.RetryAfter=new(TimeSpan.FromSeconds(20));
            return answer;
        }
        var parts=body!["requests"]!.AsArray();
        Interlocked.Increment(ref Batches);
        lock(gate)Largest=Math.Max(Largest,parts.Count);
        if(parts.Count>20)return Json(new{error=new{code="TooMany"}},400);
        bool write=parts.Any(p=>p!["method"]!.GetValue<string>()!="GET");
        await Task.Delay(TimeSpan.FromSeconds((write?WriteTime:ReadTime)/Speed),ct);
        while(write && Frozen)await Task.Delay(5,CancellationToken.None);
        bool lose=false,early=false;
        lock(gate)if(write && Lose>0 && dice.Next(Lose)==0){lose=true;early=dice.Next(2)==0;Lost++;Missed+=parts.Count;}
        if(lose && early)throw new HttpRequestException("lost");
        var answers=new JsonArray();
        foreach(var part in parts)
        {
            var (status,said)=Do(part!["method"]!.GetValue<string>(),Uri.UnescapeDataString(part["url"]!.GetValue<string>()[1..]),part["body"]);
            var row=new JsonObject{["id"]=part["id"]!.GetValue<string>(),["status"]=status==0?503:status};
            if(status==429)row["headers"]=new JsonObject{["Retry-After"]="20"};
            if(said!=null)row["body"]=said;
            // Graph doesn't promise the order.
            answers.Insert(0,row);
        }
        if(lose)throw new HttpRequestException("lost");
        return Json(new JsonObject{["responses"]=answers});
    }

    static JsonNode Error(string code,string text="")=>new JsonObject{["error"]=new JsonObject{["code"]=code,["message"]=text}};
    (int Status,JsonNode? Body) Do(string method,string path,JsonNode? body)
    {
        lock(gate)
        {
            if(Refuse(method+" "+path) is {} status)return(status,Error("Refused"));
            if(method=="GET")
            {
                Reads++;
                if(Busy>0 && dice.Next(Busy)==0)return(503,Error("Busy"));
                return Read(path);
            }
            // 3,000 changes in 150 seconds, and each one in a batch counts.
            var now=Now();
            while(sent.TryPeek(out var old) && old.At<now.AddSeconds(-150))sent.Dequeue();
            if(sent.Count>=Limit){Throttled++;return(429,Error("TooManyRequests"));}
            sent.Enqueue((now,1));
            Writes++;
            if(method=="POST" && path=="users")return Create(body!);
            var who=Regex.Match(path,@"^users/([0-9a-f-]{36})(/.*)?$");
            if(!who.Success || !users.TryGetValue(Guid.Parse(who.Groups[1].Value),out var user))return(404,Error("Request_ResourceNotFound"));
            string rest=who.Groups[2].Value;
            if(method=="DELETE" && rest==""){users.Remove(user.Id);foreach(var way in user.Ways)owners.Remove(way.Issuer+"|"+way.Value);if(user.Mail!=null)mails.Remove(user.Mail);return(204,null);}
            if(rest=="/revokeSignInSessions"){user.Signed=false;return(200,new JsonObject{["value"]=true});}
            if(method=="DELETE" && rest=="/authentication/emailMethods/3ddfcfc8-9383-446f-83cc-3ab9be4be18f")return user.More.Remove("reset")?(204,null):(404,Error("itemNotFound"));
            if(rest=="/authentication/emailMethods" && user.More.ContainsKey("reset"))return(400,Error("badRequest"));
            if(rest=="/authentication/emailMethods"){user.More["reset"]=body!["emailAddress"]!.DeepClone();return(201,new JsonObject{["id"]="3ddfcfc8-9383-446f-83cc-3ab9be4be18f"});}
            return method=="PATCH" && rest==""?Change(user,body!.AsObject()):(400,Error("Unknown"));
        }
    }

    (int,JsonNode?) Create(JsonNode body)
    {
        if(users.Count>=Room)return(403,Error("Directory_QuotaExceeded","The directory object quota limit for the Tenant has been exceeded."));
        var ways=Ways(body["identities"]!);
        if(ways.Any(w=>owners.ContainsKey(w.Issuer+"|"+w.Value)))return(400,Error("Request_BadRequest","Another object with the same value for property identities already exists."));
        var contact=body["mail"]?.GetValue<string>();
        if(contact!=null && (mails.ContainsKey(contact) || Reserved.Contains(contact)))return(400,Error("Request_BadRequest","Another object with the same value for property proxyAddresses already exists."));
        // If Entra fills in mail from the sign-in isn't known, so an account without one stays without one here.
        var user=new User{Id=Guid.NewGuid(),Local=ways.Any(w=>w.Issuer==Domain),Enabled=body["accountEnabled"]?.GetValue<bool>()??true,Mail=contact};
        if(user.Local && body["passwordProfile"]==null)return(400,Error("Request_BadRequest","A password is needed."));
        user.Ways=[("userPrincipalName",Domain,user.Upn=user.Id.ToString("N")+"@"+Domain),..ways];
        foreach(var (name,value) in body.AsObject())if(name is not ("identities" or "passwordProfile" or "mail" or "accountEnabled"))user.More[name]=value?.DeepClone();
        Index(user);
        return(201,new JsonObject{["id"]=user.Id.ToString()});
    }

    static List<(string Type,string Issuer,string Value)> Ways(JsonNode list)=>[..list.AsArray().Select(i=>(i!["signInType"]!.GetValue<string>(),i["issuer"]!.GetValue<string>(),i["issuerAssignedId"]!.GetValue<string>()))];
    (int,JsonNode?) Change(User user,JsonObject body)
    {
        if(body["mail"]?.GetValue<string>() is {} contact)
        {
            if(Reserved.Contains(contact) || mails.TryGetValue(contact,out var holder) && holder!=user.Id)return(400,Error("Request_BadRequest","Another object with the same value for property proxyAddresses already exists."));
            user.Mail=contact;
            Index(user);
        }
        if(body["identities"] is {} list)
        {
            var ways=Ways(list);
            // What a real tenant said on 27 December 2026.
            if((!user.Local || user.Stubborn) && ways.Any(w=>w.Issuer==Domain && w.Type!="userPrincipalName"))
                return(400,Error("Request_BadRequest","Adding a non-federated user signInType is not permitted if the user only has social/federated identities."));
            if(!ways.Any(w=>w.Type=="userPrincipalName") || ways.Any(w=>owners.TryGetValue(w.Issuer+"|"+w.Value,out var id) && id!=user.Id))return(400,Error("Request_BadRequest"));
            foreach(var way in user.Ways)owners.Remove(way.Issuer+"|"+way.Value);
            (user.Old,user.Behind)=(user.Ways,user.Lag);
            user.Ways=ways;
            Index(user);
        }
        foreach(var (name,value) in body)
            if(name=="accountEnabled")user.Enabled=value!.GetValue<bool>();
            else if(name is not ("identities" or "mail"))user.More[name]=value?.DeepClone();
        return(204,null);
    }

    JsonObject Show(User user)=>Show(user,user.Ways);
    JsonObject Show(User user,List<(string Type,string Issuer,string Value)> ways)
    {
        var shown=new JsonObject{["id"]=user.Id.ToString(),["mail"]=user.Mail,["userPrincipalName"]=user.Upn,["accountEnabled"]=user.Enabled,["userType"]="Member",["creationType"]=user.Local?"LocalAccount":null,
            ["onPremisesSyncEnabled"]=null,["displayName"]=null,["city"]=null,
            ["identities"]=new JsonArray([..ways.Select(w=>new JsonObject{["signInType"]=w.Type,["issuer"]=w.Issuer,["issuerAssignedId"]=w.Value})])};
        foreach(var (name,value) in user.More)shown[name]=value?.DeepClone();
        return shown;
    }
    // The user flow offers one way to sign in.
    internal bool Codes;
    static JsonArray List(IEnumerable<User?> found)=>[..found.Where(u=>u!=null).Select(u=>new JsonObject{["id"]=u!.Id.ToString()})];

    (int,JsonNode?) Read(string path)
    {
        if(Regex.Match(path,@"^users/([0-9a-f-]{36})(/[^?]*)?") is {Success:true} one)
        {
            if(!users.TryGetValue(Guid.Parse(one.Groups[1].Value),out var user))return(404,Error("Request_ResourceNotFound"));
            return one.Groups[2].Value switch
            {
                ""=>(200,Show(user,user.Behind>0 && user.Behind-->0?user.Old:user.Ways)),
                "/authentication/emailMethods"=>(200,new JsonObject{["value"]=user.More.TryGetValue("reset",out var mail)?new JsonArray(new JsonObject{["id"]="3ddfcfc8-9383-446f-83cc-3ab9be4be18f",["emailAddress"]=mail!.DeepClone()}):new JsonArray()}),
                "/transitiveMemberOf"=>(200,new JsonObject{["value"]=new JsonArray()}),
                _=>(400,Error("Unknown"))
            };
        }
        if(Regex.Match(path,@"issuerAssignedId eq '((?:[^']|'')*)' and i/issuer eq '([^']*)'") is {Success:true} way)
            return(200,new JsonObject{["value"]=List([owners.TryGetValue(way.Groups[2].Value+"|"+way.Groups[1].Value.Replace("''","'"),out var id)?users[id]:null])});
        if(Regex.Match(path,@"\$filter=mail eq '((?:[^']|'')*)'") is {Success:true} address)
            return(200,new JsonObject{["value"]=List([mails.TryGetValue(address.Groups[1].Value.Replace("''","'"),out var id)?users[id]:null])});
        if(path.StartsWith("identity/") && path.Contains("identityProviders"))
            return(200,new JsonObject{["value"]=new JsonArray(new JsonObject{["id"]=Codes?"EmailOtpSignup-OAUTH":"EmailPassword-OAUTH",["@odata.type"]="#microsoft.graph.builtInIdentityProvider",["identityProviderType"]=Codes?"EmailOTP":"EmailPassword"})});
        if(path.Contains("$count=true"))return(200,new JsonObject{["@odata.count"]=users.Count,["value"]=new JsonArray()});
        if(path.StartsWith("users?$select="))
        {
            Pages++;
            int skip=Regex.Match(path,@"\$skiptoken=(\d+)") is {Success:true} from?int.Parse(from.Groups[1].Value):0;
            var page=new JsonObject{["value"]=new JsonArray([..users.Values.Skip(skip).Take(999).Select(Show)])};
            if(skip+999<users.Count)page["@odata.nextLink"]=$"https://graph.microsoft.com/v1.0/users?$select=id&$top=999&$skiptoken={skip+999}";
            return(200,page);
        }
        return(400,Error("Unknown",path));
    }
}
