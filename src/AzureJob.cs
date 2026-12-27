using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;

namespace Eeid;

// What one run would change, or changed, in one group. Remove is null for jobs that never remove.
internal sealed record JobCount(string Id,string Name,int Add,int? Remove=null);

// A job that runs in Azure for one external tenant. Script is null for a job that is already there.
internal sealed record AzureJob(string Kind,string Name,Guid Tenant,string TenantName,string Title,bool Hourly,string? Script,string[] Read,JobCount[]? Expected)
{
    internal bool Smart=>Kind==SmartHandoff.Book;
    // An administrator approves all of these at once.
    internal string[] All=>[..Read.Append(Write).Distinct()];
    internal string Write=>Smart?"GroupMember.ReadWrite.All":"User.ReadUpdate.All";
    internal string Often=>Hourly?"every hour":"every day";
    internal string Schedule=>Name+(Hourly?"-Hourly":"-Daily");

    // The same groups always give the same name, so setting it up again finds the job that is there.
    internal static string NameFor(string kind,Guid tenant,IEnumerable<Guid> groups)=>
        kind+"-"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|',groups.Order().Prepend(tenant)))))[..8];

    internal Dictionary<string,string> Tags(Guid client)=>new(){["EEIDJob"]=Kind,["EEIDTenant"]=Tenant.ToString(),["EEIDClient"]=client.ToString(),
        ["EEIDTitle"]=Title.Length>200?Title[..200]:Title,["EEIDSchedule"]=Hourly?"Hourly":"Daily"};
}

// Made in memory and sent straight to Azure. The private part is never written to disk or shown.
internal sealed record JobCertificate(byte[] Public,string Private,string Thumbprint,DateTimeOffset Starts,DateTimeOffset Ends)
{
    internal static JobCertificate Make(string name)
    {
        using var key=RSA.Create(2048);
        var request=new CertificateRequest("CN="+name,key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature,true));
        var starts=DateTimeOffset.UtcNow.AddMinutes(-10);
        using var made=request.CreateSelfSigned(starts,starts.AddDays(365));
        var bytes=made.Export(X509ContentType.Pkcs12);
        try{return new(made.Export(X509ContentType.Cert),Convert.ToBase64String(bytes),made.Thumbprint,new(made.NotBefore.ToUniversalTime(),TimeSpan.Zero),new(made.NotAfter.ToUniversalTime(),TimeSpan.Zero));}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    // A record would print the private part.
    public override string ToString()=>"Certificate "+Thumbprint;
}

internal sealed record JobBook(string State,bool Ours,Dictionary<string,string> Tags);
// What is already in Azure.
internal sealed record JobState(bool Ready,bool Group,bool Account,bool Runtime,bool Module,(string Thumbprint,DateTimeOffset? Ends)? Certificate,JobBook? Book);
internal sealed record JobPart(string Name,string Detail,bool New,Func<CancellationToken,Task> Run);
internal sealed record JobRun(string Status,string Problem,JobCount[] Counts,string[] Notes);
// Enabled is null when the job was never turned on.
internal sealed record JobHealth(AzureJob Job,AzurePlace Place,Guid Client,bool? Enabled,DateTimeOffset? Next,string LastStatus,DateTimeOffset? Last,DateTimeOffset? CertificateEnds,string? ScheduleName);

internal sealed class AzureJobs(Azure azure)
{
    internal const string Module="Microsoft.Graph.Authentication",ModuleVersion="2.42.0";
    static readonly string[] Finished=["Completed","Failed","Stopped","Suspended","Blocked","Disconnected"];
    static string Runtime(AzurePlace p)=>$"{p.Path}/runtimeEnvironments/{Deployment.DefaultRuntime}";
    static string Book(AzurePlace p,string name)=>$"{p.Path}/runbooks/{name}";
    Task<JsonElement?> Get(AzurePlace p,string path,CancellationToken ct,string version=Azure.Version)=>azure.Send(p.Tenant,HttpMethod.Get,path,ct,version:version,optional:true);
    Task<JsonElement?> Put(AzurePlace p,string path,object body,CancellationToken ct,string version=Azure.Version,bool fresh=false)=>azure.Send(p.Tenant,HttpMethod.Put,path,ct,body,version:version,fresh:fresh);

    async Task Until(Func<Task<bool>> done,int tries,string late,CancellationToken ct)
    {
        for(int i=0;i<tries;i++)
        {
            if(await done())return;
            await Task.Delay(azure.Pace,ct);
        }
        throw new InvalidDataException(late);
    }

    static Dictionary<string,string> ReadTags(JsonElement item)=>item.TryGetProperty("tags",out var tags) && tags.ValueKind==JsonValueKind.Object?
        tags.EnumerateObject().ToDictionary(t=>t.Name,t=>t.Value.GetString()??"",StringComparer.OrdinalIgnoreCase):new(StringComparer.OrdinalIgnoreCase);
    // Only a job this app made for this tenant may be changed.
    static bool Ours(Dictionary<string,string> tags,string kind,Guid tenant)=>tags.GetValueOrDefault("EEIDJob")==kind && tags.GetValueOrDefault("EEIDTenant")==tenant.ToString();

    // ---- Setting up ----

    internal async Task<JobState> Look(AzurePlace p,AzureJob job,CancellationToken ct)
    {
        if(p.Issue(job.Tenant) is {} issue)throw new InvalidDataException(issue+".");
        bool ready=(await azure.Automation(p.Tenant,p.Subscription,ct)).Ready;
        if(await Get(p,p.GroupPath,ct,"2022-09-01")==null)return new(ready,false,false,false,false,null,null);
        if(await Get(p,p.Path,ct) is not {} account)return new(ready,true,false,false,false,null,null);
        if(!Azure.Read(account,"location").Replace(" ","").Equals(p.Region,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException($"The account {p.Account} is in another region. Choose it from the list again.");
        var runtime=await Get(p,Runtime(p),ct);
        if(runtime is {} found && (Azure.Read(found,"properties","runtime","language")!="PowerShell" || Azure.Read(found,"properties","runtime","version")!="7.4"))
            throw new InvalidDataException($"This account has a runtime environment named {Deployment.DefaultRuntime} that isn’t PowerShell 7.4. Rename or remove it in Azure first.");
        bool module=runtime!=null && await Get(p,Runtime(p)+"/packages/"+Module,ct) is {} package && Azure.Read(package,"properties","provisioningState")=="Succeeded";
        var certificate=await Get(p,p.Path+"/certificates/"+job.Name,ct);
        var book=await Get(p,Book(p,job.Name),ct);
        return new(ready,true,true,runtime!=null,module,certificate is {} c?(Azure.Read(c,"properties","thumbprint"),Azure.Time(c,"properties","expiryTime")):null,
            book is {} b?new(Azure.Read(b,"properties","state"),Ours(ReadTags(b),job.Kind,job.Tenant),ReadTags(b)):null);
    }

    // Everything the job needs, in order. What is there already is left alone, so a setup that stopped can go on.
    internal JobPart[] Parts(AzurePlace p,AzureJob job,JobState state,JobApp app,Func<Func<JobCertificate,Task>,CancellationToken,Task> renew)
    {
        List<JobPart> parts=[];
        void Part(string name,string detail,bool isNew,Func<CancellationToken,Task> run)=>parts.Add(new(name,detail,isNew,run));
        if(!state.Ready)Part("Azure Automation","Turns the service on in this subscription",true,async ct=>{
            string provider=$"/subscriptions/{p.Subscription}/providers/Microsoft.Automation";
            await azure.Send(p.Tenant,HttpMethod.Post,provider+"/register",ct,version:"2021-04-01");
            await Until(async()=>(await azure.Automation(p.Tenant,p.Subscription,ct)).Ready,60,"Azure is still turning Automation on. Wait a few minutes, then continue.",ct);
        });
        Part("Resource group",p.Group,!state.Group,ct=>Put(p,p.GroupPath,new{location=p.Region},ct,"2022-09-01",true));
        Part("Automation account",$"{p.Account} in {p.Region}",!state.Account,async ct=>{
            await Put(p,p.Path,new{name=p.Account,location=p.Region,properties=new{sku=new{name="Basic"}}},ct,fresh:true);
            await Until(async()=>await Get(p,p.Path,ct) is {} made && Azure.Read(made,"properties","state") is ""or"Ok",30,"Azure is still creating the account. Wait a minute, then continue.",ct);
        });
        Part("PowerShell 7.4 with the Graph module","Downloaded by Azure from the PowerShell Gallery",!state.Runtime || !state.Module,async ct=>{
            if(!state.Runtime)await Put(p,Runtime(p),new{location=p.Region,properties=new{runtime=new{language="PowerShell",version="7.4"},defaultPackages=new{},description="Made with "+Product.Name}},ct);
            string package=Runtime(p)+"/packages/"+Module;
            await Put(p,package,new{properties=new{contentLink=new{uri=$"https://www.powershellgallery.com/api/v2/package/{Module}/{ModuleVersion}",version=ModuleVersion}}},ct);
            await Until(async()=>{
                var now=await Get(p,package,ct);
                string at=now is {} item?Azure.Read(item,"properties","provisioningState"):"";
                if(at is "Failed" or "Canceled")throw new InvalidDataException("Azure couldn’t install the Graph module. "+Azure.Read(now!.Value,"properties","error","message"));
                return at=="Succeeded";
            },150,"Azure is still installing the Graph module. Wait a few minutes, then continue.",ct);
        });
        Part("Certificate","Made now, valid for one year. The private part goes to Azure only",!Usable(state,app),ct=>renew(made=>Upload(p,job.Name,made,ct),ct));
        bool there=state.Book!=null;
        Part(there?"New version of the job":"The job, as a draft",job.Name,true,async ct=>{
            if(job.Script==null)return;
            if(await Get(p,Book(p,job.Name),ct) is {} now)
            {
                if(!Ours(ReadTags(now),job.Kind,job.Tenant))throw new InvalidDataException($"A runbook named {job.Name} exists that this app didn’t make. Nothing was changed in it.");
                await azure.Send(p.Tenant,HttpMethod.Patch,Book(p,job.Name),ct,new{tags=job.Tags(app.Client)});
            }
            else await Put(p,Book(p,job.Name),new{location=p.Region,tags=job.Tags(app.Client),properties=new{draft=new{},runbookType="PowerShell",runtimeEnvironment=Deployment.DefaultRuntime,
                description=$"{job.Title}. For {job.TenantName}. Made with {Product.Name}."}},ct,fresh:true);
            // Only when Azure says that another runtime is linked.
            if(await Get(p,Book(p,job.Name),ct) is {} linked && Azure.Read(linked,"properties","runtimeEnvironment") is {Length:>0} other && !other.Equals(Deployment.DefaultRuntime,StringComparison.OrdinalIgnoreCase))
                await azure.Send(p.Tenant,HttpMethod.Patch,Book(p,job.Name),ct,new{properties=new{runtimeEnvironment=Deployment.DefaultRuntime}});
            await azure.Send(p.Tenant,HttpMethod.Put,Book(p,job.Name)+"/draft/content",ct,text:job.Script);
            await Until(async()=>await azure.Text(p.Tenant,Book(p,job.Name)+"/draft/content",ct) is {} saved && Same(saved,job.Script),20,"Azure hasn’t confirmed the draft yet. Wait a minute, then continue.",ct);
        });
        return [..parts];
    }

    static bool Same(string a,string b)=>a.Trim().ReplaceLineEndings("\n")==b.Trim().ReplaceLineEndings("\n");

    // The certificate in Azure works only while the app registration knows the same one.
    internal static bool Usable(JobState state,JobApp app)=>state.Certificate is {} c && app.Keys.Contains(c.Thumbprint,StringComparer.OrdinalIgnoreCase) && (c.Ends??DateTimeOffset.MaxValue)>DateTimeOffset.UtcNow.AddDays(30);

    internal async Task Upload(AzurePlace p,string name,JobCertificate made,CancellationToken ct)
    {
        await Put(p,p.Path+"/certificates/"+name,new{name,properties=new{base64Value=made.Private,thumbprint=made.Thumbprint,isExportable=false,description="Made with "+Product.Name}},ct);
        if(await Get(p,p.Path+"/certificates/"+name,ct) is not {} saved || !Azure.Read(saved,"properties","thumbprint").Equals(made.Thumbprint,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Azure didn’t confirm the certificate.");
    }

    // ---- Testing the draft. It gets no ApplyTo, so it can't change anything ----

    static Dictionary<string,string> Parameters(AzureJob job,Guid client)=>new(){["TenantId"]=job.Tenant.ToString(),["ClientId"]=client.ToString(),["CertificateName"]=job.Name};

    internal async Task<JobRun> Test(AzurePlace p,AzureJob job,Guid client,Action<string> told,CancellationToken ct)
    {
        string test=Book(p,job.Name)+"/draft/testJob";
        // Microsoft documents this request in two ways.
        object plain=new{parameters=Parameters(job,client),runOn="",runtimeEnvironment=Deployment.DefaultRuntime};
        try{await Put(p,test,plain,ct);}
        catch(AzureError error) when(error.Status==400){await Put(p,test,new{properties=plain},ct);}
        try
        {
            JsonElement now=default;
            await Until(async()=>{
                now=await Get(p,test,ct)??default;
                string status=Azure.Read(now,"status");
                told(status switch{"Running"=>"The test is running","" or "New" or "Activating" or "Queued"=>"Azure is starting the test",_=>"Reading the result"});
                return Finished.Contains(status);
            },900,"The test is taking more than an hour. Look at it in Azure.",ct);
            var (counts,notes)=await Streams(p,test+"/streams",ct);
            return new(Azure.Read(now,"status"),Azure.Read(now,"exception") is {Length:>0} exception?exception:Azure.Read(now,"status")=="Completed"?"":Azure.Read(now,"statusDetails"),counts,notes);
        }
        catch(OperationCanceledException)
        {
            try{await azure.Send(p.Tenant,HttpMethod.Post,test+"/stop",CancellationToken.None);}
            catch(AzureError){ /* It ends by itself and changes nothing. */ }
            throw;
        }
    }

    async Task<(JobCount[] Counts,string[] Notes)> Streams(AzurePlace p,string path,CancellationToken ct)
    {
        JobCount[] counts=[];
        List<string> notes=[];
        int read=0;
        await foreach(var line in azure.List(p.Tenant,path,ct))
        {
            string kind=Azure.Read(line,"properties","streamType"),id=Azure.Read(line,"properties","jobStreamId");
            if(kind is not ("Output" or "Warning" or "Error") || id=="" || ++read>200)continue;
            // The list shortens long lines.
            var full=await Get(p,$"{path}/{Uri.EscapeDataString(id)}",ct)??line;
            string text=Azure.Read(full,"properties","streamText") is {Length:>0} whole?whole:Azure.Read(full,"properties","summary");
            if(kind=="Output"){if(Result(text) is {} found)counts=found;}
            else if(text.Trim()!="")notes.Add(text.Trim());
        }
        return (counts,[..notes]);
    }

    // The runbook ends with one line for the app: RESULT and the numbers for each group.
    internal static JobCount[]? Result(string text)
    {
        int at=text.IndexOf("RESULT [",StringComparison.Ordinal);
        if(at<0)return null;
        try{return JsonSerializer.Deserialize<JobCount[]>(text[(at+7)..text.LastIndexOf(']')]+"]");}
        catch(Exception error) when(error is JsonException or ArgumentOutOfRangeException){return null;}
    }

    // ---- Turning on, pausing and renewing ----

    internal async Task<DateTimeOffset> TurnOn(AzurePlace p,AzureJob job,Guid client,Action<int> step,CancellationToken ct)
    {
        string book=Book(p,job.Name),schedule=p.Path+"/schedules/"+job.Schedule;
        async Task<JsonElement> Mine()=>await Get(p,book,ct) is {} now && Ours(ReadTags(now),job.Kind,job.Tenant)?now:throw new InvalidDataException("The job in Azure changed. Start the setup again.");
        step(0);
        if(Azure.Read(await Mine(),"properties","state")!="Published")
        {
            await azure.Send(p.Tenant,HttpMethod.Post,book+"/publish",ct);
            await Until(async()=>Azure.Read(await Mine(),"properties","state")=="Published",60,"Azure is still publishing the job. Wait a minute, then continue.",ct);
        }
        step(1);
        // Azure wants a start that is a few minutes away.
        var start=DateTimeOffset.UtcNow.AddMinutes(15);
        start=start.AddTicks(-(start.Ticks%TimeSpan.TicksPerMinute));
        if(await Get(p,schedule,ct) is {} there)
        {
            if(Azure.Read(there,"properties","isEnabled")!="True")await Switch(p,job.Schedule,true,ct);
            start=Azure.Time(there,"properties","nextRun") is {} next && next>DateTimeOffset.UtcNow?next:start;
        }
        else await Put(p,schedule,new{name=job.Schedule,properties=new{frequency=job.Hourly?"Hour":"Day",interval=1,startTime=start.ToString("yyyy-MM-ddTHH:mm:ssZ",System.Globalization.CultureInfo.InvariantCulture),timeZone="UTC",description="Made with "+Product.Name}},ct,fresh:true);
        step(2);
        var wanted=Parameters(job,client);
        wanted["ApplyTo"]=job.Tenant.ToString();
        bool linked=false;
        List<string> old=[];
        await foreach(var link in azure.List(p.Tenant,p.Path+"/jobSchedules",ct))
        {
            if(!Azure.Read(link,"properties","runbook","name").Equals(job.Name,StringComparison.OrdinalIgnoreCase))continue;
            if(!linked && Azure.Read(link,"properties","schedule","name")==job.Schedule && wanted.All(w=>Azure.Read(link,"properties","parameters",w.Key)==w.Value))linked=true;
            else if(Guid.TryParse(Azure.Read(link,"properties","jobScheduleId"),out var id))old.Add(id.ToString());
        }
        // One link only. Two would run the job twice.
        foreach(var id in old)await azure.Send(p.Tenant,HttpMethod.Delete,$"{p.Path}/jobSchedules/{id}",ct,optional:true);
        if(!linked)await Put(p,$"{p.Path}/jobSchedules/{Guid.NewGuid()}",new{properties=new{runbook=new{name=job.Name},schedule=new{name=job.Schedule},parameters=wanted}},ct);
        return start;
    }

    internal async Task Switch(AzurePlace p,string schedule,bool on,CancellationToken ct)
    {
        await azure.Send(p.Tenant,HttpMethod.Patch,p.Path+"/schedules/"+schedule,ct,new{name=schedule,properties=new{isEnabled=on}});
        if(await Get(p,p.Path+"/schedules/"+schedule,ct) is not {} now || Azure.Read(now,"properties","isEnabled")!=(on?"True":"False"))throw new InvalidDataException("Azure didn’t confirm the change. Look at the schedule in Azure.");
    }

    // The jobs this app made for one external tenant, in every subscription the person can see.
    internal async Task<JobHealth[]> Find(Guid host,string hostName,Guid external,CancellationToken ct)
    {
        List<JobHealth> found=[];
        foreach(var subscription in await azure.Subscriptions(host,ct))
            await foreach(var item in azure.List(host,$"/subscriptions/{subscription.Id}/resources?$filter="+Uri.EscapeDataString($"tagName eq 'EEIDTenant' and tagValue eq '{external}'"),ct,"2021-04-01"))
            {
                var at=System.Text.RegularExpressions.Regex.Match(Azure.Read(item,"id"),@"/resourceGroups/([^/]+)/providers/Microsoft\.Automation/automationAccounts/([^/]+)/runbooks/([^/]+)\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if(!at.Success)continue;
                var place=new AzurePlace(host,hostName,Guid.Parse(subscription.Id),subscription.Name,at.Groups[1].Value,at.Groups[2].Value,Azure.Read(item,"location").Replace(" ","").ToLowerInvariant());
                if(await Health(place,at.Groups[3].Value,external,ct) is {} job)found.Add(job);
            }
        return [..found.OrderBy(j=>j.Job.Title)];
    }

    internal async Task<JobHealth?> Health(AzurePlace p,string name,Guid external,CancellationToken ct)
    {
        if(await Get(p,Book(p,name),ct) is not {} book)return null;
        var tags=ReadTags(book);
        if(tags.GetValueOrDefault("EEIDJob") is not ({} kind and (SmartHandoff.Book or NameHandoff.Book)) || !Ours(tags,kind,external) || !Guid.TryParse(tags.GetValueOrDefault("EEIDClient"),out var client))return null;
        var job=new AzureJob(kind,name,external,"",tags.GetValueOrDefault("EEIDTitle")??name,tags.GetValueOrDefault("EEIDSchedule")!="Daily",null,[],null);
        string? schedule=null;
        await foreach(var link in azure.List(p.Tenant,p.Path+"/jobSchedules",ct))
            if(Azure.Read(link,"properties","runbook","name").Equals(name,StringComparison.OrdinalIgnoreCase))schedule=Azure.Read(link,"properties","schedule","name");
        var plan=schedule==null?null:await Get(p,p.Path+"/schedules/"+schedule,ct);
        // The newest page is enough to see how the last run went.
        JsonElement last=default;
        DateTimeOffset? when=null;
        await foreach(var run in azure.List(p.Tenant,p.Path+"/jobs",ct,pages:1))
            if(Azure.Read(run,"properties","runbook","name").Equals(name,StringComparison.OrdinalIgnoreCase) && Azure.Time(run,"properties","creationTime") is {} made && !(made<=when))(last,when)=(run,made);
        var certificate=await Get(p,p.Path+"/certificates/"+name,ct);
        return new(job,p,client,plan is {} s?Azure.Read(s,"properties","isEnabled")=="True":null,plan is {} n?Azure.Time(n,"properties","nextRun"):null,
            Azure.Read(last,"properties","status"),when,certificate is {} c?Azure.Time(c,"properties","expiryTime"):null,schedule);
    }

    internal async Task<string> Script(AzurePlace p,string name,CancellationToken ct)=>await azure.Text(p.Tenant,Book(p,name)+"/content",ct) is {Length:>0} live?live:
        await azure.Text(p.Tenant,Book(p,name)+"/draft/content",ct)??throw new InvalidDataException("Azure didn’t return the job.");
}
