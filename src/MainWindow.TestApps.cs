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
            new("Address",()=>"Where does SSO Test App run?",()=>"It is a small app that signs in through your user flow and shows every claim.",TestAddressPage)
                {Included=()=>TestFull.IsChecked==true,Needs=()=>Companion.TestAddress(TestAddress.Text)==null?"Check the address first.":null},
            new("Testers",()=>"Who can sign in to the test app?",()=>"Nobody else can finish the sign-in.",TestPeoplePage)
                {Included=()=>TestFull.IsChecked==true,Needs=()=>TestAccess.SelectedIndex<0?"Choose who can sign in.":null},
            new("Create",()=>"Create the test app",()=>"Your own apps don’t change.",TestCreatePage){Included=()=>TestFull.IsChecked==true},
            new("Sign in",()=>"Finish it and sign in",()=>"Do these once the setup in PowerShell is done.",TestAfterPage){Included=()=>TestFull.IsChecked==true},
            new("SAML app",()=>"Test a SAML app",()=>"SAML needs HTTPS, also on your own computer, so this takes a few more steps than OIDC.",TestSamlPage){Included=()=>TestSaml.IsChecked==true}],DrawTest);
        TestAccess.SelectionChanged+=(_,_)=>TestRoute();
        TestFlow.SelectionChanged+=(_,_)=>{previewStarted=false;FillPagesThemes();TestRoute();};
        foreach(var kind in new[]{TestPages,TestFull,TestSaml})kind.Checked+=(_,_)=>TestRoute();
        PagesTheme.SelectionChanged+=(_,_)=>TestRoute();
    }

    internal PopupSteps testSteps=null!;
    string? givenFlow;
    // The preview app's setup runs in PowerShell. Until it's found, the main button looks for it.
    bool previewStarted,fillingTest;

    void ShowPortal(object sender,RoutedEventArgs e)=>new RequirementsGuide(this,Companion.Portal).ShowGuide(this);
    void ShowTester(object sender,RoutedEventArgs e)=>new RequirementsGuide(this,Companion.Tester).ShowGuide(this);

    void OpenValidation(object sender,RoutedEventArgs e)=>
        OpenTest((Button)sender,sender==ValidateFlow?(InventoryList.SelectedItem as InventoryItem)?.Id:null,saml:null,full:false);

    // With a kind and a flow already chosen, it opens at the first page that still needs an answer.
    void OpenTest(Button from,string? flow,bool? saml,bool full)
    {
        if(graph==null)return;
        ShowDesigner(false);
        DesignReturn=from;
        fillingTest=true;
        previewStarted=false;
        givenFlow=flow;
        FillTestFlows(flow);
        FillPagesThemes();
        (saml==true?TestSaml:full?TestFull:TestPages).IsChecked=true;
        TestAddress.Text=Companion.LocalAddress;
        TestAccess.SelectedIndex=0;
        fillingTest=false;
        testSteps.Start(TestKindPage);
        if(saml!=null)testSteps.Next();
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
        TestContext.Visibility=flow==null || page==TestFlowPage || page==TestKindPage && givenFlow==null?Visibility.Collapsed:Visibility.Visible;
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
        else if(page==TestAddressPage)
        {
            var address=Companion.TestAddress(TestAddress.Text);
            AddressNote.Text=address==null?"Use https, or http for localhost, without a path. For example https://test.contoso.com":
                address==Companion.LocalAddress?"Keep this to run it on your computer. Sign-in results stay in your browser.":"The app will be registered with "+address;
        }
        else if(page==TestPeoplePage)
        {
            TesterGroup.Text=NewTesterGroup;
            TesterBox.Visibility=NewTesterGroup==""?Visibility.Collapsed:Visibility.Visible;
        }
        else if(page==TestCreatePage)
        {
            CreateFacts.Children.Clear();
            Fact(CreateFacts,"Test app",Companion.Validation+flow?.Name);
            Fact(CreateFacts,"Runs at",Companion.TestAddress(TestAddress.Text)??"");
            Fact(CreateFacts,"Who can sign in",NewTesterGroup==""?"Only the person who runs the setup":"New group: "+NewTesterGroup);
            DesignGo.Content="Save & run setup…";
            Second("Save PowerShell…");
        }
        else if(page==TestAfterPage)
        {
            DesignGo.Content="Done";
            AfterSteps.Children.Clear();
            string[] steps=[..NewTesterGroup==""?Array.Empty<string>():["Refresh the inventory. Then open the test app under Apps, choose Manage access and add a made-up customer to the new group."],
                "In Entra, open App registrations, the new app, then API permissions. Grant admin consent.",
                "Start SSO Test App. Open Tools, then Custom Sign-in Builder, and choose Import JSON. Pick the profile that the setup saved beside the script, and sign in.",
                "When you’re done testing, delete the test app"+(NewTesterGroup==""?".":" and its group.")];
            for(int i=0;i<steps.Length;i++)
            {
                var row=new DockPanel{Margin=new Thickness(0,0,0,12)};
                row.Children.Add(new TextBlock{Text=(i+1).ToString(),Width=28,FontSize=16,FontWeight=FontWeights.SemiBold,Foreground=Teal});
                row.Children.Add(new TextBlock{Text=steps[i],LineHeight=21});
                AfterSteps.Children.Add(row);
            }
        }
        else if(page==TestSamlPage)DrawSaml(flow);
    }

    internal string NewTesterGroup=>TestAccess.SelectedIndex==0 && TestFlow.SelectedItem is InventoryItem flow?TestTeams.Name(flow.Name):"";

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
        else if(page==TestCreatePage)await CreateTestApp(main);
        else if(page==TestAfterPage)CloseDesigner(sender,new());
        else if(page==TestSamlPage){CopyText(SamlCode.Text,"");DesignMessage.Text="Copied. Run them one at a time in the folder of SSO Test App.";}
        else if(testSteps.Current.Needs()==null)NextTestPage();
    }

    async Task CreateTestApp(bool run)
    {
        try
        {
            var picker=ScriptDialog("EEID-UserSignIn.ps1");
            if(picker.ShowDialog(this)!=true)return;
            System.IO.File.WriteAllText(picker.FileName,ValidationScript());
            if(!run){NextTestPage("Script saved. Run it in PowerShell 7.4+ for a preview. Add -Apply to review and confirm.");return;}
            if(await RunSaved(picker.FileName,"Test user sign-in · SSO Test App","Organization.Read.All","User.Read","Application.ReadWrite.All","AppRoleAssignment.ReadWrite.All","Group.ReadWrite.All","EventListener.ReadWrite.All"))
                NextTestPage("Review and confirm in PowerShell first.");
            else DesignMessage.Text=Status.Text;
        }
        catch(Exception ex){DesignMessage.Text=ScriptIssue(ex);}
    }

    static string ScriptIssue(Exception ex)=>ex switch{
        System.IO.InvalidDataException=>ex.Message,
        System.ComponentModel.Win32Exception=>PowerShellHost.Help+" The script was saved.",
        _=>"Check the output path, file permissions and PowerShell installation."};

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
            if(!run){DesignMessage.Text="Script saved. Run it in PowerShell 7.4+ for a preview. Add -Apply to review and confirm.";return;}
            bool started=await RunSaved(picker.FileName,"Test user sign-in · preview app","Organization.Read.All","Application.ReadWrite.All","EventListener.ReadWrite.All","Directory.Read.All");
            previewStarted|=started;
            testSteps.Draw();
            DesignMessage.Text=started?"Review and confirm in PowerShell. When it’s done, choose Check again.":Status.Text;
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

    // ---- SAML ----

    // SSO Test App has its own script for this, because SAML needs HTTPS and a certificate on this computer.
    internal static string[] SamlCommands(Guid tenant,string flow)
    {
        // PowerShell treats typographic single quotes as delimiters too.
        static string Quote(string text)=>"'"+Regex.Replace(text,"['\u2018-\u201B]","$0$0")+"'";
        string register=$@".\scripts\Register-TestAppSaml.ps1 -TenantId {tenant} -UserFlowName {Quote(flow)} -DisplayName {Quote(Companion.Saml+flow)} -GrantConsent";
        return [@".\scripts\New-LocalTestAppCert.ps1 -TrustCertificate",register,register+" -Apply"];
    }

    void DrawSaml(InventoryItem? flow)
    {
        var own=inventory?.In(Graph.Apps).Where(a=>IsSaml(a) && !a.SystemApp && a.SignIns.Length>0).OrderBy(a=>a.Name).ToArray()??[];
        string? chosen=(SamlApps.SelectedItem as InventoryItem)?.Id;
        SamlApps.ItemsSource=own;
        SamlApps.SelectedItem=own.FirstOrDefault(a=>a.Id==chosen)??own.FirstOrDefault();
        SamlOwn.Visibility=own.Length>0?Visibility.Visible:Visibility.Collapsed;
        SamlCode.Text=flow==null?"":string.Join("\n\n",SamlCommands(graph!.Tenant.Id,flow.Name));
        DesignGo.Content="Copy commands";
        DesignGo.IsEnabled=flow!=null;
    }

    void TestSamlApp(object sender,RoutedEventArgs e)
    {
        if(SamlApps.SelectedItem is not InventoryItem app)return;
        CloseDesigner(sender,e);
        OpenRecord(app);
        ShowSignIn(sender,e);
    }
}
