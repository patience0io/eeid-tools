using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

public partial class MainWindow
{
    Button? DesignReturn;

    void SetupFlowTools()
    {
        FlowCards.ItemsSource=FlowTemplate.All;
        FlowRiskText.Text=FlowTemplate.CodeRisk;
        NewFlowName.TextChanged+=(_,_)=>ValidateDraft();
        CollectNames.Click+=(_,_)=>ValidateDraft();
        Cards(TestFlow,o=>((InventoryItem)o).Name,o=>FlowNote((InventoryItem)o)+(PagesApp((InventoryItem)o)!=null?"   ·   Preview app is ready":""));
        Cards(PagesTheme,o=>o.ToString()!);
        testSteps=new(this,TestSteps,TestQuestion,TestHint,DesignScroll,[
            new("What to see",()=>"What do you want to see?",()=>"",TestKindPage),
            new("User flow",()=>"Which user flow do you want to test?",()=>"The test app is linked to this one. How it signs people in doesn’t change.",TestFlowPage)
                {Needs=FlowIssue,Settled=()=>FlowIssue()==null && (TestFlow.Items.Count==1 || (TestFlow.SelectedItem as InventoryItem)?.Id==givenFlow)},
            new("Preview app",()=>ReadyPages==null?"Set up a small preview app":"The preview app is ready",()=>ReadyPages==null?"You do this once per user flow. Your own apps don’t change.":"",TestPreviewPage)
                {Included=()=>PagesOnly,Needs=()=>ReadyPages==null?"Set up the preview app first.":null,Settled=()=>ReadyPages!=null},
            new("Theme",()=>"Which theme do you want to see?",()=>"Only the preview app changes. Your own apps keep their theme.",TestThemePage){Included=()=>PagesOnly,Settled=()=>!CanPickTheme},
            new("Sign in",()=>"Ready to look",()=>"Your browser opens the real sign-in pages.",TestOpenPage){Included=()=>PagesOnly},
            new("Where it runs",()=>"Where do you want to run SSO Test App?",()=>"It signs in through your user flow and shows every claim, with OIDC and SAML.",TestPlacePage){Included=()=>TestFull.IsChecked==true},
            new("Set it up",()=>OtherTesterFlow==null?"Set up SSO Test App":"Move SSO Test App to this user flow",()=>OtherTesterFlow==null?"You do this once. Your own apps don’t change.":"",TestSetupPage){Included=()=>TestFull.IsChecked==true},
            new("Sign in",()=>"Sign in and read the claims",()=>"Use a made-up customer. Run the commands in the folder of SSO Test App.",TestUsePage){Included=()=>TestFull.IsChecked==true}],DrawTest);
        TestPlace.SelectionChanged+=(_,_)=>TestRoute();
        TestFlow.SelectionChanged+=(_,_)=>{previewStarted=false;FillPagesThemes();TestRoute();};
        foreach(var kind in new[]{TestPages,TestFull})kind.Checked+=(_,_)=>TestRoute();
        PagesTheme.SelectionChanged+=(_,_)=>TestRoute();
    }

    internal PopupSteps testSteps=null!;
    string? givenFlow;
    // The preview app's setup runs in PowerShell. Until it's found, the main button looks for it.
    bool previewStarted,fillingTest;

    void ShowPortal(object sender,RoutedEventArgs e)=>new RequirementsGuide(this,Companion.Portal).ShowGuide(this);
    void ShowTester(object sender,RoutedEventArgs e)=>new RequirementsGuide(this,Companion.Tester).ShowGuide(this);

    void OpenValidation(object sender,RoutedEventArgs e)=>
        OpenTest((Button)sender,sender==ValidateFlow?(InventoryList.SelectedItem as InventoryItem)?.Id:null,full:null);

    // With a kind and a flow already chosen, it opens at the first page that still needs an answer.
    void OpenTest(Button from,string? flow,bool? full)
    {
        if(graph==null)return;
        ShowDesigner(false);
        DesignReturn=from;
        fillingTest=true;
        previewStarted=false;
        givenFlow=flow;
        FillTestFlows(flow);
        FillPagesThemes();
        (full==true?TestFull:TestPages).IsChecked=true;
        TestPlace.SelectedIndex=0;
        fillingTest=false;
        testSteps.Start(TestKindPage);
        if(full!=null)testSteps.Next();
        TestRoute();
    }

    // An answer changed: later pages follow it.
    void TestRoute()
    {
        if(fillingTest || TestOptions.Visibility!=Visibility.Visible)return;
        DesignMessage.Text=testSteps.Current.Page==TestFlowPage?FlowIssue()??"":"";
        if(testSteps.Blocked is {} step)testSteps.Go(step);
        else testSteps.Draw();
        UpdateAccess();
    }

    string? FlowIssue()
    {
        if(TestFlow.SelectedItem is not InventoryItem flow)return TestFlow.Items.Count>0?"Choose a user flow to continue.":
            refreshNeeded || inventory==null || inventory.Issues.ContainsKey(Graph.Flows)?"Refresh inventory with EventListener.Read.All to choose a flow.":
            "Create a flow under Sign-in → Flow templates first.";
        return Guid.TryParse(flow.Id,out var id) && id!=Guid.Empty && (Companion.Pages+flow.Name).Length<=256 &&
            !string.IsNullOrWhiteSpace(flow.Name) && !Regex.IsMatch(flow.Name,@"[\p{Cc}\p{Cf}]")?null:"This flow’s ID or name can’t be used for a test app. Check it in Entra.";
    }

    string FlowNote(InventoryItem flow)=>FlowMethods(flow)+"   ·   "+(flow.Fields.GetValueOrDefault("Sign-up allowed")?.ToLowerInvariant()=="false"?"Sign-in only":"Sign-up and sign-in");

    // Fills the page on screen and names its buttons.
    void DrawTest()
    {
        var page=testSteps.Current.Page;
        var flow=TestFlow.SelectedItem as InventoryItem;
        TestContext.Visibility=flow==null || page==TestFlowPage || page==TestSetupPage || page==TestUsePage || page==TestKindPage && givenFlow==null?Visibility.Collapsed:Visibility.Visible;
        TestFlowName.Text="User flow   ·   "+flow?.Name;
        DesignBack.Content=testSteps.First?"Close":"←  Back";
        DesignGo.Content="Continue   →";
        DesignGo.IsEnabled=testSteps.Current.Needs()==null;
        DesignSave.Visibility=Visibility.Collapsed;
        DesignSave.IsEnabled=true;
        void Second(string text){DesignSave.Content=text;DesignSave.Visibility=Visibility.Visible;}
        if(page==TestPreviewPage)
        {
            ValidationName.Text=Companion.Pages+flow?.Name;
            PagesSetup.Visibility=ReadyPages==null?Visibility.Visible:Visibility.Collapsed;
            PagesReady.Visibility=ReadyPages==null?Visibility.Collapsed:Visibility.Visible;
            PagesName.Text=ReadyPages?.App.Name??"";
            PagesMethods.Text=flow==null?"":FlowNote(flow);
            if(ReadyPages!=null)return;
            PagesCheck.Visibility=previewStarted?Visibility.Collapsed:Visibility.Visible;
            DesignGo.Content=previewStarted?"Check again":"Save & run setup…";
            DesignGo.IsEnabled=flow!=null;
            Second(previewStarted?"Run the setup again…":"Save PowerShell…");
        }
        else if(page==TestThemePage)
        {
            DesignGo.Content=PlannedPagesTheme()==null?"Continue   →":"Use this theme…";
            PagesThemeNote.Text=ThemeIssue!=null?"The app’s theme couldn’t be read. Check it in Entra under Custom branding.":!CanPickTheme?"This tenant has no themes yet. Create one under Branding to see it here.":
                "In use now: "+(ReadyPages is {} ready?ThemesOf(ready.App).FirstOrDefault()?.Name??PlainLook:"");
        }
        else if(page==TestOpenPage)
        {
            privateBrowser=PrivateBrowser.Default();
            DesignGo.Content="Open in a private window   ↗";
            DesignGo.IsEnabled=privateBrowser!=null;
            if(privateBrowser==null)DesignMessage.Text="A private window can’t be opened from here in your default browser. Copy the link into one.";
            Second("Copy link");
            PagesFacts.Children.Clear();
            if(ReadyPages is not {} ready)return;
            Fact(PagesFacts,"Signs in with",FlowNote(flow!));
            Fact(PagesFacts,"Theme",ThemeIssue!=null?"Couldn’t be read":ThemesOf(ready.App).FirstOrDefault()?.Name??PlainLook);
            Fact(PagesFacts,"Preview app",ready.App.Name);
        }
        else if(page==TestSetupPage && flow!=null)DrawTesterSetup(flow);
        else if(page==TestUsePage)
        {
            DesignGo.Content="Done";
            DrawTesterUse();
        }
    }

    void TestBackward()
    {
        if(running!=null)return;
        DesignMessage.Text="";
        if(!testSteps.Back()){CloseDesigner(this,new());return;}
        UpdateAccess();
    }

    void NextTestPage(string message="")
    {
        DesignMessage.Text="";
        testSteps.Next();
        if(message!="")DesignMessage.Text=message;
        UpdateAccess();
    }

    // The main button and the one beside it do what they say on each page.
    async Task TestForward(object sender)
    {
        if(running!=null || testSteps.Blocked!=null)return;
        var page=testSteps.Current.Page;
        bool main=sender==DesignGo;
        if(page==TestPreviewPage && ReadyPages==null)
        {
            if(previewStarted && main)await LookForPages();
            else await SetUpPages(main || previewStarted);
        }
        else if(page==TestThemePage && PlannedPagesTheme()!=null)await UsePagesTheme();
        else if(page==TestOpenPage){if(ReadyPages is {} ready)OpenPages(ready.Route,sender);}
        else if(page==TestUsePage)CloseDesigner(sender,new());
        else if(testSteps.Current.Needs()==null)NextTestPage();
    }

    static string ScriptIssue(Exception ex)=>ex switch{
        System.IO.InvalidDataException=>ex.Message,
        _=>"Check the output path and file permissions."};

    void FillTestFlows(string? chosen)
    {
        TestFlow.ItemsSource=graph!=null && inventory?.Tenant.Id==graph.Tenant.Id && !refreshNeeded?inventory.In(Graph.Flows).OrderBy(f=>f.Name).ToArray():[];
        TestFlow.SelectedItem=TestFlow.Items.Cast<InventoryItem>().FirstOrDefault(f=>f.Id==chosen)??(TestFlow.Items.Count==1?TestFlow.Items[0]:null);
    }

    // ---- Only the sign-in pages ----

    bool PagesOnly=>TestPages.IsChecked==true;
    (InventoryItem App,SignInRoute Route)? ReadyPages=>TestFlow.SelectedItem is InventoryItem flow?PagesApp(flow):null;
    bool CanPickTheme=>ReadyPages is {} ready && ThemeIssue==null && ThemesOf(ready.App).Length<=1 && inventory!.In(Graph.Themes).Any();
    bool OnThemePage=>testSteps.Current.Page==TestThemePage;
    AccessNeed PagesThemeNeed=>new("Theme",ThemeRead,["EventListener.ReadWrite.All"]){Inline=true};

    // The preview app of this flow, once it is complete.
    internal (InventoryItem App,SignInRoute Route)? PagesApp(InventoryItem flow)
    {
        foreach(var app in flow.Related.Where(a=>a is {Area:Graph.Apps,ToolApp:true} && (a.Fields.GetValueOrDefault("Registration name")??a.Name) is {} name && (name==Companion.Pages+flow.Name || name==Companion.OldPages+flow.Name)))
            if(app.SignIns.FirstOrDefault(r=>r.Redirect==Companion.PagesEnd) is {} route)return (app,route);
        return null;
    }

    void FillPagesThemes()
    {
        if(ReadyPages is not {} found){PagesTheme.ItemsSource=null;return;}
        var own=ThemesOf(found.App).FirstOrDefault();
        PagesTheme.ItemsSource=new[]{new ThemeOption(PlainLook,found.App,null)}.Concat(CanPickTheme?inventory!.In(Graph.Themes).OrderBy(t=>t.Name).Select(t=>new ThemeOption(t.UxTag==""?t.Name:$"{t.Name}   ·   {t.UxTag}",found.App,t)):[]).ToArray();
        PagesTheme.SelectedItem=PagesTheme.Items.Cast<ThemeOption>().FirstOrDefault(o=>o.Theme==own);
        PagesTheme.IsEnabled=CanPickTheme;
    }

    internal ThemeMove? PlannedPagesTheme()
    {
        if(graph==null || PagesTheme.SelectedItem is not ThemeOption {App:{} app} choice || !CanTheme(app))return null;
        var own=ThemesOf(app).FirstOrDefault();
        return own==choice.Theme?null:PlanTheme(app,choice.Theme);
    }

    async Task UsePagesTheme()
    {
        bool allowed=await AskAccess(PagesThemeNeed);
        Shell.IsEnabled=false;
        if(!allowed){DesignMessage.Text=Status.Text;UpdateAccess();return;}
        if(PlannedPagesTheme() is not {} plan || await ApplyThemeMove(plan) is not {} outcome)return;
        RedrawTest();
        // Moves on only when the preview app really has the chosen theme now.
        if(OnThemePage && ReadyPages is {} ready && ThemesOf(ready.App).FirstOrDefault()?.Name==plan.To?.Name)NextTestPage(outcome);
        else DesignMessage.Text=outcome;
    }

    // The inventory was read again. The answers stay.
    void RedrawTest()
    {
        var chosen=(TestFlow.SelectedItem as InventoryItem)?.Id;
        Shell.IsEnabled=false;
        fillingTest=true;
        bool started=previewStarted;
        FillTestFlows(chosen);
        FillPagesThemes();
        previewStarted=started;
        fillingTest=false;
        TestRoute();
    }

    async void CheckPages(object sender,RoutedEventArgs e)=>await LookForPages();

    async Task LookForPages()
    {
        if(running!=null)return;
        await Busy("Looking for the preview app…",ReadInventory);
        RedrawTest();
        if(testSteps.Current.Page!=TestPreviewPage)return;
        if(ReadyPages!=null)NextTestPage();
        else DesignMessage.Text="The preview app isn’t ready yet. Finish the setup in PowerShell. A new app can take a minute to show.";
    }

    internal string PagesScript()=>AppScript(ChosenFlow(),Companion.Pages,"web",Companion.PagesEnd,"openid","profile");

    async Task SetUpPages(bool run)
    {
        try
        {
            var picker=ScriptDialog("EEID-UserSignIn-Preview.ps1");
            if(picker.ShowDialog(this)!=true)return;
            System.IO.File.WriteAllText(picker.FileName,PagesScript());
            if(!run){DesignMessage.Text="Script saved. Run it in PowerShell 7.4+ for a preview. Add -Apply to review and confirm.";Status.Text="Script saved. It shows a preview first.";ScriptSaved(picker.FileName);return;}
            var directory=graph;
            var over=await RunSaved(picker.FileName,"Test user sign-in · preview app");
            previewStarted|=over!=null;
            testSteps.Draw();
            DesignMessage.Text=over!=null?"Review and confirm in PowerShell below. This page goes on when it’s done.":Status.Text;
            if(over==null)return;
            await over;
            // By now, the pop-up can be closed or show something else.
            if(graph==directory && running==null && ReadyPages==null && DesignPanel.Visibility==Visibility.Visible && TestOptions.Visibility==Visibility.Visible && testSteps.Current.Page==TestPreviewPage)await LookForPages();
        }
        catch(Exception ex){DesignMessage.Text=ScriptIssue(ex);}
    }

    void OpenPagesHere(object sender,RoutedEventArgs e)
    {
        if(ReadyPages is {} ready)OpenPages(ready.Route,sender);
    }

    void OpenPages(SignInRoute route,object sender)
    {
        if(graph==null || route.TenantId!=graph.Tenant.Id)return;
        try
        {
            string url=route.CreateUrl();
            if(sender==DesignSave){Clipboard.SetText(url);DesignMessage.Text="Link copied. It works for this tenant and flow until you delete the preview app.";return;}
            if(sender==DesignGo && privateBrowser==null)return;
            using var process=System.Diagnostics.Process.Start(sender==DesignGo?privateBrowser!.Open(url):new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true});
            DesignMessage.Text="Continue in your browser. "+SignInRoute.PagesNote;
        }
        catch(Exception){DesignMessage.Text=sender==DesignSave?"The clipboard is in use. Try again.":"The browser didn’t open. Copy the link instead.";}
    }

    // ---- Every claim, with SSO Test App ----

    bool OnTheWeb=>TestPlace.SelectedIndex==1;
    InventoryItem[] TesterApps=>inventory?.In(Graph.Apps).Where(a=>Companion.IsOwn(a.Fields.GetValueOrDefault("Registration name")??a.Name)).OrderBy(a=>a.Name).ToArray()??[];
    // It has one OIDC and one SAML app per tenant, and an app can have only one user flow.
    InventoryItem? OtherTesterFlow=>TestFlow.SelectedItem is InventoryItem flow?TesterApps.Select(LinkedFlow).FirstOrDefault(f=>f!=null && f.Id!=flow.Id):null;

    // SSO Test App has its own setup. It makes the certificate, registers both apps, links the user flow and lets the testers in.
    internal static string[] TesterCommands(Guid tenant,string flow,bool web)
    {
        return [$"git clone {Companion.Tester.Url}.git\ncd {Companion.Tester.Repository}",
            $@"{TesterScript(web)} -TenantId {tenant} -UserFlowName {PowerShellHost.Quote(flow)} -Apply"];
    }
    static string TesterScript(bool web)=>web?@".\scripts\Deploy-TestAppToAzure.ps1":@".\scripts\Start-TestAppLocally.ps1";

    void DrawTesterSetup(InventoryItem flow)
    {
        var body=TestSetupPage;
        body.Children.Clear();
        if(OtherTesterFlow is {} other)
        {
            Tip(body,$"SSO Test App is set up in this tenant, but uses the user flow {other.Name}. An app can have only one.",true);
            var moved=TesterApps.Where(a=>LinkedFlow(a)?.Id!=flow.Id).Select(a=>a.Name).ToArray();
            Rich(body,"You don’t have to set it up again. Go to **Apps** and open "+(moved.Length==1?"this app":"each of these apps")+$". Choose **Change flow**, or **Assign flow**, and pick **{flow.Name}**.",top:14);
            foreach(var name in moved)Rich(body,"**"+name+"**").Margin=new Thickness(14,0,0,4);
            return;
        }
        var commands=TesterCommands(graph!.Tenant.Id,flow.Name,OnTheWeb);
        var step=NumberedStep(body,1,"**Install** the LTS version of [Node.js](https://nodejs.org)"+(OnTheWeb?", [Git for Windows](https://git-scm.com/downloads/win) and the [Azure CLI](https://learn.microsoft.com/cli/azure/install-azure-cli-windows).":" and [Git for Windows](https://git-scm.com/downloads/win)."));
        if(TesterFolder is {} folder)
        {
            step=NumberedStep(body,2,$"**Downloaded** to {folder}.");
            var row=Actions(step,6);
            Action(row,"Get the latest version",()=>_=RunTester("git pull"));
            Action(row,"Use another folder…",()=>_=DownloadTester());
        }
        else
        {
            step=NumberedStep(body,2,"**Download it.** Choose a folder, and it runs in PowerShell below. Already have it? Choose that folder.");
            Command(step,"Download",commands[0],DownloadTester,"Choose folder…");
        }
        step=NumberedStep(body,3,(OnTheWeb?"**Put it on the web.**":"**Set it up and start it.**")+" It asks who may sign in, so have a test customer’s address ready.");
        Command(step,"Setup",commands[1],()=>RunTester(commands[1]));
        Rich(step,OnTheWeb?"You sign in to Azure first. Then you sign in to Entra twice as a **Global Administrator**, once for each of its two apps.":
            "Windows asks about a certificate for localhost: choose **Yes**. Then you sign in to Entra twice as a **Global Administrator**, once for each of its two apps.",true).Margin=new Thickness(0,8,0,0);
        Rich(step,"Are scripts disabled? Run **Set-ExecutionPolicy -Scope Process RemoteSigned** first.",true).Margin=new Thickness(0,4,0,0);
    }

    void DrawTesterUse()
    {
        var body=TestUsePage;
        body.Children.Clear();
        string script=TesterScript(OnTheWeb);
        int number=1;
        NumberedStep(body,number++,(OnTheWeb?"Open the address that the setup printed.":$"The setup opens **{Companion.LocalAddress}**. Keep its PowerShell tab open.")+" Choose **Sign in with OIDC** or **Sign in with SAML 2.0**.");
        if(!OnTheWeb)Command(NumberedStep(body,number++,"**Start it again later.** It has no more questions."),"Start again",script+" -Apply",()=>RunTester(script+" -Apply"));
        string add=script+" -TestUser \"name@example.com\" -Apply",remove=@".\scripts\Remove-TestApp.ps1"+(OnTheWeb?"":" -SkipAzure")+" -Apply";
        Command(NumberedStep(body,number++,"**Let someone else in.** Enter their sign-in address."),"Let someone in",add,()=>RunTester(add,false),"Fill in…");
        Command(NumberedStep(body,number,"**Remove it when you’re done.** It lists what it deletes, and waits until you type DELETE."),"Remove",remove,()=>RunTester(remove));
    }

    internal Func<string?>? PickFolder {get;set;}
    static bool HasTester(string folder)=>System.IO.File.Exists(System.IO.Path.Combine(folder,"scripts","Start-TestAppLocally.ps1"));
    string? TesterFolder=>display.TesterFolder is {} folder && HasTester(folder)?folder:null;

    // SSO Test App signs in by itself, and keeps running while people test. So it gets a tab of its own.
    async Task<ShellTab?> RunInTester(string command,bool enter=true)
    {
        if(graph==null)return null;
        DesignMessage.Text="";
        var tab=await OpenSetupTab(Companion.Tester.Name,graph.Tenant.Id);
        if(tab!=null && await tab.Command(command,enter))return tab;
        DesignMessage.Text=tab==null?Status.Text:"PowerShell didn’t get ready. Try again.";
        return null;
    }

    async Task RunTester(string command,bool enter=true)
    {
        if(TesterFolder is {} folder && await RunInTester($"Set-Location -LiteralPath {PowerShellHost.Quote(folder)}; {command}",enter)!=null)
            DesignMessage.Text=enter?"Go on in PowerShell below.":"Enter the address in PowerShell below, then press Enter.";
    }

    // Uses the copy that is in this folder already, or puts one there.
    async Task DownloadTester()
    {
        string? chosen;
        if(PickFolder!=null)chosen=PickFolder();
        else
        {
            var dialog=new Microsoft.Win32.OpenFolderDialog{Title="Choose where to keep SSO Test App"};
            chosen=dialog.ShowDialog(this)==true?dialog.FolderName:null;
        }
        if(chosen==null)return;
        string inside=System.IO.Path.Combine(chosen,Companion.Tester.Repository),folder=HasTester(chosen)?chosen:inside;
        if(!HasTester(folder))
        {
            if(await RunInTester($"git clone {Companion.Tester.Url}.git {PowerShellHost.Quote(inside)}") is not {} tab)return;
            DesignMessage.Text="Downloading in PowerShell below…";
            await tab.Settled();
        }
        bool there=HasTester(folder);
        if(there)
        {
            display.TesterFolder=folder;
            display.Save();
        }
        // By now, the pop-up can be closed or show something else.
        if(DesignPanel.Visibility!=Visibility.Visible || testSteps.Current.Page!=TestSetupPage || TestFlow.SelectedItem is not InventoryItem flow)return;
        DrawTesterSetup(flow);
        if(there && TestSetupPage.Children.Count>0)((FrameworkElement)TestSetupPage.Children[^1]).BringIntoView();
        DesignMessage.Text=there?"":"The download didn’t finish. PowerShell below says why.";
    }

    void Command(Panel body,string name,string text,Func<Task> run,string action="Run")
    {
        var row=new DockPanel{Margin=new Thickness(0,8,0,0)};
        var go=new Button{Content=action,Padding=new Thickness(12,6,12,6),Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Top};
        System.Windows.Automation.AutomationProperties.SetName(go,$"{action.TrimEnd('…')}: {name}");
        go.Click+=async(_,_)=>await run();
        if(name!="Download" && TesterFolder==null)
        {
            go.IsEnabled=false;
            go.ToolTip="Download it first, or choose its folder in the step before.";
            ToolTipService.SetShowOnDisabled(go,true);
        }
        DockPanel.SetDock(go,Dock.Right);
        row.Children.Add(go);
        var copy=new Button{Content="Copy",Style=(Style)FindResource("Quiet"),Padding=new Thickness(12,6,12,6),Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Top};
        System.Windows.Automation.AutomationProperties.SetName(copy,"Copy command: "+name);
        copy.Click+=(_,_)=>{CopyText(text,"Copied. Paste it into PowerShell.");DesignMessage.Text=Status.Text;};
        DockPanel.SetDock(copy,Dock.Right);
        row.Children.Add(copy);
        var box=new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,FontFamily=new("Cascadia Mono, Consolas"),FontSize=12.5,Padding=new Thickness(12,8,12,8)};
        System.Windows.Automation.AutomationProperties.SetName(box,"Command: "+name);
        row.Children.Add(box);
        body.Children.Add(row);
    }
}
