using System.IO;
using System.Text.Json;

namespace Eeid;

// The people of a group who can get an email, and everyone who is left out with the reason.
internal sealed record MailGroup(Guid Id,string Name,EmailReader[] People,(string Who,string Why)[] Left)
{
    internal static readonly string[] Permissions=["GroupMember.Read.All","User.Read.All"];
    internal const string Fields="id,displayName,mail,userType,accountEnabled,identities";

    static string? Text(JsonElement item,string name)=>item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString():null;

    // The address and the way someone signs in, or why they get no email.
    internal static (EmailReader? Reader,string Why) Read(JsonElement user)
    {
        if(!user.TryGetProperty("identities",out var list) || list.ValueKind!=JsonValueKind.Array)return (null,"Couldn’t be read");
        var ids=list.EnumerateArray().Select(i=>(Type:Text(i,"signInType")??"",Issuer:Text(i,"issuer")??"",Value:Text(i,"issuerAssignedId")??"")).ToArray();
        if(!ids.Any(i=>i.Type is "emailAddress" or "userName" or "federated"))return (null,"Not a customer account");
        if(user.TryGetProperty("accountEnabled",out var on) && on.ValueKind==JsonValueKind.False)return (null,"Sign-in is turned off");
        string? mail=Text(user,"mail"),email;
        string type;
        if(ids.FirstOrDefault(i=>i.Type=="emailAddress") is {Value.Length:>0} local)(email,type)=(local.Value,"Password");
        else if(ids.FirstOrDefault(i=>i.Type=="federated" && i.Issuer.Equals("mail",StringComparison.OrdinalIgnoreCase)) is {Value.Length:>0} code)(email,type)=(code.Value,"EmailOTP");
        else if(ids.Any(i=>i.Type=="userName"))(email,type)=(mail,"Password");
        else (email,type)=(mail,ids.Any(i=>i.Type=="federated" && (i.Issuer=="ExternalAzureAD" || i.Issuer.StartsWith("https://login.microsoftonline.com/",StringComparison.OrdinalIgnoreCase)))?"Federated":"Other");
        if(email==null || !SmtpMailer.IsAddress(email))return (null,"No email address");
        // Entra calls people “unknown” when they signed up without a name.
        string name=Text(user,"displayName")?.Trim()??"";
        return (new(email,name.Equals("unknown",StringComparison.OrdinalIgnoreCase) || name.Contains('@')?"":name,type),"");
    }
}

public sealed partial class Graph
{
    internal async Task<MailGroup> ReadMailGroup(Guid id,Action<int> progress,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All",..MailGroup.Permissions],ct);
        await VerifyTenant(ct);
        var group=await GroupRead($"groups/{id}?$select=id,displayName",ct);
        if(group.GetProperty("id").GetGuid()!=id)throw new InvalidDataException("Entra returned a different group. Try again.");

        async Task<List<JsonElement>> Members(string fields)
        {
            Dictionary<Guid,JsonElement> found=[];
            await foreach(var item in Pages($"groups/{id}/members?$select={fields}&$top=999",ct))
            {
                if(!found.TryAdd(item.GetProperty("id").GetGuid(),item.Clone()))throw new InvalidDataException("The group changed while it was read. Try again.");
                progress(found.Count);
            }
            return [..found.Values];
        }
        List<JsonElement> members;
        try{members=await Members(MailGroup.Fields);}
        catch(GraphError ex) when(ex.Status==400){members=await Members("id,displayName");}

        // A member list doesn’t always say how someone signs in. Those people are read by themselves.
        static bool Person(JsonElement m)=>Property(m,"@odata.type") is null or "#microsoft.graph.user";
        static bool Complete(JsonElement m)=>m.TryGetProperty("identities",out var list) && list.ValueKind==JsonValueKind.Array && list.GetArrayLength()>0 && m.TryGetProperty("accountEnabled",out var on) && on.ValueKind is JsonValueKind.True or JsonValueKind.False;
        Dictionary<Guid,JsonElement> read=[];
        foreach(var some in members.Where(m=>Person(m) && !Complete(m)).Select(m=>m.GetProperty("id").GetGuid()).Chunk(15))
            await foreach(var user in Pages($"users?$filter=id in ({string.Join(",",some.Select(u=>$"'{u}'"))})&$select={MailGroup.Fields}",ct))
            {
                read[user.GetProperty("id").GetGuid()]=user.Clone();
                progress(read.Count);
            }

        List<EmailReader> people=[];
        List<(string,string)> left=[];
        HashSet<string> addresses=new(StringComparer.OrdinalIgnoreCase);
        foreach(var member in members)
        {
            var key=member.GetProperty("id").GetGuid();
            var item=read.GetValueOrDefault(key,member);
            string who=Property(item,"displayName") is {Length:>0} shown?shown:key.ToString();
            if(!Person(member)){left.Add((who,Property(member,"@odata.type")=="#microsoft.graph.group"?"A group inside this group. Choose it separately":"Not a person"));continue;}
            var (reader,why)=MailGroup.Read(item);
            if(reader==null)left.Add((who,why));
            else if(!addresses.Add(reader.Email))left.Add((who,"Same address as someone else in the group"));
            else people.Add(reader);
        }
        ct.ThrowIfCancellationRequested();
        return new(id,Property(group,"displayName")??id.ToString(),
            [..people.OrderBy(p=>p.Name==""?p.Email:p.Name,StringComparer.CurrentCultureIgnoreCase)],[..left.OrderBy(l=>l.Item2,StringComparer.Ordinal).ThenBy(l=>l.Item1,StringComparer.CurrentCultureIgnoreCase)]);
    }
}
