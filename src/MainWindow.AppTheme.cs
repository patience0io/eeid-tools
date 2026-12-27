using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

public partial class MainWindow
{
    sealed record ThemeOption(string Label,InventoryItem? App,InventoryItem? Theme)
    {
        public override string ToString()=>Label;
    }
    // The dialog opens from an app or from a theme. The other side is chosen in it.
    InventoryItem? themeApp,themeChosen;

    static InventoryItem[] ThemesOf(InventoryItem app)=>app.Related.Where(r=>r.Area==Graph.Themes).Distinct().ToArray();
    string? ThemeIssue=>inventory==null?null:inventory.Issues.GetValueOrDefault(Graph.Themes)??inventory.Issues.GetValueOrDefault(Graph.ThemeLinks);
    InventoryItem? DefaultTheme=>inventory?.In(Graph.Themes).FirstOrDefault(t=>t.IsDefaultTheme);
    // What an app without its own theme shows.
    string PlainLook=>DefaultTheme is {} theme?$"Default theme ({theme.Name})":"Company branding";
    // An app of this inventory that customers can sign in to. It doesn't have to be the one on screen.
    bool CanTheme(InventoryItem app)=>!refreshNeeded && graph!=null && inventory?.Tenant.Id==graph.Tenant.Id && inventory.Items.Contains(app) && app is {Area:Graph.Apps,SystemApp:false} && !app.DesktopClient && Enterprise(app)!=default && Guid.TryParse(app.Id,out _);

    void UpdateThemeStrip(InventoryItem? row)
    {
        bool show=!helpDesk && currentPage==NavApplications && row!=null && CanTheme(row);
        ThemeStrip.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        var own=ThemesOf(row!);
        ThemeChip.Content=Chips.Make(ThemeIssue!=null?"Couldn’t be read":own.Length>1?$"{own.Length} themes":own.Length==1?own[0].Name:DefaultTheme!=null?"Default":"Company branding",own.Length>1?Tone.Warn:Tone.Plain);
        ThemeSummary.Text=ThemeIssue!=null?"Check it in Entra under Custom branding. "+ThemeIssue+".":own.Length>1?string.Join(", ",own.Select(t=>t.Name)):
            own.Length==1?ThemeNote(own[0]):DefaultTheme is {} theme?$"Uses {theme.Name}, the look for every app without its own theme.":"No theme of its own.";
        ChangeTheme.Content=ThemeIssue!=null?"Open Entra ↗":own.Length==0?"Assign theme":"Change theme";
        ChangeTheme.IsEnabled=ThemeIssue!=null || own.Length<=1 && inventory!.In(Graph.Themes).Any();
        ChangeTheme.ToolTip=ChangeTheme.IsEnabled?null:own.Length>1?"More than one theme lists this app. Review it in Entra.":"Create a theme under Branding first.";
    }

    string ThemeNote(InventoryItem theme)=>theme.UxTag==SignInDesign.Modern?ModernState==false?"Modern UX. The modernized pages are off in this tenant, so its new look doesn’t show yet.":"Modern UX":theme.UxTag;

    // Under a theme's details on the Branding page.
    void UpdateThemeAssign(InventoryItem? row)
    {
        bool show=currentPage==NavBranding && row?.Area==Graph.Themes && graph!=null;
        AssignTheme.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        AssignTheme.Content=ThemeIssue!=null?"Assign in Entra   ↗":"Assign to an app   →";
        AssignTheme.IsEnabled=ThemeIssue!=null || !refreshNeeded && FreeApps(row!).Length>0;
        AssignTheme.ToolTip=AssignTheme.IsEnabled?null:refreshNeeded?"Refresh the inventory first.":"Every app that can have a theme already uses this one.";
    }

    InventoryItem[] FreeApps(InventoryItem theme)=>inventory==null?[]:
        [..inventory.In(Graph.Apps).Where(a=>CanTheme(a) && !ThemesOf(a).Contains(theme) && ThemesOf(a).Length<=1).OrderBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase)];

    void OpenAppTheme(object sender,RoutedEventArgs e)
    {
        if(ThemeIssue!=null){OpenWeb("https://entra.microsoft.com/");return;}
        if(InventoryList.SelectedItem is InventoryItem app)OpenTheme(app,null);
    }

    void AssignFromTheme(object sender,RoutedEventArgs e)
    {
        if(ThemeIssue!=null){OpenWeb("https://entra.microsoft.com/");return;}
        if(InventoryList.SelectedItem is InventoryItem theme && theme.Area==Graph.Themes)OpenTheme(null,theme);
    }

    void OpenTheme(InventoryItem? app,InventoryItem? theme,bool chosen=false)
    {
        if(running!=null || graph==null || inventory==null || helpDesk || refreshNeeded || ThemeIssue!=null || app!=null && !CanTheme(app))return;
        themeApp=app;
        themeChosen=theme;
        bool byApp=app!=null;
        var current=app==null?null:ThemesOf(app).FirstOrDefault();
        ThemeFor.Text=byApp?app!.Name:theme!.Name;
        ThemeTenant.Text=$"{graph.Tenant.Name}   ·   {graph.Tenant.Id}";
        ThemePath.Text=byApp?"APPS    /    THEME":"BRANDING    /    ASSIGN THEME";
        ThemeCurrentLabel.Text=byApp?"CURRENT THEME":"THEME";
        ThemeCurrent.Text=byApp?current?.Name??PlainLook:theme!.Name;
        ThemeClient.Text=byApp?"Client   "+app!.Id:string.Join("   ·   ",new[]{theme!.UxTag,theme.Hint}.Where(t=>t!=""));
        ThemePrompt.Text=byApp?"Change to":"Assign to";
        System.Windows.Automation.AutomationProperties.SetName(ThemeTargetBox,byApp?"New theme":"App");
        ThemeTargetBox.ItemsSource=byApp?inventory.In(Graph.Themes).Where(t=>t!=current).OrderBy(t=>t.Name).Select(t=>new ThemeOption(t.UxTag==""?t.Name:$"{t.Name}   ·   {t.UxTag}",app,t))
                .Concat(current==null?[]:new[]{new ThemeOption("Remove theme",app,null)}).ToArray():
            FreeApps(theme!).Select(a=>new ThemeOption($"{a.Name}   ·   {ThemesOf(a).FirstOrDefault()?.Name??"No theme of its own"}",a,theme)).ToArray();
        ThemeTargetBox.SelectedItem=chosen?ThemeTargetBox.Items.Cast<ThemeOption>().FirstOrDefault(o=>o.Theme==theme):null;
        ThemeFeedback.Text="";
        Shell.IsEnabled=false;
        ThemeDialog.Visibility=Visibility.Visible;
        ShowThemeChoice(this,null!);
        ThemeTargetBox.Focus();
    }

    internal ThemeMove? PlannedTheme()
    {
        if(graph==null || ThemeTargetBox.SelectedItem is not ThemeOption {App:{} app} choice)return null;
        return PlanTheme(app,choice.Theme);
    }

    ThemeMove PlanTheme(InventoryItem app,InventoryItem? theme)
    {
        static ThemeLink? Link(InventoryItem? theme)=>theme==null?null:new(theme.Id,theme.Name);
        return new(graph!.Tenant.Id,Guid.Parse(app.Id),app.Name,Link(ThemesOf(app).FirstOrDefault()),Link(theme),PlainLook);
    }

    void ShowThemeChoice(object sender,SelectionChangedEventArgs e)
    {
        var plan=PlannedTheme();
        ApplyTheme.IsEnabled=plan!=null;
        ApplyTheme.Content=(plan?.Action??(themeApp!=null && ThemesOf(themeApp).Length>0?"Change theme":"Assign theme"))+"…";
        ThemeNotes.Visibility=plan==null?Visibility.Collapsed:Visibility.Visible;
        if(plan==null)return;
        ThemeCompare.Text=$"Now   {plan.From?.Name??plan.Fallback}\nAfter   {plan.To?.Name??plan.Fallback}";
        var next=((ThemeOption)ThemeTargetBox.SelectedItem).Theme;
        ThemeWarning.Text="Only the look of the sign-in pages changes. Who can sign in, and how, stays the same. It can take a few minutes to show, so test in a private window."+
            (plan.From!=null && plan.To!=null?"\nThe app has no theme of its own for a moment. If the new one fails, the old one is restored.":"")+
            (next?.UxTag==SignInDesign.Modern && ModernState==false?"\nThe modernized pages are off in this tenant. Turn them on under Branding to see this theme’s new look.":"");
    }

    async void CommitTheme(object sender,RoutedEventArgs e)
    {
        if(PlannedTheme() is not {} plan)return;
        var theme=themeChosen;
        bool fromApp=currentPage==NavApplications;
        if(await ApplyThemeMove(plan,HideTheme) is not {} outcome)return;
        HideTheme();
        Status.Text=outcome;
        if(fromApp)SelectApp(plan.Client);
        else SelectTheme(theme?.Name??plan.To?.Name);
    }

    // Confirms, applies and reads the inventory again. Null when nothing was started.
    async Task<string?> ApplyThemeMove(ThemeMove plan,Action? applied=null)
    {
        if(running!=null || graph is not {} directory || !Confirm(directory.Tenant,plan.Title,plan.Action,plan.Preview))return null;
        string outcome="";
        await Busy("Rechecking and updating the theme…",async ct=>{
            refreshNeeded=true;
            try
            {
                await directory.MoveTheme(plan,ct);
                outcome=plan.To==null?$"{plan.App} no longer has its own theme.":$"{plan.App} now uses {plan.To.Name}. Test user sign-in in a private window.";
            }
            catch(InvalidDataException ex){outcome=ex.Message;}
            catch(NotSentException){outcome="Stopped before anything was sent.";}
            catch(GraphError ex){outcome=ex.Status is 401 or 403?"Entra refused the change. Check EventListener.ReadWrite.All and the Organizational Branding Administrator and Application Administrator roles, or assign the theme in Entra.":
                $"Graph returned HTTP {ex.Status}. Nothing was confirmed. Check the theme in Entra under Custom branding.";}
            applied?.Invoke();
            await ReadInventory(ct);
        });
        return outcome==""?Status.Text:refreshNeeded?outcome+" Refresh inventory.":outcome;
    }

    void SelectTheme(string? name)
    {
        if(currentPage!=NavBranding || explorerRows.FirstOrDefault(i=>i.Area==Graph.Themes && i.Name==name) is not {} row)return;
        InventoryList.SelectedItem=row;
        InventoryList.ScrollIntoView(row);
    }

    // After a theme was created: the new inventory has it, and the app it was made for is already chosen.
    async Task AssignNewTheme(ThemeTarget app)
    {
        brandComplete=false; // The refresh happens here, not when the page closes.
        CloseDesigner(TemplateGallery,new());
        if(refreshNeeded)await Busy("Reading the new theme…",ReadInventory);
        var theme=inventory?.In(Graph.Themes).FirstOrDefault(t=>t.Name.Equals(app.ThemeName,StringComparison.OrdinalIgnoreCase));
        var row=inventory?.In(Graph.Apps).FirstOrDefault(a=>a.Id.Equals(app.Client.ToString(),StringComparison.OrdinalIgnoreCase));
        ShowPage(NavBranding);
        SelectTheme(theme?.Name);
        if(theme!=null && row!=null && ThemeIssue==null && CanTheme(row))OpenTheme(row,theme,chosen:true);
        else Status.Text=ThemeIssue!=null?"The app can’t read which apps use a theme. Assign it in Entra under Custom branding.":"Graph doesn’t list the new theme yet. Refresh in a minute, then choose Assign to an app.";
    }

    void HideTheme()
    {
        if(ThemeDialog.Visibility!=Visibility.Visible)return;
        ThemeDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        themeApp=themeChosen=null;
        ThemeTargetBox.ItemsSource=null;
    }

    void DismissTheme(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        HideTheme();
        (currentPage==NavBranding?AssignTheme:ChangeTheme).Focus();
    }

    void ThemeKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape || e.Handled || ThemeTargetBox.IsDropDownOpen)return;
        DismissTheme(sender,e);
        e.Handled=true;
    }
}
