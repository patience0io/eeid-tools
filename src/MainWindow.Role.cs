using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

// Who uses the app. It decides which pages and tools show. Entra and the registration still decide what works.
public partial class MainWindow
{
    static readonly string[] Roles=[Product.Full,Product.Help];
    // What the connected registration is for. helpDesk is what the pages show.
    bool helpConnection;
    // The pages showed less before, so the tenant has to be read again.
    bool readAgain;
    bool ChoseHelp=>display.Role==Product.Help;

    // All that the help desk gets. A tool that its registration can't use is left out too.
    Button[] HelpTools=>[FindUsers,CreateUsers,UpdateProfiles,OpenConversion,OpenMembership,OpenRemoval,
        TaskFind,TaskCreate,TaskUpdate,TaskConvert,TaskAdd,TaskRemove,TaskTest];
    Button[] HelpOnly=>[TaskFind,TaskAdd,TaskRemove];
    // The help desk test only needs the apps, not the user flows. Looking someone up doesn't need the report.
    AccessNeed? HelpNeed(Button tool)=>!helpDesk?null:tool==TaskTest?new("",["Application.Read.All"],[]):tool==FindUsers?new("",["User.Read.All"],[]):null;
    bool Gone(Button tool)=>helpDesk?!HelpTools.Contains(tool) || Unusable(tool):HelpOnly.Contains(tool) || display.HideTools && Unusable(tool);
    bool OffLimits(Button page)=>helpDesk && (page==NavAuthentication || page==NavBranding || page==NavConfig);

    // Limits the screens to what the connected registration is meant for.
    bool SetAccess(bool help)
    {
        helpConnection=help;
        return ApplyRole();
    }

    // The narrower one wins: a registration for the help desk never shows more, whatever was chosen.
    bool ApplyRole()
    {
        bool help=helpConnection || ChoseHelp;
        LimitedAccess.Visibility=helpConnection && !ChoseHelp?Visibility.Visible:Visibility.Collapsed;
        if(helpDesk==help)return false;
        helpDesk=help;
        var full=help?Visibility.Collapsed:Visibility.Visible;
        foreach(var item in new FrameworkElement[]{NavAuthentication,NavBranding,NavConfig,NavGuides,MailUsers,FilesScripts,AttentionPanel,
            Script,UpdateScript,GroupScript,ReportScript})item.Visibility=full;
        StartAsk.Visibility=help?Visibility.Visible:Visibility.Collapsed;
        StartFresh.Visibility=full;
        TaskTest.Content=help?"Test a sign-in":"Test user sign-in";
        System.Windows.Automation.AutomationProperties.SetHelpText(TaskTest,help?"Open an app the way a customer does.":"Try a user flow the way a customer would.");
        if(help)browsingGuides=false;
        if(help && shells.Count==0)shellOpen=false;
        ReportKind.ItemsSource=ScriptExport.Tools.Where(t=>t.Input==ScriptInput.Report && (!help || t.Id!=Goal.AppSignIns)).ToArray();
        ReportKind.SelectedIndex=0;
        return true;
    }

    // Changing it only changes the pages. The sign-in stays.
    void ChooseRole(bool help)
    {
        display.Role=help?Product.Help:Product.Full;
        display.Save();
        if(ApplyRole())
        {
            Log.Info("Role",display.Role);
            if(graph!=null && !helpDesk){ClearInventory(clearMappings:false);readAgain=true;}
            else ShowPage(currentPage);
            UpdateAccess();
            DrawShells();
        }
        SetRegistration(help);
    }

    // The help desk registration reads less than the other pages need.
    void ReadAfterRole()
    {
        if(!readAgain)return;
        readAgain=false;
        if(graph!=null && inventory==null && OnWorkbench(currentPage))RefreshInventory(this,new());
    }

    // ---- The first question ----

    IInputElement? beforeRole;

    void AskRole()
    {
        var saved=SavedProfiles();
        // Someone who used the app before gets a likely answer.
        RoleFull.IsChecked=saved.Length>0 && !saved.All(p=>p.HelpDesk);
        RoleHelp.IsChecked=saved.Length>0 && saved.All(p=>p.HelpDesk);
        RoleDone.IsEnabled=saved.Length>0;
        beforeRole=System.Windows.Input.Keyboard.FocusedElement;
        Shell.IsEnabled=false;
        RoleDialog.Visibility=Visibility.Visible;
        (RoleHelp.IsChecked==true?RoleHelp:RoleFull).Focus();
    }

    void RolePicked(object sender,RoutedEventArgs e)=>RoleDone.IsEnabled=true;

    void KeepRole(object sender,RoutedEventArgs e)
    {
        if(RoleFull.IsChecked!=true && RoleHelp.IsChecked!=true)return;
        RoleDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        ChooseRole(RoleHelp.IsChecked==true);
        beforeRole?.Focus();
    }

    void RoleKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Enter || e.Handled || !RoleDone.IsEnabled || e.OriginalSource is Button)return;
        e.Handled=true;
        KeepRole(sender,e);
    }

    // ---- Preferences ----

    void SetupRole()
    {
        PreferRole.ItemsSource=Roles;
        PreferRole.SelectionChanged+=(_,_)=>{
            if(drawingPreferences || PreferRole.SelectedIndex<0)return;
            ChooseRole(PreferRole.SelectedIndex==1);
            DrawPreferences();
        };
        ApplyRole();
        if(ChoseHelp)SetRegistration(true);
    }

    void DrawRole()
    {
        PreferRole.SelectedIndex=ChoseHelp?1:0;
        // An open guide can be one that the other role doesn't have.
        PreferRole.IsEnabled=guide==null && Home.Visibility==Visibility.Visible;
        PreferRole.ToolTip=PreferRole.IsEnabled?null:"Close the open guide first";
        PreferRoleNote.Text=helpConnection && !ChoseHelp?"You are connected with a registration for the help desk, so you see the help desk tools now.":
            ChoseHelp?"Shows only what a help desk needs.":"Shows every tool.";
        PreferHide.Visibility=helpDesk?Visibility.Collapsed:Visibility.Visible;
    }
}
