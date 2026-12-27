using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace Eeid;

public enum HelpTopic { Overview, Apps, Flows, Branding, Profiles, Permissions, Registration, Providers,
    Assignment, Reports, Reconcile, Mapping, Provision, Automation, Workspace, AppAccess, SecondFactor }

public sealed record HelpNote(string Title,string Detail,string Tip);

public sealed class HelpTip:ToggleButton
{
    public static DataTemplateKey NoteTemplateKey {get;}=new(typeof(HelpNote));
    HelpTopic topic;
    public HelpTopic Topic
    {
        get=>topic;
        set
        {
            topic=value;
            Show(Describe(value));
        }
    }

    // A note that is made on the page itself.
    internal void Show(HelpNote note)
    {
        IsChecked=false;
        Tag=note;
        if(ToolTip is System.Windows.Controls.ToolTip preview)preview.Content=note;
        AutomationProperties.SetName(this,"Help · "+note.Title);
        AutomationProperties.SetHelpText(this,note.Detail+" "+note.Tip);
    }

    public HelpTip()
    {
        Content="?";
        LostKeyboardFocus+=(_,_)=>IsChecked=false;
        Unloaded+=(_,_)=>IsChecked=false;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        ToolTip=new System.Windows.Controls.ToolTip {
            Content=Tag,ContentTemplate=(DataTemplate)FindResource(NoteTemplateKey),
            Style=(Style)FindResource(typeof(System.Windows.Controls.ToolTip))
        };
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if(e.Key==Key.Escape && IsChecked==true){IsChecked=false;e.Handled=true;return;}
        if(e.Key==Key.Enter){OnClick();e.Handled=true;return;}
        base.OnKeyDown(e);
    }

    static HelpNote Describe(HelpTopic key)=>key switch
    {
        HelpTopic.Overview=>new("What’s in this inventory?",
            "Counts reflect the connected directory and the permissions available at refresh. An unavailable count can mean a missing permission or an unsupported API.",
            "Check coverage before treating an empty list as a missing configuration."),
        HelpTopic.Apps=>new("Registration or enterprise app?",
            "A registration defines the client. Its enterprise app controls access in this tenant. The client ID links the two, but their object IDs differ.",
            "Use Test apps to validate a flow. Use Manage access to review assignments and group roles."),
        HelpTopic.AppAccess=>new("Manage access through a group",
            "Find groups assigned to the application and review their roles. Only direct group members receive the assignment. Recent changes can take time to appear.",
            "A group can grant other access too. Check its purpose before adding or removing users. Changing the app assignment itself needs Full administration access."),
        HelpTopic.Flows=>new("Public site or restricted portal?",
            "Sign-up and sign-in (SUSI) lets new customers register on a public site. Choose sign-in only (SI) for a vendor or SAML portal where accounts are provisioned first.",
            "Several apps can share a flow. Each app uses one flow. SI still needs assignment or app authorization to restrict access."),
        HelpTopic.Branding=>new("Legacy and modern sign-in UX",
            "Company branding sets the tenant default. An app theme can override parts of it. With federation, customers may still see classic Entra pages before or after a redirect. The provider controls its own page.",
            "The modernized UX preview affects the whole tenant. Federation is unsupported and may fall back or fail. Test every provider in a lab first."),
        HelpTopic.Profiles=>new("Save a connection locally",
            "A profile stores a friendly name, tenant ID and client ID on this device. Sign-in still happens through Microsoft.",
            "Include the environment in the name, such as Customer portal · Lab. Verify the tenant ID before a write."),
        HelpTopic.Permissions=>new("Choose access by task",
            "Delegated permissions allow the client to act for the signed-in operator. Admin consent, permission to use the app and directory roles are separate checks.",
            "Start with read-only tasks. Grant write permissions only to operators who need them."),
        HelpTopic.Registration=>new("What will customers enter?",
            "Email comes from authentication. With name collection enabled, customers also enter first and last names. No template asks for a display name.",
            "People without a display name show up as “unknown”. Configuration > Tenant automation fills in their name."),
        HelpTopic.Providers=>new("Choose the sign-in method",
            "An email code needs no password, but those customers can’t use passkeys yet. A password needs a recovery plan. A flow change alone doesn’t convert existing accounts, and going from codes to passwords means a new account for most people.",
            "If you require MFA after email OTP, plan for SMS or an authenticator app. An email code can’t count twice."),
        HelpTopic.SecondFactor=>new("Why can’t I choose this?",
            "Customers already sign in with an email code, and Microsoft doesn’t accept it as both factors.",
            "To use email codes here, choose Email and password in User experience."),
        HelpTopic.Assignment=>new("Who can complete the test?",
            "Choose the PowerShell operator or one user or group already assigned to this app’s registration. A group grants access to its eligible members. The script never adds group members.",
            "Use a dedicated test identity. A customer who completes sign-up still needs assignment before accessing this app."),
        HelpTopic.Reports=>new("Understand the report scope",
            "The user list shows accounts as they are now. The sign-in report depends on the chosen period and how long Entra keeps your logs.",
            "The sign-in report shows who used the app, not who may use it. See the app’s access for that."),
        HelpTopic.Reconcile=>new("Keep removals narrow",
            "A managed CSV limits the users considered. Check mismatches against a trusted source before enabling removal. This is a one-time run.",
            "Never grant privileged access based on an attribute customers can edit themselves."),
        HelpTopic.Mapping=>new("Match first, then map",
            "Object IDs are stable within the source tenant. Email matching finds password and email code customers. Blank cells and ignored columns leave values unchanged.",
            "Choose Custom for a discovered tenant attribute. For another app, choose Directory extension and look up its client ID."),
        HelpTopic.Provision=>new("Create new accounts",
            "Map the sign-in email separately from the profile name. Existing accounts are skipped or flagged for review.",
            "Try a small file first. To change people who already exist, use Update profiles."),
        HelpTopic.Automation=>new("Test the runbook separately",
            "These jobs run in Azure Automation, not in this app. They use their own app registration, certificate and permissions.",
            "Run the test plan without ApplyTo first. Grant write access and add a schedule after the counts look right."),
        HelpTopic.Workspace=>new("Which access type fits?",
            "Help desk covers users, group members, app access and sign-in tests. Full administration adds turning sign-in on or off, new groups, branding and tenant settings.",
            "Use a separate app registration for each team. This choice sets the screens you see. The signed-in account and the client’s delegated permissions control access."),
        _=>throw new System.ArgumentOutOfRangeException(nameof(key))
    };
}
