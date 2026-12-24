using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Eeid;

sealed class GroupChecks : HttpMessageHandler
{
    static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    static readonly Guid Group = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    static readonly Guid SecondGroup = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    readonly HashSet<Guid> secondMembers=[A];
    static readonly Guid A = Guid.Parse("aaaaaaaa-1111-1111-1111-111111111111");
    static readonly Guid B = Guid.Parse("bbbbbbbb-1111-1111-1111-111111111111");
    static readonly Guid C = Guid.Parse("cccccccc-1111-1111-1111-111111111111");
    static readonly Guid Other = Guid.NewGuid();
    readonly HashSet<Guid> members = [B,C,Other];
    bool role, incomplete, changed, failWrite, created;
    readonly List<string> writes = [];
    readonly List<object> joined = [];

    public static Import Fixture(string folder)
    {
        var path = Path.Combine(folder,"group.csv");
        File.WriteAllText(path,$"ObjectId\n{A}\n{B}\n{C}\n");
        var file = Import.Read(path);
        File.WriteAllText(Path.Combine(folder,"Scoped.ps1"),ScriptExport.Build(Goal.Reconcile,Tenant,
            group:Request(Goal.Reconcile,file) with { File=file,Prune=true }));
        foreach (var mode in new[]{Goal.AddMembers,Goal.RemoveMembers})
            File.WriteAllText(Path.Combine(folder,$"Multi{mode}.ps1"),ScriptExport.Build(mode,Tenant,
                group:Request(mode,file) with { AdditionalGroups=[SecondGroup] }));
        return file;
    }

    public static GroupRequest Request(Goal mode,Import file) => mode switch
    {
        Goal.CreateGroup => new(mode, Definitions:[new("Ops team's group","ops-demo")]),
        Goal.Reconcile => new(mode,Group,Column:0,Attribute:new(-1,"department"),Expected:"Ops"),
        _ => new(mode,Group,File:file,Column:0)
    };

    static object User(Guid id,bool changed) => new { id,displayName=id.ToString(),accountEnabled=true,userType="Member",
        identities=new[]{new {signInType="emailAddress"}},department=id==C ? null : id==A && !changed ? "ops" : "Research" };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage Json(object obj) => new(){Content=JsonContent.Create(obj)};
        var url = request.RequestUri!;
        var path = url.AbsolutePath[6..];
        if (request.Method == HttpMethod.Get)
        {
            if (path=="organization") return Json(new{value=new[]{new{id=Tenant,tenantType="CIAM",displayName="Test",verifiedDomains=new[]{new{isDefault=true,name="example.org"}}}}});
            if (path=="groups") return Json(new {value=created && url.Query.Contains("ops-demo") ? new[]{new{id=Group}} : []});
            if (path==$"groups/{Group}") return Json(new {id=Group,displayName="Operations",securityEnabled=true,mailEnabled=false,
                groupTypes=Array.Empty<string>(),onPremisesSyncEnabled=(bool?)null,isAssignableToRole=role});
            if (path==$"groups/{SecondGroup}") return Json(new {id=SecondGroup,displayName="Engineering",securityEnabled=true,mailEnabled=false,
                groupTypes=Array.Empty<string>(),onPremisesSyncEnabled=(bool?)null,isAssignableToRole=false});
            if (path==$"groups/{SecondGroup}/members") return Json(new {value=secondMembers.Select(id=>new{id}).ToArray()});
            if (path==$"groups/{Group}/members" || path=="users")
            {
                bool users = path=="users";
                if (url.Query=="?page=2") return Json(new {value=users ? (object[])[User(A,changed),..joined] : members.Where(id=>id!=Other).Select(id=>(object)new{id}).ToArray()});
                return Json(new Dictionary<string,object> {
                    ["value"]=users ? new[]{User(B,changed),User(C,changed)} : new object[]{new{id=Other}},
                    ["@odata.nextLink"]=incomplete ? "https://example.org/missing" : $"https://graph.microsoft.com/v1.0/{path}?page=2"
                });
            }
            if (path.StartsWith("users/")) return Json(User(Guid.Parse(path[6..]),changed));
            throw new Exception("Unexpected GET " + path);
        }
        writes.Add(path);
        if (failWrite) throw new HttpRequestException("Response lost");
        if (request.Method==HttpMethod.Post && path=="groups")
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            created = body.GetProperty("securityEnabled").GetBoolean() && !body.GetProperty("mailEnabled").GetBoolean()
                && body.GetProperty("groupTypes").GetArrayLength()==0;
            return Json(new{id=Group});
        }
        if (request.Method==HttpMethod.Post && (path==$"groups/{Group}/members/$ref" || path==$"groups/{SecondGroup}/members/$ref"))
        {
            var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            var set=path.StartsWith($"groups/{Group}/") ? members : secondMembers;
            set.Add(Guid.Parse(body.GetProperty("@odata.id").GetString()!.Split('/').Last()));
        }
        else if (request.Method==HttpMethod.Delete && path==$"groups/{Group}/members/{B}/$ref") members.Remove(B);
        else throw new Exception("Unexpected write");
        return new(HttpStatusCode.NoContent);
    }

    public static async Task Run(Action<bool,string> check)
    {
        var fake = new GroupChecks();
        using var http = new HttpClient(fake);
        var service = new Groups(new Graph(http,_=>Task.FromResult("fake"),Tenant));
        var file = Fixture(AppContext.BaseDirectory);
        Task<GroupPlan> Preview(GroupRequest request) => service.Preview(request,(_,_)=>{},default);
        Task Apply(GroupPlan plan) => service.Apply(plan,(_,_)=>{},default);
        async Task Reject(Func<Task> action,string reason)
        {
            try { await action(); throw new Exception(reason); }
            catch (InvalidDataException) { check(true,reason); }
        }
        var create = Request(Goal.CreateGroup,file);
        await Apply(await Preview(create));
        check(fake.created && !(await Preview(create)).CanApply,"Assigned group creation and duplicate guard");
        var rule = Request(Goal.Reconcile,file);
        await Reject(()=>Preview(Request(Goal.AddMembers,file) with {Prune=true}),"Only smart groups remove people automatically");
        var scan = await Preview(rule);
        check(scan.Rows.Count(r=>r.Action=="Add")==1 && scan.Rows.Single(r=>r.Action=="Add").Id==A,"Paged user scan adds matches only");
        object Customer(string department)=>new{id=Guid.NewGuid(),displayName="New customer",accountEnabled=true,userType="Member",
            identities=new[]{new{signInType="emailAddress"}},department};
        fake.joined.Add(Customer("Ops"));
        await Reject(()=>Apply(scan),"New matching customer needs a fresh preview");
        fake.joined.Clear();
        fake.joined.Add(Customer("Sales"));
        await Apply(scan);
        check(fake.members.Contains(A) && scan.Rows.Single(r=>r.Changes).Status=="Completed","Unrelated sign-up does not cancel a smart group plan");
        fake.members.Remove(A);
        fake.writes.RemoveAt(fake.writes.Count-1);
        fake.joined.Clear();
        var scoped = rule with {File=file,Prune=true};
        fake.role=true;
        await Reject(()=>Preview(scoped),"Reject role-assignable group");
        fake.role=false;
        fake.incomplete=true;
        await Reject(()=>Preview(scoped),"Reject unexpected pagination link");
        fake.incomplete=false;
        var plan = await Preview(scoped);
        check(plan.Rows.Select(r=>r.Action).SequenceEqual(["Add","Remove","Unknown"]),"Scoped preview and missing attribute protection");
        var composed=rule with{More=[new(new(-1,"department"),"Not equal","Research"),new(new(-1,"department"),"Present","")]};
        check((await Preview(composed)).Rows.Count(r=>r.Action=="Add")==1,"Smart group all and presence");
        check((await Preview(composed with{Any=true})).Rows.Any(r=>r.Action=="Keep"),"Smart group any");
        check(!(await Preview(scoped with{Limit=1})).CanApply,"Smart group change cap");
        fake.changed=true;
        await Reject(()=>Apply(plan),"Block changed rule result");
        fake.changed=false;
        fake.failWrite=true;
        await Apply(plan);
        check(plan.Rows[0].Status=="Unknown" && plan.Rows[1].Status=="Not run" && fake.writes.Count==2,"Ambiguous add stops removals");
        fake.failWrite=false;
        await Apply(await Preview(scoped));
        check(fake.members.SetEquals([A,C,Other]) && fake.writes.Last().EndsWith("/$ref"),"Reference-only removal preserves unmanaged members");
        check(!(await Preview(scoped)).CanApply,"Reconciliation replay is a no-op");
        check((await Preview(Request(Goal.AddMembers,file))).Rows.Count(r=>r.Action=="Add")==1 &&
              (await Preview(Request(Goal.RemoveMembers,file))).Rows.Count(r=>r.Action=="Remove")==2,"Bulk add/remove previews use direct membership");
        var csvPath=Path.Combine(AppContext.BaseDirectory,"bulk-groups.csv");
        File.WriteAllText(csvPath,"MailNickname,DisplayName\nops-demo,Ops team's group\nwest,West\neast,East\n");
        var specs=GroupSpec.FromCsv(Import.Read(csvPath));
        var bulk=create with {Definitions=specs};
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"BulkGroups.ps1"),ScriptExport.Build(Goal.CreateGroup,Tenant,group:bulk));
        await Reject(()=>Preview(create with {Definitions=[specs[0],new("New","OPS-DEMO")]}),"Duplicate group alias rejected");
        await Reject(()=>Preview(create with {Definitions=[specs[1],new("west","unique")]}),"Duplicate group name rejected");
        var pending=await Preview(bulk);
        check(pending.Rows.Select(r=>r.Action).SequenceEqual(["Blocked","Create","Create"]),"Mixed group creation preview");
        fake.created=false;
        await Reject(()=>Apply(pending),"Recheck blocks changed group batch");
        fake.created=true;
        await Apply(pending);
        check(pending.Rows.Select(r=>r.Status).SequenceEqual(["Skipped","Completed","Completed"]),"Bulk groups skip existing names");
        fake.failWrite=true;
        pending=await Preview(bulk);
        await Apply(pending);
        check(pending.Rows[1].Status=="Unknown" && pending.Rows[2].Status=="Not run","Ambiguous group write stops batch");
        fake.failWrite=false;
        var multi=Request(Goal.AddMembers,file) with {AdditionalGroups=[SecondGroup]};
        await Reject(()=>Preview(multi with {AdditionalGroups=[Group]}),"Duplicate membership target refused");
        await Reject(()=>Preview(rule with {AdditionalGroups=[SecondGroup]}),"Reconciliation remains single target");
        var batch=await Preview(multi);
        check(batch.Rows.Length==6 && batch.Rows.Count(r=>r.TargetId==SecondGroup && r.Changes)==2,"Group-specific decisions for shared CSV");
        var writesBefore=fake.writes.Count;
        fake.secondMembers.Add(B);
        await Reject(()=>Apply(batch),"Changed second group invalidates entire plan");
        check(fake.writes.Count==writesBefore,"No earlier group written on drift");
        fake.secondMembers.Remove(B);
        await Apply(await Preview(multi));
        check(fake.secondMembers.SetEquals([A,B,C]) && !(await Preview(multi)).CanApply,"Multi-group add and replay");
        check((await Preview(multi with {Mode=Goal.RemoveMembers})).Rows.Count(r=>r.Changes)==6,"Combined membership removal count");
    }
}
