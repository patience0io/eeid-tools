using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Eeid;

sealed class ReportChecks : HttpMessageHandler
{
    readonly Guid tenant=Guid.NewGuid(),user=Guid.NewGuid(),app=Guid.NewGuid();
    bool enabled,change;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        HttpResponseMessage Page(object data)=>new(){Content=JsonContent.Create(data)};
        var url=request.RequestUri!;
        if (url.AbsolutePath.EndsWith("/organization"))
            return Page(new {value=new[]{new {id=tenant,displayName="Demo",tenantType="CIAM",verifiedDomains=new[]{new {name="example.org",isDefault=true}}}}});
        if(request.Method==HttpMethod.Post)
        {
            var data=JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
            enabled=data.GetProperty("accountEnabled").GetBoolean();
            change=data.GetProperty("passwordProfile").GetProperty("forceChangePasswordNextSignIn").GetBoolean();
            return Page(new {id=user});
        }
        if (url.AbsolutePath.EndsWith("/signIns"))
        {
            var now=DateTimeOffset.UtcNow;
            object Event(int code,int hours,Guid target)=>new {id=Guid.NewGuid(),userId=user,appId=target,status=new {errorCode=code},
                userDisplayName="Demo",createdDateTime=now.AddHours(-hours)};
            var duplicate=Event(0,1,app);
            return Page(new {value=new[]{duplicate,duplicate,Event(0,5,app),Event(0,2,tenant),Event(1,3,app),Event(0,800,app)}});
        }
        if (url.AbsolutePath.EndsWith("/members")) return Page(new {value=new[]{new Dictionary<string,string>{
            ["id"]=user.ToString(),["@odata.type"]="#microsoft.graph.group"}}});
        if (url.Query.Contains("next")) return Page(new {value=new[]{new {id=app,displayName="Another"}}});
        return Page(new Dictionary<string,object> {
            ["value"]=new[]{new {id=user,displayName="=demo, \"x\""}},
            ["@odata.nextLink"]="https://graph.microsoft.com/v1.0/users?next=1"});
    }

    internal static async Task Run(Action<bool,string> check)
    {
        var fake=new ReportChecks();
        using var http=new HttpClient(fake);
        var graph=new Graph(http,_=>Task.FromResult("fake"),fake.tenant);
        var users=await graph.Report(Goal.TenantUsers,null,7,_=>{},default);
        using var csv=new StringWriter();
        users.Write(csv);
        check(users.Rows.Length==2 && csv.ToString().Contains("\"'=demo, \"\"x\"\"\""),"Paged tenant report and CSV escaping");
        var signIns=await graph.Report(Goal.AppSignIns,fake.app,7,_=>{},default);
        check(signIns.Rows.Single().Successes==2,"Distinct successful sign-ins scoped to application and time");
        var person=new Person(1,"sample@example.org","Demo",null,null);
        await graph.Create(person,default);
        check(fake.enabled && !fake.change,"A new password account is on and isn't asked to change a password nobody knows");
        check(Graph.MethodState(JsonSerializer.SerializeToElement(new {state="enabled",includeTargets=new[]{new{id="all_users"}},excludeTargets=Array.Empty<string>()}))=="enabled for all" &&
            Graph.MethodState(JsonSerializer.SerializeToElement(new{state="disabled"}))=="disabled" &&
            Graph.MethodState(JsonSerializer.SerializeToElement(new{state="enabled"})).Contains("targeting"),"Recovery review respects missing group targets");
    }
}
