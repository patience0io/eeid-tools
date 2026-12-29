using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Eeid;

public partial class MainWindow
{
    // Cleared with the connection. A dismissed or refused request is only remembered for this session.
    readonly HashSet<string> hiddenAccess=[],refusedAccess=[];

    void SetupPermissions()
    {
        foreach(var prompt in new[]{TaskAccess,DesignAccess,AppAccessPrompt,FlowAccess,ModernAccess,ThemeAccess})
        {
            prompt.Grant.Click+=async (_,_)=>await GrantAccess(prompt);
            prompt.Copy.Click+=(_,_)=>CopyAccessRequest(prompt);
            prompt.Hide.Click+=(_,_)=>{hiddenAccess.Add(string.Join(' ',prompt.Missing));UpdateAccess();};
        }
        // The page or dialog on screen decides the task, however it was opened.
        var visibility=DependencyPropertyDescriptor.FromProperty(VisibilityProperty,typeof(UIElement));
        foreach(var view in new UIElement[]{Home,GuidePage,Workflow,UpdatePage,GroupPage,ReportPage,
            DesignPanel,FlowOptions,TestOptions,BrandUx,ModernPage,BrandReviewPage,FlowDialog,ThemeDialog,ModernDialog,AccessDialog,AccessPreview})
            visibility.AddValueChanged(view,(_,_)=>UpdateAccess());
        foreach(var picker in new[]{Operation,ReportKind})picker.SelectionChanged+=(_,_)=>UpdateAccess();
        ReportUsername.Checked+=(_,_)=>UpdateAccess();
        ReportUsername.Unchecked+=(_,_)=>UpdateAccess();
        UpdateAccess();
    }

    AccessNeed? TaskNeed()
    {
        if(guide!=null)return guide.Need();
        if(Home.Visibility==Visibility.Visible)
        {
            if(currentPage==NavApplications)return new("Apps",["Application.Read.All"],[]);
            if(currentPage==NavAuthentication)return new("Sign-in",
                ["EventListener.Read.All","IdentityProvider.Read.All","Application.Read.All"],[]);
            if(currentPage==NavBranding)return new("Branding",["OrganizationalBranding.Read.All"],[]);
            // Whatever the help desk registration can't read is left out there.
            if(currentPage==NavOverview && !helpDesk)return new("Overview",["User.ReadBasic.All","Group.ReadBasic.All","Application.Read.All",
                "EventListener.Read.All","IdentityProvider.Read.All"],[]);
            return null;
        }
        if(Workflow.Visibility==Visibility.Visible)return AccessNeed.For(Assess?Goal.ToOtp:Goal.Provision);
        if(UpdatePage.Visibility==Visibility.Visible)return UpdateNeed();
        if(GroupPage.Visibility==Visibility.Visible)return AccessNeed.For(Goal.Reconcile);
        if(ReportPage.Visibility==Visibility.Visible)
            return ReportNeed();
        return null;
    }

    AccessNeed? ReportNeed()=>ReportKind.SelectedItem is not Tool tool?null:
        tool.Id==Goal.TenantUsers && ReportUsername.IsChecked==true?new(tool.Title,["User.Read.All"],[]):AccessNeed.For(tool.Id);

    AccessNeed UpdateNeed()
    {
        var chosen=bindings.Select(b=>b.Field.SelectedItem as string).ToArray();
        bool custom=chosen.Any(name=>name=="Directory extension" || name!=null && customFields.ContainsKey(name));
        return new("Update users",custom?["User.Read.All","Application.Read.All"]:["User.Read.All"],
            [chosen.Contains("Username")?"User.ManageIdentities.All":"User.ReadUpdate.All"]);
    }

    AccessNeed? DesignNeed()
    {
        if(DesignPanel.Visibility!=Visibility.Visible)return null;
        if(TestOptions.Visibility==Visibility.Visible)return OnThemePage?PagesThemeNeed:null;
        if(FlowOptions.Visibility==Visibility.Visible)
            return createdFlow!=null?null:new("Create a user flow",["EventListener.Read.All"],["EventListener.ReadWrite.All"]);
        if(ModernPage.Visibility==Visibility.Visible || modernReview && !brandComplete)
            return new("Modern theme",["OrganizationalBranding.Read.All","Application.Read.All"],["OrganizationalBranding.ReadWrite.All"]);
        return null;
    }

    AccessNeed? AppNeed()
    {
        if(AccessDialog.Visibility!=Visibility.Visible)return null;
        if(accessChange is {} plan)return new("App access",plan.Action==AccessAction.Assign?["Application.Read.All","GroupMember.Read.All"]:["Application.Read.All"],[plan.Scope]);
        return new("App access",["Application.Read.All","GroupMember.Read.All"],[]);
    }

    void UpdateAccess()
    {
        ShowAccessNeed(TaskAccess,TaskNeed());
        ShowAccessNeed(DesignAccess,DesignNeed());
        ShowAccessNeed(AppAccessPrompt,AppNeed());
        ShowAccessNeed(FlowAccess,FlowDialog.Visibility==Visibility.Visible?new("User flow",["EventListener.Read.All"],["EventListener.ReadWrite.All"]):null);
        ShowAccessNeed(ThemeAccess,ThemeDialog.Visibility==Visibility.Visible?new("Theme",ThemeRead,["EventListener.ReadWrite.All"]):null);
        ShowAccessNeed(ModernAccess,ModernDialog.Visibility==Visibility.Visible && ModernSwitch.Visibility==Visibility.Visible && ModernState!=null?
            new(SignInDesign.Preview,[],Graph.ModernWrites):null);
        MarkTools();
    }

    // Every tool with the permissions it starts with. A page or step can ask for more when it is needed.
    (Button Tool,AccessNeed Need)[]? toolNeeds;
    (Button Tool,AccessNeed Need)[] ToolNeeds=>toolNeeds??=[
        (CreateUsers,AccessNeed.For(Goal.Provision)),(UpdateProfiles,new("",["User.Read.All"],["User.ReadUpdate.All"])),
        (OpenConversion,AccessNeed.For(Goal.ToOtp)),(FindUsers,AccessNeed.For(Goal.TenantUsers)),
        (OpenSwitch,new("",["User.Read.All","GroupMember.Read.All"],[SignInSwitch.Permission])),
        (UndeleteUsers,Undelete(DeletedKind.Users)),(UndeleteGroups,Undelete(DeletedKind.Groups)),
        (OpenGroups,AccessNeed.For(Goal.CreateGroup)),(OpenMembership,AccessNeed.For(Goal.AddMembers)),
        (OpenRemoval,AccessNeed.For(Goal.RemoveMembers)),(OpenSmartGroup,AccessNeed.For(Goal.Reconcile)),
        (OpenRemovalTag,new("",["GroupMember.Read.All"],["Group.ReadWrite.All"])),
        (OpenReports,AccessNeed.For(Goal.TenantUsers)),(OpenAutomation,new("",["User.Read.All"],[])),(OpenReset,new("",["User.Read.All"],["User.DeleteRestore.All","Application.ReadWrite.All"])),
        (TaskCreate,AccessNeed.For(Goal.Provision)),(TaskUpdate,new("",["User.Read.All"],["User.ReadUpdate.All"])),
        (TaskConvert,AccessNeed.For(Goal.ToOtp)),(TaskFind,new("",["User.Read.All"],[])),
        (TaskAdd,AccessNeed.For(Goal.AddMembers)),(TaskRemove,AccessNeed.For(Goal.RemoveMembers)),(TaskGroups,new("",["GroupMember.Read.All"],[])),
        (TaskTest,new("",["Application.Read.All","EventListener.Read.All"],[])),(TaskBrand,Theme),
        (TemplateGallery,Theme),(FlowGallery,new("",["EventListener.Read.All"],["EventListener.ReadWrite.All"])),
        (OpenMfaReview,new("",["Policy.Read.All"],[])),(OpenMfaSetup,new("",["Policy.Read.All"],["Policy.ReadWrite.ConditionalAccess"])),
        (ManageAccess,new("",["Application.Read.All","GroupMember.Read.All"],["AppRoleAssignment.ReadWrite.All"])),
        (ChangeFlow,new("",["EventListener.Read.All"],["EventListener.ReadWrite.All"])),(CheckMfa,new("",["Policy.Read.All"],[])),
        (ChangeTheme,new("",ThemeRead,["EventListener.ReadWrite.All"])),(AssignTheme,new("",ThemeRead,["EventListener.ReadWrite.All"]))];
    static AccessNeed Undelete(DeletedKind kind){var (read,write)=Graph.DeletedScopes(kind);return new("",read,write);}
    static string[] ThemeRead=>["OrganizationalBranding.Read.All","EventListener.Read.All"];
    static AccessNeed Theme=>new("",["OrganizationalBranding.Read.All","Application.Read.All"],["OrganizationalBranding.ReadWrite.All"]);

    // A tool that isn't fully available keeps working as far as it can, and says what is missing.
    // Unknown access is never shown as missing.
    void MarkTools()
    {
        foreach(var (tool,usual) in ToolNeeds)
        {
            var need=HelpNeed(tool)??usual;
            string[] read=graph?.Missing(need.Read)??[],write=graph?.Missing(need.Write)??[];
            var access=!tool.IsEnabled?ToolAccess.Full:read.Length>0?ToolAccess.Missing:write.Length>0?ToolAccess.ReadOnly:ToolAccess.Full;
            static string Named(string[] scopes)=>(scopes.Length==1?"permission ":"permissions ")+string.Join(", ",scopes);
            string note=access switch{
                ToolAccess.Missing=>$"This app registration doesn’t have the {Named([..read,..write])}. Open it to ask for access.",
                ToolAccess.ReadOnly=>$"You can look and preview here. To make changes, this app registration also needs the {Named(write)}. Open it to ask for access.",_=>""};
            string before=AutomationProperties.GetItemStatus(tool);
            AccessPrompt.SetAccess(tool,access);
            AutomationProperties.SetItemStatus(tool,note);
            // A tool that is turned off for another reason keeps its own explanation.
            if(tool.ToolTip==null || before!="" && Equals(tool.ToolTip,before))tool.ToolTip=note==""?null:note;
        }
        HideTools();
    }

    bool Unusable(Button tool)=>graph!=null && AccessPrompt.GetAccess(tool)!=ToolAccess.Full;

    // Only the lists of tools get shorter. Menu areas and buttons beside an app's details always stay.
    void HideTools()
    {
        bool hide=display.HideTools;
        void Show(FrameworkElement item,bool shown)=>item.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        int Fit(params Button[] tools)
        {
            foreach(var tool in tools)Show(tool==OpenReports?ReportsCard:tool==OpenAutomation?AutomationCard:tool==OpenReset?ResetCard:(FrameworkElement)tool,!Gone(tool));
            return helpDesk?0:tools.Count(t=>!HelpOnly.Contains(t) && Gone(t));
        }
        Button[] byHand=[OpenGroups,OpenMembership,OpenRemoval,UndeleteGroups],smartOnes=[OpenSmartGroup,OpenRemovalTag],settings=[OpenReports,OpenAutomation,OpenReset],
            users=[CreateUsers,UpdateProfiles,OpenConversion,FindUsers,UsernameGuide,OpenSwitch,UndeleteUsers],quick=[TaskFind,TaskCreate,TaskUpdate,TaskAdd,TaskRemove,TaskConvert,TaskGroups,TaskTest,TaskBrand];
        int hidden=Fit(users),hands=Fit(byHand),smartHidden=Fit(smartOnes),set=Fit(settings);
        Show(HandGroups,!byHand.All(Gone));
        Show(SmartGroups,!smartOnes.All(Gone));
        Fit(OpenMfaReview,OpenMfaSetup);
        // A page without a single tool isn't worth a place in the menu.
        Show(NavGroups,!helpDesk || !byHand.All(Gone));
        Show(NavApplications,!helpDesk || graph==null || graph.Missing(["Application.Read.All"]).Length==0);
        HiddenLine(HiddenTools,currentPage==NavGroups?hands+smartHidden:currentPage==NavConfig?set:currentPage==NavUsers?hidden:0);
        HiddenLine(HiddenTasks,Fit(quick));
        Show(TemplateGallery,currentPage==NavBranding && !(hide && Unusable(TemplateGallery)));
        Show(FlowGallery,currentPage==NavAuthentication && !helpDesk && !(hide && Unusable(FlowGallery)));
        int missing=users.Concat(byHand).Concat(smartOnes).Concat(settings).Concat([TemplateGallery,FlowGallery,OpenMfaReview,OpenMfaSetup]).Count(Unusable);
        Show(HideUnusable,missing>0 && !helpDesk);
        HideUnusable.IsChecked=hide;
        HideUnusable.ToolTip=$"{(missing==1?"1 tool needs":$"{missing} tools need")} more access than this app registration has. This only changes what you see here.";
    }

    void HiddenLine(TextBlock line,int count)
    {
        line.Visibility=count>0?Visibility.Visible:Visibility.Collapsed;
        line.Inlines.Clear();
        if(count==0)return;
        line.Inlines.Add($"{(count==1?"1 tool is":$"{count} tools are")} hidden because this app registration can’t use {(count==1?"it":"them")} fully.  ");
        var show=new System.Windows.Documents.Hyperlink(new System.Windows.Documents.Run(count==1?"Show it":"Show them")){Foreground=Teal};
        show.Click+=(_,_)=>KeepHidden(false);
        line.Inlines.Add(show);
    }

    void HideChosen(object sender,RoutedEventArgs e)=>KeepHidden(HideUnusable.IsChecked==true);

    void KeepHidden(bool hide)
    {
        display.HideTools=hide;
        display.Save();
        HideTools();
    }

    void ShowAccessNeed(AccessPrompt prompt,AccessNeed? need)
    {
        string[] read=need==null?[]:graph?.Missing(need.Read)??[],write=need==null?[]:graph?.Missing(need.Write)??[];
        string key=string.Join(' ',read.Union(write));
        if(need==null || key=="" || hiddenAccess.Contains(key) || need.Inline && read.Length==0 && !refusedAccess.Contains(key)){prompt.Clear();return;}
        prompt.Show(need,read,write,refusedAccess.Contains(key));
    }

    // One sign-in for everything a task needs. True when nothing is missing any more, or when that isn't known.
    async Task<bool> AskAccess(AccessNeed? need)
    {
        if(need==null || graph is not {} directory || running!=null)return false;
        string[] all=[..need.Read,..need.Write];
        if(directory.Missing(all).Length==0)return true;
        await RequestAccess(directory,directory.Missing(all),false);
        return graph==directory && directory.Missing(all).Length==0;
    }

    async Task GrantAccess(AccessPrompt prompt)
    {
        if(graph is not {} directory || running!=null || prompt.Missing.Length==0)return;
        await RequestAccess(directory,prompt.Missing,prompt==TaskAccess);
    }

    async Task RequestAccess(Graph directory,string[] wanted,bool refresh)
    {
        string key=string.Join(' ',wanted),outcome="";
        bool design=DesignPanel.IsEnabled;
        DesignPanel.IsEnabled=false;
        await Busy("Review the requested access in your browser…",async ct=>{
            try
            {
                await directory.Grant(wanted,ct);
                if(graph!=directory)return;
                var left=directory.Missing(wanted);
                if(left.Length>0){refusedAccess.Add(key);outcome="Still missing "+string.Join(", ",left)+".";return;}
                refusedAccess.Remove(key);
                outcome="Access granted: "+string.Join(", ",wanted)+". Your directory role still applies.";
            }
            catch(OperationCanceledException){outcome="Access request stopped. No access was added by this app.";return;}
            catch(GraphError){outcome="A different account or tenant signed in. Use the account you connected with.";return;}
            catch(Microsoft.Identity.Client.MsalException)
            {
                refusedAccess.Add(key);
                outcome="Access was not granted. Ask an administrator to approve it.";
                return;
            }
            // These pages show what the new permissions unlock.
            if(refresh && (Home.Visibility==Visibility.Visible && OnWorkbench(currentPage) || guide is {Rail:true}))await ReadInventory(ct);
        });
        DesignPanel.IsEnabled=design;
        if(guide is {Rail:true})DrawScreen();
        if(outcome!="")Status.Text=outcome;
        if(AccessDialog.Visibility==Visibility.Visible)AccessFeedback.Text=Status.Text;
        FlowFeedback.Text=ThemeFeedback.Text=ModernFeedback.Text=Status.Text;
        UpdateAccess();
    }

    internal static string AccessRequest(Tenant tenant,Guid client,string[] scopes)=>
        $"Please approve delegated Microsoft Graph permissions for {Product.Name}.\n\nTenant ID: {tenant.Id}\nDefault domain: {tenant.Issuer}\n"+
        $"Application (client) ID: {client}\nPermissions (delegated):\n"+string.Join("\n",scopes.Select(s=>"- "+s))+
        "\n\nIn Microsoft Entra, open App registrations and find this client ID. Under API permissions, add the permissions above and keep the existing ones. "+
        "Before granting admin consent, check existing grants: consent covers the whole configured list and can revoke grants that are not on it.";

    void CopyAccessRequest(AccessPrompt prompt)
    {
        if(graph==null || prompt.Missing.Length==0)return;
        CopyText(AccessRequest(graph.Tenant,graph.ConnectedClient,prompt.Missing),"Request copied. It contains the tenant and client IDs and the permission names.");
    }
}
