using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Eeid;

internal sealed class AccessChecks:HttpMessageHandler
{
    static readonly Guid tenant=Guid.Parse("11111111-1111-1111-1111-111111111111"),client=Guid.Parse("33333333-3333-3333-3333-333333333333"),
        sp=Guid.Parse("44444444-4444-4444-4444-444444444444"),group=Guid.Parse("55555555-5555-5555-5555-555555555555"),
        role=Guid.Parse("66666666-6666-6666-6666-666666666666");
    static readonly Guid desktop=Guid.Parse("22222222-2222-2222-2222-222222222222");
    bool required,drift,protectedGroup,shared,off;
    readonly List<(HttpMethod method,string path,string payload)> writes=[];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        string path=request.RequestUri!.AbsolutePath[6..];
        static HttpResponseMessage Ok(object item)=>new(){Content=JsonContent.Create(item)};
        if(request.Method!=HttpMethod.Get)
        {
            string body=request.Content==null?"":await request.Content.ReadAsStringAsync(ct);
            writes.Add((request.Method,path,body));
            return request.Method==HttpMethod.Post?Ok(JsonSerializer.Deserialize<JsonElement>(body)):new(HttpStatusCode.NoContent);
        }
        if(path=="organization")return Ok(new{value=new[]{new{id=tenant,tenantType="CIAM",displayName="Example",verifiedDomains=new[]{new{isDefault=true,name="example.org"}}}}});
        if(path=="servicePrincipals")return Ok(new{value=new[]{new{id=desktop,appId=desktop}}});
        if(path==$"servicePrincipals/{desktop}/appRoleAssignedTo")return Ok(new{value=new[]{
            new{resourceId=desktop,principalId=shared?group:client,principalType="Group"}}});
        if(path==$"servicePrincipals/{sp}")return Ok(new{id=sp,appId=client,servicePrincipalType="Application",appOwnerOrganizationId=tenant,
            displayName="App",appRoleAssignmentRequired=required,accountEnabled=!off,appRoles=new[]{
                new{id=role,displayName="Reader",isEnabled=true,allowedMemberTypes=new[]{"User"}},
                new{id=group,displayName="Workload role",isEnabled=true,allowedMemberTypes=new[]{"Application"}}}});
        if(path==$"servicePrincipals/{sp}/appRoleAssignedTo")return Ok(new{value=new[]{
            new{id=drift?"changed":"A_a",resourceId=sp,principalId=client,principalType="Group",principalDisplayName="Old team",appRoleId=role}}});
        if(path==$"groups/{group}")return Ok(new{id=group,displayName="New team",securityEnabled=true,mailEnabled=false,groupTypes=Array.Empty<string>(),
            onPremisesSyncEnabled=(bool?)null,isAssignableToRole=protectedGroup});
        throw new Exception("Unexpected request "+path);
    }

    internal static async Task Run(Action<bool,string> check)
    {
        var handler=new AccessChecks();
        var graph=new Graph(new HttpClient(new Graph.Watch(handler)),_=>Task.FromResult("fake"),tenant){ConnectedClient=desktop};
        var state=await graph.ReadAccess(sp,client,default);
        check(!state.Required && state.Roles.Single().Id==role,"Only enabled user roles offered");
        var grant=await graph.ResolveGroup(state.Plan(AccessAction.Assign,group,role),default);
        var tester=await graph.ResolveGroup(grant with{TesterName="New team"},default);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"AccessTester.ps1"),tester.Script());
        handler.shared=true;
        try{await graph.ApplyAccess(tester,default);throw new Exception("Shared tester group accepted");}
        catch(InvalidDataException){check(handler.writes.Count==0,"Operator assignment added after preview blocks tester group assignment");}
        handler.shared=false;
        var revoke=state.Plan(AccessAction.Unassign,assignment:"A_a");
        var restrict=state.Plan(AccessAction.Require);
        var restricted=state with{Required=true};
        var open=restricted.Plan(AccessAction.Open);
        var turnOff=state.Plan(AccessAction.TurnOff);
        var turnOn=(state with{Enabled=false}).Plan(AccessAction.TurnOn);
        foreach(var plan in new[]{grant,revoke,restrict,open,turnOff,turnOn})
        {
            var script=plan.Script();
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"Access"+plan.Action+".ps1"),script);
            check(!script.Contains("Old team") && !script.Contains("New team") && script.Contains(plan.Scope),"Bound PowerShell for "+plan.Action);
        }
        foreach(var invalid in new Func<AccessChange>[] {()=>state.Plan(AccessAction.Assign,client,role),
            ()=>restricted.Plan(AccessAction.Unassign,assignment:"A_a"),()=>state.Plan(AccessAction.Assign,group,group),
            ()=>(state with{Grants=[]}).Plan(AccessAction.Require),()=>state.Plan(AccessAction.TurnOn),()=>(state with{Enabled=false}).Plan(AccessAction.TurnOff),
            ()=>(state with{Enabled=false}).Plan(AccessAction.Require)})
        {
            try { invalid();throw new Exception("Invalid plan accepted"); }
            catch(InvalidDataException){check(true,"Duplicate, unsupported or lockout-prone operation blocked");}
        }
        handler.drift=true;
        try{await graph.ApplyAccess(restrict,default);throw new Exception("Drift accepted");}
        catch(InvalidDataException){check(handler.writes.Count==0,"Stale access review rejected");}
        handler.drift=false;
        handler.protectedGroup=true;
        try{await graph.ApplyAccess(grant,default);throw new Exception("Role group accepted");}
        catch(InvalidDataException){check(handler.writes.Count==0,"Protected group rejected at apply");}
        handler.protectedGroup=false;
        await graph.ApplyAccess(grant,default);
        await graph.ApplyAccess(revoke,default);
        await graph.ApplyAccess(restrict,default);
        handler.required=true;
        await graph.ApplyAccess(open,default);
        var posts=handler.writes;
        check(posts.Count==4 && posts[0].method==HttpMethod.Post && posts[0].payload.Contains(group.ToString()) &&
            posts[0].payload.Contains(role.ToString()) && posts[1].method==HttpMethod.Delete && posts[1].path==$"servicePrincipals/{sp}/appRoleAssignedTo/A_a" &&
            posts[2].payload=="{\"appRoleAssignmentRequired\":true}" && posts[3].payload=="{\"appRoleAssignmentRequired\":false}","Only reviewed app assignments and flags written");
        posts.Clear();
        handler.required=false;
        await graph.ApplyAccess(turnOff,default);
        handler.off=true;
        try{await graph.ApplyAccess(turnOff,default);throw new Exception("Turned off twice");}
        catch(InvalidDataException){check(posts.Count==1,"An app someone else already turned off is not changed again");}
        await graph.ApplyAccess(turnOn,default);
        check(posts.Count==2 && posts.All(p=>p.method==HttpMethod.Patch && p.path==$"servicePrincipals/{sp}") && posts[0].payload=="{\"accountEnabled\":false}" && posts[1].payload=="{\"accountEnabled\":true}" &&
            turnOff.Scope=="Application.ReadWrite.All","Turning sign-in off or on changes only that setting");
        InventoryItem Tool(string name,string redirect)=>AppOwnership.IdentifyTool(new(Graph.Apps,client.ToString(),name,"OIDC",
            new(){["Audience"]="AzureADMyOrg",["Ownership"]=AppOwnership.Local,["Public client redirects"]=redirect,["SPA redirects"]=redirect}));
        check(Tool("EEID Tools - Full administration","http://localhost").DesktopClient && Tool("EEID Tools - Help desk","http://localhost").DesktopClient &&
            Tool("EEID Tools - Help desk","http://localhost/").Kind=="OIDC" && !Tool("EEID Tools","http://localhost").ToolApp && !Tool("EEID Tools - Other","http://localhost").DesktopClient,
            "Both kinds of desktop client are identified by their exact name");
        check(Tool("EEID Tools - Full administration","http://localhost\nms-appx-web://Microsoft.AAD.BrokerPlugin/"+client).DesktopClient,"A desktop client that also signs in from PowerShell is still recognized");
        check(Tool("EEID Tools - User Flow Validation - Demo","http://localhost:3000").Kind=="OIDC" && Tool("EEID Tools - SSO Test App (OIDC Spa)","https://test.contoso.com/").Fields["Tool purpose"].StartsWith("SSO Test App") &&
            !Tool("EEID Tools - User Flow Validation - Demo","https://other.example/callback").Fields.ContainsKey("Tool purpose"),
            "Validation clients require matching protocol settings");
    }
}
