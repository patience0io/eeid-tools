using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

internal sealed record GroupDetails(Guid Id,string Name,string Description,int Members,string[] Owners);

public sealed partial class Graph
{
    // Creates a custom user attribute. It can't be renamed or change type later.
    internal async Task CreateAttribute(string name,string description,bool yesNo,CancellationToken ct)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(name,@"\A[A-Za-z][A-Za-z0-9]{0,63}\z"))
            throw new InvalidDataException("Use up to 64 letters and numbers, starting with a letter.");
        if(authorize!=null)await authorize(["Organization.Read.All","Application.Read.All","IdentityUserFlow.ReadWrite.All"],ct);
        await VerifyTenant(ct);
        await Send("identity/userFlowAttributes",ct,new{displayName=name,description,dataType=yesNo?"boolean":"string"});
    }

    // Changes only the description, and only when nobody else changed it since it was shown.
    internal async Task SetGroupDescription(Guid id,string expectedText,string description,CancellationToken ct)
    {
        if(description.Length>1024)throw new InvalidDataException("The description would be longer than 1,024 characters. Shorten it in Entra first.");
        if(authorize!=null)await authorize(["Organization.Read.All","GroupMember.Read.All","Group.ReadWrite.All"],ct);
        await VerifyTenant(ct);
        var group=await GroupRead($"groups/{id}?$select={Groups.TargetFields}",ct);
        if(group.GetProperty("id").GetGuid()!=id || !Groups.Manageable(group))throw new InvalidDataException("Choose a cloud-only, assigned security group without mail or role assignment.");
        if((Property(group,"description")??"")!=expectedText)throw new InvalidDataException("The description changed. Open the group again and review it.");
        // Null clears the description.
        await Send($"groups/{id}",ct,new Dictionary<string,object?>{["description"]=description==""?null:description},HttpMethod.Patch);
    }

    internal async Task<string[]> GroupOwners(Guid id,CancellationToken ct)
    {
        List<string> names=[];
        await foreach(var owner in Pages($"groups/{id}/owners?$select=id,displayName",ct))names.Add(Property(owner,"displayName")??owner.GetProperty("id").ToString());
        return names.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
}
