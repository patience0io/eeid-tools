using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

internal sealed record AssignedGroup(Guid Id,string Name,string Roles)
{
    public string Label=>Name+"   ·   "+Roles;
}

public sealed partial class Graph
{
    internal async Task<AssignedGroup[]> AssignedGroups(Guid enterpriseId,CancellationToken ct)
    {
        if(enterpriseId==Guid.Empty)throw new InvalidDataException();
        if(authorize!=null)await authorize(["Organization.Read.All","Application.Read.All"],ct);
        await VerifyTenant(ct);
        string path=$"servicePrincipals/{enterpriseId}";
        var service=await GroupRead(path+"?$select=id,appRoles",ct);
        if(service.GetProperty("id").GetGuid()!=enterpriseId)throw new InvalidDataException();
        var roles=service.GetProperty("appRoles").EnumerateArray().ToDictionary(r=>r.GetProperty("id").GetGuid(),
            r=>r.GetProperty("displayName").GetString());
        List<(Guid Id,string Name,string Role)> assignments=[];
        await foreach(var item in Pages(path+"/appRoleAssignedTo?$select=principalId,principalDisplayName,principalType,appRoleId,resourceId",ct))
        {
            if(item.GetProperty("principalType").GetString()!="Group")continue;
            if(item.GetProperty("resourceId").GetGuid()!=enterpriseId)throw new InvalidDataException();
            var id=item.GetProperty("principalId").GetGuid();
            if(id==Guid.Empty)throw new InvalidDataException();
            var role=item.GetProperty("appRoleId").GetGuid();
            assignments.Add((id,item.GetProperty("principalDisplayName").GetString()??id.ToString(),
                role==Guid.Empty?"Default access":roles.GetValueOrDefault(role)??role.ToString()));
        }
        return assignments.GroupBy(a=>a.Id).Select(g=>new AssignedGroup(g.Key,g.First().Name,
            string.Join(", ",g.Select(a=>a.Role).Distinct().Order()))).OrderBy(g=>g.Name).ThenBy(g=>g.Id).ToArray();
    }
}

public partial class MainWindow
{
    InventoryItem? assignmentApp;

    void ResetAssignments(InventoryItem? app)
    {
        assignmentApp=null;
        FindAssignments.Content="Find groups";
        AssignedGroups.ItemsSource=null;
        AssignmentControls.Visibility=Visibility.Collapsed;
        bool visible=currentPage==NavApplications && app is {SystemApp:false,DesktopClient:false};
        DrawAccessRow(app);
        AppAccess.Visibility=helpDesk && visible
            ? Visibility.Visible:Visibility.Collapsed;
        FindAssignments.IsEnabled=!refreshNeeded && Guid.TryParse(app?.Fields.GetValueOrDefault("Enterprise object"),out _);
        AccessNote.Text=refreshNeeded?"Refresh inventory before selecting a group.":FindAssignments.IsEnabled?
            "Find the groups already assigned to this app. Changing membership can also affect other resources.":
            "No enterprise app object found. Check Application.Read.All and refresh.";
    }

    async void ReadAssignments(object sender,RoutedEventArgs e)
    {
        if(graph==null || !helpDesk || InventoryList.SelectedItem is not InventoryItem app ||
            !LiveApp(app) || app.DesktopClient || !Guid.TryParse(app.Fields.GetValueOrDefault("Enterprise object"),out var enterprise))return;
        ResetAssignments(app);
        await Busy("Reading group assignments…",async ct=>{
            try
            {
                var groups=await graph.AssignedGroups(enterprise,ct);
                await CheckTestAccess(app,ct);
                ct.ThrowIfCancellationRequested();
                if(!LiveApp(app))return;
                assignmentApp=app;
                FindAssignments.Content="Reload";
                AssignedGroups.ItemsSource=groups;
                AddAssigned.IsEnabled=RemoveAssigned.IsEnabled=false;
                AssignmentControls.Visibility=groups.Length==0?Visibility.Collapsed:Visibility.Visible;
                AssignedGroups.SelectedIndex=groups.Length==1?0:-1;
                AccessNote.Text=groups.Length==0?"No group assignments returned. Ask someone with Full administration access to verify the assignment or refresh after replication.":
                    "Review all uses of the group. Other assignments may still grant access.";
                Status.Text=$"Assigned groups   ·   {groups.Length}   ·   Direct users and service accounts are excluded.";
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){Status.Text=AccessNote.Text="Cannot read assigned groups. Check Application.Read.All and your directory role, then retry.";}
        });
    }

    void AssignmentChanged(object sender,SelectionChangedEventArgs e)
    {
        var group=AssignedGroups.SelectedItem as AssignedGroup;
        bool allowed=group!=null && TestTeams.Allow(testerName,group.Name,group.Id,operatorGroups);
        AddAssigned.IsEnabled=RemoveAssigned.IsEnabled=allowed;
        AssignedGroupId.Text=group==null?"Select a group to continue.":group.Id.ToString()+(allowed?"":"\n"+TestWarning);
        AssignedGroups.ToolTip=group?.Label;
    }

    void OpenAssignedGroup(object sender,RoutedEventArgs e)
    {
        if(!helpDesk || assignmentApp==null || !LiveApp(assignmentApp) || AssignedGroups.SelectedItem is not AssignedGroup group ||
           !TestTeams.Allow(testerName,group.Name,group.Id,operatorGroups))return;
        StartMembers(sender==RemoveAssigned?Goal.RemoveMembers:Goal.AddMembers,new(group.Id,group.Name),assignmentApp.Name);
    }
}
