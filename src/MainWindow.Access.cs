using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Eeid;

public partial class MainWindow
{
    AccessState? accessState;
    AccessChange? accessChange;
    Button? accessMode;
    string? returnToClient;

    bool CurrentAccess=>!helpDesk && currentPage==NavApplications && LiveApp(assignmentApp) &&
        accessState!=null && graph?.Tenant.Id==accessState.Tenant && graph.ConnectedClient!=accessState.Client &&
        assignmentApp!.Id.Equals(accessState.Client.ToString(),StringComparison.OrdinalIgnoreCase);

    async void OpenAccess(object sender,RoutedEventArgs e)=>await LoadAccess();

    // The switch for the whole app opens at its review, because there is nothing else to choose.
    async void ChangePower(object sender,RoutedEventArgs e)
    {
        if(drawnApp is {} app)await LoadAccess(power:app.Fields.GetValueOrDefault("Enabled")=="false"?AccessAction.TurnOn:AccessAction.TurnOff);
    }

    async Task LoadAccess(DirectoryChoice? created=null,AccessAction? power=null)
    {
        if(helpDesk || graph==null || InventoryList.SelectedItem is not InventoryItem app || !LiveApp(app) ||
           app.DesktopClient || !Guid.TryParse(app.Id,out var client) || client==graph.ConnectedClient ||
           !Guid.TryParse(app.Fields.GetValueOrDefault("Enterprise object"),out var enterprise))return;
        await Busy("Reading enterprise application assignments…",async ct=>{
            try
            {
                var state=await graph.ReadAccess(enterprise,client,ct);
                await CheckTestAccess(app,ct);
                ct.ThrowIfCancellationRequested();
                if(!LiveApp(app))return;
                assignmentApp=app;
                Shell.IsEnabled=false;
                AccessDialog.Visibility=Visibility.Visible;
                AccessPicker.Clear();
                AccessPicker.InvalidateChoices();
                ShowAccess(state);
                Status.Text=state.Enabled?"Review assignments before changing sign-in.":"Sign-in to this app is off. Turn it on before you change who has access.";
                if(power is {} action)ShowAccessPlan(state.Plan(action));
                if(created!=null)
                {
                    AccessPicker.SetCreated(created);
                    AccessAssign.BringIntoView();
                    Status.Text="New group selected. Verify the app role and review the assignment.";
                }
            }
            catch(OperationCanceledException){throw;}
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(Exception){Status.Text="Unable to verify application access. Check Application.Read.All, your directory role and the enterprise app.";}
        });
        if(AccessDialog.Visibility==Visibility.Visible)CloseAccess.Focus();
    }

    void ShowAccess(AccessState state)
    {
        accessState=state;
        AccessApp.Text=state.Name;
        AccessTenant.Text=$"{graph!.Tenant.Name}   ·   {state.Tenant}";
        AccessIdentity.Text=$"Client   {state.Client}     ·     {(state.Enabled?"Enabled":"Disabled")}\nEnterprise object   {state.Enterprise}";
        AccessCurrent.Text=state.Summary;
        AccessDetails.IsExpanded=false;
        AccessGrants.ItemsSource=state.Grants.Select(g=>$"{g.Type}   ·   {g.Label}   ·   {g.Principal}").DefaultIfEmpty("No assignments returned.");
        AccessCreate.Content=testerName==null?"+ Create group":"+ Create tester group";
        AccessAssigned.ItemsSource=state.GroupGrants;
        AccessMembers.Visibility=state.GroupGrants.Length>0?Visibility.Visible:Visibility.Collapsed;
        AccessAssigned.SelectedItem=state.GroupGrants.FirstOrDefault(g=>g.Name==testerName)??state.GroupGrants.FirstOrDefault();
        AccessRoles.ItemsSource=state.Roles;
        AccessRoles.SelectedIndex=state.Roles.Length==1?0:-1;
        AccessAssign.IsEnabled=state.Roles.Length>0;
        AccessPicker.Clear();
        EditAccessPlan(this,new RoutedEventArgs());
        AccessEditor.IsEnabled=state.Enabled;
        ChooseAccess(AccessGroups,new RoutedEventArgs());
    }

    void ChooseAccess(object sender,RoutedEventArgs e)
    {
        if(accessState is not {} state)return;
        accessMode=(Button)sender;
        foreach(var button in new[]{AccessEveryone,AccessGroups,AccessAttributes})
        {
            bool chosen=button==sender;
            button.Background=new SolidColorBrush(chosen?Color.FromRgb(18,60,73):Color.FromRgb(230,239,244));
            button.Foreground=chosen?Brushes.White:new SolidColorBrush(Color.FromRgb(18,60,73));
        }
        bool open=sender==AccessEveryone, rule=sender==AccessAttributes;
        AccessHelp.Text=open?"Least restrictive. Assignment is optional. Sign-in policies and authorization inside the app still apply.":
            rule?"Use an assigned group and a trusted user attribute. Review and run the rule manually whenever membership should change. Never grant access from a field users can edit themselves.":
            testerName!=null?"Use a dedicated group for synthetic testers. Verify its ID before adding members. Direct assignments stay in place.":
            "Assign a security group to an app role, review its direct members, then require assignment. Direct user grants remain in place. Nested groups do not grant access.";
        if(!open && state.Roles.Length==0)AccessHelp.Text+=" No enabled user roles are available. Review app roles in Entra.";
        AccessTeams.Visibility=open?Visibility.Collapsed:Visibility.Visible;
        AccessRule.Visibility=rule?Visibility.Visible:Visibility.Collapsed;
        AccessGate.Visibility=open || !state.Required?Visibility.Visible:Visibility.Collapsed;
        AccessToggle.Content=open?"Let anyone sign in   →":"Require assignment   →";
        AccessToggle.IsEnabled=open?state.Required && assignmentApp?.ToolApp!=true:state.Grants.Any(g=>g.Type is "Group" or "User");
        AccessWarning.Text=open? !state.Required?"This app already allows directory-wide sign-in.":
            assignmentApp?.ToolApp==true?"Keep test apps restricted to assigned testers.":"Unassigned users could gain access.":
            "Sign-in is currently open. Verify at least one assignment and its members before restricting access.";
    }

    void AccessGroupChanged(object sender,SelectionChangedEventArgs e)
    {
        var group=AccessAssigned.SelectedItem as AppGrant;
        bool allowed=group!=null && TestTeams.Allow(testerName,group.Name,group.Principal,operatorGroups);
        AccessGroupId.Text=group==null?"":group.Principal.ToString()+(allowed?"":"\n"+TestWarning);
        AccessAdd.IsEnabled=AccessRemove.IsEnabled=AccessRule.IsEnabled=allowed;
        AccessRevoke.IsEnabled=group!=null;
    }

    void AccessGroupTask(object sender,RoutedEventArgs e)
    {
        if(!CurrentAccess || running!=null)return;
        var mode=sender==AccessCreate?Goal.CreateGroup:sender==AccessRule?Goal.Reconcile:sender==AccessRemove?Goal.RemoveMembers:Goal.AddMembers;
        var group=AccessAssigned.SelectedItem as AppGrant;
        if(mode!=Goal.CreateGroup && (group==null || !TestTeams.Allow(testerName,group.Name,group.Principal,operatorGroups)))return;
        var expectedGroup=testerName;
        var accessClient=accessState!.Client;
        string app=accessState!.Name;
        returnToClient=assignmentApp!.Id;
        createdGroup=null;
        HideAccess();
        if(mode==Goal.CreateGroup)StartNewGroups(expectedGroup==null?null:new(expectedGroup,"eeid-test-"+accessClient.ToString("N")),app);
        else if(mode!=Goal.Reconcile)StartMembers(mode,new(group!.Principal,group.Name),app);
        else
        {
            GroupBack.Content="←  App access";
            ClearGroups();
            GroupId.Text=group!.Principal.ToString();
            StartRule();
            Status.Text=$"{app}   ·   {group.Name}   ·   Changes affect every use of this group. Review membership before applying.";
        }
    }

    async void ReturnToAccess(string client,DirectoryChoice? created)
    {
        if(refreshNeeded)await Busy("Refreshing application inventory…",ReadInventory);
        if(refreshNeeded || graph==null || helpDesk || currentPage!=NavApplications)return;
        var app=explorerRows.FirstOrDefault(i=>i.Area==Graph.Apps && i.Id==client);
        if(app==null || !InventoryList.Items.Contains(app))
        {
            Status.Text="Refresh Applications and check that the original app is still available.";
            return;
        }
        InventoryList.SelectedItem=app;
        InventoryList.ScrollIntoView(app);
        await LoadAccess(created);
    }

    async void PreviewAccess(object sender,RoutedEventArgs e)
    {
        if(!CurrentAccess || running!=null || accessState is not {} state)return;
        var action=sender==AccessAssign?AccessAction.Assign:sender==AccessRevoke?AccessAction.Unassign:
            accessMode==AccessEveryone?AccessAction.Open:AccessAction.Require;
        if(action==AccessAction.Open && assignmentApp!.ToolApp)return;
        await Busy("Checking the proposed access change…",async ct=>{
            try
            {
                Guid.TryParse(AccessPicker.Text,out var group);
                var plan=state.Plan(action,group,(AccessRoles.SelectedItem as AppRole)?.Id??Guid.Empty,
                    (AccessAssigned.SelectedItem as AppGrant)?.Id);
                if(action==AccessAction.Assign)
                {
                    plan=await graph!.ResolveGroup(plan with{TesterName=testerName},ct);
                }
                ct.ThrowIfCancellationRequested();
                if(!CurrentAccess)return;
                ShowAccessPlan(plan);
            }
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(GraphError){Status.Text="Cannot verify the group. Check its object ID and GroupMember.Read.All.";}
        });
    }

    void ShowAccessPlan(AccessChange plan)
    {
        accessChange=plan;
        AccessEditor.Visibility=Visibility.Collapsed;
        AccessActions.Visibility=AccessPreview.Visibility=Visibility.Visible;
        AccessDiff.Text=plan.Preview;
        var parts=assignmentApp!.Parts;
        string[] more=plan.Action!=AccessAction.TurnOff?[]:[
            ..parts.Permissions.Any(p=>p.Application)?new[]{"This app also has permissions it uses without a signed-in user. That access stops too."}:[],
            ..parts.Scopes.Any(s=>s.On)?new[]{"Other apps can call this app’s API. Those calls may stop too."}:[]];
        AccessRisk.Visibility=more.Length==0?Visibility.Collapsed:Visibility.Visible;
        AccessRiskText.Text=string.Join("\n",more);
        AccessPermission.Text="Delegated permission   ·   "+plan.Scope;
        ApplyAccess.Content=plan.Action switch{AccessAction.TurnOff=>"Turn off sign-in   →",AccessAction.TurnOn=>"Turn on sign-in   →",_=>"Confirm change   →"};
        EditAccess.Content=plan.Power?"Cancel":"←  Back";
        AccessDetails.IsExpanded=false;
        AccessScroll.ScrollToTop();
        Status.Text="Apply after tenant confirmation or save a tenant-bound PowerShell script.";
        UpdateAccess();
    }

    void EditAccessPlan(object sender,RoutedEventArgs e)
    {
        if(sender==EditAccess && accessChange is {Power:true}){DismissAccess(sender,e);return;}
        accessChange=null;
        AccessActions.Visibility=AccessPreview.Visibility=Visibility.Collapsed;
        AccessEditor.Visibility=Visibility.Visible;
        AccessFeedback.Text="Review all uses of a group before changing membership.";
        AccessScroll.ScrollToTop();
    }

    async void CommitAccess(object sender,RoutedEventArgs e)
    {
        if(!CurrentAccess || running!=null || graph==null || accessChange is not {} plan)return;
        if(!Confirm(graph.Tenant,plan.Action switch{AccessAction.TurnOff=>"Turn off sign-in for this app?",AccessAction.TurnOn=>"Turn on sign-in for this app?",_=>"Change application access?"},
            plan.Action switch{AccessAction.TurnOff=>"Turn off sign-in",AccessAction.TurnOn=>"Turn on sign-in",_=>"Apply change"},
            $"{plan.Before.Name}\nClient ID   {plan.Before.Client}\n\n{plan.Preview}"+(AccessRisk.Visibility==Visibility.Visible?"\n"+AccessRiskText.Text:"")))return;
        if(plan.Power){await ApplyPower(plan);return;}
        await Busy("Rechecking and applying access…",async ct=>{
            try
            {
                await graph.ApplyAccess(plan,ct);
                var state=await graph.ReadAccess(plan.Before.Enterprise,plan.Before.Client,ct);
                ct.ThrowIfCancellationRequested();
                if(!CurrentAccess)return;
                assignmentApp!.Fields["Assignment required"]=state.Required?"true":"false";
                assignmentApp.Fields["Enabled"]=state.Enabled?"true":"false";
                await CheckTestAccess(assignmentApp,ct);
                ShowAccess(state);
                Status.Text="Change accepted. Directory updates may take time to appear. Check access before another change.";
            }
            catch(Exception ex)
            {
                HideAccess();
                refreshNeeded=true;
                InspectRecord();
                Status.Text=ex is InvalidDataException?ex.Message:
                    $"Could not verify completion. Check {plan.Scope}, the application and assignments before retrying. Refresh inventory.";
            }
        });
    }

    async Task ApplyPower(AccessChange plan)
    {
        bool on=plan.Action==AccessAction.TurnOn;
        string outcome="";
        await Busy(on?"Turning sign-in on…":"Turning sign-in off…",async ct=>{
            refreshNeeded=true;
            bool sent=false;
            try
            {
                await graph!.ApplyAccess(plan,ct);
                sent=true;
                outcome=$"Sign-in to {plan.Before.Name} is {(on?"on":"off")}. It can take a few minutes to apply everywhere.";
            }
            catch(InvalidDataException ex){outcome=ex.Message;}
            catch(NotSentException){outcome="Stopped before anything was sent.";}
            catch(GraphError ex){outcome=ex.Status is 401 or 403?"Entra refused the change. Check Application.ReadWrite.All and the Cloud Application Administrator role.":
                $"Graph returned HTTP {ex.Status}. Refresh and check the app.";}
            HideAccess();
            await ReadInventory(ct);
            // The list can lag behind a change that was just accepted.
            if(sent && inventory?.In(Graph.Apps).FirstOrDefault(i=>i.Id.Equals(plan.Before.Client.ToString(),StringComparison.OrdinalIgnoreCase)) is {} row)row.Fields["Enabled"]=on?"true":"false";
        });
        if(AccessDialog.Visibility==Visibility.Visible)HideAccess();
        if(outcome!="")Status.Text=refreshNeeded?outcome+" Refresh inventory.":outcome;
        SelectApp(plan.Before.Client);
    }

    void SaveAccess(object sender,RoutedEventArgs e)
    {
        if(!CurrentAccess || accessChange is not {} change)return;
        try
        {
            var dialog=ScriptDialog("EEID-ApplicationAccess.ps1");
            if(dialog.ShowDialog(this)!=true)return;
            File.WriteAllText(dialog.FileName,change.Script());
            AccessFeedback.Text="Saved "+dialog.FileName+" · Run without -Apply to preview.";
            Status.Text="Script saved. It shows a preview first.";
            ScriptSaved(dialog.FileName);
        }
        catch(Exception){AccessFeedback.Text="Unable to save the script. Check folder access.";}
    }

    void AccessKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape || e.Handled)return;
        if(accessChange is {Power:false})EditAccessPlan(sender,e);
        else DismissAccess(sender,e);
        e.Handled=true;
    }

    void DismissAccess(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        HideAccess();
        InspectRecord();
        (ManageAccess.IsEnabled && ManageAccess.IsVisible?(UIElement)ManageAccess:AppMore).Focus();
    }

    void HideAccess()
    {
        AccessDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        accessState=null;
        accessChange=null;
        assignmentApp=null;
        AccessGrants.ItemsSource=AccessAssigned.ItemsSource=AccessRoles.ItemsSource=null;
        AccessPicker.Clear();
        AccessPicker.InvalidateChoices();
    }
}
