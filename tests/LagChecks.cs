using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Eeid;

// Graph can accept a write before later reads show it. These fakes keep the write and delay the evidence.
sealed class LagChecks(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> answer) : HttpMessageHandler
{
    static readonly Guid Tenant=Guid.Parse("11111111-1111-1111-1111-111111111111");
    static readonly Guid User=Guid.Parse("77777777-7777-7777-7777-777777777777");
    static HttpResponseMessage Json(object data)=>new(){Content=JsonContent.Create(data)};
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
        request.RequestUri!.AbsolutePath.EndsWith("organization") ? Task.FromResult(Json(new{value=new[]{new{id=Tenant,displayName="Test",
            tenantType="CIAM",verifiedDomains=new[]{new{isDefault=true,name="example.org"}}}}})) : answer(request,ct);

    static async Task<Result> Create(string alias,Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> answer,
        CancellationTokenSource? stop=null,Func<CancellationToken,Task<string>>? token=null)
    {
        using var http=new HttpClient(new LagChecks(answer));
        var graph=new Graph(http,token ?? (_=>Task.FromResult("fake")),Tenant){Pause=(_,_)=>Task.CompletedTask};
        await graph.VerifyTenant(default);
        var rows=new Import(["Email","DisplayName","Username"],[["alex@example.org","Alex",alias]],"").Map(0,1);
        var runner=new Runner(graph);
        await runner.Run(rows,false,(_,_)=>{},default);
        await runner.Run(rows,true,(_,_)=>{},stop?.Token ?? default);
        return rows[0];
    }

    public static async Task Run(Action<bool,string> check)
    {
        var path=Path.Combine(AppContext.BaseDirectory,"aliased.csv");
        File.WriteAllText(path,"Email,DisplayName,Username\nalex@example.org,Alex,alex_1\nsam@example.org,Sam,sam_1\n");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"Aliased.ps1"),ScriptExport.Build(Goal.Provision,Tenant,Import.Read(path),[0,1,-1,-1]));

        foreach(var (name,failures,status) in new[]{("visible",0,200),("lagging",2,404),("throttled",2,429),("never visible",99,404)})
        {
            int posts=0,reads=0;
            var row=await Create("alex_1",(request,_)=>
            {
                if(request.Method==HttpMethod.Post){posts++;return Task.FromResult(Json(new{id=User}));}
                // The search index never catches up in any of these cases.
                if(!request.RequestUri!.AbsolutePath.EndsWith(User.ToString()))return Task.FromResult(Json(new{value=Array.Empty<object>()}));
                return Task.FromResult(++reads<=failures ? new HttpResponseMessage((HttpStatusCode)status) :
                    Json(new{id=User,identities=new[]{new{signInType="userName",issuer="example.org",issuerAssignedId="alex_1"}}}));
            });
            check(row.Status=="Created" && row.Id==User && posts==1 && row.Detail.Contains("not confirmed")==(failures==99),
                "Username creation keeps its result and ID when the read is "+name);
        }

        path=Path.Combine(AppContext.BaseDirectory,"renames.csv");
        var second=Guid.Parse("88888888-8888-8888-8888-888888888888");
        File.WriteAllText(path,$"ObjectId,Username\n{User},new_1\n{second},new_2\n");
        var renames=Import.Read(path);
        var map=new UpdateMap(0,true,[new(1,"Username")]);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"Renames.ps1"),ScriptExport.Build(Goal.Update,Tenant,renames,updates:map));
        foreach(var (name,failures,status,expected) in new[]{("visible",0,200,"Updated"),("stale",2,200,"Updated"),
            ("throttled",2,429,"Updated"),("never visible",99,404,"Verify identity"),("rejected",0,403,"Failed 403")})
        {
            var written=new HashSet<string>();
            var reads=new Dictionary<string,int>();
            using var http=new HttpClient(new LagChecks((request,_)=>
            {
                var id=request.RequestUri!.AbsolutePath.Split('/').Last();
                if(request.Method==HttpMethod.Patch)
                {
                    lock(written)written.Add(id);
                    return Task.FromResult(new HttpResponseMessage(name=="rejected" ? HttpStatusCode.Forbidden : HttpStatusCode.NoContent));
                }
                if(id=="users")return Task.FromResult(Json(new{value=Array.Empty<object>()}));
                bool current=false;
                lock(written)if(written.Contains(id))
                {
                    reads[id]=reads.GetValueOrDefault(id)+1;
                    current=reads[id]>failures;
                    if(!current && status!=200)return Task.FromResult(new HttpResponseMessage((HttpStatusCode)status));
                }
                var alias=current ? id==User.ToString() ? "new_1" : "new_2" : "old_"+id[..1];
                return Task.FromResult(Json(new{id,identities=new[]{
                    new{signInType="userPrincipalName",issuer="example.org",issuerAssignedId=id+"@example.org"},
                    new{signInType="emailAddress",issuer="example.org",issuerAssignedId=id[..1]+"@example.net"},
                    new{signInType="userName",issuer="example.org",issuerAssignedId=alias}}}));
            }));
            var graph=new Graph(http,_=>Task.FromResult("fake"),Tenant){Pause=(_,_)=>Task.CompletedTask};
            await graph.VerifyTenant(default);
            var rows=map.Prepare(renames);
            var service=new Updates(graph,map);
            await service.Run(rows,false,(_,_)=>{},default);
            await service.Run(rows,true,(_,_)=>{},default);
            check(rows.All(r=>r.Status==expected) && written.Count==2,$"Username updates when the read is {name}: {rows[0].Status}");
        }

        using(var stop=new CancellationTokenSource())
        {
            var row=await Create("",async (request,ct)=>
            {
                if(request.Method!=HttpMethod.Post)return Json(new{value=Array.Empty<object>()});
                stop.Cancel();
                await Task.Delay(50,ct);
                return Json(new{id=User});
            },stop);
            check(row.Status=="Created" && row.Id==User,"Stop waits for a submitted creation");
        }
        using(var stop=new CancellationTokenSource())
        {
            int posts=0,searches=0;
            var row=await Create("",(request,_)=>
            {
                if(request.Method==HttpMethod.Post)posts++;
                else searches++;
                return Task.FromResult(Json(new{value=Array.Empty<object>()}));
            },stop,ct=>
            {
                // Two searches in preview and two in the recheck come before the creation token.
                if(searches==6){stop.Cancel();ct.ThrowIfCancellationRequested();}
                return Task.FromResult("fake");
            });
            check(row.Status=="Ready" && posts==0,$"Stop before sending is not reported as uncertain ({row.Status}, {searches})");
        }
    }
}
