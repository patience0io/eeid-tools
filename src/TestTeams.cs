using System.IO;

namespace Eeid;

internal static class TestTeams
{
    internal static string Name(string flow)=>"EEID Testers - User Sign-In - "+flow;

    // The app and its group were made together, so an older app belongs to a group with the older name.
    internal static string? For(string? app)=>
        app?.StartsWith(Companion.Validation,StringComparison.OrdinalIgnoreCase)==true?Name(app[Companion.Validation.Length..]):
        app?.StartsWith(Companion.OldValidation,StringComparison.OrdinalIgnoreCase)==true?"EEID Testers - OIDC - "+app[Companion.OldValidation.Length..]:null;
    internal static string? For(InventoryItem? app)=>For(app?.Fields.GetValueOrDefault("Registration name")) ??
        For(app?.Fields.GetValueOrDefault("Enterprise name")) ?? For(app?.Name);

    internal static bool Allow(string? expected,string actual,Guid id,HashSet<Guid>? operators)=>
        expected==null || (id!=Guid.Empty && expected==actual && operators!=null && !operators.Contains(id));

    internal const string Warning="Keep testers out of operator groups. Create and assign the dedicated group, add synthetic testers, then review unassignment of the old group. Verify all other uses first.";
}

public sealed partial class Graph
{
    // Use actual assignment IDs to protect operators even if their group is renamed.
    internal async Task<HashSet<Guid>> OperatorGroups(CancellationToken ct)
    {
        string filter=string.Join(" or ",Product.Clients.Select(n=>$"displayName eq '{n}'"));
        if(ConnectedClient!=Guid.Empty)filter+=$" or appId eq '{ConnectedClient}'";
        HashSet<Guid> result=[];
        bool found=false;
        await foreach(var app in Pages("servicePrincipals?$select=id,appId&$filter="+Uri.EscapeDataString(filter),ct))
        {
            var id=app.GetProperty("id").GetGuid();
            if(id==Guid.Empty)throw new InvalidDataException("Missing enterprise app ID.");
            if(app.GetProperty("appId").GetGuid()==ConnectedClient)found=true;
            await foreach(var grant in Pages($"servicePrincipals/{id}/appRoleAssignedTo?$select=principalId,principalType,resourceId",ct))
            {
                if(grant.GetProperty("resourceId").GetGuid()!=id)throw new InvalidDataException("Unexpected assignment.");
                if(grant.GetProperty("principalType").GetString()=="Group")result.Add(grant.GetProperty("principalId").GetGuid());
            }
        }
        if(!found)throw new InvalidDataException("Could not verify operator assignments.");
        return result;
    }
}

public partial class MainWindow
{
    string? testerName;
    HashSet<Guid>? operatorGroups;
    async Task CheckTestAccess(InventoryItem app,CancellationToken ct)
    {
        testerName=TestTeams.For(app);
        operatorGroups=null;
        if(testerName==null || graph==null)return;
        try{operatorGroups=await graph.OperatorGroups(ct);}
        catch(OperationCanceledException){throw;}
        catch(Exception){ /* Keep reassignment and removal available. Membership shortcuts stay locked. */ }
    }
    string TestWarning=>helpDesk?"Ask someone with Full administration access to verify the dedicated tester group. Keep testers out of EEID Tools operator groups.":operatorGroups==null?"Cannot verify EEID Tools operator groups. Refresh and check Application.Read.All. Membership shortcuts are disabled.":TestTeams.Warning;
}
