using System.IO;
using System.Text.Json;

namespace Eeid;

// Files prepared from the connected tenant. Reading never changes an account.
internal sealed record CustomerFile(string Text,int Included,int Blanked,int LeftOut);
// Same is the list of those who keep their ID.
internal sealed record EligibleFile(string Text,int Included,(string Reason,int Count)[] LeftOut,string Same="",int Keeping=0);

public sealed partial class Graph
{
    static string? Property(JsonElement item,string name)=>item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString():null;
    static bool SameText(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);

    string? LocalEmail(JsonElement user)=>user.GetProperty("identities").EnumerateArray()
        .Where(i=>Property(i,"signInType")=="emailAddress" && SameText(Property(i,"issuer"),Tenant.Issuer)).Select(i=>Property(i,"issuerAssignedId")).FirstOrDefault();

    static string Cell(string value)=>value.IndexOfAny([',','"','\r','\n'])<0?value:"\""+value.Replace("\"","\"\"")+"\"";

    // Values a spreadsheet would run as a formula are left blank. A blank cell keeps the current value.
    internal static string SafeValue(string value,out bool blanked)
    {
        var start=value.TrimStart();
        blanked=start.Length>0 && ("=+@".Contains(start[0]) || start[0]=='-' && !long.TryParse(start,out _));
        return blanked?"":value;
    }

    internal async Task<CustomerFile> CurrentValues((string Header,UpdateField Field)[] columns,bool byId,Action<int> progress,CancellationToken ct)
    {
        bool username=columns.Any(c=>c.Field.Name=="Username");
        await AuthorizeUpdates(columns.Any(c=>c.Field.Extension),false,ct);
        var select=new[]{"id","userType","identities"}.Concat(columns.Where(c=>c.Field.Name!="Username").Select(c=>c.Field.Name));
        using var text=new StringWriter();
        text.WriteLine(string.Join(',',columns.Select(c=>Cell(c.Header)).Prepend(byId?"ObjectId":"Email")));
        int included=0,blanked=0,left=0;
        await foreach(var user in Pages("users?$select="+string.Join(',',select)+"&$top=500",ct))
        {
            var email=LocalEmail(user);
            // Administrators and other directory accounts are not customers.
            bool customer=Groups.HasCustomerSignIn(user);
            if(Property(user,"userType")!="Member" || !customer || !byId && (email==null || SafeValue(email,out _)!=email)){left++;continue;}
            var cells=new List<string>{Cell(byId?user.GetProperty("id").GetGuid().ToString():email!)};
            foreach(var (_,field) in columns)
            {
                string value=field.Name=="Username"?user.GetProperty("identities").EnumerateArray().Where(i=>Property(i,"signInType")=="userName").Select(i=>Property(i,"issuerAssignedId")).FirstOrDefault()??"":
                    user.TryGetProperty(field.Name,out var raw) && raw.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False?raw.ToString():"";
                cells.Add(Cell(SafeValue(value,out var unsafeText)));
                if(unsafeText)blanked++;
            }
            text.WriteLine(string.Join(',',cells));
            progress(++included);
        }
        ct.ThrowIfCancellationRequested();
        return new(text.ToString(),included,blanked,left);
    }

    // Uses the same rules as the conversion itself, so the list only holds accounts it accepts.
    internal async Task<EligibleFile> EligibleCustomers(Goal goal,Action<int> progress,CancellationToken ct)
    {
        await ProvisioningAccess(goal,false,ct);
        using var text=new StringWriter();
        text.WriteLine("ObjectId,Email");
        using var same=new StringWriter();
        same.WriteLine("ObjectId,Email");
        int included=0,read=0,keeping=0;
        var reasons=new Dictionary<string,int>();
        await foreach(var user in Pages("users?$select=id,identities,accountEnabled,userType,onPremisesSyncEnabled,mail,userPrincipalName,creationType&$top=500",ct))
        {
            progress(++read);
            var id=user.GetProperty("id").GetGuid();
            var email=goal==Goal.ToOtp?LocalEmail(user):user.GetProperty("identities").EnumerateArray()
                .Where(i=>Property(i,"signInType")=="federated" && SameText(Property(i,"issuer"),"mail")).Select(i=>Property(i,"issuerAssignedId")).FirstOrDefault();
            var issue=IsReplaced(user)?Switcher.Replaced:email==null?goal==Goal.ToOtp?"Doesn’t use a password":"Doesn’t use email codes":
                SafeValue(email,out var risky)!=email || risky?"Check the email address by hand":
                SourceIssue(user,new Person(0,email,"",null,null,"Existing",SourceObjectId:id),goal,Tenant.Issuer);
            if(issue!=null){reasons[issue]=reasons.GetValueOrDefault(issue)+1;continue;}
            text.WriteLine(id+","+Cell(email!));
            included++;
            if(!KeepsId(user,goal))continue;
            same.WriteLine(id+","+Cell(email!));
            keeping++;
        }
        ct.ThrowIfCancellationRequested();
        return new(text.ToString(),included,reasons.Select(r=>(r.Key,r.Value)).OrderByDescending(r=>r.Value).ToArray(),same.ToString(),keeping);
    }
}
