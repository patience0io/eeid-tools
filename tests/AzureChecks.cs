using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Eeid;

// A made-up Azure that remembers what was created. Nothing here leaves this process.
internal sealed class AzureFake:HttpMessageHandler,IAzureSignIn
{
    internal static readonly Guid Host=Guid.Parse("44444444-4444-4444-4444-444444444444"),Other=Guid.Parse("55555555-5555-5555-5555-555555555555"),Subscription=Guid.Parse("66666666-6666-6666-6666-666666666666");
    internal readonly List<string> Writes=[];
    internal readonly Dictionary<string,JsonElement> Things=new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string,string> Drafts=new(StringComparer.OrdinalIgnoreCase),Live=new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> States=new(StringComparer.OrdinalIgnoreCase);
    internal readonly List<Guid?> SignedIn=[];
    internal bool Registered=true,Wrapped,NoRole,NoModule,FailCertificate,Disposed,AskAgain;
    internal string TestStatus="Completed",TestProblem="",Result="",FailOn="";
    internal JsonElement Tested;
    internal string Linked=Deployment.DefaultRuntime;
    internal X509Certificate2? Certificate;
    int packageReads,testReads,busy=1;

    // A smart group job that was set up earlier.
    internal string AddSmartJob(Guid client,Guid group)
    {
        string account=Things.Keys.Single(k=>k.Split('/') is [..,"automationAccounts",_]),name=AzureJob.NameFor(SmartHandoff.Book,JobTenant.Tenant,[group]),book=account+"/runbooks/"+name;
        var job=new AzureJob(SmartHandoff.Book,name,JobTenant.Tenant,"","Passkey users",false,null,[],null);
        Things[book]=As(new{tags=job.Tags(client)});
        Drafts[book]=Live[book]=SmartHandoff.Runbook(new(JobTenant.Tenant,group,true,10000,false,[new("mfaPasskey","Boolean","Equals","true")],[new(group,"Passkey users",null)],true,25));
        States.Add(book);
        return name;
    }

    // ---- Sign-in ----
    public Task<(string Account,Guid Tenant)> SignIn(Guid? tenant,CancellationToken ct)
    {
        if(NoModule)throw new AzureModuleMissing();
        SignedIn.Add(tenant);
        AskAgain=false;
        return Task.FromResult(("cloud.admin@example.org",tenant??Host));
    }
    public Task<(string Token,DateTimeOffset Expires)> Token(Guid tenant,CancellationToken ct)=>AskAgain?throw new AzureBrowserNeeded():Task.FromResult(("arm-"+tenant,DateTimeOffset.UtcNow.AddHours(1)));
    public Task Install(CancellationToken ct){NoModule=false;return Task.CompletedTask;}
    void IDisposable.Dispose()=>Disposed=true;
    protected override void Dispose(bool disposing){}

    internal Azure Client(Func<Guid,CancellationToken,Task<string>> token)=>new(new HttpClient(new Graph.Watch(this)),token){Pace=TimeSpan.Zero};

    static HttpResponseMessage Json(object value,HttpStatusCode code=HttpStatusCode.OK)=>new(code){Content=JsonContent.Create(value)};
    static HttpResponseMessage List(IEnumerable<object> rows)=>Json(new{value=rows});
    static HttpResponseMessage No(HttpStatusCode code,string said)=>Json(new{error=new{code=code.ToString(),message=said}},code);
    static JsonElement As(object value)=>JsonSerializer.SerializeToElement(value);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var url=request.RequestUri!;
        if(url.Host!="management.azure.com" || request.Headers.Authorization?.Parameter is not {} token || !token.StartsWith("arm-"))throw new Exception("Azure token or address went astray: "+url);
        string path=url.AbsolutePath,query=Uri.UnescapeDataString(url.Query);
        if(!query.Contains("api-version="))throw new Exception("No version: "+url);
        string text=request.Content==null?"":await request.Content.ReadAsStringAsync(ct);
        string sub="/subscriptions/"+Subscription;
        if(request.Method!=HttpMethod.Get)
        {
            Writes.Add(request.Method+" "+path[(path.IndexOf("automationAccounts/")is var at && at>0?at+19:0)..]);
            if(FailOn!="" && path.Contains(FailOn))return No(HttpStatusCode.Conflict,"Simulated problem");
        }
        if(path=="/tenants")return List([new{tenantId=Host,displayName="Contoso Workforce"},new{tenantId=Other,displayName="Fabrikam Workforce"},new{tenantId=JobTenant.Tenant,displayName="Contoso External"}]);
        if(path=="/subscriptions")
        {
            // Too many requests once: the app waits and asks again.
            if(busy-->0)return new(HttpStatusCode.TooManyRequests){Headers={{"Retry-After","0"}},Content=JsonContent.Create(new{})};
            return token=="arm-"+Host?List([new{subscriptionId=Subscription,displayName="Identity",state="Enabled",tenantId=Host},new{subscriptionId=Guid.NewGuid(),displayName="Old",state="Disabled",tenantId=Host}]):List([]);
        }
        if(token!="arm-"+Host || !path.StartsWith(sub))return No(HttpStatusCode.Forbidden,"Wrong tenant");
        path=path[sub.Length..];
        if(path=="/providers/Microsoft.Automation/register"){Registered=true;return Json(new{});}
        if(path=="/providers/Microsoft.Automation")return Json(new{registrationState=Registered?"Registered":"NotRegistered",resourceTypes=new[]{new{resourceType="automationAccounts",locations=new[]{"West Europe","East US","Brazil Southeast"}}}});
        if(path.EndsWith("/providers/Microsoft.Authorization/permissions"))return List([new{actions=NoRole?new[]{"*/read"}:["*"],notActions=new[]{"Microsoft.Authorization/*/Write"}}]);
        if(path=="/resources")
        {
            if(!query.Contains($"tagName eq 'EEIDTenant' and tagValue eq '{JobTenant.Tenant}'"))throw new Exception("Unfiltered list");
            return List(Things.Where(t=>t.Key.Split('/') is [..,"runbooks",_]).Select(t=>(object)new{id=sub+t.Key,location="eastus"}));
        }
        if(path.Equals("/resourcegroups",StringComparison.OrdinalIgnoreCase))return List(Things.Keys.Where(k=>k.Split('/').Length==3).Select(k=>(object)new{name=k.Split('/')[2]}));
        if(path=="/providers/Microsoft.Automation/automationAccounts")return List(Things.Where(t=>t.Key.Split('/') is [..,"automationAccounts",_]).Select(t=>(object)new{id=sub+t.Key,name=t.Key.Split('/')[^1],location="East US"}));

        var parts=path.Split('/');
        string kind=parts[^2],name=parts[^1];
        string? book=Array.IndexOf(parts,"runbooks") is var b && b>0?string.Join('/',parts[..(b+2)]):null;
        if(path.EndsWith("/draft/content"))
        {
            if(request.Method==HttpMethod.Put){if(request.Content!.Headers.ContentType!.MediaType!="text/plain")throw new Exception("Content type");Drafts[book!]=text;return new(HttpStatusCode.Accepted);}
            return Drafts.TryGetValue(book!,out var draft)?new(){Content=new StringContent(draft)}:No(HttpStatusCode.NotFound,"");
        }
        if(path.EndsWith("/content"))return Live.TryGetValue(book!,out var live)?new(){Content=new StringContent(live)}:No(HttpStatusCode.NotFound,"");
        if(path.EndsWith("/publish")){Live[book!]=Drafts[book!];States.Add(book!);return new(HttpStatusCode.Accepted);}
        if(path.EndsWith("/draft/testJob/stop"))return new(HttpStatusCode.OK);
        if(path.EndsWith("/draft/testJob"))
        {
            if(request.Method==HttpMethod.Put)
            {
                var asked=JsonSerializer.Deserialize<JsonElement>(text);
                if(Wrapped!=asked.TryGetProperty("properties",out var inner))return No(HttpStatusCode.BadRequest,"The request is not valid");
                Tested=Wrapped?inner:asked;
                testReads=0;
                return Json(new{status="New"},HttpStatusCode.Created);
            }
            return Json(new{status=++testReads==1?"New":testReads==2?"Running":TestStatus,exception=TestProblem==""?null:TestProblem});
        }
        if(path.EndsWith("/streams"))return List([new{properties=new{jobStreamId="s1",streamType="Output",summary="RESULT [{\"Id\":\"short"}},new{properties=new{jobStreamId="s2",streamType="Warning",summary="A note"}},new{properties=new{jobStreamId="s3",streamType="Verbose",summary="noise"}}]);
        if(kind=="streams")return Json(new{properties=new{jobStreamId=name,streamType=name=="s1"?"Output":"Warning",streamText=name=="s1"?Result:"A note from the job"}});
        if(name=="jobs")return List([new{properties=new{status="Completed",creationTime=DateTimeOffset.UtcNow.AddHours(-1),runbook=new{name=Things.Keys.FirstOrDefault(k=>k.Contains("/runbooks/"))?.Split('/')[^1]}}}]);
        if(name=="jobSchedules")return List(Things.Where(t=>t.Key.Contains("/jobSchedules/")).Select(t=>(object)t.Value));

        if(request.Method==HttpMethod.Delete){if(kind!="jobSchedules")throw new Exception("Only a link may be deleted");Things.Remove(path);return new(HttpStatusCode.OK);}
        if(request.Method==HttpMethod.Put)
        {
            var body=JsonSerializer.Deserialize<JsonElement>(text);
            if(request.Headers.Contains("If-None-Match") && Things.ContainsKey(path))return No(HttpStatusCode.PreconditionFailed,"Exists");
            if(kind=="certificates")
            {
                if(FailCertificate)return No(HttpStatusCode.Conflict,"The certificate was refused");
                if(body.GetProperty("properties").GetProperty("isExportable").GetBoolean())throw new Exception("The key could be read back");
                Certificate=X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(body.GetProperty("properties").GetProperty("base64Value").GetString()!),null);
                body=As(new{name,properties=new{thumbprint=Certificate.Thumbprint,expiryTime=Certificate.NotAfter.ToUniversalTime()}});
            }
            else if(kind=="schedules")
            {
                var start=body.GetProperty("properties").GetProperty("startTime").GetDateTimeOffset();
                if(start<DateTimeOffset.UtcNow.AddMinutes(5))return No(HttpStatusCode.BadRequest,"Too soon");
                body=As(new{name,properties=new{isEnabled=true,nextRun=start,frequency=body.GetProperty("properties").GetProperty("frequency").GetString()}});
            }
            else if(kind=="jobSchedules")body=As(new{properties=new{jobScheduleId=name,runbook=body.GetProperty("properties").GetProperty("runbook"),schedule=body.GetProperty("properties").GetProperty("schedule"),parameters=body.GetProperty("properties").GetProperty("parameters")}});
            Things[path]=body;
            return Json(body,HttpStatusCode.Created);
        }
        if(!Things.TryGetValue(path,out var thing))return No(HttpStatusCode.NotFound,"");
        if(request.Method==HttpMethod.Patch)
        {
            var body=JsonSerializer.Deserialize<JsonElement>(text);
            if(kind=="runbooks" && !body.TryGetProperty("tags",out _)){Linked=body.GetProperty("properties").GetProperty("runtimeEnvironment").GetString()!;return Json(new{});}
            if(kind=="schedules")Things[path]=As(new{name,properties=new{isEnabled=body.GetProperty("properties").GetProperty("isEnabled").GetBoolean(),nextRun=DateTimeOffset.UtcNow.AddHours(1),frequency="Hour"}});
            else Things[path]=As(new{tags=body.GetProperty("tags")});
            return Json(Things[path]);
        }
        if(kind=="packages")return Json(new{properties=new{provisioningState=++packageReads<3?"Creating":"Succeeded"}});
        if(kind=="automationAccounts")return Json(new{location="East US",properties=new{state="Ok"}});
        if(kind=="runbooks")return Json(new{tags=thing.GetProperty("tags"),location="eastus",properties=new{runtimeEnvironment=Linked,state=States.Contains(path)?Drafts[path]==Live[path]?"Published":"Edit":"New"}});
        return Json(thing);
    }
}

// The external tenant: people without a name, and app registrations with their approvals.
internal sealed class JobTenant:HttpMessageHandler
{
    internal static readonly Guid Tenant=Guid.Parse("77777777-7777-7777-7777-777777777777");
    static readonly Guid GraphService=Guid.NewGuid();
    static readonly string[] Offered=["User.Read.All","GroupMember.Read.All","Application.Read.All",Graph.MfaScope,"GroupMember.ReadWrite.All","User.ReadUpdate.All"];
    static readonly Dictionary<string,Guid> Roles=Offered.ToDictionary(r=>r,_=>Guid.NewGuid());
    internal sealed class App{internal Guid Id=Guid.NewGuid(),Client=Guid.NewGuid(),Service;internal string Name="";internal string[] Tags=[];internal JsonElement Needs,Redirects;internal JsonElement[] Keys=[];internal HashSet<string> Granted=[];}
    internal readonly List<App> Apps=[];
    internal readonly List<string> Writes=[];
    internal int Slow=1;
    internal UnknownPerson[] People=NameChecks.People;

    internal Graph Directory()
    {
        var graph=new Graph(new HttpClient(new Graph.Watch(this)),_=>Task.FromResult("graph"),Tenant);
        Task.Run(()=>graph.VerifyTenant(default)).GetAwaiter().GetResult();
        return graph;
    }
    internal static string[] Asked(App app)=>[..app.Needs.EnumerateArray().Single().GetProperty("resourceAccess").EnumerateArray().Select(a=>Roles.Single(r=>r.Value==a.GetProperty("id").GetGuid()).Key)];
    // What an administrator does on Microsoft's page.
    internal bool Approve(Guid client){var app=Apps.Single(a=>a.Client==client);app.Granted=[..Asked(app)];return true;}

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        static HttpResponseMessage Json(object value,HttpStatusCode code=HttpStatusCode.OK)=>new(code){Content=JsonContent.Create(value)};
        if(request.RequestUri!.Host!="graph.microsoft.com" || request.Headers.Authorization?.Parameter!="graph")throw new Exception("Graph token or address went astray");
        string path=request.RequestUri.AbsolutePath[6..],query=Uri.UnescapeDataString(request.RequestUri.Query);
        string text=request.Content==null?"":await request.Content.ReadAsStringAsync(ct);
        if(text.Contains("PRIVATE") || text.Contains("base64Value"))throw new Exception("A private key was sent to Entra");
        object Show(App a)=>new{id=a.Id,appId=a.Client,displayName=a.Name,tags=a.Tags,requiredResourceAccess=a.Needs,keyCredentials=a.Keys};
        if(request.Method!=HttpMethod.Get)
        {
            Writes.Add(request.Method+" "+path.Split('/')[0]);
            var body=JsonSerializer.Deserialize<JsonElement>(text);
            if(path=="applications")
            {
                var made=new App{Name=body.GetProperty("displayName").GetString()!,Tags=[..body.GetProperty("tags").EnumerateArray().Select(t=>t.GetString()!)],Needs=body.GetProperty("requiredResourceAccess"),Redirects=body.GetProperty("publicClient")};
                if(body.TryGetProperty("passwordCredentials",out _))throw new Exception("No secrets");
                Apps.Add(made);
                return Json(Show(made),HttpStatusCode.Created);
            }
            if(path=="servicePrincipals")
            {
                // Entra often doesn't know a new app for a moment.
                if(Slow-->0)return Json(new{error=new{code="Request_BadRequest",message="Not yet"}},HttpStatusCode.BadRequest);
                var app=Apps.Single(a=>a.Client==body.GetProperty("appId").GetGuid());
                app.Service=Guid.NewGuid();
                return Json(new{id=app.Service},HttpStatusCode.Created);
            }
            var one=Apps.Single(a=>path=="applications/"+a.Id);
            if(body.TryGetProperty("requiredResourceAccess",out var needs))one.Needs=needs;
            if(body.TryGetProperty("keyCredentials",out var keys))
            {
                one.Keys=[..keys.EnumerateArray()];
                foreach(var key in one.Keys){using var read=X509CertificateLoader.LoadCertificate(Convert.FromBase64String(key.GetProperty("key").GetString()!));if(read.HasPrivateKey)throw new Exception("Private key in Entra");}
            }
            return new(HttpStatusCode.NoContent);
        }
        if(path=="organization")return Json(new{value=new[]{new{id=Tenant,displayName="Contoso External",tenantType="CIAM",verifiedDomains=new[]{new{isDefault=true,name="contosoexternal.onmicrosoft.com"}}}}});
        if(path=="users")return Json(new{value=People.Select(p=>new{id=p.Id,displayName="unknown",givenName=p.First,surname=p.Last})});
        if(path=="applications")return Json(new{value=Apps.Where(a=>a.Tags.Any(t=>query.Contains($"'{t}'"))).Select(a=>new{id=a.Id})});
        if(path.StartsWith("applications"))return Apps.FirstOrDefault(a=>path=="applications/"+a.Id || path==$"applications(appId='{a.Client}')") is {} found?Json(Show(found)):Json(new{error=new{code="Request_ResourceNotFound"}},HttpStatusCode.NotFound);
        if(path.StartsWith("servicePrincipals(appId='00000003-"))return Json(new{id=GraphService,appRoles=Roles.Select(r=>new{id=r.Value,value=r.Key,isEnabled=true})});
        if(path=="servicePrincipals")return Json(new{value=Apps.Where(a=>query.Contains(a.Client.ToString()) && a.Service!=default).Select(a=>new{id=a.Service})});
        if(path.EndsWith("/appRoleAssignments"))return Json(new{value=Apps.Single(a=>path.Contains(a.Service.ToString())).Granted.Select(g=>new{resourceId=GraphService,appRoleId=Roles[g]})});
        return Json(new{value=Array.Empty<object>()});
    }
}

internal static class AzureChecks
{
    static readonly AzurePlace Place=new(AzureFake.Host,"Contoso Workforce",AzureFake.Subscription,"Identity","rg-eeid-automation","eeid-automation","eastus");

    internal static async Task Run(Action<bool,string> check)
    {
        Graph.JobPace=0;
        // ---- Names and places ----
        check(Place.Issue(JobTenant.Tenant)==null && Place.Issue(AzureFake.Host)!=null && (Place with{Account="a b"}).Issue(default)!=null && (Place with{Group="x/../y"}).Issue(default)!=null && (Place with{Region="East US"}).Issue(default)!=null &&
            (Place with{Group="existing.group(1)"}).Issue(default)==null,"The Azure target is checked, and is never the external tenant");
        Guid one=Guid.NewGuid(),two=Guid.NewGuid();
        string named=AzureJob.NameFor(SmartHandoff.Book,JobTenant.Tenant,[one,two]);
        check(named==AzureJob.NameFor(SmartHandoff.Book,JobTenant.Tenant,[two,one]) && named!=AzureJob.NameFor(SmartHandoff.Book,JobTenant.Tenant,[one]) && named!=AzureJob.NameFor(SmartHandoff.Book,Guid.NewGuid(),[one,two]) && named.Length==25,
            "The same groups in the same tenant always lead to the same job");
        var made=JobCertificate.Make(named);
        using(var pair=X509CertificateLoader.LoadPkcs12(Convert.FromBase64String(made.Private),null))
        using(var half=X509CertificateLoader.LoadCertificate(made.Public))
            check(pair.HasPrivateKey && !half.HasPrivateKey && pair.Thumbprint==half.Thumbprint && made.Thumbprint==half.Thumbprint && (made.Ends-made.Starts).TotalDays==365 && !made.ToString().Contains(made.Private[..20]),"A certificate lasts one year and only the part for Azure has the key");
        check(AzureJobs.Result("noise\nRESULT [{\"Id\":\"a\",\"Name\":\"Group [1]\",\"Add\":3,\"Remove\":2}]\n") is [{Name:"Group [1]",Add:3,Remove:2}] && AzureJobs.Result("RESULT [broken")==null && AzureJobs.Result("nothing")==null,"The numbers of a test are read from its last line");

        check(new AzureJob(SmartHandoff.Book,"a",Guid.NewGuid(),"","",true,null,["User.Read.All","GroupMember.Read.All"],null).All is ["User.Read.All","GroupMember.Read.All","GroupMember.ReadWrite.All"],"A job asks for reading and changing together");

        // ---- From nothing to a running job ----
        var fake=new AzureFake{Registered=false,Wrapped=true};
        var tenant=new JobTenant();
        var graph=tenant.Directory();
        var azure=fake.Client((id,ct)=>Task.FromResult("arm-"+id));
        var jobs=new AzureJobs(azure);
        var hand=new NameHandoff(JobTenant.Tenant,"Contoso External",false,false,true);
        var job=new AzureJob(NameHandoff.Book,AzureJob.NameFor(NameHandoff.Book,JobTenant.Tenant,[]),JobTenant.Tenant,"Contoso External","Unknown display names",true,hand.Runbook(),["User.Read.All"],null);
        check((await azure.Subscriptions(AzureFake.Host,default)).Single().Name=="Identity" && (await azure.Automation(AzureFake.Host,AzureFake.Subscription,default)) is {Ready:false,Regions:[{Id:"eastus"},{Id:"westeurope"}]},"Only usable subscriptions and regions are offered, also after a busy answer");
        check(await azure.Lacks(AzureFake.Host,"/subscriptions/"+AzureFake.Subscription,["Microsoft.Automation/automationAccounts/write"],default) is [] &&
            await azure.Lacks(AzureFake.Host,"/subscriptions/"+AzureFake.Subscription,["Microsoft.Authorization/roleAssignments/write"],default) is {Length:1},"Missing rights in Azure are found before anything is created");
        check(await graph.FindJobApp(job.Name,default)==null && fake.Writes.Count==0 && tenant.Writes.Count==0,"Looking changes nothing");
        var app=await graph.CreateJobApp(job.Name,job.Title,job.Read,default);
        check(tenant.Apps.Single() is {Keys.Length:0} registered && JobTenant.Asked(registered) is ["User.Read.All"] && registered.Redirects.GetProperty("redirectUris")[0].GetString()=="http://localhost" && app.Waiting(job.Read).Length==1 && tenant.Writes.Count(w=>w=="POST servicePrincipals")==2,
            "The app registration only asks to read, has no secret, and waits for Entra to know it");
        tenant.Approve(app.Client);
        app=(await graph.FindJobApp(job.Name,default))!;
        check(app.Waiting(job.Read).Length==0 && app.Waiting([job.Write]).Length==1,"An approval is read back from Entra");
        var state=await jobs.Look(Place,job,default);
        JobPart[] Parts()=>jobs.Parts(Place,job,state,app,(upload,ct)=>graph.RenewJobKey(app,job.Name,upload,ct));
        check(Parts().Length==6 && Parts().All(p=>p.New) && state.Book==null,"Everything is listed as new");
        fake.FailCertificate=true;
        string failed="";
        try{foreach(var part in Parts())await part.Run(default);}catch(AzureError error){failed=error.Message;}
        check(failed=="Azure says: The certificate was refused" && tenant.Apps[0].Keys.Length==0 && fake.Drafts.Count==0,"When Azure refuses the certificate, Entra doesn't keep it either");
        fake.FailCertificate=false;
        state=await jobs.Look(Place,job,default);
        check(Parts().Count(p=>p.New)==2 && Parts().Where(p=>p.New).First().Name=="Certificate","What was created before a problem is used again");
        foreach(var part in Parts().Where(p=>p.New))await part.Run(default);
        app=(await graph.JobAppFor(app.Client,job.Name,default))!;
        state=await jobs.Look(Place,job,default);
        string runbook=fake.Things.Keys.Single(k=>k.Contains("/runbooks/"));
        check(AzureJobs.Usable(state,app) && fake.Drafts[runbook]==job.Script && fake.Live.Count==0 && state.Book is {Ours:true,State:"New"} && !fake.Writes.Any(w=>w.Contains("publish") || w.Contains("chedule")),"The draft and the certificate are in place and nothing is published");
        check(fake.Certificate!.Thumbprint==state.Certificate!.Value.Thumbprint && fake.Things.Values.All(t=>!t.GetRawText().Contains("PRIVATE")),"Azure and Entra know the same certificate");

        fake.Linked="PowerShell-5.1";
        await Parts()[^1].Run(default);
        check(fake.Linked==Deployment.DefaultRuntime,"A job linked to another runtime goes back to PowerShell 7.4");

        // ---- The test ----
        fake.Result="RESULT [{\"Id\":\""+JobTenant.Tenant+"\",\"Name\":\"Display names\",\"Add\":2}]";
        List<string> told=[];
        var run=await jobs.Test(Place,job,app.Client,told.Add,default);
        check(run is {Status:"Completed",Problem:"",Counts:[{Add:2,Remove:null}],Notes:["A note from the job"]} && told.Contains("The test is running"),"The test reports its numbers and notes, whichever way Azure takes the request");
        check(!fake.Tested.GetProperty("parameters").TryGetProperty("ApplyTo",out _) && fake.Tested.GetProperty("parameters").GetProperty("ClientId").GetString()==app.Client.ToString(),"A test is never told to apply");
        (fake.TestStatus,fake.TestProblem)=("Failed","AADSTS700027: not found");
        run=await jobs.Test(Place,job,app.Client,_=>{},default);
        check(run.Status=="Failed" && MainWindow.Advice(run.Problem).Contains("five minutes"),"A failed test says what to do");

        // ---- On, pause, renew ----
        await graph.AskForJob(app,job.Name,[job.Write],default);
        check(JobTenant.Asked(tenant.Apps[0]).Order().SequenceEqual(new[]{job.Write,"User.Read.All"}.Order()) && !tenant.Apps[0].Granted.Contains(job.Write),"A job from an earlier setup can still ask for the permission it lacks");
        List<int> steps=[];
        fake.FailOn="/jobSchedules";
        try{await jobs.TurnOn(Place,job,app.Client,steps.Add,default);check(false,"A problem is reported");}catch(AzureError){check(steps.SequenceEqual([0,1,2]),"A problem while turning on is reported");}
        fake.FailOn="";
        var first=await jobs.TurnOn(Place,job,app.Client,_=>{},default);
        var link=fake.Things.Single(t=>t.Key.Contains("/jobSchedules/")).Value.GetProperty("properties");
        check(link.GetProperty("parameters").GetProperty("ApplyTo").GetString()==JobTenant.Tenant.ToString() && link.GetProperty("schedule").GetProperty("name").GetString()==job.Schedule && fake.Live[runbook]==job.Script && first>DateTimeOffset.UtcNow.AddMinutes(10),"Turning on publishes the tested draft and connects one schedule");
        int before=fake.Writes.Count;
        await jobs.TurnOn(Place,job,app.Client,_=>{},default);
        check(fake.Writes.Count==before,"Turning on again changes nothing");
        await jobs.TurnOn(Place,job with{Hourly=false},app.Client,_=>{},default);
        check(fake.Things.Count(t=>t.Key.Contains("/jobSchedules/"))==1 && fake.Things.Single(t=>t.Key.Contains("/jobSchedules/")).Value.GetRawText().Contains(job.Name+"-Daily"),"A new schedule replaces the old one, so the job never runs twice");
        var found=await jobs.Find(AzureFake.Host,"Contoso Workforce",JobTenant.Tenant,default);
        check(found is [{Enabled:true,LastStatus:"Completed",Next:not null,CertificateEnds:not null} health] && health.Client==app.Client && health.Job.Title==job.Title && (await jobs.Find(AzureFake.Host,"",JobTenant.Tenant,default)).Length==1,"A job is found again from Azure alone");
        await jobs.Switch(found[0].Place,found[0].ScheduleName!,false,default);
        check((await jobs.Health(found[0].Place,job.Name,JobTenant.Tenant,default))!.Enabled==false && await jobs.Health(found[0].Place,job.Name,Guid.NewGuid(),default)==null,"Pausing is confirmed by Azure, and another tenant's job is ignored");
        string old=fake.Certificate.Thumbprint;
        fake.FailCertificate=true;
        try{await graph.RenewJobKey(app,job.Name,c=>jobs.Upload(Place,job.Name,c,default),default);}catch(AzureError){}
        check((await graph.JobAppFor(app.Client,job.Name,default))!.Keys.SequenceEqual([old]),"A failed renewal leaves the old certificate working");
        fake.FailCertificate=false;
        await graph.RenewJobKey(app,job.Name,c=>jobs.Upload(Place,job.Name,c,default),default);
        check(fake.Certificate.Thumbprint!=old && (await graph.JobAppFor(app.Client,job.Name,default))!.Keys.SequenceEqual([fake.Certificate.Thumbprint]),"Renewing leaves only the new certificate");

        // ---- Things made by others ----
        string theirs=runbook;
        fake.Things[theirs]=JsonSerializer.SerializeToElement(new{tags=new{owner="someone"}});
        before=fake.Writes.Count;
        state=await jobs.Look(Place,job,default);
        string refused="";
        try{await Parts()[^1].Run(default);}catch(InvalidDataException error){refused=error.Message;}
        try{await jobs.TurnOn(Place,job,app.Client,_=>{},default);refused="";}catch(InvalidDataException){}
        check(state.Book is {Ours:false} && refused.Contains("didn’t make") && fake.Writes.Count==before,"A runbook made by someone else is never changed");
        tenant.Apps[0].Tags=["other"];
        try{await graph.JobAppFor(app.Client,job.Name,default);check(false,"Another app was used");}catch(InvalidDataException){check(true,"An app registration made for something else is never used");}

        // ---- The rule comes back from the job ----
        var saved=new SavedRule(JobTenant.Tenant,one,true,10000,false,[new(SmartChecks.Prefix+"CustomerType","String","Equals","it's"),new("mfaPasskey","Boolean","Equals","true")],[new(one,"First","it's"),new(two,"Second","Vendor")],true,25);
        var back=MainWindow.ReadJobRule(SmartHandoff.Runbook(saved));
        check(back is {Any:true,RemoveLimit:25,Groups.Length:2} && back.Groups[0].Conditions[0].Value=="it's" && back.Groups[1].Conditions[0].Value=="Vendor" && back.Groups[1].Conditions[1] is {Attribute:"mfaPasskey",Value:"true"} && MainWindow.ReadJobRule("edited")==null,"A job's rule can be read back and changed");
    }

    // The real sign-in helper in a real PowerShell, with a made-up Az.Accounts module instead of Microsoft's.
    internal static async Task Session(Action<bool,string> check)
    {
        // Microsoft's own module would open a browser, so a computer that has it is left out.
        string home=Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),programs=Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if(new[]{Path.Combine(home,"PowerShell"),Path.Combine(programs,"PowerShell"),Path.Combine(programs,"WindowsPowerShell"),Path.Combine(programs,"PowerShell","7")}.Any(p=>Directory.Exists(Path.Combine(p,"Modules","Az.Accounts"))))
        {
            Console.WriteLine("SKIP The Azure sign-in helper. This computer has the real Az.Accounts module.");
            return;
        }
        var folder=Directory.CreateTempSubdirectory("eeid-azure-");
        string? paths=Environment.GetEnvironmentVariable("PSModulePath");
        var module=Directory.CreateDirectory(Path.Combine(folder.FullName,"Az.Accounts"));
        void Write(string version)=>File.WriteAllText(Path.Combine(module.FullName,"Az.Accounts.psd1"),$"@{{RootModule='Az.Accounts.psm1';ModuleVersion='{version}';FunctionsToExport='*'}}");
        File.WriteAllText(Path.Combine(module.FullName,"Az.Accounts.psm1"),"""
            $script:known=@{}
            function Disable-AzContextAutosave($Scope) { if ($Scope -ne 'Process') { throw 'Changes other windows' } }
            function Update-AzConfig { param([bool]$EnableLoginByWam,[string]$LoginExperienceV2,[string]$Scope) if ($Scope -ne 'Process') { throw 'Changes other windows' } }
            function Connect-AzAccount { param($Tenant,$Environment,$Scope,[switch]$SkipContextPopulation)
                Write-Host 'Please select the account'; Write-Warning 'Noise'
                if ($Tenant -eq '99999999-9999-9999-9999-999999999999') { Start-Sleep 60 }
                $script:tenant = if ($Tenant) { $Tenant } else { '44444444-4444-4444-4444-444444444444' }
                $script:known[$script:tenant] = $true }
            function Get-AzContext { @{Account=@{Id='cloud.admin@example.org'};Tenant=@{Id=$script:tenant};Environment=@{Name='AzureCloud'}} }
            function Get-AzAccessToken { param($TenantId,$ResourceUrl)
                if ($ResourceUrl -ne 'https://management.azure.com/') { throw 'Wrong resource' }
                if (!$script:known["$TenantId"]) { throw 'Sign in again' }
                @{Token=(ConvertTo-SecureString "token-$TenantId" -AsPlainText -Force);ExpiresOn=[DateTimeOffset]::UtcNow.AddHours(1)} }
            """);
        try
        {
            Write("2.0.0");
            Environment.SetEnvironmentVariable("PSModulePath",folder.FullName);
            using(var old=new AzureSession())
                try{await old.SignIn(null,default);check(false,"An old module was used");}catch(AzureModuleMissing){check(true,"A missing or old Azure module is reported, so the app can offer to install it");}
            Write("5.0.0");
            using var session=new AzureSession();
            var (account,tenant)=await session.SignIn(null,default);
            var (token,expires)=await session.Token(tenant,default);
            check(account=="cloud.admin@example.org" && tenant==AzureFake.Host && token=="token-"+tenant && expires>DateTimeOffset.UtcNow.AddMinutes(50),"The helper signs in and hands over a token on its private connection");
            try{await session.Token(AzureFake.Other,default);check(false,"A token without sign-in");}catch(AzureBrowserNeeded){check(true,"Another tenant asks for the browser first");}
            check((await session.SignIn(AzureFake.Other,default)).Tenant==AzureFake.Other && (await session.Token(AzureFake.Other,default)).Token=="token-"+AzureFake.Other,"After that, both tenants work");
            using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(1));
            var began=DateTime.UtcNow;
            try{await session.SignIn(Guid.Parse("99999999-9999-9999-9999-999999999999"),stop.Token);check(false,"Not stopped");}
            catch(OperationCanceledException){check(DateTime.UtcNow-began<TimeSpan.FromSeconds(10),"A sign-in that waits in the browser can be stopped");}
            check((await session.SignIn(null,default)).Account==account,"Signing in works again after stopping");
        }
        finally
        {
            Environment.SetEnvironmentVariable("PSModulePath",paths);
            try{folder.Delete(true);}catch(IOException){}
        }
    }
}
