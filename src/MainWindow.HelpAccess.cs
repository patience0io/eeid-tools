using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace Eeid;

// Access for the help desk: asking an administrator for it, and setting it up as an administrator.
public partial class MainWindow
{
    enum TeamSetup { One, Both, HelpLater }
    // Who the guided setup is for.
    TeamSetup teamSetup;
    HashSet<string> helpPicked=HelpTask.Usually;
    // The help desk's registration from this setup, and whether an administrator approved it.
    RegistrationResult? teamHelp;
    bool teamApproved;
    string[] HelpScopes=>HelpTask.ScopesOf(helpPicked);

    void DrawHelpTasks(StackPanel body,HashSet<string> chosen,Action changed)
    {
        body.Children.Clear();
        foreach(var task in HelpTask.All)
        {
            var words=new StackPanel{Margin=new Thickness(4,0,0,0)};
            words.Children.Add(new TextBlock{Text=task.Name,FontWeight=FontWeights.SemiBold});
            words.Children.Add(new TextBlock{Text=task.Detail,Foreground=Muted,FontSize=13,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,1,0,0)});
            var box=new CheckBox{Content=words,IsChecked=chosen.Contains(task.Id),Margin=new Thickness(0,0,0,11),ToolTip=string.Join("\n",task.Scopes)};
            System.Windows.Automation.AutomationProperties.SetName(box,task.Name);
            System.Windows.Automation.AutomationProperties.SetHelpText(box,task.Detail);
            box.Click+=(_,_)=>{if(box.IsChecked==true)chosen.Add(task.Id);else chosen.Remove(task.Id);changed();};
            body.Children.Add(box);
        }
    }

    // ---- Help desk: ask the administrator ----

    HashSet<string> asked=[];
    bool askedFromConnect;
    bool AskingMore=>graph!=null && helpConnection;

    void AskForMore(object sender,RoutedEventArgs e)=>OpenAsk(false);
    void AskFromConnect(object sender,RoutedEventArgs e){CloseConnection(sender,e);OpenAsk(true);}

    void OpenAsk(bool connecting)
    {
        if(running!=null)return;
        askedFromConnect=connecting;
        // What works already stays ticked, so the administrator sees the whole list.
        asked=AskingMore?HelpTask.All.Where(t=>graph!.Missing(t.Scopes).Length==0).Select(t=>t.Id).ToHashSet():HelpTask.Usually;
        AskTitle.Text=AskingMore?"Ask for more":"Ask your administrator";
        AskLead.Text=AskingMore?"What does your team need? The tools you already have are ticked.":
            "The app needs a registration in your tenant, and an administrator has to make it. Choose what your team needs. The app writes the message.";
        AskResult.Text="";
        AskPreview.IsExpanded=false;
        DrawHelpTasks(AskTasks,asked,DrawAsk);
        DrawAsk();
        Shell.IsEnabled=false;
        AskDialog.Visibility=Visibility.Visible;
        AskCopy.Focus();
    }

    internal string AskMessage()=>AskingMore?HelpMessages.More(asked,graph!.Tenant,graph.ConnectedClient,graph.Missing(HelpTask.ScopesOf(asked))):HelpMessages.Request(asked);
    internal string AskScript()=>SetupScript(HelpMessages.Script,HelpMessages.App,HelpTask.ScopesOf(asked),true);

    void DrawAsk()
    {
        AskResult.Text="";
        AskCopy.IsEnabled=AskSave.IsEnabled=asked.Count>0;
        AskText.Text=asked.Count>0?AskMessage():"Choose at least one task.";
        AskSave.Visibility=AskingMore?Visibility.Collapsed:Visibility.Visible;
    }

    void CopyAsk(object sender,RoutedEventArgs e)=>
        CopyText(AskMessage(),AskingMore?"Message copied. Send it to your administrator.":"Message copied. Save the script too, and send both to your administrator.",AskResult);

    void SaveAsk(object sender,RoutedEventArgs e)
    {
        var save=new SaveFileDialog{Filter="PowerShell script|*.ps1",FileName=HelpMessages.Script,Title="Save the script for your administrator"};
        if(save.ShowDialog(this)!=true)return;
        try
        {
            File.WriteAllText(save.FileName,AskScript());
            AskResult.Text="Script saved. Attach it to the message.";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){AskResult.Text="The script couldn’t be saved. Choose another folder.";}
    }

    internal void DismissAsk(object sender,RoutedEventArgs e)
    {
        AskDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        if(askedFromConnect)ShowConnection(0);
    }

    void AskKeys(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;DismissAsk(sender,e);}}

    // ---- Help desk: paste the reply ----

    void DetailsPasted(object sender,TextChangedEventArgs e)
    {
        string text=PasteDetails.Text;
        PasteHint.Visibility=text==""?Visibility.Visible:Visibility.Collapsed;
        LoginError.Text="";
        if(text.Trim()==""){PasteNote.Text="";return;}
        if(ConnectionDetails.Read(text) is not {} found){PasteNote.Text="No tenant ID and client ID in this text. Paste the whole message.";return;}
        Profiles.SelectedIndex=0;
        Target.Text=found.Tenant.ToString();
        ClientId.Text=found.Client.ToString();
        PasteNote.Text=(found.Name==""?"Both IDs are filled in.":$"Found {found.Name}.")+" Now sign in.";
    }

    // ---- Administrators: both teams, or the help desk later ----

    void SetUpHelpDesk(object sender,RoutedEventArgs e)
    {
        if(graph is not {} directory){ShowConnection(0);return;}
        registered=null;
        teamHelp=null;
        HelpDeskAccess.IsChecked=true;
        teamSetup=TeamSetup.HelpLater;
        UseMgGraph.IsChecked=true;
        SetupTenant.Text=directory.Tenant.Id.ToString();
        ShowConnection(1);
    }

    void TeamChosen()
    {
        if(teamSetup==TeamSetup.Both)
        {
            UseMgGraph.IsChecked=true;
            if(permissionTasks.All(b=>b.IsChecked!=true))SetPermissions(permissionTasks.Where(StandardTask),true);
        }
        if(Login.Visibility==Visibility.Visible && connectionStep==1)ShowConnection(1);
    }

    // Microsoft approves one app at a time.
    async Task<bool> Approve(RegistrationResult result,string[] scopes,CancellationToken ct)
    {
        try
        {
            return await result.Prompt(scopes,uri=>{using var browser=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});},ct,
                "Done. Return to the app.");
        }
        catch(Exception){return false;}
    }

    async Task ApproveHelp()
    {
        if(teamHelp is not {CanPrompt:true} help || teamApproved)return;
        using var waiting=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        pendingSetup=waiting;
        DialogNext.IsEnabled=Existing.IsEnabled=false;
        RegistrationMessage.Text="2 of 2: approve the permissions for the help desk in your browser.";
        bool approved=await Approve(help,HelpScopes,waiting.Token);
        if(pendingSetup!=waiting)return;
        StopWaiting();
        teamApproved=approved;
    }

    async Task FinishHelpLater(RegistrationResult result,bool prompt)
    {
        bool approved=result.Consent==RegistrationConsent.Granted;
        if(prompt && result.CanPrompt)
        {
            using var waiting=new CancellationTokenSource(TimeSpan.FromMinutes(5));
            pendingSetup=waiting;
            LaunchSetup.IsEnabled=DialogNext.IsEnabled=false;
            LaunchSetup.Content="Approve it in your browser…";
            approved=await Approve(result,HelpScopes,waiting.Token);
            if(pendingSetup!=waiting)return;
            StopWaiting();
        }
        CloseConnection(DialogNext,new());
        ShowTeams(result,approved,false);
    }

    // ---- The last page ----

    HashSet<string> teamTasks=[];

    internal void ShowTeams(RegistrationResult? help,bool approved,bool both)
    {
        if(graph==null)return;
        (teamHelp,teamApproved)=(help,approved);
        teamTasks=[..helpPicked];
        TeamsTitle.Text=teamHelp==null?"The help desk isn’t ready yet":both?"Both teams are set up":"The help desk is set up";
        TeamsResult.Text="";
        DrawTeams(both);
        Shell.IsEnabled=false;
        TeamsDialog.Visibility=Visibility.Visible;
        (teamHelp==null?TeamsDone:TeamsCopy).Focus();
    }

    void DrawTeams(bool both)
    {
        TeamsBody.Children.Clear();
        if(both)Row(TeamsBody,"Administrators","You are connected with this registration",Chips.Make("Ready",Tone.Good));
        if(teamHelp==null)
        {
            Row(TeamsBody,Product.Help,"The registration wasn’t finished",Chips.Make("Not finished",Tone.Warn));
            Tip(TeamsBody,"You can go on with the administrator tools. To finish, open Configuration and choose Set up help desk access. It only adds what is missing.",true);
        }
        else
        {
            Row(TeamsBody,Product.Help,teamApproved?"Its permissions are approved":"An administrator still has to approve its permissions",Chips.Make(teamApproved?"Ready":"Needs approval",teamApproved?Tone.Good:Tone.Warn));
            if(!teamApproved && !teamHelp.CanPrompt)Words(TeamsBody,teamHelp.AccessNote,top:6);
            Heading(TeamsBody,"What’s next");
            Rich(TeamsBody,$"1.  **Add people to the help desk group.** Only its members can use the app.\n2.  **Send them the message.** They paste it in the app to connect.\n3.  **Check their roles.** {HelpTask.Roles(teamTasks)}");
        }
        TeamsCopy.Visibility=TeamsAdd.Visibility=teamHelp==null?Visibility.Collapsed:Visibility.Visible;
        TeamsApprove.Visibility=teamHelp?.CanPrompt==true && !teamApproved?Visibility.Visible:Visibility.Collapsed;
        teamsBoth=both;
    }

    bool teamsBoth;

    void CopyInvite(object sender,RoutedEventArgs e)
    {
        if(graph==null || teamHelp==null || teamHelp.Tenant!=graph.Tenant.Id)return;
        CopyText(HelpMessages.Invite(graph.Tenant,teamHelp.Client,teamTasks),"Message copied. Send it to the help desk.",TeamsResult);
    }

    async void ApproveTeam(object sender,RoutedEventArgs e)
    {
        if(teamHelp is not {} help || !TeamsApprove.IsEnabled)return;
        TeamsApprove.IsEnabled=false;
        TeamsResult.Text="Go on in your browser.";
        using var waiting=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        bool approved=await Approve(help,HelpTask.ScopesOf(teamTasks),waiting.Token);
        TeamsApprove.IsEnabled=true;
        // The page may have been closed, or opened again for another setup.
        if(teamHelp!=help || TeamsDialog.Visibility!=Visibility.Visible)return;
        teamApproved=approved;
        TeamsResult.Text=teamApproved?"Approved.":"The approval wasn’t confirmed. Try again, or approve it in Entra under API permissions.";
        DrawTeams(teamsBoth);
    }

    async void AddHelpDesk(object sender,RoutedEventArgs e)
    {
        if(graph is not {} directory)return;
        string name=HelpMessages.App+" Operators";
        GroupMatch? group=null;
        TeamsAdd.IsEnabled=false;
        try{group=(await directory.QuickGroups(name,CancellationToken.None)).Found.SingleOrDefault(g=>g.Name==name && g.Fixed==null);}
        catch(Exception){ /* The person can choose the group in the guide. */ }
        TeamsAdd.IsEnabled=true;
        if(graph!=directory || TeamsDialog.Visibility!=Visibility.Visible)return;
        DismissTeams(sender,e);
        StartMembers(Goal.AddMembers,group==null?null:new(group.Id,group.Name));
        if(group==null)Status.Text=$"Choose the group {name}. A new group can take a minute to appear.";
    }

    void DismissTeams(object sender,RoutedEventArgs e){TeamsDialog.Visibility=Visibility.Collapsed;Shell.IsEnabled=true;}
    void TeamsKeys(object sender,KeyEventArgs e){if(e.Key==Key.Escape){e.Handled=true;DismissTeams(sender,e);}}

    internal static string SetupScript(string file,string name,string[] scopes,bool group,string? otherName=null,string[]? otherScopes=null)
    {
        using var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("Register.ps1.template")!;
        using var reader=new StreamReader(stream);
        static string Names(string[] all)=>string.Join(", ",all.Select(s=>$"'{s}'"));
        return reader.ReadToEnd().Replace("EEID-Register.ps1",file).Replace("__APP_NAME__",name).Replace("__SCOPES__",Names(scopes)).Replace("__GROUP__",group?"$true":"$false")
            .Replace("# __OTHER_TEAM__",otherName==null?"":$"$teams+=@{{Name='{otherName}';Requested=@({Names(otherScopes!)})}}");
    }
}
