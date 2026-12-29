using System.Text.Json;

namespace Eeid;

internal enum LookupKind { SecurityGroups, Applications, UserFlows }

internal sealed record DirectoryChoice(Guid Id,string Name,string Alias="")
{
    public string Identifier=>Id.ToString();
    public bool Matches(string query)=>Name.Contains(query,StringComparison.OrdinalIgnoreCase) ||
        Alias.Contains(query,StringComparison.OrdinalIgnoreCase) || Identifier.Contains(query,StringComparison.OrdinalIgnoreCase);
    public override string ToString()=>Name+"  "+Identifier;
}

public sealed partial class Graph
{
    internal static string LookupScope(LookupKind kind)=>kind switch {
        LookupKind.Applications=>"Application.Read.All",
        LookupKind.UserFlows=>"EventListener.Read.All",
        _=>"GroupMember.Read.All"
    };

    internal async Task<DirectoryChoice[]> LookupTargets(LookupKind kind, Action<int> progress, CancellationToken ct)
    {
        if (authorize!=null) await authorize(["Organization.Read.All",LookupScope(kind)],ct);
        await VerifyTenant(ct);
        bool apps=kind==LookupKind.Applications;
        string[] queries=kind switch {
            LookupKind.UserFlows=>[FlowPath],
            LookupKind.Applications=>["servicePrincipals?$select=appId,displayName,servicePrincipalType","applications?$select=appId,displayName&$top=999"],
            _=>[$"groups?$select={Groups.TargetFields}&$top=999"]
        };
        var found=new Dictionary<Guid,DirectoryChoice>();
        foreach (var query in queries)
        {
            await foreach (var item in Pages(query,ct))
            {
                if (kind==LookupKind.SecurityGroups && !Groups.Manageable(item)) continue;
                if (kind==LookupKind.UserFlows && (!item.TryGetProperty("@odata.type",out var flowType) ||
                    !string.Equals(flowType.GetString(),FlowType,StringComparison.OrdinalIgnoreCase))) continue;
                if (apps && item.TryGetProperty("servicePrincipalType",out var type) && type.GetString()=="ManagedIdentity") continue;
                if (!item.TryGetProperty(apps ? "appId" : "id",out var key) || key.ValueKind!=JsonValueKind.String ||
                    !key.TryGetGuid(out var id) || id==Guid.Empty) continue;
                string? name=item.TryGetProperty("displayName",out var display) ? display.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (found.TryGetValue(id,out var existing))
                {
                    if (apps && existing.Name!=name) found[id]=existing with {Alias=name};
                }
                else found.Add(id,new(id,name));
            }
            progress(found.Count);
        }
        ct.ThrowIfCancellationRequested();
        return found.Values.OrderBy(x=>x.Name,StringComparer.OrdinalIgnoreCase).ThenBy(x=>x.Id).ToArray();
    }
}

public partial class MainWindow
{
    void ConfigurePickers()
    {
        GroupId.Configure(graph?.Tenant.Id,LookupKind.SecurityGroups);
        AccessPicker.Configure(graph?.Tenant.Id,LookupKind.SecurityGroups);
        FlowId.Configure(graph?.Tenant.Id,LookupKind.UserFlows);
        ReportId.Configure(graph?.Tenant.Id,LookupKind.Applications);
    }

    async void FindTargets(object? sender,EventArgs e)
    {
        if (graph is not { } directory || running!=null || sender is not DirectoryPicker picker) return;
        var kind=picker.Kind;
        var scope=Graph.LookupScope(kind);
        var noun=picker.Noun+"s";
        DirectoryChoice[]? choices=null;
        await Busy(log:"Loading a list to choose from",message:$"Loading {noun} from {directory.Tenant.Name}…",action:async ct=>{
            try
            {
                choices=await directory.LookupTargets(kind,n=>Status.Text=$"Loaded {n:N0} {noun}…",ct);
                if (ct.IsCancellationRequested) { choices=null; throw new OperationCanceledException(ct); }
                Status.Text=$"{choices.Length:N0} {noun} available. Select a name or paste the exact ID.";
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { Status.Text="Lookup stopped. Enter the ID directly or try again."; }
            catch (Exception) { Status.Text=$"Unable to load {noun}. Check connectivity and delegated {scope} consent, or enter the ID directly."; }
        });
        if (choices!=null && graph==directory && picker.IsVisible && picker.Kind==kind)
            picker.ShowChoices(choices);
    }
}
