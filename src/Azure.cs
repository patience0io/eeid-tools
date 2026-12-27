using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

internal sealed class AzureError(int status,string code,string said):Exception(said)
{
    internal int Status=>status;
    internal string Code=>code;
}

internal sealed record AzureName(string Id,string Name);
internal sealed record AzureAccount(string Name,string Group,string Region);

// The Automation account a job runs in. The Azure tenant is never the external tenant.
internal sealed record AzurePlace(Guid Tenant,string TenantName,Guid Subscription,string SubscriptionName,string Group,string Account,string Region)
{
    internal const string AccountRule=@"\A[A-Za-z][A-Za-z0-9-]{4,48}[A-Za-z0-9]\z";
    internal string? Issue(Guid external)=>Tenant==Guid.Empty || Subscription==Guid.Empty?"Choose a subscription":Tenant==external?"Use the workforce tenant, not this external one":
        // An existing group can have dots and brackets in its name.
        !Regex.IsMatch(Group,@"\A[\w().-]{1,90}\z") || Group.EndsWith('.')?"Use letters, digits and hyphens for the resource group":
        !Regex.IsMatch(Account,AccountRule)?"Use 6 to 50 letters, digits or hyphens for the account":!Regex.IsMatch(Region,@"\A[a-z0-9]{2,48}\z")?"Choose a region":null;
    internal string GroupPath=>$"/subscriptions/{Subscription}/resourceGroups/{Group}";
    internal string Path=>GroupPath+"/providers/Microsoft.Automation/automationAccounts/"+Account;
    internal string Page(string? book=null)=>$"https://portal.azure.com/#@{Tenant}/resource{Path}"+(book==null?"/overview":$"/runbooks/{book}/overview");
}

// Azure's own interface. Only this address is ever called, and the token never goes anywhere else.
internal sealed class Azure(HttpClient http,Func<Guid,CancellationToken,Task<string>> token)
{
    internal const string Root="https://management.azure.com",Version="2024-10-23";
    internal static readonly HttpClient Client=new(new Graph.Watch()){Timeout=TimeSpan.FromSeconds(60)};
    // Azure finishes some things after it has answered.
    internal TimeSpan Pace {get;init;}=TimeSpan.FromSeconds(4);

    // Null only when it doesn't exist and that is fine.
    internal async Task<JsonElement?> Send(Guid tenant,HttpMethod method,string path,CancellationToken ct,object? body=null,string? text=null,string version=Version,bool optional=false,bool fresh=false)
    {
        for(int attempt=1;;attempt++)
        {
            using var response=await Reply(tenant,method,path,version,body,text,fresh,ct);
            if(optional && response.StatusCode==HttpStatusCode.NotFound)return null;
            if(response.IsSuccessStatusCode)
            {
                var said=await response.Content.ReadAsStringAsync(CancellationToken.None);
                try{return said==""?default(JsonElement):JsonSerializer.Deserialize<JsonElement>(said);}
                catch(JsonException){return default(JsonElement);}
            }
            if(attempt<4 && (response.StatusCode==HttpStatusCode.TooManyRequests || (int)response.StatusCode>=500 && method!=HttpMethod.Post))
            {
                var wait=response.Headers.RetryAfter?.Delta??Pace*attempt;
                await Task.Delay(wait>TimeSpan.FromMinutes(1)?TimeSpan.FromMinutes(1):wait,ct);
                continue;
            }
            throw await Refusal(response);
        }
    }

    internal async Task<string?> Text(Guid tenant,string path,CancellationToken ct)
    {
        using var response=await Reply(tenant,HttpMethod.Get,path,Version,null,null,false,ct);
        if(response.StatusCode==HttpStatusCode.NotFound)return null;
        return response.IsSuccessStatusCode?await response.Content.ReadAsStringAsync(ct):throw await Refusal(response);
    }

    async Task<HttpResponseMessage> Reply(Guid tenant,HttpMethod method,string path,string version,object? body,string? text,bool fresh,CancellationToken ct)
    {
        string url=path.StartsWith(Root+"/",StringComparison.Ordinal)?path:path.StartsWith('/')?$"{Root}{path}{(path.Contains('?')?'&':'?')}api-version={version}":throw new InvalidDataException("Azure sent an unexpected address.");
        using var request=new HttpRequestMessage(method,url);
        request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await token(tenant,ct));
        // Creates, but never replaces something that appeared in the meantime.
        if(fresh)request.Headers.TryAddWithoutValidation("If-None-Match","*");
        if(text!=null)request.Content=new StringContent(text,new UTF8Encoding(false),"text/plain");
        else if(body!=null)request.Content=JsonContent.Create(body);
        ct.ThrowIfCancellationRequested();
        // Once a change is sent, wait for the answer.
        return await http.SendAsync(request,method==HttpMethod.Get?ct:CancellationToken.None);
    }

    static async Task<AzureError> Refusal(HttpResponseMessage response)
    {
        string code="",said="";
        try
        {
            var problem=JsonSerializer.Deserialize<JsonElement>(await response.Content.ReadAsStringAsync());
            if(problem.TryGetProperty("error",out var inner))problem=inner;
            code=Read(problem,"code");
            said=Read(problem,"message");
        }
        catch(Exception error) when(error is JsonException or InvalidOperationException or HttpRequestException){ /* The number has to do. */ }
        int status=(int)response.StatusCode;
        said=string.Concat(said.Select(c=>char.IsControl(c)?' ':c)).Trim();
        if(said.Length>300)said=said[..300]+"…";
        return new(status,code,status==403?"Your Azure account isn’t allowed to do this. It needs the Contributor role here, or Automation Contributor for an account that already exists.":
            said==""?$"Azure answered with error {status}.":$"Azure says: {said}");
    }

    internal static string Read(JsonElement item,params string[] path)
    {
        foreach(var name in path)
            if(item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty(name,out item))return "";
        return item.ValueKind switch{JsonValueKind.String=>item.GetString()??"",JsonValueKind.Null or JsonValueKind.Undefined=>"",_=>item.ToString()};
    }

    internal static DateTimeOffset? Time(JsonElement item,params string[] path)=>DateTimeOffset.TryParse(Read(item,path),System.Globalization.CultureInfo.InvariantCulture,out var time)?time:null;

    internal async IAsyncEnumerable<JsonElement> List(Guid tenant,string path,[EnumeratorCancellation] CancellationToken ct,string version=Version,int pages=50)
    {
        HashSet<string> seen=[];
        for(string next=path;next!="" && seen.Count<pages;)
        {
            if(!seen.Add(next))throw new InvalidDataException("Azure repeated a page.");
            var page=(await Send(tenant,HttpMethod.Get,next,ct,version:version))!.Value;
            if(page.ValueKind!=JsonValueKind.Object || !page.TryGetProperty("value",out var rows))throw new InvalidDataException("Azure sent an incomplete list.");
            foreach(var row in rows.EnumerateArray())yield return row;
            next=Read(page,"nextLink");
        }
    }

    // ---- What someone can choose from ----

    internal async Task<AzureName[]> Tenants(Guid home,CancellationToken ct)
    {
        List<AzureName> found=[];
        await foreach(var item in List(home,"/tenants",ct,"2022-12-01"))
            found.Add(new(Read(item,"tenantId"),Read(item,"displayName") is {Length:>0} name?name:Read(item,"defaultDomain") is {Length:>0} domain?domain:Read(item,"tenantId")));
        return [..found.OrderBy(t=>t.Name)];
    }

    internal async Task<AzureName[]> Subscriptions(Guid tenant,CancellationToken ct)
    {
        List<AzureName> found=[];
        await foreach(var item in List(tenant,"/subscriptions",ct,"2022-12-01"))
            if(Read(item,"state")=="Enabled" && Guid.TryParse(Read(item,"tenantId"),out var owner) && owner==tenant)found.Add(new(Read(item,"subscriptionId"),Read(item,"displayName")));
        return [..found.OrderBy(s=>s.Name)];
    }

    static string Code(string region)=>region.Replace(" ","").ToLowerInvariant();

    internal async Task<AzureAccount[]> Accounts(Guid tenant,Guid subscription,CancellationToken ct)
    {
        List<AzureAccount> found=[];
        await foreach(var item in List(tenant,$"/subscriptions/{subscription}/providers/Microsoft.Automation/automationAccounts",ct))
            if(Regex.Match(Read(item,"id"),"/resourceGroups/([^/]+)/",RegexOptions.IgnoreCase) is {Success:true} group)
                found.Add(new(Read(item,"name"),group.Groups[1].Value,Code(Read(item,"location"))));
        return [..found.OrderBy(a=>a.Name)];
    }

    internal async Task<string[]> ResourceGroups(Guid tenant,Guid subscription,CancellationToken ct)
    {
        List<string> found=[];
        await foreach(var item in List(tenant,$"/subscriptions/{subscription}/resourcegroups",ct,"2022-09-01"))found.Add(Read(item,"name"));
        return [..found.Order()];
    }

    // Whether the subscription is ready for Automation, and where it can run with PowerShell 7.4.
    internal async Task<(bool Ready,AzureName[] Regions)> Automation(Guid tenant,Guid subscription,CancellationToken ct)
    {
        var item=(await Send(tenant,HttpMethod.Get,$"/subscriptions/{subscription}/providers/Microsoft.Automation",ct,version:"2021-04-01"))!.Value;
        var regions=item.GetProperty("resourceTypes").EnumerateArray().Where(t=>Read(t,"resourceType").Equals("automationAccounts",StringComparison.OrdinalIgnoreCase))
            .SelectMany(t=>t.GetProperty("locations").EnumerateArray()).Select(l=>l.GetString()!).Where(l=>Code(l)!="brazilsoutheast").Select(l=>new AzureName(Code(l),l)).OrderBy(l=>l.Name);
        return (Read(item,"registrationState")=="Registered",[..regions]);
    }

    // What the person's roles are missing here. Null when Azure doesn't say, so nothing is claimed.
    internal async Task<string[]?> Lacks(Guid tenant,string scope,string[] wanted,CancellationToken ct)
    {
        try
        {
            List<(string[] Yes,string[] No)> roles=[];
            static string[] All(JsonElement role,string name)=>role.TryGetProperty(name,out var list)?[..list.EnumerateArray().Select(a=>a.GetString()??"")]:[];
            await foreach(var role in List(tenant,scope+"/providers/Microsoft.Authorization/permissions",ct,"2022-04-01"))roles.Add((All(role,"actions"),All(role,"notActions")));
            static bool Hit(string[] patterns,string action)=>patterns.Any(p=>Regex.IsMatch(action,"\\A"+Regex.Escape(p).Replace("\\*",".*")+"\\z",RegexOptions.IgnoreCase));
            return [..wanted.Where(action=>!roles.Any(r=>Hit(r.Yes,action) && !Hit(r.No,action)))];
        }
        catch(AzureError){return null;}
    }
}
