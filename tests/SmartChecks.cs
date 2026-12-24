using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Eeid;

// An external tenant with customers, an administrator, a disabled account and two groups. Membership is live.
sealed class SmartChecks : HttpMessageHandler
{
    public static readonly Guid Tenant=Guid.Parse("11111111-1111-1111-1111-111111111111");
    public static readonly Guid Customers=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),Vendors=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    public const string Prefix="extension_33333333333333333333333333333333_";
    static Guid P(int n)=>new(n,0,0,new byte[8]);
    public readonly Dictionary<Guid,HashSet<Guid>> Members=new(){[Customers]=[P(2),P(3),P(4),P(9)],[Vendors]=[]};
    public readonly Dictionary<Guid,string?> Descriptions=new(){[Customers]="Portal access",[Vendors]=null};
    public readonly List<string> Writes=[],Attributes=["CustomerType:String"];
    public bool HideUser,NoMatches;
    readonly Dictionary<string,object?> edited=[];
    public void Reset(){Writes.Clear();edited.Clear();}
    static readonly Guid Service=Guid.NewGuid();

    static object User(int n,string? type,string signIn="emailAddress",string issuer="example.org",bool enabled=true,string? end=null)=>new Dictionary<string,object?>{
        ["id"]=P(n),["displayName"]="Person "+n,["accountEnabled"]=enabled,["userType"]="Member",["identities"]=new[]{new{signInType=signIn,issuer,issuerAssignedId="p"+n+"@example.org"}},
        [Prefix+"CustomerType"]=type,[Prefix+"ContractorEndDate"]=end};
    object[] People=>[
        User(1,NoMatches?null:"customer"),User(2,NoMatches?"Other":" Customer "),User(3,"Vendor",end:"2020-01-01"),User(4,null),User(5,NoMatches?null:"Vendor","federated","mail",end:"2999-01-01"),
        User(6,"Vendor","federated","ExternalAzureAD"),User(7,"Vendor",enabled:false),User(8,"Partner"),..HideUser?Array.Empty<object>():[User(9,"Vendor","userPrincipalName",enabled:false,end:"31/12/2999")]];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        static HttpResponseMessage Json(object item)=>new(){Content=JsonContent.Create(item)};
        string path=request.RequestUri!.AbsolutePath[6..],query=Uri.UnescapeDataString(request.RequestUri.Query);
        if(request.Method!=HttpMethod.Get)
        {
            Writes.Add(request.Method+" "+path);
            var parts=path.Split('/');
            if(request.Method==HttpMethod.Delete){if(!path.EndsWith("/$ref"))throw new Exception("Only memberships may be removed");Members[Guid.Parse(parts[1])].Remove(Guid.Parse(parts[3]));}
            else
            {
                var body=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                if(path=="identity/userFlowAttributes")
                {
                    Attributes.Add(body.GetProperty("displayName").GetString()+(body.GetProperty("dataType").GetString()=="boolean"?":Boolean":":String"));
                    return Json(new{id=Prefix+body.GetProperty("displayName").GetString()});
                }
                if(request.Method==HttpMethod.Patch && parts[0]=="users")
                {
                    foreach(var field in body.EnumerateObject())edited[parts[1]+field.Name]=field.Value.ValueKind==JsonValueKind.True?true:field.Value.ValueKind==JsonValueKind.False?false:field.Value.GetString();
                    return new(HttpStatusCode.NoContent);
                }
                if(request.Method==HttpMethod.Patch)
                {
                    if(body.EnumerateObject().Count()!=1)throw new Exception("Only the description may change");
                    Descriptions[Guid.Parse(parts[1])]=body.GetProperty("description").GetString();
                }
                else Members[Guid.Parse(parts[1])].Add(Guid.Parse(body.GetProperty("@odata.id").GetString()!.Split('/').Last()));
            }
            return new(HttpStatusCode.NoContent);
        }
        if(path=="organization")return Json(new{value=new[]{new{id=Tenant,tenantType="CIAM",displayName="Contoso External",verifiedDomains=new[]{new{isDefault=true,name="example.org"}}}}});
        if(path=="applications")return Json(new{value=new[]{new{id=Guid.NewGuid(),appId="33333333-3333-3333-3333-333333333333",displayName="b2c-extensions-app. Do not modify. Used by AADB2C for storing user data."}}});
        if(path.EndsWith("/extensionProperties"))return Json(new{value=Attributes.Select(a=>new{name=Prefix+a.Split(':')[0],dataType=a.Split(':')[1],targetObjects=new[]{"User"}})});
        if(path=="groups")return Json(new{value=Array.Empty<object>()});
        if(path=="users")return Json(new{value=query.Contains("$filter")?People.Where((_,i)=>query.Contains($"'p{i+1}@example.org'")).ToArray():People});
        if(path.EndsWith("/memberOf"))return Json(new{value=Array.Empty<object>()});
        if(path.StartsWith("users/"))return People.OfType<Dictionary<string,object?>>().FirstOrDefault(u=>u["id"]!.ToString()==path[6..]) is {} person?Json(person.Concat(edited.Where(e=>e.Key.StartsWith(path[6..])).Select(e=>new KeyValuePair<string,object?>(e.Key[36..],e.Value))).GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.Last().Value)):new(HttpStatusCode.NotFound);
        var id=Guid.Parse(path.Split('/')[1]);
        if(path.EndsWith("/owners"))return Json(new{value=id==Customers?new[]{new{id=P(20),displayName="Riley Owner"}}:[]});
        if(path.EndsWith("/members"))return Json(new{value=Members[id].Select(m=>new Dictionary<string,object>{["id"]=m,["@odata.type"]="#microsoft.graph.user"})
            .Append(new(){["id"]=Service,["@odata.type"]="#microsoft.graph.servicePrincipal"})});
        return Json(new{id,displayName=id==Customers?"Customers":"Vendors",description=Descriptions[id],securityEnabled=true,mailEnabled=false,groupTypes=Array.Empty<string>(),
            onPremisesSyncEnabled=(bool?)null,isAssignableToRole=false});
    }

    public static async Task<(Graph Graph,SmartChecks Fake)> Connect()
    {
        var fake=new SmartChecks();
        var graph=new Graph(new HttpClient(fake),_=>Task.FromResult("fake"),Tenant);
        await graph.VerifyTenant(default);
        return(graph,fake);
    }

    internal static SavedRule Rule(int limit=10)=>new(Tenant,Customers,false,10000,false,[new(Prefix+"CustomerType","String","Equals","Customer")],
        [new(Customers,"Customers","Customer"),new(Vendors,"Vendors","Vendor")],true,limit);

    public static async Task Run(Action<bool,string> check)
    {
        var (graph,fake)=await Connect();
        var service=new Groups(graph);
        Task<GroupPlan> Preview(GroupRequest r)=>service.Preview(r,(_,_)=>{},default);
        async Task Reject(Func<Task> action,string reason)
        {
            bool refused=false;
            try{await action();}catch(InvalidDataException){refused=true;}
            check(refused,reason);
        }
        var type=new UpdateField(-1,Prefix+"CustomerType");
        var rule=new GroupRequest(Goal.Reconcile,Customers,Attribute:type,Expected:"Customer",Prune:true,Values:[new(Customers,"Customer"),new(Vendors,"Vendor")]);
        var plan=await Preview(rule);
        var numbers=Enumerable.Range(1,9).ToDictionary(P);
        string Actions(Guid group)=>string.Join(" ",plan.Rows.Where(r=>r.TargetId==group && r.Action!="Skip").OrderBy(r=>numbers[r.Id!.Value]).Select(r=>r.Action+numbers[r.Id!.Value]));
        check(Actions(Customers)=="Add1 Keep2 Remove3 Unknown4 Remove9","One group loses hand-added people who don't match and keeps blank ones");
        check(Actions(Vendors)=="Add3 Unknown4 Add5","Email code customers are added while administrators and disabled accounts are not");
        check(plan.Rows.Single(r=>r.TargetId==Customers && r.Action=="Remove" && r.Id==P(3)).Detail=="CustomerType is Vendor" && plan.Rows.First(r=>r.Id==P(4)).Detail=="CustomerType is blank · kept" &&
            plan.Rows.Last(r=>r.Id==P(4)).Detail=="CustomerType is blank · not added","Every decision says why");
        fake.HideUser=true;
        await Reject(()=>Preview(rule),"A member missing from the user list stops the preview");
        fake.HideUser=false;
        fake.NoMatches=true;
        var empty=await Preview(rule with{Values=null});
        check(empty.Rows.Any(r=>r.Action=="Remove") && empty.Emptied!=null && !empty.CanApply,"A rule nobody matches can't empty a group");
        fake.NoMatches=false;
        await service.Apply(plan,(_,_)=>{},default);
        check(plan.Rows.Where(r=>r.Changes).All(r=>r.Status=="Completed") && fake.Members[Customers].SetEquals([P(1),P(2),P(4)]) && fake.Members[Vendors].SetEquals([P(3),P(5)]) &&
            fake.Writes.FindLastIndex(w=>w.StartsWith("POST"))<fake.Writes.FindIndex(w=>w.StartsWith("DELETE")),"Both groups update together, additions first");
        check(!(await Preview(rule)).CanApply,"A second run changes nothing");
        foreach(var bad in new[]{rule with{Values=[new(Customers,"A"),new(Vendors,"a")]},rule with{Values=[new(Customers,"A"),new(Customers,"B")]},rule with{Operator="Not equal"},rule with{Values=[]}})
            await Reject(()=>{bad.Validate();return Task.CompletedTask;},"Repeated values, repeated groups and other comparisons are refused");

        var ends=new SmartCondition(new(-1,Prefix+"ContractorEndDate"),"Today or later","");
        bool? Date(string? value)=>ends.Test(JsonSerializer.SerializeToElement(new Dictionary<string,string?>{[Prefix+"ContractorEndDate"]=value}));
        var today=SmartCondition.Today();
        check(Date(today.ToString("yyyy-MM-dd"))==true && Date(today.AddDays(-1).ToString("yyyy-MM-dd"))==false && Date(null)==null && Date("31/12/2999")==null && Date("2999-12-31T00:00:00Z")==null,
            "End dates include the last day and unclear dates are undecided");
        await Reject(()=>{(ends with{Field=new(-1,Prefix+"Level","Integer")}).Validate();return Task.CompletedTask;},"Dates need a text attribute");

        var person=await service.Explain(rule,"p3@example.org",default);
        check(person is {Name:"Person 3",Customer:true} && person.Groups.Single(g=>g.Match==true).Group==Vendors && person.GroupValue=="Vendor","Testing one person names the group they belong in");
        check(await service.Explain(rule,"nobody@example.org",default)==null && (await service.Explain(rule,P(7).ToString(),default))?.Customer==false,"Unknown and disabled people are explained");

        await Reject(()=>graph.CreateAttribute("Bad name","",false,default),"Attribute names are checked first");
        await graph.CreateAttribute("AdminApproved","Set after review",true,default);
        check((await graph.FindAttributes(default)).Any(f=>f.Name==Prefix+"AdminApproved" && f.Type=="Boolean"),"A created attribute can be used at once");

        (string? Text,int Limit,bool Note)[] cases=[(null,0,false),("Portal access",0,false),("x [#AllowRemovals:250 until 2999-12-31] y",250,false),("[#allowremovals:5 until 2999-12-31]",5,false),
            ("[#AllowRemovals]",0,true),("[#AllowRemovals:250]",0,true),("[#AllowRemovals:0 until 2999-12-31]",0,true),("[#AllowRemovals:250 until 2999-02-31]",0,true),
            ("[#AllowRemovals:250 until 2020-01-01]",0,true),("[#AllowRemovals:5 until 2999-12-31][#AllowRemovals:9 until 2999-12-31]",0,true),
            ($"[#AllowRemovals:7 until {today:yyyy-MM-dd}]",7,false),("#AllowRemovals:250 until 2999-12-31",0,true),("[#AllowRemovals:+5 until 2999-12-31]",0,true)];
        check(cases.All(c=>RemovalTag.Read(c.Text,today) is var (tag,note) && (tag?.Limit??0)==c.Limit && note!=""==c.Note),"Only one complete, current tag raises the limit");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"tags.json"),JsonSerializer.Serialize(cases.Select(c=>new{c.Text,c.Limit,c.Note})));
        var approval=new RemovalTag(40,today.AddDays(7));
        check(RemovalTag.Write("Portal access [#AllowRemovals:1 until 2020-01-01]",approval)=="Portal access "+approval.Text && RemovalTag.Write("Portal access "+approval.Text,null)=="Portal access" &&
            RemovalTag.Write(null,approval)==approval.Text && RemovalTag.Write("Keep [#AllowRemovals oops",null)=="Keep","Adding or removing the tag keeps the rest of the description");
        await graph.SetGroupDescription(Customers,"Portal access",RemovalTag.Write("Portal access",approval),default);
        var details=await service.Describe([Customers],default,owners:true);
        check(details[0].Description.EndsWith(approval.Text) && details[0].Owners.SequenceEqual(["Riley Owner"]) && details[0].Members==4,"Approval is stored in the group and its owners are listed");
        await Reject(()=>graph.SetGroupDescription(Customers,"Portal access","x",default),"A description someone else changed is not overwritten");
        await graph.SetGroupDescription(Customers,details[0].Description,"",default);
        check(fake.Descriptions[Customers]==null,"An empty description is cleared");

        var saved=Rule();
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"SmartGroups.ps1"),SmartHandoff.Runbook(saved));
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"SmartScan.ps1"),ScriptExport.Build(Goal.Reconcile,Tenant,group:rule with{Limit=10000}));
        var folder=Path.Combine(AppContext.BaseDirectory,"handoff");
        if(Directory.Exists(folder))Directory.Delete(folder,true);
        Directory.CreateDirectory(folder);
        var handoff=new SmartHandoff(saved,"Contoso External","Birthright access",false,null);
        var first=handoff.Save(folder);
        var second=(handoff with{Azure=new(Tenant,Guid.NewGuid(),Guid.NewGuid(),"identity-rg","eeid-automation","eastus","EEID-PowerShell74","EEID-SmartGroups")}).Save(folder);
        check(Path.GetFileName(first)=="EEID-Birthright-access" && Path.GetFileName(second)=="EEID-Birthright-access-2" && Directory.GetFiles(first).Length==8,"Each save makes a new folder with every document");
        var all=string.Concat(Directory.GetFiles(folder,"*",SearchOption.AllDirectories).Select(File.ReadAllText));
        check(!System.Text.RegularExpressions.Regex.IsMatch(all,"__[A-Z]+__|# (SHARED|RULE|SMART)\\r?\\n") && File.ReadAllText(Path.Combine(first,"START-HERE.md")).Contains("CustomerType is Vendor") &&
            File.ReadAllText(Path.Combine(first,"PERMISSIONS.md")).Contains("Application.Read.All"),"The folder explains the rule and leaves no placeholder");
        await Reject(()=>{SmartHandoff.Runbook(saved with{Scoped=true});return Task.CompletedTask;},"CSV rules can't be scheduled");
    }
}
