using System.Net.Http;
using System.Net.Http.Json;
using Eeid;

sealed class LookupChecks : HttpMessageHandler
{
    readonly Guid tenant=Guid.NewGuid(), app=Guid.NewGuid(), other=Guid.NewGuid(), managed=Guid.NewGuid();
    readonly Guid allowed=Guid.NewGuid(), dynamicGroup=Guid.NewGuid(), roleGroup=Guid.NewGuid();
    internal bool Denied;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if (request.Method!=HttpMethod.Get) throw new Exception("Unexpected write");
        var uri=request.RequestUri!;
        Task<HttpResponseMessage> Page(object data)=>Task.FromResult(new HttpResponseMessage {Content=JsonContent.Create(data)});
        if (uri.AbsolutePath.EndsWith("/organization"))
            return Page(new {value=new[]{new {id=tenant,displayName="Example",tenantType="CIAM",
                verifiedDomains=new[]{new {name="pilot.example",isDefault=true}}}}});
        if (uri.AbsolutePath.EndsWith("/servicePrincipals"))
            return Page(new {value=new[]{
                new {id=Guid.NewGuid(),appId=app,displayName="Customer Portal",servicePrincipalType="Application"},
                new {id=Guid.NewGuid(),appId=managed,displayName="Job",servicePrincipalType="ManagedIdentity"}
            }});
        if (uri.AbsolutePath.EndsWith("/identity/authenticationEventsFlows"))
        {
            object Flow(Guid id,string type="externalUsersSelfServiceSignUpEventsFlow")=>new Dictionary<string,object>{
                ["id"]=id,["displayName"]="Customer signup",["@odata.type"]="#microsoft.graph."+type
            };
            return Page(new {value=new[]{Flow(app),Flow(other),Flow(managed,"authenticationEventsFlow")}});
        }
        if (uri.AbsolutePath.EndsWith("/applications"))
        {
            if (Denied) return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
            return Page(new {value=new[]{
                new {id=Guid.NewGuid(),appId=app,displayName="B2C Website"},
                new {id=Guid.NewGuid(),appId=other,displayName="Customer Portal"}
            }});
        }
        if (!uri.AbsolutePath.EndsWith("/groups")) throw new Exception("Wrong lookup endpoint");
        object Group(Guid id,bool role=false,params string[] types)=>new {
            id,displayName="Support",groupTypes=types,mailEnabled=false,securityEnabled=true,
            onPremisesSyncEnabled=(bool?)null,isAssignableToRole=role
        };
        if (uri.Query.Contains("next")) return Page(new {value=new[]{Group(allowed)}});
        return Page(new Dictionary<string,object> {
            ["value"]=new[]{Group(dynamicGroup,false,"DynamicMembership"),Group(roleGroup,true)},
            ["@odata.nextLink"]="https://graph.microsoft.com/v1.0/groups?next=1"
        });
    }

    internal static async Task Run(Action<bool,string> check)
    {
        var fake=new LookupChecks();
        using var http=new HttpClient(fake);
        var graph=new Graph(http,_=>Task.FromResult("fake"),fake.tenant);
        var flows=await graph.LookupTargets(LookupKind.UserFlows,_=>{},default);
        check(Graph.LookupScope(LookupKind.UserFlows)=="EventListener.Read.All" && flows.Length==2 &&
              flows.All(f=>f.Matches("SIGN") && f.Id!=fake.managed),"Flow lookup keeps only external sign-up flows");
        var security=await graph.LookupTargets(LookupKind.SecurityGroups,_=>{},default);
        check(security.Single().Id==fake.allowed,"Group changes exclude dynamic and role-assignable results");
        var apps=await graph.LookupTargets(LookupKind.Applications,_=>{},default);
        check(apps.Length==2 && apps.Single(a=>a.Matches("Website")).Id==fake.app &&
              apps.Single(a=>a.Matches(fake.other.ToString())).Id==fake.other,
              "Application lookup merges aliases by client ID, excluding managed identities");
        var script=ScriptExport.Build(Goal.AppSignIns,fake.tenant,reportId:apps.Single(a=>a.Id==fake.app).Id);
        check(script.Contains("$ReportId='"+fake.app+"'") && !script.Contains("Customer Portal"),"Report export carries selected client ID only");
        fake.Denied=true;
        try { await graph.LookupTargets(LookupKind.Applications,_=>{},default); throw new Exception("Partial application results"); }
        catch (GraphError error) when (error.Status==403) { check(true,"Denied lookup discards partial results"); }
    }
}
