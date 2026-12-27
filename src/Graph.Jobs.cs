using System.IO;
using System.Net.Http;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Eeid;

// The app registration a job signs in with. Asked is what it is set up for, Granted what an administrator approved.
internal sealed record JobApp(Guid Object,Guid Client,Guid? Enterprise,string Name,string[] Asked,string[] Granted,string[] Keys)
{
    internal string[] Waiting(IEnumerable<string> wanted)=>[..wanted.Except(Granted,StringComparer.OrdinalIgnoreCase)];
    internal string EntraPage=>"https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationMenuBlade/~/CallAnAPI/appId/"+Client;
}

public sealed partial class Graph
{
    const string GraphApp="00000003-0000-0000-c000-000000000000",JobTag="EEIDToolsJob:";
    Dictionary<string,Guid>? jobRoles;
    Guid graphEnterprise;

    // Application permissions have their own IDs, which Graph lists on its service principal.
    async Task<Dictionary<string,Guid>> JobRoles(CancellationToken ct)
    {
        if(jobRoles!=null)return jobRoles;
        var item=await Send($"servicePrincipals(appId='{GraphApp}')?$select=id,appRoles",ct);
        graphEnterprise=item.GetProperty("id").GetGuid();
        return jobRoles=item.GetProperty("appRoles").EnumerateArray().Where(r=>r.GetProperty("isEnabled").GetBoolean()).GroupBy(r=>r.GetProperty("value").GetString()??"").ToDictionary(g=>g.Key,g=>g.First().GetProperty("id").GetGuid());
    }

    async Task JobAccess(bool write,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All",write?"Application.ReadWrite.All":"Application.Read.All"],ct);
        await VerifyTenant(ct);
    }

    internal async Task<JobApp?> FindJobApp(string job,CancellationToken ct)
    {
        await JobAccess(false,ct);
        await foreach(var item in Pages($"applications?$filter={Uri.EscapeDataString($"tags/any(t:t eq '{JobTag+job}')")}&$select=id&$count=true",ct))
            return await ReadJobApp($"applications/{item.GetProperty("id").GetGuid()}",job,ct);
        return null;
    }

    internal async Task<JobApp?> JobAppFor(Guid client,string job,CancellationToken ct)
    {
        await JobAccess(false,ct);
        try{return await ReadJobApp($"applications(appId='{client}')",job,ct);}
        catch(GraphError error) when(error.Status==404){return null;}
    }

    const string JobFields="?$select=id,appId,displayName,tags,requiredResourceAccess,keyCredentials";

    async Task<JobApp> ReadJobApp(string path,string job,CancellationToken ct)
    {
        var roles=(await JobRoles(ct)).ToDictionary(r=>r.Value,r=>r.Key);
        var app=await Send(path+JobFields,ct);
        // Only an app registration made for this job is ever used or changed.
        if(!app.GetProperty("tags").EnumerateArray().Any(t=>t.GetString()==JobTag+job))throw new InvalidDataException("The app registration wasn’t made for this job.");
        var client=app.GetProperty("appId").GetGuid();
        if(client==ConnectedClient)throw new InvalidDataException("A job needs its own app registration.");
        Guid? enterprise=null;
        await foreach(var item in Pages($"servicePrincipals?$filter=appId eq '{client}'&$select=id",ct))enterprise=item.GetProperty("id").GetGuid();
        List<string> granted=[];
        if(enterprise is {} id)
            await foreach(var grant in Pages($"servicePrincipals/{id}/appRoleAssignments",ct))
                if(grant.GetProperty("resourceId").GetGuid()==graphEnterprise && roles.GetValueOrDefault(grant.GetProperty("appRoleId").GetGuid()) is {} name)granted.Add(name);
        var asked=app.GetProperty("requiredResourceAccess").EnumerateArray().Where(r=>Property(r,"resourceAppId")==GraphApp).SelectMany(r=>r.GetProperty("resourceAccess").EnumerateArray())
            .Select(a=>roles.GetValueOrDefault(a.GetProperty("id").GetGuid())).OfType<string>();
        return new(app.GetProperty("id").GetGuid(),client,enterprise,Property(app,"displayName")??"",[..asked],[..granted],
            [..app.GetProperty("keyCredentials").EnumerateArray().Select(Print).Where(k=>k!="")]);
    }

    // The thumbprint comes from the certificate itself. Without it, Graph's own note of it has to do.
    static string Print(JsonElement key)
    {
        string noted=Property(key,"customKeyIdentifier")??"";
        try
        {
            if(Property(key,"key") is {Length:>0} data){using var known=X509CertificateLoader.LoadCertificate(Convert.FromBase64String(data));return known.Thumbprint;}
            return noted.Length==40 && noted.All(char.IsAsciiHexDigit)?noted.ToUpperInvariant():Convert.ToHexString(Convert.FromBase64String(noted));
        }
        catch(Exception error) when(error is FormatException or System.Security.Cryptography.CryptographicException){return "";}
    }

    async Task<object> Requirement(IEnumerable<string> permissions,CancellationToken ct)
    {
        var roles=await JobRoles(ct);
        return new[]{new{resourceAppId=GraphApp,resourceAccess=permissions.Distinct().Select(p=>new{id=roles.TryGetValue(p,out var role)?role:throw new InvalidDataException($"This tenant doesn’t offer the permission {p}."),type="Role"}).ToArray()}};
    }

    // A new app registration is not known everywhere right away.
    async Task<JsonElement> Soon(Func<Task<JsonElement>> send,CancellationToken ct)
    {
        for(int attempt=1;;attempt++)
            try{return await send();}
            catch(GraphError error) when(attempt<6 && (error.Status is 400 or 404)){await Task.Delay(TimeSpan.FromSeconds(JobPace*attempt),ct);}
    }
    internal static double JobPace=2;

    // No secret and no permission that anyone approved yet.
    internal async Task<JobApp> CreateJobApp(string job,string title,string[] permissions,CancellationToken ct)
    {
        await JobAccess(true,ct);
        var needs=await Requirement(permissions,ct);
        string name="EEID job · "+title;
        var app=await Send("applications",ct,new{displayName=name.Length>120?name[..120]:name,signInAudience="AzureADMyOrg",tags=new[]{JobTag+job},
            notes="Used only by the Azure Automation job "+job+". Made with "+Product.Name+".",publicClient=new{redirectUris=new[]{"http://localhost"}},requiredResourceAccess=needs});
        Guid id=app.GetProperty("id").GetGuid(),client=app.GetProperty("appId").GetGuid();
        var enterprise=await Soon(()=>Send("servicePrincipals",ct,new{appId=client,tags=new[]{"WindowsAzureActiveDirectoryIntegratedApp","HideApp"}}),ct);
        return new(id,client,enterprise.GetProperty("id").GetGuid(),name,permissions,[],[]);
    }

    internal async Task AskForJob(JobApp app,string job,IEnumerable<string> permissions,CancellationToken ct)
    {
        await JobAccess(true,ct);
        var now=await ReadJobApp($"applications/{app.Object}",job,ct);
        await Send($"applications/{app.Object}",ct,new{requiredResourceAccess=await Requirement(now.Asked.Concat(permissions),ct)},HttpMethod.Patch);
    }

    // The old certificate works until the new one is in Azure. If that fails, the old one stays.
    internal async Task RenewJobKey(JobApp app,string job,Func<JobCertificate,Task> upload,CancellationToken ct)
    {
        await JobAccess(true,ct);
        string path=$"applications/{app.Object}";
        await Soon(async()=>{await ReadJobApp(path,job,ct);return default;},ct);
        var old=(await Send(path+JobFields,ct)).GetProperty("keyCredentials").EnumerateArray().Where(k=>Property(k,"key") is {Length:>0}).Select(k=>(object)k.Clone()).ToArray();
        var made=JobCertificate.Make(job);
        object key=new{type="AsymmetricX509Cert",usage="Verify",key=Convert.ToBase64String(made.Public),displayName="CN="+job,startDateTime=made.Starts,endDateTime=made.Ends};
        Task Save(object[] keys)=>Soon(()=>Send(path,ct,new{keyCredentials=keys},HttpMethod.Patch),ct);
        await Save([..old,key]);
        try{await upload(made);}
        catch(Exception)
        {
            try{await Save(old);}
            catch(Exception error) when(error is GraphError or HttpRequestException or OperationCanceledException){ /* A certificate nobody has the key for. The next try replaces it. */ }
            throw;
        }
        if(old.Length>0)await Save([key]);
    }
}
