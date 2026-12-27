using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Identity.Client;

namespace Eeid;

public record Tenant(Guid Id, string Name, string Issuer);
public sealed class GraphError(int status, TimeSpan? wait = null, string request = "", string code = "", string said = "", string trace = "") : Exception
{
    // Enough to find the failing step. Never includes a token, what we sent or the tenant.
    public string Reason => string.Concat(new[] { code, said }.Where(t => t != "").Select(t => "  ·  " + t));
    public string Detail => request == "" ? "" : request + string.Concat(new[] { code, said, trace == "" ? "" : "Request ID " + trace }.Where(t => t != "").Select(t => "  ·  " + t));
    public int Status => status;
    public TimeSpan? Wait => wait;
}

// Stopped before the request left this computer. No directory change was possible.
internal sealed class NotSentException : OperationCanceledException;

// The account exists. Only its username could not be read back yet.
internal sealed class UsernamePendingError(Guid id) : Exception { public Guid Id => id; }

public interface IDirectory
{
    Task<Guid?> Find(string email, CancellationToken ct);
    Task<Guid?> Match(Person person, CancellationToken ct) => Find(person.Email,ct);
    Task<Guid> Create(Person person, CancellationToken ct);
}

public sealed partial class Graph(HttpClient http, Func<CancellationToken, Task<string>> token, Guid expected) : IDirectory
{
    // When a change was last sent, for the message after an unexpected error.
    internal static DateTimeOffset? LastChange { get; private set; }
    internal sealed class Watch() : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method != HttpMethod.Get) LastChange = DateTimeOffset.Now;
            return base.SendAsync(request, ct);
        }
    }

    static readonly HttpClient Client = new(new Watch())
        { Timeout = TimeSpan.FromSeconds(45) };
    static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public Tenant Tenant { get; private set; } = null!;
    internal Guid ConnectedClient {get;init;}
    // Who signed in. The ID is Entra's own for this person in this tenant.
    internal (string Id,string Name) Person {get;init;}
    // A token for a PowerShell tab. It ends by itself after about an hour. The sign-in stays in this app.
    internal Func<string[],bool,CancellationToken,Task<ShellAnswer>>? Share {get;set;}

    Func<string[], CancellationToken, Task>? authorize;

    // Delegated permissions Entra has reported in this session's tokens. Null when unknown, so nothing is called missing.
    IReadOnlySet<string>? granted;
    internal Func<string[],CancellationToken,Task<IEnumerable<string>>>? Request {get;set;}
    internal void Learn(IEnumerable<string> scopes)=>
        granted=(granted??new HashSet<string>()).Concat(scopes.Select(s=>s[(s.LastIndexOf('/')+1)..])).ToHashSet(StringComparer.OrdinalIgnoreCase);
    internal string[] Missing(IEnumerable<string> scopes)=>granted is {} known?scopes.Where(s=>!known.Contains(s)).Distinct().ToArray():[];
    // True only when Entra said so. Unknown is not enough for a request nobody asked for.
    internal bool Known(params string[] any)=>granted is {} known && any.Any(known.Contains);
    internal async Task Grant(string[] scopes,CancellationToken ct)
    {
        if(Request!=null)Learn(await Request(scopes,ct));
    }

    public async Task AuthorizeUpdates(bool extensions, bool apply, CancellationToken ct,bool username=false)
    {
        var required = new List<string> { "Organization.Read.All", apply ? "User.ReadUpdate.All" : "User.Read.All" };
        if(username && apply)required=["Organization.Read.All","User.Read.All","User.ManageIdentities.All"];
        if (extensions) required.Add("Application.Read.All");
        if (authorize != null) await authorize(required.ToArray(), ct);
        await VerifyTenant(ct);
    }

    internal async Task ProvisioningAccess(Goal mode, bool apply, CancellationToken ct, UpdateField[]? more = null)
    {
        var tool = ScriptExport.For(mode);
        List<string> scopes = ["Organization.Read.All", ..tool.ReadScopes];
        if (apply && mode == Goal.Provision) scopes.Add("User.Create");
        bool custom=more?.Any(f=>f.Extension)==true;
        if(custom)scopes.Add("Application.Read.All");
        if (authorize != null) await authorize(scopes.ToArray(),ct);
        await VerifyTenant(ct);
        if(custom)await VerifyFields(more!,ct);
    }

    // Tells the window which page someone has to finish in the browser, and nothing when that is done. Called from any thread.
    internal static Action<Uri?>? Browser {get;set;}

    internal static bool OpenPage(Uri page)
    {
        try{using var browser=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page.AbsoluteUri){UseShellExecute=true});return true;}
        catch(Exception error) when(error is System.ComponentModel.Win32Exception or System.IO.FileNotFoundException or InvalidOperationException){return false;}
    }

    internal static async Task<AuthenticationResult> InBrowser(AcquireTokenInteractiveParameterBuilder request,CancellationToken ct)
    {
        // The window gets the page first. Then it can still offer the link when no browser opens.
        var options=new SystemWebViewOptions{OpenBrowserAsync=page=>{Browser?.Invoke(page);OpenPage(page);return Task.CompletedTask;}};
        try{return await request.WithUseEmbeddedWebView(false).WithSystemWebViewOptions(options).ExecuteAsync(ct);}
        finally{Browser?.Invoke(null);}
    }

    public static async Task<Graph> Connect(Guid tenant, Guid client, CancellationToken ct)
    {
        var app = PublicClientApplicationBuilder.Create(client.ToString())
            .WithAuthority($"https://login.microsoftonline.com/{tenant}").WithRedirectUri("http://localhost").Build();
        string[] scopes = ["Organization.Read.All"];
        Graph? current = null;
        var login = await InBrowser(app.AcquireTokenInteractive(scopes).WithPrompt(Prompt.SelectAccount),ct);
        void Verify(AuthenticationResult auth)
        {
            if (!Guid.TryParse(auth.TenantId, out var id) || id != tenant)
                throw new GraphError(403);
            current?.Learn(auth.Scopes);
        }
        Verify(login);
        var account = login.Account;
        async Task<string> Access(CancellationToken cancel)
        {
            var auth = await app.AcquireTokenSilent(scopes, account).ExecuteAsync(cancel);
            Verify(auth);
            return auth.AccessToken;
        }
        var graph = new Graph(Client, Access, tenant){ConnectedClient=client,Person=(account.HomeAccountId.Identifier,account.Username)};
        current = graph;
        graph.Learn(login.Scopes);
        graph.inventoryToken = async (scope,cancel) =>
        {
            var auth = await app.AcquireTokenSilent(new[]{scope},account).ExecuteAsync(cancel);
            Verify(auth);
            if (auth.Account.HomeAccountId.Identifier != account.HomeAccountId.Identifier) throw new GraphError(403);
            return auth.AccessToken;
        };
        async Task<AuthenticationResult> Consent(string[] required, CancellationToken cancel, bool shown=true)
        {
            AuthenticationResult auth;
            try { auth = await app.AcquireTokenSilent(required, account).ExecuteAsync(cancel); }
            catch (MsalUiRequiredException)
            {
                // A PowerShell tab asks on its own, next to whatever the window is doing.
                var request = app.AcquireTokenInteractive(required).WithAccount(account);
                auth = await (shown ? InBrowser(request, cancel) : request.ExecuteAsync(cancel));
            }
            Verify(auth);
            if (auth.Account.HomeAccountId.Identifier != account.HomeAccountId.Identifier) throw new GraphError(403);
            return auth;
        }
        graph.authorize = async (required, cancel) => { await Consent(required, cancel); scopes = required; };
        graph.Request = async (required, cancel) => (await Consent(required, cancel)).Scopes;
        graph.Share = async (required, browser, cancel) =>
        {
            AuthenticationResult auth;
            try
            {
                auth = browser ? await Consent(required, cancel, false) : await app.AcquireTokenSilent(required, account).ExecuteAsync(cancel);
                // A token that is about to end would only be asked for again.
                if (auth.ExpiresOn < DateTimeOffset.UtcNow.AddMinutes(10))
                    auth = await app.AcquireTokenSilent(required, account).WithForceRefresh(true).ExecuteAsync(cancel);
                Verify(auth);
            }
            catch (MsalUiRequiredException) { return new(0, Error: "The app registration doesn’t have the access this needs: " + string.Join(", ", required)); }
            catch (MsalException) { return new(0, Error: "Sign-in didn’t finish."); }
            catch (GraphError) { return new(0, Error: "That sign-in is for another account or tenant."); }
            return new(0, auth.AccessToken, auth.ExpiresOn);
        };
        await graph.VerifyTenant(ct);
        return graph;
    }

    async Task<JsonElement> Send(string path, CancellationToken ct, object? body = null, HttpMethod? method = null, bool beta=false, string? locale=null)
    {
        using var request = new HttpRequestMessage(method ?? (body == null ? HttpMethod.Get : HttpMethod.Post),
            "https://graph.microsoft.com/" + (beta ? "beta/" : "v1.0/") + path);
        if (path.Contains("$count=true",StringComparison.Ordinal))
            request.Headers.TryAddWithoutValidation("ConsistencyLevel","eventual");
        bool write = request.Method != HttpMethod.Get;
        try
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token(ct));
            ct.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (write && ct.IsCancellationRequested) { throw new NotSentException(); }
        // Stop prevents new writes. Once sent, wait for the answer so the outcome and object ID are not lost.
        if (write) ct = CancellationToken.None;
        // Graph finds the branding object by this header. 0 is the default branding.
        if (path.EndsWith("/branding", StringComparison.Ordinal)) locale = "0";
        if (locale != null) request.Headers.TryAddWithoutValidation("Accept-Language", locale);
        if (body != null) request.Content = JsonContent.Create(body, options: Options);
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode) throw await Refusal(request, response, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NoContent && method != null) return default;
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    // What Graph said about a failed request, with the tenant ID removed.
    async Task<GraphError> Refusal(HttpRequestMessage request, HttpResponseMessage response, CancellationToken ct)
    {
        var retry = response.Headers.RetryAfter;
        string code = "", said = "", trace = response.Headers.TryGetValues("request-id", out var ids) && Guid.TryParse(ids.FirstOrDefault(), out var id) ? id.ToString() : "";
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (problem.RootElement.GetProperty("error").GetProperty("code").GetString() is { Length: > 0 and < 80 } text &&
                text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-')) code = text;
            if (problem.RootElement.GetProperty("error").TryGetProperty("message", out var words) && words.GetString() is { } sentence)
            {
                said = string.Concat(sentence.Replace(expected.ToString(), "(tenant)", StringComparison.OrdinalIgnoreCase).Select(c => char.IsControl(c) ? ' ' : c)).Trim();
                if (said.Length > 300) said = said[..300] + "…";
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or HttpRequestException) { }
        string shown = request.RequestUri!.AbsolutePath.Split('/', 3)[^1];
        if (shown.StartsWith("organization/") && shown.Split('/', 3) is [_, _, var rest]) shown = rest;
        return new GraphError((int)response.StatusCode, retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow), $"{request.Method} {shown}", code, said, trace);
    }

    internal Task<JsonElement> Profile(Guid id, IEnumerable<string> fields, CancellationToken ct) =>
        Send($"users/{id}?$select=id,{string.Join(",", fields)}", ct);

    internal Task Patch(Guid id, Dictionary<string,object> changes, CancellationToken ct) =>
        Send($"users/{id}", ct, changes, HttpMethod.Patch);

    internal async Task<UpdateField[]> Extensions(Guid appId, CancellationToken ct)
    {
        List<UpdateField> fields=[];
        await foreach(var d in Pages($"applications(appId='{appId}')/extensionProperties",ct))
        {
            if(!d.GetProperty("targetObjects").EnumerateArray().Any(t=>t.GetString()=="User") ||
                d.TryGetProperty("isSyncedFromOnPremises",out var synced) && synced.ValueKind==JsonValueKind.True ||
                d.TryGetProperty("isMultiValued",out var multi) && multi.ValueKind==JsonValueKind.True) continue;
            var field=new UpdateField(-1,d.GetProperty("name").GetString()!,d.GetProperty("dataType").GetString()!);
            if(field.Extension && field.Supported && field.AppId==appId) fields.Add(field);
        }
        if(fields.DistinctBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).Count()!=fields.Count)
            throw new System.IO.InvalidDataException("Conflicting extension definitions.");
        return fields.OrderBy(f=>f.Name).ToArray();
    }

    internal Task VerifyExtensions(UpdateMap map, CancellationToken ct) => VerifyFields(map.Fields,ct);

    internal async Task VerifyFields(UpdateField[] fields, CancellationToken ct)
    {
        foreach (var group in fields.Where(f => f.Extension).GroupBy(f => f.AppId))
        {
            var definitions = await Extensions(group.Key, ct);
            foreach (var field in group)
            {
                if (!definitions.Contains(field with { Column = -1 }))
                    throw new System.IO.InvalidDataException($"Check user extension name and type for column {field.Column + 1}. Only cloud, single-value fields are supported.");
            }
        }
    }

    public async Task VerifyTenant(CancellationToken ct)
    {
        var data = await Send("organization?$select=id,displayName,tenantType,verifiedDomains", ct);
        var org = data.GetProperty("value").EnumerateArray().Single();
        var domain = org.GetProperty("verifiedDomains").EnumerateArray()
            .Single(d => d.GetProperty("isDefault").GetBoolean()).GetProperty("name").GetString();
        var name = org.GetProperty("displayName").GetString();
        if (org.GetProperty("id").GetGuid() != expected || org.GetProperty("tenantType").GetString() != "CIAM" ||
            string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(domain) ||
            (Tenant != null && Tenant != new Tenant(expected, name, domain)))
            throw new GraphError(403);
        Tenant = new(expected, name, domain);
        Domains = org.GetProperty("verifiedDomains").EnumerateArray()
            .Select(d=>d.GetProperty("name").GetString()!).OrderBy(n=>n).ToArray();
        var initial=org.GetProperty("verifiedDomains").EnumerateArray()
            .Where(d=>d.TryGetProperty("isInitial",out var flag) && flag.ValueKind==JsonValueKind.True)
            .Select(d=>d.GetProperty("name").GetString()!).ToArray();
        signInDomains=initial.Length==0?Domains:initial;
    }

    public async Task<FlowCheck> InspectFlow(Guid flow, Goal goal, CancellationToken ct)
    {
        List<SignInProvider> linked=[];
        await foreach(var p in Pages(FlowProviders(flow),ct))linked.Add(SignInProvider.Read(p));
        var local=linked.Where(p=>p.Kind is SignInKind.Password or SignInKind.EmailOtp).ToArray();
        if(local.Length!=1 || local[0].Id=="")return new(flow,goal,false,false);
        var selected=local[0];
        List<SignInProvider> configured=[];
        await foreach(var p in Pages(ProviderRoot,ct))configured.Add(SignInProvider.Read(p));
        if(configured.Count(p=>p.Id==selected.Id)!=1 || !configured.Any(p=>p.Id==selected.Id && p.Kind==selected.Kind))
            return new(flow,goal,false,false);
        return new(flow,goal,selected.Kind==SignInKind.EmailOtp,selected.Kind==SignInKind.Password);
    }

    internal async Task<(string? Issue,bool SameId)> CheckSource(Person person,Goal goal,CancellationToken ct)
    {
        var user=await Profile(person.SourceObjectId!.Value,
            ["identities","accountEnabled","userType","onPremisesSyncEnabled","mail","userPrincipalName","creationType"],ct);
        return (SourceIssue(user,person,goal,Tenant.Issuer),KeepsId(user,goal));
    }

    // Entra can add a password sign-in only to an account that already has one. Everyone else gets a new account.
    internal static bool KeepsId(JsonElement user,Goal goal)=>goal==Goal.ToOtp ||
        user.GetProperty("identities").EnumerateArray().Any(i=>i.GetProperty("signInType").GetString() is "emailAddress" or "userName");

    internal static string? SourceIssue(JsonElement user,Person person,Goal goal,string domain)
    {
        static string? Field(JsonElement obj,string name)=>obj.TryGetProperty(name,out var field)?field.GetString():null;
        static bool Same(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);
        if(user.GetProperty("id").GetGuid()!=person.SourceObjectId || !user.GetProperty("accountEnabled").GetBoolean() ||
            Field(user,"userType")!="Member" || Field(user,"creationType") is "Invitation" or "EmailVerified" ||
            user.TryGetProperty("onPremisesSyncEnabled",out var sync) && sync.ValueKind==JsonValueKind.True)
            return "Requires an enabled cloud customer account";
        var ids=user.GetProperty("identities").EnumerateArray().ToArray();
        string? upn=Field(user,"userPrincipalName"),mail=Field(user,"mail");
        bool replace=goal==Goal.ToPassword;
        int Count(string type)=>ids.Count(i=>Field(i,"signInType")==type);
        if(!replace && Count("userName")>0)return "Has a username. Change this person by hand";
        // Someone with an email code and a password sign-in for the same address can be changed in place.
        int extra=replace?Count("emailAddress")+Count("userName"):0;
        if(ids.Length!=2+extra || extra>0 && (Count("emailAddress")>1 || Count("userName")>1 ||
                ids.Any(i=>Field(i,"signInType")=="emailAddress" && !Same(Field(i,"issuerAssignedId"),person.Email))) || string.IsNullOrEmpty(upn) ||
           ids.Count(i=>Field(i,"signInType")=="userPrincipalName" && Same(Field(i,"issuer"),domain) &&
               Same(Field(i,"issuerAssignedId"),upn))!=1)return "Review extra or unexpected identities";
        if(!string.IsNullOrEmpty(mail) && !Same(mail,person.Email))return "Contact email differs from sign-in email";
        return ids.Any(i=>Field(i,"signInType")==(replace?"federated":"emailAddress") &&
            Same(Field(i,"issuer"),replace?"mail":domain) && Same(Field(i,"issuerAssignedId"),person.Email))
            ? null : replace?"Requires an existing mail issuer identity":"Requires a local email identity";
    }

    public Task<Guid?> Find(string email, CancellationToken ct) => Lookup(email,Tenant.Issuer,ct);

    // Password and email code customers keep the same address in different places.
    internal async Task<Guid?> FindEmail(string email,CancellationToken ct)
    {
        var local=await Find(email,ct);
        var otp=await Lookup(email,"mail",ct);
        return local!=null && otp!=null && local!=otp?throw new GraphError(409):local??otp;
    }

    public async Task<Guid?> Match(Person person,CancellationToken ct)
    {
        var local=await Find(person.Email,ct);
        var otp=await Lookup(person.Email,"mail",ct);
        if(person.Username is {} username && await UsernameOwner(username,ct) is Guid holder && holder!=local)throw new GraphError(409);
        if (local!=null && otp!=null && local!=otp) throw new GraphError(409);
        if (person.AccountType=="Existing") return local ?? otp;
        if (local!=null || otp!=null) return local ?? otp;
        if (person.AccountType=="Federated" &&
            await Lookup(person.SourceObjectId.ToString()!,person.Issuer(Tenant),ct) is Guid linked) return linked;
        return await OneUser($"mail eq '{person.Email.Replace("'","''")}'",ct);
    }

    Task<Guid?> Lookup(string email,string issuer,CancellationToken ct)
    {
        static string Quote(string value) => value.Replace("'", "''");
        return OneUser($"identities/any(i:i/issuerAssignedId eq '{Quote(email)}' and i/issuer eq '{Quote(issuer)}')",ct);
    }

    async Task<Guid?> OneUser(string filter,CancellationToken ct)
    {
        var data = await Send("users?$select=id&$filter=" + Uri.EscapeDataString(filter), ct);
        var matches = data.GetProperty("value");
        if (matches.GetArrayLength() > 1 || data.TryGetProperty("@odata.nextLink", out _))
            throw new GraphError(409);
        return matches.GetArrayLength() == 0 ? null : matches[0].GetProperty("id").GetGuid();
    }

    // Names and other details are the same for every kind of account.
    static Dictionary<string,object?> Account(Person p)
    {
        Dictionary<string,object?> body=new(){["accountEnabled"]=true,["displayName"]=p.DisplayName};
        // Blank names are left out. A dictionary would send them as null.
        if(p.GivenName!=null)body["givenName"]=p.GivenName;
        if(p.Surname!=null)body["surname"]=p.Surname;
        foreach(var (name,value) in p.More??[])body.Add(name,value);
        return body;
    }

    public async Task<Guid> Create(Person p, CancellationToken ct)
    {
        if (p.AccountType!="Password")
        {
            var identity = new { signInType="federated", issuer=p.Issuer(Tenant),
                issuerAssignedId=p.AccountType=="EmailOTP" ? p.Email : p.SourceObjectId.ToString() };
            var account=Account(p);
            account["mail"]=p.Email;
            account["identities"]=new[]{identity};
            var created=await Send("users",ct,account);
            return created.GetProperty("id").GetGuid();
        }
        // Entra needs a password. This one is random and never stored: customers set their own with Forgot password.
        string password;
        do { password=RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!_%",24); }
        while(!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit) || !password.Any(c=>"!_%".Contains(c)));
        var identities=new List<object>{new { signInType="emailAddress",issuer=Tenant.Issuer,issuerAssignedId=p.Email }};
        if(p.Username is {} alias)
        {
            if(!Username.Valid(alias))throw new System.IO.InvalidDataException();
            identities.Add(new{signInType="userName",issuer=Tenant.Issuer,issuerAssignedId=alias});
        }
        var body=Account(p);
        body["identities"]=identities;
        body["passwordPolicies"]="DisablePasswordExpiration";
        body["passwordProfile"]=new{forceChangePasswordNextSignIn=false,password};
        var result = await Send("users", ct, body);
        var id=result.GetProperty("id").GetGuid();
        if (id==Guid.Empty) throw new InvalidOperationException();
        if(p.Username is {} assigned && !await HasUsername(id,assigned,ct)) throw new UsernamePendingError(id);
        return id;
    }

    internal Func<TimeSpan,CancellationToken,Task> Pause {get;init;}=Task.Delay;

    // Read the new object directly. Identity searches use an index that can lag behind the write.
    internal async Task<bool> HasUsername(Guid id,string name,CancellationToken ct,StringComparison match=StringComparison.OrdinalIgnoreCase)
    {
        foreach(var seconds in new[]{1,2,4,0})
        {
            try
            {
                var user=await Profile(id,["identities"],ct);
                if(user.GetProperty("id").GetGuid()==id && user.GetProperty("identities").EnumerateArray().Any(i=>
                    i.GetProperty("signInType").GetString()=="userName" && i.GetProperty("issuer").GetString()==Tenant.Issuer &&
                    string.Equals(i.GetProperty("issuerAssignedId").GetString(),name,match)))return true;
            }
            catch(Exception) when(!ct.IsCancellationRequested){}
            catch(Exception){return false;}
            if(seconds==0)break;
            try{await Pause(TimeSpan.FromSeconds(seconds),ct);}
            catch(OperationCanceledException){return false;}
        }
        return false;
    }
}
