using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Eeid;

static class Checks
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine("PASS  " + message);
    }

    [STAThread]
    static void Main(string[] args)
    {
        if(args.Contains("--check-pwsh"))
        {
            ShellChecks.Handoff(Check);
            Task.Run(CheckConsentRedirect).GetAwaiter().GetResult();
            return;
        }
        // Needs a process of its own, because it runs and closes a whole app.
        if(args.Contains("--problem")){ProblemChecks.Run(Check);return;}
        // Starts real PowerShell tabs, so it also runs on its own.
        if(args.Contains("--tabs")){ShellChecks.Run(Check);Task.Run(()=>AzureChecks.Session(Check)).GetAwaiter().GetResult();return;}
        if(args.Contains("--proof")){Task.Run(()=>BulkChecks.Proof(Check)).GetAwaiter().GetResult();return;}
        if(args.Contains("--bulk")){Task.Run(()=>BulkChecks.Run(Check)).GetAwaiter().GetResult();return;}
        if(args.Contains("--reset")){Task.Run(()=>ResetChecks.Run(Check)).GetAwaiter().GetResult();if(args.Length==1)return;}
        if(args.Contains("--setup")){Task.Run(async()=>{await SetupChecks.Run(Check);await BackupChecks.Run(Check);await ResetChecks.Run(Check);}).GetAwaiter().GetResult();return;}
        if(args.Contains("--reopen")){ShellChecks.Reopen(Check);return;}
        // --fits visits the same screens as --render and checks that nothing is cut off.
        bool drawing=args.Contains("--render") || args.Contains("--fits");
        Task.Run(()=>LogChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>VersionChecks.Run(Check)).GetAwaiter().GetResult();
        // Everything below is written into a log. At the end, nothing private may be in it.
        LogChecks.Begin();
        CheckShellDiscovery();
        ShellChecks.Screens(Check);
        ShellChecks.Keys(Check);
        foreach(bool on in new[]{true,false})
        {
            var script=SignInSwitch.Script(Guid.Parse("11111111-1111-1111-1111-111111111111"),Guid.Parse("22222222-2222-2222-2222-222222222222"),on,[Guid.Parse("77777777-7777-7777-7777-777777777777")]);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,$"Switch{(on?"On":"Off")}.ps1"),script);
            Check(!script.Contains("__ON__") && !script.Contains("__IDS__") && !script.Contains("@SCOPES@") && script.Contains("$scopes+='User.EnableDisableAccount.All'") && !script.Contains("DELETE"),"The sign-in script asks for one write permission");
        }
        SwitchChecks.CheckFiles(Check);
        var resource=Guid.NewGuid();
        var grantPolicy=JsonSerializer.SerializeToElement(new{displayName="Pilot",state="enabledForReportingButNotEnforced",
            grantControls=new{builtInControls=new[]{"mfa","compliantDevice"},@operator="OR"},
            conditions=new{applications=new{includeApplications=new[]{"All"},excludeApplications=new[]{resource}},users=new{excludeGroups=new[]{"g"}}}});
        Check(Graph.DescribePolicy(grantPolicy,resource) is {} note && note.Header.Contains("Report only") && note.Header.Contains("App excluded") &&
            note.Details.Contains("mfa OR") && note.Details.Contains("Groups 1"),"Conditional Access evidence preserves exclusions and alternate grants");
        var aliases=new Import(["Email","DisplayName","Username"],[["alex@example.org","Alex","alex_1"],["m@example.org","M","bad.alias"]],"");
        Check(aliases.Map(0,1)[0].Person.Username=="alex_1" && aliases.Map(0,1)[1].Status=="Invalid","Username mapping and validation");
        var identity=JsonSerializer.SerializeToElement(new{identities=new[]{new{signInType="emailAddress",issuer="demo",issuerAssignedId="alex@example.org"},new{signInType="userPrincipalName",issuer="demo",issuerAssignedId="alex@demo"}}});
        Check(Username.Prepare(identity,"demo","alex_1").Identities.Length==3,"Username preserves UPN and email");
        Task.Run(()=>LearningChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>AppIdentityChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>EmailChecks.Run(Check)).GetAwaiter().GetResult();
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"MailApp.ps1"),MainWindow.MailAppScript());
        CheckDisplay();
        var session=new LearningStore();
        HashSet<string> fitted=[];
        int cutPages=0,most=0;
        SortedSet<string> unnamed=[],faint=[];
        int texts=0,controls=0;
        var window = new MainWindow(session);
        window.Scripts=new ScriptStore(Path.Combine(AppContext.BaseDirectory,"StoreFixture"));
        string emailFile=Path.Combine(AppContext.BaseDirectory,"emails-fixture.json");
        File.Delete(emailFile);
        window.Emails=new(emailFile);
        var profileDirectory = Directory.CreateTempSubdirectory("eeid-profiles-");
        var profilePath = Path.Combine(profileDirectory.FullName,"connections.json");
        window.ProfileStorage = new ProfileStore(profilePath);
        window.Measure(new Size(1100, 800));
        window.Arrange(new Rect(0, 0, 1100, 800));
        window.UpdateLayout();
        // --panel checks or draws only the PowerShell panel.
        if(args.Contains("--panel")){OnWindow(CheckShells);OnWindow(CheckWaiting);window.Close();return;}
        if(args.Contains("--identity")){OnWindow(CheckIdentity);window.Close();return;}
        if(args.Contains("--large")){OnWindow(CheckLargeFiles);window.Close();return;}
        if(args.Contains("--backup")){OnWindow(CheckBackup);window.Close();return;}
        if(args.Contains("--helpdesk")){OnWindow(CheckHelpDesk);window.Close();return;}
        Check(!((Button)window.FindName("Apply")).IsEnabled, "Offline writes disabled");
        window.PageSize.SelectedIndex=0;
        Check(((FrameworkElement)window.Content).LayoutTransform is ScaleTransform {ScaleX:.8},"Choosing a page size draws the whole page smaller");
        var popup=new Window{Width=600,Height=400,Content=new Border()};
        window.FitDialog(popup);
        Check(popup.Width==480 && popup.Height==320 && ((Border)popup.Content).LayoutTransform is ScaleTransform {ScaleX:.8},"Pop-ups use the same page size");
        window.PageSize.SelectedIndex=2;
        if(args.Contains("--render"))
        {
            Render("home-full.png",width:1920,height:1020);
            window.SetScale(1.25);
            Render("home-125.png",width:1366,height:728);
            window.SetScale(1);
        }
        void Click(string name)
        {
            var item=(FrameworkElement)window.FindName(name);
            item.RaiseEvent(new RoutedEventArgs(item is MenuItem?MenuItem.ClickEvent:Button.ClickEvent));
        }
        static string Chip(ContentControl holder)=>((TextBlock)((Border)holder.Content).Child).Text;
        string[] AppChips()=>window.AppChips.Children.OfType<Border>().Select(b=>((TextBlock)b.Child).Text).ToArray();
        bool Shown(string name) => ((FrameworkElement)window.FindName(name)).Visibility == Visibility.Visible;
        static IEnumerable<T> Inside<T>(DependencyObject parent) where T:DependencyObject
        {
            foreach(var child in LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>())
            {
                if(child is T match)yield return match;
                foreach(var nested in Inside<T>(child))yield return nested;
            }
        }
        string Named(DependencyObject item)=>System.Windows.Automation.AutomationProperties.GetName(item);
        string Help(DependencyObject item)=>System.Windows.Automation.AutomationProperties.GetHelpText(item);
        void Pick(string title)
        {
            var card=Inside<System.Windows.Controls.Primitives.ToggleButton>(window.GuideBody).Single(b=>Named(b)==title);
            card.IsChecked=card is RadioButton || card.IsChecked!=true;
            card.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        bool Offered(string title)=>Inside<Control>(window.GuideBody).Any(b=>Named(b)==title || b is Button {Content:string text} && text==title);
        string Steps()=>string.Join(" > ",window.GuideSteps.Children.Cast<Button>().Select(b=>((GuideScreen)b.Tag).Name));
        // Runs window events the way the real app does, with replies back on the window's thread.
        void OnWindow(Action work)
        {
            var before=SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext(window.Dispatcher));
            try{work();}finally{SynchronizationContext.SetSynchronizationContext(before);}
        }
        // Background file reads finish on the window's own queue.
        void Settle(Func<bool> done)
        {
            var until=DateTime.UtcNow.AddSeconds(10);
            while(!done())
            {
                if(DateTime.UtcNow>until)throw new Exception("Timed out waiting for the window");
                var frame=new System.Windows.Threading.DispatcherFrame();
                window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,()=>frame.Continue=false);
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                Thread.Sleep(5);
            }
        }
        string Csv(string name,params string[] lines)
        {
            var path=Path.Combine(AppContext.BaseDirectory,name);
            File.WriteAllLines(path,lines);
            return path;
        }
        if (drawing) Render("home.png");
        Check(Shown("StartConnect") && Shown("StartFresh") && !Shown("GuideShelf") && window.ExistingRoles.Children.Cast<Panel>().Single().Children.Cast<Button>().Count(b=>b.Visibility==Visibility.Visible)==2,"Before connecting there are only two choices");
        Check(Shown("ExistingRoles") && Path.GetFileName(ScriptStore.LocalRoot)=="eeid-tools","Start page offers a connection first and store uses repository name");
        Click("NavGuides");
        Check(Shown("GuideShelf") && !Shown("ExistingRoles") && window.NavGuides.Foreground==Brushes.White,"Guides have their own page");
        Check(window.GuideShelf.Children.Cast<Button>().Select(b=>b.Content).SequenceEqual(["New tenant wizard","Sign in on your own domain"]),"Guides are the wizard and the custom domain guide");
        Check(Shown("AccountPortal") && Shown("SsoTester"),"The two companion apps are offered with the guides");
        Check(!Shown("StartOver"),"Start over is hidden until the wizard has progress");
        if(drawing)Render("guides.png");
        Click("NavOverview");
        Click("StartFresh");
        // D done, O open, L locked. Brackets mark the current step.
        string Rail()=>string.Concat(window.RailSteps.Children.OfType<Button>().Select(b=>{
            string mark=Named(b).Contains(", locked")?"L":Named(b).Contains(", complete")?"D":"O";
            return Named(b).EndsWith(", current")?"["+mark+"]":mark;}));
        void Go(int step)=>window.RailSteps.Children.OfType<Button>().ElementAt(step-1).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Follow(string target)=>Inside<System.Windows.Documents.Hyperlink>(window.GuideBody).First(l=>Equals(l.Tag,target)).RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
        string Words()=>string.Join("\n",Inside<TextBlock>(window.GuideBody).Select(t=>t.Inlines.Count>1 || t.Text==""?new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text:t.Text));
        string Main()=>((string)window.GuideNext.Content).TrimEnd('→','↗','…',' ');
        string Other()=>Shown("GuideOther")?((string)window.GuideOther.Content).TrimEnd('→','↗','…',' '):"";
        Check(Shown("GuidePage") && Shown("GuideRail") && !Shown("GuideSteps") && !Shown("Home") && Equals(window.GuideExit.Content,"Save and exit") && window.SetupTitle.Text=="New tenant wizard",
            "Set up a new one opens the wizard");
        Check(string.Join("|",window.RailSteps.Children.OfType<Button>().Select(b=>((GuideScreen)b.Tag).Name))==
            "User experience|Customer ID|Secure access|Create the tenant|Protect admin access|Connect this app|Sign-in flow|Test app|Try it|Results" &&
            window.RailSteps.Children.OfType<TextBlock>().Select(t=>t.Text).SequenceEqual(["Decide","Prepare the tenant","Build and test"]),"Ten steps in three groups");
        Check(Rail()=="[O]LLLLLLLLL" && !Shown("GuideBack") && !Shown("GuideRestart") && !window.GuideNext.IsEnabled,"Only the first step is open");
        if(drawing)Render("wizard-1.png");
        for(int step=2;step<=10;step++)
        {
            Go(step);
            Check(Words().Contains("Locked") && Words().Contains("Finish step 1, User experience") && Main()=="Go to User experience" && window.GuideNext.IsEnabled && Other()=="" &&
                !Inside<Control>(window.GuideBody).Any() && session.For(Guid.Empty).Step==0,"A locked step is read-only and says what it waits for "+step);
        }
        if(drawing)Render("wizard-locked.png");
        Click("GuideNext");
        Check(Rail()=="[O]LLLLLLLLL","The button on a locked step goes to the step it waits for");
        Pick("Customers themselves");Pick("Email and password");
        Check(!Says(FlowTemplate.CodeRisk),"A password comes without the email code warning");
        Pick("Email code");
        Check(Says(FlowTemplate.CodeRisk) && FlowTemplate.CodeRisk.Contains("passkeys") && FlowTemplate.CodeRisk.Contains("new account"),"Choosing email codes says what that rules out");
        Check(!window.GuideNext.IsEnabled && Rail()[1]=='O' && Shown("GuideRestart"),"Every question needs an answer");
        Pick("An administrator");
        Check(window.GuideNext.IsEnabled && !Offered("Email only") && Rail()=="[D]OLLLLLLLL","No sign-up form when administrators create the accounts");
        Pick("Customers themselves");
        Check(!window.GuideNext.IsEnabled && Rail()=="[O]LLLLLLLLL","Going back to sign-up asks about the form");
        Pick("Email only");
        if(drawing)Render("wizard-1-done.png");
        Click("GuideNext");
        // What apps recognize a customer by.
        Check(Rail()=="D[O]LLLLLLLL" && window.GuideQuestion.Text=="How will your apps know who someone is?" && Words().Contains("New profile") && window.GuideNext.IsEnabled &&
            Inside<RadioButton>(window.GuideBody).Single(b=>b.IsChecked==true) is {} start && Named(start)=="Email address" && Help(start).Contains("Default") && session.For(Guid.Empty).Key==null,"Customer ID compares the choices and starts with the email address");
        if(drawing)Render("wizard-2.png");
        Click("GuideNext");
        Check(Rail()=="DD[O]LLLLLLL" && session.For(Guid.Empty).Key==PersonKey.Email,"Continue accepts the default");
        Go(2);
        Pick("Object ID from Entra");
        Check(Rail()=="D[D]OLLLLLLL" && Words().Contains("switch to a password later") && Words().Contains("Use oid, not sub"),"The object ID comes with what to avoid, also for email codes");
        if(drawing)Render("wizard-2-object.png",null,1100,1500);
        Pick("Email address");
        Check(Rail()=="D[D]OLLLLLLL" && Words().Contains("Think about old addresses"),"An email address comes with its own risks");
        if(drawing)Render("wizard-2-email.png",null,1100,1240);
        Pick("Not decided yet");
        Check(Rail()=="D[D]OLLLLLLL" && !Words().Contains("Before you rely on it"),"The decision can wait");
        Pick("An ID of your own");
        var idName=Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Name of the custom attribute");
        Check(idName.Text=="PersonId" && Rail()=="D[D]OLLLLLLL" && Words().Contains("Fill it in before the first sign-in") && Words().Contains("Don’t let customers type it"),"An ID of your own starts with a name and says what it takes");
        idName.Text="Person ID";
        Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text.Contains("letters and numbers"),"The name of the attribute is checked");
        idName.Text="PersonId";
        Check(window.GuideNext.IsEnabled && session.For(Guid.Empty) is {Key:PersonKey.OwnId,KeyName:"PersonId"} && !Inside<Button>(window.GuideBody).Any(),"The decision is kept, and nothing can be created without a tenant");
        if(drawing)Render("wizard-2-own.png",null,1100,1700);
        Click("GuideNext");
        CheckBox Factor(string title)=>Inside<CheckBox>(window.GuideBody).Single(b=>Named(b)==title);
        const string Texts="Text message (SMS)",Codes="Authenticator app";
        Check(Rail()=="DD[O]LLLLLLL" && Main()=="Start checklist" && !window.GuideNext.IsEnabled && Factor(Texts).IsEnabled && Factor(Codes).IsEnabled &&
            !Factor("Email code").IsEnabled && !Factor("Passkey").IsEnabled && Help(Factor("Passkey")).Contains("sign in with a code"),
            "An email code can’t be both factors, and passkeys stay visible but greyed out");
        var whyNot=Inside<HelpTip>(window.GuideBody).Single();
        window.UpdateLayout();
        whyNot.ApplyTemplate();
        whyNot.UpdateLayout();
        Check(((TextBlock)whyNot.Template.FindName("Symbol",whyNot)).Text=="!" && whyNot.IsEnabled && Help(whyNot).Contains("both factors") && Inside<System.Windows.Documents.Hyperlink>(window.GuideBody).Any(l=>Equals(l.Tag,"passkeys") && l.IsEnabled),
            "Greyed out methods still explain themselves");
        Check(Inside<CheckBox>(window.GuideBody).Select(Named).SequenceEqual(["No second factor yet","Email code",Texts,Codes,"Passkey"]) &&
            Help(Factor("No second factor yet")).Contains("High risk") && Help(Factor(Texts)).Contains("Medium risk. Paid per text") && Help(Factor("Passkey")).Contains("Low risk. No extra charge"),
            "Second factors run from weakest to strongest with their risk and cost");
        Pick(Texts);Pick(Codes);
        Check(session.For(Guid.Empty).Factor==(SecondFactor.Sms|SecondFactor.Authenticator) && Words().Contains("only as protected as the weakest"),"Several second factors can be chosen");
        Pick("No second factor yet");
        Check(session.For(Guid.Empty).Factor==SecondFactor.None && Factor(Texts).IsChecked==false && Factor(Codes).IsChecked==false,"No second factor clears the others");
        Pick(Codes);
        Check(session.For(Guid.Empty).Factor==SecondFactor.Authenticator && Factor("No second factor yet").IsChecked==false,"Choosing a method replaces no second factor");
        Pick(Codes);
        Check(session.For(Guid.Empty).Factor==null,"Clearing the last method leaves the question open");
        if(drawing)Render("wizard-3-code.png");
        Go(1);
        Pick("Email and password");
        Go(3);
        Check(Factor("Email code").IsEnabled && !Factor("Passkey").IsEnabled && !Inside<HelpTip>(window.GuideBody).Any() && Help(Factor("Passkey")).Contains("need a page to add one"),
            "A password allows an email code as second factor");
        Pick("Real customers");Pick("No second factor yet");
        Check(Words().Contains("For real customers, Results keeps this open."),"No second factor is flagged for real customers");
        Pick("Email code");Pick("Not decided yet");
        Check(Rail()=="DD[D]OLLLLLL" && window.GuideNext.IsEnabled,"Secure access is done when its questions are answered");
        if(drawing)Render("wizard-3.png");
        Go(1);
        Check(Words().Contains("Changing this reopens Secure access."),"The page says what an answer reopens before it changes");
        Pick("Email code");
        Check(Rail()=="[D]DOLLLLLLL" && session.For(Guid.Empty) is {Factor:null,Real:true,TwoHolders:false},"Changing to email codes clears only the second factor");
        Pick("Email and password");
        Go(3);Pick("Email code");Pick(Codes);
        if(drawing)Render("wizard-3-many.png");
        Go(1);
        Check(Words().Contains("It removes the email code as a second factor."),"The page says when a changed answer removes a second factor");
        Pick("Email code");
        Check(Rail()=="[D]DDOLLLLLL" && session.For(Guid.Empty).Factor==SecondFactor.Authenticator,"The other second factors stay");
        Pick("Email and password");
        Go(3);Pick(Texts);
        Click("GuideNext");
        Check(Rail()=="DDD[O]LLLLLL" && Main()=="I’ve created it" && Other()=="" && Words().Contains("Azure subscription, a resource group"),"Creating the tenant comes next, with advice for real customers");
        if(drawing)Render("wizard-4.png");
        Follow("next");
        Check(Rail()=="DDDD[O]LLLLL" && session.For(Guid.Empty).Created,"An existing tenant skips the instructions");
        Pick("Everyday administrators are set up");Pick("Two emergency accounts exist");
        Check(!window.GuideNext.IsEnabled && !Offered("Test recovery later") && Words().Contains("Confirmed by you") && Words().Contains("You haven’t decided who holds"),
            "Real customers need a recovery test");
        Follow("security");
        Pick("A lab");Pick("Two different people");
        Go(5);
        Pick("Test recovery later");
        Check(Rail()=="DDDD[D]OLLLL" && !Words().Contains("You haven’t decided"),"A lab can put the recovery test off");
        if(drawing)Render("wizard-5.png");
        Go(3);
        Check(Words().Contains("Choosing real customers reopens Protect admin access."),"The purpose of the tenant says what it reopens");
        Pick("Real customers");
        Check(Rail()=="DD[D]DOLLLLL","Real customers reopen the recovery test");
        Pick("A lab");
        Go(6);
        Check(Main()=="Register and connect" && Other()=="I have a client ID" && Offered("Let this app create the sign-in flow"),"Connecting offers one main and one other action");
        if(drawing)Render("wizard-6.png");
        for(int step=1;step<=6;step++)
        {
            Go(step);
            Check(!Inside<Button>(window.GuideBody).Any() && Main()!="","One main button on step "+step);
        }
        Click("GuideNext");
        Check(Shown("PermissionsStep") && window.Requested.ToHashSet().SetEquals(["Organization.Read.All","Application.Read.All","EventListener.Read.All","EventListener.ReadWrite.All","User.ReadBasic.All"]),
            "The wizard asks only for reads and the right to change flows");
        Click("CloseLogin");
        Pick("Let this app create the sign-in flow");
        Click("GuideNext");
        Check(window.Requested.ToHashSet().SetEquals(["Organization.Read.All","Application.Read.All","EventListener.Read.All","User.ReadBasic.All"]),
            "Without creating flows, setup grants no writes or audit-log access");
        Click("ClearTools");
        Click("CloseLogin");
        Check(Shown("GuidePage") && Rail()=="DDDDD[O]LLLL","Closing the connection window returns to the same step");
        Pick("Let this app create the sign-in flow");
        Click("GuideExit");
        Check(Shown("StartPage") && Shown("ExistingRoles") && Help(window.StartFresh).Contains("Continue at step 6 of 10: Connect this app"),"Leaving saves the place and returns to the start page");
        Click("NavGuides");
        Check(Shown("StartOver") && Help(window.TenantWizard).Contains("step 6 of 10") && Shown("NavGuides") && !Shown("ResumeLearning"),"The wizard can be continued or started over from Guides");
        if(drawing)Render("guides-started.png");
        var otherTenant=Guid.NewGuid();
        session.For(otherTenant).Real=true;
        var offlinePlan=session.For(Guid.Empty);
        Click("TenantWizard");
        Check(Rail()=="DDDDD[O]LLLL","Continuing opens the step that was left");
        window.RestartGuides();
        Check(Rail()=="[O]LLLLLLLLL" && !Shown("GuideRestart") && !session.For(Guid.Empty).Begun && session.For(otherTenant).Real==true,"Starting over clears this plan and leaves other tenants alone");
        Click("GuideExit");
        Check(Shown("GuideShelf") && !Shown("StartOver") && !Help(window.TenantWizard).Contains("Continue"),"Guides look new after starting over");
        // The same tenant is remembered without a connection, until its test is finished.
        session.Last=otherTenant;
        Click("TenantWizard");
        Check(Rail()=="[O]LLDLDLLLL","A known tenant keeps its finished steps while disconnected");
        Go(6);
        Check(Main()=="Reconnect" && Other()=="Set up a different tenant" && window.GuideQuestion.Text=="Reconnect to your tenant","A known tenant asks to reconnect");
        Click("GuideOther");
        Check(session.Last==Guid.Empty && Rail()=="[O]LLLLLLLLL","A different tenant starts from the first question");
        Click("GuideExit");
        session.For(otherTenant).TestedAt=DateTimeOffset.UtcNow;
        session.Last=otherTenant;
        Click("NavOverview");
        Click("NavGuides");
        Check(!Help(window.TenantWizard).Contains("Continue") && !Shown("StartOver"),"A finished tenant isn’t offered to continue without a connection");
        Click("TenantWizard");
        Check(Rail()=="[O]LLLLLLLLL" && session.For(otherTenant).TestedAt!=null,"The wizard starts a new tenant and keeps the finished one");
        Click("GuideExit");
        session.Plans[Guid.Empty]=offlinePlan;
        Click("NavOverview");
        Check(Shown("StartPage") && !Shown("TaskPages") && Shown("ExistingRoles") && !Shown("GuideShelf") && ((string)window.ProductFoot.Content).Contains(Product.Version),"Start page offers connection, setup and version footer");
        Click("ProductFoot");
        Check(Shown("AboutDialog") && !window.Shell.IsEnabled && !Shown("LeaveApp") && !Shown("AboutTerms") && window.AboutPoints.Items.Count==5,"The version opens About, without asking for anything");
        if(drawing)Render("about.png");
        Click("ShowNotices");
        Check(window.AboutText.Text.Contains("Microsoft.Identity.Client") && !Shown("AboutPoints") && Shown("AboutBack"),"Notices for other libraries come with the app");
        if(drawing)Render("about-notices.png");
        Click("AboutBack");
        Click("AboutDone");
        Check(!Shown("AboutDialog") && window.Shell.IsEnabled,"About closes and returns to the page");
        CheckVersions();
        CheckPreferences();
        Button[] menu=[window.NavOverview,window.NavUsers,window.NavGroups,window.NavApplications,window.NavAuthentication,window.NavBranding,window.NavConfig];
        Check(Shown("WorkspaceBar") && Shown("Connection") && window.WorkbenchNav.Children.Cast<Button>().SequenceEqual(menu) &&
            menu.Select(b=>(string)b.Content).SequenceEqual(["Overview","Users","Groups","Apps","Sign-in","Branding","Configuration"]) &&
            menu.All(b=>b.IsEnabled && b.Visibility==Visibility.Visible),"One task menu is available before any role or connection choice");
        foreach(var (page,panel) in new[]{("NavUsers","UserCatalog"),("NavGroups","GroupCatalog"),("NavConfig","ConfigCatalog")})
        {
            Click(page);
            Check(Shown(panel) && Shown("TaskPages") && !Shown("StartPage") && !Shown("Login") &&
                new[]{"UserCatalog","GroupCatalog","ConfigCatalog"}.Count(Shown)==1 &&
                menu.Count(b=>b.Foreground==Brushes.White)==1 && ((Button)window.FindName(page)).Foreground==Brushes.White,page+" opens its own tasks offline");
        }
        foreach(string page in new[]{"NavApplications","NavAuthentication"})
        {
            Click(page);
            Check(Shown("Login") && Shown("ConfigCatalog"),page+" asks for a connection and keeps the current page");
            Click("CloseLogin");
        }
        Click("NavOverview");
        Check(Shown("StartPage") && window.NavOverview.Foreground==Brushes.White && !Shown("Login"),"Overview shows the start page until a tenant is connected");
        Click("Connection");
        Check(Shown("Login") && !window.Shell.IsEnabled,"Modal connection");
        if (drawing) Render("connect.png");
        Click("DialogNext");
        Check(Shown("Login") && window.LoginError.Text.Length>0,"Reject invalid IDs");
        window.Target.Text="11111111-1111-1111-1111-111111111111";
        window.ClientId.Text="22222222-2222-2222-2222-222222222222";
        window.ProfileName.Text="Contoso • Test";
        Click("StoreProfile");
        var stored = new ProfileStore(profilePath);
        var first = stored.Read().Single();
        Check(first.TenantId.ToString()==window.Target.Text && first.ClientId.ToString()==window.ClientId.Text &&
            window.Profiles.SelectedIndex==1 && window.RemoveProfile.IsEnabled,"Local profile persisted and selected");
        window.ProfileName.Text="Contoso • Help desk";
        Click("StoreProfile");
        window.Profiles.SelectedIndex=0;
        Check(window.Target.Text=="" && window.ClientId.Text=="" && !window.RemoveProfile.IsEnabled,"New connection clears IDs");
        window.Target.Text=first.TenantId.ToString();
        window.ClientId.Text=first.ClientId.ToString();
        window.ProfileName.Text="Contoso • IAM";
        Click("StoreProfile");
        Check(window.LoginError.Text.Length>0 && stored.Read().Length==1,"Duplicate IDs rejected");
        window.ClientId.Text="33333333-3333-3333-3333-333333333333";
        Click("StoreProfile");
        var saved=stored.Read();
        Check(saved.Length==2 && saved[0].Name=="Contoso • Help desk","Renamed profile and second app in same tenant");
        window.Profiles.SelectedIndex=1;
        Check(window.Target.Text==first.TenantId.ToString() && window.ClientId.Text==first.ClientId.ToString(),"Profile selection fills both IDs");
        if (drawing) Render("profiles.png");
        window.Target.Text="unsaved";
        Click("CloseLogin");
        Click("Connection");
        Check(window.Target.Text==first.TenantId.ToString(),"Reopening restores saved profile IDs");
        Check(stored.Change(saved[0],null).Length==1,"Remove one profile");
        try { stored.Change(saved[0],first); throw new Exception("Stale profile accepted"); }
        catch (InvalidDataException) { Check(true,"Stale profile edit refused"); }
        Click("CloseLogin");
        var plain=new ConnectionProfile("No access type",first.TenantId,Guid.NewGuid());
        stored.Change(null,plain);
        Click("Connection");
        window.HelpDeskAccess.IsChecked=true;
        Check(window.Profiles.Items.Count==3 && window.ClientId.Text=="","Help desk access offers labelled clients without selecting one");
        window.ProfileName.Text="Account support";
        window.Target.Text=first.TenantId.ToString();
        window.ClientId.Text=Guid.NewGuid().ToString();
        Click("StoreProfile");
        Check(stored.Read().Any(p=>p.Workspace=="Help desk") && window.Profiles.Items.Count==4,"Account connection saved with its access type");
        Click("CloseLogin");
        Click("Connection");
        Check(window.HelpDeskAccess.IsChecked==true && window.Profiles.Items.Count==4,"Saved profile restores its access type");
        window.Profiles.SelectedItem=plain;
        Check(window.FullAccess.IsChecked==true && window.ClientId.Text==plain.ClientId.ToString(),"A profile without an access type opens as Full administration");
        Click("CloseLogin");
        var rememberedTenant=new Tenant(Guid.NewGuid(),"Contoso","test.onmicrosoft.com");
        var rememberedClient=Guid.NewGuid();
        window.RememberRegistration(rememberedTenant,rememberedClient);
        window.RememberRegistration(rememberedTenant,rememberedClient);
        window.RememberRegistration(rememberedTenant,Guid.NewGuid());
        window.RememberRegistration(new(first.TenantId,"Do not overwrite","test.example"),plain.ClientId);
        Check(stored.Read().Length==5 && stored.Read().Contains(plain) && stored.Read().Any(p=>p.Name=="Contoso (2)") &&
            stored.Read().Single(p=>p.ClientId==rememberedClient).Workspace=="Full administration","Setup persists both same-tenant clients once and preserves existing labels");
        File.WriteAllText(profilePath,"invalid");
        Click("Connection");
        Check(!window.Profiles.IsEnabled && window.Target.IsEnabled && window.DialogNext.IsEnabled &&
            File.ReadAllText(profilePath)=="invalid","Unreadable profile file preserved with manual entry available");
        Click("CloseLogin");
        File.Delete(profilePath);
        profileDirectory.Delete();
        Click("Connection");
        Click("OpenSetup");
        var tools=window.PermissionChoices.Children.Cast<Expander>().ToArray();
        Expander ToolGroup(string name)=>tools.Single(t=>Equals(((CheckBox)t.Header).Content,name));
        void ToggleTool(string name)
        {
            var header=(CheckBox)ToolGroup(name).Header;
            header.IsChecked=header.IsChecked!=true;
            header.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        }
        Check(tools.Length==10 && tools.All(t=>!t.IsExpanded) && window.Requested.SequenceEqual(["Organization.Read.All"]),
            "Permission groups start collapsed with tenant verification only");
        Click("SelectTools");
        string[] expectedScopes=["Organization.Read.All","User.Read.All","User.Create","User.ReadUpdate.All",
            "Application.Read.All","EventListener.Read.All","User.ManageIdentities.All","User.EnableDisableAccount.All",
            "GroupMember.Read.All","GroupMember.ReadWrite.All","Group.ReadWrite.All","User.ReadBasic.All",
            "AuditLog.Read.All","Group.ReadBasic.All","Policy.Read.AuthenticationMethod",
            "OrganizationalBranding.ReadWrite.All","EventListener.ReadWrite.All","Policy.ReadWrite.AuthenticationMethod",
            "IdentityProvider.Read.All","CustomAuthenticationExtension.Read.All","OrganizationalBranding.Read.All","Group.Read.All"];
        Check(((CheckBox)ToolGroup("App access").Header).IsChecked==null && expectedScopes.ToHashSet().SetEquals(window.Requested) &&
            window.Requested.Distinct().Count()==window.Requested.Length && Shown("AllToolsNotice"),"Select all deduplicates delegated permissions");
        Click("ClearTools");
        ToggleTool("Reports");
        Check(window.Requested.Contains("AuditLog.Read.All") && window.Requested.Contains("Application.Read.All") &&
            !window.Requested.Contains("User.Create"),"Reporting includes lookup permissions without writes");
        ToggleTool("Update users");
        ToggleTool("Reports");
        Check(window.Requested.Contains("Application.Read.All") && !window.Requested.Contains("AuditLog.Read.All"),"Shared permission retained by other tool");
        Click("ClearTools");
        var conversions=ToolGroup("Convert users");
        conversions.IsExpanded=true;
        ((CheckBox)((StackPanel)conversions.Content).Children[0]).IsChecked=true;
        Check(((CheckBox)conversions.Header).IsChecked==null && window.Requested.SequenceEqual(["Organization.Read.All","User.Read.All","EventListener.Read.All","IdentityProvider.Read.All"]),
            "Partial conversion selection allows read-only assessment");
        if (drawing) Render("permission-details.png");
        conversions.IsExpanded=false;
        Click("ClearTools");
        ToggleTool("Create users");
        if (drawing) Render("permissions.png");
        Click("DialogNext");
        void GuidePage(string title,string? render=null)
        {
            Check(Shown("Walkthrough") && window.LoginTitle.Text==title && window.Directions.Items.Count==3,"Setup guide "+title);
            if (render!=null && drawing) Render(render+".png");
            Click("DialogNext");
        }
        GuidePage("Register the desktop app","register");
        GuidePage("Set up desktop sign-in","desktop");
        Check(Shown("ScopeReview") && window.ScopeReview.IsExpanded && !Shown("ScriptSave") &&
            window.RequestedScopes.Items.Cast<string>().SequenceEqual(["Organization.Read.All","User.Read.All","User.Create"]),"Portal setup uses provisioning permissions only");
        GuidePage("Add delegated permissions","add-scopes");
        GuidePage("Require assignment");
        GuidePage("Assign individual operators");
        GuidePage("Review admin consent","consent");
        GuidePage("Test the connection");
        Check(Shown("Existing") && window.Profiles.SelectedIndex==0 && window.ClientId.Text=="","Setup returns to a fresh connection");
        Click("OpenSetup");
        window.UseMgGraph.IsChecked=true;
        Click("DialogNext");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"Register.ps1"),window.RegistrationScript());
        window.OperatorGroup.IsChecked=true;
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"RegisterGroup.ps1"),window.RegistrationScript());
        GuidePage("Prepare the setup script","setup");
        Click("DialogBack");
        Check(window.OperatorGroup.IsChecked==true && Shown("ScriptSave"),"Setup back retains group choice");
        GuidePage("Prepare the setup script");
        Check(Shown("ScriptRun") && !Shown("SavedSetup") && window.SetupLocation.Text==window.Scripts.Folder(null),"Setup path disclosed before saving");
        Check(window.LaunchSetup.Content is "Run in PowerShell","Registration button names the PowerShell launch");
        window.SetupTenant.Text="invalid";
        Click("LaunchSetup");
        Check(window.LoginError.Text.Contains("tenant ID") && !Shown("SavedSetup"),"Launch rejects an invalid tenant before starting PowerShell");
        if(drawing)Render("setup-small.png",width:930,height:700);
        window.SetupTenant.Clear();
        string setupFile=Path.Combine(window.Scripts.Ensure(null),"Ops team's [lab] setup.ps1");
        window.WriteRegistration(setupFile,false);
        Check(Shown("SavedSetup") && window.SetupLocation.Text==setupFile && window.SetupCommands.Text.Contains("Set-Location -LiteralPath") &&
            window.SetupCommands.Text.Contains("Ops team''s [lab] setup.ps1") && window.SetupCommands.Text.Contains("-Guided"),"Saved path and safely quoted actual filename");
        using(window.LockRegistration())Check(true,"Generated registration accepted");
        File.AppendAllText(setupFile,"# edited");
        try{using var altered=window.LockRegistration();throw new Exception("Modified script accepted");}
        catch(InvalidDataException){Check(true,"Reject modified registration before launch");}
        window.WriteRegistration(setupFile,false);
        window.ManualSetup.IsExpanded=true;
        GuidePage("Run or save the setup script","run-setup");
        File.Delete(setupFile);
        GuidePage("Require assignment");
        GuidePage("Add the operator team","operators");
        GuidePage("Review admin consent");
        GuidePage("Test the connection");
        var created=new RegistrationResult(Guid.NewGuid(),Guid.NewGuid());
        window.ReadyToConnect(created,"App created. Review operator access and admin consent.");
        Check(Shown("RegistrationActions") && !Shown("NewRegistration") && window.Profiles.SelectedIndex==0 &&
            window.Target.Text==created.Tenant.ToString() && window.ClientId.Text==created.Client.ToString() &&
            window.ProfileName.Text=="","Registration fills a fresh connection without overwriting a profile");
        if(drawing)Render("post-registration.png");
        Click("ReviewSetupAccess");
        Check(window.LoginTitle.Text=="Require assignment" && window.GuidePath.Text.Contains(created.Client.ToString()),"Manual approval resumes at app protection with the new client ID");
        Click("DialogBack");
        Check(Shown("Existing") && window.ClientId.Text==created.Client.ToString(),"Access review returns to the created client without repeating setup");
        CheckRegistration(created);
        foreach(var consent in new[]{RegistrationConsent.Granted,RegistrationConsent.Missing,RegistrationConsent.Unknown,RegistrationConsent.AdditionalGrants})
        {
            var reused=created with {Consent=consent};
            window.ReadyToConnect(reused,"Review operator access.");
            Check(Shown("ConsentPrompt")==reused.CanPrompt && reused.CanPrompt==(consent==RegistrationConsent.Missing)
                && window.RegistrationHeading.Text.Contains("REUSED"),"Reuse consent actions for "+consent);
            if(drawing && consent==RegistrationConsent.AdditionalGrants)Render("reuse-review.png");
        }
        Click("CloseLogin");
        Check(!Shown("Login") && window.Shell.IsEnabled,"Connection dismissed");
        Click("NavConfig");
        if (drawing)
        {
            Render("iam-wide.png",null,1320,940);
            Render("iam-small.png",null,930,700);
            Render("iam.png");
        }
        Check(Shown("ConfigCard") && Shown("OpenReports") && Shown("AutomationCard") && Shown("HelpDeskCard") && Shown("ResetCard"),"Configuration tasks");
        var toolsView=(FrameworkElement)window.Content;
        foreach(int width in new[]{930,1100,1320})
        {
            toolsView.Measure(new Size(width,800));
            toolsView.Arrange(new Rect(0,0,width,800));
            toolsView.UpdateLayout();
            Point Position(Button action)=>action.TranslatePoint(new Point(),window.ConfigCatalog);
            Check(Position(window.OpenConfig).Y==Position(window.OpenReports).Y && Position(window.OpenConfig).X==Position(window.OpenAutomation).X && Position(window.OpenAutomation).Y==Position(window.OpenHelpSetup).Y && Position(window.OpenAutomation).X==Position(window.OpenReset).X,"Aligned Configuration actions at "+width);
        }
        ((Button)window.FindName("OpenAutomation")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Shown("AutomationPage") && window.NamesSetup.IsEnabled,"Tenant automation opens on one ready-made job");
        if(drawing){Render("automation.png");Render("automation-small.png",null,930,700);}
        Click("NamesSetup");
        Check(Shown("GuidePage") && !Shown("AutomationPage") && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Connect a tenant to continue","The display name setup needs a tenant");
        Click("GuideExit");
        Check(Shown("Home") && !Shown("AutomationPage"),"Leaving the setup returns to the menu");
        void CheckNameGuide()
        {
            window.UseDirectory(NameChecks.Directory(NameChecks.People));
            Click("NavConfig");
            Click("OpenAutomation");
            Click("NamesSetup");
            Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="4 people are called unknown"));
            Check(Steps()=="Check > Name > Schedule" && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("2 with a first and last name")),"The check says who can be named");
            if(drawing)Render("names-1.png");
            Click("GuideNext");
            Pick("Berg, Mia");
            Pick("Use the one they have");
            if(drawing)Render("names-2.png");
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && Offered("Just once"),"A schedule has to be chosen");
            Pick("Every hour");
            Check(Steps()=="Check > Name > Schedule > Azure > Save","A schedule needs Azure");
            if(drawing)Render("names-3.png");
            Pick("Just once");
            Check(Steps()=="Check > Name > Schedule > List","Running once needs no Azure");
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("3 rows")),"The list is offered as a CSV");
            if(drawing)Render("names-list.png");
            Click("GuideBack");
            Pick("Every day");
            Click("GuideNext");
            Pick("Hand off to my cloud team");
            Check(window.GuideNext.IsEnabled && window.BuildNames() is {LastFirst:true,Partial:true,Hourly:false},"Every choice reaches the setup folder");
            if(drawing)Render("names-4.png");
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled,"The folder has to be saved before finishing");
            if(drawing)Render("names-5.png");
            Click("GuideExit");
            window.UseDirectory(NameChecks.Directory());
            Click("NavConfig");
            Click("OpenAutomation");
            Click("NamesSetup");
            Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="Nobody is called unknown right now"));
            Click("GuideNext");
            Click("GuideNext");
            Check(!Inside<RadioButton>(window.GuideBody).Single(b=>Named(b)=="Just once").IsEnabled,"Running once is greyed out when nobody needs a name");
            Click("GuideExit");
        }
        OnWindow(CheckNameGuide);
        void CheckAzureGuide()
        {
            Eeid.Graph.JobPace=0;
            var cloud=new AzureFake{NoModule=true,NoRole=true};
            var external=new JobTenant();
            window.AzureDoor=()=>cloud;
            window.AzureFor=cloud.Client;
            window.JobApproval=(result,_)=>Task.FromResult(external.Approve(result.Client));
            List<string> confirmed=[];
            window.Confirming=dialog=>{confirmed.Add(Inside<TextBlock>((DependencyObject)dialog.Content).ElementAt(1).Text);if(drawing)Render($"azure-confirm-{confirmed.Count}.png",(FrameworkElement)dialog.Content,560,640);dialog.Close();return true;};
            bool Text(string part)=>Inside<TextBlock>(window.GuideBody).Any(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text.Contains(part));
            void Do(string label){Inside<Button>(window.GuideBody).Single(b=>b.Content is string s && s.StartsWith(label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            void Wait(Func<bool> done){Settle(()=>!window.Working && done());}
            window.UseDirectory(external.Directory());
            Click("NavConfig");
            Click("OpenAutomation");
            Click("NamesSetup");
            Settle(()=>Text("4 people are called unknown"));
            Click("GuideNext");
            Click("GuideNext");
            Pick("Every hour");
            Click("GuideNext");
            Pick("Set it up here");
            Check(Steps()=="Check > Name > Schedule > Azure" && Text("An Azure subscription"),"Setting it up here says what is needed first");
            if(drawing)Render("azure-0.png");
            Click("GuideNext");
            Check(Steps()=="Azure > Access > Create > Test > Turn on" && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Sign in to Azure" && Equals(window.GuideOther.Content,"Change the setup"),"The Azure setup is a guide of its own");
            if(drawing)Render("azure-1.png");
            Click("GuideOther");
            Check(Steps()=="Check > Name > Schedule > Azure","The answers from before can still be changed");
            Click("GuideNext");
            Do("Sign in to Azure");
            Wait(()=>Text("One thing to install first"));
            if(drawing)Render("azure-module.png");
            Do("Install it");
            Wait(()=>Inside<ComboBox>(window.GuideBody).Any(b=>Named(b)=="Region"));
            var chosen=Inside<ComboBox>(window.GuideBody).ToDictionary(Named);
            Check(chosen["Azure tenant"].Items.Count==2 && Equals(chosen["Subscription"].SelectedItem,"Identity") && Equals(chosen["Region"].SelectedItem,"East US") && Text("cloud.admin@example.org"),"After signing in, everything is chosen from lists and the external tenant isn't offered");
            if(drawing){Render("azure-2.png");Render("azure-2-small.png",null,930,700);}
            var account=Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Name of the new account");
            account.Text="a b";
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text.StartsWith("Use 6 to 50"),"Names that Azure refuses are caught");
            account.Text="eeid-automation";
            Click("GuideNext");
            Wait(()=>Text("Ask for Contributor"));
            if(drawing)Render("azure-role.png");
            Check(window.GuideQuestion.Text=="Where should it run?" && cloud.Writes.Count==0,"A missing Azure role stops it before anything is created");
            cloud.NoRole=false;
            Click("GuideNext");
            Wait(()=>window.GuideQuestion.Text=="Give the job its own access");
            Check(!window.GuideNext.IsEnabled && Inside<TextBlock>(window.GuideBody).Count(t=>t.Text=="Not approved yet")==2 && external.Apps.Count==0,"Everything the job may do is listed before anything is created");
            if(drawing){Render("azure-3.png");Render("azure-3-small.png",null,930,700);}
            window.JobApproval=(_,_)=>Task.FromResult(false);
            Do("Create and approve");
            Wait(()=>Text("The approval wasn’t given"));
            Check(external.Apps.Count==1 && !window.GuideNext.IsEnabled && Inside<Button>(window.GuideBody).Any(b=>Equals(b.Content,"Check again")),"Without an approval you can try again or send a link");
            if(drawing)Render("azure-4.png");
            window.JobApproval=(result,_)=>Task.FromResult(external.Approve(result.Client));
            Do("Approve on Microsoft");
            Wait(()=>window.GuideNext.IsEnabled);
            Check(external.Apps.Count==1 && external.Apps[0].Granted.SetEquals(["User.Read.All","User.ReadUpdate.All"]) && Text("changes nothing until you turn it on"),"One approval covers reading and changing");
            if(drawing)Render("azure-5.png");
            Click("GuideNext");
            Check(cloud.Writes.Count==0 && Text("500 job minutes") && Equals(window.GuideNext.Content,"Create in Azure   →"),"Everything that is new is listed before it is created");
            if(drawing){Render("azure-6.png");Render("azure-6-small.png",null,930,700);}
            cloud.FailOn="/runtimeEnvironments";
            Click("GuideNext");
            Wait(()=>Text("Simulated problem"));
            Check(confirmed.Count==1 && Inside<TextBlock>(window.GuideBody).Count(t=>t.Text=="Ready")==2,"A problem shows what is ready and lets you go on");
            if(drawing)Render("azure-7.png");
            cloud.FailOn="";
            Click("GuideNext");
            Wait(()=>window.GuideQuestion.Text=="Run a test");
            Check(cloud.Drafts.Count==1 && cloud.Live.Count==0,"The job is only a draft");
            if(drawing)Render("azure-8.png");
            (cloud.TestStatus,cloud.TestProblem)=("Failed","AADSTS700027: The certificate isn't known.");
            Click("GuideNext");
            Wait(()=>Text("The test didn’t finish"));
            Check(Equals(window.GuideNext.Content,"Run it again   →") && Text("Wait five minutes"),"A failed test can be run again");
            if(drawing)Render("azure-9.png");
            (cloud.TestStatus,cloud.TestProblem,cloud.Result)=("Completed","","RESULT [{\"Id\":\""+JobTenant.Tenant+"\",\"Name\":\"Display names\",\"Add\":2}]");
            Click("GuideNext");
            Wait(()=>Text("The test worked"));
            Check(Text("found the same numbers") && Text("2 to name") && Equals(window.GuideNext.Content,"Continue   →"),"The test in Azure is compared with this app");
            if(drawing)Render("azure-10.png");
            Click("GuideNext");
            Check(window.GuideNext.IsEnabled && Text("What happens next") && confirmed.Count==2 && cloud.Live.Count==0,"Turning on asks for no second approval");
            if(drawing)Render("azure-11.png");
            Click("GuideNext");
            Wait(()=>Text("The job is on"));
            Check(cloud.Live.Count==1 && confirmed.Count==3 && external.Writes.All(w=>!w.StartsWith("DELETE")) && Equals(window.GuideNext.Content,"Finish"),"The job is on after its own confirmation");
            if(drawing)Render("azure-12.png");
            Click("GuideNext");

            // The job can be found, paused, renewed and changed later.
            Click("OpenAutomation");
            bool Listed(string part)=>Inside<TextBlock>(window.AzureJobsPanel).Any(t=>t.Text.Contains(part));
            void List(string label){Inside<Button>(window.AzureJobsPanel).Single(b=>b.Content is string s && s.StartsWith(label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));}
            void Menu(string label){var item=Inside<Button>(window.AzureJobsPanel).Single(b=>b.ContextMenu!=null).ContextMenu!.Items.OfType<MenuItem>().Single(i=>i.Header.ToString()!.StartsWith(label));item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));}
            List("Show my jobs");
            Wait(()=>Listed("Unknown display names"));
            Check(Listed("On") && Listed("Last run worked") && Listed("Certificate until"),"Jobs made here are listed with how they are doing");
            if(drawing){Render("azure-jobs.png");Render("azure-jobs-small.png",null,930,700);}
            List("Pause");
            Wait(()=>Listed("Paused"));
            List("Turn back on");
            Wait(()=>Listed("On"));
            string print=cloud.Certificate!.Thumbprint;
            Menu("Renew");
            Wait(()=>cloud.Certificate.Thumbprint!=print);
            Check(external.Apps[0].Keys.Length==1 && confirmed.Count==6,"Pausing and renewing ask first");
            Menu("Change");
            Wait(()=>window.GuideQuestion.Text=="Who is called “unknown”?");
            for(int i=0;i<3;i++)Click("GuideNext");
            Check(window.GuideNext.Content.ToString()!.StartsWith("Set it up in Azure"),"A job's settings are filled in when it is changed");
            Click("GuideNext");
            Wait(()=>window.GuideNext.IsEnabled && Inside<ComboBox>(window.GuideBody).Any(b=>Named(b)=="Automation account" && b.SelectedItem?.ToString()?.StartsWith("eeid-automation")==true));
            Click("GuideNext");
            Wait(()=>window.GuideQuestion.Text=="Give the job its own access" && window.GuideNext.IsEnabled);
            Click("GuideNext");
            Check(Text("This job already exists") && Inside<TextBlock>(window.GuideBody).Count(t=>t.Text=="New")==1 && external.Apps.Count==1,"Changing a job uses the same app registration and adds only a new version");
            if(drawing)Render("azure-change.png");
            Click("GuideExit");

            // A changed smart group job keeps its name, also with other groups.
            string smartJob=cloud.AddSmartJob(external.Apps[0].Client,Guid.NewGuid());
            Click("NavConfig");
            Click("OpenAutomation");
            List(Inside<Button>(window.AzureJobsPanel).Any(b=>Equals(b.Content,"Refresh"))?"Refresh":"Show my jobs");
            Wait(()=>Listed("Passkey users"));
            if(drawing)Render("azure-jobs-two.png");
            var change=Inside<Button>(window.AzureJobsPanel).Where(b=>b.ContextMenu!=null).SelectMany(b=>b.ContextMenu!.Items.OfType<MenuItem>()).Single(i=>i.Header.ToString()!.StartsWith("Change the rule"));
            change.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Wait(()=>Shown("GuidePage") && Steps().Contains("Group"));
            Check(window.SmartJobName==smartJob,"Changing a smart group job opens its rule");
            Click("GuideBack");
            Pick("Passkey set up");
            Check(window.SmartJobName==smartJob,"With other groups it is still the same job, so two never run side by side");
            Click("GuideExit");
            window.Confirming=null;
        }
        OnWindow(CheckAzureGuide);
        void CheckLargeFiles()
        {
            var tenant=new BigTenant{Room=5000};
            for(int i=0;i<3;i++)tenant.Add($"big{i}@example.com",true);
            Graph Connected(){var graph=tenant.Connect();Task.Run(()=>graph.VerifyTenant(default)).GetAwaiter().GetResult();return graph;}
            string Left(string name)=>string.Join(" ",Inside<TextBlock>((StackPanel)window.FindName(name)).Select(t=>string.Concat(t.Inlines.Select(i=>i is System.Windows.Documents.Hyperlink link?"["+((System.Windows.Documents.Run)link.Inlines.FirstInline).Text+"]":((System.Windows.Documents.Run)i).Text))));
            void Follow(string name,string target)=>Inside<TextBlock>((StackPanel)window.FindName(name)).SelectMany(t=>t.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Single(l=>Equals(l.Tag,target)).RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            string Table()=>string.Join(", ",window.Table.Items.Cast<Result>().GroupBy(r=>r.Status).Select(g=>$"{g.Count()} {g.Key}"));
            string Button()=>$"{window.Apply.Content}".Replace("   →","");
            string asked="";
            window.Confirming=dialog=>{asked=string.Join("\n",Inside<TextBlock>((DependencyObject)dialog.Content).Select(t=>t.Text));if(drawing)Render("large-confirm.png",(FrameworkElement)dialog.Content,560,560);dialog.Close();return true;};
            var store=window.Scripts;
            string folder=Directory.CreateTempSubdirectory("eeid-large-").FullName;
            window.Scripts=new ScriptStore(folder);
            window.UseDirectory(Connected());
            string list=Csv("large.csv",[..Enumerable.Range(0,1500).Select(i=>i==7?"not an address,Seven":$"big{i}@example.com,Big {i}").Prepend("Email,DisplayName")]);
            void Open()
            {
                Click("CreateUsers");
                Pick("I already have a CSV");
                Click("GuideNext");
                window.LoadUsers(list);
                Settle(()=>window.GuideNext.IsEnabled);
                while(!Shown("Workflow"))Click("GuideNext");
                Settle(()=>!window.Working);
            }
            Open();
            Check(window.Apply.IsEnabled && Table()=="3 Existing, 1496 Ready, 1 Invalid" && Button()=="Create the first 20",$"With many people, a few go first: {Table()}, {Button()}");
            Check(Left("CreateLeftover")=="1 person can’t go ahead and is left out. Everyone else can. [Save these rows as a CSV]","A row that can’t be used is left out and can be saved: "+Left("CreateLeftover"));
            if(drawing)Render("large-1-check.png");
            string saved=Path.Combine(folder,"to-fix.csv");
            window.SavingAs=_=>saved;
            Follow("CreateLeftover","save");
            Check(Import.Read(saved) is {Records:[["not an address","Seven"]],Headers:["Email","DisplayName"]},"The saved rows have the same columns as the file");
            Click("Apply");
            Settle(()=>!window.Working && tenant.Count==23);
            Check(asked.Contains("Create the first 20 accounts?") && asked.Contains("The others wait until you continue"),"The question names the first 20");
            Check(!Left("CreateLeftover").Contains("Took") && File.ReadAllText(LogChecks.Copy()).Contains("20 of 20 people in "),"The first 20 are too quick for a line about the time, but it is in the log");
            Check(window.Apply.IsEnabled && Button()=="Create the other 1,476 accounts" && !Shown("TellCustomers") && window.Status.Text.StartsWith("The first ones are created"),$"Then the others can follow: {Button()}");
            if(drawing)Render("large-2-first.png");

            // Stopped in the middle, and opened again.
            Click("Apply");
            Check(asked.Contains("This takes about 2 minutes"),"The question says how long it takes: "+asked);
            Settle(()=>tenant.Count>500);
            if(drawing){tenant.Frozen=true;Render("large-3-run.png");}
            window.Stop.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            tenant.Frozen=false;
            Settle(()=>!window.Working);
            int so=tenant.Count-3;
            Check(System.Text.RegularExpressions.Regex.IsMatch(Left("CreateLeftover"),@"^Took .+ for [\d,]+ people(, about \d+ a second)?\..*\[Open log file\]"),"The result says how long it took: "+Left("CreateLeftover"));
            Check(so<1496 && window.Table.Items.Cast<Result>().Count(r=>r.Status=="Created")==so && window.Status.Text.StartsWith("Stopped. Continue here"),$"Stop keeps count ({so}): {Table()}; {window.Status.Text}");
            Click("GuideExit");
            Open();
            Check(Table().Contains($"{so} Created") && Left("CreateLeftover").StartsWith($"{so:N0} people were done earlier with this file and are skipped. [Check everyone again]") && Button()==$"Create the other {1496-so:N0} accounts",$"The same file goes on where it stopped: {Table()}; {Left("CreateLeftover")}");
            if(drawing)Render("large-4-resume.png");
            tenant.Refuse=what=>(what.Contains("big9") || what.Contains("big8")) && what.StartsWith("GET")?403:null;
            Follow("CreateLeftover","everyone");
            Settle(()=>!window.Working);
            Check(!Table().Contains("Created") && Table().Contains("Existing") && !Left("CreateLeftover").Contains("earlier"),"Everyone can be checked again: "+Table());
            int failed=window.Table.Items.Cast<Result>().Count(r=>r.Status=="Failed");
            Check(failed>100 && !window.Apply.IsEnabled && window.Status.Text==Crowd.Halted,$"Too many problems stop the check: {Table()}; {window.Status.Text}");
            tenant.Refuse=_=>null;
            Follow("CreateLeftover","again");
            Settle(()=>!window.Working);
            Check(window.Apply.IsEnabled && !Table().Contains("Failed"),"Only the open ones are checked again: "+Table());
            Click("GuideExit");

            // Not enough room
            tenant.Room=tenant.Count+100;
            Open();
            asked="";
            window.Confirming=dialog=>{asked=string.Join("\n",Inside<TextBlock>((DependencyObject)dialog.Content).Select(t=>t.Text));dialog.Close();return false;};
            Click("Apply");
            Check(asked.Contains("has room for 100 more"),"A tenant without enough room says so before the start: "+asked);
            Click("GuideExit");

            // Updates
            var people=tenant.People.Take(60).ToArray();
            string changes=Csv("large-updates.csv",[..people.Select(p=>$"{p.Id},Oslo").Append(Guid.NewGuid()+",Oslo").Prepend("ObjectId,City")]);
            Click("UpdateProfiles");
            Pick("I already have a CSV");
            Click("GuideNext");
            window.LoadUpdateFile(changes);
            Settle(()=>window.GuideNext.IsEnabled);
            while(!Shown("UpdatePage"))Click("GuideNext");
            Settle(()=>!window.Working);
            Check(Equals(window.CommitUpdates.Content,"Update 60 people   →") && window.CommitUpdates.IsEnabled && Left("UpdateLeftover").StartsWith("1 person can’t go ahead"),"One person who isn’t there doesn’t stop an update: "+Left("UpdateLeftover"));
            if(drawing)Render("large-5-update.png");
            window.Confirming=dialog=>{dialog.Close();return true;};
            Click("CommitUpdates");
            Settle(()=>!window.Working);
            Check(people.All(p=>p.More.GetValueOrDefault("city")?.ToString()=="Oslo") && Left("UpdateLeftover").StartsWith("Took ") && Left("UpdateLeftover").Contains(" for 60 people") && Left("UpdateLeftover").Contains("1 person didn’t go through. [Save"),"The others are updated: "+Left("UpdateLeftover")+window.Status.Text);
            if(drawing)Render("large-5-updated.png");
            Click("GuideExit");

            // Convert the people who keep their ID, and undo it
            for(int i=0;i<12;i++)tenant.Add($"code{i}@example.com",i<9,code:true);
            var coded=tenant.People.Where(p=>p.Mail!.StartsWith("code")).ToArray();
            void Convert(string change,bool codes,IEnumerable<string> lines,bool password)
            {
                tenant.Codes=codes;
                Click("OpenConversion");
                Pick("I already have a CSV");
                Click("GuideNext");
                Pick(change);
                Click("GuideNext");
                if(drawing)Render(password?"large-6-expect.png":"large-6-expect-code.png",null,1100,1050);
                if(password)Pick("Password reset works in this user flow");
                Click("GuideNext");
                window.FlowId.Text="99999999-9999-9999-9999-999999999999";
                window.CheckScreen();
                Click("GuideNext");
                window.LoadUsers(Csv("large-convert.csv",[..lines.Prepend("ObjectId,Email")]));
                Settle(()=>window.GuideNext.IsEnabled);
                while(!Shown("Workflow"))Click("GuideNext");
                Settle(()=>!window.Working);
            }
            string[] codedLines=[..coded.Select(p=>$"{p.Id},{p.Mail}"),people[0].Id+","+people[0].Mail];
            var bare=coded.First(p=>p.Local);
            string bareMail=bare.Mail!;
            bare.Mail=null;
            Convert("From email code to password",false,codedLines,true);
            Check(Left("CreateLeftover").Contains("1 person has no contact email. Converting fills in the address they sign in with."),"The check says who gets a contact email: "+Left("CreateLeftover"));
            Check(Table()=="9 Same ID, 3 New account, 1 Blocked" && Button()=="Convert 9 people" && Shown("Apply") && !Shown("Migration") && Left("CreateLeftover").Contains("3 people need a new account"),$"The check says who keeps the ID: {Table()}; {Left("CreateLeftover")}");
            if(drawing)Render("large-7-convert.png");
            Click("Apply");
            Settle(()=>!window.Working);
            Check(coded.Count(p=>p.Ways.Any(w=>w.Type=="emailAddress"))==9 && Table()=="9 Converted, 3 New account, 1 Blocked" && Shown("Migration") && window.Migration.IsEnabled && !Shown("Apply") && window.Status.Text.StartsWith("Done. The others need"),$"They are converted here, and the others can go to PowerShell: {Table()}; {window.Status.Text}");
            Check(bare.Mail==bareMail && window.Table.Items.Cast<Result>().Count(r=>r.Detail.Contains(Switcher.Filled))==1 && !Left("CreateLeftover").Contains("contact email"),"It is filled in for that person only");
            if(drawing)Render("large-8-converted.png");
            Follow("CreateLeftover","undo");
            Settle(()=>!window.Working);
            Check(coded.All(p=>p.Ways.Any(w=>w.Issuer=="mail")) && Table()=="9 Same ID, 3 New account, 1 Blocked" && Button()=="Convert 9 people" && window.Status.Text.StartsWith("Undone"),$"Undo is on the same page: {Table()}; {window.Status.Text}");
            Click("GuideExit");
            Convert("From password to email code",true,people.Select(p=>$"{p.Id},{p.Mail}"),false);
            Check(Table()=="60 Same ID" && window.Table.Items.Cast<Result>().All(r=>r.Detail.StartsWith("Can switch back")),"A password customer hears that the way back is open: "+Table());
            Click("Apply");
            Settle(()=>!window.Working);
            Check(people.All(p=>p.Ways.Any(w=>w.Issuer=="mail")) && Table()=="60 Converted","Everyone gets a code: "+Table());
            Click("GuideExit");

            // New email code customers can switch later
            Click("CreateUsers");
            Pick("I already have a CSV");
            Click("GuideNext");
            window.LoadUsers(Csv("large-codes.csv","AccountType,Email,DisplayName","EmailOTP,new1@example.com,New"));
            Settle(()=>window.GuideNext.IsEnabled);
            while(window.GuideQuestion.Text!="Could they need a password later?")Click("GuideNext");
            Check(window.GuideNext.IsEnabled && Offered("Keep that possible"),"Keeping the way open is chosen already");
            if(drawing)Render("large-9-later.png",null,1100,620);
            while(!Shown("Workflow"))Click("GuideNext");
            Settle(()=>window.Apply.IsEnabled);
            Click("Apply");
            Settle(()=>!window.Working);
            Check(tenant.People.Single(p=>p.Mail=="new1@example.com") is {Local:true} fresh && fresh.Ways.Count==2 && fresh.Ways.Any(w=>w.Issuer=="mail"),"The new account signs in with a code and remembers a password: "+Table());
            Click("GuideExit");

            // A file of 100,000 in the window
            var time=System.Diagnostics.Stopwatch.StartNew();
            List<string> laps=[];
            void Lap(string what){laps.Add($"{what} {time.Elapsed.TotalSeconds:0.0} s");time.Restart();}
            tenant.Speed=20000;tenant.Busy=0;
            Click("CreateUsers");
            Pick("I already have a CSV");
            Click("GuideNext");
            var huge=Csv("large-huge.csv",[..Enumerable.Range(0,100_000).Select(i=>$"Password,huge{i}@example.com,Person {i}").Prepend("AccountType,Email,DisplayName")]);
            time.Restart();
            window.LoadUsers(huge);
            Settle(()=>window.GuideNext.IsEnabled);
            Lap("load");
            while(!Shown("Workflow"))Click("GuideNext");
            Lap("steps");
            Settle(()=>window.Apply.IsEnabled);
            Lap("check");
            window.Table.ScrollIntoView(window.Table.Items[99_999]);
            window.UpdateLayout();
            Lap("scroll");
            Click("Apply");
            Settle(()=>!window.Working);
            Lap("first 20");
            Check(Table()=="20 Created, 99980 Ready" && Button()=="Create the other 99,980 accounts",$"100,000 rows in the window: {string.Join(", ",laps)}; {Table()}");
            Click("GuideExit");
            window.Confirming=null;window.SavingAs=null;
            window.Scripts=store;
            Directory.Delete(folder,true);
        }

        // What apps recognize a customer by, on the page of each app.
        void CheckIdentity()
        {
            var tenant=SetupChecks.Development();
            tenant.Custom.Add(("HumanId","String"));
            var graph=tenant.Connect();
            Task.Run(()=>graph.VerifyTenant(default)).GetAwaiter().GetResult();
            graph.Learn(["Organization.Read.All","Application.Read.All"]);
            List<string> asked=[];
            graph.Request=(scopes,_)=>{asked.AddRange(scopes);return Task.FromResult<IEnumerable<string>>(scopes);};
            window.UseDirectory(graph);
            session.Plans.Remove(tenant.Id);
            InventoryItem App(string name,string kind)=>new(Graph.Apps,tenant.One(SimTenant.Apps,name)["appId"]!.ToString(),name,kind,new(){["Enterprise object"]=tenant.One(SimTenant.Services,name)["id"]!.ToString(),
                ["Application object"]=tenant.One(SimTenant.Apps,name)["id"]!.ToString(),["Enabled"]="true",["Assignment required"]="false",["User flows"]="None listed",[kind=="SAML"?"Reply URLs":"Web redirects"]="https://app.example"});
            var site=App("Partner site","SAML");
            var portal=App("Customer portal","OIDC");
            var orders=App("Orders API","OIDC");
            // The SSO test app is where a NameID is tried out.
            site=site with{Name="EEID Tools - SSO Test App (SAML 2.0)"};
            void Load(){window.PresentInventory(new Inventory(graph.Tenant,DateTimeOffset.UtcNow,[site,portal,orders],new()));window.ShowApps();}
            void Select(InventoryItem app)=>window.InventoryList.SelectedItem=window.InventoryList.Items.Cast<InventoryItem>().Single(i=>i.Id==app.Id);
            string Strip()=>Chip(window.IdentityChip)+" / "+window.ShowIdentity.Content;
            string Tone()=>((Border)window.IdentityChip.Content).Tag.ToString()!;
            bool Says(string text)=>Inside<TextBlock>(window.GuideBody).Any(t=>(t.Inlines.Count>1?string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text)):t.Text).Contains(text));
            void Press(string name)=>Inside<Button>(window.GuideBody).First(b=>Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Load();
            Select(site);
            Check(Shown("IdentityStrip") && Strip()=="Not decided / Decide" && window.IdentityDetail.Text.Contains("NameID"),"An app says that nothing was decided yet");
            Click("ShowIdentity");
            Check(window.GuideQuestion.Text=="How will your apps know who someone is?" && !window.GuideNext.IsEnabled,"Decide opens the same page as the wizard, without choosing for apps that exist");
            Pick("An ID of your own");
            var name=Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Name of the custom attribute");
            name.Text="humanid";
            Press("Create it in this tenant…");
            Settle(()=>!window.Working && Says("It exists in this tenant"));
            Check(session.For(tenant.Id).KeyName=="HumanId" && tenant.Writes.Count==0,"An attribute that exists is used instead of made again");
            if(drawing)Render("identity-decide.png",null,1100,1700);
            Click("GuideNext");
            Check(window.GuideQuestion.Text==site.Name && Says("Not checked") && Says("Set it in Entra") && Says("no") && Says(AppIdentity.Permission) && asked.Count==0,"Without the permission, the page shows where to look and asks for nothing");
            if(drawing)Render("identity-unchecked.png");
            Press("Let the app check it…");
            Settle(()=>!window.Working && Says("Read from Entra"));
            Check(asked.SequenceEqual([AppIdentity.Permission]) && Says("Nothing to change") && !Says("Set it in Entra") && tenant.Writes.Count==0,"The check asks for its permission first and only reads");
            if(drawing)Render("identity-good.png");
            Click("GuideNext");
            Settle(()=>Tone()=="Good");
            Check(Strip()=="HumanId / Show details" && window.IdentityDetail.Text.Contains("as you decided"),"The app’s line confirms the NameID");
            if(drawing){Render("app-identity.png",null,1366,900);Render("app-identity-small.png",null,930,700);}
            Select(portal);
            Settle(()=>Tone()=="Good");
            Check(window.IdentityDetail.Text.Contains("in a claim"),"An OpenID Connect app gets it in a claim");
            Select(orders);
            Settle(()=>Tone()=="Warn");
            Check(Strip()=="Not sent / Show details","An app without the claim stands out");
            Select(site);
            var decision=session.For(tenant.Id);
            decision.Key=PersonKey.Email;
            Load();
            Select(site);
            Settle(()=>Tone()=="Warn");
            Check(Strip()=="HumanId / Show details" && window.IdentityDetail.Text=="This app gets HumanId as the NameID. You decided on the email address.","An app that gets something else says both");
            Click("ShowIdentity");
            Check(window.GuideQuestion.Text==site.Name && Says("new, empty profile") && Says("user.mail"),"A difference comes with a warning before it is changed");
            if(drawing)Render("identity-differs.png");
            Click("GuideExit");
            decision.Key=PersonKey.ObjectId;
            Load();
            Select(portal);
            Check(Strip()=="Object ID / Show details" && window.IdentityDetail.Text.Contains("oid"),"The object ID needs no setting in an OpenID Connect app");
            Click("ShowIdentity");
            Check(Says("nothing to set in Entra") && !Inside<Button>(window.GuideBody).Any(b=>Equals(b.Content,"Check again")),"There is nothing to check for the object ID");
            if(drawing)Render("identity-oid.png");
            Click("GuideExit");
            session.Plans.Remove(tenant.Id);
        }

        void CheckBackup()
        {
            string folder=Directory.CreateTempSubdirectory("eeid-backup-").FullName;
            Graph Connected(SimTenant tenant){var graph=tenant.Connect();Task.Run(()=>graph.VerifyTenant(default)).GetAwaiter().GetResult();return graph;}
            bool At(string step)=>!window.Working && window.GuideSteps.Children.Cast<Button>().Select(b=>(GuideScreen)b.Tag).Any(s=>s.Name==step && s==window.OpenStep);
            void Next(string step){Click("GuideNext");Settle(()=>At(step));}
            bool Says(string text)=>Inside<TextBlock>(window.GuideBody).Any(t=>(t.Inlines.Count>1?string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text)):t.Text).Contains(text));
            void Press(string name)=>Inside<Button>(window.GuideBody).First(b=>Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Type(string name,string text)
            {
                var box=Inside<Control>(window.GuideBody).Single(b=>b is TextBox or PasswordBox && Named(b)==name);
                if(box is PasswordBox secret)secret.Password=text;else ((TextBox)box).Text=text;
            }
            ConfigChange[] Rows()=>window.ConfigGrid.Items.Cast<ConfigChange>().ToArray();
            string asked="";
            window.Confirming=dialog=>{asked=string.Join("\n",Inside<TextBlock>((DependencyObject)dialog.Content).Select(t=>t.Text));if(drawing)Render("backup-confirm.png",(FrameworkElement)dialog.Content,560,560);dialog.Close();return true;};

            // Save the setup of a development tenant.
            var dev=SetupChecks.Development();
            window.UseDirectory(Connected(dev));
            Click("NavConfig");
            Click("OpenConfig");
            if(drawing)Render("backup-1-start.png");
            Pick("Export or back up");
            Next("Export");
            if(drawing)Render("backup-2-export.png");
            Pick("The setup");
            Next("Contents");
            if(drawing)Render("backup-3-contents.png");
            Pick("Only some parts");
            if(drawing)Render("backup-4-parts.png");
            Pick("Everything");
            string file=Path.Combine(folder,"dev.json");
            var saving=window.SaveSnapshotTo(file);
            Settle(()=>saving.IsCompleted);
            window.ShowStep("Saved");
            Check(File.Exists(file) && Says("1 theme") && !Says("couldn’t be read"),"The whole setup is saved in one file");
            if(drawing)Render("backup-5-saved.png");
            Click("GuideExit");

            // Bring it to an empty one.
            var production=SetupChecks.Production();
            window.UseDirectory(Connected(production));
            Click("OpenConfig");
            Pick("Import or restore");
            Next("Backup");
            window.OpenBackup(file);
            Check(Says("Bring the setup of Contoso Development to Contoso"),"A backup of another tenant says what an import does");
            if(drawing)Render("import-1-file.png");
            Next("Contents");
            if(drawing)Render("import-2-contents.png");
            Next("Addresses");
            Check(Steps()=="Start > Backup > Contents > Addresses > Providers > Accounts > Preview > Result","Only questions that matter are asked: "+Steps());
            Type("New address for dev.contoso.com","https://www.contoso.com/");
            Type("New address for hooks.dev.contoso.com","hooks.contoso.com");
            if(drawing)Render("import-3-addresses.png");
            Next("Providers");
            Check(!window.GuideNext.IsEnabled,"A client ID is needed for this tenant");
            Type("Client ID for Google","prod-client");
            if(drawing)Render("import-4-providers.png");
            Next("Accounts");
            Pick("I don’t have emergency accounts yet");
            if(drawing)Render("import-5-accounts.png");
            Next("Preview");
            Settle(()=>Rows().Length>0);
            Check(window.ConfigGrid.Items.Groups.Count>=1 && Rows().All(r=>r.Group=="Add" || r.Group=="Change" || r.Group=="By hand in Entra") && production.Writes.Count==0,"The preview is grouped, and nothing was sent");
            Check(Steps().EndsWith("Preview > Secrets > Result") && Equals(window.ConfigScript.Content,"Continue   →"),"Secrets are asked for before the import: "+Steps());
            if(drawing){Render("import-6-preview.png");Render("import-6-preview-small.png",null,930,700);}
            Click("ConfigScript");
            Settle(()=>At("Secrets"));
            Check(!window.GuideNext.IsEnabled,"An import waits for the secrets");
            foreach(var box in Inside<PasswordBox>(window.GuideBody).ToArray())box.Password=Named(box).Contains("address")?"https://hooks.contoso.com/token?code=NEW":"prod-secret";
            if(drawing)Render("import-7-secrets.png");
            Click("GuideNext");
            Settle(()=>At("Result"));
            Check(production[SimTenant.Apps].Count==4 && production[SimTenant.Policies].Count==1 && Says("Give each app its new client ID.") && Says("Turn on the MFA policies.") && !Offered("Try again"),"The import ends with a list of what is left: "+window.Status.Text);
            Check(Directory.GetFiles(folder,"undo-contoso-*.json").Length==1 && asked.Contains("saved first"),"Today’s settings are saved before anything changes");
            if(drawing){Render("import-8-result.png",null,1100,1300);}
            Check(production.One(SimTenant.Apps,"Customer portal")["web"]!["redirectUris"]!.ToJsonString().Contains("https://www.contoso.com/signin"),"A pasted address is used without its https://");
            production.Settle();
            Press("Check the tenant now");
            Settle(()=>!window.Working && (window.ConfigPrompt.Text=="Everything matches the backup" || Rows().Length>0));
            Check(Rows().All(r=>!r.Picked),"Checking again finds nothing left to import: "+string.Join(", ",Rows().Where(r=>r.Picked).Select(r=>r.Setting)));
            Click("GuideExit");

            // Undo in the same tenant, with one app that Entra still keeps and one extra.
            dev.Delete(SimTenant.Apps,dev.One(SimTenant.Apps,"Partner site"));
            dev.One(SimTenant.Flows,"Customers")["onAuthenticationMethodLoadStart"]!["identityProviders"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject{["id"]="Facebook-OAUTH"});
            dev.Brand!["backgroundColor"]="#FFFFFF";
            window.UseDirectory(Connected(dev));
            Click("OpenConfig");
            Pick("Import or restore");
            Next("Backup");
            window.OpenBackup(file);
            Check(Says("Undo changes in Contoso Development"),"A backup of this tenant undoes changes");
            Next("Contents");
            Next("Deleted");
            Check(Says("Partner site") || Inside<DataGrid>(window.GuideBody).Single().Items.Count==1,"A deleted app is offered back first");
            if(drawing)Render("undo-1-deleted.png");
            string client=dev.Bin.First(b=>b.Kind==SimTenant.Apps).Item["appId"]!.ToString();
            Click("GuideNext");
            Settle(()=>At("Preview") && Rows().Length>0);
            Check(dev.One(SimTenant.Apps,"Partner site")["appId"]!.ToString()==client,"It comes back with the same client ID");
            var extra=Rows().Single(r=>r.Action=="Remove");
            Check(!extra.Chosen && extra.Group.StartsWith("Extra here") && Equals(window.ConfigScript.Content,MainWindow.Counted("Import",Rows().Count(r=>r.Picked),"setting")+"   →"),"Extras stay unless they are ticked");
            if(drawing)Render("undo-2-preview.png");
            Click("ConfigScript");
            Settle(()=>At("Result"));
            Check(dev.Brand["backgroundColor"]!.ToString()=="#112233","Settings are back");
            Click("GuideExit");

            // One app only.
            Click("OpenConfig");
            Pick("Import or restore");
            Next("Backup");
            window.OpenBackup(file);
            Click("GuideNext");
            Pick("One app");
            Check(!window.GuideNext.IsEnabled,"One app has to be chosen");
            Inside<ComboBox>(window.GuideBody).Single().SelectedItem="Customer portal";
            Check(window.GuideNext.IsEnabled,"One app can be imported with what it needs");
            if(drawing)Render("import-9-one-app.png");
            Click("GuideExit");

            // Recently deleted, from the Users page.
            var shop=BackupChecks.Filled();
            window.UseDirectory(Connected(shop));
            foreach(var name in new[]{"Ben Example","Cas Example"})shop.Delete(SimTenant.Users,shop.One(SimTenant.Users,name));
            Click("NavUsers");
            Click("UndeleteUsers");
            Settle(()=>!window.Working && Inside<DataGrid>(window.GuideBody).Any());
            Check(Steps()=="Choose > Result" && Inside<DataGrid>(window.GuideBody).Single().Items.Count==2 && !window.GuideNext.IsEnabled,"Deleted people are listed");
            window.TickDeleted("Ben Example");
            if(drawing)Render("deleted-1.png");
            Click("GuideNext");
            Settle(()=>At("Result"));
            Check(shop[SimTenant.Users].Any(u=>u!["displayName"]!.ToString()=="Ben Example") && shop.Bin.Count==1,"Only the chosen person comes back");
            if(drawing)Render("deleted-2.png");
            Click("GuideExit");
            BackupChecks.SetAside(shop,shop.One(SimTenant.Users,"Ada Example"));
            Click("UndeleteUsers");
            Settle(()=>!window.Working && Inside<DataGrid>(window.GuideBody).Any());
            Check(Says("A conversion may be under way for Ada Example") && Says("normally restores it by itself") && Says("Don’t delete it permanently") && Says("at least 30 minutes"),"An account that a conversion deleted comes with a warning");
            if(drawing)Render("deleted-converting-1.png");
            window.TickDeleted("Ada Example");
            Click("GuideNext");
            Settle(()=>At("Result"));
            Check(shop[SimTenant.Users].Any(u=>u!["displayName"]!.ToString()=="Ada Example") && !Says("before someone can sign in again") && Says("no working sign-in"),"It can be brought back by hand, and nobody is told that it signs in again");
            if(drawing)Render("deleted-converting-2.png");
            Click("GuideExit");
            Click("NavConfig");
            Click("OpenConfig");
            Pick("Bring back something deleted");
            Next("What");
            if(drawing)Render("deleted-3.png");
            Click("GuideExit");

            // Customers in an encrypted file.
            shop=BackupChecks.Filled();
            window.UseDirectory(Connected(shop));
            Click("OpenConfig");
            Pick("Export or back up");
            Next("Export");
            Pick("Customers");
            Next("Customers");
            Pick("Everyone");
            if(drawing)Render("customers-1.png");
            var decision=session.For(shop.Id);
            (decision.Key,decision.KeyName)=(PersonKey.OwnId,"humanid");
            Next("Recognize");
            Settle(()=>!window.Working && Inside<ComboBox>(window.GuideBody).Any());
            Check(Says("Filled in with what you decided") && Equals(Inside<ComboBox>(window.GuideBody).Single().SelectedItem,"HumanId") && window.GuideNext.IsEnabled,"An export starts with the tenant’s decision");
            session.Plans.Remove(shop.Id);
            if(drawing)Render("customers-2.png");
            Pick("Their email address");
            Next("Check");
            Check(window.GuideQuestion.Text=="3 customers found" && Says("Everyone has their own email address"),"The export says who is in it: "+window.GuideQuestion.Text);
            if(drawing)Render("customers-3.png");
            Next("Passphrase");
            Type("Passphrase","correct horse battery");
            Check(!window.GuideNext.IsEnabled,"The passphrase is typed twice");
            Type("Repeat the passphrase","correct horse battery");
            Check(window.GuideNext.IsEnabled,"A good passphrase is accepted");
            if(drawing)Render("customers-4.png");
            string people=Path.Combine(folder,"people"+PeopleFile.Extension);
            saving=window.SaveCustomersTo(people);
            Settle(()=>saving.IsCompleted);
            window.ShowStep("Saved");
            if(drawing)Render("customers-5.png");
            Click("GuideExit");
            var other=BackupChecks.Shop("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com");
            window.UseDirectory(Connected(other));
            Click("OpenConfig");
            Pick("Import or restore");
            Next("Backup");
            window.OpenBackup(people);
            Check(!window.GuideNext.IsEnabled && !Says("Ada"),"The file stays closed without its passphrase");
            Type("Passphrase","something else");
            Press("Open");
            Settle(()=>!window.Working && Says("The passphrase isn’t right"));
            if(drawing)Render("customers-6.png");
            Type("Passphrase","correct horse battery");
            Press("Open");
            Settle(()=>!window.Working && Says("Bring customers of Contoso Development to Contoso"));
            Check(Says("real people"),"Another tenant comes with a warning about real emails");
            if(drawing)Render("customers-7.png");
            Next("Contents");
            if(drawing)Render("customers-8.png");
            Next("Preview");
            Check(Equals(window.GuideNext.Content,"Import 1 first") && other[SimTenant.Users].Count==0,"One person goes first");
            if(drawing)Render("customers-9.png");
            Click("GuideNext");
            Settle(()=>!window.Working && other[SimTenant.Users].Count==1);
            Check(Equals(window.GuideNext.Content,"Import 2 others"),"The others wait for a second click: "+window.GuideNext.Content);
            Click("GuideNext");
            Settle(()=>At("Result"));
            Check(other[SimTenant.Users].Count==3 && window.GuideQuestion.Text=="3 customers imported" && Offered("Save old and new IDs…"),"Everyone is imported, with a list of IDs: "+window.GuideQuestion.Text);
            if(drawing)Render("customers-10.png",null,1100,1100);
            Click("GuideExit");
            Click("OpenConfig");
            Pick("Import or restore");
            Next("Backup");
            window.OpenBackup(Directory.GetFiles(folder,"import-*.jsonl").Single());
            Next("Undo");
            if(drawing)Render("customers-11.png");
            Click("GuideNext");
            Settle(()=>!window.Working && other[SimTenant.Users].Count==0);
            Check(window.GuideQuestion.Text=="3 accounts deleted","An import of customers can be undone: "+window.GuideQuestion.Text);
            Click("GuideExit");
            window.Confirming=null;

            // Files from before 1.2, and a tenant that didn't change.
            window.UseDirectory(ConfigChecks.Directory());
            Click("OpenConfig");
            Pick("Import or restore");
            Click("GuideNext");
            window.UseSnapshots(ConfigChecks.Pilot());
            Check(Says("Bring the setup of Contoso Pilot to Contoso Test"),"Importing from another tenant says so");
            Click("GuideNext");
            Pick("Only some parts");
            Check(!Inside<CheckBox>(window.GuideBody).Single(b=>Named(b)=="Apps").IsEnabled && Says("Not in this backup"),"Parts that an older file doesn’t have are greyed out");
            Click("GuideExit");
            Click("OpenConfig");
            Pick("Compare");
            Click("GuideNext");
            window.UseSnapshots(ConfigChecks.Destination);
            Click("GuideNext");
            Pick("Contoso Test now");
            Click("GuideNext");
            Click("GuideNext");
            Settle(()=>window.ConfigPrompt.Text=="No differences");
            Check(Shown("ConfigBlank") && !Shown("ConfigSave") && window.ConfigSummary.Text.EndsWith(" same") && Equals(window.ConfigScript.Content,"Finish"),"An unchanged tenant shows no differences");
            if(drawing)Render("snapshots-same.png");
            Click("GuideExit");

            // A reset, with a change in between, a stop on the way, and the setup back afterwards.
            var full=ResetChecks.Full();
            window.UseDirectory(ResetChecks.Connected(full));
            full.Writes.Clear();
            string[] Deleted()=>[..full.Writes.Where(w=>w.StartsWith("DELETE"))];
            Click("NavConfig");
            if(drawing)Render("reset-0-card.png");
            Click("OpenReset");
            Check(!window.GuideNext.IsEnabled,"A reset starts without a choice");
            Pick("Everything");
            if(drawing)Render("reset-1-start.png");
            Next("What goes");
            Check(Steps()=="Start > What goes > What stays > Back up > Customers > Review > Result" && Says("45 customers.") && Says("Security defaults are turned on"),"Everything that goes is counted: "+Steps());
            if(drawing)Render("reset-2-goes.png",null,1100,1210);
            Pick("Customers");
            Check(!Steps().Contains("Customers"),"Without customers there is nothing to save about them");
            Pick("Customers");
            Inside<ComboBox>(window.GuideBody).Single().SelectedItem="User flows";
            window.TickReset("Partners",false);
            Check(Inside<DataGrid>(window.GuideBody).Single().Items.Count==2 && Says("1 of 2 user flows."),"One item can stay");
            window.TickReset("Customers",false);
            Check(Says("1 provider stays, because something you keep needs it"),"What a kept flow needs stays too");
            if(drawing)Render("reset-3-inside.png",null,1100,1500);
            window.TickReset("Partners",true);
            window.TickReset("Customers",true);
            Next("What stays");
            Check(Says("These always stay") && Inside<DataGrid>(window.GuideBody).Count()==2,"What stays is listed by name");
            if(drawing)Render("reset-4-stays.png",null,1100,1000);
            Next("Back up");
            Check(Equals(window.GuideNext.Content,"Save backup…"),"The setup is saved before anything else");
            if(drawing)Render("reset-5-backup.png");
            string before=Path.Combine(folder,"before.json");
            saving=window.SaveResetBackupTo(before);
            Settle(()=>saving.IsCompleted && !window.Working);
            Check(Says("Saved and checked"),"The backup is opened again to check it: "+window.Status.Text);
            if(drawing)Render("reset-6-saved.png");
            Next("Customers");
            Check(!window.GuideNext.IsEnabled,"Customers are never deleted without an answer about the file");
            if(drawing)Render("reset-7-customers.png");
            Pick("Yes, in an encrypted file");
            Next("Recognize");
            Pick("Their email address");
            Next("Check");
            Next("Passphrase");
            Type("Passphrase","correct horse battery");
            Type("Repeat the passphrase","correct horse battery");
            saving=window.SaveCustomersTo(Path.Combine(folder,"before"+PeopleFile.Extension));
            Settle(()=>saving.IsCompleted && !window.Working);
            window.ShowStep("Review");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Type the domain" && Says("before.json"),"The review waits for the domain: "+window.GuideNeeds.Text);
            Type("Type the tenant domain","contosodev");
            Check(!window.GuideNext.IsEnabled,"The short name isn’t enough for a reset");
            Type("Type the tenant domain","contosodev.onmicrosoft.com");
            Check(window.GuideNext.IsEnabled && Deleted().Length==0,"Nothing is deleted before the last page");
            if(drawing)Render("reset-8-review.png",null,1100,1000);
            full.Person("Late arrival","late@example.org");
            Click("GuideNext");
            Settle(()=>At("What goes"));
            Check(Says("The tenant changed since you looked: Late arrival") && Deleted().Length==0,"A new person sends you back to the list, and nothing is deleted");
            if(drawing)Render("reset-9-changed.png");
            window.ShowStep("Review");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Save the files first","Files from before that change don’t count");
            window.ShowStep("Back up");
            saving=window.SaveResetBackupTo(before);
            Settle(()=>saving.IsCompleted && !window.Working);
            Next("Customers");
            Pick("No, I don’t need them");
            Next("Review");
            Type("Type the tenant domain","CONTOSODEV.onmicrosoft.com");
            full.Refuse=("^DELETE groups/",403);
            Click("GuideNext");
            Settle(()=>At("Result"));
            Check(window.GuideQuestion.Text=="Not everything is gone" && full[SimTenant.Users].Count==3 && full[SimTenant.Groups].Count==3 && Offered("Check what’s left"),"What Entra refuses is named: "+window.GuideQuestion.Text);
            if(drawing)Render("reset-10-partly.png",null,1100,1000);
            full.Refuse=null;
            Press("Check what’s left");
            Settle(()=>At("What goes"));
            Check(Says("2 groups.") && !Says("The tenant changed"),"A second round lists only what is left");
            window.ShowStep("Review");
            Check(Says("before.json"),"The backup from before the reset still counts");
            Type("Type the tenant domain","contosodev.onmicrosoft.com");
            Click("GuideNext");
            Settle(()=>At("Result"));
            Check(window.GuideQuestion.Text=="Contoso Development is reset" && full[SimTenant.Apps].Count==3 && full[SimTenant.Groups].Count==1 && full[SimTenant.Flows].Count==0,"The tenant is reset: "+window.GuideQuestion.Text);
            Check(Directory.GetFiles(folder,"reset-*.jsonl").Length is 1 or 2,"The IDs of what was deleted are next to the backup");
            if(drawing)Render("reset-11-done.png",null,1100,1000);
            Press("Import a setup");
            Check(At("Backup") && Steps().StartsWith("Start > Backup"),"An import can follow right away: "+Steps());
            Click("GuideExit");
            // Another tenant never inherits the ticks.
            Click("OpenReset");
            Pick("Setup only");
            Next("What goes");
            var hidden=ResetChecks.Full();
            hidden.HideModern=true;
            window.UseDirectory(ResetChecks.Connected(hidden));
            Check(At("Start") && !window.GuideNext.IsEnabled,"Another tenant starts over");
            Pick("Setup only");
            Next("What goes");
            Check(!Says("Couldn’t be read"),"A preview that can’t be read shows no error");
            Next("What stays");
            Check(Inside<DataGrid>(window.GuideBody).First().Items.Count==3,"The preview can be ticked under What stays");
            window.TickReset("Modernized UX preview",true);
            Check(window.GuideNext.IsEnabled,"A ticked preview goes along");
            window.TickReset("EEID Tools - Customer emails",true);
            Next("Back up");
            Check(Says("Apps that this tool uses for email or Azure jobs aren’t in the file"),"The backup page names what it leaves out");
            Check(!hidden.Allowed.Contains(Graph.AsUser),"Looking at a tenant never asks for the broad permission");
            var stored=window.SaveResetBackupTo(Path.Combine(folder,"hidden.json"));
            Settle(()=>stored.IsCompleted && !window.Working);
            window.ShowStep("Review");
            Type("Type the tenant domain","contosodev.onmicrosoft.com");
            Click("GuideNext");
            Settle(()=>At("Result") && !window.Working);
            Check(!hidden.Modern && hidden.Allowed.Contains(Graph.AsUser) && Says("The modernized UX preview is off."),"The tick asks for the permission and turns the preview off in one go");
            if(drawing)Render("reset-13-preview.png",null,1100,1050);
            Click("GuideExit");
            // The switch on Branding asks first, then shows what Graph says.
            hidden.Modern=true;
            hidden.Allowed.Clear();
            var allowing=window.AllowModern();
            Settle(()=>allowing.IsCompleted && !window.Working);
            Check(window.ModernState==true && Equals(window.ModernSwitch.Content,"Turn off preview…") && window.ModernFeedback.Text.StartsWith("The preview is on"),"After allowing it, the switch knows the state: "+window.ModernFeedback.Text);
            Directory.Delete(folder,true);
        }
        OnWindow(CheckBackup);
        OnWindow(CheckIdentity);
        OnWindow(CheckLargeFiles);
        Click("NavConfig");
        Click("OpenAutomation");
        ((Button)window.FindName("AutomationBack")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        OnWindow(CheckHelpDesk);
        Click("NavOverview");
        Click("Connection");
        Click("OpenSetup");
        window.HelpDeskAccess.IsChecked=true;
        Check(window.Requested.SequenceEqual(["Organization.Read.All"]),"Changing access type clears permission choices");
        Click("SelectTools");
        Check(window.Requested.ToHashSet().SetEquals(new[]{"Organization.Read.All","User.Read.All","User.Create","User.ReadUpdate.All",
            "Application.Read.All","GroupMember.Read.All","GroupMember.ReadWrite.All","EventListener.Read.All","User.ReadBasic.All",
            "IdentityProvider.Read.All","Policy.Read.AuthenticationMethod"}) && !window.RegistrationScript().Contains("$teams+=") && window.RegistrationScript().Contains("$Name='EEID Tools - Help desk'"),
            "Separate Help desk registration excludes administration writes and audit logs");
        if(drawing)Render("account-permissions.png");
        Click("ClearTools");
        ((CheckBox)((StackPanel)((Expander)window.PermissionChoices.Children[0]).Content).Children[0]).IsChecked=true;
        window.OperatorGroup.IsChecked=true;
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"RegisterHelpDesk.ps1"),window.RegistrationScript());
        Click("CloseLogin");
        Click("NavConfig");
        Click("OpenReports");
        Check(Steps()=="Report > Results" && window.SetupTitle.Text=="Reports" && !Offered("Members of a group"),"Reports ask which list you need");
        Pick("People who signed in to an app");
        Click("GuideNext");
        window.ReportId.Text="33333333-3333-3333-3333-333333333333";
        Check(!window.RunReport.IsEnabled && !window.ReportCsv.IsEnabled && Shown("DaysPanel"),"Reports offline export only");
        window.PresentReport(new DirectoryReport(Guid.Empty,Goal.AppSignIns,null,"2026-12-14T12:00:00Z","2026-12-21T12:00:00Z",[
            new ReportRow(Guid.Parse("22222222-2222-2222-2222-222222222222"),"user","Alex Rivera","alex@example.org","",3,"2026-12-19T12:10:20Z")]));
        if (drawing) Render("reports.png");
        window.DaysChoice.SelectedIndex=0;
        Check(!window.ReportCsv.IsEnabled && window.ReportTable.Items.Count==0,"Date changes invalidate report");
        var picker=window.ReportId;
        var firstApp=new DirectoryChoice(Guid.Parse("33333333-3333-3333-3333-333333333333"),"Customer Portal");
        var secondApp=new DirectoryChoice(Guid.Parse("44444444-4444-4444-4444-444444444444"),"Customer Portal");
        picker.Configure(Guid.NewGuid(),LookupKind.Applications);
        picker.Text="portal";
        picker.ShowChoices([firstApp,secondApp,new(Guid.NewGuid(),"Other")]);
        Check(picker.Matches.Items.Count==2 && !Guid.TryParse(picker.Text,out _),"Search text never selects an ambiguous match");
        picker.SelectChoice(secondApp);
        Check(picker.Text==secondApp.Identifier && picker.Entry.Text==secondApp.Name,"Dropdown retains selected ID alongside display name");
        if (drawing) Render("application-picker.png");
        picker.Entry.Text="different";
        Check(picker.Text=="different" && picker.Identifier.Text=="","Editing a name clears stale ID");
        picker.Text="portal";
        picker.ShowChoices([firstApp,secondApp]);
        picker.SelectChoice(secondApp);
        picker.ShowChoices([firstApp]);
        Check(picker.Text=="" && picker.Identifier.Text=="","Refresh drops missing ID without selecting its namesake");
        picker.Configure(Guid.NewGuid(),LookupKind.Applications);
        Check(picker.Text=="" && picker.Matches.Items.Count==0,"Switching tenants clears search and target");
        Click("GuideExit");
        Check(Shown("ConfigCatalog") && !Shown("ReportPage"),"Leaving reports returns to Configuration");
        Click("NavGroups");
        OnWindow(CheckGroupsOffline);
        Click("OpenSmartGroup");
        Check(Shown("GuidePage") && Offered("Birthright access") && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Connect a tenant to continue","Smart groups start with examples and need a tenant");
        Click("GuideExit");
        if(drawing){Render("groups-menu.png");Render("groups-menu-small.png",null,930,700);}
        Click("NavUsers");
        Click("CreateUsers");
        OnWindow(CheckCreateGuide);
        var operations = (ComboBox)window.FindName("Operation");
        Check(!Shown("Operation") && Shown("Apply") && !Shown("FlowPanel"),"Provisioning only creates accounts");
        Click("GuideExit");
        Check(Shown("Home") && Shown("UserCatalog") && !Shown("GuideBar") && !Shown("Workflow") && Shown("WorkflowHeader"),"Leaving setup returns to Users and restores the classic page");
        var exposed = operations.Items.Cast<ChangePreset>().Where(p=>p.Migration.HasValue).Select(p=>ScriptExport.For(p.Migration!.Value)).Append(ScriptExport.For(Goal.Provision)).Append(ScriptExport.For(Goal.TenantDetails)).Append(ScriptExport.For(Goal.ExportConfig)).Append((Tool)window.ConfigSave.Tag).Append((Tool)((Button)window.FindName("UpdateScript")).Tag).Concat(ScriptExport.Tools.Where(t=>t.Input==ScriptInput.Group)).Concat(window.ReportKind.Items.Cast<Tool>());
        Check(exposed.Select(t => t.Id).Order().SequenceEqual(Enum.GetValues<Goal>()), "Every tool has an export entry point");
        Click("NavGroups");
        Click("OpenSmartGroup");
        Inside<Button>(window.GuideBody).Single(b=>b.Content is string text && text.StartsWith("Use the rule editor")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Shown("GroupPage") && Shown("GroupSettingsPanel") && !Shown("GuideBar") && !Shown("GroupCreate") && !Shown("GroupCsv"),"The rule editor opens from the smart group setup");
        // The page is laid out before anyone types in it.
        var editor=(FrameworkElement)window.Content;
        editor.Measure(new Size(1100,800));
        editor.Arrange(new Rect(0,0,1100,800));
        editor.UpdateLayout();
        window.GroupValue.Text="Operations";
        Check(!window.GroupPrune.IsEnabled && !window.GroupApply.IsEnabled,"Unscoped removals and offline writes blocked");
        window.GroupId.Text=Guid.NewGuid().ToString();
        Click("PlanGroups");
        Check(window.GroupBlankText.Text.StartsWith("Rule validated") && !window.GroupApply.IsEnabled,"A rule is checked without a tenant");
        window.GroupScoped.IsChecked=true;
        Check(Shown("GroupCsv") && window.GroupPrune.IsEnabled,"A managed list allows removals");
        window.LoadGroupUsers(new Import(["Email"],[["a@example.org"],["b@example.org"]],new string('A',64)),"members.csv");
        Click("PlanGroups");
        Check(window.GroupTable.Items.Count==2,"The managed list is checked too");
        if(drawing)Render("groups.png");
        Check(window.GroupScript.IsEnabled && Equals(window.GroupScript.Content,"Save as PowerShell…") && Equals(window.GroupApply.ToolTip,"Connect a tenant first."),"Offline, the rule can only be saved as a script, and the other button says why");
        window.GroupApply.IsEnabled=true;
        window.GroupId.Entry.Clear();
        Check(!window.GroupApply.IsEnabled,"Changing the group clears pending approval");
        Click("GroupBack");
        Check(Shown("Home") && Shown("GroupCatalog") && window.GroupId.Text=="" && window.GroupScoped.IsChecked==false,"Leaving the rule editor clears it");
        Click("NavConfig");
        Click("OpenConfig");
        Check(Steps()=="Start" && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Choose an option","Snapshots start with one question");
        if(drawing)Render("snapshots-1.png");
        Pick("Export or back up");
        Check(Steps()=="Start > Export" && window.GuideNeeds.Text=="Connect a tenant to continue","Saving needs a tenant: "+Steps());
        Pick("Compare");
        Check(Steps()=="Start > Backup > Compare with > Contents > Result" && window.GuideNext.IsEnabled,"Files can be compared without a tenant");
        Click("GuideNext");
        Check(!window.GuideNext.IsEnabled && Offered("Choose file…"),"A backup has to be chosen");
        var detailed=ConfigChecks.WithApps(ConfigChecks.Destination,ConfigChecks.Apps);
        window.UseSnapshots(detailed);
        Check(window.GuideNext.IsEnabled && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("2 user flows") && t.Text.Contains("3 apps")),"The chosen snapshot says what is inside");
        if(drawing)Render("snapshots-2.png");
        Inside<Button>(window.GuideBody).First(b=>Equals(b.Content,"See what’s inside")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Shown("SnapshotPanel") && window.SnapshotBody.Text.Contains("onAttributeCollection"),"Inspect raw flow JSON");
        if(drawing)Render("snapshot-inspect.png");
        window.SnapshotParts.SelectedIndex=4;
        Check(Shown("SaveAsset") && window.SnapshotBody.Text.Contains("sha256") && !window.SnapshotBody.Text.Contains("base64"),"Inspect branding file metadata");
        Click("CloseSnapshot");
        Click("GuideNext");
        Check(!window.GuideNext.IsEnabled && !Inside<RadioButton>(window.GuideBody).Single(b=>Named(b)=="The connected tenant").IsEnabled,"The connected tenant is greyed out while offline");
        window.UseSnapshots(detailed,ConfigChecks.Pilot());
        if(drawing)Render("snapshots-3.png");
        Click("GuideNext");
        Pick("Only some parts");
        Check(!Inside<CheckBox>(window.GuideBody).Single(b=>Named(b)=="Apps").IsEnabled && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="Not in both backups"),"Settings missing from one file are greyed out");
        window.UseSnapshots(detailed,ConfigChecks.WithApps(TenantConfig.Parse(detailed.Serialize().Replace("First name","Given name").Replace("Bienvenue","Bonjour")
            .Replace("#112233","#225544")),ConfigChecks.ChangedApps));
        if(drawing)Render("snapshots-4.png");
        Click("GuideNext");
        ConfigChange[] Listed()=>window.ConfigGrid.Items.Cast<ConfigChange>().ToArray();
        Check(Shown("ConfigPage") && !Shown("GuidePage") && !Shown("ConfigSave") && Equals(window.ConfigScript.Content,"Finish") && Shown("ConfigGrid") && !Shown("ConfigBlank"),"Comparing files cannot write");
        Check(window.ComparisonColumn.Visibility==Visibility.Visible && window.ActionColumn.Visibility==Visibility.Collapsed && window.ThenColumn.DisplayIndex<window.NowColumn.DisplayIndex && Listed().All(r=>r.Comparison is "Changed" or "Added" or "Removed"),
            "A comparison reads from then to now and shows only differences");
        var form=Listed().Single(r=>r.Setting=="Customers / onAttributeCollection");
        Check(form.Label=="Customers  ›  Sign-up questions" && form.Now.Contains("inputs 2, label: Given name",StringComparison.OrdinalIgnoreCase) && form.Then.Contains("First name"),"Large settings show what differs in plain words: "+form.Label+" / "+form.Now);
        Check(Listed().Count(r=>r.Area==Areas.Apps)==3 && Listed().All(r=>r.Area!=Areas.Apps || !r.Writable),"App changes are listed and never writable");
        if(drawing){Render("snapshots-compare.png");Render("snapshots-compare-small.png",null,930,700);}
        int few=Listed().Length;
        window.ConfigAll.IsChecked=true;
        window.ConfigAll.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(Listed().Length>few && Listed()[few..].All(r=>r.Comparison=="Same"),"Matching settings can be shown after the differences");
        window.ConfigGrid.SelectedItem=form;
        Click("ShowDifference");
        Check(window.SnapshotBody.Text.Contains("inputs[1].label") && window.SnapshotBody.Text.Contains("First name"),"Snapshot details identify changed input");
        if(drawing)Render("snapshot-diff.png");
        Click("CloseSnapshot");
        Click("ConfigScript");
        Check(!Shown("GuideBar") && !Shown("ConfigPage") && Shown("ConfigCatalog"),"Finishing returns to Configuration");
        Click("NavUsers");
        Check(Shown("UserCatalog") && !Shown("ConfigCatalog"),"User tasks open separately");
        if(drawing)
        {
            Render("manage-users.png");
            Render("manage-users-small.png",null,930,700);
            // Menus open in their own window, so they are drawn on their own.
            // The app gives them their style, and these checks run without one.
            window.AppMore.ContextMenu.Resources.MergedDictionaries.Add(new(){Source=new("pack://application:,,,/EeidTools;component/Shared.xaml")});
            Render("menu-app.png",window.AppMore.ContextMenu,280,280);
        }
        var shellView=(FrameworkElement)window.Content;
        // A hidden window skips the layout between two pages, so start from a clean one.
        shellView.Measure(new Size(1100,800));
        shellView.Arrange(new Rect(0,0,1100,800));
        shellView.UpdateLayout();
        shellView.Measure(new Size(930,700));
        shellView.Arrange(new Rect(0,0,930,700));
        shellView.UpdateLayout();
        Button[] userTasks=[window.CreateUsers,window.UpdateProfiles,window.OpenConversion,window.FindUsers,window.UsernameGuide,window.OpenSwitch,window.MailUsers,window.UndeleteUsers];
        Check(window.HomeScroll.ScrollableHeight==0 && userTasks.All(task=>Descendants<TextBlock>(task).Any(label=>
            label.Text==System.Windows.Automation.AutomationProperties.GetHelpText(task) &&
            label.TextWrapping==TextWrapping.Wrap && label.ActualHeight>10)),"All seven user tasks show their descriptions at minimum size");
        Click("CreateUsers");
        Check(Shown("GuidePage") && window.SetupTitle.Text=="Create users","Create users opens its guided setup");
        Click("GuideExit");
        Click("UpdateProfiles");
        Check(Shown("GuidePage") && window.SetupTitle.Text=="Update users","Update users opens its guided setup");
        OnWindow(CheckUpdateGuide);
        Click("GuideExit");
        window.ReportKind.SelectedItem=ScriptExport.For(Goal.AppSignIns);
        Click("FindUsers");
        Check(Shown("GuidePage") && window.SetupTitle.Text=="Find users" && !window.GuideNext.IsEnabled && Offered("Inspect one user") && Offered("Pull a report"),"Find users first asks for one person or a report");
        if(drawing)Render("find-1.png");
        Pick("Inspect one user");
        Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Connect a tenant to continue" && Steps()=="Start > Find > Details > Review","Inspecting a user needs a tenant");
        Pick("Pull a report");
        Click("GuideNext");
        Pick("Everyone in the tenant");
        if(drawing)Render("find-report.png");
        Click("GuideNext");
        Check(Shown("ReportPage") && window.ReportKind.SelectedItem is Tool{Id:Goal.TenantUsers} && window.ReportScript.IsEnabled,"The report opens inside the setup, ready to save as a script");
        if(drawing)Render("find-results.png");
        Click("ReportPrevious");
        Pick("People who signed in to an app");
        Click("GuideNext");
        Check(window.ReportKind.SelectedItem is Tool{Id:Goal.AppSignIns} && Shown("DaysPanel"),"Another report can be chosen");
        Click("GuideExit");
        Check(!Shown("ReportPage"),"Leaving the setup closes the report");
        Check(Shown("Home") && Shown("UserCatalog"),"Back from a user task returns to Users");
        Click("OpenSwitch");
        Check(Steps()=="Start > People > Check > Done" && window.GuideNeeds.Text=="Choose an option","Turning sign-in on or off is a guided setup");
        if(drawing)Render("switch-1.png");
        Pick("Turn sign-in off");
        Check(window.GuideNeeds.Text=="Connect a tenant to continue","Changing sign-in needs a tenant");
        Click("GuideExit");
        Check(Shown("UserCatalog"),"Leaving returns to Users");
        Click("OpenConversion");
        Check(Shown("GuidePage") && operations.Items.Count==4,"Four sign-in targets");
        OnWindow(CheckConvertGuide);
        operations.SelectedIndex=1;
        Check(Shown("Apply") && !window.Apply.IsEnabled && !Shown("Migration"),"Conversion requires verified identities and flow");
        var flowPicker=window.FlowId;
        var flowA=new DirectoryChoice(Guid.NewGuid(),"Customer signup");
        var flowB=new DirectoryChoice(Guid.NewGuid(),flowA.Name);
        flowPicker.Configure(Guid.NewGuid(),LookupKind.UserFlows);
        flowPicker.Text="sign";
        flowPicker.ShowChoices([flowA,flowB]);
        Check(flowPicker.Matches.Items.Count==2 && flowPicker.Text=="sign","Flow search requires explicit selection");
        flowPicker.SelectChoice(flowB);
        Check(flowPicker.Text==flowB.Identifier && flowPicker.Entry.Text==flowB.Name,"Flow picker resolves duplicate names by ID");
        foreach (var goal in new[]{Goal.ToOtp,Goal.ToPassword})
        {
            var export=ScriptExport.Build(goal,null,new Import(["Email"],[["user@example.org"]],new string('A',64)),
                [0,-1,-1,-1],Guid.Parse(flowPicker.Text));
            Check(export.Contains("$flowId = '"+flowB.Identifier+"'") && !export.Contains(flowB.Name),"Selected flow ID exported for "+goal);
        }
        window.Apply.IsEnabled=true;
        flowPicker.SelectChoice(flowA);
        Check(!window.Apply.IsEnabled && flowPicker.Text==flowA.Identifier,"Changing flow invalidates conversion review");
        flowPicker.Configure(Guid.NewGuid(),LookupKind.UserFlows);
        Check(flowPicker.Text=="" && flowPicker.Matches.Items.Count==0,"Tenant switch clears flow picker");
        flowPicker.Configure(null,LookupKind.UserFlows);
        flowPicker.Text=flowB.Identifier;
        Check(flowPicker.Text==flowB.Identifier,"Offline flow ID entry");
        ((Button)window.FindName("ProvisionBack")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((Button)window.FindName("UpdateProfiles")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.LoadUpdates(new Import(["Email","Display name","Employee ID","City","Department",ProfileFake.Prefix+"Level"],
            [["alex@example.org","Alex Rivera","0012","","Ops","2"]], new string('A',64)), "update-profiles.csv");
        if (drawing) Render("mapping.png");
        ((Button)window.FindName("PreviewUpdates")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (drawing) Render("offline.png");
        Check(MainWindow.Counted("Create",1,"account")=="Create 1 account" && MainWindow.Counted("Update",1200,"person","people")==$"Update {1200:N0} people","Buttons count what they change");
        Check(window.UpdateScript.IsEnabled && Shown("CommitUpdates") && Equals(window.CommitUpdates.Content,"Update people   →") && Equals(window.CommitUpdates.ToolTip,"Connect a tenant first."),"Updating is on the page itself and says what it needs");
        Check(((DataGrid)window.FindName("DiffTable")).Items.Count == 4 && !((Button)window.FindName("CommitUpdates")).IsEnabled,
            "Offline validation shows mapped values and blocks writes");
        Click("UpdatesBack");
        static Graph DirectoryFixture()
        {
            var handler=new Fake();
            var directory=new Graph(new HttpClient(new Graph.Watch(handler)),_=>Task.FromResult("fake"),handler.Tenant);
            Task.Run(()=>directory.VerifyTenant(default)).GetAwaiter().GetResult();
            return directory;
        }
        {
            var narrow=DirectoryFixture();
            window.UseDirectory(narrow);
            Check(narrow.Missing(["User.Create"]).Length==0 && AccessPrompt.GetAccess(window.CreateUsers)==ToolAccess.Full && !Shown("HideUnusable"),"Unknown access is never reported as missing");
            narrow.Learn(["Organization.Read.All","https://graph.microsoft.com/User.Read.All"]);
            Check(narrow.Missing(["User.Read.All","User.Create","User.Create"]).SequenceEqual(["User.Create"]),"Granted scopes match with or without the Graph prefix");
            Click("NavUsers");
            static ToolAccess Mark(Button tool)=>AccessPrompt.GetAccess(tool);
            Check(Mark(window.CreateUsers)==ToolAccess.ReadOnly && window.CreateUsers.ToolTip?.ToString()=="You can look and preview here. To make changes, this app registration also needs the permission User.Create. Open it to ask for access." &&
                Mark(window.FindUsers)==ToolAccess.Missing && Mark(window.OpenSwitch)==ToolAccess.Missing && Mark(window.OpenConversion)==ToolAccess.Missing && !Shown("TaskAccess"),"Tools say what the app registration lacks, and tell a preview from no access");
            Check(window.FindUsers.ToolTip!.ToString()!.Contains("doesn’t have the permission User.ReadBasic.All") && Mark(window.UsernameGuide)==ToolAccess.Full,"Missing access is named in plain words");
            if(drawing)Render("access-cards.png",null,930,700);
            Check(Shown("HideUnusable") && window.HideUnusable.IsChecked==false && !Shown("HiddenTools"),"The hide option appears when something is missing, and starts off");
            CheckHiding(narrow);
            var prompt=window.TaskAccess;
            var once=new List<string[]>();
            void Tap(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("CreateUsers");
            Check(Shown("TaskAccess") && prompt.Missing.SequenceEqual(["User.Create"]) && prompt.Summary.Text.StartsWith("You can preview") &&
                prompt.Grant.Visibility==Visibility.Visible && prompt.Copy.Visibility==Visibility.Collapsed,"Write-only gap still allows a preview");
            if(drawing)Render("access-write.png",null,930,700);
            Click("GuideExit");
            Click("NavGroups");
            Click("OpenMembership");
            Check(prompt.Missing.SequenceEqual(["GroupMember.Read.All","GroupMember.ReadWrite.All"]) && prompt.Summary.Text.Contains("also needs"),"Group task lists read and write access separately");
            Click("GuideExit");
            Click("OpenGroups");
            Check(prompt.Missing.Contains("Group.ReadWrite.All") && !prompt.Missing.Contains("GroupMember.ReadWrite.All"),"Creating groups asks for its own access");
            Click("GuideExit");
            // A smart group asks once, from the page's own button.
            narrow.Request=(scopes,_)=>{once.Add(scopes);return Task.FromResult<IEnumerable<string>>([]);};
            Click("OpenSmartGroup");
            Pick("No MFA set up");
            Check(prompt.Missing.Contains("GroupMember.Read.All") && prompt.Missing.Contains("GroupMember.ReadWrite.All") && prompt.Missing.Contains("Group.ReadWrite.All"),"A smart group lists all it needs at once");
            Click("GuideNext");
            Pick("Create a new group");
            Click("GuideNext");
            Settle(()=>once.Count>0 && !window.Working);
            Check(once.Single() is var full && full.Contains("Group.ReadWrite.All") && full.Contains("GroupMember.ReadWrite.All") && full.Contains(Eeid.Graph.MfaScope) && window.GuideQuestion.Text=="Which group should it fill?" &&
                window.Status.Text.StartsWith("Still missing"),"Creating the group asks for everything in one sign-in, and stops without it");
            Click("GuideExit");
            Click("OpenMembership");
            var asked=new List<string[]>();
            narrow.Request=(scopes,_)=>{asked.Add(scopes);throw new Microsoft.Identity.Client.MsalUiRequiredException("refused","refused");};
            Tap(prompt.Grant);
            Check(asked.Single().SequenceEqual(["GroupMember.Read.All","GroupMember.ReadWrite.All"]) && prompt.Copy.Visibility==Visibility.Visible &&
                prompt.Detail.Text.Contains("not granted") && window.Status.Text.Contains("administrator") && window.DesignPanel.IsEnabled,"Refused access offers a request for an administrator");
            if(drawing)Render("access-refused.png",null,930,700);
            var request=MainWindow.AccessRequest(narrow.Tenant,narrow.ConnectedClient,prompt.Missing);
            Check(request.Contains(narrow.Tenant.Id.ToString()) && request.Contains("- GroupMember.ReadWrite.All") && request.Contains("keep the existing ones") &&
                !request.Contains("User.Read.All"),"Administrator request names only the missing permissions");
            narrow.Request=(_,_)=>Task.FromResult<IEnumerable<string>>(["GroupMember.Read.All"]);
            Tap(prompt.Grant);
            Check(prompt.Missing.SequenceEqual(["GroupMember.ReadWrite.All"]) && window.Status.Text.StartsWith("Still missing"),"Partly granted access keeps the rest visible");
            narrow.Request=(scopes,_)=>Task.FromResult<IEnumerable<string>>(scopes);
            Tap(prompt.Grant);
            Check(!Shown("TaskAccess") && window.Status.Text.StartsWith("Access granted") && Shown("GuidePage") &&
                window.GuideQuestion.Text=="Which group should they join?","Granting access clears the prompt and keeps the task open");
            Click("GuideExit");
            Check(Mark(window.OpenMembership)==ToolAccess.Full && window.OpenMembership.ToolTip==null && Mark(window.OpenGroups)==ToolAccess.ReadOnly && Mark(window.OpenRemoval)==ToolAccess.Full,"Only satisfied tools lose their mark");
            Click("NavUsers");
            Click("OpenSwitch");
            Pick("Turn sign-in off");
            Check(prompt.Missing.Contains("User.EnableDisableAccount.All") && !prompt.Missing.Contains("User.DeleteRestore.All"),"Turning sign-in off asks for its own permission only");
            Click("GuideExit");
            Click("FindUsers");
            Check(!Shown("TaskAccess"),"Nothing is asked for before a choice is made");
            Pick("Inspect one user");
            Check(Shown("TaskAccess") && prompt.Missing.SequenceEqual(["Application.Read.All"]),"Inspecting a user asks only to read");
            Pick("Pull a report");
            Click("GuideNext");
            Pick("Everyone in the tenant");
            Click("GuideNext");
            Check(prompt.Missing.SequenceEqual(["User.ReadBasic.All"]),"Report asks for basic profiles only");
            Tap(prompt.Hide);
            Check(!Shown("TaskAccess"),"Not now hides the prompt");
            window.ReportKind.SelectedItem=ScriptExport.For(Goal.AppSignIns);
            Check(prompt.Missing.SequenceEqual(["AuditLog.Read.All"]),"A different need is still shown");
            Click("GuideExit");
            Click("UpdateProfiles");
            window.LoadUpdates(new Import(["Email","Name"],[["a@example.org","alias"]],new string('B',64)),"names.csv");
            var target=((DockPanel)window.FieldRows.Children[1]).Children.OfType<ComboBox>().First();
            target.SelectedItem="Username";
            Check(prompt.Missing.SequenceEqual(["User.ManageIdentities.All"]),"Username changes ask for identity access");
            target.SelectedIndex=0;
            Check(prompt.Missing.SequenceEqual(["User.ReadUpdate.All"]),"Profile changes ask for profile access");
            Click("UpdatesBack");
            Click("NavConfig");
            Click("OpenConfig");
            Pick("Compare");
            window.UseSnapshots(ConfigChecks.Destination);
            Click("GuideNext");
            Click("GuideNext");
            Pick(window.GuideBody.Children.OfType<Panel>().SelectMany(p=>p.Children.OfType<RadioButton>()).Select(Named).First(n=>n.EndsWith(" now")));
            Click("GuideNext");
            Pick("Only some parts");
            Pick("Company branding");
            Pick("Email codes");
            Check(prompt.Missing.Contains("EventListener.Read.All") && !prompt.Missing.Any(m=>m.Contains("ReadWrite") || m.Contains("Branding")),"Configuration access follows the selected sections");
            Click("GuideExit");
            Check(!Shown("TaskAccess"),"Configuration menu has no page prompt");
            Click("NavUsers");
            Click("Connection");
            Check(!Shown("TaskAccess") && AccessPrompt.GetAccess(window.CreateUsers)==ToolAccess.Full && window.CreateUsers.ToolTip==null && !Shown("HideUnusable"),"Disconnecting clears access marks");
        }
        var firstDirectory=DirectoryFixture();
        window.UseDirectory(firstDirectory);
        Check(Shown("UserCatalog"),"Connecting keeps the current task page");
        Click("NavGuides");
        Click("TenantWizard");
        Check(window.GuideQuestion.Text=="Use your answers for "+firstDirectory.Tenant.Name+"?" && Main()=="Use my answers here" && Other()=="Keep them separate" && Rail()=="DDDDD[O]LLLL",
            "Offline answers are offered to a connected tenant before anything else");
        if(drawing)Render("wizard-offer.png");
        Click("GuideOther");
        Check(Rail()=="[O]LLDLDLLLL" && session.For(Guid.Empty).Begun && !session.For(firstDirectory.Tenant.Id).Begun,"Keeping them separate starts this tenant’s own answers");
        Click("GuideExit");
        Click("NavGuides");
        Click("TenantWizard");
        Check(Rail()=="[O]LLDLDLLLL","The tenant is asked only once");
        session.For(firstDirectory.Tenant.Id).Asked=false;
        Go(1);
        Click("GuideExit");
        Click("NavGuides");
        Click("TenantWizard");
        Click("GuideNext");
        Check(!session.Plans.ContainsKey(Guid.Empty) && session.For(firstDirectory.Tenant.Id) is {Password:true,Real:false,Admins:true} && session.Last==firstDirectory.Tenant.Id &&
            Rail()=="DDDDDD[O]LLL","Using the answers moves them to the tenant and opens the sign-in flow");
        Check(Main()=="Check this tenant" && Other()=="","A tenant that wasn’t read yet is checked first");
        var labFlow=new InventoryItem(Graph.Flows,Guid.NewGuid().ToString(),"Synthetic sign-up","User flow",new(){
            ["Sign-up allowed"]="true",["Identity providers"]=FlowSpec.Password,["Attributes"]="Email address"}){ProviderKeys=[FlowSpec.Password]};
        var codeFlow=labFlow with{Id=Guid.NewGuid().ToString(),Name="Code sign-up",ProviderKeys=[FlowSpec.Otp]};
        window.PresentInventory(new Inventory(firstDirectory.Tenant,DateTimeOffset.UtcNow,[labFlow,codeFlow],[]));
        Go(7);
        Check(Main()=="Create this flow" && Other()=="Check again" && Words().Contains("SignInSignUp-Password") && Words().Contains("Email only"),"The flow is planned from the answers");
        if(drawing)Render("wizard-7.png");
        OnWindow(()=>Click("GuideNext"));
        Settle(()=>Shown("FlowReview"));
        Check(Shown("DesignPanel") && window.FlowCards.Items.Count==1 && Equals(window.FlowCards.Items[0],FlowTemplate.All[1]) && window.CollectNames.IsChecked==false &&
            window.NewFlowName.Text==FlowTemplate.All[1].Name,"Creating the flow starts from the planned template");
        if(drawing)Render("wizard-7-review.png");
        Click("CloseDesign");
        Check(Shown("GuidePage") && Rail()=="DDDDDD[O]LLL" && window.FlowCards.Items.Count==4,"Leaving the template returns to the wizard and restores the gallery");
        OnWindow(()=>Click("GuideNext"));
        Settle(()=>Shown("FlowReview"));
        window.createdFlow=Guid.Parse(labFlow.Id);
        Click("DesignGo");
        Check(Shown("GuidePage") && !Shown("DesignPanel") && Rail()=="DDDDDD[D]OLL" && session.For(firstDirectory.Tenant.Id).Flow==Guid.Parse(labFlow.Id),"A new flow is chosen when returning to the wizard");
        var flowPick=Inside<ComboBox>(window.GuideBody).Single();
        flowPick.SelectedValue=Guid.Parse(codeFlow.Id);
        Check(Rail()=="DDDDDD[O]LLL" && Words().Contains("doesn’t offer email and password"),"A flow that doesn’t match stays open and says why");
        Inside<ComboBox>(window.GuideBody).Single().SelectedValue=Guid.Parse(labFlow.Id);
        Check(Rail()=="DDDDDD[D]OLL" && Main()=="Continue" && session.For(firstDirectory.Tenant.Id).FlowChecked,"A matching flow opens the test app step");
        if(drawing)Render("wizard-7-done.png");
        Click("GuideNext");
        Check(Main()=="Create it with PowerShell" && Other()=="Check again" && Words().Contains("Assignment required"),"The test app can be made with a script or in Entra");
        if(drawing)Render("wizard-8.png");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"TestApp.ps1"),window.TestAppScript());
        var labClient=new InventoryItem(Graph.Apps,Guid.NewGuid().ToString(),"Customer sign-in lab","OIDC",new(){["Enabled"]="true",["Assignment required"]="false",["Audience"]="AzureADMyOrg"}){LabRedirect=true,LabScopes=true};
        labClient.Related.Add(labFlow);labFlow.Related.Add(labClient);
        window.PresentInventory(new Inventory(firstDirectory.Tenant,DateTimeOffset.UtcNow.AddSeconds(-1),[labFlow,codeFlow,labClient],[]));
        Go(7);Go(8);
        Check(Rail()=="DDDDDDD[D]OL" && session.For(firstDirectory.Tenant.Id).App==Guid.Parse(labClient.Id),"The only matching app is chosen and verified");
        if(drawing)Render("wizard-8-done.png");
        Click("GuideNext");
        Check(Main() is "Sign in as a customer" or "Check again" && Words().Contains("inbox you control") || Words().Contains("onmicrosoft.com"),"Trying it explains the test sign-in");
        if(drawing)Render("wizard-9.png");
        if(drawing)foreach(int step in new[]{1,2,3,5,7,8,9}){Go(step);Render($"wizard-small-{step}.png",width:930,height:700);Render($"wizard-laptop-{step}.png",width:1366,height:728);}
        window.RecordTest(new(firstDirectory.Tenant.Id,Guid.Parse(labFlow.Id),Guid.Parse(labClient.Id),Guid.NewGuid(),DateTimeOffset.UtcNow,true,true,false,false));
        Go(9);
        Check(Rail()=="DDDDDDDD[D]O" && Words().Contains("A customer signed in"),"A successful sign-in opens the results");
        Pick("I registered a new customer");
        if(drawing)Render("wizard-9-done.png");
        Go(10);
        Check(Words().Contains("Still open") && Words().Contains("Verified by the app") && Words().Contains("Confirmed by you") && Words().Contains("You put this off for the lab") &&
            Words().Contains("Turn on text messages") && Words().Contains("Turn on authenticator apps") && !Words().Contains("Turn on email codes") && Inside<System.Windows.Documents.Hyperlink>(window.GuideBody).Any(l=>Equals(l.Tag,"setup")) && Main()=="Finish" && Other()=="Save summary","Results separate verified, confirmed and open items");
        if(drawing)Render("wizard-10.png");
        for(int step=6;step<=10;step++){Go(step);Check(!Inside<Button>(window.GuideBody).Any(),"No extra buttons on step "+step);}
        Go(1);
        Check(Words().Contains("Changing this reopens Sign-in flow, Test app and Try it."),"The first answers say which steps they reopen");
        Pick("Email code");
        Check(Rail()=="[D]DDDDDOLLL","Another way to sign in reopens the flow, the app and the test");
        Pick("Email and password");
        Check(Rail()=="[D]DDDDDDDOL","Changing back checks the flow and app again, but the test has to be repeated");
        window.RecordTest(new(firstDirectory.Tenant.Id,Guid.Parse(labFlow.Id),Guid.Parse(labClient.Id),Guid.NewGuid(),DateTimeOffset.UtcNow,true,true,false,false));
        Go(7);
        Click("Connection");
        Check(Rail()=="DDDDDD[D]DDO" && Main()=="Continue" && Other()=="Reconnect" && Shown("GuidePage"),"Disconnecting keeps finished steps and offers to reconnect");
        if(drawing)Render("wizard-offline.png");
        Go(10);
        Check(Words().Contains("The sign-in flow matches your answers"),"Results stay readable without a connection");
        var visitor=DirectoryFixture();
        window.UseDirectory(visitor);
        Check(Rail()=="[O]LLDLDLLLL" && session.For(firstDirectory.Tenant.Id).TestedAt!=null,"Another tenant shows its own progress");
        // A connection that was set up without the permission to create flows.
        visitor.Learn(["Organization.Read.All","Application.Read.All","EventListener.Read.All","User.ReadBasic.All"]);
        var guestPlan=session.For(visitor.Tenant.Id);
        guestPlan.Key=PersonKey.Unsure;
        (guestPlan.Managed,guestPlan.Password,guestPlan.Names,guestPlan.Real,guestPlan.Factor,guestPlan.TwoHolders)=(false,false,true,false,SecondFactor.None,true);
        guestPlan.Admins=guestPlan.Emergency=guestPlan.Recovery=true;
        var usedName=codeFlow with{Name="SignInSignUp-EmailOTP",ProviderKeys=[FlowSpec.Password]};
        window.PresentInventory(new Inventory(visitor.Tenant,DateTimeOffset.UtcNow.AddSeconds(-1),[usedName],[]));
        Go(7);
        Check(Main()=="Create it with PowerShell" && Other()=="Check again" && Words().Contains("SignInSignUp-EmailOTP-2") && Words().Contains("can’t create flows, so a PowerShell script"),
            "Without permission to create flows, step 6 leads with PowerShell and a free name");
        var byHand=Inside<Expander>(window.GuideBody).Single();
        byHand.IsExpanded=true;
        if(drawing)Render("wizard-7-script.png");
        string steps=string.Join("\n",Inside<TextBlock>(((StackPanel)byHand.Content)).Select(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text));
        Check(steps.Contains("New user flow") && steps.Contains("Email one-time passcode") && steps.Contains("Given Name and Surname") && steps.Contains("pick the flow from the list"),"Step 6 has the admin center steps for these answers");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"WizardFlow.ps1"),window.FlowScript());
        window.flowSaved="SignInSignUp-EmailOTP-2";
        Go(7);
        Check(Main()=="Check again" && Other()=="Run the script again" && Words().Contains("Finish the steps in PowerShell"),"After saving the script, checking comes first");
        window.PresentInventory(new Inventory(visitor.Tenant,DateTimeOffset.UtcNow.AddSeconds(-1),[usedName,codeFlow with{Id=Guid.NewGuid().ToString(),Name="SignInSignUp-EmailOTP-2"}],[]));
        Go(7);
        Check(Rail()=="DDDDDD[D]OLL" && Main()=="Continue" && window.flowSaved==null,"The flow made by the script is chosen by itself");
        guestPlan.Managed=true;
        guestPlan.Select(Guid.Empty);
        Go(7);
        byHand=Inside<Expander>(window.GuideBody).Single();
        byHand.IsExpanded=true;
        steps=string.Join("\n",Inside<TextBlock>(((StackPanel)byHand.Content)).Select(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text));
        Check(steps.Contains("The admin center can’t do this") && !steps.Contains("Given Name") && Inside<System.Windows.Documents.Hyperlink>((StackPanel)byHand.Content).Any(l=>l.Tag is string to && to.EndsWith("how-to-disable-sign-up-user-flow")),"The admin center steps say how sign-up is turned off");
        window.UseDirectory(firstDirectory);
        Check(Rail().Replace("[","").Replace("]","")=="DDDDDDDDDO","Returning to the tenant restores its progress");
        Go(1);
        Pick("An administrator");
        var closedFlow=labFlow with{Fields=new(labFlow.Fields){["Sign-up allowed"]="false"}};
        window.PresentInventory(new Inventory(firstDirectory.Tenant,DateTimeOffset.UtcNow.AddSeconds(-1),[closedFlow,labClient],[]));
        Go(9);
        Check(Rail()=="DDDDDDDD[O]L" && Words().Contains("Create a test customer who signs in with an email and password"),"Without sign-up, the test needs an account made beforehand");
        if(drawing)Render("wizard-9-managed.png");
        Follow("users");
        Check(Shown("GuidePage") && !Shown("GuideRail") && !Shown("GuideCount") && !Shown("GuideOther") && Shown("GuideSteps") && Equals(window.GuideExit.Content,"Exit setup") && window.SetupTitle.Text!="New tenant wizard",
            "Creating the test customer opens the usual setup");
        if(drawing)Render("wizard-9-create.png");
        Click("GuideExit");
        Check(Shown("ResumeLearning") && !Shown("NavGuides") && !Shown("GuidePage"),"Leaving that setup offers a way back to the wizard");
        if(drawing)Render("wizard-away.png");
        Click("ResumeLearning");
        Check(Rail()=="DDDDDDDD[O]L" && Shown("GuidePage"),"The way back opens the same step");
        Click("GuideExit");
        Check(Shown("NavGuides") && !Shown("ResumeLearning") && !Shown("GuidePage"),"Leaving the wizard returns to the menu while connected");
        Click("NavUsers");
        Click("UpdateProfiles");
        Click("UpdatesBack");
        Click("NavGuides");
        Click("NavOverview");
        Check(Shown("Dashboard") && Shown("SwitchTenant") && window.TenantId.Text==firstDirectory.Tenant.Id.ToString(),"Moving between guides and tasks retains the verified connection");
        window.UseDirectory(firstDirectory);
        Click("NavConfig");
        Click("OpenConfig");
        Click("GuideExit");
        Click("NavGroups");
        Click("OpenGroups");
        Click("GuideExit");
        Check(Shown("SwitchTenant") && window.TenantId.Text==firstDirectory.Tenant.Id.ToString() &&
            Equals(window.Connection.Content,"Disconnect"),"Toolbox retains verified tenant across tools");
        Click("SwitchTenant");
        Check(Shown("SwitchNotice") && window.LoginTitle.Text=="Switch tenant","Switch shows current tenant");
        Click("DialogBack");
        Check(!Shown("Login") && window.TenantId.Text==firstDirectory.Tenant.Id.ToString(),"Cancel switch preserves connection");
        window.GroupId.Text=Guid.NewGuid().ToString();
        window.GroupApply.IsEnabled=true;
        var secondDirectory=DirectoryFixture();
        window.UseDirectory(secondDirectory);
        var folder=window.Scripts.Folder(secondDirectory.Tenant);
        var reassigned=secondDirectory.Tenant with{Id=Guid.NewGuid()};
        Check(Directory.Exists(folder) && window.FilesScripts.ToolTip?.ToString()==folder &&
            folder.Contains(secondDirectory.Tenant.Issuer,StringComparison.OrdinalIgnoreCase) &&
            window.Scripts.CanSave(Path.Combine(folder,"tool.ps1"),secondDirectory.Tenant) &&
            !window.Scripts.CanSave(Path.Combine(folder,"tool.ps1"),reassigned) &&
            !window.Scripts.CanSave(Path.Combine(folder,"tool.ps1"),null) &&
            !window.Scripts.Folder(reassigned with{Issuer=@"..\escape"}).Contains("escape"),
            "Tenant script folder isolates domains, tenant IDs and offline scripts");
        List<string> openedFiles=[];
        Files.Opening=path=>{openedFiles.Add(path);return true;};
        Click("FilesButton");
        Check(window.FilesButton.ContextMenu.IsOpen && window.FilesLog.IsEnabled && Equals(window.FilesScripts.Header,"Open this tenant’s scripts folder"),"Files opens a menu");
        window.FilesButton.ContextMenu.IsOpen=false;
        Click("FilesLog");Click("FilesScripts");Click("FilesFolder");
        Check(openedFiles.SequenceEqual([Log.Current,folder,window.Scripts.Root]) && File.Exists(openedFiles[0]),"The menu opens the log, the scripts and the app folder");
        Files.Opening=_=>false;
        Click("FilesLog");
        Check(window.Status.Text.StartsWith("The log couldn’t be opened"),"A log that can’t be opened says where to look");
        Files.Opening=null;
        Check(window.TenantId.Text==secondDirectory.Tenant.Id.ToString() && window.GroupId.Text=="" && !window.GroupApply.IsEnabled,
            "Successful switch clears old directory targets and approvals");
        if (drawing) Render("tenant-session.png");
        var confirmation=window.ConfirmationDialog(secondDirectory.Tenant,"Apply group changes?","Apply changes",
            "3 security groups\nAssigned membership • No email • Blocked rows are skipped\n\nCreate 3   •   Blocked 0");
        static (Button Accept,StackPanel Panel,TextBox Domain,CheckBox[] Risks) Parts(Window dialog,string action)
        {
            var layout=(DockPanel)((Border)dialog.Content).Child;
            var panel=(StackPanel)layout.Children.OfType<ScrollViewer>().Single().Content;
            var accept=layout.Children.OfType<DockPanel>().Single().Children.OfType<Button>().Single(b=>b.Content.ToString()==action);
            return (accept,panel,Inside<TextBox>(panel).Single(),panel.Children.OfType<Border>()
                .Select(b=>b.Child).OfType<StackPanel>().SelectMany(s=>s.Children.OfType<CheckBox>()).ToArray());
        }
        var (confirm,_,field,_)=Parts(confirmation,"Apply changes");
        Check(!confirm.IsEnabled && confirm.Style==window.Resources[typeof(Button)] && field.Style==window.Resources[typeof(TextBox)],
            "Shared confirmation uses styled controls and starts disabled");
        field.Text=secondDirectory.Tenant.Issuer;
        Check(confirm.IsEnabled,"Correct tenant unlocks confirmation");
        if (drawing)
        {
            Render("confirmation.png",(FrameworkElement)confirmation.Content,560,420);
        }
        confirmation.Close();
        foreach(var (domain,typed,ok) in new[]{("contoso.onmicrosoft.com","contoso",true),("contoso.onmicrosoft.com"," Contoso ",true),("contoso.onmicrosoft.com","contoso.onmicrosoft.com",true),("contoso.onmicrosoft.com","contoso.com",false),
            ("contoso.onmicrosoft.com","",false),("contoso.onmicrosoft.com","onmicrosoft.com",false),("contoso.com","contoso",false),("contoso.com","contoso.com",true),("contoso.onmicrosoft.us","contoso",true),("fake-onmicrosoft.com","fake-",false)})
            Check(TenantDomain.Matches(typed,domain)==ok,$"“{typed}” for {domain} is {(ok?"accepted":"refused")}");
        var brief=window.ConfirmationDialog(new(Guid.NewGuid(),"Contoso Customers","contoso.onmicrosoft.com"),"Create 2 accounts?","Create 2 accounts","Email and password   2");
        var short_=Parts(brief,"Create 2 accounts");
        Check(Inside<TextBlock>(short_.Panel).Any(t=>t.Text==".onmicrosoft.com") && Inside<TextBlock>(short_.Panel).Any(t=>t.Text=="Type contoso to confirm") && short_.Accept.IsDefault,"The ending of a Microsoft domain is already filled in");
        if(drawing)Render("confirmation-short.png",(FrameworkElement)brief.Content,560,420);
        short_.Domain.Text="contoso.onmicrosoft.com";
        Check(short_.Domain.Text=="contoso" && short_.Accept.IsEnabled,"Pasting the whole domain works");
        short_.Domain.Text="contos";
        Check(!short_.Accept.IsEnabled,"Part of the name is not enough");
        brief.Close();
        Person Someone(string kind)=>new(1,"a@example.org","A",null,null,kind);
        Result[] mixed=[new(Someone("Password"),"Ready",""),new(Someone("EmailOTP"),"Ready",""),new(Someone("EmailOTP"),"Existing","")];
        var review=MainWindow.ProvisionReview(mixed,"Recovery hint");
        Check(review.Risks.Length==1 && review.Risks[0].Contains("Forgot password") && review.Message.Contains("1 skipped") && review.Message.Contains("Recovery hint") &&
            MainWindow.ProvisionReview([mixed[1]],"").Risks.Length==0 && MainWindow.ProvisionReview([mixed[2]],"").Risks.Length==0,"Only password accounts need a tested reset");
        Person named=Someone("Password") with{Username="dana_7"};
        Check(MainWindow.ProvisionReview([new(named,"Ready","")],"",namesUnknown:true).Risks.Length==2 && MainWindow.ProvisionReview([new(named,"Ready","")],"").Risks.Length==1 && MainWindow.ProvisionReview(mixed,"",namesUnknown:true).Risks.Length==1,"An unchecked username setting needs its own check, only when there are usernames");
        string[] risks=[..review.Risks,"Another risk"];
        var single=window.ConfirmationDialog(secondDirectory.Tenant,"Create 2 accounts?","Create 2 accounts",review.Message,risks);
        var parts=Parts(single,"Create 2 accounts");
        parts.Domain.Text=secondDirectory.Tenant.Issuer;
        Check(!parts.Accept.IsEnabled && parts.Risks.Length==risks.Length,"Domain alone cannot approve");
        foreach(var risk in parts.Risks.Skip(1))risk.IsChecked=true;
        Check(!parts.Accept.IsEnabled,"Every risk needs its own check");
        foreach(var risk in parts.Risks)risk.IsChecked=true;
        Check(parts.Accept.IsEnabled,"One screen approves the run");
        parts.Domain.Text="other.example";
        Check(!parts.Accept.IsEnabled,"Wrong tenant blocks the run");
        if(drawing)Render("confirmation-risks.png",(FrameworkElement)single.Content,560,600);
        single.Close();
        Click("Connection");
        Check(!Shown("SwitchTenant") && !window.RunReport.IsEnabled,"Disconnect ends session");
        Task.Run(()=>AccessChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>CustomerFileChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>SmartChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>PeopleChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>SwitchChecks.Run(Check)).GetAwaiter().GetResult();
        Task.Run(()=>MfaChecks.Run(Check)).GetAwaiter().GetResult();
        var (directoryGraph,inventory)=Task.Run(()=>InventoryChecks.Run(Check)).GetAwaiter().GetResult();
        var help=new RequirementsGuide(window,null,null);
        help.Measure(new Size(716,640));
        help.Arrange(new Rect(0,0,716,640));
        help.UpdateLayout();
        Check(help.Pages.SelectedIndex==0 && help.ReviewTab.Visibility==Visibility.Collapsed &&
            help.Methods.Items.Count==3,"Offline sign-in guide opens on methods without a policy request");
        for(int page=0;page<3;page++)
        {
            help.Pages.SelectedIndex=page;
            help.UpdateLayout();
            if(drawing)Render($"requirements-{page}.png",help,716,640);
            Check(help.Pages.Template.FindName("PageScroll",help.Pages) is ScrollViewer viewer && viewer.ScrollableHeight==0,
                "Sign-in guide fits without scrolling "+page);
            Check(help.Docs.Content.ToString()!.Contains("Passkey")== (page==1),"Learn link follows sign-in topic "+page);
        }
        Check(help.Pages.Items.Cast<TabItem>().Where(t=>t.Visibility==Visibility.Visible).Select(t=>t.Header).SequenceEqual(["Sign-in methods","Test MFA"]) &&
            help.PasskeyNote.Visibility==Visibility.Visible,"Passkeys are a note, not a tab");
        var passkeys=new RequirementsGuide(window,null,null,passkeys:true);
        // The window is as tall as its content.
        passkeys.Measure(new Size(716,double.PositiveInfinity));
        int natural=(int)Math.Ceiling(passkeys.DesiredSize.Height);
        passkeys.Arrange(new Rect(0,0,716,natural));
        passkeys.UpdateLayout();
        if(drawing)Render("requirements-passkeys.png",passkeys,716,natural);
        Check(passkeys.Pages.SelectedIndex==1 && passkeys.Passkeys.Items.Count==4 && passkeys.Docs.Content.ToString()!.Contains("Passkey") &&
            passkeys.GuideTitle.Text.Contains("Passkeys") && passkeys.Pages.Items.Cast<TabItem>().All(t=>t.Visibility==Visibility.Collapsed),
            "The passkey pop-up shows only the passkey page");
        Check(passkeys.Pages.Template.FindName("PageScroll",passkeys.Pages) is ScrollViewer {ScrollableHeight:0} && natural<640,"The passkey pop-up fits without scrolling");
        Check(passkeys.Ready.Visibility==Visibility.Visible && help.Ready.Visibility==Visibility.Collapsed,"The passkey pop-up leads to the ready-made portal");
        foreach(var app in new[]{Companion.Portal,Companion.Tester})
        {
            var about=new RequirementsGuide(window,app);
            about.Measure(new Size(716,double.PositiveInfinity));
            int tall=(int)Math.Ceiling(about.DesiredSize.Height);
            about.Arrange(new Rect(0,0,716,tall));
            about.UpdateLayout();
            if(drawing)Render("companion-"+app.Repository+".png",about,716,tall);
            Check(about.GuideTitle.Text==app.Name && about.Passkeys.Items.Count==4 && Equals(about.Docs.Content,"Open on GitHub  ↗") && about.Ready.Visibility==Visibility.Collapsed && tall<640 &&
                app.Url.StartsWith("https://github.com/patience0io/eeid-tools-") && about.Pages.Items.Cast<TabItem>().All(t=>t.Visibility==Visibility.Collapsed),"One window explains "+app.Name+" "+tall);
        }
        var aliasGuide=new RequirementsGuide(window,directoryGraph,null,username:true);
        aliasGuide.Measure(new Size(716,640));
        aliasGuide.Arrange(new Rect(0,0,716,640));
        for(int page=0;page<3;page++)
        {
            aliasGuide.Pages.SelectedIndex=page;
            aliasGuide.UpdateLayout();
            if(drawing)Render($"username-{page}.png",aliasGuide,716,640);
            Check(aliasGuide.Pages.Template.FindName("PageScroll",aliasGuide.Pages) is ScrollViewer viewer && viewer.ScrollableHeight==0,
                "Username setup fits without scrolling "+page);
        }
        var domainGuide=window.NewDomainGuide();
        domainGuide.Measure(new Size(760,730));
        domainGuide.Arrange(new Rect(0,0,760,730));
        Check(domainGuide.Pages.Items.Cast<TabItem>().Count(t=>t.IsEnabled)==1 && !domainGuide.Next.IsEnabled,"Domain guide starts with the hostname");
        domainGuide.Host.Text="login.contoso.com";domainGuide.Subdomain.Text="contoso";domainGuide.TenantId.Text=resource.ToString();
        Check(domainGuide.Pages.Items.Cast<TabItem>().All(t=>t.IsEnabled) && domainGuide.Commands.Items.Count==4 && domainGuide.Records.Items.Count==4,"A valid hostname opens every step");
        for(int page=0;page<5;page++)
        {
            domainGuide.Pages.SelectedIndex=page;
            domainGuide.UpdateLayout();
            if(drawing)Render($"domain-{page}.png",domainGuide,760,730);
            Check(domainGuide.Pages.Template.FindName("PageScroll",domainGuide.Pages) is ScrollViewer viewer && viewer.ScrollableHeight==0,
                "Domain guide fits without scrolling "+page+" "+((ScrollViewer)domainGuide.Pages.Template.FindName("PageScroll",domainGuide.Pages)).ScrollableHeight);
        }
        var connectedGuide=new RequirementsGuide(window,directoryGraph,resource);
        Check(connectedGuide.Pages.SelectedItem==connectedGuide.ReviewTab && connectedGuide.Target.Text.Contains(resource.ToString()) &&
            connectedGuide.Policies.Items.Count==0,"App policy review identifies the target before requesting access");
        if(drawing)Render("requirements-before.png",connectedGuide,716,640);
        connectedGuide.Present(new([new("Email OTP","enabled for all"),new("SMS","unverified"),new("Microsoft Authenticator","codes not allowed"),new("Other authenticator apps","enabled · check targeting"),new("Passkeys (FIDO2)","disabled")],
            [Graph.DescribePolicy(grantPolicy,resource)!],false));
        Check(connectedGuide.Policies.Items.Count==1 && connectedGuide.PolicySummary.Text.Contains("Incomplete"),
            "Partial evidence is distinct from an empty policy result");
        connectedGuide.Measure(new Size(716,640));
        connectedGuide.Arrange(new Rect(0,0,716,640));
        connectedGuide.UpdateLayout();
        var policyDetails=Descendants<Expander>(connectedGuide.Policies).Single();
        Check(!policyDetails.IsExpanded,"Policy details start collapsed");
        policyDetails.IsExpanded=true;
        if(drawing)Render("requirements-after.png",connectedGuide,716,640);
        connectedGuide.Present(new([],[],true));
        Check(connectedGuide.PolicySummary.Text.StartsWith("No MFA") && connectedGuide.Policies.Items.Count==0 && connectedGuide.DefaultsRow.Content is DockPanel unread && Named(unread)=="Security defaults, Not checked",
            "Empty policy result clears previous evidence");
        window.UseDirectory(directoryGraph);
        window.PresentInventory(inventory);
        Click("NavOverview");
        Check(Shown("Dashboard") && window.Metrics.Items.Count==6 && Shown("MoreActions") && !Shown("OpenSnapshots"),"Overview keeps six counts and one More menu");
        CheckAttention();
        OnWindow(CheckSmartGuide);
        OnWindow(CheckPersonGuide);
        OnWindow(CheckOneOrMany);
        OnWindow(CheckUsernames);
        OnWindow(CheckMfaGuide);
        OnWindow(CheckShells);
        OnWindow(CheckWaiting);
        window.UseDirectory(directoryGraph);
        window.PresentInventory(inventory);
        var memberLevel=new InventoryItem(Graph.Attributes,ProfileFake.Prefix+"Level","Level","Integer",new());
        var attrInventory=inventory with{Items=[..inventory.Items,memberLevel]};
        window.PresentInventory(attrInventory);
        Click("NavGroups");
        window.StartRule();
        window.GroupField.SelectedItem="Custom · Level";
        window.UpdateLayout();
        Check(Equals(window.GroupType.SelectedItem,"Integer") && !window.GroupType.IsEnabled,
            "Group field uses the discovered custom attribute type");
        if(drawing)Render("custom-group.png",null,930,700);
        Click("GroupBack");
        window.UseDirectory(directoryGraph,help:true);
        window.PresentInventory(attrInventory);
        Click("NavApplications");
        window.InventorySearch.Text="Customer portal";
        Check(!Shown("OpenSnapshots") && Shown("AppAccess"),
            "Account app access has no migration, inventory export or client setup");
        Click("FindAssignments");
        Check(Shown("AssignmentControls") && window.AssignedGroups.Items.Count==1,"Account app access finds assigned groups");
        if(drawing)Render("app-access.png",null,930,700);
        Click("RemoveAssigned");
        Check(Shown("GuidePage") && window.GuideQuestion.Text=="Who should be removed?" && Steps()=="Groups > People > Check > Done" && !window.GuideNext.IsEnabled,"App access passes the exact group to a reviewed removal");
        Click("GuideBack");
        Check(Inside<Button>(window.GuideBody).Any(b=>Named(b).StartsWith("Take off the list ")) && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.StartsWith("Opened from Customer portal")),"The group from the app is already chosen");
        Click("GuideExit");
        Click("NavUsers");
        Click("UpdateProfiles");
        window.LoadUpdates(new Import(["Email","Tier"],[["alex@example.org","2"]],new string('A',64)),"loyalty.csv");
        var choice=((DockPanel)window.FieldRows.Children[1]).Children.OfType<ComboBox>().First();
        choice.SelectedItem="Custom · Level";
        Check(window.CurrentMap().Fields.Single()==new UpdateField(1,memberLevel.Id,"Integer"),
            "Friendly custom mapping resolves the full Graph name and type");
        if(drawing)Render("custom-update.png",null,930,700);
        window.UseDirectory(firstDirectory);
        Check(!window.GroupField.Items.Contains("Custom · Level") && window.CurrentMap().Fields.Length==0 &&
            !choice.Items.Contains("Custom · Level"),"Tenant switch clears custom attributes and existing custom mappings");
        Click("UpdatesBack");
        window.UseDirectory(directoryGraph);
        window.PresentInventory(inventory);
        Click("NavOverview");
        if(drawing){Render("overview.png",null,1100,880);Render("overview-small.png",null,930,700);}
        Click("NavApplications");
        Check(window.InventoryList.Items.Count==3 && Filter("Owner","Microsoft").IsEnabled && FilterCount("Owner","Microsoft")==2,"Microsoft applications hidden and counted");
        window.InventorySearch.Text="Customer portal";
        Check(Shown("ManageAccess") && window.ManageAccess.IsEnabled,"IAM can manage live application access");
        Click("ManageAccess");
        Check(Shown("AccessDialog") && window.AccessCurrent.Text.Contains("Groups  1") && window.AccessRoles.Items.Count==1,
            "Access guide reads assignment mode, existing groups and app roles");
        if(drawing)Render("manage-access.png",null,930,700);
        Click("AccessToggle");
        Check(Shown("AccessPreview") && window.AccessDiff.Text.Contains("Require assignment"),"Restriction requires an explicit preview");
        if(drawing)Render("access-preview.png");
        Click("EditAccess");
        Click("AccessAttributes");
        Click("AccessRule");
        Check(Shown("GroupPage") && Shown("GroupSettingsPanel") && window.GroupId.Text==directoryGraph.Tenant.Id.ToString() &&
            window.GroupPrune.IsChecked==false,"App rule opens the selected group with pruning off");
        Click("GroupBack");
        Check(Shown("AccessDialog") && window.AccessApp.Text=="Customer portal","Return to the original app after membership review");
        Click("AccessCreate");
        Check(Shown("GuidePage") && window.GuideQuestion.Text=="What do you want to create?" && Offered("One group") && Offered("Several groups"),"Manage access opens the setup for a new group");
        Click("GuideExit");
        Check(Shown("AccessDialog"),"Leaving returns to the app");
        Click("CloseAccess");
        // The switch for the whole app opens at its review.
        var portal=(InventoryItem)window.InventoryList.SelectedItem;
        Check(Shown("AppPower") && window.AppPower.IsEnabled && Equals(window.AppPower.Header,"Turn off sign-in…") && !Shown("PowerStrip"),"A working app can have its sign-in turned off from its menu");
        window.AppPower.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(Shown("AccessPreview") && !Shown("AccessEditor") && window.AccessDiff.Text.StartsWith("Sign-in on → Sign-in off") && Equals(window.ApplyAccess.Content,"Turn off sign-in   →") && Equals(window.EditAccess.Content,"Cancel"),
            "Turning sign-in off opens at its review");
        Check(Shown("AccessRisk") && window.AccessRiskText.Text.Contains("without a signed-in user"),"An app with its own access gets a warning before it is turned off");
        if(drawing)Render("app-turn-off.png",null,1100,760);
        Click("EditAccess");
        Check(!Shown("AccessDialog") && window.Shell.IsEnabled,"Cancel goes straight back to the app");
        portal.Fields["Enabled"]="false";
        window.PresentInventory(inventory);
        window.InventorySearch.Text="Customer portal";
        Check(Shown("PowerStrip") && Chip(window.PowerChip)=="Off" && window.PowerSummary.Text.StartsWith("Nobody can sign in") && Equals(window.AppPower.Header,"Turn on sign-in…") && Equals(window.TurnOn.Content,"Turn on sign-in"),
            "An app that is off says so first and can be turned on there");
        if(drawing)Render("app-off.png",null,1100,760);
        portal.Fields["Deactivated"]="true";
        window.PresentInventory(inventory);
        window.InventorySearch.Text="Customer portal";
        Check(Chip(window.PowerChip)=="Deactivated" && FilterCount("Status","Deactivated")==1,"A deactivated registration is told apart from sign-in being off");
        portal.Fields.Remove("Deactivated");
        portal.Fields["Enabled"]="true";
        window.PresentInventory(inventory);
        window.InventorySearch.Clear();
        var testApp=new InventoryItem(Graph.Apps,Guid.NewGuid().ToString(),Companion.Validation+"Demo","OIDC",new());
        window.PresentInventory(inventory with{Items=[..inventory.Items,testApp]});
        Check(window.InventoryList.Items.Count==4 && FilterCount("Owner","EEID Tools")==1,"EEID test clients visible by default");
        PickFilter("Owner","EEID Tools");
        Check(window.InventoryList.Items.Count==1,"EEID validation client can be shown on its own");
        window.PresentInventory(inventory);
        window.ShowApps(("Owner","Microsoft"));
        window.InventorySearch.Text="AAD App Management";
        Check(window.InventoryList.Items.Count==1 && !Shown("TestSignIn"),"First-party inspection only");
        window.ShowApps();
        CheckFilters();
        window.InventorySearch.Text="Legacy SSO";
        Click("TestSignIn");
        string[] Ways()=>window.SignInWays.Children.OfType<RadioButton>().Select(Named).ToArray();
        void Way(string name)=>window.SignInWays.Children.OfType<RadioButton>().Single(w=>Named(w)==name).IsChecked=true;
        string SignInPage()=>window.signInSteps.Current.Name;
        string TestPage()=>window.testSteps.Current.Name;
        Check(SignInPage()=="What to see" && window.signInSteps.Names.SequenceEqual(["What to see","Sign in"]) && Shown("SignInWayPage") && !Shown("SignInOpenPage") && Shown("SignInNext") && !Shown("PrivateSignIn") && !Shown("SignInBack"),"A sign-in test asks one thing at a time, and skips a question with one answer");
        Click("SignInNext");
        Check(SignInPage()=="Sign in" && Shown("SignInOpenPage") && !Shown("SignInWayPage") && Shown("PrivateSignIn") && Shown("CopySignIn") && !Shown("SignInNext") && Shown("SignInBack"),"The last page has the buttons that open the sign-in");
        Check(Shown("SignInDialog") && !window.Shell.IsEnabled && window.SignInEndpoint.Text.StartsWith("https://myapps.microsoft.com/") &&
            window.SignInReturn.Text.Contains("/acs") && window.SignInClient.Text.StartsWith("SAML app"),"SAML sign-in dialog shows tenant shortcut and reply");
        if(drawing)Render("sign-in-saml.png",null,930,700);
        Click("CloseSignIn");
        window.InventorySearch.Text="Customer portal";
        Check(window.InventoryList.Items.Count==1 && Shown("AppReport") && Shown("AppCard") && !Shown("RecordPanel"),"Inventory search opens application details");
        OnWindow(CheckAppCard);
        if(drawing)Render("applications.png",null,1100,960);
        Click("TestSignIn");
        Check(Shown("SignInDialog") && window.SignInFlow.Text.Contains("Customer sign-up") && window.SignInReturn.Text.Contains("https://portal.example.org/signin") &&
            window.SignInTenant.Text.Contains(directoryGraph.Tenant.Id.ToString()) && window.SignInClient.Text.StartsWith("OIDC app"),"OIDC sign-in dialog shows flow and token destination");
        Check(Ways().SequenceEqual(["Only the sign-in pages","Every claim"]) && window.signInSteps.Names.SequenceEqual(["What to see","Where it ends","Sign in"]) && window.SignInRoutes.Items.Count==3,"An app's own test offers the quick look first, and asks where it can end");
        if(drawing)Render("sign-in-oidc.png",null,930,700);
        Click("SignInNext");
        Check(SignInPage()=="Where it ends" && Shown("SignInEnds") && !Shown("SignInWayPage") && Shown("SignInBack"),"The next page asks only where the sign-in ends");
        if(drawing)Render("sign-in-ends.png",null,930,700);
        Click("SignInNext");
        Check(SignInPage()=="Sign in" && Shown("SignInThemeRow") && window.SignInTheme.Text!="" && Shown("PrivateSignIn"),"The last page sums up the theme and the addresses");
        if(drawing)Render("sign-in-ready.png");
        Click("SignInBack");
        window.SignInRoutes.SelectedIndex=1;
        Check(window.SignInReturn.Text.Contains("localhost") && window.SignInNote.Text.Contains("as a customer sees them"),"Sign-in preview updates when choosing a redirect");
        window.SignInRoutes.SelectedIndex=2;
        Check(window.SignInRoutes.SelectedItem.ToString()!.StartsWith("https://localhost") && !Shown("SetUpSignIn"),"Without a preview app, the blank page is offered as something to set up");
        Click("SignInNext");
        Check(Shown("SetUpSignIn") && !Shown("PrivateSignIn") && !Shown("SignInTarget") && window.SignInQuestion.Text=="This needs a test app first","The last page offers the setup instead of a link that can't work");
        if(drawing)Render("sign-in-setup.png",null,930,760);
        Click("SetUpSignIn");
        Check(!Shown("SignInDialog") && Shown("PagesSetup") && TestPage()=="Preview app" && window.TestPages.IsChecked==true && window.TestFlow.SelectedItem is InventoryItem{Name:"Customer sign-up"},"Setting up the preview keeps the app's user flow");
        Click("DesignBack");
        Check(TestPage()=="What to see" && Shown("DesignPanel") && Equals(window.DesignBack.Content,"Close"),"Back passes over what is already known, and the first page closes");
        Click("DesignBack");
        Check(!Shown("DesignPanel") && window.Shell.IsEnabled,"Closing from the first page returns to the app");
        Click("TestSignIn");
        Way("Every claim");
        Click("SignInNext");
        Check(Shown("SetUpSignIn") && !Shown("SignInEnds") && window.SignInNote.Text.Contains("SSO Test App"),"The full test explains that it uses another app");
        Click("SetUpSignIn");
        Check(TestPage()=="Where it runs" && window.TestFull.IsChecked==true && window.TestFlow.SelectedItem!=null,"The full test opens its setup with the same user flow");
        Click("CloseDesign");
        Click("TestSignIn");
        Click("CloseSignIn");
        Check(!Shown("SignInDialog") && window.Shell.IsEnabled && window.SignInRoutes.Items.Count==0 && window.SignInWays.Children.Count==0,"Closing sign-in clears destinations");
        OnWindow(CheckExport);
        Click("AppReport");
        Check(Shown("ReportPage") && Guid.TryParse(window.ReportId.Text,out _),"Inventory opens app sign-in report");
        Click("GuideExit");
        Check(Shown("Workbench"),"Leaving the report returns to Apps");
        window.UseDirectory(firstDirectory);
        window.PresentInventory(inventory with {Tenant=firstDirectory.Tenant,Items=inventory.In(Graph.Apps).Where(a=>a.FirstParty).ToArray()});
        Check(window.InventoryList.Items.Count==0 && window.ExplorerNote.Text.Contains("Microsoft first-party"),"All-Microsoft inventory explains empty application list");
        if(drawing)Render("app-microsoft.png",null,930,700);
        Click("RevealMicrosoft");
        Check(window.InventoryList.Items.Count==2 && !Shown("MicrosoftOnly"),"Reveal Microsoft apps remains read-only");
        window.UseDirectory(directoryGraph);
        window.PresentInventory(inventory);
        Click("NavApplications");
        Click("TestApps");
        Check(window.TestPages.IsChecked==true && TestPage()=="What to see" && Shown("TestKindPage") && !Shown("TestFlowPage") && !Shown("TestPreviewPage") && !Shown("DesignSave") && window.testSteps.Names.SequenceEqual(["What to see","User flow","Preview app","Theme","Sign in"]),"A test starts with one question, and lists the pages that follow");
        if(drawing)Render("test-kind.png",null,1100,760);
        // Two flows: now there is something to choose.
        var second=new InventoryItem(Graph.Flows,Guid.NewGuid().ToString(),"Second flow","User flow",new());
        window.PresentInventory(inventory with{Items=[..inventory.Items,second]});
        Click("CloseDesign");
        Click("TestApps");
        Click("DesignGo");
        Check(TestPage()=="User flow" && !window.DesignGo.IsEnabled && window.TestFlow.Items.Count==2 && window.TestFlow.SelectedItem==null,"With several user flows, one has to be chosen");
        window.TestFlow.SelectedIndex=1;
        Check(window.DesignGo.IsEnabled && TestPage()=="User flow","Choosing a flow stays on the page until Continue");
        if(drawing)Render("test-flow.png",null,1100,760);
        window.TestFlow.SelectedIndex=-1;
        Check(!window.DesignGo.IsEnabled,"Without a flow there is no next page");
        Click("CloseDesign");
        window.PresentInventory(inventory);
        Click("TestApps");
        Click("DesignGo");
        Check(TestPage()=="Preview app" && !window.TestSteps.Children.OfType<Button>().Skip(3).Any(b=>b.IsEnabled),"The only user flow isn't asked for, and later pages stay closed until the preview app exists");
        Check(Shown("PagesSetup") && !Shown("PagesReady") && window.DesignGo.IsEnabled && window.ValidationName.Text==Companion.Pages+"Customer sign-up","Without a preview app, the page offers to set one up");
        var previewScript=window.PagesScript();
        Check(previewScript.Contains("$kind='web'") && previewScript.Contains("$redirect='https://localhost'") && previewScript.Contains("$wanted=@('openid','profile')") && !previewScript.Contains("__"),"The preview app only gets a web address where nothing runs");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"PreviewApp.ps1"),previewScript);
        if(drawing)Render("test-pages.png",null,1100,760);
        {
            var flowRow=inventory.In(Graph.Flows).Single();
            var lookId=Guid.NewGuid().ToString();
            var look=AppOwnership.IdentifyTool(new InventoryItem(Graph.Apps,lookId,Companion.Pages+flowRow.Name,"OIDC",new(){["Registration name"]=Companion.Pages+flowRow.Name,["Ownership"]=AppOwnership.Local,["Audience"]="AzureADMyOrg",
                ["Web redirects"]="https://localhost",["Application object"]=Guid.NewGuid().ToString(),["Enterprise object"]=Guid.NewGuid().ToString(),["Enabled"]="true",["Assignment required"]="false",["Theme"]="None listed"}));
            look=look with{SignIns=SignInRoute.Discover(look,inventory.Tenant,["contoso.onmicrosoft.com"],"","",[],["https://localhost"])};
            look.Related.Add(flowRow);
            flowRow.Related.Add(look);
            var item=(InventoryItem)window.TestFlow.SelectedItem!;
            window.PresentInventory(inventory with{Items=[..inventory.Items,look]});
            window.TestFlow.SelectedIndex=-1;
            Check(TestPage()=="User flow" && window.PagesTheme.Items.Count==0,"Losing the user flow goes back to that question");
            window.TestFlow.SelectedItem=item;
            Check(window.PagesTheme.Items.Count==4,"Choosing a user flow brings its preview app's themes");
            window.testSteps.Start(window.TestPreviewPage);
            Check(look.Fields["Tool purpose"]=="Sign-in page preview" && Shown("PagesReady") && !Shown("PagesSetup") && Equals(window.DesignGo.Content,"Continue   →") && window.PagesMethods.Text=="Customer ID   ·   Sign-up and sign-in","A finished preview app needs no more setup");
            var link=new Uri(look.SignIns.Single().CreateUrl());
            Check(window.PagesApp(flowRow) is {} && window.WaysFor(portal)[0].Ends[^1] is {Route:not null} last && last.Route==look.SignIns.Single() && last.Note.Contains("preview app’s theme: "),"An app's own test can use the preview app of its user flow, and names that app's theme");
            Check(link.Host=="contoso.ciamlogin.com" && link.Query.Contains("client_id="+lookId) && link.Query.Contains("redirect_uri=https%3A%2F%2Flocalhost&") && link.Query.Contains("code_challenge_method=S256") && look.SignIns[0].Guidance.Contains("expected"),
                "The link opens this flow and says that the last page can't load");
            Click("DesignGo");
            Check(TestPage()=="Theme" && Shown("TestThemePage") && window.PlannedPagesTheme()==null && Equals(window.DesignGo.Content,"Continue   →") && window.PagesTheme.Items.Count==4,"The preview starts with the theme it has");
            window.PagesTheme.SelectedItem=window.PagesTheme.Items.Cast<object>().Single(o=>o.ToString()!.StartsWith("Winter"));
            Check(Equals(window.DesignGo.Content,"Use this theme…") && window.PlannedPagesTheme() is {From:null,To.Name:"Winter"} themePlan && themePlan.App==look.Name,"Another theme can be tried on the preview app only");
            if(drawing)Render("test-theme.png",null,1100,760);
            window.PagesTheme.SelectedIndex=0;
            Click("DesignGo");
            Check(TestPage()=="Sign in" && Shown("TestOpenPage") && !Shown("TestThemePage") && Shown("DesignSave") && Equals(window.DesignSave.Content,"Copy link") && Inside<TextBlock>(window.PagesFacts).Any(t=>t.Text==look.Name),"The last page sums up the test and opens it");
            if(drawing)Render("test-pages-ready.png",null,1100,760);
            Click("CloseDesign");
            Click("TestApps");
            Click("DesignGo");
            Check(TestPage()=="Theme","A preview app that is ready is passed over");
            Click("DesignBack");
            flowRow.Related.Remove(look);
            window.PresentInventory(inventory);
            Click("CloseDesign");
            Click("TestApps");
        }
        window.TestFull.IsChecked=true;
        Check(TestPage()=="What to see" && window.testSteps.Names.SequenceEqual(["What to see","User flow","Where it runs","Set it up","Sign in"]),"The list of pages follows the first answer");
        Click("DesignGo");
        Check(TestPage()=="Where it runs" && window.TestPlace.SelectedIndex==0 && window.DesignGo.IsEnabled && !Shown("DesignSave"),"SSO Test App runs on this PC unless you choose the web");
        if(drawing)Render("test-place.png",null,1100,760);
        Click("DesignGo");
        string[] Commands(string page)=>Inside<TextBox>((StackPanel)window.FindName(page)).Select(t=>t.Text).ToArray();
        string Told(string page)=>string.Join("\n",Inside<TextBlock>((StackPanel)window.FindName(page)).Select(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text));
        Check(TestPage()=="Set it up" && Commands("TestSetupPage") is [var download,var setup] && download=="git clone https://github.com/patience0io/eeid-tools-sso-test-app.git\ncd eeid-tools-sso-test-app" &&
            setup==$@".\scripts\Start-TestAppLocally.ps1 -TenantId {directoryGraph.Tenant.Id} -UserFlowName 'Customer sign-up' -Apply" && Inside<Button>(window.TestSetupPage).Select(Named).SequenceEqual(["Choose folder: Download","Copy command: Download","Run: Setup","Copy command: Setup"]) &&
            Inside<Button>(window.TestSetupPage).Select(b=>b.IsEnabled).SequenceEqual([true,true,false,true]),
            "One command sets it up, with this tenant and user flow filled in");
        Check(Told("TestSetupPage").Contains("certificate") && !Told("TestSetupPage").Contains("Azure") && MainWindow.TesterCommands(Guid.Empty,"It's \u2019x",false)[1].Contains("'It''s \u2019\u2019x'"),"Quotes in the name of a user flow are kept safe");
        if(drawing)Render("test-setup.png",null,1100,860);
        OnWindow(CheckTester);
        Click("DesignGo");
        Check(TestPage()=="Sign in" && Equals(window.DesignGo.Content,"Done") && Told("TestUsePage").Contains("https://localhost:3000") &&
            Commands("TestUsePage").SequenceEqual([@".\scripts\Start-TestAppLocally.ps1 -Apply",@".\scripts\Start-TestAppLocally.ps1 -TestUser ""name@example.com"" -Apply",@".\scripts\Remove-TestApp.ps1 -SkipAzure -Apply"]),
            "The last page says how to start it again, let someone in and remove it");
        if(drawing)Render("test-use.png",null,1100,760);
        Click("DesignBack");
        Click("DesignBack");
        window.TestPlace.SelectedIndex=1;
        Click("DesignGo");
        Check(Commands("TestSetupPage")[1]==$@".\scripts\Deploy-TestAppToAzure.ps1 -TenantId {directoryGraph.Tenant.Id} -UserFlowName 'Customer sign-up' -Apply" && Told("TestSetupPage").Contains("Azure CLI") && !Told("TestSetupPage").Contains("certificate"),"The web has its own command");
        if(drawing)Render("test-setup-web.png",null,1100,860);
        Click("DesignGo");
        Check(Commands("TestUsePage").SequenceEqual([@".\scripts\Deploy-TestAppToAzure.ps1 -TestUser ""name@example.com"" -Apply",@".\scripts\Remove-TestApp.ps1 -Apply"]),"On the web there is nothing to start, and removing it includes Azure");
        if(drawing)Render("test-use-web.png",null,1100,760);
        Click("CloseDesign");
        {
            // It is set up once per tenant. An app can have only one user flow, so another flow needs a change, not a second setup.
            var elsewhere=new InventoryItem(Graph.Flows,Guid.NewGuid().ToString(),"Partner sign-up","User flow",new());
            InventoryItem Its(string name,InventoryItem flow)=>new(Graph.Apps,Guid.NewGuid().ToString(),name,"OIDC",new()){Related={flow}};
            var mine=inventory.In(Graph.Flows).Single();
            InventoryItem oidc=Its("EEID Tools - SSO Test App (OIDC Spa)",elsewhere),saml=Its("EEID Tools - SSO Test App (SAML 2.0)",mine);
            void Open()
            {
                window.PresentInventory(inventory with{Items=[..inventory.Items,oidc,saml]});
                Click("NavAuthentication");
                window.InventoryList.SelectedItem=window.InventoryList.Items.Cast<InventoryItem>().Single(i=>i.Id==mine.Id);
                Click("ValidateFlow");
                window.TestFull.IsChecked=true;
                window.testSteps.Start(window.TestSetupPage);
            }
            Open();
            Check(window.TestQuestion.Text=="Move SSO Test App to this user flow" && Commands("TestSetupPage").Length==0 && Told("TestSetupPage") is var moving && moving.Contains("Partner sign-up") && moving.Contains("Change flow") && moving.Contains("(OIDC Spa)") && !moving.Contains("(SAML 2.0)"),
                "When it uses another user flow, only the app that has to move is named");
            if(drawing)Render("test-move.png",null,1100,760);
            Click("CloseDesign");
            oidc=Its(oidc.Name,mine);
            Open();
            Check(Commands("TestSetupPage").Length==2,"When it already uses this user flow, the setup can be run again on another computer");
            Click("CloseDesign");
            window.PresentInventory(inventory);
            Click("NavApplications");
            Click("TestApps");
        }
        var testerGroup=TestTeams.For("EEID Tools - User Sign-In (OIDC) - Customer sign-up");
        Check(TestTeams.For("EEID Tools - User Flow Validation - Demo")=="EEID Testers - OIDC - Demo" && testerGroup=="EEID Testers - User Sign-In - Customer sign-up","Test apps from earlier versions keep their own tester groups");
        Check(TestTeams.Allow(testerGroup,testerGroup!,resource,[]) && !TestTeams.Allow(testerGroup,testerGroup!,resource,[resource]) &&
            !TestTeams.Allow(testerGroup,testerGroup!,resource,null) && !TestTeams.Allow(testerGroup,"Operators",resource,[]),
            "Validation membership shortcuts reject shared, unknown and unrelated groups");
        Click("CloseDesign");
        Click("NavAuthentication");
        var chips=window.AuthChips.Children.OfType<CheckBox>().ToDictionary(c=>(string)c.Tag);
        Check(Shown("AuthChips") && !Shown("AreaFilter") && window.InventoryList.Items.Count==1 &&
            window.InventoryList.SelectedItem is InventoryItem{Area:Graph.Flows},"Authentication chips default to user flows");
        Check(window.RecordSections.Children.OfType<Expander>().Select(f=>(string)f.Header).SequenceEqual(["Settings","Connected to","IDs"]) && window.RecordSections.Children.OfType<Expander>().Select(f=>f.IsExpanded).SequenceEqual([true,true,false]) &&
            Inside<Button>(window.RecordSections).Any(b=>Named(b)=="Open Customer portal"),"A user flow is shown in sections, with its connections open");
        if(drawing)Render("authentication.png");
        Click("TestUserFlow");
        Check(Shown("SignInDialog") && !Shown("FlowAppPicker") && SignInPage()=="What to see" && window.FlowSignInApps.Items.Count==1 &&
            window.SignInReturn.Text.Contains("https://portal.example.org/signin"),"User flow test opens the linked app and excludes unrelated applications");
        if(drawing)Render("flow-sign-in.png",null,930,700);
        Click("CloseSignIn");
        var journey=inventory.In(Graph.Flows).Single();
        var otherLinked=inventory.In(Graph.Apps).Single(x=>x.Kind=="SAML");
        journey.Related.Add(otherLinked);
        Click("TestUserFlow");
        Check(SignInPage()=="App" && Shown("FlowAppPicker") && !Shown("SignInWayPage") && window.FlowSignInApps.Items.Count==2,"With several apps, the first page asks which one");
        if(drawing)Render("flow-sign-in-apps.png",null,930,700);
        window.FlowSignInApps.SelectedItem=otherLinked;
        Check(window.SignInEndpoint.Text.Contains("myapps.microsoft.com") && !window.SignInReturn.Text.Contains("Redirect"),
            "Switching linked app changes the user flow test destination");
        Click("CloseSignIn");
        journey.Related.Remove(otherLinked);
        var unlinked=new InventoryItem(Graph.Flows,Guid.NewGuid().ToString(),"New customer flow","User flow",new(){["Applications"]="None listed"});
        window.PresentInventory(inventory with{Items=[unlinked]});
        Check(!Shown("TestUserFlow") && Shown("ValidateFlow") && window.FlowTestNote.Text.Contains("No app is linked"),
            "An unlinked flow offers guided setup");
        Click("ValidateFlow");
        Check(ReferenceEquals(window.TestFlow.SelectedItem,unlinked),"Setup preselects the unlinked flow");
        Click("CloseDesign");
        window.PresentInventory(inventory);
        chips=window.AuthChips.Children.OfType<CheckBox>().ToDictionary(c=>(string)c.Tag);
        chips[Graph.Listeners].IsChecked=true;
        Check(window.InventoryList.Items.Count==2,"Chips combine event listeners and flows");
        if(drawing)Render("authentication-chips.png",null,930,700);
        chips[Graph.Flows].IsChecked=false;
        Check(window.InventoryList.SelectedItem is InventoryItem{Area:Graph.Listeners,Kind:"Custom"} &&
            !Shown("ValidateFlow"),"Custom listener gets its own label and no flow action");
        window.InventorySearch.Text="Customer sign-up";
        Check(window.InventoryList.Items.Count==0,"Search respects selected chips");
        window.InventorySearch.Text="";
        window.PresentInventory(inventory);
        Check(window.InventoryList.SelectedItem is InventoryItem{Area:Graph.Listeners},"Refreshing keeps selected chips");
        Click("NavApplications");
        Click("NavAuthentication");
        Click("FlowGallery");
        shellView.Measure(new Size(1100,800));
        shellView.Arrange(new Rect(0,0,1100,800));
        shellView.UpdateLayout();
        var cards=Descendants<RadioButton>(window.FlowCards).ToArray();
        Check(window.PageHelp.Topic==HelpTopic.Flows && window.FlowHelp.Tag is HelpNote guidance &&
            guidance.Detail.Contains("SUSI") && guidance.Detail.Contains("vendor") &&
            System.Windows.Automation.AutomationProperties.GetHelpText(window.FlowHelp).Contains("one flow"),"Accessible SUSI and SI guidance");
        var flyout=(System.Windows.Controls.Primitives.Popup)window.FlowHelp.Template.FindName("Details",window.FlowHelp);
        var tip=(FrameworkElement)flyout.Child;
        tip.Measure(new Size(360,500));
        tip.Arrange(new Rect(tip.DesiredSize));
        tip.UpdateLayout();
        Check(Descendants<TextBlock>(tip).Any(t=>t.Text.Contains("SUSI")),"Help card renders customer and portal advice");
        Check(window.FlowHelp.ToolTip is ToolTip hover && hover.ContentTemplate!=null && hover.Content==window.FlowHelp.Tag,
            "Hover and pinned help share the same content");
        Check(window.NewFlowName.Style==window.Resources[typeof(TextBox)] &&
            window.CollectNames.Style==window.Resources[typeof(CheckBox)],"Template form uses shared text and checkbox styles");
        window.GroupField.ApplyTemplate();
        Check(window.GroupField.IsEditable && window.GroupField.Template.FindName("PART_EditableTextBox",window.GroupField) is TextBox &&
            window.GroupField.Template.FindName("PART_Popup",window.GroupField) is System.Windows.Controls.Primitives.Popup,
            "Styled editable dropdown preserves typing and popup parts");
        if(drawing)Render("help-flow.png",tip,(int)Math.Ceiling(tip.DesiredSize.Width),(int)Math.Ceiling(tip.DesiredSize.Height));
        Check(cards.Length==4 && !window.DesignGo.IsEnabled,"Four flow templates require a selection");
        cards[3].IsChecked=true;
        Check(!Shown("CollectNames") && window.NewFlowName.Text=="SignInOnly-Password" && !Shown("FlowRisk"),"Sign-in only omits profile questions");
        cards[0].IsChecked=true;
        Check(Shown("FlowRisk") && window.FlowRiskText.Text==FlowTemplate.CodeRisk,"A flow with email codes warns about passkeys");
        if(drawing)Render("flow-templates.png",null,930,700);
        window.NewFlowName.Text="customer SIGN-UP";
        Click("DesignGo");
        Check(Shown("FlowEditor") && window.DesignMessage.Text.Contains("already"),"Template review blocks existing flow names");
        window.NewFlowName.Text="New customer OTP";
        Click("DesignGo");
        Check(Shown("FlowReview") && Shown("DesignSave") && window.NewFlowSummary.Text.Contains("First and last name") && window.FlowImpact.Text.Contains(FlowTemplate.CodeRisk),"Template review and separate PowerShell export");
        if(drawing)Render("flow-review.png");
        Click("DesignBack");
        Check(Shown("FlowEditor") && window.NewFlowName.Text=="New customer OTP","Template edits persist through review");
        Click("CloseDesign");
        Click("ValidateFlow");
        Click("DesignGo");
        Check(Shown("PagesSetup") && !window.Shell.IsEnabled && window.ValidationName.Text.EndsWith("Customer sign-up"),"Test app bound to selected user flow");
        if(drawing)Render("validate-flow.png");
        Click("CloseDesign");
        Click("NavBranding");
        Check(window.PageHelp.Topic==HelpTopic.Branding && window.PageHelp.Tag is HelpNote brandingTip &&
            brandingTip.Tip.Contains("Federation") && brandingTip.Detail.Contains("redirect"),"Branding help distinguishes federated pages");
        if(drawing)Render("branding.png",null,930,700);
        {
            // Everything the Minimal view changes comes back, and it really is smaller.
            var page=(FrameworkElement)window.Content;
            void Lay(){page.Measure(new Size(1100,800));page.Arrange(new Rect(0,0,1100,800));page.UpdateLayout();}
            string Spaces()
            {
                var all=new System.Text.StringBuilder();
                void Walk(DependencyObject item)
                {
                    if(item is FrameworkElement e)all.Append(e.Margin).Append('|').Append(e.MinHeight).Append('|').Append(e.Width).Append('|').Append(e is Control k?k.Padding+"|"+k.FontSize:e is Border b?b.Padding.ToString():e is TextBlock t?t.FontSize+"|"+t.LineHeight:"").Append('\n');
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)Walk(VisualTreeHelper.GetChild(item,i));
                }
                Walk(page);
                return all.ToString();
            }
            Lay();
            string full=Spaces();
            double room=window.InventoryList.ActualHeight;
            window.PageView.SelectedIndex=1;
            Lay();
            Check(window.Minimal && Spaces()!=full && window.InventoryList.ActualHeight>room+120 && !Shown("ModernBanner") && !Shown("CompanyStrip") && !Shown("WorkbenchHint") && window.WorkbenchTitle.FontSize<20,"The Minimal view gives the list much more room");
            Check(Shown("MoreActions") && Shown("MoreModern") && Shown("MoreCompany") && !Shown("MoreSnapshots") && ((HelpNote)window.PageHelp.Tag).Detail.Contains("Company branding: "),"Hidden notices are in the help tip and the More menu");
            var watch=System.Diagnostics.Stopwatch.StartNew();
            for(int i=0;i<20;i++)window.compact.Refresh();
            Check(watch.ElapsedMilliseconds<600,$"The Minimal view adds little work to a page ({watch.ElapsedMilliseconds/20d:0.0} ms)");
            window.PageView.SelectedIndex=0;
            Lay();
            Check(Spaces()==full && Shown("ModernBanner") && Shown("CompanyStrip") && !Shown("MoreActions"),"The Full view comes back exactly as it was");
        }
        Click("TemplateGallery");
        Check(Shown("BrandUx") && window.ModernUx.IsChecked==true && window.DesignGo.IsEnabled && window.UxNote.Text.Contains("is on"),"A theme starts with the modern choice and explains the tenant's preview state");
        Check(Shown("CompanyUx") && !window.CompanyUx.IsEnabled && Inside<TextBlock>(window.CompanyUx).Any(t=>t.Text.Contains("Entra",StringComparison.OrdinalIgnoreCase)),"Company branding stays visible, greyed out, and says where to set it up");
        if(drawing)Render("modern-choice.png",null,930,700);
        Click("DesignGo");
        Check(Shown("BrandStart") && window.HarborStart.IsChecked==true && window.DesignGo.IsEnabled && window.StyleList.Items.Count==7 && window.StyleList.SelectedIndex==0 && Shown("StyleSection"),"The gallery opens on the first style");
        if(drawing)Render("brand-start.png",null,930,700);
        window.StyleList.SelectedIndex=2;
        window.AiStart.IsChecked=true;
        Click("DesignGo");
        Check(Shown("BrandBuild") && Shown("AiSteps") && !Shown("FileSteps") && !Shown("BuildResult") && !window.DesignGo.IsEnabled && window.PromptText.Text.Contains(window.BuildOrg.Text) && window.PromptText.Text.Contains("Tone: Clear"),"Assistant path waits for a reply");
        if(drawing)Render("brand-ai.png",null,930,800);
        window.AiReply.Text="button_color: #F47B20\npanel_start: #3B1D60\npanel_end: #6B3FA0\npage_color: #FBF7FF\ntext_color: #221A33\nheadline: Welcome back\nhelp_page: https://help.example\ncorners: square\nnotes: Taken from the header.";
        Check(Shown("BuildResult") && window.Swatches.Items.Count==5 && window.BuildChanges.Text.Contains("Darkened the button") && window.BuildChanges.Text.Contains("Taken from") && window.DesignGo.IsEnabled,"Reply shows its colors and every correction");
        if(drawing){window.DesignScroll.ScrollToEnd();Render("brand-reply.png",null,930,800);}
        Click("DesignGo");
        Check(Shown("ModernPage") && window.ModernHelp.Text=="https://help.example" && window.Design().Kit is {Button:"#F47B20",Style:"architecture"} && window.ImageSlots.Items.Count==5,"Reply carries into the modern template");
        if(drawing)Render("brand-modern.png",null,930,800);
        var ownPhoto=Path.Combine(Path.GetTempPath(),"eeid-"+Guid.NewGuid().ToString("N")+".jpg");
        File.WriteAllBytes(ownPhoto,new ModernTheme(BrandKit.For("hills")).Background(false));
        window.SetImage("background",ownPhoto);
        File.Delete(ownPhoto);
        Check(window.ImageSlots.Items.OfType<ImageSlot>().First() is {Own:true,Action:"Remove"} && window.ImageSlots.Items.OfType<ImageSlot>().ElementAt(1).State=="Dimmed","Own background fills dark mode until another is added");
        if(drawing)Render("brand-photo.png",null,930,860);
        window.SetImage("background","");
        Check(!window.ImageSlots.Items.OfType<ImageSlot>().Any(i=>i.Own),"Removing an image returns to the style");
        Click("DesignBack");
        Check(Shown("BrandBuild") && window.AiReply.Text!="","Back returns to the pasted reply");
        Click("DesignBack");
        window.FileStart.IsChecked=true;
        Click("DesignGo");
        Check(Shown("FileSteps") && !Shown("AiSteps") && window.BrandFile.Text.Contains("style: architecture") && window.BrandFile.Text.Contains("button_color: #F47B20") && window.DesignGo.IsEnabled,"Brand file starts from the current design");
        if(drawing)Render("brand-file.png",null,930,800);
        window.BrandFile.Text=window.BrandFile.Text.Replace("panel_end: #6B3FA0","panel_end: purple");
        Check(!window.DesignGo.IsEnabled && !window.DesignSave.IsEnabled && window.DesignMessage.Text.Contains("panel_end"),"Brand file names a broken color");
        window.BrandFile.Text=window.BrandFile.Text.Replace("panel_end: purple","panel_end: #6B3FA0");
        Click("CloseDesign");
        Click("TemplateGallery");
        Click("DesignGo");
        window.HarborStart.IsChecked=true;
        window.ModernHelp.Text="";
        Click("DesignGo");
        Check(window.Design().Kit==BrandKit.For("architecture"),"A style can be used as designed again");
        Check(Shown("ModernPage") && !window.DesignGo.IsEnabled && window.ModernApp.Items.Count==1,"Modern design goes straight to one app");
        window.ModernApp.SelectedIndex=0;
        window.ModernHelp.Text="http://support.example";
        Check(!window.DesignGo.IsEnabled && !window.PreviewPage.IsEnabled && window.DesignMessage.Text.Contains("https://"),"Template links must use https");
        window.ModernHelp.Text="https://support.example/sign-in";
        Check(window.ModernOrg.Text==inventory.Tenant.Name && window.DesignGo.IsEnabled,"Template starts with the tenant name");
        if(drawing)Render("modern-theme.png",null,930,760);
        Click("DesignGo");
        Check(Shown("BrandReviewPage") && window.BrandDifferences.Items.Count==7 && Equals(window.DesignGo.Content,"Create theme…"),"Modern theme is reviewed before creation");
        if(drawing)Render("modern-review.png",null,930,700);
        Click("DesignBack");
        Check(Shown("ModernPage") && window.ModernApp.SelectedIndex==0,"Back keeps the selected app");
        window.ShowModernResult((ThemeTarget)window.ModernApp.SelectedItem,["styling (HTTP 400)"]);
        Click("CloseDesign");
        Click("TemplateGallery");
        Click("DesignGo");
        Click("DesignGo");
        window.ModernApp.SelectedIndex=0;
        Click("DesignGo");
        window.ShowModernResult((ThemeTarget)window.ModernApp.SelectedItem,["styling (HTTP 400)"]);
        Check(window.PortalSteps.Items.Count==4 && Shown("DesignSave") && window.BrandExplanation.Text.Contains("HTTP 400"),"Rejected styling offers a manual upload");
        if(drawing)Render("modern-fallback.png",null,930,700);
        window.ShowModernResult((ThemeTarget)window.ModernApp.SelectedItem,[]);
        Check(window.DesignGo.Content.ToString()!.StartsWith("Assign to ") && window.PortalSteps.Items.Count==3,"A finished theme can be assigned right away");
        if(drawing)Render("modern-done.png",null,930,700);
        Click("CloseDesign");
        window.PresentInventory(inventory);
        Check(window.ModernTitle.Text.Contains("is on") && !Shown("ModernDialog"),"Banner shows that the preview is on");
        Click("OpenModern");
        Check(Shown("ModernDialog") && !window.Shell.IsEnabled && Equals(window.ModernSwitch.Content,"Turn off preview…") && window.ModernFlows.Text.Contains("federation"),"Preview guide offers the opposite state and lists flows to check");
        if(drawing){Render("modern-guide.png",null,930,900);}
        Click("CloseModern");
        var off=inventory with{Items=[..inventory.Items.Select(i=>i.Area=="Directory"?i with{Fields=new(i.Fields){[SignInDesign.Preview]="Off"}}:i)]};
        window.PresentInventory(off);
        Check(window.ModernTitle.Text.StartsWith("Try the new"),"Banner invites tenants to try the preview");
        if(drawing)Render("branding-off.png",null,930,700);
        off.Items.First(i=>i.Area=="Directory").Fields.Remove(SignInDesign.Preview);
        Click("OpenModern");
        Check(Equals(window.ModernSwitch.Content,"Allow and check…") && Shown("ModernSwitch") && Shown("ModernWhy") && window.ModernWhy.Text.Contains(Graph.AsUser),"An unknown preview state offers the permission and says what it allows");
        if(drawing)Render("modern-ask.png",null,930,900);
        Click("CloseModern");
        window.PresentInventory(inventory);
        Click("NavApplications");
        window.InventoryList.SelectedItem=window.InventoryList.Items.OfType<InventoryItem>().First(i=>i.Kind=="OIDC");
        Check(Shown("FlowStrip") && Chip(window.FlowChip)=="Customer sign-up" && window.FlowSummary.Text=="Customer ID" && window.ChangeFlow.IsEnabled,"App details show the assigned user flow");
        if(drawing)Render("app-flow.png",null,1100,800);
        Click("ChangeFlow");
        Check(Shown("FlowDialog") && !window.ApplyFlow.IsEnabled && window.PlannedFlow()==null,"Flow change needs a selection");
        window.FlowTarget.SelectedIndex=window.FlowTarget.Items.Count-1;
        Check(window.PlannedFlow() is {To:null,From.Name:"Customer sign-up"} && Equals(window.ApplyFlow.Content,"Remove from flow…"),"Removing a flow is explicit");
        if(drawing)Render("app-flow-change.png",null,930,700);
        Click("CloseFlow");
        Check(!Shown("FlowDialog") && window.Shell.IsEnabled,"Cancel closes the flow change");
        Check(Shown("ThemeStrip") && Chip(window.ThemeChip)=="Winter" && window.ThemeSummary.Text=="Modern UX" && Equals(window.ChangeTheme.Content,"Change theme"),"App details show the app's theme");
        Click("ChangeTheme");
        Check(Shown("ThemeDialog") && !window.ApplyTheme.IsEnabled && window.PlannedTheme()==null && window.ThemeCurrent.Text=="Winter" && window.ThemeTargetBox.Items.Count==3,"A theme change needs a selection");
        window.ThemeTargetBox.SelectedIndex=1;
        Check(window.PlannedTheme() is {From.Name:"Winter",To.Name:"Summer"} && Equals(window.ApplyTheme.Content,"Change theme…") && window.ThemeWarning.Text.Contains("restored"),"Changing a theme says what happens on the way");
        if(drawing)Render("app-theme.png",null,1100,760);
        window.ThemeTargetBox.SelectedIndex=2;
        Check(window.PlannedTheme() is {To:null} && Equals(window.ApplyTheme.Content,"Remove theme…") && window.ThemeCompare.Text.EndsWith("Default theme (Summer)"),"Removing a theme says what customers see instead");
        Click("CloseTheme");
        Check(!Shown("ThemeDialog") && window.Shell.IsEnabled,"Cancel closes the theme change");
        window.ShowApps((AppFilters.Theme,"Winter"));
        Check(window.InventoryList.Items.Count==1 && FilterCount("Theme",AppFilters.NoTheme)==2 && FilterCount("Theme","Autumn")==0,"Apps can be filtered by theme");
        window.ShowApps();
        Click("NavBranding");
        InventoryItem ThemeRow(string name)=>window.InventoryList.Items.Cast<InventoryItem>().Single(i=>i.Name==name);
        window.InventoryList.SelectedItem=ThemeRow("Winter");
        window.UpdateLayout();
        Check(Shown("AssignTheme") && !window.AssignTheme.IsEnabled && window.AssignTheme.ToolTip.ToString()!.StartsWith("Every app") && Equals(window.RecordSections.Children.OfType<Expander>().First().Header,"Apps using this theme") && Inside<Button>(window.RecordSections).Any(b=>Named(b)=="Open Customer portal"),"A theme lists the apps that use it");
        if(drawing)Render("theme-apps.png",null,1100,760);
        window.InventoryList.SelectedItem=ThemeRow("Autumn");
        Check(Inside<TextBlock>(window.RecordSections).Any(t=>t.Text=="No app uses this theme yet."),"An unused theme says so");
        Click("AssignTheme");
        window.ThemeTargetBox.SelectedItem=window.ThemeTargetBox.Items.Cast<object>().Single(o=>o.ToString()!.StartsWith("Customer portal"));
        Check(window.PlannedTheme() is {App:"Customer portal",From.Name:"Winter",To.Name:"Autumn"} && window.ThemeFor.Text=="Autumn","A theme can be given to an app from its own page");
        if(drawing)Render("theme-assign.png",null,1100,760);
        Click("CloseTheme");
        window.PresentInventory(inventory with{Issues=new(){[Graph.ThemeLinks]="Graph HTTP 400"}});
        window.InventoryList.SelectedItem=ThemeRow("Winter");
        Check(Equals(window.AssignTheme.Content,"Assign in Entra   ↗"),"Without the preview address, themes point to Entra");
        Click("NavApplications");
        window.InventorySearch.Text="Customer portal";
        Check(Chip(window.ThemeChip)=="Couldn’t be read" && Equals(window.ChangeTheme.Content,"Open Entra ↗"),"Unreadable themes are never shown as missing");
        window.PresentInventory(inventory);
        window.InventorySearch.Clear();
        {
            bool Tells(string text)=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains(text));
            InventoryItem Flow(string name,bool open,params string[] ways)=>new(Graph.Flows,Guid.NewGuid().ToString(),name,"User flow",new(){["Sign-up allowed"]=open?"true":"false"}){ProviderKeys=ways};
            void Methods(params InventoryItem[] flows)
            {
                window.PresentInventory(inventory with{Items=[..inventory.Items.Where(i=>i.Area!=Graph.Flows),..flows]});
                Click("NavUsers");
                Click("CreateUsers");
                Pick("Help me prepare a CSV");
                Click("GuideNext");
                Pick("Email and password");
            }
            Methods(Flow("Vendors",false,"EmailPassword-OAUTH"),Flow("Shop",true,"EmailPassword-OAUTH","Google-OAUTH"));
            Check(Tells("Which user flow will they use?") && Tells("Sign-in only") && Tells("Anyone can register") && !Tells("Anyone can register in") && Tells("No app uses it yet"),"Choosing a method shows the flows that offer it, and which are closed");
            if(drawing)Render("create-flows.png",null,1100,900);
            Click("GuideExit");
            Methods(Flow("Shop",true,"EmailPassword-OAUTH"));
            Pick("Email code");
            Check(Tells("No user flow offers an email code yet"),"A method without a flow is named");
            Click("GuideExit");
            Methods(Flow("Shop",true,"EmailPassword-OAUTH"));
            Check(Tells("Anyone can register in this user flow"),"Without a sign-in only flow, the page says that anyone can register");
            Click("GuideExit");
            window.PresentInventory(inventory);
        }
        Click("NavBranding");
        Check(Shown("CompanyStrip") && window.CompanyState.Text=="Set up" && window.CompanyBrandNote.Text.Contains("federated"),"The Branding page shows company branding and why it still matters");
        window.PresentInventory(inventory with{Items=[..inventory.Items.Where(x=>x.Area!=Graph.Branding)]});
        Check(window.CompanyState.Text=="Not set up yet" && window.CompanyBrandNote.Text.Contains("even if you use modern themes"),"Missing company branding is recommended");
        if(drawing)Render("branding-none.png",null,930,700);
        window.PresentInventory(inventory);
        Click("NavBranding");
        Click("OpenSnapshots");
        Pick("Export or back up");
        Click("GuideNext");
        Pick("The setup");
        Click("GuideNext");
        Check(Inside<CheckBox>(window.GuideBody).Where(b=>b.IsChecked==true).Select(Named).SequenceEqual(["Themes","Company branding"]),"Branding preselects only branding");
        Click("GuideExit");
        window.UseDirectory(firstDirectory);
        window.PresentInventory(inventory);
        Check(window.Metrics.Items.Count==0 && window.InventoryList.Items.Count==0,"Inventory rejects results from another tenant");
        Click("Connection");
        Check(window.InventoryList.Items.Count==0,"Disconnect clears inventory");
        LogChecks.End(Check);
        window.Close();
        Run().GetAwaiter().GetResult();

        void CheckCreateGuide()
        {
            bool render=drawing;
            Check(Shown("GuidePage") && Shown("GuideBar") && !Shown("Workflow") && !window.GuideNext.IsEnabled && !Shown("GuideBack") && window.GuideNeeds.Text=="Choose an option","Create users starts with one question");
            Check(Inside<Expander>(window.GuideBody).Single() is {Header:"Create, invite or let them register?",IsExpanded:false},"The first question explains when to create, invite or let people register");
            if(render)Render("create-1.png");
            Pick("Help me prepare a CSV");
            Check(Steps()=="Start > Sign-in > Details > Template > Check and create" && window.GuideNext.IsEnabled,"Preparing a file adds the template steps");
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && !Offered("Check what this tenant offers"),"Sign-in needs a choice and offline offers no tenant check");
            Pick("Email code");
            Check(window.GuideNext.IsEnabled && !Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("experimental")) && Says("Customers who sign in with an email code can’t use passkeys yet. If you may want passkeys, choose Email and password."),"Creating email code customers explains what they can’t do");
            if(render)Render("create-2-code.png");
            Click("GuideNext");
            CheckBox Detail(string title)=>Inside<CheckBox>(window.GuideBody).Single(b=>Named(b)==title);
            void Tick(string title)
            {
                var box=Detail(title);
                box.IsChecked=box.IsChecked!=true;
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            Check(!Detail("Username or alias").IsEnabled && Inside<System.Windows.Documents.Hyperlink>(window.GuideBody).Any(l=>Equals(l.Tag,"signin")) &&
                Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("Connect a tenant to see its custom attributes")),"Email code customers see the username option and why it is off");
            if(render)Render("create-3-code.png");
            window.SetAttributes([new(-1,ProfileFake.Prefix+"Level","Integer"),new(-1,ProfileFake.Prefix+"Title")]);
            Click("GuideBack");Click("GuideNext");
            Tick("Department");Tick("Mobile phone");Tick("Level");Tick("Title");
            if(render)Render("create-3-details.png");
            Click("GuideNext");
            string listed=string.Join("|",Inside<TextBlock>(window.GuideBody).Select(t=>t.Text));
            Check(listed.Contains("Department|Support|Department. Can be left blank") && listed.Contains("MobilePhone|+1 555 0100") && listed.Contains("Level|3|Custom attribute (whole number)") &&
                listed.Contains(ProfileFake.Prefix+"Title|Gold"),"The template has the chosen details, and a custom Title isn’t mistaken for the job title");
            if(render)Render("create-4-details.png");
            window.LoadUsers(Csv("details-guide.csv","AccountType,Email,DisplayName,Department,Level,"+ProfileFake.Prefix+"Title","EmailOTP,ana@example.org,Ana,Sales,4,Buyer"));
            Settle(()=>window.GuideNext.IsEnabled);
            Check(Steps()=="Start > Sign-in > Details > Template > Later > Check and create","A filled-in template needs no matching");
            Click("GuideNext");
            Check(Offered("Keep that possible") && window.GuideNext.IsEnabled,"Email code customers can stay able to switch");
            Click("GuideNext");
            Check(Shown("Workflow") && window.GuideHosted.Text.Contains("Also stored: Department, Level, Title.") && window.Table.Items[0] is Result {Status:"Unchecked",Person.More.Count:3},"The last step says what else is stored");
            if(render)Render("create-5-details.png");
            Click("WorkflowPrevious");
            Click("GuideBack");
            using(new FileStream(Path.Combine(AppContext.BaseDirectory,"details-guide.csv"),FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
            {
                window.LoadUsers(Path.Combine(AppContext.BaseDirectory,"details-guide.csv"));
                Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("open in another program")));
            }
            Check(window.GuideNext.IsEnabled,"A file open in Excel loads, with a note about unsaved changes");
            if(render)Render("create-open.png");
            window.LoadUsers(Csv("details-guide.csv","AccountType;Email;DisplayName","EmailOTP;ana@example.org;Ana"));
            Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("semicolons")));
            Check(!window.GuideNext.IsEnabled,"The page says why a file can’t be used");
            if(render)Render("create-problem.png");
            Click("GuideBack");
            Tick("Department");Tick("Mobile phone");Tick("Level");Tick("Title");
            window.SetAttributes([]);
            Click("GuideBack");
            Pick("Email and password");
            if(render)Render("create-2.png");
            Click("GuideNext");
            Pick("Username or alias");
            Check(Inside<TextBlock>(window.GuideBody).Any(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text.Contains("Usernames only work if the tenant allows them")),"Usernames point to the tenant setting");
            Pick("Last name");
            if(render)Render("create-3.png",null,930,700);
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Choose the filled-in file","The template step waits for the file");
            if(render)Render("create-4.png");
            var made=ProvisionTemplate.Build(true,true,false,false,surname:false);
            Check(made.Split('\n')[0].Trim()=="AccountType,Email,DisplayName,GivenName,Username" && made.Split('\n')[2].Trim()=="EmailOTP,sam@example.org,Sam Patel,Sam,","Template follows the chosen methods and details");
            Check(!ProvisionTemplate.Build(false,true,false,false).Contains("SourceDomain") &&
                ProvisionTemplate.Build(true,true,true,false,"fabrikam.onmicrosoft.com").Contains("fabrikam.onmicrosoft.com") &&
                ProvisionTemplate.Build(true,false,false,true).Trim().Split('\n').Length==1,"Tailored template, workforce domain and empty headers");
            foreach(var line in ProvisionTemplate.Build(true,true,true,false).Trim().Split('\n'))
                Check(line.Count(ch=>ch==',')==7,"Every template row has the same number of columns");
            var filled=Path.Combine(AppContext.BaseDirectory,"filled.csv");
            File.WriteAllText(filled,made);
            window.LoadUsers(filled);
            Settle(()=>window.GuideNext.IsEnabled);
            Check(Steps()=="Start > Sign-in > Details > Template > Later > Passwords > Check and create","A recognized template skips column questions and asks about passwords");
            Click("GuideNext");
            Click("GuideNext");
            Check(window.GuideNext.IsEnabled && Inside<TextBlock>(window.GuideBody).Any(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text.Contains("Forgot password")),"The password step explains how customers set their own");
            if(render)Render("passwords.png");
            Click("GuideNext");
            Check(Shown("Workflow") && !Shown("Mapping") && !Shown("WorkflowHeader") && !Shown("NoticeBar") && Shown("WorkflowPrevious") && window.Table.Items.Count==2 && window.Script.IsEnabled && !window.Apply.IsEnabled,
                "The last step checks the file without the old controls and cannot write offline");
            if(render){Render("create-5.png");Render("create-5-small.png",null,930,700);}
            Click("WorkflowPrevious");
            Check(Shown("GuidePage") && !Shown("Workflow") && window.GuideQuestion.Text.Contains("their own password"),"Back returns from results to the last question");
            ((Button)window.GuideSteps.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pick("I already have a CSV");
            Check(Steps().StartsWith("Start > File > Columns"),"An existing file skips the template");
            window.LoadUsers(Csv("own.csv","mail,Person,City,Notes,"+ProfileFake.Prefix+"Tier","kim@example.org,\"Kim, Lee\",Oslo,call back,Gold","ana@example.org,Ana Silva,Porto,,Silver"));
            Settle(()=>window.Script.IsEnabled && window.FileName.Text=="own.csv");
            Click("GuideNext");
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="Check the columns" && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Choose the display name column" && Offered("Everyone uses an email code"),
                "Unclear columns and missing sign-in methods are asked about");
            if(render)Render("create-columns.png");
            Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Display name").SelectedIndex=2;
            Check(window.Display.SelectedIndex==2 && window.GuideNext.IsEnabled,"Choosing a column answers the question");
            Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Given name").SelectedIndex=2;
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Use each column once","One column cannot fill two details");
            Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Given name").SelectedIndex=0;
            ComboBox Column(string header)=>Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)==header);
            Check(Equals(Column("City").SelectedItem,"City") && Equals(Column("Notes").SelectedItem,"Leave out") && Equals(Column(ProfileFake.Prefix+"Tier").SelectedItem,"Leave out"),"Known columns are matched, and the rest are left out until chosen");
            Column("Notes").SelectedItem="City";
            Check(window.GuideNeeds.Text=="City is matched twice" && !window.GuideNext.IsEnabled,"One detail can’t come from two columns");
            Column("Notes").SelectedItem="Leave out";
            Column(ProfileFake.Prefix+"Tier").SelectedItem="Tier (custom, text)";
            Check(window.GuideNext.IsEnabled,"A custom attribute can be used offline once its type is known");
            if(render)Render("create-columns-more.png");
            var copy=Path.Combine(AppContext.BaseDirectory,"own-code.csv");
            File.WriteAllText(copy,Import.Read(Path.Combine(AppContext.BaseDirectory,"own.csv")).WithColumn("AccountType","EmailOTP"));
            var read=Import.Read(copy);
            Check(read.Records[0].SequenceEqual(["kim@example.org","Kim, Lee","Oslo","call back","Gold","EmailOTP"]) && read.Map(0,1).All(r=>r.Person.AccountType=="EmailOTP" && r.Status=="Unchecked"),
                "Adding a sign-in method keeps every original value");
            void Again(UpdateField[] attributes){window.SetAttributes(attributes);Click("GuideBack");Click("GuideNext");}
            Again([new(-1,ProfileFake.Prefix+"GoneLater")]);
            Column("Notes").SelectedItem="GoneLater (custom)";
            Check(Equals(Column("Notes").SelectedItem,"GoneLater (custom)"),"An attribute of the connected tenant can be chosen for any column");
            Again([]);
            Check(Equals(Column("Notes").SelectedItem,"Leave out"),"A chosen attribute that another tenant doesn't have is left out again");
        }

        void CheckUpdateGuide()
        {
            bool render=drawing;
            Pick("Help me prepare a CSV");
            Check(Steps()=="Start > Match > Details > Template > Check and update","Preparing an update asks who, what and then gives a file");
            Click("GuideNext");
            if(render)Render("update-2.png");
            Pick("User object ID");
            Click("GuideNext");
            void Tick(string title)
            {
                var box=Inside<CheckBox>(window.GuideBody).Single(b=>Named(b)==title);
                box.IsChecked=box.IsChecked!=true;
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
            Tick("Department");
            Tick("Username");
            Check(Inside<CheckBox>(window.GuideBody).Count(b=>b.IsChecked==true)==1 && !Inside<CheckBox>(window.GuideBody).First(b=>Named(b)=="City").IsEnabled,"Usernames are updated on their own");
            Tick("Username");
            Check(!window.GuideNext.IsEnabled,"At least one detail is needed");
            var custom=new UpdateField(-1,ProfileFake.Prefix+"Level","Integer");
            window.SetAttributes([custom,new(-1,ProfileFake.Prefix+"city")]);
            Tick("Department");
            Tick("Level");
            if(render)Render("update-3.png");
            Click("GuideNext");
            Check(Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="ObjectId") && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("whole number")) && !Offered("Save a file with current values…"),
                "Template lists the chosen columns and offline offers no current values");
            if(render)Render("update-4.png");
            window.LoadUpdateFile(Csv("changes.csv","ObjectId,department,Level","22222222-2222-2222-2222-222222222222,Ops,4"));
            Settle(()=>window.GuideNext.IsEnabled);
            Check(Steps().EndsWith("Template > Check and update") && window.CurrentMap().Fields.Select(f=>f.Name).SequenceEqual(["department",custom.Name]) && window.CurrentMap().ById,"A template file maps itself, including custom attributes");
            Click("GuideNext");
            Check(Shown("UpdatePage") && !Shown("UpdateHeader") && !Shown("UpdateFileBar") && !Shown("MapPane") && Shown("UpdatePrevious") && window.DiffTable.Items.Count==2 && !window.CommitUpdates.IsEnabled,
                "The last step shows the changes without the old mapping screen");
            if(render)Render("update-5.png");
            ((Button)window.GuideSteps.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pick("I already have a CSV");
            window.LoadUpdateFile(Csv("people.csv","Email,First Name,Notes,"+ProfileFake.Prefix+"Tier","ana@example.org,Ana,call back,Gold"));
            Settle(()=>window.MatchColumn.Items.Count==4 && window.GuideSteps.Children.Count==4);
            Click("GuideNext");
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="Match your columns" && window.CurrentMap().Fields.Any(f=>f.Name=="givenName") && window.MatchKind.SelectedIndex==1,"Common column names are recognized");
            if(render)Render("update-columns.png");
            Click("GuideNext");
            Check(Shown("UpdatePage"),"A complete match continues offline");
            Click("UpdatePrevious");
            window.SetAttributes([]);
        }

        CheckBox Filter(string name,string choice)
        {
            if(!Shown("FilterPane"))Click("OpenFilters");
            return Inside<CheckBox>(window.FilterBody).Single(c=>Named(c).Split(", ")[0]==$"{name}: {choice}");
        }
        int FilterCount(string name,string choice)
        {
            int count=int.Parse(Named(Filter(name,choice)).Split(", ")[1]);
            Click("CloseFilters");
            return count;
        }
        void PickFilter(string name,string choice)
        {
            var chip=Filter(name,choice);
            chip.IsChecked=chip.IsChecked!=true;
            chip.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }
        string[] ActivePicks()=>window.ActiveFilters.Children.OfType<Button>().Select(Named).Where(n=>n.StartsWith("Remove filter ")).Select(n=>n["Remove filter ".Length..]).ToArray();

        void CheckFilters()
        {
            string[] Listed()=>window.InventoryList.Items.Cast<InventoryItem>().Select(i=>i.Name).ToArray();
            window.InventorySearch.Clear();
            InventoryItem App(string name,string kind,params (string Key,string Value)[] fields)=>new(Graph.Apps,Guid.NewGuid().ToString(),name,kind,fields.ToDictionary(f=>f.Key,f=>f.Value));
            var due=App("Zebra orders","OIDC",("Enabled","true"),("User flows","None listed"),("Assignment required","true"))with{Parts=AppParts.Empty with{Credentials=[new("","Client secret",null,DateTimeOffset.UtcNow.AddDays(5))],Permissions=[new(InventoryChecks.GraphApi,InventoryChecks.ReadMe,false)]}};
            window.PresentInventory(inventory with{Items=[..inventory.Items,due,App("Parked","OIDC",("Enabled","false"),("User flows","None listed"),("Assignment required","true"))]});
            Check(!Shown("AreaFilter") && Shown("OpenFilters") && Shown("AppSort") && Listed().SequenceEqual(["Customer portal","Legacy SSO","Microsoft lookalike","Parked","Zebra orders"]),"Apps are sorted by name, with one Filters button");
            Click("OpenFilters");
            Check(Shown("FilterPane") && Inside<TextBlock>(window.FilterBody).Select(t=>t.Text).Where(t=>AppFilters.Names.Contains(t)).SequenceEqual(AppFilters.Names) && !Filter("MFA","Required").IsEnabled && Offered2("Check MFA for all apps"),"The pane asks eight questions, and MFA waits for its one check");
            bool Offered2(string title)=>Inside<Button>(window.FilterBody).Any(b=>Equals(b.Content,title));
            if(drawing)Render("app-filters.png",null,1366,1080);
            PickFilter("Assignment required","Yes");
            Check(Listed().SequenceEqual(["Parked","Zebra orders"]) && ActivePicks().SequenceEqual(["Assignment required: Yes"]) && Equals(window.OpenFilters.Content,"Filters  ·  1") && window.ExplorerNote.Text.StartsWith("2 of 5 apps") && Equals(window.FilterDone.Content,"Show 2 apps"),"A filter works as soon as it is picked");
            PickFilter("Certificates and secrets","Expires within 30 days");
            Check(Listed().SequenceEqual(["Zebra orders"]) && !Filter("User flow","Customer sign-up").IsEnabled,"Different filters narrow the list together");
            PickFilter("Certificates and secrets","None");
            Check(Listed().SequenceEqual(["Parked","Zebra orders"]),"Two picks in one filter show either");
            if(drawing)Render("app-filters-small.png",null,930,700);
            Inside<Button>(window.ActiveFilters).First(b=>Named(b)=="Remove filter Assignment required: Yes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!ActivePicks().Contains("Assignment required: Yes"),"A chip above the list removes its filter");
            PickFilter("Owner","Microsoft");
            Click("CloseFilters");
            Check(!Shown("FilterPane") && ActivePicks().Length==3,"Closing the pane keeps the filters");
            window.ShowApps();
            window.AppSort.SelectedIndex=1;
            Check(Listed().SequenceEqual(["Customer portal","Parked","Zebra orders","Legacy SSO","Microsoft lookalike"]),"Apps that need attention can come first");
            window.AppSort.SelectedIndex=0;
            Check(ActivePicks().Length==0 && !Shown("ActiveFilters"),"Opening Apps without filters clears old ones");
            Func<InventoryItem,MfaAnswer?> answer=_=>MfaAnswer.NotGuaranteed;
            Check(AppFilters.Answers("MFA",due,answer).Single()=="Not guaranteed" && AppFilters.Answers("MFA",due,_=>null).Length==0 && AppFilters.Answers("API permissions",due,answer).Single()=="Delegated only" &&
                AppFilters.Answers("User flow",due,answer).Single()=="No user flow","Filters use the same answers as the card");
            window.PresentInventory(inventory);
        }

        void CheckExport()
        {
            var app=(InventoryItem)window.InventoryList.SelectedItem;
            Check(window.AppExport.Visibility==Visibility.Visible && window.AppExport.IsEnabled,"An app can be exported from its menu");
            window.StartExport(app);
            Check(Shown("GuidePage") && window.GuideQuestion.Text=="What should the export include?" && window.GuideNext.IsEnabled && Inside<CheckBox>(window.GuideBody).Count()==2,"The export asks what to include");
            if(drawing)Render("app-export.png");
            var folder=Path.Combine(Path.GetTempPath(),"eeid-export-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var file=Path.Combine(folder,MainWindow.ExportName("Customer: portal / test")+".html");
                window.PickExport=()=>file;
                Click("GuideNext");
                Settle(()=>window.GuideQuestion.Text=="The app is exported");
                Check(File.Exists(file) && File.Exists(Path.ChangeExtension(file,".json")) && Path.GetFileName(file).StartsWith("Customer- portal - test 20"),"The export writes a report and a snapshot with the same name: "+window.Status.Text);
                var made=TenantConfig.Parse(File.ReadAllText(Path.ChangeExtension(file,".json")));
                Check(made.OnlyApp==app.Name && made.Inventory=="Only the app "+app.Name,"The snapshot says that it holds one app");
                if(drawing)Render("app-export-done.png");
            }
            finally{Directory.Delete(folder,true);}
            if(window.GuideBar.Visibility==Visibility.Visible)Click("GuideExit");
            Check(!Shown("GuideBar") && Shown("AppCard") && ReferenceEquals(window.InventoryList.SelectedItem,app),"Closing the export returns to the same app");
        }
        void CheckAppCard()
        {
            Expander Section(string title)=>window.AppSections.Children.OfType<Expander>().Single(s=>Equals(s.Header,title));
            string[] Texts(DependencyObject part)=>[..Inside<TextBlock>(part).Select(t=>t.Text),..Inside<TextBox>(part).Select(t=>t.Text)];
            Check(AppChips().SequenceEqual(["Enabled","OIDC","This tenant","Native sign-in APIs"]) && window.AppName.Text=="Customer portal","The header says what kind of app this is");
            Check(window.AppSections.Children.OfType<Expander>().Select(s=>(string)s.Header).SequenceEqual(["API permissions","Authentication","Certificates and secrets","App roles and exposed API","Events and extensions","IDs and ownership"]),"Details are grouped in the same order as Entra");
            Check(Chip(window.AccessChip)=="Assignment required: No" && window.AccessSummary.Text=="Anyone in the directory can sign in","Sign-in access is a chip and a sentence");
            Check(Shown("ExpireStrip") && Chip(window.ExpireChip)=="1 expired" && window.ExpireSummary.Text.StartsWith("Client secret expired"),"An expired secret is shown without opening anything");
            Click("ShowExpired");
            Check(Section("Certificates and secrets").IsExpanded && Texts(Section("Certificates and secrets")).Contains("Expired"),"Show opens the section with the secret");
            var permissions=Section("API permissions");
            Check(Equals(permissions.Tag,"1 application, 2 delegated"),"A closed section still says what is inside");
            permissions.IsExpanded=true;
            Settle(()=>Texts(permissions).Contains("User.Read.All"));
            var shown=Texts(permissions);
            Check(shown.Contains("Read all users' full profiles") && shown.Contains("Application") && shown.Contains("Granted") && shown.Contains("Delegated") && shown.Contains("Requested") && Array.IndexOf(shown,"User.Read.All")<Array.IndexOf(shown,"User.Read"),
                "API permissions show names, types and consent, with application permissions first");
            Check(Inside<TextBlock>(permissions).Any(t=>t.Inlines.OfType<System.Windows.Documents.Run>().Any(r=>r.Text.Contains("Not found in this tenant"))),"An API that isn't in the tenant keeps its ID and says so");
            if(drawing){window.AppScroll.ScrollToVerticalOffset(190);Render("app-permissions.png");}
            Inside<Button>(permissions).Single(b=>Equals(b.Content,"Check consent")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(()=>!Texts(permissions).Contains("Requested"));
            Check(Texts(permissions).Contains("Not granted"),"Delegated consent is read only when asked");
            var sections=window.AppSections.Children.OfType<Expander>().ToArray();
            foreach(var section in sections)section.IsExpanded=true;
            Check(Texts(Section("Authentication")).Any(t=>t.Contains("https://portal.example.org/signin")) && Texts(Section("IDs and ownership")).Contains(((InventoryItem)window.InventoryList.SelectedItem).Id),"Redirect URLs and IDs are in their own sections");
            if(drawing)Render("app-sections.png",null,1366,1500);
            foreach(var section in sections)section.IsExpanded=false;
            window.AppScroll.ScrollToTop();
            var app=(InventoryItem)window.InventoryList.SelectedItem;
            var gated=new InventoryItem(Graph.Apps,Guid.NewGuid().ToString(),"Staff portal","OIDC",new(app.Fields){["Assignment required"]="true",["Enabled"]="false",["User flows"]="None listed"});
            window.PresentInventory(inventory with{Items=[..inventory.Items,gated]});
            window.InventoryList.SelectedItem=gated;
            Settle(()=>window.AccessSummary.Text.StartsWith("1 group"));
            Check(window.AccessSummary.Text=="1 group and 1 person can sign in" && Chip(window.AccessChip)=="Assignment required: Yes" && Chip(window.FlowChip)=="None" && Equals(window.ChangeFlow.Content,"Assign flow") && AppChips()[0]=="Disabled" &&
                Equals(Section("API permissions").Tag,"None") && !Shown("ExpireStrip"),"An app that needs assignment says how many can sign in");
            Check(gated.Alerts.Single().Text=="Disabled" && app.Alerts.Single() is {Text:"Secret expired",Look:"Bad"} && app.Line.Contains("Customer sign-up"),"The list shows chips only for problems");
            if(drawing)Render("app-gated.png",null,1366,768);
            Check(MainWindow.EntraPage(app).EndsWith("/appId/"+app.Id) && MainWindow.EntraPage(app).StartsWith("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/"),"Open in Entra goes to this app");
            window.PresentInventory(inventory);
            window.InventorySearch.Text="Customer portal";
        }

        void CheckMfaGuide()
        {
            bool render=drawing;
            var (tenant,live)=Task.Run(MfaChecks.Connect).GetAwaiter().GetResult();
            window.UseDirectory(tenant);
            bool Says(string text)=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains(text));
            void Press(string name)=>Inside<Button>(window.GuideBody).Single(b=>Named(b)==name || Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string Tags(string card)=>string.Join("",Inside<Border>(Inside<System.Windows.Controls.Primitives.ToggleButton>(window.GuideBody).Single(b=>Named(b)==card)).Where(b=>b.Tag is Tone).Select(b=>((TextBlock)b.Child).Text+";"));
            var flow=new InventoryItem(Graph.Flows,Guid.NewGuid().ToString(),"Email code sign-up","User flow",new()){ProviderKeys=[FlowSpec.Otp]};
            InventoryItem App(Guid id,string name,string redirect)=>new(Graph.Apps,id.ToString(),name,"OIDC",new(){["Enterprise object"]=Guid.NewGuid().ToString(),["Application object"]=Guid.NewGuid().ToString(),["Enabled"]="true",["Assignment required"]="false",["User flows"]="None listed",[redirect]="https://app.example"});
            var portal=App(MfaChecks.Portal,"Customer portal","Web redirects");
            var shop=App(MfaChecks.Shop,"Shop","SPA redirects");
            var codes=App(MfaChecks.Codes,"Code app","Web redirects");
            codes.Fields["User flows"]="Email code sign-up";
            codes.Related.Add(flow);
            flow.Related.Add(codes);
            void Load(){window.PresentInventory(new Inventory(tenant.Tenant,DateTimeOffset.UtcNow,[portal,shop,codes,flow],new()));window.ShowApps();}
            string Line(InventoryItem app){window.InventoryList.SelectedItem=window.InventoryList.Items.Cast<InventoryItem>().Single(i=>i.Id==app.Id);return Chip(window.MfaChip)+" / "+window.CheckMfa.Content;}
            Load();
            Check(Line(portal)=="Not checked / Check MFA","An app starts with one MFA button");
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Line(portal)=="Not guaranteed / Set up MFA","With security defaults, the app offers to set up MFA");
            if(render)Render("mfa-app-defaults.png",null,1366,768);

            // The guide.
            live.Sms=false;
            Load();
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Click("CheckMfa");
            Check(Steps()=="Choose > Switch over" && Tags("Security defaults")=="Current;" && Tags("MFA unless excluded")=="Recommended;" && Tags("MFA if included")=="Not recommended;" && !Offered("Your own policies") && !window.GuideNext.IsEnabled,"The guide shows three options, and marks the current one");
            if(render){Render("mfa-1.png",null,1366,768);Render("mfa-1-small.png",null,930,700);}
            Pick("Security defaults");
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="Security defaults stay on" && Equals(window.GuideNext.Content,"Finish"),"Keeping security defaults changes nothing");
            Click("GuideBack");
            Pick("MFA unless excluded");
            Check(Steps()=="Choose > Apps > Accounts > Review > Switch over","A policy adds its own steps");
            Click("GuideNext");
            Check(Says("2 of 3 apps are ready") && Offered("Leave out Code app") && !window.GuideNext.IsEnabled && window.GuideNeeds.Text.Contains("leave these apps out"),"An app whose customers only have email codes is found before anything is created");
            if(render)Render("mfa-2.png",null,1366,768);
            live.Sms=true;
            Press("Check again");
            Settle(()=>Says("All 3 apps are ready"));
            Check(window.GuideNext.IsEnabled,"Turning on SMS clears the problem");
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Add an emergency account","Emergency accounts are asked for");
            Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Name or sign-in name of an admin account").Text="rescue";
            Press("Search");
            Settle(()=>Says("Rescue One"));
            Check(Inside<Button>(window.GuideBody).Single(b=>Named(b)=="Leave out Rescued Customer") is {IsEnabled:false} && Says("A customer account"),"A customer account can't be an emergency account");
            Press("Leave out Rescue One");
            Check(window.GuideNext.IsEnabled && Says("Add a second account"),"One account is enough to continue, and two are suggested");
            if(render)Render("mfa-3.png",null,1366,768);
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="Create the policy in report-only mode?" && Says("Everyone, in every app") && Says("Rescue One") && live.Policies.Count==0 && Equals(window.GuideNext.Content,"Create in report-only mode"),"The review says who is covered before anything is created");
            if(render)Render("mfa-4.png",null,1366,768);
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Switch over when you’re ready");
            Check(live.State(MfaSetup.Everywhere)=="enabledForReportingButNotEnforced" && live.Defaults && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Confirm the admin sign-in first","The policy waits in report-only mode");
            if(render)Render("mfa-5.png",null,1366,768);
            Click("GuideExit");
            Check(Line(portal)=="Report-only / Switch over","The app page leads back to the switch");
            Click("CheckMfa");
            Settle(()=>Shown("GuideBar") && window.GuideQuestion.Text=="Switch over when you’re ready");
            Pick("An admin signed in with MFA");
            string asked="";
            window.Answering=(title,message,_)=>{asked=title+message;return false;};
            Click("GuideNext");
            Check(live.Defaults && !live.AnyOn && asked.Contains("Security defaults: off") && asked.Contains("gap of a few seconds") && asked.Contains(MfaSetup.Everywhere) && asked.Contains("Rescue One"),"The switch has its own confirmation");
            window.Answering=(_,_,_)=>true;
            // The policy can't be turned on.
            live.Restart();
            (live.FaultAt,live.Kind,live.Lasting)=(1,MfaChecks.Fault.Refused,false);
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="The switch was undone");
            Check(live.Defaults && !live.AnyOn && Says("Security defaults are back on"),"A failed switch says that the tenant is protected as before");
            if(render)Render("mfa-undone.png",null,1366,768);
            live.Restart();
            (live.FaultAt,live.Kind,live.Lasting)=(1,MfaChecks.Fault.Refused,true);
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Nothing may be asking for MFA");
            Check(!live.Protected && Says("Turn them on now") && Offered("Open Entra   ↗"),"The worst case is a clear warning with the next step");
            if(render)Render("mfa-alarm.png",null,1366,768);
            live.Restart();
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Every app needs MFA now");
            Check(!live.Defaults && live.State(MfaSetup.Everywhere)=="enabled" && Equals(window.GuideNext.Content,"Finish") && Offered("Go back to security defaults…"),"Trying again completes the switch");
            if(render)Render("mfa-done.png",null,1366,768);
            Click("GuideNext");

            // One app.
            Check(Shown("Explorer") && Line(shop)=="Required / Exclude this app","With MFA unless excluded, an app can be left out from its page");
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)=="Excluded");
            Check(Line(shop)=="Excluded / Require MFA again" && Line(portal)=="Required / Exclude this app","Only that app is left out");
            window.Answering=(title,message,_)=>{asked=title+message;return false;};
            Line(portal);
            Click("CheckMfa");
            Check(asked.Contains("Exclude this app from MFA?") && asked.Contains("Customer portal"),"Leaving an app out is confirmed");
            window.Answering=(_,_,_)=>true;
            if(render){Line(shop);Render("mfa-app-excluded.png",null,1366,768);}
            Line(shop);
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)=="Required");
            window.ShowApps(("MFA","Required"));
            Check(window.InventoryList.Items.Count==3,"The MFA filter uses the same answers");
            window.ShowApps();

            live.Sms=false;
            Load();
            Line(codes);
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Line(codes)=="Can’t be completed / Exclude this app","An app whose customers can't pass MFA can be left out right away");
            live.Sms=true;
            Load();
            Line(shop);
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");

            // The change is sent, but Entra can't be read afterwards.
            window.Answering=(_,_,_)=>{live.ReadsFailAfterWrite=true;return true;};
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Required");
            Check(Line(shop)=="Couldn’t be read / Try again","After a change that can't be read back, the old answer is gone");
            live.ReadsFailAfterWrite=live.ReadsFail=false;
            window.Answering=(_,_,_)=>true;
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)=="Excluded");
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)=="Required");

            // Back to security defaults, then only chosen apps.
            Click("NavAuthentication");
            Inside<Button>(window.AuthPolicyTools).Single(b=>Equals(b.Content,"Set up MFA")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(()=>Shown("GuideBar"));
            Pick("Security defaults");
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="Go back to security defaults?" && Equals(window.GuideNext.Content,"Turn on security defaults…"),"Security defaults can be chosen again");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Security defaults are on again");
            Check(live.Defaults && !live.AnyOn,"The policy is paused and security defaults are on");
            Click("GuideBack");
            Pick("MFA if included");
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Choose at least one app" && Says("A second policy covers the admin portals"),"MFA if included asks for apps");
            Pick("Shop");
            if(render)Render("mfa-chosen.png",null,1366,768);
            Click("GuideNext");
            Check(Says("Rescue One") && window.GuideNext.IsEnabled,"Emergency accounts are kept from the earlier policy");
            Press("Remove Rescue One");
            Check(!window.GuideNext.IsEnabled,"Without an emergency account, the guide asks again");
            Pick("I don’t have emergency accounts yet");
            Click("GuideNext");
            Check(Says("Require MFA for admin portals") && Says("Everyone, in Shop"),"Both policies are listed before they are created");
            if(render)Render("mfa-chosen-review.png",null,1366,768);
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Switch over when you’re ready");
            Pick("An admin signed in with MFA");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="The chosen apps need MFA now");
            Click("GuideExit");
            window.ShowApps();
            Check(Line(shop)=="Required / Remove this app" && Line(portal)=="Not required / Add this app","With MFA if included, each app can be added or removed");

            // Someone else's policy.
            live.Policies.Clear();
            live.Policies["x"]=System.Text.Json.Nodes.JsonNode.Parse(PeopleChecks.Policy("House rules").GetRawText())!.AsObject();
            live.Policies["x"]["id"]="x";
            live.Defaults=false;
            Load();
            Line(portal);
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Line(portal)=="Required / Details","Your own policies are explained, not edited");
            Click("NavAuthentication");
            Inside<Button>(window.AuthPolicyTools).Single(b=>Equals(b.Content,"Set up MFA")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(()=>Shown("GuideBar"));
            Check(Tags("Your own policies")=="Current;" && Inside<RadioButton>(window.GuideBody).Single(b=>Named(b)=="Security defaults") is {IsEnabled:false},"Your own policies are the current approach, and security defaults say why they aren't possible");
            if(render)Render("mfa-own.png",null,1366,768);
            Click("GuideExit");
            live.Policies.Clear();
            Load();
            Line(portal);
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Line(portal)=="No MFA / Set up MFA","A tenant where nothing asks for MFA says so");
            window.Answering=null;
            Click("NavOverview");
        }

        static IEnumerable<T> Descendants<T>(DependencyObject parent) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                if(child is T match)yield return match;
                foreach(var nested in Descendants<T>(child))yield return nested;
            }
        }
        TextBox Box(string name)=>Inside<TextBox>(window.GuideBody).Single(b=>Named(b)==name);
        void Press(string name)=>Inside<Button>(window.GuideBody).Single(b=>Named(b)==name || Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool Says(string text)=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains(text));

        void CheckHiding(Graph directory)
        {
            string Line(TextBlock line)=>string.Concat(line.Inlines.Select(i=>i is System.Windows.Documents.Hyperlink link?((System.Windows.Documents.Run)link.Inlines.FirstInline).Text:((System.Windows.Documents.Run)i).Text));
            window.HideUnusable.IsChecked=true;
            window.HideUnusable.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(!Shown("FindUsers") && !Shown("CreateUsers") && Shown("UsernameGuide") && Shown("HiddenTools") && Line(window.HiddenTools).StartsWith("6 tools are hidden because this app registration can’t use them fully."),"Hiding leaves the tools that work, and says how many are gone");
            if(drawing)Render("access-hidden.png",null,930,700);
            Click("NavGroups");
            Check(!Shown("HandGroups") && !Shown("SmartGroups") && Line(window.HiddenTools).StartsWith("6 tools"),"A page without usable tools says so");
            if(drawing)Render("access-hidden-groups.png");
            var link=window.HiddenTools.Inlines.OfType<System.Windows.Documents.Hyperlink>().Single();
            link.RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
            Check(window.HideUnusable.IsChecked==false && Shown("OpenGroups") && !Shown("HiddenTools"),"The line brings them back");
            window.PresentInventory(new Inventory(directory.Tenant,DateTimeOffset.UtcNow,[],new()));
            foreach(string page in new[]{"Overview","Config","Authentication","Applications"})
            {
                Click("Nav"+page);
                if(drawing)Render($"access-{page.ToLowerInvariant()}.png");
            }
            Click("NavOverview");
            Check(AccessPrompt.GetAccess(window.TaskCreate)==ToolAccess.ReadOnly && AccessPrompt.GetAccess(window.TaskConvert)==ToolAccess.Missing && AccessPrompt.GetAccess(window.OpenReports)==ToolAccess.Missing,"Shortcuts on Overview and Configuration carry the same marks");
            Click("NavUsers");
            Check(Shown("FindUsers") && Shown("CreateUsers"),"Every tool is back");
        }

        void CheckGroupsOffline()
        {
            var pilot=new DirectoryChoice(Guid.Parse("55555555-5555-5555-5555-555555555555"),"Pilot members");
            DirectoryPicker Picker()=>Inside<DirectoryPicker>(window.GuideBody).Single();
            Click("OpenMembership");
            Check(Shown("GuidePage") && window.GuideQuestion.Text=="Which group should they join?" && window.GuideNeeds.Text=="Choose a group" && Steps()=="Groups > People > Check > Done","Adding members starts with the group");
            var picker=Picker();
            picker.Configure(Guid.NewGuid(),LookupKind.SecurityGroups);
            picker.ShowChoices([pilot]);
            picker.SelectChoice(pilot);
            Check(Offered("Take off the list Pilot members") && window.GuideNext.IsEnabled,"Choosing a group adds it");
            Picker().Text=pilot.Identifier;
            Check(window.Status.Text.Contains("already in the list") && Picker().Text=="" && Says("1 group"),"The same group isn’t added twice");
            Picker().Text=Guid.NewGuid().ToString();
            Check(Says("2 groups") && Offered("Take off the list Group by ID"),"A pasted object ID adds another group");
            if(drawing)Render("members-1.png");
            Click("GuideNext");
            Pick("One person");
            Check(window.GuideNeeds.Text=="Connect a tenant to continue","Finding a person needs a tenant");
            Pick("A list of people");
            Check(window.GuideNeeds.Text=="Choose a file","A list needs a file");
            window.LoadMembers(Csv("members.csv","Name,Email","Ana,ana@example.org","Ben,ben@example.org"));
            Check(window.GuideNext.IsEnabled && Says("2 rows"),"The email column is found");
            if(drawing)Render("members-2.png");
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="The list looks right" && Says("2 people for 2 groups") && Offered("Save as PowerShell…") && !window.GuideNext.IsEnabled && window.GuideNeeds.Text.StartsWith("Connect a tenant"),"Without a tenant the list is checked and can be saved as a script");
            if(drawing)Render("members-offline.png");
            Click("GuideBack");
            window.LoadMembers(Csv("members.csv","Email","ana@example.org","ANA@example.org"));
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text.StartsWith("Duplicate"),"A repeated person is caught before the next step");
            Click("GuideExit");
            Check(Shown("Home") && Shown("GroupCatalog"),"Leaving returns to Groups");
            Click("OpenRemoval");
            Check(window.GuideQuestion.Text=="Which group should they leave?" && Offered("Take off the list Pilot members")==false,"Removing starts empty");
            Click("GuideExit");
            Click("OpenGroups");
            Check(window.GuideQuestion.Text=="What do you want to create?" && window.GuideNeeds.Text=="Choose an option","Creating asks for one or several");
            Pick("One group");
            Box("Group name").Text="Équipe Portail & Co";
            Check(Box("Short name").Text=="equipe-portail-co" && window.GuideNext.IsEnabled,"A short name is suggested");
            Box("Short name").Text="not allowed";
            Check(window.GuideNeeds.Text.StartsWith("This group needs a 1–64 character alias"),"A short name that Entra refuses is explained");
            Box("Short name").Text="portail";
            Box("Group name").Text="Portail";
            Check(Box("Short name").Text=="portail","A typed short name stays");
            if(drawing)Render("new-group.png");
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="The name can be used" && !window.GuideNext.IsEnabled,"One name is checked offline");
            Click("GuideBack");
            Pick("Several groups");
            window.AppendGroups([new("Partner Portal","partner-portal"),new("Customer Support","customer-support")]);
            Check(window.GuideNext.IsEnabled && Shown("GroupCreate"),"Imported groups are ready");
            Click("AddGroup");
            Check(window.GuideNeeds.Text.StartsWith("Row 3 needs a display name"),"An empty row is named");
            var root=(FrameworkElement)window.Content;
            root.Measure(new Size(1100,800));
            root.Arrange(new Rect(0,0,1100,800));
            root.UpdateLayout();
            var draft=window.GroupDrafts.ItemContainerGenerator.ContainerFromIndex(2);
            var edits=Descendants<TextBox>(draft).ToArray();
            edits[0].Text="Regional managers";
            edits[1].Text="regional-managers";
            Check(window.GuideNext.IsEnabled,"Typing completes the row");
            if(drawing){Render("bulk-groups.png");Render("bulk-groups-small.png",null,930,700);}
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="The list looks right" && Offered("Save as PowerShell…"),"Imported and typed groups are checked together");
            Click("GuideBack");
            Descendants<Button>(window.GroupDrafts.ItemContainerGenerator.ContainerFromIndex(2)??draft).First(b=>Equals(b.Content,"Remove")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.GroupDrafts.Items.Count==2 && window.DraftCount.Text=="2 groups","Remove only drops that row");
            Click("GuideExit");
            Click("OpenGroups");
            Check(window.GroupDrafts.Items.Count==1 && window.GuideNeeds.Text=="Choose an option","Leaving clears the list");
            Click("GuideExit");
        }

        // Usernames follow what the tenant allows.
        void CheckUsernames()
        {
            bool render=drawing;
            var (tenant,live)=Task.Run(PeopleChecks.Connect).GetAwaiter().GetResult();
            live.Names=false;
            window.UseDirectory(tenant);
            string Text()=>string.Join("\n",Inside<TextBlock>(window.GuideBody).Select(t=>new System.Windows.Documents.TextRange(t.ContentStart,t.ContentEnd).Text));
            bool Link(string name)=>Inside<TextBlock>(window.GuideBody).SelectMany(t=>t.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Any(l=>l.Inlines.OfType<System.Windows.Documents.Run>().Any(r=>r.Text==name));
            bool Field(string name)=>Inside<TextBox>(window.GuideBody).Any(b=>Named(b)==name);
            void Form(){Click("CreateUsers");Pick("One customer");Click("GuideNext");Settle(()=>window.GuideQuestion.Text!="Who do you want to create?");Pick("Email and password");Click("GuideNext");}
            Click("NavUsers");
            Form();
            Check(live.NameReads==0 && Field("Username") && Text().Contains("hasn’t checked"),"The app never looks without the permission, and says it hasn’t");
            Click("GuideExit");
            tenant.Learn(["SignInIdentifier.Read.All"]);
            Form();
            Check(live.NameReads==1 && window.Usernames==false && !Field("Username") && Text().Contains("can’t sign in with a username yet") && Link("Turn on usernames"),"The field is left out when usernames are off");
            if(render)Render("names-one.png");
            Click("GuideExit");
            Click("CreateUsers");
            Pick("Help me prepare a CSV");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text!="Who do you want to create?");
            Pick("Email and password");
            Click("GuideNext");
            Check(!Text().Contains("Username or alias") && Link("Turn on usernames"),"The template leaves out usernames too");
            if(render)Render("names-template.png");
            Click("GuideExit");
            // A file with usernames
            string people=Csv("names.csv","AccountType,Email,DisplayName,Username","Password,gil@example.org,Gil,gil_1","Password,hal@example.org,Hal,","Password,ida@example.org,Ida,ida_1");
            void Import(){Click("CreateUsers");Pick("I already have a CSV");Click("GuideNext");Settle(()=>window.GuideQuestion.Text=="Choose your CSV");window.LoadUsers(people);Settle(()=>window.GuideNext.IsEnabled);Click("GuideNext");}
            Import();
            Check(window.GuideQuestion.Text=="Check the columns" && Text().Contains("usernames for 2 people, but usernames are turned off") && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Usernames are turned off in this tenant" && Offered("Turn on usernames…"),"A file with usernames stops until it is solved");
            if(render)Render("names-blocked.png");
            Press("Create them without usernames");
            Check(window.GuideNext.IsEnabled && !Text().Contains("turned off") && !window.Extras().Any(f=>f.Name=="Username"),"The usernames can be left out");
            Click("GuideExit");
            Import();
            Check(!window.GuideNext.IsEnabled,"The choice is made for each file");
            live.Refuse=403;
            var turning=window.AllowUsernames();
            Settle(()=>turning.IsCompleted);
            Check(window.Usernames==false && window.Status.Text.Contains("Authentication Policy Administrator"),"A refused change names the role it needs");
            live.Refuse=0;
            live.Writes.Clear();
            turning=window.AllowUsernames();
            Settle(()=>turning.IsCompleted);
            Check(live.Writes.SequenceEqual(["PATCH identity/signInIdentifiers/Username"]) && live.LastPatch.EnumerateObject().Select(p=>p.Name).Order().SequenceEqual(["@odata.type","isEnabled","name"]) && live.LastPatch.GetProperty("@odata.type").GetString()=="#microsoft.graph.exampleIdentifier","Only the switch is changed");
            Check(window.Usernames==true && window.GuideNext.IsEnabled && !Text().Contains("turned off") && window.Extras().Any(f=>f.Name=="Username"),"Once turned on, the file goes ahead with its usernames");
            Click("GuideExit");
            // Update
            live.Names=false;
            window.SetUsernames(false);
            Click("UpdateProfiles");
            Pick("I already have a CSV");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text!="Who do you want to change?");
            window.LoadUpdateFile(Csv("rename.csv","Email,Username","ana@example.org,ana_2"));
            Settle(()=>window.GuideNext.IsEnabled);
            Click("GuideNext");
            Check(Text().Contains("usernames for 1 person, but") && window.GuideNeeds.Text=="Usernames are turned off in this tenant","An update with usernames stops too");
            if(render)Render("names-update.png");
            Press("Leave out the usernames");
            Check(window.GuideNeeds.Text=="Match at least one column","Without them, nothing is left to update");
            Click("GuideExit");
            // Someone who already has one
            Click("FindUsers");
            Pick("Inspect one user");
            Click("GuideNext");
            Box("Name, email, username or object ID").Text="ana@example.org";
            Press("Search");
            Settle(()=>Says("1 person"));
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Ana Silva");
            Check(Field("Username") && Text().Contains("doesn’t work for sign-in"),"An existing username is shown with a note");
            if(render)Render("names-person.png",null,1100,1600);
            Click("GuideExit");
            // Another tenant is never assumed to be the same
            var next=Task.Run(PeopleChecks.Connect).GetAwaiter().GetResult();
            window.UseDirectory(next.Graph);
            next.Graph.Learn(["SignInIdentifier.Read.All"]);
            Form();
            Check(next.Fake.NameReads==1 && Field("Username") && Text().Contains("hasn’t checked"),"A setting that can’t be read stays unknown and blocks nothing");
            Click("GuideExit");
        }

        // One person or one group, without a file.
        void CheckOneOrMany()
        {
            bool render=drawing;
            var (tenant,live)=Task.Run(PeopleChecks.Connect).GetAwaiter().GetResult();
            window.UseDirectory(tenant);
            window.SetAttributes([new(-1,PeopleChecks.Tier),new(-1,PeopleChecks.Level,"Integer")]);
            void Find(string text)
            {
                Box("Name, email, username or object ID").Text=text;
                Press("Search");
                Settle(()=>Says("1 person"));
            }
            // Create
            Click("NavUsers");
            Click("CreateUsers");
            Pick("One customer");
            Check(Steps()=="Start > Sign-in > Details > Check > Done" && window.GuideNext.IsEnabled,"One customer needs no file steps");
            if(render)Render("create-one-1.png");
            Click("GuideNext");
            Pick("Email code");
            Pick("Email and password");
            Click("GuideNext");
            Check(window.GuideNeeds.Text=="Enter an email address","The form starts with the email address");
            Box("Email").Text="ana@example.org";
            Box("First name").Text="Dana";
            Box("Last name").Text="Reyes";
            Check(Box("Display name").Text=="Dana Reyes" && window.GuideNext.IsEnabled,"The display name follows the first and last name");
            Box("Display name").Text="Dana R.";
            Box("Last name").Text="Reyes-Lopez";
            Check(Box("Display name").Text=="Dana R.","A typed display name stays");
            foreach(var fold in Inside<Expander>(window.GuideBody))fold.IsExpanded=true;
            Box("Level").Text="high";
            Check(window.GuideNeeds.Text=="Level: whole number","A wrong value says what is allowed");
            Box("Level").Text="3";
            Box("City").Text="Oslo";
            if(render){Render("create-one-2.png",null,1100,1300);Render("create-one-2-small.png",null,930,700);}
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Someone already signs in with this email");
            Check(!window.GuideNext.IsEnabled && Offered("Open this person") && !Says("Dana R.") && live.Writes.Count==0,"An existing customer is found before anything is created");
            if(render)Render("create-one-existing.png");
            Click("GuideBack");
            Check(Box("Level").Text=="3" && Box("City").Text=="Oslo","Going back keeps the form");
            Box("Email").Text="dana@example.org";
            Box("Username").Text="dana_7";
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Create Dana R.?");
            Check(Says("Or with the username dana_7") && Says("Oslo") && Says("strong random one that nobody sees") && Equals(window.GuideNext.Content,"Create customer") && live.Writes.Count==0,"The check shows what is stored and who sets the password");
            if(render)Render("create-one-3.png");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Dana R. was created");
            var sent=live.LastBody;
            Check(live.Writes.SequenceEqual(["POST users"]) && sent.GetProperty("displayName").GetString()=="Dana R." && sent.GetProperty("mail").GetString()=="dana@example.org" && sent.GetProperty("city").GetString()=="Oslo" && sent.GetProperty(PeopleChecks.Level).GetInt32()==3 &&
                sent.GetProperty("identities").GetArrayLength()==2 && sent.GetProperty("passwordProfile").GetProperty("password").GetString()!.Length==24,"Exactly one account is sent, with every detail and a random password");
            Check(Offered("Write the email   →") && Says("Send a welcome email") && !Inside<TextBox>(window.GuideBody).Any(),"A new customer comes with an email to send, without gaps to fill in by hand");
            Press("Write the email   →");
            Check(window.SetupTitle.Text=="Email your customers" && Steps()=="Email > Look > Message > Send" && window.GuideNext.IsEnabled && Equals(window.GuideExit.Content,"Back to create users"),"One customer goes straight to the templates");
            Click("GuideExit");
            Check(window.GuideQuestion.Text=="Dana R. was created" && window.SetupTitle.Text=="Create users" && Offered("Open this person"),"Leaving the email returns to the new customer");
            if(render)Render("create-one-4.png");
            Press("Open this person");
            Settle(()=>window.GuideQuestion.Text=="Dana R." && window.SetupTitle.Text=="Find users");
            Check(Box("City").Text=="Oslo","The new customer opens for more changes");
            Click("GuideExit");
            Click("CreateUsers");
            Pick("One customer");
            Click("GuideNext");
            Pick("Email code");
            Click("GuideNext");
            Check(Offered("Keep that possible"),"One email code customer can stay able to switch too");
            Click("GuideNext");
            Check(!Inside<TextBox>(window.GuideBody).Any(b=>Named(b)=="Username"),"Email code customers have no username");
            Box("Email").Text="eli@example.org";
            Box("Display name").Text="Eli";
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Create Eli?");
            Check(Says("Can switch to a password later"),"The last check says that switching stays possible");
            live.LoseAnswers=true;
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Eli may not have been created");
            Check(Says("Search for this email address in Find users") && !Offered("Create another customer"),"A lost answer is never called a success or a failure");
            if(render)Render("create-one-lost.png");
            live.LoseAnswers=false;
            Click("GuideNext");
            Check(Shown("UserCatalog"),"Finishing returns to Users");
            Click("CreateUsers");
            Pick("One customer");
            Click("GuideNext");
            Pick("Work account from another organization");
            Click("GuideNext");
            Box("Email").Text="kim@example.org";
            Box("Display name").Text="Kim";
            Check(window.GuideNeeds.Text=="Enter the home tenant and object ID","A work account needs its home tenant");
            Box("Home tenant").Text="fabrikam.onmicrosoft.com";
            Box("Object ID there").Text=Guid.NewGuid().ToString();
            Check(window.GuideNext.IsEnabled,"A complete work account can be checked");
            if(render)Render("create-one-work.png");
            window.UseDirectory(PeopleChecks.Connect().GetAwaiter().GetResult().Graph);
            Check(window.GuideQuestion.Text=="Who is it?" && Box("Email").Text=="kim@example.org","Switching tenants keeps the form and drops any check");
            window.UseDirectory(tenant);
            Click("GuideExit");

            // Emails without creating anyone
            Click("MailUsers");
            Check(Steps()=="Email > People > Look > Message > Send" && !window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Choose one, or create your own" && Offered("Create your own   →") && !Says("How do they sign in?"),"From the Users page, the first choice is what to send");
            if(render)Render("email-start.png",null,1100,760);
            Press("Create your own   →");
            Check(window.GuideQuestion.Text=="Who gets this email?" && window.GuideNeeds.Text=="Choose an option","An email of your own goes straight on to the people");
            Pick("I’ll supply the list");
            Check(window.GuideNeeds.Text=="Enter at least one email address" && !Says("How do they sign in?"),"A general email doesn’t ask how people sign in");
            Box("Email addresses").Text="Alex Rivera <alex@example.org>\nsam@example";
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Check “sam@example”","A wrong address is named");
            Box("Email addresses").Text="Alex Rivera <alex@example.org>\nsam@example.org";
            Check(window.GuideNext.IsEnabled && Says("2 people"),"Typed people can get an email");
            if(render)Render("email-people.png",null,1100,760);
            Click("GuideNext");
            Check(Steps().StartsWith("Email > People") && window.GuideQuestion.Text=="Who is it from?" && window.GuideNext.IsEnabled && !Inside<TextBox>(window.GuideBody).Any(b=>Named(b)=="Name of the app" && b.IsVisible),"An email without an app doesn’t ask for one");
            if(render)Render("email-look.png",null,1100,860);
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Enter a subject","A blank email starts with its subject");
            if(render)Render("email-blank.png",null,1250,1000);
            Box("Subject").Text="We are moving";
            Check(window.GuideNeeds.Text=="Write your message","A greeting alone isn’t a message");
            Box("Message").Text="Hello {name},\n\nOur office moves in May. See https://example.org/move.";
            Check(window.GuideNext.IsEnabled && Says("Hello Alex Rivera,") && !Inside<ComboBox>(window.GuideBody).Any(b=>Named(b)=="Kind of account"),"Your own words are all it takes");
            var part=Inside<CheckBox>(window.GuideBody).Single(b=>Equals(b.Content,"Show a button"));
            part.IsChecked=true;
            part.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(!window.GuideNext.IsEnabled && Box("Text of the button").Text=="Read more","A button asks for its link");
            Box("Link of the button").Text="https://example.org/move";
            Check(window.GuideNext.IsEnabled,"The button can open any page");
            if(render)Render("email-own.png",null,1250,1100);
            var steps=Inside<CheckBox>(window.GuideBody).Single(b=>Equals(b.Content,"Show the steps to sign in"));
            steps.IsChecked=true;
            steps.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(window.GuideNeeds.Text=="Enter the name of your app" && Inside<ComboBox>(window.GuideBody).Any(b=>Named(b)=="How they sign in"),"Adding the steps asks how people sign in, right there");
            Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="How they sign in").SelectedItem="With an email code";
            Check(Says("You get a new code each time"),"The steps follow the answer");
            if(render)Render("email-own-steps.png",null,1250,1300);
            Click("GuideExit");
            Check(!Shown("GuidePage"),"Leaving closes the emails");

            // Everyone in a group
            live.Join(PeopleChecks.Beta,PeopleChecks.Ana);
            live.Join(PeopleChecks.Beta,PeopleChecks.Ben);
            live.Join(PeopleChecks.Beta,PeopleChecks.Root);
            Click("MailUsers");
            Pick("Welcome");
            Click("GuideNext");
            Pick("I’ll supply the list");
            Check(Says("How do they sign in?"),"An email with the steps asks how typed people sign in");
            if(render)Render("email-people-steps.png",null,1100,900);
            Pick("Select a group");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Choose a group" && !Says("How do they sign in?"),"The accounts in a group already say how they sign in");
            if(render)Render("email-group-empty.png",null,1100,760);
            Inside<DirectoryPicker>(window.GuideBody).Single().SetCreated(new(PeopleChecks.Beta,"Beta testers"));
            Settle(()=>window.GuideNext.IsEnabled);
            Check(Says("1 person gets this email") && Inside<Expander>(window.GuideBody).Any(f=>Equals(f.Header,"Left out")),"A group fills in its people and says who is left out");
            foreach(var fold in Inside<Expander>(window.GuideBody).ToArray())fold.IsExpanded=true;
            window.UpdateLayout();
            Check(Says("ana@example.org") && Says("Ben Ode") && Says("Sign-in is turned off") && Says("Not a customer account"),"Everyone in the group is accounted for");
            if(render)Render("email-group.png",null,1100,900);
            Pick("I’ll supply the list");
            Check(!window.GuideNext.IsEnabled,"A list doesn’t keep the people of the group");
            Pick("Select a group");
            Check(window.GuideNext.IsEnabled && Says("1 person gets this email"),"Coming back to the group keeps it");
            window.UseDirectory(PeopleChecks.Connect().GetAwaiter().GetResult().Graph);
            Check(window.GuideQuestion.Text=="Who gets this email?" && !window.GuideNext.IsEnabled && !Says("ana@example.org"),"Another tenant never keeps the people of a group");
            window.UseDirectory(tenant);
            Click("GuideExit");
            foreach(var person in new[]{PeopleChecks.Ana,PeopleChecks.Ben,PeopleChecks.Root})live.Quit(PeopleChecks.Beta,person);

            // Several customers, and what to tell them
            Click("CreateUsers");
            Pick("I already have a CSV");
            Click("GuideNext");
            window.LoadUsers(Csv("tell.csv","AccountType,Email,DisplayName","Password,fay@example.org,Fay","EmailOTP,gus@example.org,Gus"));
            Settle(()=>window.GuideNext.IsEnabled);
            Check(!Steps().Contains("Tell them"),"There is nothing to tell before accounts exist");
            while(!Shown("Workflow"))Click("GuideNext");
            Settle(()=>window.Apply.IsEnabled);
            var creating=window.Process(true);
            Settle(()=>creating.IsCompleted);
            Check(Shown("TellCustomers") && !Shown("Apply") && Steps().EndsWith("Check and create > Tell them") && window.Table.Items.Cast<Result>().All(r=>r.Status=="Created"),"After creating, the next step is what to tell customers");
            if(render)Render("create-made.png");
            Click("TellCustomers");
Check(Shown("GuidePage") && Says("Send 2 welcome emails") && Says("They enter their email address and get a new code each time.") && Says("They choose Forgot password"),"The last step offers one email for every new customer");
            if(render)Render("create-tell.png",null,1100,700);
            {
                Press("Write the email   →");
                Check(Offered("Welcome") && Offered("Announcement") && !Says("Your templates") && window.GuideNext.IsEnabled,"Four examples are ready to use");
                if(render)Render("email-1.png");
                Click("GuideNext");
                Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Enter the name of your app" && Box("Organization").Text!="","The tenant's name is filled in, and the app is asked for");
                Box("Name of the app").Text="Shop";
                Box("Address").Text="shop.example.org";
                Check(window.GuideNeeds.Text=="The app’s address starts with https://","The address has to be complete");
                Box("Address").Text="https://shop.example.org/";
                Box("Organization").Text="Contoso";
                Box("Who can help").Text="help@example.org";
                string picture=Path.Combine(AppContext.BaseDirectory,"logo-fixture.png");
                {
                    var shape=new DrawingVisual();
                    using(var pen=shape.RenderOpen()){pen.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x12,0x6C,0x69)),null,new Rect(0,0,400,300),60,60);pen.DrawEllipse(Brushes.White,null,new Point(200,150),90,90);}
                    var image=new RenderTargetBitmap(400,300,96,96,PixelFormats.Pbgra32);
                    image.Render(shape);
                    var encoder=new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(image));
                    using var file=File.Create(picture);
                    encoder.Save(file);
                }
                window.UseLogo(picture);
                Check(window.Status.Text=="Logo added." && Offered("Change logo…"),"A logo is made small enough for an email");
                Press("Teal");
                Check(Box("Color code").Text=="#126C69" && window.GuideNext.IsEnabled,"A color is one click");
                if(render)Render("email-2.png",null,1100,860);
                Click("GuideNext");
                Check(window.GuideQuestion.Text=="Make it yours" && Says("Subject: Your Shop account is ready") && Says("Welcome to Shop") && Says("Hello Fay,") && Says("Didn’t expect this email?"),"The preview shows a real customer");
                Box("Message").Text="Hi {name}, open [the shop].";
                Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Fill in [the shop]" && Says("Hi Fay,"),"The preview follows the typing, and a gap stops the email");
                Box("Message").Text="Hi {name},\n\nThe shop is open for you.";
                Check(window.GuideNext.IsEnabled && Says("The shop is open for you."),"A complete message can be sent");
                window.SaveTemplate("Welcome");
                Check(window.Status.Text.Contains("Choose another name") && window.Emails.Templates.Count==0,"An example keeps its name");
                window.SaveTemplate("Shop welcome");
                Check(window.Emails.Templates.Single() is {Name:"Shop welcome"} && !File.ReadAllText(emailFile).Contains("fay@example.org"),"A template is saved without anyone's address");
                if(render)Render("email-3.png",null,1250,1150);
                {
                    var mode=Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Light or dark");
                    mode.SelectedItem="Dark";
                    if(render)Render("email-3-dark.png",null,1250,1150);
                    Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Kind of account").SelectedItem="With an email code";
                    Check(Says("Hi Gus,") && Says("You get a new code each time"),"Each kind of account has its own steps");
                }
                Click("GuideNext");
                Check(window.GuideQuestion.Text=="How do you want to send it to 2 customers?" && Offered("Copy email: With a password") && Offered("Copy subject: With an email code") && Equals(window.GuideNext.Content,"Finish"),"Copying is offered for each kind of account");
                if(render)Render("email-4-copy.png",null,1100,900);
                Uri? opened=null;
                window.OpenMailApp=page=>{opened=page;return true;};
                Pick("Open your mail app");
                Check(Offered("Copy and open mail app: With a password") && opened==null,"A mail app only opens when asked");
                if(render)Render("email-4-app.png",null,1100,900);
                Pick("Microsoft 365 mailbox");
                Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Sign in to the mailbox first" && Offered("Sign in to the mailbox") && window.Emails.Mail.Way==MainWindow.ByMailbox,"A mailbox needs its own sign-in");
                if(render)Render("email-4-mailbox.png",null,1100,900);
                var post=new PostBox();
                window.OpenMailer=(_,_)=>Task.FromResult<IMailer>(post);
                window.MailPause=TimeSpan.Zero;
                var signing=window.SignInToMailbox();
                Settle(()=>signing.IsCompleted);
                Check(window.Status.Text.Contains("contoso.com") && window.GuideNeeds.Text!="","Sign-in asks for the organization first");
                Box("Organization’s domain or tenant ID").Text="contoso.com";
                Box("Application (client) ID").Text=Guid.NewGuid().ToString();
                Box("Send as another address").Text="team@example.com";
                signing=window.SignInToMailbox();
                Settle(()=>signing.IsCompleted);
                Check(Says("Sends from team@example.com") && window.GuideNext.IsEnabled && Equals(window.GuideNext.Content,"Send 2 emails…") && Box("Address for the test")!=null,"After signing in, a test comes first");
                if(render)Render("email-4-ready.png",null,1100,900);
                // Saved setups
                Check(Box("Name of this setup").Text=="team@example.com" && Offered("Save setup"),"A setup can be saved under a name");
                window.SaveSetup("Support mailbox");
                Check(window.Emails.Setups.Single() is {Name:"Support mailbox",SendAs:"team@example.com",Tenant:"contoso.com"} && Says("Your saved setups") && Says("team@example.com  ·  Microsoft 365") && window.GuideNext.IsEnabled,"Saving keeps the sign-in");
                if(render)Render("email-4-saved.png",null,1100,1150);
                Pick("Another mail server");
                Check(!window.GuideNext.IsEnabled && window.Emails.Mail is {Name:"",Server:"",Client:not ""} && window.Emails.Setups.Count==1,"Another way starts a new setup and leaves the saved one alone");
                window.SaveSetup("Relay");
                Check(window.Emails.Setups.Count==1 && window.Status.Text.StartsWith("Enter the mail server"),"An unfinished setup isn’t saved");
                Box("Server").Text="smtp.example.org";
                Box("Send from").Text="shop@example.org";
                window.Answering=(_,_,_)=>false;
                window.SaveSetup("support mailbox");
                Check(window.Emails.Setups.Single().Way==MainWindow.ByMailbox,"A setup is only replaced after a yes");
                window.SaveSetup("Relay");
                window.SaveSetup("Shop server");
                Check(window.Emails.Setups.Select(s=>s.Name).SequenceEqual(["Shop server","Support mailbox"]) && window.Emails.Mail.Name=="Shop server","A saved setup can be renamed");
                if(render)Render("email-4-server.png",null,1100,1150);
                window.Answering=(_,_,_)=>true;
                Press("Delete…");
                Check(window.Emails.Setups.Single().Name=="Support mailbox" && window.Emails.Mail is {Name:"",Server:"smtp.example.org"},"Deleting asks first and keeps the other setup");
                window.Answering=null;
                Pick("Support mailbox");
                Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Sign in to the mailbox first" && !Inside<Expander>(window.GuideBody).Single(f=>Equals(f.Header,"Settings")).IsExpanded,"A saved mailbox only needs a sign-in");
                if(render)Render("email-4-again.png",null,1100,900);
                signing=window.SignInToMailbox();
                Settle(()=>signing.IsCompleted);
                Check(window.GuideNext.IsEnabled,"A saved mailbox is ready after signing in");
                Box("Address for the test").Text="me@example.com";
                var testing=window.SendTest();
                Settle(()=>testing.IsCompleted);
                Check(post.Sent.Single() is {To:"me@example.com"} trial && trial.Email.Subject.StartsWith("Test: ") && window.Status.Text.Contains("on its way"),"A test goes only to the address you typed");
                post.Sent.Clear();
                string asked="";
                window.Answering=(title,text,_)=>{asked=title+"\n"+text;return false;};
                Click("GuideNext");
                Check(asked.StartsWith("Send 2 emails?") && asked.Contains("team@example.com") && post.Sent.Count==0 && !Steps().Contains("Sent"),"Nothing is sent without a clear yes");
                window.Answering=(_,_,_)=>true;
                post.Fails=to=>to.StartsWith("gus")?new MailError("The mailbox didn’t accept this address."):null;
                Click("GuideNext");
                Settle(()=>window.GuideQuestion.Text=="Some emails still need a look");
                Check(post.Sent.Count==1 && post.Sent[0].Email.Parts[0] is EmailPart.Text{Words:"Hi Fay,"} && Says("gus@example.org") && Offered("Send the missing one…") && window.Status.Text=="1 email sent.","Each person gets their own email, and a refused one is listed");
                if(render)Render("email-5.png");
                post.Fails=_=>null;
                var rest=window.SendEmails(true);
                Settle(()=>rest.IsCompleted);
                Check(post.Sent.Count==2 && post.Sent[1].To=="gus@example.org" && window.GuideQuestion.Text=="Your emails are sent" && Equals(window.GuideNext.Content,"Finish"),"Only the missing one is sent again");
                Click("GuideNext");
                Check(window.SetupTitle.Text=="Create users" && Says("Send 2 welcome emails"),"Finishing returns to the setup with its results");
                window.Answering=null;
            }
            Click("GuideBack");
            Check(Shown("Workflow") && Shown("TellCustomers") && window.Table.Items.Cast<Result>().All(r=>r.Status=="Created"),"Going back keeps the results");
            Click("TellCustomers");
            Click("GuideNext");
            Check(Shown("UserCatalog"),"Finishing returns to Users after telling customers");

            // Update
            Click("UpdateProfiles");
            Pick("One person");
            Check(Steps()=="Start > Find > Details > Review" && window.SetupTitle.Text=="Update users","One person uses the page from Find users");
            if(render)Render("update-one-1.png");
            Click("GuideNext");
            Find("ana@example.org");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Ana Silva");
            foreach(var fold in Inside<Expander>(window.GuideBody))fold.IsExpanded=true;
            Box("City").Text="Lisbon";
            Click("GuideNext");
            live.Writes.Clear();
            Click("GuideNext");
            Settle(()=>Says("Saved to Entra"));
            Check(live.Writes.Count==1 && live[PeopleChecks.Ana,"city"]?.ToString()=="Lisbon","Only that person changes");
            Click("GuideExit");
            Click("UpdateProfiles");
            Pick("One person");
            Pick("Help me prepare a CSV");
            Check(Steps()=="Start > Match > Details > Template > Check and update","The file steps are still there");
            Pick("I already have a CSV");
            Click("GuideNext");
            var moves=Path.Combine(AppContext.BaseDirectory,"moves.csv");
            File.WriteAllText(moves,$"ObjectId,displayName\n{PeopleChecks.Ana},Ana S\n{PeopleChecks.Cleo},Cleo P\n");
            window.LoadUpdateFile(moves);
            Settle(()=>window.GuideNext.IsEnabled);
            while(!Shown("UpdatePage"))Click("GuideNext");
            Settle(()=>window.CommitUpdates.IsEnabled);
            Check(Equals(window.CommitUpdates.Content,"Update 2 people   →") && window.CommitUpdates.ToolTip==null && window.Status.Text.StartsWith("Only Ready changes") && Shown("UpdateScript"),"The last step counts who will be updated and the status agrees");
            if(render)Render("update-several.png");
            Click("GuideExit");

            // Convert
            Click("OpenConversion");
            Pick("One person");
            Check(Steps().Contains("Person") && !Steps().Contains("Columns"),"Converting one person has a search instead of a file");
            if(render)Render("convert-one-1.png");
            Click("GuideNext");
            Pick("To a work account");
            Click("GuideNext");
            Check(window.GuideNeeds.Text=="Check providers and choose a flow","A work account needs a flow that offers it");
            window.TargetFlow.ItemsSource=new[]{new SignInFlow(Guid.NewGuid(),"Employees",[])};
            window.TargetFlow.SelectedIndex=0;
            window.CheckScreen();
            Click("GuideNext");
            Find("cleo@example.org");
            Check(window.GuideNeeds.Text=="Enter their other ID","A work account needs the ID from the other tenant");
            Box("Object ID in the other tenant").Text=Guid.NewGuid().ToString();
            Check(window.GuideNext.IsEnabled,"With that ID the person can be checked");
            if(render)Render("convert-one-work.png");
            Click("GuideBack");Click("GuideBack");
            Pick("From password to email code");
            Click("GuideNext");
            Click("GuideNext");
            window.FlowId.Text=Guid.NewGuid().ToString();
            window.CheckScreen();
            Click("GuideNext");
            Check(!Inside<TextBox>(window.GuideBody).Any(b=>Named(b)=="Object ID in the other tenant") && window.GuideNext.IsEnabled,"An email code needs nothing more than the person");
            if(render)Render("convert-one-2.png");
            Click("GuideNext");
            Settle(()=>Shown("Workflow") && window.Apply.IsEnabled);
            Check(window.Table.Items.Count==1 && window.Table.Items[0] is Result {Status:Switcher.Keeps,Person.Email:"cleo@example.org"} && window.Status.Text.StartsWith("Nothing has changed yet") && window.FileName.Text=="Cleo Park","The check runs for that person, and the conversion can start");
            string question="";
            window.Confirming=dialog=>{question=string.Join("\n",Inside<TextBlock>((DependencyObject)dialog.Content).Select(t=>t.Text));dialog.Close();return false;};
            Click("Apply");
            window.Confirming=null;
            Check(Equals(window.Apply.Content,"Convert 1 person   →") && !Shown("Migration") && question.Contains("Convert 1 person?") && question.Contains("You can undo this") && window.Table.Items.Count==1,"Someone who keeps the ID is converted here, and cancelling changes nothing");
            if(render)Render("convert-one-3.png");
            var beside=Path.Combine(AppContext.BaseDirectory,"one-person.ps1");
            File.Delete(Path.ChangeExtension(beside,".csv"));
            var saved=window.SaveList(beside);
            Check(Path.GetFileName(saved)=="one-person.csv" && Import.Read(saved) is {Records:[[_,"cleo@example.org"]]} back && back.Digest==Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(saved))),"The script gets a small file with exactly this person");
            Check(window.SaveList(beside)==saved,"The same file can be used again");
            File.WriteAllText(saved,"someone else");
            try{window.SaveList(beside);Check(false,"Another file is never replaced");}catch(InvalidDataException){}
            Check(File.ReadAllText(saved)=="someone else","Another file is never replaced");
            File.Delete(saved);
            Click("WorkflowPrevious");
            Click("GuideExit");
            CheckFollowUp();

            // Groups
            live.Writes.Clear();
            Click("NavGroups");
            Click("OpenGroups");
            Pick("One group");
            Box("Group name").Text="Portal";
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="This group already exists");
            Check(!window.GuideNext.IsEnabled && live.Writes.Count==0,"A name that is taken can’t be created again");
            Click("GuideBack");
            Box("Group name").Text="Customer Support";
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Create Customer Support?");
            if(render)Render("group-one-check.png");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Customer Support was created");
            Check(live.Writes.SequenceEqual(["POST groups"]) && live.LastBody.GetProperty("mailNickname").GetString()=="customer-support" && live.LastBody.GetProperty("mailEnabled").GetBoolean()==false,"One group is created");
            if(render)Render("group-one-done.png");
            Press("Add members");
            Check(window.GuideQuestion.Text=="Who should be added?" && window.SetupTitle.Text=="Add members","A new group leads to its members");
            Pick("One person");
            Find("ben@example.org");
            if(render)Render("member-one-1.png");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Add Ben Ode to Customer Support?");
            Check(Says("Not a member") && Says("Will be added") && Equals(window.GuideNext.Content,"Add to group"),"One person is shown before and after");
            if(render)Render("member-one-2.png");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Ben Ode was added to Customer Support");
            Check(live.Writes.Count==2 && live.Writes[1].EndsWith("/members/$ref") && Offered("Add someone else"),"One membership is added");
            if(render)Render("member-one-3.png");
            Click("GuideExit");
            Click("OpenMembership");
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=PeopleChecks.Portal.ToString();
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=PeopleChecks.Beta.ToString();
            Click("GuideNext");
            Pick("A list of people");
            window.LoadMembers(Csv("members.csv","Email","ana@example.org","ben@example.org","nobody@example.org"));
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="1 person couldn’t be found");
            Check(!window.GuideNext.IsEnabled && Says("Nothing is changed until everyone"),"A list with an unknown person changes nothing");
            if(render)Render("members-unknown.png");
            Click("GuideBack");
            window.LoadMembers(Csv("members.csv","Email","ana@example.org","ben@example.org"));
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Add 2 people to 2 groups?");
            Check(Says("3 will be added   ·   1 already a member"),"Password and email code customers are both found, in each group");
            if(render){Render("members-3.png");Render("members-3-small.png",null,930,700);}
            Click("GuideBack");Click("GuideBack");
            Check(Offered("Take off the list Beta testers"),"Groups added by ID get their names");
            Click("GuideNext");Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Add 2 people to 2 groups?");
            live.Writes.Clear();
            _=window.RunGroups();
            Settle(()=>window.GuideQuestion.Text=="2 people were added to 2 groups");
            Check(live.Writes.Count==3 && live.Member(PeopleChecks.Beta,PeopleChecks.Ana) && live.Member(PeopleChecks.Portal,PeopleChecks.Ben) && Offered("Save the results…"),"Everyone missing is added once");
            if(render)Render("members-4.png");
            Click("GuideNext");
            Check(Shown("GroupCatalog"),"Finishing returns to Groups");
            Click("OpenRemoval");
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=PeopleChecks.Beta.ToString();
            Click("GuideNext");
            Pick("One person");
            Find("ana_1");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Remove Ana Silva from Beta testers?");
            live.Refuse=1;
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Nothing was confirmed");
            Check(Says("Refused by Entra (403)") && Says("Your role may not allow it") && window.Status.Text.StartsWith("Stopped") && live.Member(PeopleChecks.Beta,PeopleChecks.Ana),"A refusal says so");
            if(render)Render("member-one-refused.png");
            live.Refuse=0;
            Press("Check again");
            Settle(()=>window.GuideQuestion.Text=="Remove Ana Silva from Beta testers?");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Ana Silva was removed from Beta testers");
            Check(!live.Member(PeopleChecks.Beta,PeopleChecks.Ana) && live.Writes[^1].StartsWith("DELETE groups/"),"Only the membership is removed");
            Press("Remove someone else");
            Find("ana_1");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Ana Silva is not in Beta testers");
            Check(!window.GuideNext.IsEnabled,"There is nothing to remove twice");
            window.UseDirectory(PeopleChecks.Connect().GetAwaiter().GetResult().Graph);
            Check(window.GuideQuestion.Text=="Which group should they leave?" && window.GuideNeeds.Text=="Choose a group","Switching tenants clears the groups and people");
            Click("GuideExit");
            window.UseDirectory(tenant);
            window.SetAttributes([]);
        }

        void CheckPersonGuide()
        {
            bool render=drawing;
            var (tenant,live)=Task.Run(PeopleChecks.Connect).GetAwaiter().GetResult();
            window.UseDirectory(tenant);
            Click("NavUsers");
            Click("FindUsers");
            Pick("Inspect one user");
            Click("GuideNext");
            TextBox Box(string name)=>Inside<TextBox>(window.GuideBody).Single(b=>Named(b)==name);
            void Press(string name)=>Inside<Button>(window.GuideBody).Single(b=>Named(b)==name || Equals(b.Content,name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool Says(string text)=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains(text));
            Box("Name, email, username or object ID").Text="nobody";
            Press("Search");
            Settle(()=>Says("Nobody was found"));
            Box("Name, email, username or object ID").Text="ana@example.org";
            Press("Search");
            Settle(()=>Says("1 person"));
            Check(window.GuideNext.IsEnabled && Offered("Ana Silva"),"A single match is chosen for you");
            if(render)Render("person-find.png");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Ana Silva");
            Check(Box("Tier").Text=="Gold" && Box("Level").Text=="2" && Box("City").Text=="Porto" && Box("Username").Text=="ana_1" && Says("Portal") && Says("Sign-in on") && Equals(window.GuideNext.Content,"Find someone else") && !Shown("TaskAccess"),
                "The page shows details, custom attributes, sign-in and groups");
            if(render)Render("person-1.png");
            Expander Part(string title)=>Inside<Expander>(window.GuideBody).Single(f=>Equals(f.Header,title));
            string Note(string title)=>Part(title).Tag switch{Border{Child:TextBlock words}=>words.Text,var text=>(string)text};
            Check(Part("Common attributes").IsExpanded && Part("Identity").IsExpanded && Part("Contact").IsExpanded && !Part("Settings").IsExpanded && Note("Settings")=="2 blank" && Note("Parental controls")=="2 blank" && !Part("Everything else").IsExpanded && Offered("Collapse all") && Inside<Button>(window.GuideBody).Single(b=>Named(b)=="Remove Mail list") is {IsEnabled:false} && Says("Email group, change it in Entra") && !Says("Work account name"),
                "Groups with nothing filled in start closed, and a group that can't be changed says why");
            CheckPersonSections();
            if(render){window.GuideScroll.ScrollToVerticalOffset(360);Render("person-2.png");window.GuideScroll.ScrollToVerticalOffset(5000);Render("person-3.png");window.GuideScroll.ScrollToTop();Render("person-small.png",null,930,700);}
            void CheckPersonSections()
            {
                Press("Collapse all");
                Check(Inside<Expander>(window.GuideBody).All(f=>!f.IsExpanded) && Offered("Open all"),"Collapse all closes every section");
                window.DrawScreen();
                Check(Inside<Expander>(window.GuideBody).All(f=>!f.IsExpanded),"The app remembers which sections are closed");
                Box("Hire date").Text="31/01/2026";
                Check(Note("Job")=="Needs attention" && Note("Common attributes")=="Needs attention" && window.GuideNeeds.Text=="Check Hire date • a date, such as 2026-01-31","A closed section says when something in it is wrong");
                window.DrawScreen();
                Check(Part("Common attributes").IsExpanded && Part("Job").IsExpanded && !Part("Contact").IsExpanded,"A section with a wrong value opens by itself");
                Box("Hire date").Text="2026-01-31";
                Box("Other emails").Text="a@example.org;b@example.org";
                Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Age group").SelectedItem="Not adult";
                Check(Note("Job")=="1 unsaved change" && Note("Common attributes")=="3 unsaved changes" && Equals(window.GuideNext.Content,"Save 3 changes   →"),"Sections count changes that aren't saved yet");
                if(render){Press("Collapse all");Press("Open all");Render("person-sections.png",null,1366,1700);Press("Collapse all");Render("person-closed.png",null,1366,768);}
                Click("GuideNext");
                Check(Says("Not adult") && Says("a@example.org, b@example.org") && Says("Hire date"),"The review shows the words for each choice");
                Click("GuideBack");
                Box("Hire date").Text="";Box("Other emails").Text="";
                Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Age group").SelectedItem="Not set";
                if(Offered("Collapse all"))Press("Collapse all");
                Press("Open all");
            }
            Box("Level").Text="high";
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Check Level • whole number","A wrong value says what is allowed");
            Box("Level").Text="2";
            Box("Tier").Text="Silver";
            Box("City").Text="";
            Check(Equals(window.GuideNext.Content,"Save 2 changes   →") && window.GuideNext.IsEnabled,"Only real changes are counted");
            Inside<ComboBox>(window.GuideBody).Single(b=>Named(b)=="Vip").SelectedItem="true";
            Press("Remove Portal");
            Check(Equals(window.GuideNext.Content,"Save 4 changes   →") && Box("Tier").Text=="Silver" && Says("Will be removed"),"Redrawing keeps what was typed");
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="Save these changes?" && Says("Gold") && Says("Silver") && Says("Blank") && Says("Not a member") && live.Writes.Count==0 && Equals(window.GuideNext.Content,"Save changes"),"The review shows each value before and after");
            if(render)Render("person-review.png");
            live.Refuse=403;
            Click("GuideNext");
            Settle(()=>Says("Not saved (HTTP 403)"));
            Check(window.GuideQuestion.Text=="Save these changes?" && live[PeopleChecks.Ana,PeopleChecks.Tier] is "Gold","A refused save keeps the changes to try again");
            live.Refuse=0;
            Click("GuideNext");
            Settle(()=>Says("Saved to Entra"));
            Check(Box("Tier").Text=="Silver" && Box("City").Text=="" && !live.Member(PeopleChecks.Portal,PeopleChecks.Ana) && Equals(window.GuideNext.Content,"Find someone else"),"Saving returns to the person with the new values");
            if(render)Render("person-saved.png");
            Press("Show second factors and last sign-in");
            Settle(()=>Says("Phone, ends in 00"));
            Check(Says("Not available (HTTP 403)"),"Missing sign-in activity explains what it needs");
            if(render){Part("Everything else").IsExpanded=true;window.GuideScroll.ScrollToVerticalOffset(5000);Render("person-more.png");window.GuideScroll.ScrollToVerticalOffset(820);Render("person-facts.png");}
            Click("GuideNext");
            Box("Name, email, username or object ID").Text="root";
            Press("Search");
            Settle(()=>Says("1 person"));
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Root Admin");
            Check(Box("Surname").IsReadOnly && Says("administrator role, so this page is read-only") && !Offered("Turn off sign-in…"),"An administrator can be viewed but not changed");
            if(render)Render("person-admin.png");
            Click("GuideBack");
            bool Told(string text)=>Inside<TextBlock>(window.GuideBody).Any(t=>new TextRange(t.ContentStart,t.ContentEnd).Text.Contains(text));
            IEnumerable<Hyperlink> Others()=>Inside<TextBlock>(window.GuideBody).SelectMany(t=>t.Inlines.OfType<Hyperlink>()).Where(l=>Equals(l.Tag,"other"));
            live.Replace();
            Box("Name, email, username or object ID").Text="Dia";
            Press("Search");
            Settle(()=>Says("2 people"));
            var both=Inside<RadioButton>(window.GuideBody).ToArray();
            var old=both.Single(c=>Inside<TextBlock>(c).Any(t=>t.Text=="Replaced"));
            Check(both.Length==2 && !Says("archived.invalid") && Inside<TextBlock>(old).Any(t=>t.Text=="Nobody can sign in"),"A replaced account is easy to tell from the one in use");
            if(render)Render("person-replaced-find.png");
            foreach(bool on in new[]{true,false})
            {
                live[PeopleChecks.Old,"accountEnabled"]=on;
                old.IsChecked=true;
                old.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Click("GuideNext");
                Settle(()=>window.GuideQuestion.Text=="Dia Moe");
                Check(Says("Replaced") && Told("Nobody can sign in to this account") && Told("can’t tell which account") && Told("password_converted event in its log has both object IDs") && Told("Account Portal probably")==on && Told("conversion script")!=on && !Others().Any() && !Says(PeopleChecks.New.ToString()),
                    $"A replaced account without the real address points to the log and guesses no name (sign-in {(on?"on":"off")})");
                if(render)Render(on?"person-replaced.png":"person-replaced-off.png");
                Click("GuideBack");
                // The page is only read again after someone else was open.
                Box("Name, email, username or object ID").Text="root";
                Press("Search");
                Settle(()=>Says("1 person"));
                Click("GuideNext");
                Settle(()=>window.GuideQuestion.Text=="Root Admin");
                Click("GuideBack");
                Box("Name, email, username or object ID").Text="Dia";
                Press("Search");
                Settle(()=>Says("2 people"));
                old=Inside<RadioButton>(window.GuideBody).Single(c=>Inside<TextBlock>(c).Any(t=>t.Text=="Replaced"));
            }
            // One that Account Portal replaced before it moved the contact email.
            live.Replace(true);
            Box("Name, email, username or object ID").Text="dia@example.org";
            Press("Search");
            Settle(()=>Says("2 people"));
            both=Inside<RadioButton>(window.GuideBody).ToArray();
            old=both.Single(c=>Inside<TextBlock>(c).Any(t=>t.Text=="Replaced"));
            Check(both.Length==2 && both.All(c=>Inside<TextBlock>(c).Any(t=>t.Text=="dia@example.org")) && !Says("archived.invalid"),"Two accounts of one person can be told apart");
            old.IsChecked=true;
            old.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Dia Moe");
            Hyperlink Other()=>Others().Single();
            Check(Told("Nobody can sign in to this account") && Told("the other account may have none") && Told("Account Portal probably") && Says("Replaced") && !Inside<TextBlock>(window.GuideBody).Any(w=>w.Text=="Email code" && w.Parent is Border),"A replaced account says what happened to it");
            if(render)Render("person-replaced-kept.png");
            Box("City").Text="Bergen";
            Other().RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            Check(window.Status.Text.StartsWith("Save or discard") && Box("City").Text=="Bergen","Typed changes aren't lost by opening the other account");
            Box("City").Text="";
            Other().RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            Settle(()=>Says(PeopleChecks.New.ToString()));
            Check(window.GuideQuestion.Text=="Dia Moe" && !Told("Nobody can sign in to this account") && Says("Email and password"),"The link opens the account that is used now");
            Click("GuideBack");
            Box("Name, email, username or object ID").Text="ben@example.org";
            Press("Search");
            Settle(()=>Says("1 person"));
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Ben Ode");
            Check(Says("Only customers who sign in with an email and password") && Says("Sign-in off"),"An email code customer shows why there is no username");
            string question="";
            window.Answering=(title,message,_)=>{question=title+message;return false;};
            Press("Turn on sign-in…");
            Check(question.StartsWith("Turn sign-in on for Ben Ode?") && live[PeopleChecks.Ben,"accountEnabled"] is false,"Turning sign-in on asks first");
            window.Answering=(_,_,_)=>true;
            Press("Turn on sign-in…");
            Settle(()=>Says("Sign-in on"));
            Check(live[PeopleChecks.Ben,"accountEnabled"] is System.Text.Json.JsonElement{ValueKind:System.Text.Json.JsonValueKind.True} && Says("Saved to Entra") && window.GuideQuestion.Text=="Ben Ode","The person’s page changes sign-in in place");
            window.Answering=null;
            Click("GuideExit");
            var list=Path.Combine(Path.GetTempPath(),$"eeid-switch-{Guid.NewGuid():N}.csv");
            File.WriteAllText(list,"Sign-in email,City\r\nana@example.org,Porto\r\nben@example.org,Oslo\r\nroot@example.org,Bergen\r\nnobody@example.org,Rome\r\nANA@example.org,Porto\r\n");
            try
            {
                Click("OpenSwitch");
                Pick("Turn sign-in off");
                Click("GuideNext");
                Check(window.GuideNeeds.Text=="Choose an option","The guide asks who it is for");
                Pick("One person");
                Box("Name, email, username or object ID").Text="ana@example.org";
                Press("Search");
                Settle(()=>Says("1 person"));
                if(render)Render("switch-2.png");
                Click("GuideNext");
                Settle(()=>window.GuideQuestion.Text=="Turn sign-in off for Ana Silva?");
                Check(window.GuideNext.IsEnabled && Equals(window.GuideNext.Content,"Turn sign-in off") && Says("Will be turned off")==false && Says("Off"),"One person is shown before and after");
                if(render)Render("switch-3.png");
                Click("GuideBack");
                Pick("A list of people");
                Check(window.GuideNeeds.Text=="Choose a file","A list needs a file");
                window.LoadSwitchFile(list);
                Check(window.GuideNext.IsEnabled && Says("5 rows"),"The address column is found");
                if(render)Render("switch-4.png");
                Click("GuideNext");
                Settle(()=>window.GuideQuestion.Text=="Turn sign-in off for 2 people?");
                Check(Says("2 will be turned off   ·   3 left out") && Equals(window.GuideNext.Content,"Turn off for 2 people"),"The check counts who changes and who is left out");
                if(render){Render("switch-5.png");Render("switch-5-small.png",null,930,700);}
                int writes=live.Writes.Count;
                _=window.RunSwitch();
                Settle(()=>window.GuideQuestion.Text=="Sign-in is off for 2 people");
                Check(live.Writes.Count==writes+2 && live[PeopleChecks.Root,"accountEnabled"] is true && Says("2 turned off   ·   3 left out") && Equals(window.GuideNext.Content,"Finish"),"The list is changed and the rest stays");
                if(render)Render("switch-6.png");
                Click("GuideNext");
                Check(Shown("UserCatalog"),"Finishing returns to Users");
            }
            finally{File.Delete(list);}
            window.ReportKind.SelectedItem=ScriptExport.For(Goal.TenantUsers);
            Click("FindUsers");
            Pick("Pull a report");
            Click("GuideNext");
            Pick("Everyone in the tenant");
            Click("GuideNext");
            window.PresentReport(new(tenant.Tenant.Id,Goal.TenantUsers,null,"","now",[new(PeopleChecks.Ana,"user","Ana Silva","ana_1@example.org","")]));
            Check(!window.ReportInspect.IsEnabled,"Inspect waits for a selected row");
            window.ReportTable.SelectedIndex=0;
            Click("ReportInspect");
            Settle(()=>window.GuideQuestion.Text=="Ana Silva");
            Check(Steps()=="Start > Find > Details > Review" && !Shown("ReportPage"),"A report row opens that person");
            Click("GuideExit");
            Check(Shown("Home") && !Shown("GuideBar"),"Exit returns to Users");

            // Conditional Access for one app.
            live.Policies=[PeopleChecks.Policy("Require MFA for all users",users:new{includeUsers=new[]{"All"},excludeUsers=new[]{Guid.NewGuid().ToString()}})];
            var portal=new InventoryItem(Graph.Apps,PeopleChecks.App.ToString(),"Customer portal","OIDC",new(){["Enterprise object"]=Guid.NewGuid().ToString(),["Enabled"]="true"});
            var other=new InventoryItem(Graph.Apps,Guid.NewGuid().ToString(),"Partner app","OIDC",new(){["Enabled"]="true"});
            window.PresentInventory(new Inventory(tenant.Tenant,DateTimeOffset.UtcNow,[portal,other],new()));
            Click("NavApplications");
            window.InventoryList.SelectedItem=portal;
            Check(Shown("MfaStrip") && Chip(window.MfaChip)=="Not checked","An app shows that MFA wasn't checked");
            if(render)Render("app-mfa-before.png");
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Chip(window.MfaChip)=="Required" && window.MfaDetail.Text.Contains("“Require MFA for all users” covers every app") && window.MfaDetail.Text.Contains("excludes 1 account"),"The app page names the policy that requires MFA");
            window.InventoryList.SelectedItem=other;
            Check(Chip(window.MfaChip)=="Required","One read answers for every app");
            if(render)Render("app-mfa.png");
            var guide=new RequirementsGuide(window,tenant,null);
            Check(guide.AppChoice.Items.Count==3 && guide.Verdict.Visibility==Visibility.Collapsed && guide.Policies.Items.Count==1,"The review lists apps to check");
            guide.AppChoice.SelectedValue=PeopleChecks.App;
            guide.Measure(new Size(716,640));guide.Arrange(new Rect(0,0,716,640));guide.UpdateLayout();
            Check(guide.Verdict.Visibility==Visibility.Visible && guide.VerdictTitle.Text=="MFA is required for this app" && guide.Target.Text.Contains(PeopleChecks.App.ToString()),"Choosing an app shows its answer");
            if(render)Render("requirements-verdict.png",guide,716,640);
            live.Policies=[PeopleChecks.Policy("Pilot",exclude:new[]{PeopleChecks.App.ToString()})];
            window.PresentInventory(new Inventory(tenant.Tenant,DateTimeOffset.UtcNow,[portal,other],new()));
            window.InventoryList.SelectedItem=portal;
            Check(Chip(window.MfaChip)=="Not checked","Refreshing the tenant clears the old answer");
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Chip(window.MfaChip)=="Not required" && window.MfaDetail.Text.Contains("“Pilot” excludes this app") && window.MfaDetail.Text.Contains("couldn’t be checked"),"An excluded app is called out");
            live.Policies=[PeopleChecks.Policy("Later",state:"enabledForReportingButNotEnforced",users:new{includeUsers=new[]{"None"}})];
            live.Defaults=true;
            window.PresentInventory(new Inventory(tenant.Tenant,DateTimeOffset.UtcNow,[portal,other],new()));
            window.InventoryList.SelectedItem=portal;
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Chip(window.MfaChip)=="Not guaranteed" && window.MfaDetail.Text.Contains("don’t rely on them for customers"),"Security defaults are never described as no MFA or as required MFA");
            var tall=new RequirementsGuide(window,tenant,PeopleChecks.App);
            tall.Measure(new Size(716,double.PositiveInfinity));
            Check(tall.DesiredSize.Height<860 && Named((DockPanel)tall.DefaultsRow.Content)=="Security defaults, On" && Equals(tall.FactorFold.Tag,"1 on"),"The whole policy review fits a 900 pixel screen: "+tall.DesiredSize.Height);
            if(render){int height=(int)Math.Ceiling(tall.DesiredSize.Height);tall.Arrange(new Rect(0,0,716,height));Render("requirements-tall.png",tall,716,height);}
            if(render)Render("app-mfa-excluded.png");
            live.Policies=[];
            window.PresentInventory(new Inventory(tenant.Tenant,DateTimeOffset.UtcNow,[portal,other],new()));
            window.InventoryList.SelectedItem=portal;
            Click("CheckMfa");
            Settle(()=>Chip(window.MfaChip)!="Not checked");
            Check(Chip(window.MfaChip)=="Couldn’t be read" && Equals(window.CheckMfa.Content,"Try again"),"Missing access is never reported as no MFA");
            Click("NavOverview");
        }

        void CheckSmartGuide()
        {
            bool render=drawing;
            var (tenant,live)=Task.Run(SmartChecks.Connect).GetAwaiter().GetResult();
            window.UseDirectory(tenant);
            var attribute=new InventoryItem(Graph.Attributes,SmartChecks.Prefix+"CustomerType","CustomerType","String",new());
            var flow=new InventoryItem(Graph.Flows,Guid.NewGuid().ToString(),"Portal sign-up","User flow",new(){["Sign-up inputs"]="attribute = "+SmartChecks.Prefix+"CustomerType · label = Type · hidden = false"});
            window.PresentInventory(new Inventory(tenant.Tenant,DateTimeOffset.UtcNow,[attribute,flow],new()));
            window.SetAttributes([new(-1,SmartChecks.Prefix+"CustomerType")]);
            Click("NavGroups");
            Click("OpenSmartGroup");
            if(render)Render("smart-1.png");
            Pick("Contractor lifecycle");
            Click("GuideNext");
            Pick("Use an existing group");
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Choose a group","One group is asked for when the rule fills one");
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=SmartChecks.Customers.ToString();
            Check(!window.GuideNext.IsEnabled && window.GuideNeeds.Text=="Confirm the risk to continue","An existing group needs a yes to the removals");
            Pick("I understand the rule decides who is in this group");
            if(render){Render("smart-existing.png");Render("smart-existing-small.png",null,930,700);}
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=SmartChecks.Vendors.ToString();
            Check(!window.GuideNext.IsEnabled && Inside<CheckBox>(window.GuideBody).Single().IsChecked==false,"Another group needs its own answer");
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=SmartChecks.Customers.ToString();
            Pick("I understand the rule decides who is in this group");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text.StartsWith("Which attributes"));
            Check(!window.GuideNext.IsEnabled && Inside<Button>(window.GuideBody).Count(b=>Equals(b.Content,"Create it"))==3,"Missing attributes can be created or replaced");
            if(render)Render("smart-attributes.png");
            window.SetAttributes([new(-1,SmartChecks.Prefix+"CustomerType"),new(-1,SmartChecks.Prefix+"ContractorActive","Boolean"),
                new(-1,SmartChecks.Prefix+"ContractorApproved","Boolean"),new(-1,SmartChecks.Prefix+"ContractorEndDate")]);
            Click("GuideBack");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text.StartsWith("Which attributes") && window.GuideNext.IsEnabled);
            Click("GuideNext");
            Check(window.GuideQuestion.Text=="Check the rule" && window.GuideNext.IsEnabled && Inside<ComboBox>(window.GuideBody).Any(b=>Equals(b.SelectedItem,"is today or later")),"The contractor rule includes the end date");
            if(render)Render("smart-rule-contractor.png");
            ((Button)window.GuideSteps.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pick("Birthright access");
            Click("GuideNext");
            Pick("Create new groups");
            Check(Inside<TextBox>(window.GuideBody).Any(b=>b.Text=="Contractors") && window.GuideNext.IsEnabled && MainWindow.AliasFor("Vendors & Co.")=="vendors-co","Birthright offers one group for each value");
            if(render)Render("smart-2.png");
            Pick("Use existing groups");
            Inside<Button>(window.GuideBody).Single(b=>Named(b)=="Remove Contractor").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var pickers=Inside<DirectoryPicker>(window.GuideBody).ToArray();
            pickers[0].Text=SmartChecks.Customers.ToString();
            pickers[1].Text=SmartChecks.Customers.ToString();
            Check(window.GuideNeeds.Text=="Choose a different group for each value","The same group can't be used twice");
            pickers[1].Text=SmartChecks.Vendors.ToString();
            Pick("I understand the rule decides who is in these groups");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text.StartsWith("Which attributes"));
            Check(window.GuideNext.IsEnabled && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("themselves when they sign up with Portal sign-up")),"Attributes customers can edit are flagged");
            if(render)Render("smart-3.png");
            Click("GuideNext");
            Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Sign-in email or object ID").Text="p3@example.org";
            Inside<Button>(window.GuideBody).Single(b=>Equals(b.Content,"Check")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="Belongs in Vendors."));
            Check(live.Writes.Count==0,"Testing one person explains the result and writes nothing");
            if(render)Render("smart-4.png");
            Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Sign-in email or object ID").Text="p8@example.org";
            Pick("Give someone a value first");
            Check(Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Value for CustomerType").Text=="Customer" && !Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="Person 3"),"The value the rule looks for is suggested, and the last result is cleared");
            Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Value for CustomerType").Text="Vendor";
            if(render){window.GuideScroll.ScrollToVerticalOffset(5000);Render("smart-value.png");}
            string asked="";
            window.Answering=(title,message,_)=>{asked=title+message;return false;};
            window.SaveRuleValues().ContinueWith(_=>{},TaskScheduler.Default);
            Settle(()=>asked!="");
            Check(asked.Contains("Person 8") && asked.Contains("Partner   →   Vendor") && live.Writes.Count==0,"The person and both values are shown before saving");
            window.Answering=(_,_,_)=>true;
            window.SaveRuleValues().ContinueWith(_=>{},TaskScheduler.Default);
            Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="Belongs in Vendors."));
            Check(live.Writes.Single().StartsWith("PATCH users/") && Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.StartsWith("Saved to Person 8")),"One value is saved and the rule is checked again with it");
            if(render)Render("smart-value-saved.png");
            window.Answering=null;
            live.Reset();
            Click("GuideNext");
            Settle(()=>window.GroupCounts.Children.Count==4 && window.GroupNext.IsEnabled);
            string Counts()=>string.Join(" ",window.GroupCounts.Children.OfType<RadioButton>().Select(b=>Named(b).Split(' ')[0]));
            Check(Shown("GroupPage") && Counts()=="3 2 1 1" && window.GroupTable.Items.Count==2 && !Shown("GroupSettingsPanel") && !Shown("GroupScript") && window.GuideHosted.Text.Contains("added by hand"),
                "The preview counts everyone and shows removals first");
            window.GroupValue.Text="stray";
            window.GroupValue.Clear();
            Check(window.GroupNext.IsEnabled && window.GroupTable.Items.Count==2,"Hidden classic controls can't clear the wizard's preview");
            if(render){Render("smart-5.png");Render("smart-5-small.png",null,930,700);}
            Click("GroupNext");
            Pick("Run it once now");
            Check(Offered("Apply these changes") && !window.GuideNext.IsEnabled,"Running once finishes on this step");
            if(render)Render("smart-6.png");
            Pick("Keep it updated");
            Click("GuideNext");
            Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("Riley Owner")));
            var limit=Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Removal limit");
            Check(limit.Text=="10" && Inside<TextBox>(window.GuideBody).Any(b=>b.Text.StartsWith("[#AllowRemovals:")),"A limit is suggested, with the approval text and who can use it");
            if(render)Render("smart-7.png");
            limit.Text="many";
            Check(!window.GuideNext.IsEnabled,"The limit must be a number");
            limit.Text="1";
            Click("GuideNext");
            Click("GuideBack");
            Check(Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("2 people would leave Customers")),"A limit below today's removals is explained");
            Click("GuideNext");
            Pick("Set it up here");
            Check(window.GuideNext.IsEnabled && window.GuideNext.Content.ToString()!.StartsWith("Set it up in Azure") && Steps().EndsWith("> Safety > Azure") && window.SmartJob() is {Smart:true,Read.Length:3,Expected:[{Add:>0},..]},"Setting it up here goes on in its own guide");
            if(render)Render("smart-8.png");
            Pick("Hand off to my cloud team");
            Click("GuideNext");
            var handoff=window.BuildHandoff();
            Check(handoff.Rule.Remove && handoff.Rule.RemoveLimit==1 && handoff.Rule.Groups!.Length==2 && handoff.Files().Count==8 && !window.GuideNext.IsEnabled,"The folder carries the reviewed rule and limit");
            if(render)Render("smart-9.png");
            Click("GuideExit");
            Check(Shown("GroupCatalog") && window.GroupTable.Items.Count==0 && !Shown("GroupCounts") && live.Writes.Count==0,"Leaving clears the plan and nothing was written");
            window.StartRule();
            Check(Shown("GroupSettingsPanel") && Shown("GroupScript") && window.GroupTable.Columns[0].Visibility==Visibility.Visible,"The rule editor returns unchanged");
            Click("GroupBack");
            Click("OpenRemovalTag");
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=SmartChecks.Customers.ToString();
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text.StartsWith("How many removals"));
            Check(window.ApprovalTag()==null && Offered("Add to the group") && !Offered("Remove the tag"),"Approval starts empty");
            Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Removals to approve").Text="40";
            Check(window.ApprovalTag()?.Limit==40 && Inside<TextBox>(window.GuideBody).Any(b=>b.Text.StartsWith("[#AllowRemovals:40 until ")),"The exact tag is shown before it is added");
            if(render)Render("approval.png");
            Click("GuideExit");

            // The three MFA examples need no attribute, so the attribute step is left out.
            Click("OpenSmartGroup");
            Pick("No MFA set up");
            if(render){Render("smart-mfa-start.png");Render("smart-mfa-start-small.png",null,930,700);}
            Click("GuideNext");
            Pick("Use an existing group");
            Inside<DirectoryPicker>(window.GuideBody).Single().Text=SmartChecks.Customers.ToString();
            Pick("I understand the rule decides who is in this group");
            Click("GuideNext");
            Settle(()=>window.GuideQuestion.Text=="Check the rule");
            var says=Inside<ComboBox>(window.GuideBody).ToDictionary(Named);
            Check(Equals(says["Attribute 1"].SelectedItem,"MFA · Any method") && Equals(says["Value 1"].SelectedItem,"not set up") && !says["Comparison 1"].IsEnabled && window.GuideNext.IsEnabled &&
                Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.StartsWith("Email codes don’t count")) && !Inside<TextBlock>(window.GuideBody).Any(t=>t.Text.Contains("blank attribute")),"The MFA example is ready to use and says what doesn't count");
            if(render)Render("smart-mfa-rule.png");
            Inside<TextBox>(window.GuideBody).Single(b=>Named(b)=="Sign-in email or object ID").Text="p2@example.org";
            Inside<Button>(window.GuideBody).Single(b=>Equals(b.Content,"Check")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(()=>Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="Doesn’t match."));
            Check(Inside<TextBlock>(window.GuideBody).Any(t=>t.Text=="Set up"),"Testing one person shows if they set up MFA");
            if(render){window.GuideScroll.ScrollToVerticalOffset(5000);Render("smart-mfa-person.png");}
            Click("GuideNext");
            Settle(()=>window.GroupCounts.Children.Count==4 && window.GroupNext.IsEnabled);
            Check(Counts()=="1 2 2 0" && live.Writes.Count==0,"The preview counts people by their MFA methods");
            if(render)Render("smart-mfa-preview.png");
            Click("GuideExit");
        }

        // Finishing or undoing a conversion that already ran.
        // The card in the middle of the window while the app waits.
        void CheckWaiting()
        {
            Guid dev=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),qa=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"),client=Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
            var keep=window.ProfileStorage;
            var connect=window.Connecting;
            var folder=Directory.CreateTempSubdirectory("eeid-waiting-");
            window.ProfileStorage=new(Path.Combine(folder.FullName,"connections.json"));
            window.ProfileStorage.Change(null,new("QA",qa,client,Product.Full));
            window.UseDirectory(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org"));
            Click("NavUsers");
            string Card()=>string.Join('|',Inside<TextBlock>(window.WaitCard).Where(t=>t.Visibility==Visibility.Visible && t.Text!="" && ((FrameworkElement)t.Parent).Visibility==Visibility.Visible && t.FontFamily.Source!="Segoe MDL2 Assets").Select(t=>t.Text));
            Task<bool> Work(string message,TaskCompletionSource hold,Action<CancellationToken>? first=null,string? detail=null)=>
                window.Busy(message,async ct=>{first?.Invoke(ct);await hold.Task.WaitAsync(ct);},detail);

            // Quick answers never show it.
            var hold=new TaskCompletionSource();
            var quick=Work("Searching users…",hold);
            Check(!Shown("WaitPanel") && window.Working && !window.Body.IsEnabled && window.Status.Text=="Searching users…","A quick task doesn’t flash a pop-up");
            hold.SetResult();Settle(()=>quick.IsCompleted);
            Check(!Shown("WaitPanel") && window.Body.IsEnabled,"It never came up");

            window.WaitDelay=TimeSpan.FromMilliseconds(30);
            hold=new();
            var slow=Work("Looking for eligible people…",hold);
            Settle(()=>Shown("WaitPanel"));
            Check(Card()=="Looking for eligible people" && Equals(window.Stop.Content,"Stop") && window.Stop.IsEnabled && !Shown("Meter"),"A longer task shows a card in the middle, with its name and a way to stop");
            window.Status.Text="Checked   1,500 accounts…";
            Check(Card()=="Looking for eligible people|Checked 1,500 accounts","What the task reports shows on the card");
            if(drawing)Render("wait-reading.png");
            {
                // The card is placed after each layout, and so is everything the Minimal view pulls together. They may not undo each other.
                var page=(FrameworkElement)window.Content;
                var before=window.compact.On;
                foreach(var tight in new[]{false,true})
                    foreach(var words in new[]{"Checked   1,600 accounts…","Checked   1,700 accounts. A longer line that needs more room than one line on the card has to offer…"})
                    {
                        window.compact.On=tight;
                        window.Status.Text=words;
                        int passes=0;
                        void Pass(object? s,EventArgs e)=>passes++;
                        page.LayoutUpdated+=Pass;
                        page.Measure(new Size(1100,800));page.Arrange(new Rect(0,0,1100,800));page.UpdateLayout();
                        page.LayoutUpdated-=Pass;
                        Check(passes<=6 && page.IsMeasureValid && window.WaitCard.IsArrangeValid && window.WaitCard.Margin.Bottom==window.Foot.ActualHeight,$"The card stands still in the {(tight?"Minimal":"Full")} view ({passes} layouts)");
                    }
                window.compact.On=before;
                window.Status.Text="Checked   1,500 accounts…";
            }
            window.Count("Updating people",120,500);
            Check(Shown("Meter") && window.Meter.Value==120 && window.Meter.Maximum==500 && Card()=="Updating people|120 of 500" && window.Status.Text=="Updating people   120 of 500","A task with a known size shows how far it is");
            hold.SetResult();Settle(()=>slow.IsCompleted);
            Check(!Shown("WaitPanel") && slow.Result,"The card closes by itself");

            window.WaitDelay=TimeSpan.Zero;
            hold=new();
            // A request that was already sent is waited for.
            var write=window.Busy("Updating people…",async ct=>{window.Count("Updating people",212,500);await hold.Task;ct.ThrowIfCancellationRequested();},MainWindow.KeepOpen);
            Check(Card()=="Updating people|"+MainWindow.KeepOpen+"|212 of 500","A change says what stopping would mean");
            if(drawing)Render("wait-changing.png");
            Click("Stop");
            Check(Card().StartsWith("Stopping|") && !window.Stop.IsEnabled,"Stopping says what it waits for");
            hold.SetResult();
            Settle(()=>write.IsCompleted);
            Check(!Shown("WaitPanel") && window.Status.Text.StartsWith("Stopped."),"A stopped task closes the card");

            // Signing in
            var signIn=new TaskCompletionSource<Graph>();
            window.Connecting=(_,_,ct)=>signIn.Task.WaitAsync(ct);
            var login=window.SignIn(qa,client,false);
            Check(Shown("WaitPanel") && Card().StartsWith("Sign in using your browser|Choose the account you use to manage QA.") && Equals(window.Stop.Content,"Cancel sign-in") && !Shown("WaitLinks"),"Signing in shows at once where to go on");
            window.OnBrowser(new("https://login.example.org/authorize?state=made-up"));
            Check(Shown("WaitLinks") && Card().Contains("Page not there?"),"A page that got lost can be opened again or copied");
            if(drawing)Render("wait-sign-in.png");
            Click("Stop");
            Settle(()=>login.IsCompleted);
            Check(login.Result && !Shown("WaitPanel") && window.Status.Text=="Sign-in canceled. Nothing was changed." && window.TenantName.Text=="Contoso Dev","Canceling the sign-in goes straight back, and isn’t a failure");
            window.Connecting=(_,_,_)=>throw new Microsoft.Identity.Client.MsalClientException("x","y");
            login=window.SignIn(qa,client,false);
            Settle(()=>login.IsCompleted);
            Check(!login.Result && !Shown("WaitPanel") && window.Status.Text.StartsWith("Sign-in failed."),"A failed sign-in is told apart from a canceled one");
            int again=0;
            window.ShowProblem("Couldn’t sign in",window.Status.Text,()=>again++);
            Check(Shown("WaitPanel") && Shown("WaitRetry") && Equals(window.Stop.Content,"Close") && Card().Contains("Verify the client ID"),"A problem stays on the card until it is read");
            if(drawing)Render("wait-problem.png");
            Click("WaitRetry");
            Check(again==1 && !Shown("WaitPanel"),"Trying again starts over");
            window.ShowProblem("Couldn’t sign in","x",()=>again++);
            Click("Stop");
            Check(again==1 && !Shown("WaitPanel"),"Closing a problem does nothing else");

            // Reading the tenant
            hold=new();
            var read=Work("Refreshing tenant inventory…",hold,_=>{
                window.ReadSteps("Reading Contoso Dev","Users and groups","Apps and custom attributes","User flows and sign-in","Branding");
                window.ReadStep(0,"48,000 counted");window.ReadStep(2);window.ReadStep(1);});
            string[] Marks()=>window.WaitSteps.Children.OfType<DockPanel>().Select(r=>((TextBlock)r.Children[0]).Text).ToArray();
            Check(Marks().SequenceEqual(["\uE73E","\uE73E","\uE76C",""]) && Card().StartsWith("Reading Contoso Dev|Users and groups|"),"Reading a tenant ticks off each part, and never goes back");
            if(drawing)Render("wait-inventory.png");

            // A task that needs one more permission
            window.OnBrowser(new("https://login.example.org/consent"));
            Check(Card().StartsWith("Approve access in your browser|") && Equals(window.Stop.Content,"Cancel") && !Shown("WaitSteps"),"A task that needs the browser says so, instead of looking stuck");
            window.OnBrowser(null);
            Check(Card().StartsWith("Reading Contoso Dev|") && Shown("WaitSteps") && !Shown("WaitLinks"),"Afterwards the task goes on where it was");

            // PowerShell stays usable next to it.
            window.ToggleShell(window,new());
            window.UpdateLayout();
            Check(window.WaitShade.Margin.Bottom>=window.ShellPanel.ActualHeight+window.Foot.ActualHeight-1 && window.ShellPanel.ActualHeight>100,"The PowerShell panel stays free while the app waits");
            if(drawing)Render("wait-panel.png");
            window.ToggleShell(window,new());
            window.UpdateLayout();
            Check(window.WaitShade.Margin.Bottom==window.Foot.ActualHeight,"Closing the panel gives the shade its place back");
            window.ToggleShell(window,new());
            window.UpdateLayout();
            Check(window.WaitShade.Margin.Bottom>=window.ShellPanel.ActualHeight+window.Foot.ActualHeight-1,"Opening it again at the same height keeps it free, too");
            window.AboutDialog.Visibility=Visibility.Visible;
            window.UpdateLayout();
            Check(window.WaitShade.Margin.Bottom==0,"With a dialog open the whole window waits");
            window.AboutDialog.Visibility=Visibility.Collapsed;
            window.ToggleShell(window,new());
            hold.SetResult();Settle(()=>read.IsCompleted);
            window.OnBrowser(new("https://login.example.org/other"));
            Check(!Shown("WaitPanel"),"A browser page of a PowerShell tab doesn’t block the window");
            window.WaitDelay=TimeSpan.FromMilliseconds(500);
            window.Connecting=connect;
            window.ProfileStorage=keep;
            folder.Delete(true);
        }

        // PowerShell tabs in the window, with made-up tenants and no PowerShell.
        void CheckShells()
        {
            Guid dev=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),qa=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"),prod=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003"),client=Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
            var keep=window.ProfileStorage;
            var folder=Directory.CreateTempSubdirectory("eeid-shells-");
            window.ProfileStorage=new(Path.Combine(folder.FullName,"connections.json"));
            foreach(var (name,id) in new[]{("Dev",dev),("Production",prod),("QA",qa)})window.ProfileStorage.Change(null,new(name,id,client,Product.Full));
            List<FakeShell> tabs=[];
            string start="Contoso\r\n> ";
            var first=ShellState.Ready;
            window.StartShell=async spec=>{var fake=await FakeShell.Make(spec,first,start);tabs.Add(fake);return fake.Tab;};
            List<Guid> signedIn=[];
            window.Connecting=(tenant,app,_)=>{signedIn.Add(tenant);return Task.FromResult(FakeShell.Tenant(tenant,app,tenant==qa?"Contoso QA":"Contoso",tenant==qa?"contosoqa.example.org":"contoso.example.org"));};
            FakeShell Last()=>tabs[^1];
            string Titles()=>string.Join('|',window.ShellTabs.Items.Cast<ListBoxItem>().Select(i=>string.Join(' ',Inside<TextBlock>((DependencyObject)i.Content).Select(t=>t.Text).Where(t=>t!=""))));
            string[] Chips()=>window.ShellChips.Children.OfType<Border>().Select(b=>((TextBlock)b.Child).Text).ToArray();
            Button Choice(string name)=>Inside<Button>(window.ShellArea).Concat(Inside<Button>(window.ShellChoices)).Last(b=>Named(b).StartsWith(name+"."));
            Task<T> Do<T>(Task<T> work){Settle(()=>work.IsCompleted);return work;}
            void Finish(Task work)=>Settle(()=>work.IsCompleted);
            void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

            window.UseDirectory(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org"));
            Click("NavUsers");
            Check(!Shown("ShellPanel") && Shown("ShellOpen"),"PowerShell is one button in the footer until it is used");
            if(drawing)Render("shell-closed.png");
            Click("ShellOpen");
            Check(Shown("ShellPanel") && Shown("ShellArea") && !Shown("ShellOpen") && !Shown("ShellAdd") && Named(Choice("Dev")).EndsWith("Signed in") && Named(Choice("QA")).EndsWith("browser") && Named(Choice("Production")).EndsWith("browser"),"The open panel offers every saved tenant by its own name");
            if(drawing)Render("shell-empty.png");
            Press(Choice("Dev"));
            Settle(()=>tabs.Count==1 && window.Shells.Count==1 && window.Shells[0].Screen.Text().Contains("Contoso"));
            Check(Last().Spec is {Name:"Dev",User:"alex@example.org",Account:"alex-id",Job:null} && Last().Spec.Tenant==dev && Last().Spec.Client==client && Last().Spec.Folder==window.Scripts.Folder(new(dev,"Contoso Dev","contosodev.example.org")) && signedIn.Count==0,
                "A tab for the connected tenant opens without signing in again, in that tenant’s scripts folder");
            Check(Titles()=="Dev" && Chips().SequenceEqual(["Ready"]) && !Shown("ShellStop") && Shown("ShellAdd"),"An idle tab says it is ready");

            // A second environment next to the first one.
            Click("ShellAdd");
            Check(Inside<Button>(window.ShellChoices).Select(Named).Count(n=>n.Contains('.'))==3,"The plus button lists the tenants");
            Press(Choice("QA"));
            Settle(()=>window.Shells.Count==2);
            Check(!window.ShellMenu.IsOpen && signedIn.SequenceEqual([qa]) && Last().Spec.Tenant==qa && window.TenantName.Text=="Contoso Dev","A tab for another tenant signs in once and leaves the pages alone");
            Check(Chips().SequenceEqual(["Not the tenant above","Ready"]),"A tab for another tenant than the page says so");
            Click("ShellAdd");Press(Choice("QA"));
            Settle(()=>window.Shells.Count==3);
            Check(signedIn.Count==1 && Titles()=="Dev|QA|QA 2","A second tab for the same tenant doesn’t sign in again");

            // Access: each tab only gets its own tenant.
            tabs[0].Ask(1,false,"User.Read.All").Wait();
            tabs[1].Ask(1,true,"A","B").Wait();
            Settle(()=>tabs[0].Answered(1)!=null && tabs[1].Answered(1)!=null);
            Check(tabs[0].Answered(1)!.Token=="token for Contoso Dev: User.Read.All" && tabs[1].Answered(1)!.Token=="token for Contoso QA: A B","Each tab gets access to its own tenant only");
            var state=Last();
            state.Say(ShellState.Running).Wait();
            Settle(()=>Chips().Contains("Running"));
            Check(Shown("ShellStop") && window.Shells[2].Working,"A running script can be stopped");
            Click("ShellStop");
            Settle(()=>state.Has(ShellKind.Stop));
            state.Say(ShellState.Finished).Wait();
            Settle(()=>window.Shells.Count==2 && state.Has(ShellKind.End));
            Check(Titles()=="Dev|QA","Leaving PowerShell closes its tab");

            // Switching the pages keeps the tabs, and goes back without another sign-in.
            Finish(window.SignIn(qa,client,false));
            Check(window.TenantName.Text=="Contoso QA" && signedIn.Count==1 && window.Shells.Count==2,"Switching to a tenant that a tab uses needs no new sign-in");
            tabs[0].Ask(2,false,"X").Wait();
            Settle(()=>tabs[0].Answered(2)!=null);
            Check(tabs[0].Answered(2)!.Token!.Contains("Contoso Dev"),"A tab stays signed in to its tenant after the pages switch");
            Finish(window.SignIn(dev,client,false));
            window.UseDirectory(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org","sam"));
            tabs[0].Ask(3,false,"X").Wait();
            Settle(()=>tabs[0].Answered(3)!=null);
            Check(tabs[0].Answered(3) is {Token:null,Error:var other} && other!.Contains("someone else"),"A tab never goes on as another person");
            window.UseDirectory(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org"));

            // A tab that is found again after the app was closed
            window.StartShell=async spec=>{var fake=await FakeShell.Make(spec with{Tenant=prod,Name="Production",TenantName="Contoso",Domain="contoso.example.org"},ShellState.Running,start);tabs.Add(fake);return fake.Tab;};
            Finish(window.OpenShell(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org")));
            tabs[^1].Ask(4,false,"X").Wait();
            Settle(()=>tabs[^1].Answered(4)!=null);
            Check(tabs[^1].Answered(4)!.Error=="Connect the app to Production first.","Without a sign-in a tab hears what to do");
            if(drawing)Render("shell-again.png");
            Press(window.ShellChips.Children.OfType<Button>().Single(b=>Named(b)=="Sign in to Production"));
            Settle(()=>signedIn.Contains(prod) && !window.ShellChips.Children.OfType<Button>().Any());
            tabs[^1].Ask(5,false,"X").Wait();
            Settle(()=>tabs[^1].Answered(5)!=null);
            Check(tabs[^1].Answered(5)!.Token=="token for Contoso: X" && window.TenantName.Text=="Contoso Dev","Signing in again gives the tab its access back");
            window.Answering=(_,_,_)=>true;
            Finish(window.CloseShell(window.Shells[^1]));
            window.Answering=null;
            window.StartShell=async spec=>{var fake=await FakeShell.Make(spec,first,start);tabs.Add(fake);return fake.Tab;};

            CheckInPanel(tabs[0]);

            // Typing and pasting
            window.ShellTabs.SelectedIndex=0;
            string asked="";
            window.Answering=(title,_,_)=>{asked=title;return false;};
            window.TerminalView.Insert("Get-Date\n");
            window.TerminalView.Insert("one\ntwo");
            Settle(()=>tabs[0].Has(ShellKind.Input,"Get-Date"));
            Check(asked=="Paste 2 lines?" && !tabs[0].Has(ShellKind.Input,"one\rtwo"),"Pasting several lines asks first");
            window.TerminalView.SelectAll();
            Check(window.TerminalView.Selected.StartsWith("Contoso\r\n>"),"Text in a tab can be selected");
            window.Answering=null;

            // A conversion in a tab
            first=ShellState.Running;
            start="Contoso Production  |  contoso.example.org\r\n\r\n\x1b[32;1mRecord Status Email\x1b[0m\r\n\x1b[32;1m------ ------ -----\x1b[0m\r\n     1 Ready  ana@example.org\r\n     2 Ready  cleo@example.org\r\n\r\n\x1b[33;1mWARNING: The original accounts are disabled, never deleted.\x1b[0m\r\nType contoso.example.org to continue: ";
            var production=FakeShell.Tenant(prod,client,"Contoso","contoso.example.org");
            var run=window.RunInTab(production,"Convert 2 people","script",new(){["Apply"]=null},["ana@example.org","cleo@example.org"]);
            Settle(()=>window.Shells.Count==3);
            Last().Say(ShellState.Waiting).Wait();
            Settle(()=>Chips().Contains("Waiting for you"));
            Check(Last().Spec is {Job:{Conversion:true,Script:"script",Title:"Convert 2 people"},Name:"Production"} && Titles().EndsWith("Production Convert 2 people") && !run.IsCompleted,"A conversion gets a tab of its own, with its tenant and task");
            Check(Inside<TextBlock>(window.ShellTabs).Any() && Named((DependencyObject)window.ShellTabs.SelectedItem)=="Production Convert 2 people. Waiting for you","A screen reader hears the tenant, the task and the state");
            Settle(()=>window.TerminalView.Tab!.Screen.Text().Replace("\n","").Contains("Type contoso"));
            if(drawing)Render("shell-tabs.png");
            if(drawing)Render("shell-tabs-small.png",width:930,height:700);
            asked="";
            window.Answering=(title,message,_)=>{asked=title+message;return false;};
            Check(window.Overlaps(production,["cleo@example.org","x"]) && window.Status.Text.Contains("one of these people") && !window.Overlaps(production,["x"]) && !window.Overlaps(FakeShell.Tenant(dev,client,"D","d.example.org"),["cleo@example.org"]),
                "Someone who is being converted can’t be changed at the same time, in that tenant");
            Finish(window.CloseShell(window.Shells[2]));
            Check(asked.StartsWith("Stop Production: Convert 2 people?") && window.Shells.Count==3,"Closing a busy tab asks first");
            window.Answering=null;

            // The same conversion in the tab that is open already
            window.UseDirectory(production);
            Last().Say(ShellState.Ready,ShellState.Finished).Wait();
            Settle(()=>run.IsCompleted);
            Check(run.Result==ShellState.Finished && window.Shells.Count==3 && Chips().SequenceEqual(["Finished"]) && Titles().EndsWith("|Production") && !Shown("ShellStop") && !window.Overlaps(production,["cleo@example.org"]),
                "A finished script leaves its tab open and says so");
            if(drawing)Render("shell-finished.png");
            run=window.RunInTab(production,"Convert 2 people","script",new(){["Apply"]=null},["ana@example.org","cleo@example.org"]);
            Settle(()=>Last().Has(ShellKind.Run));
            Check(window.Shells.Count==3 && Titles().EndsWith("Production Convert 2 people") && window.Shells[2].Working,"The next one runs in the same tab");
            var second=window.RunInTab(production,"Convert 1 person","other",new(),["dee@example.org"]);
            Settle(()=>window.Shells.Count==4);
            Check(Last().Spec.Job?.Title=="Convert 1 person" && Titles().EndsWith("Production Convert 2 people|Production 2 Convert 1 person"),"Only a busy tab leads to another one");
            Last().Say(ShellState.Ready,ShellState.Failed).Wait();
            Settle(()=>second.IsCompleted);
            Check(second.Result==ShellState.Failed && Chips().SequenceEqual(["Failed"]),"A failure stays visible");
            Finish(window.CloseShell(window.Shells[3]));
            tabs.RemoveAt(tabs.Count-1);
            window.UseDirectory(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org"));
            var again=window.RunInTab(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org","sam"),"Convert 1 person","x",new(),[]);
            Settle(()=>window.Shells.Count==4);
            Check(!tabs[0].Has(ShellKind.Run),"A tab that someone else signed in is never reused");
            window.Answering=(_,_,_)=>true;
            Finish(window.CloseShell(window.Shells[3]));
            window.Answering=null;
            Settle(()=>again.IsCompleted);
            tabs.RemoveAt(tabs.Count-1);
            Last().Say(ShellState.Waiting).Wait();
            Settle(()=>window.Shells[2].State==ShellState.Waiting);

            // What the page says afterwards
            var journal=Path.Combine(folder.FullName,"j.jsonl");
            string Stage(int record,string status)=>JsonSerializer.Serialize(new{Target="EmailOTP",Row=new{Record=record,Status=status}});
            Check(MainWindow.ConversionResult(ShellState.Failed,journal,false).Title=="Nobody was converted","Without a journal nothing was changed");
            File.WriteAllLines(journal,[Stage(1,"Not run"),Stage(2,"Not run"),Stage(1,"Identity updated - test OTP sign-in"),Stage(2,"Stopped - verify after Pending identity change")]);
            Check(MainWindow.ConversionResult(ShellState.Finished,journal,false).Title=="1 of 2 people converted","A script that stopped halfway isn’t called a success");
            File.AppendAllLines(journal,[Stage(2,"Identity updated - test OTP sign-in"),Stage(2,"x")[..20]]);
            Check(MainWindow.ConversionResult(ShellState.Finished,journal,false).Title=="2 people were converted","The journal says how many were converted");

            // Closing the app
            var (leaving,result)=window.LeavingDialog(window.Shells.Where(s=>s.Working).ToArray());
            var words=string.Join(' ',Inside<TextBlock>(leaving).Select(t=>t.Text));
            Check(words.Contains("A script is still running") && words.Contains("Convert 2 people") && words.Contains("Production") && words.Contains("waits for your answer"),"The closing pop-up names what is still running, and where");
            var buttons=Inside<Button>(leaving).ToArray();
            Check(buttons.Select(b=>b.Content).SequenceEqual(["Keep running and close","Stop it and close","Cancel"]) && buttons[2].IsCancel && result()==null,"Closing offers to keep, stop or cancel");
            if(drawing)Render("shell-leaving.png",(FrameworkElement)leaving.Content,544,350);
            leaving.Content=null;
            leaving.Close();
            ShellTab[] named=[];
            window.ChooseToLeave=busy=>{named=busy;return null;};
            Check(!window.LeaveShells() && named.Length==1 && window.Shells.Count==3,"Cancel keeps the app and its tabs open");

            // Disconnecting
            window.Answering=(title,message,_)=>{asked=title+message;return false;};
            window.UseDirectory(production);
            Check(!Do(window.LeaveTenant(production)).Result && asked.StartsWith("Disconnect from Production?") && asked.Contains("Convert 2 people") && window.Shells.Count==3,"Disconnecting names the scripts it would stop");
            Click("Connection");
            Check(window.TenantName.Text=="Contoso" && window.Shells.Count==3,"Disconnecting waits for that answer");
            window.Answering=(_,_,_)=>true;
            Click("Connection");
            Settle(()=>window.Shells.Count==2 && window.TenantName.Text=="No tenant connected");
            window.Answering=null;
            Settle(()=>run.IsCompleted);
            Check(Titles()=="Dev|QA" && Last().Has(ShellKind.End),"Disconnecting closes that tenant’s tabs and no others");
            window.UseDirectory(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org"));
            tabs[1].Say(ShellState.Running).Wait();
            Settle(()=>window.Shells[1].Working);
            window.ChooseToLeave=_=>true;
            Check(window.LeaveShells(),"Keeping a script lets the app close");
            Settle(()=>tabs[1].Gone && tabs[0].Has(ShellKind.End));
            Check(!tabs[1].Has(ShellKind.End),"A kept script isn’t told to stop, and an idle tab is");
            window.ChooseToLeave=null;
            window.StartShell=null;
            window.Connecting=(_,_,_)=>throw new InvalidOperationException("No sign-in in checks.");
            window.ToggleShell(window,new());
            if(Shown("ShellArea"))window.ToggleShell(window,new());
            window.ProfileStorage=keep;
            foreach(var tab in tabs)tab.Dispose();
            folder.Delete(true);
        }

        // A window that was never shown has no sizes yet.
        void Arrange()
        {
            var content=(FrameworkElement)window.Content;
            foreach(int height in new[]{760,800})
            {
                content.Measure(new Size(1100,height));
                content.Arrange(new Rect(0,0,1100,height));
                content.UpdateLayout();
            }
        }

        // SSO Test App, in a tab of its own
        void CheckTester()
        {
            var folder=Directory.CreateTempSubdirectory("eeid-tester-").FullName;
            string app=Path.Combine(folder,"eeid-tools-sso-test-app");
            List<FakeShell> made=[];
            window.StartShell=async spec=>{var fake=await FakeShell.Make(spec,ShellState.Ready,"> ");made.Add(fake);return fake.Tab;};
            void Press(string name)=>Inside<Button>(window.TestSetupPage).Single(b=>Named(b)==name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string[] Buttons()=>Inside<Button>(window.TestSetupPage).Select(b=>Named(b)==""?b.Content as string??"":Named(b)).ToArray();
            window.PickFolder=()=>null;
            Press("Choose folder: Download");
            Check(made.Count==0,"Without a folder nothing is downloaded");
            window.PickFolder=()=>folder;
            Press("Choose folder: Download");
            Settle(()=>made.Count==1 && made[0].Typed.EndsWith("\r"));
            Arrange();
            Check(made[0].Spec is {Own:true,Name:"SSO Test App",Job:null} && made[0].Typed.EndsWith($"git clone https://github.com/patience0io/eeid-tools-sso-test-app.git '{app}'\r") && window.ShellPanel.IsEnabled && window.DesignPanel.Margin.Bottom>window.ShellPanel.ActualHeight,
                "SSO Test App is downloaded in a tab below the pop-up");
            made[0].Say(ShellState.Running).Wait();
            Settle(()=>!window.Shells[0].Free);
            Directory.CreateDirectory(Path.Combine(app,"scripts"));
            File.WriteAllText(Path.Combine(app,"scripts","Start-TestAppLocally.ps1"),"");
            made[0].Say(ShellState.Ready).Wait();
            Settle(()=>Inside<Button>(window.TestSetupPage).Any(b=>Named(b)=="Run: Setup" && b.IsEnabled));
            Check(Buttons().SequenceEqual(["Get the latest version","Use another folder…","Run: Setup","Copy command: Setup"]) && Told("TestSetupPage").Contains(app),"Once it is there, the setup can run");
            if(drawing)Render("test-setup-panel.png",null,1100,860);
            if(drawing)Render("test-setup-panel-small.png",width:930,height:700);
            Press("Run: Setup");
            Settle(()=>made[0].Typed.EndsWith("-Apply\r"));
            Check(made.Count==1 && made[0].Typed.EndsWith($"Set-Location -LiteralPath '{app}'; "+Commands("TestSetupPage")[0]+"\r"),"The setup runs in its folder, in the same tab");
            Click("DesignGo");
            Inside<Button>(window.TestUsePage).Single(b=>Named(b)=="Fill in: Let someone in").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Settle(()=>made[0].Typed.EndsWith("-Apply"));
            Check(made[0].Typed.EndsWith("-TestUser \"name@example.com\" -Apply"),"A command with an address to fill in waits for Enter");
            if(drawing)Render("test-use-panel.png",null,1100,860);
            Click("DesignBack");
            window.Answering=(_,_,_)=>true;
            var work=window.CloseShell(window.Shells[0]);
            Settle(()=>work.IsCompleted);
            window.Answering=null;
            Directory.Delete(folder,true);
            (window.PickFolder,window.StartShell)=(null,null);
            foreach(var fake in made)fake.Dispose();
            Click("DesignBack");
            Click("DesignGo");
        }

        // Everything that runs a script stays in the window: a setup, a saved script and SSO Test App.
        void CheckInPanel(FakeShell connected)
        {
            void ShowSetupRun()
            {
                window.ShowConnection(0);
                Click("OpenSetup");
                window.UseMgGraph.IsChecked=true;
                Click("DialogNext");
                Click("DialogNext");
                Arrange();
            }
            Guid dev=window.Shells[0].Spec.Tenant,client=window.Shells[0].Spec.Client;
            var before=window.StartShell;
            List<FakeShell> made=[];
            window.StartShell=async spec=>{var fake=await FakeShell.Make(spec,spec.Job==null?ShellState.Ready:ShellState.Running,"> ");made.Add(fake);return fake.Tab;};
            int open=window.Shells.Count;

            // A pop-up that runs a script stays above the panel. Others cover it.
            Click("PreferencesButton");
            Arrange();
            Check(!window.ShellPanel.IsEnabled && !window.Shell.IsEnabled,"A pop-up without scripts locks the PowerShell panel, too");
            Click("PreferencesDone");
            Check(window.ShellPanel.IsEnabled && Shown("ShellAdd"),"Closing it unlocks the panel");
            ShowSetupRun();
            Arrange();
            Check(window.ShellPanel.IsEnabled && window.TerminalView.IsEnabled && !window.Shell.IsEnabled && !window.Body.IsEnabled && window.Login.Margin.Bottom>window.ShellPanel.ActualHeight && !Shown("ShellAdd"),
                "The setup of the app registration leaves PowerShell usable, and nothing else");

            // The registration, from the button to the filled-in IDs
            Guid tenant=Guid.NewGuid(),app=Guid.NewGuid();
            window.SetupTenant.Text=tenant.ToString();
            Click("LaunchSetup");
            Settle(()=>made.Count==1 && window.Shells.Count==open+1);
            var setup=made[0].Spec;
            Check(setup is {Own:true,Name:"Setup",Account:"",Job.File:not null} && setup.Tenant==tenant && setup.Client==Guid.Empty && setup.Job!.Parameters["TenantId"]==tenant.ToString() && setup.Job.Parameters.ContainsKey("Guided") && window.LaunchSetup.Content is "Go on in PowerShell below…",
                "The setup of the app registration runs in a tab of its own");
            Check(!window.ShellChips.Children.OfType<Button>().Any(),"A tab that signs in by itself isn’t asked to sign in");
            if(drawing)Render("setup-running.png",null,1100,860);
            if(drawing)Render("setup-running-small.png",width:930,height:700);
            _=FakeShell.Answer(setup.Job!.Parameters["ResultPipe"]!,[..tenant.ToByteArray(),..app.ToByteArray(),(byte)RegistrationConsent.Unknown]);
            made[0].Say(ShellState.Running).Wait();
            Settle(()=>window.ClientId.Text==app.ToString());
            made[0].Say(ShellState.Ready,ShellState.Finished).Wait();
            Settle(()=>window.Shells[^1].Free);
            Check(window.Target.Text==tenant.ToString() && window.Login.Visibility==Visibility.Visible && window.LaunchSetup.Content is "Run in PowerShell","The IDs come back from the tab by themselves");
            Click("CloseLogin");
            Arrange();
            Check(window.Login.Margin.Bottom==0 && Shown("ShellAdd"),"Afterwards everything is as before");

            // Again: the same tab. This time the script ends without an app.
            ShowSetupRun();
            window.SetupTenant.Text=tenant.ToString();
            Click("LaunchSetup");
            Settle(()=>made[0].Has(ShellKind.Run));
            made[0].Say(ShellState.Ready,ShellState.Failed).Wait();
            Settle(()=>window.LoginError.Text!="");
            Check(made.Count==1 && window.LoginError.Text.StartsWith("No completed registration"),"Running it again uses the same tab, and a script that stops is noticed");
            Click("CloseLogin");
            Settle(()=>window.Shells[^1].Free);
            var leaving=window.LeaveTenant(FakeShell.Tenant(tenant,app,"Contoso New","contosonew.example.org"));
            Settle(()=>leaving.IsCompleted);
            Check(leaving.Result && window.Shells.Count==open,"Disconnecting closes the setup tabs of that tenant, too");

            // The app for sending email, while the page waits
            Guid mailTenant=Guid.NewGuid(),mailApp=Guid.NewGuid();
            var mailBefore=window.mail.Mail;
            window.mail.Mail=mailBefore with{Tenant=mailTenant.ToString(),Client=""};
            var making=window.CreateMailApp();
            Settle(()=>made.Count==2 && window.Shells.Count==open+1);
            Settle(()=>Shown("WaitPanel"));
            Check(made[1].Spec is {Own:true,Name:"Email setup"} && made[1].Spec.Tenant==mailTenant && window.ShellPanel.IsEnabled && window.TerminalView.IsEnabled && Shown("WaitPanel"),"The app for sending email is set up in a tab, which stays usable while the page waits");
            _=FakeShell.Answer(made[1].Spec.Job!.Parameters["ResultPipe"]!,[..mailTenant.ToByteArray(),..mailApp.ToByteArray(),(byte)RegistrationConsent.Granted]);
            made[1].Say(ShellState.Running).Wait();
            Settle(()=>making.IsCompleted);
            Check(window.mail.Mail.Client==mailApp.ToString() && !Shown("WaitPanel"),"Its client ID is filled in");
            window.mail.Mail=mailBefore;
            window.Answering=(_,_,_)=>true;
            var closing=window.CloseShell(window.Shells[^1]);
            Settle(()=>closing.IsCompleted);
            window.Answering=null;

            // A script that needs more than the app may do
            var folder=Directory.CreateTempSubdirectory("eeid-panel-").FullName;
            var narrow=FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org");
            narrow.Share=null;
            window.UseDirectory(narrow);
            var one=window.RunSaved(Path.Combine(folder,"EEID-CreateFlow.ps1"),"Create a user flow");
            Settle(()=>one.IsCompleted);
            Check(one.Result!=null && window.Shells[0].Job is {Title:"Create a user flow",File:not null} job && job.Parameters.ContainsKey("Apply") && window.Shells.Count==open,"A script opens in the panel, also when the app’s own access isn’t enough for it");
            connected.Say(ShellState.Ready,ShellState.Finished).Wait();
            Settle(()=>window.Shells[0].Free);
            window.UseDirectory(FakeShell.Tenant(dev,client,"Contoso Dev","contosodev.example.org"));

            // A script that was saved
            window.Status.Text="Saved.";
            window.ScriptSaved(Path.Combine(folder,"Ana's list.ps1"),("Csv",Path.Combine(folder,"a.csv")),("Other",null));
            Check(Shown("ScriptHere"),"A saved script can be opened in PowerShell");
            if(drawing)Render("script-saved.png");
            window.Status.Text="Something else";
            Check(!Shown("ScriptHere"),"The offer goes away with the next message");
            window.ScriptSaved(Path.Combine(folder,"Ana's list.ps1"),("Csv",Path.Combine(folder,"a.csv")),("Other",null));
            Click("ScriptHere");
            Settle(()=>connected.Typed.Contains("a.csv"));
            Check(connected.Typed.EndsWith($@"& '{folder}\Ana''s list.ps1' -Csv '{folder}\a.csv'") && !Shown("ScriptHere") && window.Shells[0].Free,"Its command waits at the prompt until someone presses Enter");
            Directory.Delete(folder,true);
            window.StartShell=before;
            lock(connected.Heard)connected.Heard.Clear();
            foreach(var fake in made)fake.Dispose();
        }

        void CheckFollowUp()
        {
            bool render=drawing;
            Guid Id(int n)=>new(n,0,0,new byte[8]);
            string folder=Path.Combine(AppContext.BaseDirectory,"follow-up"),log=Path.Combine(folder,"conversion.jsonl"),list=Path.ChangeExtension(log,".csv");
            if(Directory.Exists(folder))Directory.Delete(folder,true);
            Directory.CreateDirectory(folder);
            File.WriteAllText(list,"Name,ObjectId,Email\n"+string.Join("\n",new[]{"ana","bo","cleo","dee"}.Select((n,i)=>$"{n},{Id(i+1)},{n}@example.org")));
            string digest=Import.Read(list).Digest;
            var flow=Guid.NewGuid();
            string Line(int record,string state,bool same=false,string target="EmailPassword",Guid? tenantId=null)=>JsonSerializer.Serialize(new{TenantId=tenantId??PeopleChecks.Tenant,Flow=flow,Target=target,CsvHash=digest,Column=2,
                Row=new{Record=record,Status="",State=state,UserId=Id(record),NewId=same || state=="planned"?(Guid?)null:Id(record+100),InPlace=same}});
            void Write(params string[] lines)=>File.WriteAllLines(log,lines);
            Write(Line(1,"planned"),Line(1,"converted"),Line(2,"converted",true),Line(3,"started"),Line(4,"planned"),Line(4,"planned")[..40]);
            var read=ConversionJournal.Read(log);
            Check(read.People.Select(p=>p.State).SequenceEqual(["converted","converted","started","planned"]) && read.EmailColumn==2 && read.People[1].NewId==null && read.People[0].NewId==Id(101),"The last whole line about a person counts");
            string Refused(params string[] lines){Write(lines);try{ConversionJournal.Read(log);return "";}catch(InvalidDataException e){return e.Message;}}
            Check(Refused(Line(1,"converted",target:"EmailOTP")).Contains("change to email codes") && Refused("{\"a\":1}").StartsWith("This isn’t a journal") && Refused("text").StartsWith("This isn’t a journal") && Refused().StartsWith("This isn’t a journal") &&
                Refused(Line(1,"converted"),Line(2,"converted",tenantId:Id(9))).Contains("mixes two"),"Other files are refused with a reason");
            Write(Line(1,"converted"),Line(5,"converted"));
            Click("OpenConversion");
            Pick("Finish or undo a conversion");
            Click("GuideNext");
            window.UseJournal(log);
            Check(!window.GuideNext.IsEnabled && Says("The journal is damaged"),"A journal that names people outside its list is refused");
            Click("GuideExit");
            Write(Line(1,"converted"),Line(2,"finished"),Line(3,"started"),Line(4,"planned"));
            Click("OpenConversion");
            Pick("Finish or undo a conversion");
            Check(Steps()=="Start > Journal > Finish or undo","An earlier conversion has its own short path");
            Click("GuideNext");
            Check(window.GuideNeeds.Text=="Choose the journal","It starts with the journal");
            window.UseJournal(log);
            Check(window.GuideNext.IsEnabled && Says("Matches the journal") && Says("1  Interrupted, undo now") && Says("1  Converted, not finished"),"The list beside the journal is found, and progress is shown");
            if(render)Render("convert-journal.png");
            File.AppendAllText(list,"\n");
            window.UseJournal(log);
            Check(!window.GuideNext.IsEnabled && Says("isn’t the list from this conversion"),"A changed list is refused");
            File.WriteAllText(list,File.ReadAllText(list).TrimEnd('\n'));
            window.UseJournal(log);
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled,"Finish or undo is a choice");
            Pick("Finish");
            string Given()=>string.Join(' ',window.FollowUp().Parameters.Select(p=>p.Value==null?"-"+p.Key:$"-{p.Key} {p.Value}"));
            var script=window.FollowUp().Script;
            Check(window.GuideNext.IsEnabled && Given()==$"-Csv {list} -Apply -Journal {log} -Finish" && script.Contains($"$flowId = '{flow}'") && script.Contains(digest) && script.Contains("$columns = @(2,-1,-1,-1)"),
                "Finishing uses the same list, flow and email column");
            Pick("Undo");
            Check(window.GuideNeeds.Text=="Choose who should go back" && Offered("ana@example.org") && Offered("cleo@example.org") && !Offered("dee@example.org"),"Undo asks who, and leaves out people who were never converted");
            Pick("cleo@example.org");Pick("ana@example.org");
            if(render)Render("convert-follow-up.png");
            Check(window.GuideNext.IsEnabled && Given().EndsWith("-Undo -Only 1,3") && window.FollowUp().People.SequenceEqual(["ana@example.org","cleo@example.org"]),"Only the chosen people go back");
            Click("GuideExit");
            Directory.Delete(folder,true);
        }

        void CheckConvertGuide()
        {
            bool render=drawing;
            Pick("Help me prepare a CSV");
            Click("GuideNext");
            Check(!window.GuideNext.IsEnabled && Offered("To a work account"),"Conversion asks which change to make");
            if(render)Render("convert-2.png");
            Pick("To a work account");
            Check(window.Operation.SelectedIndex==2,"Work accounts use the check-only path");
            Check(!Steps().Contains("What to expect"),"A check that changes nothing has no risks to confirm");
            Pick("From email code to password");
            Check(Steps().Contains("Change > What to expect > User flow"),"Both conversions explain what changes first");
            Click("GuideNext");
            bool Told(string text)=>Inside<DockPanel>(window.GuideBody).Any(d=>Named(d).Contains(text));
            Check(Told("Object ID: New ID") && Told("Groups: Later") && Told("Authenticator app and phone: Not copied") && Told("Object ID, groups and apps: Stays") && window.GuideNeeds.Text=="Confirm this to continue","A password can mean a new account, and says what is lost");
            Pick("Password reset works in this user flow");
            Check(window.GuideNext.IsEnabled,"The point is confirmed");
            if(render)Render("convert-risks-password.png",null,1100,1090);
            Click("GuideBack");
            Pick("From password to email code");
            Check(window.Operation.SelectedIndex==1,"Changing the choice changes the conversion");
            Click("GuideNext");
            Check(Told("Passkeys: Not available") && Told("Going back to a password: Possible") && window.GuideNext.IsEnabled,"Email codes come with a warning about passkeys and say who can go back");
            if(render)Render("convert-risks-code.png",null,1100,900);
            Click("GuideNext");
            Check(window.GuideQuestion.Text.StartsWith("Which user flow") && Inside<ComboBox>(window.GuideBody).Contains(window.TargetProvider) && window.GuideNext.IsEnabled,"The user flow finder moves into the setup");
            if(render)Render("convert-3.png");
            Click("GuideNext");
            Check(!Inside<ComboBox>(window.GuideBody).Contains(window.TargetProvider) && Inside<ComboBox>(window.Mapping).Contains(window.TargetProvider) && !Offered("Find eligible people"),"Borrowed controls return to their page and offline cannot look people up");
            if(render)Render("convert-4.png");
            window.LoadUsers(Csv("convert.csv","ObjectId,Email","22222222-2222-2222-2222-222222222222,ana@example.org"));
            Settle(()=>window.GuideNext.IsEnabled);
            Click("GuideNext");
            Check(Shown("Workflow") && window.Table.Items.Count==1 && window.Script.IsEnabled && !window.Migration.IsEnabled && !window.Apply.IsEnabled && !Shown("Mapping"),"Conversion checks the file and stays read-only offline");
            if(render)Render("convert-5.png");
            Click("WorkflowPrevious");
            window.LoadUsers(Csv("emails.csv","Email","ana@example.org"));
            Settle(()=>window.Email.Items.Count==2 && window.GuideSteps.Children.Count==7);
            Check(Steps().Contains("Columns"),"A file without object IDs is explained before checking");
        }

        void CheckAttention()
        {
            Check(window.Attention.Items.Count>0 && !Shown("AllClear"),"Overview lists what needs attention");
            var item=window.Attention.Items.Cast<MainWindow.AttentionItem>().First(i=>i.Action=="Review apps");
            Check(item.Detail.Contains("stops signing in"),"Attention items say what goes wrong");
            item.Open();
            Check(Shown("Explorer") && ActivePicks().SequenceEqual(["Certificates and secrets: Expired","Certificates and secrets: Expires within 30 days"]) && window.InventoryList.Items.Cast<InventoryItem>().Select(i=>i.Name).SequenceEqual(["Customer portal"]),"Attention buttons open Apps with the matching filters on");
            var bare=inventory with{Items=inventory.Items.Where(i=>i.Area is not (Graph.Flows or Graph.Branding) && !i.Fields.ContainsKey("Credential review")).ToArray(),Issues=new(){["Themes"]="Needs access"}};
            Check(window.NeedsAttention(bare).Select(i=>i.Action).SequenceEqual(["Create a user flow","Open branding","See details"]) && MainWindow.CoverageNote(bare).Contains("Needs access"),
                "Missing flows, branding and unreadable sections are named");
            var fine=inventory with{Items=inventory.Items.Where(i=>!i.Fields.ContainsKey("Credential review")).ToArray(),Issues=[]};
            window.PresentInventory(fine);
            Click("NavOverview");
            Check(window.Attention.Items.Count==0 && Shown("AllClear") && window.Findings.Text.StartsWith("Nothing needs attention"),"A healthy tenant says so");
            foreach(var (task,shown) in new[]{("TaskCreate","GuidePage"),("TaskUpdate","GuidePage"),("TaskConvert","GuidePage")})
            {
                Click("NavOverview");
                Click(task);
                Check(Shown(shown) && !Shown("Home"),task+" opens its task");
                Click("GuideExit");
                Check(Shown("UserCatalog") && Shown("Home"),task+" returns to Users");
            }
            window.PresentInventory(inventory);
            Click("NavOverview");
        }

        // Last, because radio buttons with the same group name affect each other across windows that were never shown.
        CheckWelcome();
        if(args.Contains("--fits"))
        {
            Console.WriteLine($"Most layouts for one page: {most}");
            Check(cutPages==0,"Every page fits a small laptop, the smallest window and every page size");
            Check(texts>5000 && controls>1000,$"Read {texts:N0} texts and {controls:N0} controls");
            Check(unnamed.Count==0,"A screen reader can name every control: "+string.Join(" | ",unnamed));
            Check(faint.Count==0,"All text has enough contrast: "+string.Join(" | ",faint));
        }

        // Controls a screen reader can't name, and text that is hard to read on its background.
        void Readable(string page,DependencyObject? view=null)
        {
            static double Light(Color c)
            {
                static double Part(byte b){double v=b/255d;return v<=.03928?v/12.92:Math.Pow((v+.055)/1.055,2.4);}
                return .2126*Part(c.R)+.7152*Part(c.G)+.0722*Part(c.B);
            }
            void Walk(DependencyObject item,Color behind)
            {
                if(item is UIElement {Visibility:not Visibility.Visible} or UIElement {IsEnabled:false} or UIElement {Opacity:<1} || item is Image)return;
                var fill=item switch{Border b=>b.Background,Panel b=>b.Background,Control b when item is not System.Windows.Controls.Primitives.ButtonBase=>b.Background,_=>null};
                if(fill is SolidColorBrush {Color.A:255} solid)behind=solid.Color;
                else if(fill is GradientBrush or ImageBrush)return;
                if(item is Button or TextBox or ComboBox or CheckBox or RadioButton or Expander or ListBox or DataGrid or Slider or TabItem)
                    if(item is FrameworkElement {TemplatedParent:null,ActualWidth:>0} control && System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(control) is {} peer)
                    {
                        string name=peer.GetName();
                        controls++;
                        // An icon alone is read out as nonsense.
                        if(name=="" || name.All(ch=>ch>='\uE000' && ch<='\uF8FF') || name.StartsWith("System.") || name.StartsWith("Eeid."))unnamed.Add($"{page}: {control.GetType().Name} {control.Name} {name}".Trim());
                    }
                if(item is TextBlock {ActualWidth:>0} text && text.Text.Trim()!="" && text.Foreground is SolidColorBrush ink)
                {
                    texts++;
                    double a=Light(ink.Color),b=Light(behind),ratio=(Math.Max(a,b)+.05)/(Math.Min(a,b)+.05);
                    bool large=text.FontSize>=24 || text.FontSize>=18.5 && text.FontWeight>=FontWeights.Bold,icon=text.Text.All(ch=>ch>='\uE000' && ch<='\uF8FF');
                    if(ratio<(large || icon?3:4.5))faint.Add($"{ratio:0.0} {ink.Color} on {behind} \"{text.Text[..Math.Min(24,text.Text.Length)]}\" {page}");
                }
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)Walk(VisualTreeHelper.GetChild(item,i),behind);
            }
            Walk(view??(DependencyObject)window.Content,Colors.White);
        }

        void CheckPreferences()
        {
            // Never the profiles of whoever runs the tests.
            var keep=(window.ProfileStorage,window.Emails,window.Answering);
            var (plans,last)=(session.Plans.ToArray(),session.Last);
            var folder=Directory.CreateTempSubdirectory("eeid-preferences-");
            string profiles=Path.Combine(folder.FullName,"connections.json"),emails=Path.Combine(folder.FullName,"emails.json"),script=Path.Combine(folder.FullName,"keep.ps1");
            File.WriteAllText(script,"keep");
            window.ProfileStorage=new(profiles);
            window.Emails=new(emails);
            Guid one=Guid.NewGuid(),two=Guid.NewGuid();
            Button Clear(string name)=>window.KeptRows.Children.Cast<Border>().Select(b=>((DockPanel)b.Child).Children.OfType<Button>().Single()).Single(b=>System.Windows.Automation.AutomationProperties.GetName(b).EndsWith(": "+name));
            string Line(string name)=>string.Join(" / ",((DockPanel)Clear(name).Parent).Children.OfType<StackPanel>().Single().Children.Cast<TextBlock>().Select(t=>t.Text));
            void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            string asked="";
            bool yes=false;
            window.Answering=(title,message,_)=>{asked=title+"\n"+message;return yes;};
            Click("PreferencesButton");
            Check(Shown("PreferencesDialog") && !window.Shell.IsEnabled && window.PreferView.SelectedIndex==window.PageView.SelectedIndex && window.PreferSize.SelectedIndex==window.PageSize.SelectedIndex,"Preferences shows the settings in use");
            Check(Line("Connection profiles")=="Connection profiles / Nothing saved" && !Clear("Connection profiles").IsEnabled && !Clear("Email templates").IsEnabled,"What isn’t saved can’t be cleared");
            Click("PreferencesDone");
            Check(!Shown("PreferencesDialog") && window.Shell.IsEnabled,"Preferences closes");
            // The bar at its fullest: in a narrow window the icon is enough.
            var (shown,content)=(window.HideUnusable.Visibility,(FrameworkElement)window.Content);
            void Lay(int width){for(int i=0;i<2;i++){content.Measure(new(width,700));content.Arrange(new(0,0,width,700));content.UpdateLayout();}}
            window.HideUnusable.Visibility=Visibility.Visible;
            Lay(930);
            Check(!Shown("PreferencesLabel") && Shown("PreferencesButton") && (string)window.PreferencesButton.ToolTip!="","In a narrow window Preferences is an icon with a tip");
            if(drawing)Render("preferences-narrow.png",null,930,700);
            Lay(1500);
            Check(Shown("PreferencesLabel"),"With room, Preferences has its name");
            window.HideUnusable.Visibility=shown;

            window.ProfileStorage.Change(null,new("Contoso dev",one,Guid.NewGuid()));
            window.ProfileStorage.Change(null,new("Contoso test",two,Guid.NewGuid()));
            window.Emails.Keep(new EmailTemplate("Welcome back","Hi","Hi","Hi"));
            window.Emails.KeepSetup(new(Way:MainWindow.ByServer,Server:"mail.example.com",From:"help@example.com"){Name="Support"});
            window.Emails.Keep(one,window.Emails.Look(one)??new EmailLook());
            Click("PreferencesButton");
            Check(Line("Connection profiles")=="Connection profiles  ·  2 / Contoso dev, Contoso test" && Line("Email setups").EndsWith("Support") && Line("Email sender and colors").EndsWith("Company, colors and logo for Contoso dev"),"Each line names what is saved");
            window.UpdateLayout();
            if(drawing)Render("preferences.png");
            if(drawing)Render("preferences-small.png",null,930,700);
            Press(Clear("Connection profiles"));
            Check(asked.StartsWith("Clear connection profiles?") && asked.Contains("Contoso dev") && window.ProfileStorage.Read().Length==2,"Clearing asks first, and Cancel keeps everything");
            yes=true;
            Press(Clear("Email templates"));
            Check(window.Emails.Templates.Count==0 && new EmailStore(emails) is {Templates.Count:0,Setups.Count:1,Looks.Count:1} && window.PreferencesSaid.Text=="Cleared: email templates.","Clearing one thing keeps the rest");
            Press(Clear("Connection profiles"));
            Check(window.ProfileStorage.Read().Length==0 && window.Profiles.Items.Count==1,"Profiles go from the file and from Connect tenant");

            window.PreferView.SelectedIndex=1;
            window.PreferSize.SelectedIndex=0;
            Check(window.Minimal && window.PageView.SelectedIndex==1 && window.PageSize.SelectedIndex==0 && window.ResetLook.IsEnabled,"View and page size change right away");
            Click("ResetLook");
            Check(!window.Minimal && window.PageSize.SelectedIndex==2 && window.PreferSize.SelectedIndex==2 && window.PreferView.SelectedIndex==0 && !window.ResetLook.IsEnabled,"Reset look brings the first look back");
            bool on=window.NotifyBox.IsChecked==true;
            window.PreferNotify.IsChecked=!on;Click("PreferNotify");
            Check(window.NotifyBox.IsChecked==!on,"The choice about new versions is the same as in About");

            File.WriteAllText(profiles,"broken");
            Click("PreferencesDone");Click("PreferencesButton");
            Check(!Clear("Connection profiles").IsEnabled && Line("Connection profiles").Contains("can’t be read"),"A file that can’t be read is left alone");
            window.ProfileStorage=new(Path.Combine(folder.FullName,"new.json"));
            window.ProfileStorage.Change(null,new("Contoso dev",one,Guid.NewGuid()));
            Click("ClearAll");
            Check(asked.Contains("Connection profiles (1)") && asked.Contains("Email setups (1)") && !asked.Contains("Email templates"),"Clear all lists what goes");
            Check(session.Plans.Values.All(p=>!p.Begun),"Clear all also forgets the wizard’s answers");
            Check(window.ProfileStorage.Read().Length==0 && window.Emails is {Setups.Count:0,Looks.Count:0} && File.ReadAllText(script)=="keep" && File.ReadAllText(profiles)=="broken" && window.NotifyBox.IsChecked==!on && !window.ClearAll.IsEnabled && window.PreferencesSaid.Text=="Everything is cleared.",
                "Clear all keeps other files and the choice about new versions");
            if(drawing)Render("preferences-cleared.png");
            window.PreferNotify.IsChecked=on;Click("PreferNotify");
            Click("PreferencesDone");
            using(File.Open(emails,FileMode.Open,FileAccess.Read,FileShare.Read))
            {
                window.Emails.Keep(one,new EmailLook());
                Check(!window.Emails.Clear(looks:true) && window.Emails.Looks.Count==1,"What can’t be written isn’t shown as cleared");
            }
            (window.ProfileStorage,window.Emails,window.Answering)=keep;
            foreach(var plan in plans)session.Plans[plan.Key]=plan.Value;
            session.Last=last;
            window.RestoreLearning();
            folder.Delete(true);
        }

        void CheckVersions()
        {
            var own=Version.Parse(Product.Version);
            string next=$"v{own.Major}.{own.Minor+1}.0",shown=next[1..];
            var hub=new VersionChecks.Hub(()=>VersionChecks.Json(VersionChecks.Releases((next,"",false))));
            var now=new DateTimeOffset(2027,1,10,9,0,0,TimeSpan.Zero);
            (window.NewsFrom,window.Today,window.UpdatePolicy)=(new HttpClient(hub),()=>now,null);
            void Look()=>window.LookForVersion().GetAwaiter().GetResult();
            string Foot()=>(string)window.ProductFoot.Content;
            Look();Look();
            Check(hub.Asked.Count==1 && Foot()==$"Version {Product.Version}  ·  Update available","A newer version shows at the bottom, after one question");
            if(drawing)Render("version-foot.png");
            Click("ProductFoot");
            Check(Shown("NewsCard") && window.NewsTitle.Text==$"Version {shown} is out" && window.NewsText.Text==$"You have {Product.Version}." && window.NotifyBox.IsChecked==true && Shown("CheckVersion"),"About names both versions");
            if(drawing)Render("version-about.png");
            Click("ShowNotices");
            Check(!Shown("NewsCard") && !Shown("NotifyPane"),"A document is shown alone");
            Click("AboutBack");
            Check(Shown("NewsCard") && Shown("NotifyPane"),"Back brings both again");
            hub.Answer=()=>VersionChecks.Json(VersionChecks.Releases((next,"### Security\n- fix",false)));
            Click("CheckVersion");
            Check(hub.Asked.Count==2 && window.NewsText.Text.Contains("security problem") && window.VersionAnswer.Text==$"Version {shown} is out.","Check now asks right away, and a security fix says so");
            Check(Foot().EndsWith("Security update available"),"A security fix also shows at the bottom");
            if(drawing)Render("version-security.png");
            hub.Answer=()=>throw new HttpRequestException("offline");
            Click("CheckVersion");
            Check(window.VersionAnswer.Text.StartsWith("GitHub couldn’t be asked") && Shown("NewsCard"),"Without a connection, what is known stays");
            hub.Answer=()=>VersionChecks.Json(VersionChecks.Releases(("v"+Product.Version,"",false)));
            Click("CheckVersion");
            Check(window.VersionAnswer.Text=="You have the latest version." && !Shown("NewsCard") && Foot().EndsWith("Patience0"),"The latest version says so");
            window.NotifyBox.IsChecked=false;
            Click("NotifyBox");
            Click("AboutDone");
            int before=hub.Asked.Count;
            now=now.AddDays(29);Look();
            Check(!Shown("UpdateAsk") && hub.Asked.Count==before,"Turned off, it never asks GitHub");
            now=now.AddDays(1);Look();
            Check(Shown("UpdateAsk") && Shown("UpdateAskCheck") && Shown("UpdateAskOn") && hub.Asked.Count==before,"After a month it offers to check, and still sends nothing");
            if(drawing)Render("version-remind.png");
            Click("UpdateAskClose");
            now=now.AddDays(29);Look();
            Check(!Shown("UpdateAsk"),"Not now is quiet for another month");
            now=now.AddDays(1);Look();
            hub.Answer=()=>VersionChecks.Json(VersionChecks.Releases((next,"",false)));
            Click("UpdateAskCheck");
            Check(hub.Asked.Count==before+1 && window.UpdateAskText.Text==$"Version {shown} is out." && Shown("UpdateAskNews") && !Shown("UpdateAskCheck"),"Check now answers in the same place");
            if(drawing)Render("version-remind-found.png");
            Click("UpdateAskClose");
            now=now.AddDays(30);Look();
            Click("UpdateAskOn");
            Check(window.UpdateAskText.Text.StartsWith("Notices are on. ") && hub.Asked.Count==before+2,"The notices can be turned on there");
            Click("UpdateAskClose");
            now=now.AddDays(1);Look();
            Check(hub.Asked.Count==before+3,"From then on it asks once a day again");
            window.UpdatePolicy="Off";
            now=now.AddDays(90);Look();
            Click("ProductFoot");
            Check(hub.Asked.Count==before+3 && !Shown("UpdateAsk") && !window.NotifyBox.IsEnabled && window.NotifyBox.IsChecked==false && window.NotifyNote.Text.Contains("organization"),"An organization’s choice comes first, without reminders");
            window.UpdatePolicy=null;
            hub.Answer=()=>VersionChecks.Json(VersionChecks.Releases(("v"+Product.Version,"",false)));
            Click("CheckVersion");
            Click("AboutDone");
            Check(Foot().EndsWith("Patience0"),"The version footer is back to normal");
        }

        // The role, the search, the one-page test, and access for the help desk.
        void CheckHelpDesk()
        {
            bool render=drawing;
            var (tenant,live)=Task.Run(PeopleChecks.Connect).GetAwaiter().GetResult();
            live.MoreGroups();
            void Tap(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void ClosePrefs()=>Click("PreferencesDone");
            bool On(UIElement item)=>item.Visibility==Visibility.Visible;
            string Said(TextBlock t)=>t.Inlines.Count>1?string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r=>r.Text)):t.Text;
            static SignInRoute Start(Guid id,string address)=>new(PeopleChecks.Tenant,id,"Start address",address,"");
            InventoryItem App(string id,string name,string? start,Action<Dictionary<string,string>>? more=null)
            {
                var fields=new Dictionary<string,string>{["Enterprise object"]=Guid.NewGuid().ToString(),["Enabled"]="true"};
                more?.Invoke(fields);
                return new(Graph.Apps,id,name,"OIDC",fields){SignIns=start==null?[]:[Start(Guid.Parse(id),start)]};
            }
            var portal=App("a0000000-0000-0000-0000-000000000001","Portal for customers","https://portal.example.org");
            var shop=App("a0000000-0000-0000-0000-000000000002","Shop",null);
            var tool=App("a0000000-0000-0000-0000-000000000003","EEID Tools - Help desk","https://tool.example.org",f=>f["EEID client"]="true");
            var off=App("a0000000-0000-0000-0000-000000000004","Closed portal","https://closed.example.org",f=>f["Enabled"]="false");
            var flow=new InventoryItem(Graph.Flows,"f0000000-0000-0000-0000-000000000001","Portal sign-up","",new(){["Applications"]="Portal for customers"});
            InventoryItem Count(string area,string total)=>new(area,area,area,"",new(){["Total"]=total});
            var data=new Inventory(tenant.Tenant,DateTimeOffset.UtcNow,[Count("Users","2548"),Count("Groups","36"),portal,shop,tool,off,flow],new());
            string[] usual=HelpTask.ScopesOf(HelpTask.Usually);
            tenant.Learn(usual);

            // ---- Hidden, not dimmed ----
            window.UseDirectory(tenant,help:true);
            window.PresentInventory(data);
            Click("NavOverview");
            Button[] gone=[window.NavAuthentication,window.NavBranding,window.NavConfig,window.NavGuides,window.UsernameGuide,window.OpenSwitch,window.UndeleteUsers,window.OpenGroups,window.OpenSmartGroup,window.OpenRemovalTag,window.UndeleteGroups,
                window.TaskGroups,window.TaskBrand,window.TaskConvert,window.OpenConversion];
            Button[] kept=[window.NavOverview,window.NavUsers,window.NavGroups,window.NavApplications,window.FindUsers,window.CreateUsers,window.UpdateProfiles,window.OpenMembership,window.OpenRemoval,
                window.TaskFind,window.TaskCreate,window.TaskUpdate,window.TaskAdd,window.TaskRemove,window.TaskTest];
            Check(gone.All(b=>!On(b)) && kept.All(b=>On(b) && b.IsEnabled),"The help desk sees its own tools and nothing else: "+string.Join(", ",gone.Where(On).Concat(kept.Where(b=>!On(b))).Select(b=>b.Name)));
            Check(Shown("Dashboard") && Shown("LimitedAccess") && window.Metrics.Items.Cast<MainWindow.Metric>().Select(m=>m.Count+" "+m.Label).SequenceEqual(["2548 Users","36 Groups","3 Apps"]) && !Shown("AttentionPanel") && !Shown("HideUnusable") && Shown("AskMore") && window.ReportKind.Items.Count==1,
                "The help desk has its own Overview with three counts");
            if(render){Render("helpdesk-overview.png");Render("helpdesk-overview-small.png",null,930,700);}
            Check(kept.All(b=>AccessPrompt.GetAccess(b)==ToolAccess.Full),"Nothing that shows still needs access");
            foreach(string blocked in new[]{"NavAuthentication","NavBranding","NavConfig"})
            {
                Click(blocked);
                Check(Shown("Dashboard") && !Shown("ConfigCatalog"),blocked+" can’t open for the help desk");
            }
            // Each task brings exactly the permissions that its tools check.
            foreach(var (id,tools) in new (string,Button[])[]{("find",[window.TaskFind,window.FindUsers]),("create",[window.TaskCreate,window.CreateUsers]),("update",[window.TaskUpdate,window.UpdateProfiles]),
                ("groups",[window.TaskAdd,window.TaskRemove,window.OpenMembership,window.OpenRemoval]),("apps",[window.TaskTest,window.NavApplications]),("convert",[window.TaskConvert,window.OpenConversion])})
            {
                var one=Task.Run(PeopleChecks.Connect).GetAwaiter().GetResult().Graph;
                one.Learn(["Organization.Read.All"]);
                window.UseDirectory(one,help:true);
                window.PresentInventory(data);
                Click("NavOverview");
                Check(tools.All(b=>!On(b)),$"Without permissions, {id} isn’t offered");
                one.Learn(HelpTask.ScopesOf(new HashSet<string>{id}));
                Click("NavUsers");
                Check(tools.All(On),$"The permissions for {id} are enough to offer it");
            }
            window.UseDirectory(tenant,help:true);
            Click("NavOverview");
            Settle(()=>Shown("Dashboard") && window.Body.IsEnabled);
            window.PresentInventory(data);

            // ---- Search ----
            Border[] Rows()=>window.SearchResults.Children.OfType<Border>().Where(b=>b.Tag is string).ToArray();
            string Title(Border row)=>((System.Windows.Documents.Run)Inside<TextBlock>(row).Single(t=>t.ToolTip!=null).Inlines.FirstInline).Text;
            Border Row(string kind,string name)=>Rows().Single(r=>Equals(r.Tag,kind) && Title(r)==name);
            string[] Offers(Border row)=>[..Inside<Button>(row).Where(b=>b.ContextMenu==null).Select(b=>(string)b.Content),..Inside<Button>(row).Where(b=>b.ContextMenu!=null).SelectMany(b=>b.ContextMenu.Items.OfType<MenuItem>()).Select(m=>(string)m.Header)];
            void Do(Border row,string action)
            {
                if(Inside<Button>(row).FirstOrDefault(b=>Equals(b.Content,action)) is {} first)Tap(first);
                else Inside<Button>(row).Single(b=>b.ContextMenu!=null).ContextMenu.Items.OfType<MenuItem>().Single(m=>Equals(m.Header,action)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            void Search(string text)
            {
                window.SearchBox.Text=text;
                _=window.RunSearch();
                Settle(()=>!window.Searching);
            }
            bool Heard(string text)=>Inside<TextBlock>(window.SearchResults).Any(t=>Said(t).Contains(text));
            int before=live.Writes.Count;
            Search("Por");
            Check(!Shown("OverviewRest") && Rows().Select(r=>r.Tag+" "+Title(r)).SequenceEqual(["Group Portal","Group Portal","Group Portal by rule","App Closed portal","App Portal for customers"]),"One search finds groups and apps, and no user flows for the help desk: "+string.Join(", ",Rows().Select(r=>r.Tag+" "+Title(r))));
            Check(Offers(Row("Group","Portal by rule")).SequenceEqual(["Copy ID"]) && Heard("A rule decides who is in it"),"A group with a rule says why its members can’t be changed");
            Check(Offers(Rows()[0]).Concat(Offers(Rows()[1])).Contains("Add members"),"An ordinary group offers its members");
            Check(Offers(Row("App","Closed portal")).SequenceEqual(["Open","Who has access"]),"An app that is turned off can’t be tested");
            Check(Offers(Row("App","Portal for customers")).SequenceEqual(["Open","Test sign-in","Who has access"]),"An app offers the test and who has access");
            if(render){Render("search.png");Render("search-small.png",null,930,700);}
            Search("EEID Tools");
            Check(Rows().Length==1 && Offers(Rows()[0]).SequenceEqual(["Copy ID"]) && Heard("Decides who can use this app"),"The help desk can’t change who may use the app, and doesn’t see its registration");
            Search("ana");
            Check(Offers(Row("Person","Ana Silva")).SequenceEqual(["Open","Add to a group"]),"A person offers only what this registration allows: "+string.Join(", ",Offers(Row("Person","Ana Silva"))));
            Search("nobody here");
            Check(Rows().Length==0 && Heard("Nothing found"),"No match says so");
            window.SearchBox.Text="a";
            Check(Shown("OverviewRest") && !Shown("SearchResults"),"One letter searches nothing");
            live.HideGroups=true;
            Search("Por");
            Check(Rows().Length==2 && Heard("Groups aren’t in these results. Check GroupMember.Read.All"),"One list that can’t be read doesn’t hide the others");
            live.HideGroups=false;
            Check(live.Writes.Count==before,"Searching changes nothing");
            Search("Beta");
            Do(Row("Group","Beta testers"),"Add members");
            Check(Shown("GuidePage") && window.GuideQuestion.Text=="Who should be added?","Add members opens the guide with this group");
            Click("GuideExit");
            Click("NavOverview");
            Search("ana");
            Do(Row("Person","Ana Silva"),"Add to a group");
            Check(Shown("GuidePage") && !window.GuideQuestion.Text.StartsWith("Who should"),"Add to a group starts with this person: "+window.GuideQuestion.Text);
            Click("GuideExit");
            Click("NavOverview");
            Search("ana");
            Do(Row("Person","Ana Silva"),"Open");
            Settle(()=>Shown("GuidePage") && window.GuideQuestion.Text=="Ana Silva");
            Check(true,"Open shows the person");
            Click("GuideExit");
            Click("NavOverview");

            // ---- The sign-in test ----
            window.SearchBox.Clear();
            Click("TaskTest");
            Check(Shown("TryDialog") && window.TryChoices.Select(a=>a.Name).SequenceEqual(["Portal for customers","Shop"]) && window.TryApps.SelectedItem==null && !window.TryOpen.IsEnabled,"The test asks for one app, without this tool or apps that are off");
            window.TryApps.SelectedItem=portal;
            Check(window.TryCopy.IsEnabled && !Shown("TryAsk") && window.TryNote.Text.Contains("test customer"),"An app with a start address can be opened");
            if(render){Render("try.png");Render("try-small.png",null,930,700);}
            window.TryApps.SelectedItem=shop;
            Check(!Shown("TryOpen") && Shown("TryAsk") && MainWindow.StartAddressRequest(shop).Contains(shop.Id),"Without a start address, there is a request for the administrator");
            if(render)Render("try-ask.png");
            Click("CloseTry");
            Check(!Shown("TryDialog") && window.Shell.IsEnabled,"The test closes");
            window.PresentInventory(data with{Items=[portal]});
            Click("TaskTest");
            Check(Equals(window.TryApps.SelectedItem,portal),"A single app is already chosen");
            Click("CloseTry");
            window.PresentInventory(data);

            // ---- Asking an administrator ----
            var all=HelpTask.All.Select(t=>t.Id).ToHashSet();
            string request=HelpMessages.Request(all);
            Check(HelpTask.ScopesOf(all).All(s=>request.Contains($"- {s}: ") && HelpTask.Reason(s)!="used by one of the tasks above") && request.Contains(HelpMessages.Script) && request.Contains("External ID User Flow Administrator"),"The request names every permission with a reason");
            Check(!HelpMessages.Request(HelpTask.Usually).Contains("ManageIdentities") && !usual.Contains(SignInSwitch.Permission),"The wider permissions are only asked for when someone chooses them");
            Inside<Button>(window.AskMore).Single().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            CheckBox Want(string name)=>Inside<CheckBox>(window.AskTasks).Single(b=>Named(b)==name);
            Check(Shown("AskDialog") && Want("Find people").IsChecked==true && Want("Turn sign-in on or off").IsChecked==false && !Shown("AskSave"),"Asking for more starts with what works already");
            Want("Turn sign-in on or off").IsChecked=true;
            Want("Turn sign-in on or off").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(window.AskText.Text.Contains(SignInSwitch.Permission) && window.AskText.Text.Contains(PeopleChecks.Tenant.ToString()) && !window.AskText.Text.Contains("User.Create"),"The message holds the IDs and only what is missing");
            if(render)Render("ask-more.png");
            window.DismissAsk(window,new());
            Check(!Shown("AskDialog") && window.Shell.IsEnabled && !Shown("Login"),"Closing the request returns to the Overview");

            // ---- The reply ----
            Guid id1=Guid.NewGuid(),id2=Guid.NewGuid();
            var reply=HelpMessages.Invite(tenant.Tenant,id2,HelpTask.Usually);
            Check(ConnectionDetails.Read(reply)==new ConnectionDetails(tenant.Tenant.Id,id2,tenant.Tenant.Name),"The app reads the message that it wrote itself");
            Check(ConnectionDetails.Read($"> Directory (tenant) ID: {id1}\r\n> Application (client) ID: {id2}\r\nObject ID: {Guid.NewGuid()}")==new ConnectionDetails(id1,id2,""),"The names from Entra work too");
            foreach(var bad in new[]{"",$"{id1} {id2}",$"Tenant ID: {id1}",$"Tenant ID: {id1}\nClient ID: {id1}",$"Tenant ID: {id1}\nClient ID: {id2}\nClient ID: {Guid.NewGuid()}",$"Tenant ID: {id1}\nObject ID: {id2}"})
                Check(ConnectionDetails.Read(bad)==null,"IDs without a clear label are not guessed");

            // ---- Preferences ----
            window.UseDirectory(tenant);
            window.PresentInventory(data);
            Check(!Shown("LimitedAccess") && On(window.NavConfig) && On(window.OpenSwitch) && !On(window.TaskFind) && window.ReportKind.Items.Count==2,"Full administration has every page again");
            Click("NavOverview");
            Search("Por");
            Check(Rows().Any(r=>Equals(r.Tag,"Flow")) && Rows().Length==6,"Administrators also find user flows");
            window.SearchBox.Clear();
            window.PreferencesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(window.PreferRole.SelectedIndex==0 && window.PreferRole.IsEnabled,"Preferences show the role");
            window.PreferRole.SelectedIndex=1;
            Check(!On(window.NavConfig) && window.PreferRoleNote.Text.StartsWith("Shows only") && !Shown("LimitedAccess"),"The role can be changed at any time, and the sign-in stays");
            if(render)Render("preferences-role.png");
            ClosePrefs();
            Check(window.Metrics.Items.Count==3,"The Overview follows the role");

            // ---- Connecting as the help desk ----
            Click("Connection");
            if(!Shown("Login"))Click("StartConnect");
            Check(Shown("Login") && Shown("HelpPaste") && Shown("HelpAsk") && !Shown("NewRegistration") && !Shown("AccessChoice"),"The help desk pastes a message, and isn’t asked to register an app");
            if(render){Click("CloseLogin");Render("start-helpdesk.png");Click("Connection");}
            Check(On(window.StartAsk) && !On(window.StartFresh),"The start page offers to ask an administrator, and no wizard");
            window.ClientId.Clear();
            window.PasteDetails.Text="Hello, here is nothing";
            Check(window.PasteNote.Text.StartsWith("No tenant ID") && window.ClientId.Text=="","A message without IDs says so");
            window.PasteDetails.Text=reply;
            Check(window.Target.Text==tenant.Tenant.Id.ToString() && window.ClientId.Text==id2.ToString() && window.PasteNote.Text.Contains(tenant.Tenant.Name) && window.HelpDeskAccess.IsChecked==true,"The pasted message fills in both IDs");
            if(render){Render("connect-helpdesk.png");Render("connect-helpdesk-small.png",null,930,700);}
            Click("OpenAskAdmin");
            Check(Shown("AskDialog") && !Shown("Login") && Shown("AskSave") && window.AskText.Text.Contains("CHOOSE ONE OF THREE WAYS"),"Without a message, the app writes the request");
            if(render){Render("ask.png");window.AskPreview.IsExpanded=true;Render("ask-text.png",null,1100,1500);Render("ask-small.png",null,930,700);window.AskPreview.IsExpanded=false;}
            string script=window.AskScript();
            Check(script.Contains("$Name='EEID Tools - Help desk'") && script.Contains("'User.Create'") && !script.Contains("ManageIdentities") && !script.Contains("__"),"The script asks for the chosen permissions only");
            window.DismissAsk(window,new());
            Check(Shown("Login") && Shown("HelpPaste"),"Closing the request returns to the connection");
            Click("CloseLogin");
            window.PreferencesButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            window.PreferRole.SelectedIndex=0;
            ClosePrefs();
            Check(On(window.NavConfig),"Back to every tool");

            // ---- Both teams at once ----
            Click("Connection");
            if(!Shown("Login"))Click("StartConnect");
            Check(!Shown("HelpPaste") && Shown("NewRegistration") && !On(window.BothAccess),"Administrators keep the usual connection page");
            Click("OpenSetup");
            window.UseMgGraph.IsChecked=false;
            window.BothAccess.IsChecked=true;
            Check(window.LoginTitle.Text=="What can administrators do?" && window.Requested.Length>5 && !Shown("SetupMethod"),"Both teams starts with the usual permissions for administrators");
            if(render)Render("both-1.png");
            Click("DialogNext");
            Check(window.LoginTitle.Text=="What can the help desk do?" && Shown("TeamStep") && Inside<CheckBox>(window.TeamTasks).Count(b=>b.IsChecked==true)==5,"Then come the tasks for the help desk");
            if(render){Render("both-2.png");Render("both-2-small.png",null,930,700);}
            string teams=window.RegistrationScript();
            Check(teams.Contains("$Name='EEID Tools - Full administration'") && teams.Contains("$teams+=@{Name='EEID Tools - Help desk';Requested=@('Organization.Read.All', ") && teams.Contains("EEID-Register-Teams.ps1") && !teams.Contains("__"),"One script sets up both registrations");
            string[] few=["Organization.Read.All","User.Read.All"];
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"RegisterTeams.ps1"),MainWindow.SetupScript("EEID-Register-Teams.ps1","EEID Tools - Full administration",[..few,"User.Create"],true,"EEID Tools - Help desk",few));
            Click("DialogNext");
            Check(window.LoginTitle.Text=="Set up both teams" && Shown("ScriptRun"),"The script runs next");
            if(render)Render("both-3.png");
            Click("DialogBack");
            Click("DialogBack");
            window.FullAccess.IsChecked=true;
            Check(window.LoginTitle.Text=="Choose delegated permissions" && Shown("SetupMethod") && !window.RegistrationScript().Contains("$teams+="),"One team is set up as before");
            window.BothAccess.IsChecked=true;
            Click("CloseLogin");
            Check(!Shown("Login") && window.Shell.IsEnabled && window.FullAccess.IsChecked==true,"Cancel forgets the choice");

            // ---- The help desk later, and the last page ----
            window.UseDirectory(tenant);
            window.PresentInventory(data);
            Click("NavConfig");
            Click("OpenHelpSetup");
            Check(window.LoginTitle.Text=="What can the help desk do?" && window.SetupTenant.Text==tenant.Tenant.Id.ToString() && window.SetupTenant.IsReadOnly && window.RegistrationScript().Contains("$Name='EEID Tools - Help desk'") && window.RegistrationScript().Contains("$createGroup=$true"),
                "Setting it up later uses this tenant and its own group");
            while(!Equals(window.DialogNext.Content,"Finish"))Click("DialogNext");
            Click("DialogBack");
            Click("DialogNext");
            Click("DialogNext");
            Check(!Shown("Login") && !Shown("TeamsDialog") && window.FullAccess.IsChecked==true,"Without a finished script there is nothing to hand over");
            window.ShowTeams(new(tenant.Tenant.Id,id2,RegistrationConsent.Granted),true,true);
            Check(window.TeamsTitle.Text=="Both teams are set up" && Shown("TeamsCopy") && Shown("TeamsAdd") && !Shown("TeamsApprove"),"The last page offers the message and the group");
            if(render){Render("teams.png");Render("teams-small.png",null,930,700);}
            Click("TeamsAdd");
            Settle(()=>Shown("GuidePage"));
            Check(window.GuideQuestion.Text=="Who should be added?","The group is known, so the people come next");
            Click("GuideBack");
            Check(!Shown("TeamsDialog") && Inside<Button>(window.GuideBody).Any(b=>Named(b)=="Take off the list EEID Tools - Help desk Operators"),"Adding people opens the group of the help desk");
            Click("GuideExit");
            window.ShowTeams(new(tenant.Tenant.Id,id2),false,false);
            Check(window.TeamsTitle.Text=="The help desk is set up" && Shown("TeamsApprove"),"An approval that is still open can be given here");
            Click("TeamsDone");
            window.ShowTeams(null,false,true);
            Check(!Shown("TeamsCopy") && window.TeamsTitle.Text=="The help desk isn’t ready yet","A failed second registration says how to finish");
            if(render)Render("teams-failed.png");
            Click("TeamsDone");
            Check(window.Shell.IsEnabled,"The last page closes");
            Click("NavUsers");
        }

        void CheckWelcome()
        {
            var folder=Directory.CreateTempSubdirectory("eeid-welcome-");
            var path=Path.Combine(folder.FullName,"window.json");
            // Never the connections of whoever runs the checks.
            var profiles=new ProfileStore(Path.Combine(folder.FullName,"connections.json"));
            var first=new MainWindow(new LearningStore(),DisplaySettings.Open(path)){ProfileStorage=profiles};
            void Press(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            void Press2(CheckBox box)=>box.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(first.AboutDialog.Visibility==Visibility.Visible && !first.Shell.IsEnabled && first.AboutTerms.Visibility==Visibility.Visible && (string)first.AboutDone.Content=="Continue" && !File.Exists(path),
                "The first start says who made the app and asks to accept the license");
            if(drawing)
            {
                Render("welcome.png",(FrameworkElement)first.Content);
                Render("welcome-small.png",(FrameworkElement)first.Content,930,700);
            }
            var hub=new VersionChecks.Hub(()=>VersionChecks.Json("[]"));
            (first.NewsFrom,first.UpdatePolicy)=(new HttpClient(hub),null);
            first.LookForVersion().GetAwaiter().GetResult();
            Check(first.NotifyBox.IsChecked==true && first.NotifyPane.Visibility==Visibility.Visible && !first.AboutScroll.IsAncestorOf(first.NotifyPane) && first.CheckVersion.Visibility!=Visibility.Visible && hub.Asked.Count==0,"The welcome offers the notices, and nothing is sent before Continue");
            first.NotifyBox.IsChecked=false;
            Press2(first.NotifyBox);
            Press(first.ShowLicense);
            Check(first.AboutText.Text.StartsWith("Microsoft Public License (Ms-PL)") && first.AboutLinks.Visibility!=Visibility.Visible,"The full license can be read first");
            Press(first.AboutBack);
            Press(first.AboutDone);
            Check(!first.Shell.IsEnabled && first.RoleDialog.Visibility==Visibility.Visible && !first.RoleDone.IsEnabled && DisplaySettings.Open(path).Role==null,"After the license, the first start asks for the role without choosing one");
            if(drawing){Render("role.png",(FrameworkElement)first.Content);Render("role-small.png",(FrameworkElement)first.Content,930,700);}
            first.RoleHelp.IsChecked=true;
            Press(first.RoleDone);
            Check(first.RoleDialog.Visibility!=Visibility.Visible && DisplaySettings.Open(path).Role==Product.Help && first.NavConfig.Visibility!=Visibility.Visible && first.NavGuides.Visibility!=Visibility.Visible,"The role is remembered, and the pages follow at once");
            Check(first.Shell.IsEnabled && first.AboutDialog.Visibility!=Visibility.Visible && DisplaySettings.Open(path) is {Welcomed:MainWindow.WelcomeVersion,Versions.On:false},"Continue is remembered, with the choice about new versions");
            first.Close();
            var next=new MainWindow(new LearningStore(),DisplaySettings.Open(path)){ProfileStorage=profiles};
            Check(next.AboutDialog.Visibility!=Visibility.Visible && next.RoleDialog.Visibility!=Visibility.Visible && next.Shell.IsEnabled && next.NavConfig.Visibility!=Visibility.Visible,"The welcome and the question show once");
            next.Close();
            if(drawing)Render("problem.png",(FrameworkElement)Problem.Window(new InvalidOperationException("Sequence contains no elements"),true,DateTimeOffset.Now).Content,600,560);
            folder.Delete(true);
        }

        // Buttons and fields that the window edge or a panel cuts off, unless scrolling reaches them.
        List<string> Cut(double width,double height)
        {
            var root=(FrameworkElement)window.Content;
            root.Measure(new Size(width,height));
            root.Arrange(new Rect(0,0,width,height));
            // A page that keeps changing its own size shakes on screen.
            int passes=0;
            void Pass(object? s,EventArgs e)=>passes++;
            root.LayoutUpdated+=Pass;
            root.UpdateLayout();
            root.LayoutUpdated-=Pass;
            List<string> found=passes>12?[$"(shakes, {passes} layouts)"]:[];
            most=Math.Max(most,passes);
            void Walk(DependencyObject item,Rect limit,bool down,bool across)
            {
                if(item is UIElement {Visibility:not Visibility.Visible})return;
                if(item is Visual visual && item is FrameworkElement {ActualWidth:>0} element)
                {
                    var box=element.TransformToAncestor(root).TransformBounds(new Rect(element.RenderSize));
                    if(item is Button or ComboBox or TextBox or CheckBox or RadioButton)
                    {
                        if(!down && box.Bottom>limit.Bottom+1 || !across && box.Right>limit.Right+1 || !across && box.Left<limit.Left-1 || !down && box.Top<limit.Top-1)
                        {
                            string label=$"{element.Name} {Named(element)} {(element as ContentControl)?.Content as string}".Trim();
                            if(label!="")found.Add(label);
                        }
                        return;
                    }
                    if(item is ScrollViewer or DataGrid or ListBox)
                    {
                        // Content that is cut across can't be reached, because these pages only scroll down.
                        limit=Rect.Intersect(limit,box);
                        if(item is ScrollViewer {ScrollableHeight:>0} && !down && limit is {IsEmpty:false,Height:<70})found.Add($"{element.Name} has {limit.Height:0} px");
                        down=true;
                        across=item is not ScrollViewer {ComputedHorizontalScrollBarVisibility:Visibility.Collapsed};
                    }
                    else if(!down && VisualTreeHelper.GetClip(visual)!=null)limit=Rect.Intersect(limit,box);
                    if(limit.IsEmpty)return;
                }
                for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)Walk(VisualTreeHelper.GetChild(item,i),limit,down,across);
            }
            // The page is laid out at its own size, then scaled.
            double scale=(root.LayoutTransform as ScaleTransform)?.ScaleX??1;
            Walk(root,new Rect(0,0,width/scale,height/scale),false,false);
            return found;
        }
        // A small laptop, the smallest window and each end of the page size box.
        void Fits(string page)
        {
            foreach(var (scale,width,height,tight) in new[]{(1d,1366d,728d,false),(1,930,700,false),(.8,1366,728,false),(1.25,1366,728,false),(1,930,700,true)})
            {
                window.SetScale(scale);
                window.PageView.SelectedIndex=tight?1:0;
                if(scale==1.25)Check(window.PageSize.SelectedIndex==4 && window.MinWidth<=SystemParameters.WorkArea.Width,"The page size box follows the size of "+page);
                var cut=Cut(width,height);
                if(cut.Count>0)
                {
                    Console.WriteLine($"CUT   {page} at {width}x{height}, {scale*100:0}%{(tight?" minimal":"")}: "+string.Join(" | ",cut.Distinct()));
                    cutPages++;
                }
            }
            window.SetScale(1);
            window.PageView.SelectedIndex=0;
            Cut(1100,800);
            Readable(page);
        }
        void Render(string name,FrameworkElement? view=null,int width=1100,int height=800)
        {
            if(args.Contains("--fits"))
            {
                if(view==null && width==1100 && fitted.Add(name))Fits(name);
                else if(view!=null && fitted.Add(name))
                {
                    view.Measure(new Size(width,height));
                    view.Arrange(new Rect(0,0,width,height));
                    view.UpdateLayout();
                    Readable(name,view);
                }
                return;
            }
            // --only=create,overview draws just those screens.
            if(args.FirstOrDefault(a=>a.StartsWith("--only=")) is {} only && !only[7..].Split(',').Any(name.StartsWith))return;
            // --scale=2 draws sharper pictures for the documentation.
            int scale=args.FirstOrDefault(a=>a.StartsWith("--scale=")) is {} zoom?int.Parse(zoom[8..]):1;
            var bitmap = new RenderTargetBitmap(width*scale,height*scale,96*scale,96*scale,PixelFormats.Pbgra32);
            var content = view ?? (FrameworkElement)window.Content;
            // --minimal draws the same screens in the Minimal view.
            bool tight=args.Contains("--minimal") && view==null;
            if(tight)window.PageView.SelectedIndex=1;
            // A hidden window skips the layout of a page that just changed, unless its size changes too.
            content.Measure(new Size(width,height-40));
            content.Arrange(new Rect(0,0,width,height-40));
            content.UpdateLayout();
            content.Measure(new Size(width,height));
            content.Arrange(new Rect(0,0,width,height));
            content.UpdateLayout();
            // Tables size their columns in a second pass.
            window.Dispatcher.Invoke(()=>{},System.Windows.Threading.DispatcherPriority.Background);
            content.UpdateLayout();
            bitmap.Render(content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bitmap));
            using var output = File.Create(Path.Combine(AppContext.BaseDirectory, name));
            png.Save(output);
            if(tight)window.PageView.SelectedIndex=0;
        }
    }

    static void CheckDisplay()
    {
        var folder=Directory.CreateTempSubdirectory("eeid-window-");
        var path=Path.Combine(folder.FullName,"window.json");
        var first=DisplaySettings.Open(path);
        first.Role="Owner";
        first.Save();
        Check(DisplaySettings.Open(path).Role==null,"A role that doesn’t exist is asked for again");
        first.Role=Product.Help;
        first.Save();
        Check(DisplaySettings.Open(path).Role==Product.Help,"The role is remembered");
        Check(!first.HideTools,"Every tool is shown until someone asks to hide some");
        first.HideTools=true;
        first.Minimal=true;
        Check(first is {Scale:1,Maximized:true,Bounds:null},"The first start is maximized at 100%");
        first.Scale=.8;first.Maximized=false;first.Bounds=[40,60,1200,820];
        first.Save();
        var next=DisplaySettings.Open(path);
        Check(next is {HideTools:true,Minimal:true} && !new DisplaySettings().Minimal,"Hiding tools and the Minimal view are remembered");
        Check(next is {Scale:.8,Maximized:false} && next.Place(new(0,0,1920,1080))==new Rect(40,60,1200,820),"Page size and window place are remembered");
        next.Bounds=[2500,60,1200,820];
        Check(next.Place(new(0,0,1920,1080))==null && next.Place(new(0,0,3840,1080))!=null,"A window on a removed screen returns to the center");
        Check(next.Next(-1)==.8 && next.Next(1)==.9 && new DisplaySettings{Scale=1.25}.Next(1)==1.25,"Page size stops at the smallest and largest");
        File.WriteAllText(path,"{\"Scale\":7,\"Bounds\":[1]}");
        Check(DisplaySettings.Open(path) is {Scale:1,Bounds:null},"Unknown sizes fall back to 100%");
        File.WriteAllText(path,"{");
        Check(DisplaySettings.Open(path) is {Scale:1,Maximized:true},"Damaged window settings are replaced by the defaults");
        folder.Delete(true);
    }

    static void CheckShellDiscovery()
    {
        const string programs=@"C:\Program Files",local=@"C:\Users\Operator\AppData\Local";
        var alias=Path.Combine(local,@"Microsoft\WindowsApps\pwsh.exe");
        var msi=Path.Combine(programs,@"PowerShell\7\pwsh.exe");
        var store=PowerShellHost.Discover(programs,local,null,p=>p==alias,_=>throw new Exception("Alias has no file version")).Single();
        Check(store.Executable==alias && store.Label.Contains("Store"),"Microsoft Store alias works without PATH or MSI");
        var mixed=PowerShellHost.Discover(programs,local,@"C:\Portable;C:\Portable",_=>true,
            p=>p==msi?new Version(7,3):new Version(7,6)).ToArray();
        Check(mixed[0].Executable==alias && mixed[^1].Executable==@"C:\Portable\pwsh.exe" && mixed.Length==3,
            "Skip old MSI, keep Store aliases and deduplicate portable shells");
        Check(PowerShellHost.Discover(programs,local,null,_=>true,_=>new Version(7,4)).First().Executable==msi,
            "Supported MSI remains preferred");
        Check(!PowerShellHost.Discover(programs,local,@".;bin;\\server\share;C:\Other",p=>!p.StartsWith(programs) && !p.StartsWith(local),
            p=>p==@"C:\Other\pwsh.exe"?null:new Version(7,4)).Any(),"Reject relative, UNC and unidentified shell candidates");
        Check(PowerShellHost.Quote("Ops team's \u2019x [lab]")=="'Ops team''s \u2019\u2019x [lab]'","Quotes in a path are kept safe");
    }

    static void CheckRegistration(RegistrationResult created)
    {
        byte[] payload=[..created.Tenant.ToByteArray(),..created.Client.ToByteArray(),0];
        Check(RegistrationResult.Decode(created.Tenant,payload)==created,"Registration accepts the expected tenant and client");
        var other=Guid.NewGuid();
        var pair=RegistrationResult.Decode(created.Tenant,[..payload,..other.ToByteArray(),1]);
        Check(pair?.Client==created.Client && pair.Help is {Consent:RegistrationConsent.Granted} help && help.Client==other && help.Tenant==created.Tenant,"A setup for both teams returns both registrations");
        Check(RegistrationResult.Decode(created.Tenant,[..payload,..Guid.Empty.ToByteArray(),3]) is {Help:null} alone && alone.Client==created.Client,"The first registration can be used when the second one failed");
        foreach(byte[] wrong in new byte[][]{[..payload,..created.Client.ToByteArray(),1],[..payload,..created.Tenant.ToByteArray(),1],[..payload,..other.ToByteArray(),9],[..payload,1]})
            try{RegistrationResult.Decode(created.Tenant,wrong);throw new Exception("Wrong second registration accepted");}
            catch(InvalidDataException){Check(true,"Refuse a second registration that can’t be right");}
        foreach(var invalid in new byte[][] {payload[..12], [..created.Client.ToByteArray(),..created.Tenant.ToByteArray(),0],
            [..created.Tenant.ToByteArray(),..created.Tenant.ToByteArray(),0],[..payload[..32],99]})
        {
            try { RegistrationResult.Decode(created.Tenant,invalid); throw new Exception("Invalid IDs accepted"); }
            catch(InvalidDataException) { Check(true,"Invalid registration response fails closed"); }
        }
        var url=created.ConsentUrl("test",new Uri("http://localhost:51872/"),["Organization.Read.All","User.Create"]);
        var query=System.Web.HttpUtility.ParseQueryString(url.Query);
        Check(url.GetLeftPart(UriPartial.Path)==$"https://login.microsoftonline.com/{created.Tenant}/v2.0/adminconsent" &&
            query["client_id"]==created.Client.ToString() && query["state"]=="test" && query["redirect_uri"]=="http://localhost:51872/" &&
            query["scope"]=="https://graph.microsoft.com/Organization.Read.All https://graph.microsoft.com/User.Create",
            "Consent targets this app, tenant and selected delegated permissions");
        var reply=System.Web.HttpUtility.ParseQueryString($"state=test&tenant={created.Tenant}&admin_consent=True");
        Check(created.Approved(reply,"test") && !created.Approved(reply,"wrong"),"Consent callback requires matching state");
        reply["tenant"]=Guid.NewGuid().ToString();
        Check(!created.Approved(reply,"test"),"Consent callback rejects another tenant");
        reply["tenant"]=created.Tenant.ToString();
        reply["error"]="access_denied";
        Check(!created.Approved(reply,"test"),"Consent error does not start sign-in");
    }

    static async Task CheckConsentRedirect()
    {
        var registration=new RegistrationResult(Guid.NewGuid(),Guid.NewGuid());
        using var http=new HttpClient(new HttpClientHandler { UseProxy=false,AllowAutoRedirect=false });
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach(bool approve in new[]{true,false})
        {
            var launched=new TaskCompletionSource<Uri>();
            var prompt=registration.Prompt(["Organization.Read.All"],launched.SetResult,timeout.Token);
            await Task.WhenAny(prompt,launched.Task);
            if(prompt.IsCompleted)await prompt;
            var query=System.Web.HttpUtility.ParseQueryString((await launched.Task).Query);
            var redirect=new Uri(query["redirect_uri"]!);
            Check(redirect.IsLoopback && redirect.Host=="localhost","Consent uses the registered loopback host");
            using var stray=await http.GetAsync(redirect+"?state=wrong",timeout.Token);
            Check(!stray.IsSuccessStatusCode && !prompt.IsCompleted,"Ignore unrelated browser requests");
            string result=approve ? $"tenant={registration.Tenant}&admin_consent=True" : "error=access_denied";
            using var response=await http.GetAsync(redirect+"?state="+query["state"]+"&"+result,timeout.Token);
            Check(response.IsSuccessStatusCode && (await prompt)==approve,"Consent redirect handles "+(approve?"approval":"denial"));
        }
    }

    static Button FindButton(DependencyObject root, string label)
    {
        IEnumerable<Button> Buttons(DependencyObject element)
        {
            if (element is Button button) yield return button;
            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
                foreach (var nested in Buttons(child)) yield return nested;
        }
        return Buttons(root).Single(b => b.Content as string == label);
    }

    static async Task Run()
    {
        var path = Path.GetTempFileName();
        Result[] rows;
        try
        {
            File.WriteAllText(path, "Customer,Contact\n\"Lee, Kai\",kai@example.org\nB,b@example.org\nC,B@example.org\nD,bad\n");
            var file = Import.Read(path);
            rows = file.Map(1, 0);
            Check(rows[0].Person.DisplayName == "Lee, Kai" && rows[0].Person.GivenName == null, "Quoted CSV and custom mapping");
            Check(rows.Select(x => x.Status).SequenceEqual(["Unchecked","Duplicate","Duplicate","Invalid"]), "All duplicate copies excluded");
            var folder = AppContext.BaseDirectory;
            foreach (var name in new[]{"create-users.csv","convert-users.csv"})
            {
                using var reader=new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream(name)!);
                var template=Path.Combine(folder,name);
                File.WriteAllText(template,reader.ReadToEnd());
                var demo=Import.Read(template);
                if(name.StartsWith("create"))
                {
                    var values=demo.Map(1,2,3,4);
                    Check(values.All(r=>r.Status=="Unchecked") && values.Select(r=>r.Person.AccountType).SequenceEqual(["Password","EmailOTP","Federated"]),"Three new account types");
                    demo.Records[1][0]="unknown";
                    Check(demo.Map(1,2,3,4)[1].Status=="Invalid","Unknown account type never defaults to password");
                    demo.Records[1][0]="EmailOTP";
                    File.WriteAllText(Path.Combine(folder,"Mixed.ps1"),ScriptExport.Build(Goal.Provision,null,demo,[1,2,3,4]));
                }
                else foreach(var direction in new[]{Goal.ToPassword,Goal.ToOtp})
                    File.WriteAllText(Path.Combine(folder,"Migrate"+direction+".ps1"),ScriptExport.Build(direction,null,demo,[1,-1,-1,-1],Guid.NewGuid()));
            }
            var several=Path.Combine(folder,"replace-users.csv");
            File.WriteAllText(several,"ObjectId,Email\n22222222-2222-2222-2222-222222222222,alex@example.org\n55555555-5555-5555-5555-555555555555,sam@example.org\n66666666-6666-6666-6666-666666666666,kim@example.org\n");
            File.WriteAllText(Path.Combine(folder,"ReplaceMany.ps1"),ScriptExport.Build(Goal.ToPassword,null,Import.Read(several),[1,-1,-1,-1],Guid.NewGuid()));
            var roster = GroupChecks.Fixture(folder);
            foreach(var preset in ChangePreset.All.Where(p=>p.Subject!=null))
            {
                var tenantId=Guid.Parse("11111111-1111-1111-1111-111111111111");
                var fixture=Path.Combine(folder,preset.Kind+".csv");
                File.WriteAllText(fixture,preset.Sample.Replace("replace-with-verified-subject","CaseSensitive"));
                var pilotFile=Import.Read(fixture);
                var pilotRows=Federation.Map(pilotFile,1,preset);
                var pilot=new Federation(tenantId,Guid.NewGuid(),new("test","Lab",preset.Kind,
                    preset.Kind==SignInKind.Workforce?"https://login.microsoftonline.com/workforce.onmicrosoft.com/v2.0":"https://issuer.example.org/id",null),true);
                JsonElement PilotAccount(string subject)=>JsonSerializer.SerializeToElement(new{
                    id=pilotRows[0].Person.SourceObjectId,mail="alex@example.org",accountEnabled=true,
                    identities=new[]{new{signInType="federated",issuer=pilot.Provider.Issuer+tenantId,issuerAssignedId=subject}}
                });
                string subject=pilotFile.Records[0][2];
                Check(pilotRows[0].Status=="Unchecked" && pilot.Inspect(pilotRows[0],subject,PilotAccount(subject)).Status=="Observed" &&
                    pilot.Inspect(pilotRows[0],subject,PilotAccount("casesensitive")).Status=="Mismatch","Federated pilot subject and issuer check "+preset.Kind);
                string script=ScriptExport.Pilot(pilot,pilotFile,1,preset);
                Check(!script.Contains("alex@example") && !script.Contains("CaseSensitive") && !script.Contains("$Apply") &&
                    !script.Contains("-Method POST") && !script.Contains("User.ManageIdentities"),"Read-only pilot export "+preset.Kind);
                File.WriteAllText(Path.Combine(folder,preset.Kind+".ps1"),script);
                pilotFile.Records[0][2]="alex@example.org";
                Check(Federation.Map(pilotFile,1,preset)[0].Status=="Invalid","Reject email-as-subject "+preset.Kind);
            }
            File.Copy(path, Path.Combine(folder, "fixture.csv"), true);
            var many=Path.Combine(folder,"batch.csv");
            File.WriteAllText(many,"AccountType,Email,DisplayName,City\n"+string.Concat(Enumerable.Range(1,50).Select(i=>$"{(i%2==0?"Password":"EmailOTP")},p{i}@example.org,Person {i},City {i}\n")));
            var crowd=Import.Read(many);
            foreach(bool later in new[]{true,false})
                File.WriteAllText(Path.Combine(folder,later?"BatchLater.ps1":"BatchPlain.ps1"),ScriptExport.Build(Goal.Provision,null,crowd,[1,2,-1,-1],later:later));
            var moving=Path.Combine(folder,"batch-update.csv");
            File.WriteAllText(moving,"Email,City\n"+string.Concat(Enumerable.Range(1,50).Select(i=>$"p{i}@example.org,City {i}\n")));
            File.WriteAllText(Path.Combine(folder,"BatchUpdate.ps1"),ScriptExport.Build(Goal.Update,null,Import.Read(moving),updates:new(0,false,[new(1,"city")])));
            var creation=ScriptExport.Build(Goal.Provision,null,file,[1,0,-1,-1]);
            Check(creation.Contains("forceChangePasswordNextSignIn = $false") && !creation.Contains("ProtectedData") && !creation.Contains("Excel.Application") && !creation.Contains("WriteAllText") &&
                creation.Contains("RESET TESTED") && !creation.Contains("OTP PILOT"),"The create script never saves a password and asks for a tested reset");
            foreach (var mode in Enum.GetValues<Goal>())
            {
                var tool = ScriptExport.For(mode);
                var tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
                var script = tool.Input == ScriptInput.None ? ScriptExport.Build(mode, tenant)
                    : tool.Input == ScriptInput.Group ? ScriptExport.Build(mode,tenant,group:GroupChecks.Request(mode,roster))
                    : mode == Goal.Update ? ScriptExport.Build(mode, tenant, file, updates:new(1,false,[new(0,"displayName")]))
                    : ScriptExport.Build(mode, tenant, file, [1,0,-1,-1], Guid.NewGuid());
                Check(script.Contains("Get-VerifiedTenant") && script.Contains(tenant.ToString()) &&
                    script.Contains("Disconnect-MgGraph") && script.Contains("$ValidateOnly"), $"{mode} shared safeguards");
                Check(!script.Contains("kai@example") && !script.Contains("Customer") && !script.Contains("Lee,"), "Export omits customer data");
                if (!tool.CanApply)
                    Check(!script.Contains("POST") && !script.Contains("User.Create") && !script.Contains("$Apply"), "No mutation in read-only export");
                else
                    Check(script.Contains("if ($Apply)") && script.Contains("Read-Host") && script.Contains("$fresh = Get-VerifiedTenant"), "Explicit apply and tenant confirmation");
                File.WriteAllText(Path.Combine(folder, mode + ".ps1"), script);
            }
            File.WriteAllText(path, "Email\njane@example.org\n");
            Check(Import.Read(path).Map(0,-1,assess:true)[0].Status == "Unchecked", "Email-only assessment");
            File.Copy(path, Path.Combine(folder, "single.csv"), true);
            File.WriteAllText(Path.Combine(folder, "single.ps1"), ScriptExport.Build(Goal.ToPassword,
                null, Import.Read(path), [0,-1,-1,-1], Guid.NewGuid()));
            File.WriteAllText(path, "A,B\nx,y,z\n");
            try { Import.Read(path); throw new Exception("Accepted uneven row"); }
            catch (InvalidDataException) { Console.WriteLine("PASS  Uneven row rejected"); }
        }
        finally { File.Delete(path); }

        var handler = new Fake();
        using var http = new HttpClient(handler);
        var graph = new Graph(http, _ => Task.FromResult("fake"), handler.Tenant){Pause=(_,_)=>Task.CompletedTask};
        await graph.VerifyTenant(default);
        var runner = new Runner(graph);
        await CheckUpdates();
        await GroupChecks.Run(Check);
        await LagChecks.Run(Check);
        await CreateChecks.Run(Check);
        await ConfigChecks.Run(Check);
        await SetupChecks.Run(Check);
        await BackupChecks.Run(Check);
        await ResetChecks.Run(Check);
        await NameChecks.Run(Check);
        await AzureChecks.Run(Check);
        await ModernChecks.Run(Check);
        await FlowTemplateChecks.Run(Check);
        await ReportChecks.Run(Check);
        await LookupChecks.Run(Check);
        void Progress(int done, int total) => Check(done <= total, "Progress bounded");
        await runner.Run(rows, false, Progress, default);
        Check(rows[0].Status == "Ready" && handler.Posts == 0 && handler.Reads == 4, "Preview retries 429 without writes");
        handler.Exists = true;
        await runner.Run(rows, true, Progress, default);
        Check(rows[0].Status == "Existing" && handler.Posts == 0, "Recheck catches concurrent creation");
        handler.Exists = false;
        rows[0] = Result.Pending(rows[0].Person);
        await runner.Run(rows, false, Progress, default);
        await runner.Run(rows, true, Progress, default);
        Check(rows[0].Status == "Created" && handler.Posts == 1 && handler.ValidPayload, "Minimal local identity payload");
        rows[0] = Result.Pending(rows[0].Person);
        await runner.Run(rows, false, Progress, default);
        Check(rows[0].Status == "Existing" && handler.Posts == 1, "Replay skips existing account");
        handler.Exists = false;
        handler.LoseResponse = true;
        rows[0] = Result.Pending(rows[0].Person);
        await runner.Run(rows, false, Progress, default);
        await runner.Run(rows, true, Progress, default);
        Check(rows[0].Status == "Created" && handler.Posts == 2, "An ambiguous POST is looked up and never replayed");
        using var report = new StringWriter();
        Import.Report(report, handler.Tenant, rows);
        Check(!report.ToString().Contains('@') && !report.ToString().Contains("SENSITIVE"), "Report excludes input and exceptions");
        SignInProvider Provider(string issuer)=>SignInProvider.Read(JsonSerializer.SerializeToElement(new Dictionary<string,string>{
            ["id"]="test",["@odata.type"]="#microsoft.graph.oidcIdentityProvider",["issuer"]=issuer}));
        var workforce=Provider("https://login.microsoftonline.com/contoso.onmicrosoft.com/v2.0");
        Check(workforce.Kind==SignInKind.Workforce && workforce.WorkforceDomain=="contoso.onmicrosoft.com" &&
            Provider("https://login.microsoftonline.com.evil.example/contoso.onmicrosoft.com/v2.0").Kind==SignInKind.CustomOidc &&
            Provider("https://example.org/?token=hidden").Issuer==null,"Workforce issuer requires a verified host and tenant path");
        var catalog=new SignInCatalog(handler.Tenant,[workforce],[new(Guid.NewGuid(),"Portal",[workforce])],false);
        var source=new Person(1,"user@example.org","Test",null,null,"Existing",null,Guid.NewGuid());
        var local=JsonSerializer.SerializeToElement(new {id=source.SourceObjectId,accountEnabled=true,userType="Member",
            userPrincipalName="id@example.org",creationType="LocalAccount",identities=new[]{
                new{signInType="userPrincipalName",issuer="example.org",issuerAssignedId="id@example.org"},
                new{signInType="emailAddress",issuer="example.org",issuerAssignedId=source.Email}}});
        Check(Graph.SourceIssue(local,source,Goal.ToOtp,"example.org")==null &&
            Graph.SourceIssue(local,source,Goal.ToPassword,"example.org")!=null &&
            Graph.SourceIssue(local,source with {Email="other@example.org"},Goal.ToOtp,"example.org")!=null,
            "Source shape, direction and sign-in email checked before conversion");
        Check(catalog.Status(SignInKind.Workforce)=="Review required" && catalog.Status(SignInKind.Password)=="Not configured" &&
            catalog.Status(SignInKind.CustomOidc)=="Unable to verify" &&
            (catalog with {Flows=[]}).Compatible(workforce).Length==0,"Provider and matching flow required for sign-in readiness");
        foreach (var mode in new[] { Goal.ToOtp, Goal.ToPassword })
        {
            var flow = await graph.InspectFlow(Guid.NewGuid(), mode, default);
            Check(flow.Matches == (mode == Goal.ToOtp), "Compare provider with target");
            var audit = new Runner(graph, flow);
            rows[0] = Result.Pending(rows[0].Person);
            await audit.Run(rows, false, Progress, default);
            Check(rows[0].Status == "Review" && handler.Posts == 2, "Existing method stays unknown");
            Check(flow.Assess(rows[0].Person, null).Status == (flow.Matches ? "Sign-up" : "Check flow"), "Unmatched routing");
            try { await audit.Run(rows, true, Progress, default); throw new Exception("Apply allowed"); }
            catch (InvalidOperationException) { Console.WriteLine("PASS  Read only"); }
        }
        handler.Tenant = Guid.NewGuid();
        try { await graph.VerifyTenant(default); throw new Exception("Tenant changed"); }
        catch (GraphError e) { Check(e.Status == 403, "Wrong tenant refused"); }
    }
    static async Task CheckUpdates()
    {
        var fixture = new ProfileFake();
        using var client = new HttpClient(fixture);
        var tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var graph = new Graph(client, _ => Task.FromResult("fake"), tenant);
        var folder = AppContext.BaseDirectory;
        string path = Path.Combine(folder, "profiles.csv");
        File.WriteAllText(path, $"ID,Label,Ignored,Number,Level,Preferred,City\n{ProfileFake.Id},Revised,,0007,0,false,Boston\n");
        var file = Import.Read(path);
        var map = new UpdateMap(0,true,[new(1,"displayName"),new(2,"givenName"),new(3,"employeeId"),
            new(4,ProfileFake.Prefix+"Level","Integer"),new(5,ProfileFake.Prefix+"Preferred","Boolean"),new(6,"city")]);
        File.WriteAllText(Path.Combine(folder,"typed.ps1"), ScriptExport.Build(Goal.Update,tenant,file,updates:map));
        var service = new Updates(graph,map);
        var rows = map.Prepare(file);
        Task Run(bool apply) => service.Run(rows,apply,(_,_)=>{},default);
        await Run(false);
        Check(rows[0].Changes?.Length == 4 && rows[0].Changes![0].Before as string == "Original" && fixture.Patches == 0, "Preview old/new, omit blanks and unchanged values");
        fixture.Label = "Intervening edit";
        await Run(true);
        Check(rows[0].Status == "Conflict" && fixture.Patches == 0, "Concurrent edit blocks PATCH");
        rows = map.Prepare(file);
        await Run(false);
        await Run(true);
        Check(rows[0].Status == "Updated" && fixture.Patches == 1 && fixture.Minimal, "Typed sparse PATCH and 204 response");
        rows = map.Prepare(file);
        await Run(false);
        Check(rows[0].Status == "Unchanged" && fixture.Patches == 1, "Repeat update is a no-op");
        file.Records.Add(file.Records[0].ToArray());
        Check(map.Prepare(file).All(r => r.Status == "Duplicate"), "Both copies of object ID excluded");
        file.Records.RemoveAt(1);
        file.Records[0][4] = "not a number";
        Check(map.Prepare(file)[0].Status.StartsWith("Invalid"), "Invalid typed extension excludes whole row");
        foreach (var name in new[] { "passwordProfile", "identities", "accountEnabled", "extension_fake_bad" })
        {
            try { new UpdateMap(0,true,[new(1,name)]).Prepare(file); throw new Exception("Unsafe target"); }
            catch (InvalidDataException) { Console.WriteLine("PASS  Unsupported mapping blocked"); }
        }
        try { await graph.VerifyExtensions(new(0,true,[new(1,ProfileFake.Prefix+"Level","String")]),default); throw new Exception("Wrong type accepted"); }
        catch (InvalidDataException) { Console.WriteLine("PASS  Schema mismatch refused"); }
    }
}

sealed class Fake : HttpMessageHandler
{
    public Guid Tenant = Guid.NewGuid();
    public int Posts, Reads;
    public bool Exists, ValidPayload, LoseResponse;
    readonly Guid id = Guid.NewGuid();
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage Json(object data) => new() { Content = System.Net.Http.Json.JsonContent.Create(data) };
        if (request.RequestUri!.AbsolutePath.EndsWith("organization"))
            return Json(new { value = new[] { new { id = Tenant, displayName = "Test", tenantType = "CIAM",
                verifiedDomains = new[] { new { isDefault = true, name = "test.onmicrosoft.com" } } } } });
        if (request.RequestUri.AbsolutePath.EndsWith("/identityProviders"))
            return Json(new { value = new[] { new { id="EmailOtpSignup-OAUTH",identityProviderType = "EmailOTP" } } });
        if (request.Method == HttpMethod.Get)
        {
            if (++Reads == 1)
            {
                var throttle = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
                throttle.Headers.RetryAfter = new(TimeSpan.FromSeconds(1));
                return throttle;
            }
            return Json(new { value = Exists ? new object[] { new { id } } : [] });
        }
        Posts++;
        var data = JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
        var identity = data.GetProperty("identities")[0];
        ValidPayload = identity.GetProperty("signInType").GetString() == "emailAddress"
            && identity.GetProperty("issuer").GetString() == "test.onmicrosoft.com"
            && !data.TryGetProperty("givenName", out _)
            && !data.GetProperty("passwordProfile").GetProperty("forceChangePasswordNextSignIn").GetBoolean();
        Exists = true;
        if (LoseResponse) throw new HttpRequestException("SENSITIVE");
        return Json(new { id });
    }
}

// Keeps emails instead of sending them.
sealed class PostBox:IMailer
{
    internal readonly List<(string To,CustomerEmail Email)> Sent=[];
    internal Func<string,Exception?> Fails=_=>null;
    public string Sender=>"team@example.com";
    public Task Send(string to,string name,CustomerEmail email,CancellationToken ct)
    {
        if(Fails(to) is {} error)return Task.FromException(error);
        Sent.Add((to,email));
        return Task.CompletedTask;
    }
    public void Dispose(){}
}
