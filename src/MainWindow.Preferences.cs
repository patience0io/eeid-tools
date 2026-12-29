using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

// Shows what the app remembers on this computer, and clears it. Scripts, backups, logs and password files are never touched here.
public partial class MainWindow
{
    // Why is set when it can't be cleared now. Loss is empty when nothing is lost. Clear is false when the file couldn't be changed.
    sealed record Kept(string Icon,string Name,string Plural,int Count,string Detail,string? Why,string Loss,Func<bool> Clear);
    IInputElement? beforePreferences;
    bool drawingPreferences;

    void SetupPreferences()
    {
        PreferView.ItemsSource=Views;
        PreferSize.ItemsSource=PageSize.ItemsSource;
        PreferView.SelectionChanged+=(_,_)=>{if(!drawingPreferences && PreferView.SelectedIndex>=0)PageView.SelectedIndex=PreferView.SelectedIndex;};
        PreferSize.SelectionChanged+=(_,_)=>{if(!drawingPreferences && PreferSize.SelectedIndex>=0)PageSize.SelectedIndex=PreferSize.SelectedIndex;};
        // Ctrl and + also works while the page is open.
        foreach(var box in new[]{PageView,PageSize})box.SelectionChanged+=(_,_)=>{if(PreferencesDialog.Visibility==Visibility.Visible)DrawLook();};
        Foot.SizeChanged+=(_,_)=>FitFoot();
        ProductFoot.SizeChanged+=(_,_)=>FitFoot();
        HideUnusable.IsVisibleChanged+=(_,_)=>FitFoot();
    }

    // Without much room, the icon is enough.
    void FitFoot()
    {
        double taken=((DockPanel)Foot.Child).Children.Cast<UIElement>().Where(c=>c!=Status && c!=PreferencesButton).Sum(c=>c.DesiredSize.Width);
        PreferencesLabel.Visibility=Foot.ActualWidth-60-taken-130>=170?Visibility.Visible:Visibility.Collapsed;
    }

    void OpenPreferences(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        beforePreferences=System.Windows.Input.Keyboard.FocusedElement;
        PreferencesSaid.Text="";
        DrawPreferences();
        Shell.IsEnabled=false;
        PreferencesDialog.Visibility=Visibility.Visible;
        PreferencesScroll.ScrollToTop();
        PreferencesDone.Focus();
    }

    void ClosePreferences(object sender,RoutedEventArgs e)
    {
        PreferencesDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        beforePreferences?.Focus();
        ReadAfterRole();
    }

    void PreferencesKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape || e.Handled)return;
        e.Handled=true;
        ClosePreferences(sender,e);
    }

    void DrawPreferences()
    {
        DrawLook();
        PreferNotify.IsEnabled=!NotifyBlocked;
        PreferNotify.IsChecked=Versions.On && !NotifyBlocked;
        PreferNotifyNote.Text=NotifyBlocked?"Your organization turned this off.":"Asks GitHub once a day.";
        KeptRows.Children.Clear();
        var all=Remembered();
        foreach(var kept in all)DrawKept(kept,kept==all[0]);
        ClearAll.IsEnabled=all.Any(Clearable) || !FirstLookKept;
        ClearAll.ToolTip=ClearAll.IsEnabled?null:"Nothing to clear";
    }

    static bool Clearable(Kept kept)=>kept.Count>0 && kept.Why==null;

    // ---- The look ----

    bool FirstLookKept=>display is {Scale:1,Minimal:false,HideTools:false,Folds.Count:0,Tenants.Count:0,ShellHeight:250};

    void DrawLook()
    {
        drawingPreferences=true;
        PreferView.SelectedIndex=PageView.SelectedIndex;
        PreferSize.SelectedIndex=PageSize.SelectedIndex;
        PreferHide.IsChecked=display.HideTools;
        DrawRole();
        drawingPreferences=false;
        ResetLook.IsEnabled=!FirstLookKept;
        ResetLook.ToolTip=FirstLookKept?"Everything looks the way it did at first":"Full view at 100%, all tools, and sections, tab colors and the PowerShell panel as they were at first";
    }

    void PreferHideChosen(object sender,RoutedEventArgs e){KeepHidden(PreferHide.IsChecked==true);DrawLook();}

    bool PlainAgain()
    {
        PageView.SelectedIndex=0;
        PageSize.SelectedIndex=Array.IndexOf(DisplaySettings.Sizes,1);
        display.Folds.Clear();
        display.Tenants.Clear();
        display.ShellHeight=250;
        if(shellOpen)SizeShell(display.ShellHeight);
        display.HideTools=false;
        HideTools();
        return display.Save();
    }

    void ResetLookChosen(object sender,RoutedEventArgs e)
    {
        bool done=PlainAgain();
        DrawPreferences();
        PreferencesSaid.Text=done?"The look is back to how it was at first.":NotSaved;
    }

    void PreferNotifyChosen(object sender,RoutedEventArgs e){ChooseNotify(PreferNotify.IsChecked==true);DrawPreferences();}

    // ---- What was saved ----

    const string NotSaved="This couldn’t be saved. Check the space and permissions on this computer.";

    static string Some(IEnumerable<string> names)
    {
        var all=names.ToArray();
        return string.Join(", ",all.Take(3))+(all.Length>3?$" and {all.Length-3} more":"");
    }

    Kept[] Remembered()
    {
        const string busy="Close the open guide first. It uses this.",broken="The file can’t be read, so it stays as it is. Look in the app folder.";
        ConnectionProfile[] profiles=[];
        string? profileIssue=null;
        try{profiles=ProfileStorage.Read();}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){profileIssue=broken;}
        string Known(Guid tenant)=>tenant==Guid.Empty?"a plan without a tenant":graph?.Tenant.Id==tenant?graph.Tenant.Name:profiles.FirstOrDefault(p=>p.TenantId==tenant)?.Name??$"tenant {tenant.ToString()[..8]}…";
        var plans=learning.Plans.Where(p=>p.Value.Begun || p.Value.Key!=null).Select(p=>p.Key).ToArray();
        string? open=guide==null?null:busy,mailIssue=Emails.Issue==null?open:broken;
        int used=Emails.Setups.Count==0 && Emails.Mail!=new MailSettings()?1:Emails.Setups.Count;
        List<Kept> all=[
            new("\uE71B","Connection profiles","connection profiles",profiles.Length,Some(profiles.Select(p=>p.Name)),profileIssue,
                "You need the tenant ID and client ID to connect again. The app registrations in Entra stay.",()=>{
                    try{PopulateProfiles(ProfileStorage.Clear(),null);return true;}
                    catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidDataException){return false;}
                }),
            new("\uE9D5","New tenant wizard","wizard progress",plans.Length,"Answers, finished steps and what apps recognize a customer by, for "+Some(plans.Select(Known)),learning.Unavailable?broken:open,
                "The wizard starts from the beginning for every tenant. Nothing changes in Entra.",ForgetWizard),
            new("\uE70F","Email templates","email templates",Emails.Templates.Count,Some(Emails.Templates.Select(t=>t.Name)),mailIssue,
                "Your own templates are deleted. The examples stay.",()=>Emails.Clear(templates:true)),
            new("\uE715","Email setups","email setups",used,Emails.Setups.Count==0?"The one used last: "+Emails.Mail.Summary:Some(Emails.Setups.Select(s=>s.Name)),mailIssue,
                "You enter the mailbox or mail server again next time. Nothing changes in Microsoft 365.",()=>Emails.Clear(setups:true)),
            new("\uE790","Email sender and colors","email sender and colors",Emails.Looks.Count,"Company, colors and logo for "+Some(Emails.Looks.Keys.Select(Known)),mailIssue,
                "The app fills these in from the tenant again next time.",()=>Emails.Clear(looks:true)),
            new("\uE753","Azure job locations","Azure job locations",display.Azure.Count,"Where jobs run for "+Some(display.Azure.Keys.Select(Known)),null,
                "Jobs in Azure keep running. The app asks where to look the next time.",()=>{display.Azure.Clear();return display.Save();})];
        // Only for people who have it.
        if(display.FaxRefused)all.Add(new("\uE749","Fax numbers are left out","the note about fax numbers",1,"Entra refused a change to one, so the app stopped offering it",null,
            "",()=>{UpdateField.FaxRefused=display.FaxRefused=false;return display.Save();}));
        return [..all];
    }

    bool ForgetWizard()
    {
        learning.Plans.Clear();
        learning.Last=Guid.Empty;
        wizardAway=false;
        RestoreLearning();
        learning.Save();
        return !learning.Unavailable;
    }

    void DrawKept(Kept kept,bool first)
    {
        var row=new DockPanel{Margin=new Thickness(14,11,14,11)};
        var icon=new TextBlock{Text=kept.Icon,FontFamily=Icons,FontSize=17,Foreground=kept.Count>0?Teal:Muted,Width=22,Margin=new Thickness(0,0,14,0),VerticalAlignment=VerticalAlignment.Center};
        DockPanel.SetDock(icon,Dock.Left);
        row.Children.Add(icon);
        var clear=new Button{Content=kept.Loss==""?"Offer them again":"Clear",Style=(Style)Resources["Quiet"],FontSize=13,Padding=new Thickness(12,5,12,5),Margin=new Thickness(14,0,0,0),
            VerticalAlignment=VerticalAlignment.Center,IsEnabled=Clearable(kept),ToolTip=kept.Why??(kept.Count==0?"Nothing is saved":null)};
        ToolTipService.SetShowOnDisabled(clear,true);
        AutomationProperties.SetName(clear,$"{clear.Content}: {kept.Name}");
        clear.Click+=(_,_)=>ClearKept(kept);
        DockPanel.SetDock(clear,Dock.Right);
        row.Children.Add(clear);
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        text.Children.Add(new TextBlock{Text=kept.Count>0 && kept.Loss!=""?$"{kept.Name}  ·  {kept.Count:N0}":kept.Name,FontWeight=FontWeights.SemiBold});
        text.Children.Add(new TextBlock{Text=kept.Why!=null && (kept.Count>0 || kept.Why.StartsWith("The file"))?kept.Why:kept.Count==0?"Nothing saved":kept.Detail,FontSize=13,Foreground=Muted,TextWrapping=TextWrapping.Wrap});
        row.Children.Add(text);
        KeptRows.Children.Add(new Border{BorderBrush=Edge,BorderThickness=new Thickness(0,first?0:1,0,0),Child=row});
    }

    void ClearKept(Kept kept)
    {
        if(kept.Loss!="" && !Ask($"Clear {kept.Plural}?",$"{kept.Detail}\n\n{kept.Loss}","Clear"))return;
        bool done=kept.Clear();
        DrawPreferences();
        PreferencesSaid.Text=!done?NotSaved:kept.Loss==""?"Fax numbers are offered again.":$"Cleared: {kept.Plural}.";
    }

    void ClearAllChosen(object sender,RoutedEventArgs e)
    {
        var gone=Remembered().Where(Clearable).ToArray();
        string lines=string.Join('\n',gone.Where(k=>k.Loss!="").Select(k=>$"•  {k.Name} ({k.Count:N0})").Append("•  The look: view, page size, sections and colors"));
        if(!Ask("Clear all preferences?",$"This clears:\n{lines}\n\nYou stay connected. Your scripts, backups, logs and password files stay, and so does your choice about new versions. Nothing changes in Entra or Azure.","Clear all"))return;
        // Every part is tried, also after one that fails.
        bool done=gone.Select(k=>k.Clear()).ToArray().All(ok=>ok) & PlainAgain();
        DrawPreferences();
        PreferencesSaid.Text=!done?"Some of it couldn’t be cleared. What is left is listed above.":Remembered().Any(k=>k.Count>0)?"Cleared, except what an open guide uses.":"Everything is cleared.";
    }

    void PreferencesFolder(object sender,RoutedEventArgs e){if(!OpenRoot())PreferencesSaid.Text="The folder couldn’t be opened. Check your access to Local AppData.";}
}
