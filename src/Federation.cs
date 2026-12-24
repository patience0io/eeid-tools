using System.IO;
using System.Text.Json;

namespace Eeid;

// The provider metadata describes sign-in, not the identity shape Graph actually stores.
// Compare an independently supplied subject with an existing synthetic user's identities.
internal sealed record Federation(Guid Tenant,Guid Flow,SignInProvider Provider,bool Preview)
{
    internal static Result[] Map(Import file,int email,ChangePreset preset)
    {
        int column=file.Column(preset.Subject!);
        if(file.Column("ObjectId")<0 || column<0 || column==email)
            throw new InvalidDataException($"Use distinct ObjectId, Email and {preset.Subject} columns.");
        var result=file.Map(email,-1,assess:true);
        var workforce=preset.Kind==SignInKind.Workforce;
        var subjects=file.Records.Select(row=>row[column]).ToArray();
        var repeated=subjects.GroupBy(x=>x,workforce?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal)
            .Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(workforce?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);
        for(int i=0;i<result.Length;i++)
        {
            var row=result[i];
            if(row.Status!="Unchecked")continue;
            string value=subjects[i];
            if(value.Length is 0 or >64 || value.Any(char.IsControl) || value=="replace-with-verified-subject" ||
               value.Equals(row.Person.Email,StringComparison.OrdinalIgnoreCase) ||
               workforce && (!Guid.TryParseExact(value,"D",out var id) || id==Guid.Empty || id==row.Person.SourceObjectId))
                result[i]=row with {Status="Invalid",Detail=$"Verify {preset.Subject} independently"};
            else if(repeated.Contains(value))
                result[i]=row with {Status="Duplicate",Detail="Duplicate external subject"};
            else result[i]=row with {Detail="Check a synthetic account after federated sign-in"};
        }
        return result;
    }

    internal Result Inspect(Result row,string subject,JsonElement user)
    {
        Result With(string status,string detail)=>row with {Status=status,Detail=detail};
        if(user.GetProperty("id").GetGuid()!=row.Person.SourceObjectId ||
            user.GetProperty("accountEnabled").ValueKind!=JsonValueKind.True ||
            !user.TryGetProperty("mail",out var mail) ||
            !string.Equals(mail.GetString(),row.Person.Email,StringComparison.OrdinalIgnoreCase))
            return With("Blocked","Check object ID, enabled state and contact email");
        var logins=user.GetProperty("identities").EnumerateArray()
            .Where(i=>i.GetProperty("signInType").GetString()!="userPrincipalName").ToArray();
        if(logins.Length!=1)return With("Blocked","Expected one sign-in identity");
        var login=logins[0];
        string? issuer=login.GetProperty("issuer").GetString();
        if(login.GetProperty("signInType").GetString()!="federated" || issuer=="mail")
            return With("Review","No federated pilot sign-in to verify");
        if(!string.Equals(login.GetProperty("issuerAssignedId").GetString(),subject,
            Provider.Kind==SignInKind.Workforce ? StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal))
            return With("Mismatch","Subject differs");
        if(issuer==Provider.Issuer)return With("Observed","Subject matches · exact issuer");
        if(issuer==Provider.Issuer+Tenant)return With("Observed","Subject matches · issuer with tenant suffix");
        return With("Mismatch","Subject matches · different issuer");
    }
}

public sealed partial class Graph
{
    internal async Task VerifyFederation(Federation target,CancellationToken ct)
    {
        if(target.Tenant!=expected)throw new InvalidDataException("Tenant changed. Check providers again.");
        if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All","IdentityProvider.Read.All","EventListener.Read.All"],ct);
        await VerifyTenant(ct);
        List<SignInProvider> configured=[],linked=[];
        await foreach(var item in Pages(ProviderRoot,ct,target.Preview))configured.Add(SignInProvider.Read(item));
        await foreach(var item in Pages(FlowProviders(target.Flow),ct))linked.Add(SignInProvider.Read(item));
        if(configured.Count(p=>p.Id==target.Provider.Id)!=1 || !configured.Contains(target.Provider) ||
            linked.Count(p=>p.Id==target.Provider.Id)!=1)
            throw new InvalidDataException("Provider or flow changed. Check providers again.");
    }

    internal async Task<(Result,TimeSpan?)> InspectFederation(Federation target,Result row,string subject,CancellationToken ct)
    {
        try
        {
            var user=await Profile(row.Person.SourceObjectId!.Value,["mail","accountEnabled","identities"],ct);
            return (target.Inspect(row,subject,user),null);
        }
        catch(GraphError e) when(e.Status is 429 or 408 or >=500)
        {
            return (row with {Status="Deferred",Detail="Try the read again"},e.Wait??TimeSpan.Zero);
        }
        catch(Exception) when(!ct.IsCancellationRequested)
        {
            return (row with {Status="Blocked",Detail="Cannot verify account. Check ID and read access."},null);
        }
    }
}
