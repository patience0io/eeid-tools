using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

public partial class MainWindow
{
    // helpDesk is what the pages show. registerHelpDesk is the registration being set up or signed in to.
    bool helpDesk,registerHelpDesk;
    Button? requestedPage;
    static string AccessName(bool help)=>help?Product.Help:Product.Full;
    string WorkspaceName=>AccessName(registerHelpDesk);
    string RegistrationName=>"EEID Tools - "+WorkspaceName;
    string RegistrationFile=>registerHelpDesk?HelpMessages.Script:teamSetup==TeamSetup.Both?"EEID-Register-Teams.ps1":"EEID-Register.ps1";

    void ChooseRegistration(object sender,RoutedEventArgs e)
    {
        bool help=sender==HelpDeskAccess;
        teamSetup=sender==BothAccess?TeamSetup.Both:TeamSetup.One;
        if(registerHelpDesk==help){TeamChosen();return;}
        registerHelpDesk=help;
        SetupConnection();
        OperatorGroup.IsChecked=false;
        TeamChosen();
    }

    void SetRegistration(bool help)
    {
        if(SelectedProfile is {} profile && profile.HelpDesk!=help)PopulateProfiles([],null);
        (help?HelpDeskAccess:FullAccess).IsChecked=true;
    }

    void BeginWork(object sender,RoutedEventArgs e)
    {
        if(graph==null)ShowConnection(0);
        else Navigate(NavOverview,e);
    }

    int connectionStep;
    sealed record PermissionTask(string Name,string Reason,params string[] Scopes)
    {
        public string ScopeNames => string.Join("  ·  ",Scopes);
    }

    // What the conversion to a password reads before it changes anyone.
    static readonly string[] ConversionReads=["User.Read.All","EventListener.Read.All","IdentityProvider.Read.All","Directory.Read.All","Policy.Read.AuthenticationMethod"];
    readonly List<CheckBox> permissionTasks=[];
    bool selectingTools;

    void SetupConnection()
    {
        permissionTasks.Clear();
        PermissionChoices.Children.Clear();
        ProfileHint.Text="Choose a saved profile, or enter the IDs of a client with the required permissions.";
        RegistrationTitle.Text=RegistrationName+"   ·   Delegated desktop app";
        OperatorGroup.Content=$"Assign the {RegistrationName} Operators security group";
        SelectTools.ToolTip=registerHelpDesk?"Select standard tasks. Elevated sign-in changes require a separate selection.":"Select standard tasks. Application and assignment writes require a separate selection.";
        AllToolsNotice.Text=registerHelpDesk?"Conversion writes require explicit selection. Use a dedicated client and restricted operator group for these permissions.":
            "This selection includes disabling accounts and importing tenant policies. Application access changes require explicit selection.";
        static PermissionTask Operation(Goal goal,string name,string reason)
        {
            var tool=ScriptExport.For(goal);
            return new(name,reason,tool.WriteScope==null ? tool.ReadScopes : [..tool.ReadScopes,tool.WriteScope]);
        }

        AddTool("Create users",
            Operation(Goal.Provision,"Create customer accounts","Check for existing users before creating new accounts."));
        AddTool("Update users",
            Operation(Goal.Update,"Update customer profiles","Read current values and write the mapped profile changes."),
            new("Use extension attributes","Read application definitions to validate custom fields.","Application.Read.All"));
        AddTool("Convert users",
            new("Review sign-in changes","Check providers, user flows and identities before conversion.","User.Read.All","EventListener.Read.All","IdentityProvider.Read.All"),
            new("Change password to email code","Change how existing accounts sign in, and fill in a missing contact email. They keep their ID.",
                "User.Read.All","EventListener.Read.All","IdentityProvider.Read.All","User.ManageIdentities.All","User.ReadUpdate.All"),
            new("Change email code to password","Disable the original accounts, create new ones and reset who can sign in. This grants broad access to users.",
                [..ConversionReads,"User.ReadWrite.All","User.ManageIdentities.All","User.EnableDisableAccount.All","User.RevokeSessions.All","UserAuthenticationMethod.ReadWrite.All"]),
            new("Finish an email code conversion","Check that people have a second factor, then add their groups.",
                [..ConversionReads,"UserAuthenticationMethod.Read.All","GroupMember.ReadWrite.All"]));
        if(registerHelpDesk)
        {
            AddTool("Group membership",Operation(Goal.AddMembers,"Manage members","Find users and add or remove direct members of existing groups."));
            AddTool("Turn sign-in on or off",
                new PermissionTask("Turn sign-in on or off","For one customer at a time. The app refuses administrators.","User.Read.All","GroupMember.Read.All",SignInSwitch.Permission));
            AddTool("App access and testing",
                new("Review password recovery","Check email and SMS policy targeting before discarding passwords.","Policy.Read.AuthenticationMethod"),
                new("Find assigned groups","Read enterprise applications and existing group assignments. Membership changes require Group membership.", "Application.Read.All"),
                new("Test user sign-in","Find the apps linked to a flow and inspect their sign-in destinations.","Application.Read.All","EventListener.Read.All"));
            AddTool("Reports",Operation(Goal.TenantUsers,"Tenant users","Read basic profiles."));
            UpdatePermissionSummary();
            return;
        }
        AddTool("Turn sign-in on or off",
            new PermissionTask("Turn sign-in on or off","Check that someone is a customer without an administrator role, then change whether they can sign in.","User.Read.All","GroupMember.Read.All",SignInSwitch.Permission));
        AddTool("App access",
            new("Inspect assignments","Read enterprise app access, roles and eligible security groups.","Application.Read.All","GroupMember.Read.All"),
            new("Change assignment requirement","Allow directory-wide sign-in or require assignment. This grants broad application management access.","Application.Read.All","Application.ReadWrite.All"),
            new("Assign groups to apps","Add or remove group assignments for existing app roles. This is a highly privileged permission.","Application.Read.All","GroupMember.Read.All","AppRoleAssignment.ReadWrite.All"));
        AddTool("Groups",
            Operation(Goal.AddMembers,"Manage group members","Find users and groups, compare membership and add or remove members."),
            Operation(Goal.CreateGroup,"Create security groups","Check for existing groups and create security groups."),
            new("Reconcile by extension attribute","Read application definitions to validate a custom membership rule.","Application.Read.All"),
            new("Set up jobs in Azure","Create the app registration that an automated job signs in with. An administrator still approves what the job may do.","Application.Read.All","Application.ReadWrite.All"),
            new("Smart groups by MFA method","See which MFA methods people have set up. Your account also needs a role such as Authentication Administrator or Global Reader.",Graph.MfaScope));
        AddTool("Reports",
            Operation(Goal.TenantUsers,"Tenant users","Read basic user profiles for the directory report."),
            Operation(Goal.AppSignIns,"Application sign-ins","Read sign-in logs to identify users of an application."),
            new("Search applications for reports","Find applications by name instead of entering a client ID.",Graph.LookupScope(LookupKind.Applications)));
        AddTool("Branding and user flows",
            new("Export user flows","Read flow details, app associations, provider references and attribute forms.","EventListener.Read.All"),
            new("Export email policy","Read the email authentication settings for export and comparison.","Policy.Read.AuthenticationMethod"),
            new("Apply or restore branding","Set up company branding, apply templates, restore assets or create a non-default theme in a lab.","OrganizationalBranding.ReadWrite.All"),
            new("Turn the modernized UX on or off (preview)","Change the tenant-wide sign-in preview. This grants broad organization settings access. The switch itself also asks for Directory.AccessAsUser.All.","Organization.ReadWrite.All"),
            new("Create, import or assign user flows","Create flows from templates, import supported settings or change which flow an app uses.","EventListener.Read.All","EventListener.ReadWrite.All"),
            new("Assign themes to apps (preview)","See which apps use a theme and change it.","OrganizationalBranding.Read.All","EventListener.Read.All","EventListener.ReadWrite.All"),
            new("Import email policy","Compare and update email authentication settings.","Policy.Read.AuthenticationMethod","Policy.ReadWrite.AuthenticationMethod"));
        AddTool("Backup & restore",
            new("Export or compare the setup","Read apps, user flows, groups, branding, themes, providers, extensions and policies.",[..SnapshotScopes.Where(p=>p.Key!=Areas.Claims).SelectMany(p=>p.Value.Read).Distinct()]),
            new("Export claims and NameID","Read what each app is told about a customer. Microsoft has no permission that only reads this, so it can also change it.","Application.Read.All","Policy.ReadWrite.ApplicationConfiguration"),
            new("Import a setup","Create and change all of these in this tenant. This is a highly privileged set.",[..SnapshotScopes.Values.SelectMany(p=>p.Read.Concat(p.Write)).Distinct()]),
            new("Export customers","Read who customers are, how they sign in, their groups and app roles, for an encrypted file.",Graph.PeopleScopes(false)),
            new("Import customers","Create, update and bring back customers from an encrypted file, with their groups and app roles.",
                [..Graph.PeopleScopes(false),"User.Create","User.ReadUpdate.All","User.DeleteRestore.All",SignInSwitch.Permission,"GroupMember.ReadWrite.All","AppRoleAssignment.ReadWrite.All"]),
            Undeleted(DeletedKind.Users,"Restore deleted users","Find people who were deleted in the last 30 days and bring them back."),
            Undeleted(DeletedKind.Groups,"Restore deleted groups","Bring groups back with their members."),
            Undeleted(DeletedKind.Apps,"Restore deleted apps","Bring apps back with the same client ID and secrets."),
            new("Reset a tenant","Delete the setup and the customers of a dev or test tenant. This is a highly privileged set.",[..ResetScan.ReadsOf(ResetGoal.Everything).Concat(ResetScan.WritesOf(ResetGoal.Everything)).Except([Graph.AsUser]).Distinct()]));
        AddTool("Overview, Apps, Sign-in and MFA",
            new("Verify a lab account","Look up the returned user object ID after a customer sign-in. No profile fields are shown.","User.ReadBasic.All"),
            new("Count users and groups","Read directory totals for Overview.","User.ReadBasic.All","Group.ReadBasic.All"),
            new("Set up MFA","Create this app’s own Conditional Access policies, switch from security defaults and leave single apps out.","Policy.Read.All","Policy.ReadWrite.ConditionalAccess","Policy.ReadWrite.SecurityDefaults"),
            new("Review Conditional Access","Read policy targets and exclusions for the optional MFA review.","Policy.Read.All"),
            new("Read username policy (beta)","Optional sign-in identifier discovery.","SignInIdentifier.Read.All"),
            new("Inspect applications","Review registrations, enterprise apps, credential expiry and custom user attributes.","Application.Read.All"),
            new("Inspect flows and event listeners","Resolve application and provider links.","EventListener.Read.All"),
            new("Inspect identity providers","List configured sign-in providers.","IdentityProvider.Read.All"),
            new("Inspect custom extensions","List authentication extensions and event types.","CustomAuthenticationExtension.Read.All"),
            new("Inspect email policy","Read email authentication status.","Policy.Read.AuthenticationMethod"),
            new("Inspect branding themes (preview)","Read themes and their Legacy or Modern UX design with Microsoft Graph beta.","OrganizationalBranding.Read.All"));
        UpdatePermissionSummary();
    }

    static PermissionTask Undeleted(DeletedKind kind,string name,string reason)
    {
        var (read,write)=Graph.DeletedScopes(kind);
        return new(name,reason,[..read,..write]);
    }

    void AddTool(string name,params PermissionTask[] tasks)
    {
        var header=new CheckBox {Content=name,FontWeight=FontWeights.SemiBold,Margin=new Thickness(6,2,0,2),
            ToolTip=new TextBlock {MaxWidth=420,TextWrapping=TextWrapping.Wrap,
                Text=string.Join("\n",tasks.Select(t=>t.Name+" — "+t.Reason))}};
        var body=new StackPanel {Margin=new Thickness(27,4,8,4)};
        var group=new Expander {Header=header,Content=body};
        PermissionChoices.Children.Add(group);
        var boxes=tasks.Select(task=>new CheckBox {
            Content=task,ContentTemplate=(DataTemplate)PermissionChoices.FindResource("TaskDetails"),
            ToolTip=new TextBlock {MaxWidth=420,TextWrapping=TextWrapping.Wrap,Text=task.Reason+"\n"+task.ScopeNames},
            Margin=new Thickness(0,5,0,5)
        }).ToArray();
        void Changed(object sender,RoutedEventArgs e)
        {
            int count=boxes.Count(b=>b.IsChecked==true);
            header.IsChecked=count==0 ? false : count==boxes.Length ? true : null;
            if (!selectingTools) UpdatePermissionSummary();
        }
        foreach (var box in boxes)
        {
            var task=(PermissionTask)box.Content;
            System.Windows.Automation.AutomationProperties.SetName(box,task.Name);
            System.Windows.Automation.AutomationProperties.SetHelpText(box,task.Reason+" "+task.ScopeNames);
            body.Children.Add(box);
            permissionTasks.Add(box);
            box.Checked+=Changed;
            box.Unchecked+=Changed;
        }
        header.Click+=(_,_)=>SetPermissions(boxes,header.IsChecked==true);
    }

    void SetPermissions(IEnumerable<CheckBox> boxes,bool value)
    {
        selectingTools=true;
        foreach (var box in boxes) box.IsChecked=value;
        selectingTools=false;
        UpdatePermissionSummary();
    }

    bool StandardTask(CheckBox box)=>!((PermissionTask)box.Content).Scopes.Any(s=>
        s is "Policy.Read.All" or "SignInIdentifier.Read.All" or "Application.ReadWrite.All" or "Organization.ReadWrite.All" or "AppRoleAssignment.ReadWrite.All" or "Directory.Read.All" or "Policy.ReadWrite.ApplicationConfiguration" or "User.DeleteRestore.All" or Graph.MfaScope || registerHelpDesk && s is "User.ManageIdentities.All" or SignInSwitch.Permission && registerHelpDesk);
    void ChooseAllTools(object sender,RoutedEventArgs e)=>SetPermissions(
        permissionTasks.Where(box=>sender!=SelectTools || StandardTask(box)),sender==SelectTools);

    void UpdatePermissionSummary()
    {
        int count=permissionTasks.Count(box=>box.IsChecked==true);
        int scopes=Requested.Length;
        PermissionCount.Text=$"{count} of {permissionTasks.Count} tasks   ·   {scopes} delegated permission{(scopes==1 ? "" : "s")}";
        ClearTools.IsEnabled=count>0;
        SelectTools.IsEnabled=permissionTasks.Any(b=>StandardTask(b) && b.IsChecked!=true);
        AllToolsNotice.Visibility=SelectTools.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
    }

    internal string[] Requested => teamSetup==TeamSetup.HelpLater?HelpScopes:permissionTasks.Where(box=>box.IsChecked==true)
        .SelectMany(box=>((PermissionTask)box.Content).Scopes).Prepend("Organization.Read.All").Distinct().ToArray();

    enum Stage { Connect, Choose, Team, Register, Desktop, Permissions, Export, Run, Protect, Assign, Consent, Test }
    static readonly Stage[] portalSteps=[Stage.Connect,Stage.Choose,Stage.Register,Stage.Desktop,Stage.Permissions,
        Stage.Protect,Stage.Assign,Stage.Consent,Stage.Test];
    static readonly Stage[] scriptSteps=[Stage.Connect,Stage.Choose,Stage.Export,Stage.Run,
        Stage.Protect,Stage.Assign,Stage.Consent,Stage.Test];
    static readonly Stage[] bothSteps=[Stage.Connect,Stage.Choose,Stage.Team,Stage.Run,Stage.Protect,Stage.Assign,Stage.Consent,Stage.Test];
    static readonly Stage[] laterSteps=[Stage.Connect,Stage.Team,Stage.Run,Stage.Protect,Stage.Assign,Stage.Consent];
    Stage[] Steps=>teamSetup==TeamSetup.Both?bothSteps:teamSetup==TeamSetup.HelpLater?laterSteps:UseMgGraph.IsChecked==true ? scriptSteps : portalSteps;

    sealed record Direction(string Heading,string Detail,string? Value=null)
    {
        public int Number {get;init;}
        public Visibility ValueVisibility=>Value==null ? Visibility.Collapsed : Visibility.Visible;
        public string CopyLabel=>"Copy "+Value;
    }

    internal void ShowConnection(int step)
    {
        StopWaiting();
        // Signing in is always for one of the two.
        if(step==0 && registered==null && teamSetup==TeamSetup.Both)FullAccess.IsChecked=true;
        RegistrationActions.Visibility=registered==null?Visibility.Collapsed:Visibility.Visible;
        // The help desk signs in with what it was sent. It doesn't make registrations.
        bool helper=ChoseHelp && registered==null && step==0;
        AccessChoice.Visibility=step<2 && registered==null && !helper && teamSetup!=TeamSetup.HelpLater?Visibility.Visible:Visibility.Collapsed;
        AccessQuestion.Text=step==1?"Who is this for?":"Registration access";
        BothAccess.Visibility=step==1?Visibility.Visible:Visibility.Collapsed;
        FullAccess.Content=step==1?"Administrators":Product.Full;
        ProfileHint.Visibility=NewRegistration.Visibility=registered==null && !helper?Visibility.Visible:Visibility.Collapsed;
        HelpPaste.Visibility=HelpAsk.Visibility=helper?Visibility.Visible:Visibility.Collapsed;
        SetupMethod.Visibility=teamSetup==TeamSetup.One?Visibility.Visible:Visibility.Collapsed;
        bool opening = Login.Visibility != Visibility.Visible;
        connectionStep=step;
        var stage=Steps[step];
        Shell.IsEnabled=false;
        Login.Visibility=Visibility.Visible;
        LoginError.Text="";
        SetupProgress.Visibility=step==0 ? Visibility.Collapsed : Visibility.Visible;
        SetupProgress.Maximum=Steps.Length-1;
        SetupProgress.Value=step;
        LoginLabel.Text=step==0 ? "MICROSOFT ENTRA EXTERNAL ID" : $"APP REGISTRATION     /     {step} OF {Steps.Length-1}";
        Existing.Visibility=step==0 ? Visibility.Visible : Visibility.Collapsed;
        PermissionsStep.Visibility=stage==Stage.Choose ? Visibility.Visible : Visibility.Collapsed;
        TeamStep.Visibility=stage==Stage.Team ? Visibility.Visible : Visibility.Collapsed;
        bool pages=stage is not (Stage.Connect or Stage.Choose or Stage.Team);
        Walkthrough.Visibility=pages ? Visibility.Visible : Visibility.Collapsed;
        if(stage==Stage.Team)DrawHelpTasks(TeamTasks,helpPicked,()=>DialogNext.IsEnabled=helpPicked.Count>0);
        SetupTenant.IsReadOnly=teamSetup==TeamSetup.HelpLater;
        DialogBack.Content=step==0 ? "Cancel" : "←  Back";
        if (!pages)
        {
            LoginTitle.Text=stage==Stage.Team ? "What can the help desk do?" : step==1 ? teamSetup==TeamSetup.Both ? "What can administrators do?" : "Choose delegated permissions" : graph==null ? "Connect tenant" : "Switch tenant";
            SwitchNotice.Visibility=graph==null ? Visibility.Collapsed : Visibility.Visible;
            SwitchNotice.Text=graph==null ? "" : $"Connected to {graph.Tenant.Name}  ·  {graph.Tenant.Id}\nSwitching clears previews, results and directory selections. Local inputs stay loaded. Cancel to keep this session.";
            DialogNext.Content=step==0 ? "Sign in with Microsoft   →" : teamSetup!=TeamSetup.One ? "Continue   →" : "Start walkthrough   →";
        }
        else ShowGuide(stage);
        if(stage==Stage.Team)DialogNext.IsEnabled=helpPicked.Count>0;
        DialogScroll.ScrollToTop();
        if (opening) LoadProfiles();
        if (step!=0) DialogBack.Focus();
        else if (helper && Profiles.Items.Count<2) PasteDetails.Focus();
        else if (Profiles.Items.Count>1) Profiles.Focus();
        else Target.Focus();
    }

    void ChangeSetupMethod(object sender,RoutedEventArgs e)
    {
        if (connectionStep==1) ShowConnection(1);
    }

    async void CopySetupValue(object sender,RoutedEventArgs e)
    {
        if (sender is not Button {Tag:string value} button) return;
        var label=button.Content;
        if(Equals(label,"Copied"))return;
        try
        {
            Clipboard.SetText(value);
            LoginError.Text="";
            button.Content="Copied";
            await Task.Delay(1500);
            button.Content=label;
        }
        catch (System.Runtime.InteropServices.ExternalException) { LoginError.Text="Clipboard unavailable. Try copying again."; }
    }

    void ShowGuide(Stage stage)
    {
        bool script=UseMgGraph.IsChecked==true;
        bool group=script && (OperatorGroup.IsChecked==true || teamSetup!=TeamSetup.One);
        ScriptSave.Visibility=stage==Stage.Export ? Visibility.Visible : Visibility.Collapsed;
        ScriptRun.Visibility=stage==Stage.Run ? Visibility.Visible : Visibility.Collapsed;
        ShellSource.Visibility=ScriptRun.Visibility;
        PortalLink.Visibility=stage is Stage.Run or Stage.Export ? Visibility.Collapsed : Visibility.Visible;
        ScopeReview.Visibility=stage is Stage.Permissions or Stage.Consent or Stage.Export ? Visibility.Visible : Visibility.Collapsed;
        ScopeReview.IsExpanded=stage==Stage.Permissions;
        var scopes=Requested;
        RequestedScopes.ItemsSource=scopes;
        ScopeHeading.Text=$"Microsoft Graph   /   {scopes.Length} delegated permission{(scopes.Length==1 ? "" : "s")}";
        void Page(string title,string area,string path,string next,string checkpoint,params Direction[] directions)
        {
            LoginTitle.Text=title;
            GuideArea.Text=area;
            GuidePath.Text=registered==null ? path : $"{path}\nTenant   {registered.Tenant}\nClient     {registered.Client}";
            DialogNext.Content=stage==Steps[^1] && teamSetup==TeamSetup.HelpLater?"Finish":next+"   →";
            Checkpoint.Text=checkpoint+(teamSetup==TeamSetup.Both && stage!=Stage.Run && stage!=Stage.Test?$" Do the same for {HelpMessages.App}.":"");
            Directions.ItemsSource=directions.Select((d,i)=>d with {Number=i+1}).ToArray();
        }
        const string registration="ENTRA ID   /   APP REGISTRATIONS";
        const string enterprise="ENTRA ID   /   ENTERPRISE APPLICATIONS";
        string permissions=RegistrationName+"  →  API permissions";
        switch (stage)
        {
            case Stage.Register:
                Page("Register the desktop app",registration,"New registration","Desktop sign-in",
                    "Keep this admin app separate from customer sign-up flows. This guide does not make changes in Entra.",
                    new("Switch to the external tenant","Open Entra. In Directories + subscriptions, switch to the external directory you plan to manage. Check its name and tenant ID."),
                    new("Create a single-tenant registration","Open App registrations → New registration. Enter the name below, select only this directory and leave Redirect URI blank for now. Select Register.",RegistrationName),
                    new("Keep both IDs handy","From Overview, record Directory (tenant) ID and Application (client) ID for sign-in. The Object ID identifies a different resource."));
                break;
            case Stage.Desktop:
                Page("Set up desktop sign-in",registration,RegistrationName+"  →  Authentication","Graph permissions",
                    "Use the Mobile and desktop platform. Leave implicit grants off and skip client secrets and certificates.",
                    new("Choose Mobile and desktop applications","Under Authentication, select Add a platform or Add redirect URI. Enter this address. It returns the browser sign-in to this app.","http://localhost"),
                    new("Add a second address for PowerShell","Conversions and saved scripts sign in through Windows. Replace the end with this app’s client ID.","ms-appx-web://Microsoft.AAD.BrokerPlugin/<client ID>"),
                    new("Save and verify","Select Configure or Save. Check that both addresses appear under Mobile and desktop applications."));
                break;
            case Stage.Permissions:
                Page("Add delegated permissions",registration,permissions,"Restrict access",
                    "Wait to grant admin consent until you have restricted sign-in and assigned the operators.",
                    new("Choose Microsoft Graph","Select Add a permission → Microsoft Graph → Delegated permissions. Operators will sign in with their own accounts."),
                    new("Add the scopes below","Search for each permission, expand its category and tick the matching name. Select Add permissions. Repeat for any remaining entries."),
                    new("Check the configured list","Compare each row and its Delegated type. On this new registration, remove unused defaults such as User.Read if absent from the list."));
                break;
            case Stage.Export:
                Page("Prepare the setup script","POWERSHELL   /   OPTIONS",RegistrationFile,"Choose how to run",
                    "On the next page you can run the script in PowerShell or save it for later. The script never grants consent or adds group members.",
                    new("Create or reuse the registration",$"PowerShell looks for {RegistrationName}. If it finds one compatible desktop client, verify its ID and review missing delegated permissions. Otherwise a new app is proposed only when no match exists."),
                    new("Choose who will get access","For a team, select the group option below. Create an empty security group or confirm reuse of one matching group. Check its owners and members before granting access."),
                    new("Install the Graph module if needed","In PowerShell 7.4 or later, run this once for your account. Creation requires Application.ReadWrite.All for the setup account.","Install-Module -Name Microsoft.Graph.Authentication -Scope CurrentUser"));
                break;
            case Stage.Run:
                Page(teamSetup==TeamSetup.Both?"Set up both teams":"Run or save the setup script","POWERSHELL   /   GUIDED SETUP",teamSetup==TeamSetup.Both?$"{RegistrationName}\n{HelpMessages.App}":RegistrationName,"Verify access",
                    "Continue after creation. If setup stops partway through, inspect the registration and assignments in Entra before retrying.",
                    new("Review the read-only preview","Sign in as an authorized administrator. For an invited guest, check the guest object ID in the external tenant. Verify the tenant, domain, permissions and group choice."),
                    new("Confirm only if everything matches","Type USE APP to reuse the verified client. CHECK optionally requests Directory.Read.All for the setup session to inspect consent. Changes require the tenant domain and a second sign-in."),
                    teamSetup!=TeamSetup.One ? new("Approve the permissions",teamSetup==TeamSetup.Both?"Microsoft asks once for each app, so its page opens twice. Then you are connected as an administrator.":"Microsoft’s page opens in your browser. Then you get a message to send to the help desk.") :
                    new("Finish connecting","Keep this page open. The app fills in both IDs after creation. If running separately, copy TenantId and ClientId and continue to Verify access."));
                ShowRegistrationFile();
                break;
            case Stage.Protect:
                Page("Require assignment",enterprise,"All applications  →  "+RegistrationName+"  →  Properties","Assign operators",
                    registered is {Consent:RegistrationConsent.Unknown or RegistrationConsent.AdditionalGrants}
                        ? registered.AccessNote : "Assignment controls who can sign in. Operators still need the appropriate directory roles for their tasks.",
                    new("Find the enterprise app","Switch to the same external tenant. Open Enterprise applications and search by Application (client) ID to distinguish apps with similar names."),
                    new("Restrict access",script ? "The script requires assignment for both new and reused apps. Verify that Assignment required? is Yes under Properties." : "Open Properties. Set Assignment required? to Yes and select Save. Reopen Properties to confirm the setting."),
                    new("Review owners","Under Owners, keep only trusted administrators who should manage this application."));
                break;
            case Stage.Assign when group:
                Page("Add the operator team",enterprise,RegistrationName+"  →  Users and groups","Review consent",
                    "If the assignment is missing, stop before consent. Creating a group alone does not assign it to the app.",
                    new("Verify the group assignment",$"Look for {RegistrationName} Operators under Users and groups. Verify the assigned group ID against the PowerShell output."),
                    new("Find the security group","Open Entra ID → Groups → All groups. Search for the group and match its Object ID with the Security group ID from the script.",RegistrationName+" Operators"),
                    new("Add approved operators","Review existing members first. Add only approved operators directly under Members. Limit who can edit membership. Nested groups do not grant access."));
                break;
            case Stage.Assign:
                Page("Assign individual operators",enterprise,RegistrationName+"  →  Users and groups","Review consent",
                    "External tenants require Graph for group assignment. If the app already exists, avoid running the creation script again.",
                    new("Start an assignment","Open the enterprise app and select Users and groups → Add user/group."),
                    new("Choose approved operators","Open the user picker. Search by sign-in name, choose the approved accounts and confirm with Select."),
                    new("Confirm access","Use Default Access if shown. Select Assign, then verify each operator appears in the list."));
                break;
            case Stage.Consent:
                Page("Review admin consent",registration,permissions,"Test access",
                    registered?.AccessNote ?? "Consent applies across this tenant. If the button is unavailable, send the tenant ID, client ID and permission list to an authorized administrator.",
                    new("Return to the registration","In App registrations, open the matching client ID. Verify the external tenant name and check every configured permission against the list below."),
                    new("Check existing grants first","Skip approval if all selected scopes are already granted. Review additional grants before granting admin consent again, as it can revoke earlier access. Approve only the intended tenant and permissions."),
                    new("Confirm the status","Refresh API permissions. Each selected delegated permission should show Granted for your tenant. Investigate any missing or unexpected entries before sign-in."));
                break;
            case Stage.Test:
                Page("Test the connection","EEID TOOLS   /   CONNECT TENANT","New connection",registered==null?"Enter connection IDs":"Sign in with Microsoft",
                    "This walkthrough cannot verify portal changes. Test with an unassigned non-admin account too. It should be blocked. Global Administrators are exempt from assignment.",
                    registered!=null ? new("Check the IDs","Compare the tenant and client IDs above with the registration in Entra.") : new("Collect the two IDs",script ? "Use TenantId and ClientId from the script output or the registration’s Overview page." : $"Open App registrations → {RegistrationName} → Overview and copy the Directory (tenant) ID and Application (client) ID."),
                    new("Connect an assigned operator",registered!=null?"Continue to sign in as an assigned operator. The IDs are already filled in.":"Continue to New connection. Paste both IDs, optionally save a local profile and select Sign in with Microsoft."),
                    new("Verify before making changes","Check the tenant name and ID in the header. Try a read-only preview using one of the selected tools."));
                break;
        }
    }

    void BeginSetup(object sender,RoutedEventArgs e)
    {
        registered=null;
        SetupTenant.Text=sender==OpenSetup && Guid.TryParse(Target.Text,out var id) && id!=Guid.Empty ? id.ToString() : "";
        ShowConnection(1);
    }

    void CloseConnection(object sender,RoutedEventArgs e)
    {
        StopWaiting();
        registered=null;
        requestedPage=null;
        resumeBranding=false;
        PasteDetails.Clear();
        if(teamSetup==TeamSetup.Both)FullAccess.IsChecked=true;
        else if(teamSetup==TeamSetup.HelpLater)
        {
            teamSetup=TeamSetup.One;
            SetRegistration(graph==null?ChoseHelp:helpConnection);
        }
        Login.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        Connection.Focus();
    }

    void DialogKeys(object sender, KeyEventArgs e)
    {
        if(e.OriginalSource is HelpTip {IsChecked:true})return;
        if (e.Key==Key.Escape) { CloseConnection(sender,e); e.Handled=true; }
        else if (e.Key==Key.Enter && connectionStep==0 && e.OriginalSource==ProfileName)
        { e.Handled=true; SaveProfile(sender,e); }
        else if (e.Key==Key.Enter && DialogNext.IsEnabled && connectionStep==0 && e.OriginalSource is TextBox)
        { e.Handled=true; NextConnection(sender,e); }
    }

    void PreviousConnection(object sender,RoutedEventArgs e)
    {
        if(pendingSetup!=null && registered!=null)ReviewAccess(sender,e);
        else if (connectionStep==0 || connectionStep==1 && teamSetup==TeamSetup.HelpLater) CloseConnection(sender,e);
        else if(registered is {} result && Steps[connectionStep]==Stage.Protect)
            ReadyToConnect(result,"Verify access and grant admin consent before signing in.");
        else ShowConnection(connectionStep-1);
    }

    async void NextConnection(object sender,RoutedEventArgs e)
    {
        if(!DialogNext.IsEnabled)return;
        if (connectionStep!=0)
        {
            if (connectionStep<Steps.Length-1) ShowConnection(connectionStep+1);
            else if(teamSetup==TeamSetup.HelpLater)
            {
                // Without an answer from the script there is nothing to hand over.
                CloseConnection(sender,e);
                if(teamHelp is {} help)ShowTeams(help,teamApproved,false);
            }
            else if(registered is {} result)
            {
                ReadyToConnect(result,"Sign in with an assigned operator account.");
                await ConnectEnteredIds();
            }
            else
            {
                Profiles.SelectedIndex=0;
                Target.Clear();
                if(UseMgGraph.IsChecked==true && Guid.TryParse(SetupTenant.Text,out var setupId) && setupId!=Guid.Empty)
                    Target.Text=setupId.ToString();
                ClientId.Clear();
                ProfileName.Clear();
                ShowConnection(0);
                Target.Focus();
            }
            return;
        }
        await ConnectEnteredIds();
    }

    async Task ConnectEnteredIds()
    {
        if (!ReadIds(out var tenant,out var client)) return;
        var result=registered;
        var previous=graph;
        bool resume=resumeBranding;
        var page=requestedPage;
        bool help=registerHelpDesk,both=teamSetup==TeamSetup.Both && result!=null;
        CloseConnection(DialogNext,new RoutedEventArgs());
        async Task Go()
        {
            if(!await SignIn(tenant,client,help,page) && result==null && !resume)ShowProblem("Couldn’t sign in",Status.Text,()=>_=Go());
        }
        await Go();
        if(result!=null && result.Tenant==tenant && result.Client==client && graph!=previous &&
            graph?.Tenant.Id==tenant && graph.ConnectedClient==client)RememberRegistration(graph.Tenant,client);
        if(result!=null && result.Tenant==tenant && result.Client==client && graph==previous)
        {
            requestedPage=page;
            resumeBranding=resume;
            ReadyToConnect(result,"Sign-in didn’t finish. Verify operator assignment and admin consent, allow time for propagation, then try signing in again.");
            LoginError.Text=Status.Text;
            if(both)teamSetup=TeamSetup.Both;
            return;
        }
        if(both && graph!=null && graph!=previous)ShowTeams(teamHelp,teamApproved,true);
        if(resume && !helpDesk)
        {
            ShowPage(NavBranding);
            // Return to the step that asked for a connection.
            OpenTemplates(DialogNext,new RoutedEventArgs());
            ChooseModern();
            if(graph==null)DesignMessage.Text=Status.Text;
        }
    }

    void OpenPortal(object sender, RoutedEventArgs e)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://entra.microsoft.com/") {UseShellExecute=true}); }
        catch (Exception) { LoginError.Text="Open https://entra.microsoft.com in a browser."; }
    }

    internal string RegistrationScript()
    {
        if(teamSetup==TeamSetup.Both)return SetupScript(RegistrationFile,RegistrationName,Requested,true,HelpMessages.App,HelpScopes);
        return SetupScript(RegistrationFile,RegistrationName,Requested,OperatorGroup.IsChecked==true || teamSetup==TeamSetup.HelpLater);
    }

}
