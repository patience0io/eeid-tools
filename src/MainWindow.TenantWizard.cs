using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Eeid;

// The New tenant wizard: decide, prepare the tenant, then build and test. Each step opens when the ones before it are done.
public partial class MainWindow
{
    const int StepExperience=0,StepIdentity=1,StepSecurity=2,StepCreate=3,StepProtect=4,StepConnect=5,StepFlow=6,StepApp=7,StepTry=8,StepResults=9;
    static readonly string[] WizardSteps=["User experience","Customer ID","Secure access","Create the tenant","Protect admin access","Connect this app",
        "Sign-in flow","Test app","Try it","Results"];
    static readonly Brush SelectedEntry=Frozen("#123C4A");
    const string Learn="https://learn.microsoft.com/en-us/entra/",Portal="https://entra.microsoft.com/";
    // Lets the connection step ask for permission to create the flow.
    bool allowFlow=true;
    bool testAppSaved;
    // The name in the saved flow script, so the new flow can be chosen once it exists.
    internal string? flowSaved;

    bool StepDone(int step)=>step switch{
        StepExperience=>Plan.Experience,
        StepIdentity=>Plan.Identity,
        StepSecurity=>Plan.Security,
        StepCreate=>Plan.Created || LearningTenant!=Guid.Empty,
        StepProtect=>Plan.Protected,
        StepConnect=>!Offered && LearningTenant!=Guid.Empty,
        StepFlow=>Live==null?Plan.FlowChecked:ReviewLab().FlowIssue==null,
        StepApp=>Live==null?Plan.FlowChecked && Plan.AppChecked:ReviewLab().Ready,
        StepTry=>Plan.TestedAt!=null,
        _=>false};

    int FirstOpen()=>Enumerable.Range(0,LearningPlan.LastStep).FirstOrDefault(i=>!StepDone(i),LearningPlan.LastStep);

    void OpenTenantWizard(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        wizardAway=false;
        // A finished tenant isn't the start of a new one.
        if(graph==null && learning.Plans.GetValueOrDefault(learning.Last)?.TestedAt!=null)learning.Last=Guid.Empty;
        SyncChecks();
        var steps=BuildWizard();
        int first=FirstOpen();
        var plan=new GuidePlan("New external tenant","New tenant wizard",steps)
        {
            Rail=true,
            Need=WizardNeed,
            Note=()=>learning.Unavailable?"Progress can’t be saved on this device.":"Progress is saved on this device.",
            Drawing=SyncChecks,
            CanRestart=()=>Plan.Begun,
            Closed=()=>{SaveLearning();DrawStart();},
            TenantChanged=_=>{
                testAppSaved=false;
                flowSaved=null;
                SyncChecks();
                // An answer is needed before the other steps show this tenant.
                if(Offered)guide!.Current=steps[StepConnect];
                else if(guide!.Waiting(guide.Current)!=null)guide.Current=steps[FirstOpen()];
            }
        };
        plan.Current=steps[Offered?StepConnect:Plan.Step<first || Plan.Step==first?Plan.Step:first];
        OpenGuide(plan);
    }

    // Leaves for another page and keeps a way back in the menu.
    void LeaveWizard(Action open)
    {
        Back(this,new());
        wizardAway=true;
        DrawStart();
        open();
    }

    AccessNeed? WizardNeed()
    {
        if(guide==null || guide.Waiting(guide.Current)!=null)return null;
        return Array.IndexOf(guide.Included,guide.Current) switch{
            StepFlow=>new("Sign-in flow",["EventListener.Read.All"],[]),
            StepApp=>new("Test app",["EventListener.Read.All","Application.Read.All"],[]),
            StepTry=>new("Look up the test customer",["User.ReadBasic.All"],[]),
            _=>null};
    }

    GuideScreen[] BuildWizard()
    {
        GuideScreen Step(int index,string group,string question,string hint,Action<StackPanel> draw,Func<GuideMove>? move,Func<string?>? needs,Func<string>? title,params string[] contains)=>
            new(WizardSteps[index],question,hint,draw){Group=group,Contains=contains,Move=move,Needs=needs??(()=>null),Title=title,Done=()=>StepDone(index),Leave=index==StepIdentity?KeepDefaultIdentity:null,
                Enter=()=>{if(guide?.Waiting(guide.Current)==null && !Offered){Plan.Step=index;SaveLearning();}}};
        return [
            Step(StepExperience,"Decide","How will customers get in?","These answers fill in the sign-in flow later. Nothing changes in Entra.",DrawExperience,null,
                ()=>Plan.Experience?null:"Answer each question",null),
            Step(StepIdentity,"Decide",IdentityQuestion,IdentityHint,body=>DrawIdentity(body,Plan),null,()=>Plan.Key==null?null:IdentityNeeds(Plan),null,
                "See what a new address or a new account means for your apps","Choose what your apps recognize a customer by"),
            Step(StepSecurity,"Decide","How will you protect the tenant?","These answers decide what the checklist asks of you.",DrawSecurity,
                ()=>new("Start checklist   →"),()=>Plan.Security?null:"Answer each question",null,
                "Say if this is a lab or for real customers","Choose second factors for customers","Choose who holds the emergency accounts"),
            Step(StepCreate,"Prepare the tenant","Create the external tenant","An external tenant keeps customer accounts apart from your employees.",DrawCreate,CreateMove,null,null,
                "Create the tenant in the Entra admin center","Note its tenant ID"),
            Step(StepProtect,"Prepare the tenant","Protect admin access","Do these in the new tenant. This app can’t see them, so confirm each one when it’s done.",DrawProtect,null,
                ()=>Plan.Protected?null:!Plan.Admins || !Plan.Emergency?"Confirm each item":"Confirm recovery",null,
                "Set up everyday administrators","Create two emergency accounts","Test that recovery works"),
            Step(StepConnect,"Prepare the tenant","Connect this app","",DrawConnect,ConnectMove,null,ConnectTitle,
                "Register this app in the tenant","Sign in, so the app can check the tenant"),
            Step(StepFlow,"Build and test","Set up the sign-in flow","One flow decides how customers sign up and sign in.",DrawFlow,FlowMove,null,null,
                "Create a user flow from your answers, or choose one you have","The app checks that it matches"),
            Step(StepApp,"Build and test","Connect a test app","A small app that only exists to test signing in. Your own apps stay as they are.",DrawTestApp,AppMove,null,null,
                "Create a test app with a script or in Entra","Link it to the sign-in flow","The app checks its settings"),
            Step(StepTry,"Build and test","Sign in as a customer","",DrawTry,TryMove,null,null,
                "Open the sign-in page in your browser","Register or sign in with a test account"),
            Step(StepResults,"Build and test","Results","",DrawResults,()=>new("Finish   →",null,"Save summary…",SaveSummary),null,null,
                "What the app verified","What you confirmed","What is still open")
        ];
    }

    void Answered(Action set)
    {
        set();
        SaveLearning();
        SyncChecks();
    }

    // Says which finished steps an answer affects, before it is changed.
    string Reopens(params int[] steps)
    {
        var names=steps.Where(StepDone).Select(i=>WizardSteps[i]).ToArray();
        return names.Length==0?"":"Changing this reopens "+(names.Length==1?names[0]:string.Join(", ",names[..^1])+" and "+names[^1])+".";
    }

    Panel Question(StackPanel body,int number,string text,int columns,string note="")
    {
        Heading(body,$"{number}   {text}",number==1?0:12).Margin=new Thickness(0,number==1?0:12,0,note==""?8:2);
        if(note!="")body.Children.Add(new TextBlock{Text=note,FontSize=13,Foreground=Amber,Margin=new Thickness(0,0,0,8)});
        return CardGrid(body,columns);
    }

    void DrawExperience(StackPanel body)
    {
        var who=Question(body,1,"Who creates the account?",2,Reopens(StepFlow,StepApp,StepTry));
        Answer(who,"Customers themselves","They sign up and sign in on the same page.",Plan.Managed==false,()=>Answered(()=>Plan.ChangeSignIn(false,Plan.Password)));
        Answer(who,"An administrator","Sign-up is off. You create or import accounts.",Plan.Managed==true,()=>Answered(()=>Plan.ChangeSignIn(true,Plan.Password)));

        var how=Question(body,2,"How do they sign in?",2,(Plan is {Password:true,Factor:SecondFactor.Email}?Reopens(StepSecurity,StepFlow,StepApp,StepTry):Reopens(StepFlow,StepApp,StepTry)+
            (Plan is {Password:true,Factor:not SecondFactor.Email} && Plan.Allows(SecondFactor.Email)?" It removes the email code as a second factor.":"")).Trim());
        Answer(how,"Email code","No password to remember or reset. Customers need their inbox each time.",Plan.Password==false,()=>Answered(()=>Plan.ChangeSignIn(Plan.Managed,false)));
        Answer(how,"Email and password","Familiar, but plan for password resets. Allows an email code as a second factor.",Plan.Password==true,()=>Answered(()=>Plan.ChangeSignIn(Plan.Managed,true)));

        if(Plan.Password==false)Tip(body,FlowTemplate.CodeRisk,true);

        if(Plan.Managed==true)
        {
            Tip(body,"There is no sign-up form to plan, because you enter names when you create the accounts.");
            return;
        }
        var form=Question(body,3,"What do you ask for at sign-up?",2);
        Answer(form,"Email only","The shortest form. You can add more later.",Plan.Names==false,()=>Answered(()=>Plan.Names=false));
        Answer(form,"Email and name","Also asks for first and last name.",Plan.Names==true,()=>Answered(()=>Plan.Names=true));
    }

    void DrawSecurity(StackPanel body)
    {
        var use=Question(body,1,"What is this tenant for?",2,Plan is {Recovery:false,RecoveryLater:true,Real:false}?"Choosing real customers reopens Protect admin access.":"");
        Answer(use,"A lab","A trial is fine. The recovery test can wait.",Plan.Real==false,()=>Answered(()=>Plan.Real=false));
        Answer(use,"Real customers","Needs a subscription and the full checklist.",Plan.Real==true,()=>Answered(()=>Plan.Real=true));

        DrawFactors(body);

        var holders=Question(body,3,"Who will hold the two emergency accounts?",2);
        Answer(holders,"Two different people","You aren’t locked out if one is away.",Plan.TwoHolders==true,()=>Answered(()=>Plan.TwoHolders=true));
        Answer(holders,"Not decided yet","Continue for now. Results will remind you.",Plan.TwoHolders==false,()=>Answered(()=>Plan.TwoHolders=false));
    }

    // Weakest first. Methods that can't be chosen stay visible and say why.
    void DrawFactors(StackPanel body)
    {
        const string Included="No extra charge";
        bool codes=Plan.Password!=true;
        Heading(body,"2   Which second factors can customers use?",12).Margin=new Thickness(0,12,0,2);
        body.Children.Add(new TextBlock{Text="Choose one or more, weakest first. This is a decision for now. You turn them on in Entra later.",FontSize=13,Foreground=Muted,Margin=new Thickness(0,0,0,8)});
        void Method(SecondFactor factor,string title,string detail,string cost)=>
            FactorRow(body,title,detail,"Medium risk",cost,Plan.Allows(factor),on=>Answered(()=>Plan.Allow(factor,on)));

        FactorRow(body,"No second factor yet",codes?"Anyone who can open the inbox can get in.":"A stolen password is enough to get in.","High risk","",
            Plan.Factor==SecondFactor.None,on=>Answered(()=>Plan.Factor=on?SecondFactor.None:null));
        if(codes)FactorRow(body,"Email code","Already the first factor, so it can’t count twice.","Medium risk",Included,false,null,HelpTopic.SecondFactor);
        else Method(SecondFactor.Email,"Email code","The same inbox can also reset the password.",Included);
        Method(SecondFactor.Sms,"Text message (SMS)","Numbers can be hijacked. Some countries need opt-in.","Paid per text");
        Method(SecondFactor.Authenticator,"Authenticator app","Customers scan a QR code once. Works offline.",Included);
        FactorRow(body,"Passkey",(codes?"Not available yet to customers who sign in with a code.":"Can’t be phished, but customers need a page to add one.")+" [What to know](passkeys)","Low risk",Included,false,null);

        string note=Plan is {Real:true,Factor:SecondFactor.None}?"Fine while you set up. For real customers, Results keeps this open.":
            Plan.Factor is {} chosen && System.Numerics.BitOperations.PopCount((uint)chosen)>1?"Customers are only as protected as the weakest method you allow.":"";
        if(note!="")body.Children.Add(new TextBlock{Text=note,FontSize=13,Foreground=Amber,Margin=new Thickness(0,2,0,0)});
    }

    // Without an action, the row is greyed out. The text stays readable and its link still works.
    void FactorRow(StackPanel body,string title,string detail,string risk,string cost,bool chosen,Action<bool>? pick,HelpTopic? why=null)
    {
        var name=new TextBlock{Text=title,FontSize=15,FontWeight=FontWeights.SemiBold,Foreground=pick==null?Muted:Ink,VerticalAlignment=VerticalAlignment.Center};
        var head=new StackPanel{Orientation=Orientation.Horizontal};
        head.Children.Add(name);
        if(why is {} topic)head.Children.Add(new HelpTip{Topic=topic,Content="!"});
        var text=new StackPanel{Margin=new Thickness(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};
        text.Children.Add(head);
        var line=Rich(text,detail,true,links:WizardLinks());
        line.FontSize=13;line.LineHeight=18;line.Margin=new Thickness(0,1,0,0);

        var tags=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        var (back,ink)=risk switch{"High risk"=>(Frozen("#FCE8E6"),Frozen("#8C2318")),"Low risk"=>(Frozen("#DBF0EC"),Frozen("#0E5654")),_=>(AmberFill,Amber)};
        tags.Children.Add(Pill(risk,92,back,ink,back));
        tags.Children.Add(cost==""?new Border{Width=124}:Pill(cost,118,Brushes.Transparent,Muted,Frozen("#C3D0DA")));
        DockPanel.SetDock(tags,Dock.Right);
        var row=new DockPanel();
        row.Children.Add(tags);
        row.Children.Add(text);

        var box=new CheckBox{Style=(Style)FindResource("FactorChoice"),IsChecked=chosen,IsEnabled=pick!=null};
        System.Windows.Automation.AutomationProperties.SetName(box,title);
        string plain=new System.Windows.Documents.TextRange(line.ContentStart,line.ContentEnd).Text;
        System.Windows.Automation.AutomationProperties.SetHelpText(box,$"{plain} {risk}. {cost}".Trim());
        FrameworkElement card=box;
        if(pick!=null)
        {
            box.Content=row;
            box.Click+=(_,_)=>{pick(box.IsChecked==true);DrawScreen();};
        }
        else
        {
            row.Margin=new Thickness(49,9,16,9);
            var stack=new Grid{ToolTip=why==null?"Not available in this wizard. Choose What to know for the reasons.":null};
            stack.Children.Add(box);
            stack.Children.Add(row);
            card=stack;
        }
        card.Margin=new Thickness(0,0,0,6);
        body.Children.Add(card);
    }

    static Border Pill(string text,double width,Brush back,Brush ink,Brush edge)=>new(){
        CornerRadius=new CornerRadius(11),Background=back,BorderBrush=edge,BorderThickness=new Thickness(1),Padding=new Thickness(9,2,9,3),MinWidth=width,Margin=new Thickness(6,0,0,0),
        Child=new TextBlock{Text=text,FontSize=12,FontWeight=FontWeights.SemiBold,Foreground=ink,HorizontalAlignment=HorizontalAlignment.Center}};

    Dictionary<string,Action> WizardLinks()=>new(){
        ["passkeys"]=()=>new RequirementsGuide(this,null,null,passkeys:true).ShowGuide(this),
        ["pilot"]=()=>new RequirementsGuide(this,null,null){Pages={SelectedIndex=2}}.ShowGuide(this),
        ["setup"]=()=>LeaveWizard(()=>_=OpenMfaGuide()),
        ["next"]=()=>FinishCreate(),
        ["identity"]=()=>ShowScreen(guide!.Included[StepIdentity]),
        ["security"]=()=>ShowScreen(guide!.Included[StepSecurity]),
        ["users"]=()=>LeaveWizard(()=>{ShowPage(NavUsers);EnterProvisioning(Plan.Password==true);}),
        ["lookup"]=RetryCustomer,
        ["mfa"]=async()=>{await ReadPolicies();DrawScreen();}
    };

    void FinishCreate()
    {
        Answered(()=>Plan.Created=true);
        ShowScreen(guide!.Included[StepProtect]);
    }

    GuideMove CreateMove()=>StepDone(StepCreate)?new("Continue   →"):new("I’ve created it   →",FinishCreate);

    void DrawCreate(StackPanel body)
    {
        var links=WizardLinks();
        if(graph!=null)
        {
            body.Children.Add(FileSummary(graph.Tenant.Name,graph.Tenant.Id.ToString(),"\uE73E"));
            Words(body,"You’re connected to this external tenant, so this step is done.",top:12);
            return;
        }
        if(!Plan.Created)Rich(body,"Already have an external tenant? [Skip to the next step](next)",true,links:links);
        Numbered(body,links,
            "Choose a name, a free **onmicrosoft.com** prefix, and the country or region. You can’t change the region later.",
            Plan.Real==true?"Have an Azure subscription, a resource group and the **Tenant Creator** role ready. Agree who owns the subscription.":
                "For a lab, use a trial if Microsoft offers you one. Otherwise have an Azure subscription and the **Tenant Creator** role ready.",
            $"In the [Entra admin center]({Portal}), go to **Entra ID → Overview → Manage tenants**. Choose **Create**, then **External**.",
            "Enter the details, check the region once more, and create the tenant.",
            $"Switch to the new tenant. Copy its **tenant ID** from Overview. You need it in step {StepConnect+1}.");
        Rich(body,$"[Microsoft Learn: create an external tenant]({Learn}external-id/customers/how-to-create-external-tenant-portal)",true,8);
    }

    void DrawProtect(StackPanel body)
    {
        var links=WizardLinks();
        string Mark(bool on)=>on?"Confirmed by you":"";
        if(Plan.TwoHolders==false)
            Rich(body,"You haven’t decided who holds the emergency accounts. Two different people is safest. [Change the answer](security)",true,links:links);
        Option(body,"\uE77B","Everyday administrators are set up","Named accounts with only the roles they need, and strong multifactor authentication.",
            Plan.Admins,on=>Answered(()=>Plan.Admins=on),Mark(Plan.Admins));
        Option(body,"\uE8D7","Two emergency accounts exist","Cloud-only accounts on the onmicrosoft.com domain, always active as Global Administrator, each with its own security key.",
            Plan.Emergency,on=>Answered(()=>Plan.Emergency=on),Mark(Plan.Emergency));
        Option(body,"\uE72C","Recovery works","You signed in with each emergency account while another administrator stayed signed in. Keys and instructions are kept apart.",
            Plan.Recovery,on=>Answered(()=>Plan.Recovery=on),Mark(Plan.Recovery));
        if(Plan.Real==false && !Plan.Recovery)
            Option(body,"\uE823","Test recovery later","Fine for a lab. It stays open in Results.",Plan.RecoveryLater,on=>Answered(()=>Plan.RecoveryLater=on));
        Rich(body,$"Never write passwords or recovery codes in this app.   [Administrator accounts]({Learn}external-id/customers/how-to-manage-admin-accounts)   ·   "+
            $"[Emergency accounts]({Learn}identity/role-based-access-control/security-emergency-access)   ·   [Open Entra]({Portal})",true,6);
    }

    string ConnectTitle()=>Offered?$"Use your answers for {graph!.Tenant.Name}?":graph!=null?"The app is connected":LearningTenant!=Guid.Empty?"Reconnect to your tenant":"Connect this app";

    GuideMove ConnectMove()
    {
        if(Offered)return new("Use my answers here   →",UseOfflineAnswers,"Keep them separate",KeepAnswersSeparate);
        if(graph!=null)return new("Continue   →",null,"Switch tenant",()=>ConnectLab(false));
        if(LearningTenant!=Guid.Empty)return new("Reconnect   →",()=>ConnectLab(false),"Set up a different tenant",StartAnother);
        return new("Register and connect   →",()=>ConnectLab(true),"I have a client ID",()=>ConnectLab(false));
    }

    void StartAnother()
    {
        learning.Last=Guid.Empty;
        learning.Save();
        ShowScreen(guide!.Included[FirstOpen()]);
    }

    void DrawConnect(StackPanel body)
    {
        if(graph!=null)
        {
            body.Children.Add(FileSummary(graph.Tenant.Name,graph.Tenant.Id.ToString(),"\uE73E"));
            if(!Offered)
            {
                Words(body,"The app checked that this is an external tenant. Make sure the ID is the one you meant.",top:12);
                return;
            }
            Words(body,"You answered these before connecting:",top:14);
            Rich(body,"**"+string.Join("   ·   ",new[]{Plan.Experience?Plan.Registration:"",Plan.Experience?Plan.Method:"",Plan.Experience?Plan.Form:"",
                AppIdentity.Decided(Plan.Key)?"Apps use "+AppIdentity.Spoken(Plan.Key,Plan.KeyName):"",
                Plan.Real==true?"Real customers":Plan.Real==false?"Lab":""}.Where(t=>t!=""))+"**");
            if(learning.Plans.GetValueOrDefault(graph.Tenant.Id) is {} old && (old.Begun || old.Key!=null))Tip(body,"This tenant already has answers from earlier. Using these replaces them.",true);
            return;
        }
        if(LearningTenant!=Guid.Empty)
        {
            body.Children.Add(FileSummary("Your tenant",LearningTenant.ToString(),"\uE80F"));
            Words(body,"Your progress for this tenant is saved. Sign in again to continue with the sign-in flow and the test.",top:12);
            return;
        }
        Words(body,"The app needs this connection to check the sign-in flow and the test app in the next steps. It signs in through its own app registration, and a guided setup creates that:");
        Numbered(body,null,
            "Review the permissions. They cover reading the tenant, its apps and its sign-in flows, and looking up one test customer.",
            "Register the app and choose who may use it.",
            "Sign in. The app checks that it’s the external tenant you created.");
        body.Children.Add(new Border{Height=6});
        Option(body,"\uE8D7","Let this app create the sign-in flow",$"Adds one permission. Without it, you still connect here, then create the flow yourself in step {StepFlow+1}.",
            allowFlow,on=>allowFlow=on,"EventListener.ReadWrite.All");
    }

    // A step that was finished while connected doesn't hold anyone up.
    GuideMove Reconnect(bool done)=>done?new("Continue   →",null,"Reconnect",()=>ConnectLab(false)):new("Reconnect   →",()=>ConnectLab(false));

    GuideMove FlowMove()
    {
        if(graph==null)return Reconnect(Plan.FlowChecked);
        if(Live==null)return new("Check this tenant",RefreshGuide);
        if(ReviewLab().FlowIssue==null)return new("Continue   →",null,"Check again",RefreshGuide);
        if(helpDesk)return new("Check again",RefreshGuide,"Switch connection",()=>ConnectLab(false));
        if(CanCreateFlow)return new("Create this flow…",CreateFlowFromAnswers,"Check again",RefreshGuide);
        return flowSaved!=null?new("Check again",RefreshGuide,"Run the script again…",RunFlowScript):
            new("Create it with PowerShell…",RunFlowScript,"Check again",RefreshGuide);
    }

    FlowTemplate AnsweredFlow=>FlowTemplate.All.Single(t=>t.SignUp!=(Plan.Managed==true) && t.Provider==(Plan.Password==true?FlowSpec.Password:FlowSpec.Otp));

    void DrawFlow(StackPanel body)
    {
        if(NotConnected(body,Plan.FlowChecked?"The flow matched your answers when you were last connected.":"Reconnect to create or check the flow."))return;
        var review=ReviewLab();
        var data=Live!;
        bool ready=review.FlowIssue==null;
        if(ready)
        {
            body.Children.Add(FileSummary(review.Flow!.Name,"Sign-up and the way of signing in match your answers.","\uE73E"));
            string asked=review.Flow.Fields.GetValueOrDefault("Attributes")??"";
            Rich(body,$"It asks for: **{(asked==""?"nothing":asked)}**",true,12);
        }
        else
        {
            var planned=AnsweredFlow;
            string name=FreeFlowName();
            body.Children.Add(FileSummary(name,string.Join("   ·   ",new[]{planned.SignUp?"Sign up and sign in":"Sign in only",Plan.Method,Plan.Form}.Where(t=>t!="")),"\uE710"));
            if(flowSaved!=null)Tip(body,"Finish the steps in PowerShell, then choose Check again. The app then uses the new flow.");
            else Words(body,helpDesk?"This connection has Help desk access, which can’t create flows. Switch to a Full administration registration, or choose a flow below.":
                CanCreateFlow?"The app creates this flow from your answers. You see the details first and confirm the tenant. Existing flows and apps stay as they are.":
                "This connection can’t create flows, so a PowerShell script does it from your answers. You confirm the tenant first. Existing flows and apps stay as they are.",top:12);
            if(!helpDesk && !CanCreateFlow)
            {
                var manual=new StackPanel{Margin=new Thickness(0,12,0,0)};
                Numbered(manual,null,
                    $"In [Entra]({Portal}), open **External Identities → User flows → New user flow**. Name it **{name}**.",
                    $"Under **Identity providers**, select **Email Accounts**, then **{(Plan.Password==true?"Email with password":"Email one-time passcode")}**.",
                    planned.SignUp && Plan.Names==true?"Under **User attributes**, select **Given Name** and **Surname**. Then choose **Create**.":"Leave **User attributes** cleared, and choose **Create**.",
                    planned.SignUp?"Choose **Check again** here, then pick the flow from the list.":
                        $"[Turn sign-up off with Microsoft Graph]({Learn}external-id/customers/how-to-disable-sign-up-user-flow). The admin center can’t do this. Then choose **Check again** here and pick the flow.");
                body.Children.Add(new Expander{Header="Create it in the Entra admin center instead",Content=manual,Margin=new Thickness(0,8,0,0)});
            }
        }
        var flows=data.In(Graph.Flows).Where(f=>Guid.TryParse(f.Id,out var id) && id!=Guid.Empty).OrderBy(f=>f.Name).ToArray();
        if(flows.Length>0)
        {
            Heading(body,ready?"Use a different flow":"Or use a flow you already have");
            PickItem(body,"User flow",flows,Plan.Flow,id=>SelectLabTarget(id));
        }
        if(!ready && Plan.Flow!=Guid.Empty || data.Issues.ContainsKey(Graph.Flows))Tip(body,review.FlowIssue!,true);
        if(Plan.Password==false)
            Rich(body,$"Email codes also have to be turned on for the tenant. In [Entra]({Portal}), check **External Identities → All identity providers → Email one-time passcode**.",true,16);
    }

    // Steps that need the tenant show one calm message instead of empty lists.
    bool NotConnected(StackPanel body,string message)
    {
        if(Live!=null)return false;
        Words(body,graph==null?message:"The app hasn’t read this tenant yet.");
        return true;
    }

    void PickItem(Panel body,string name,InventoryItem[] rows,Guid selected,Action<Guid> changed)
    {
        var choices=rows.Select(r=>new {Key=Guid.Parse(r.Id),Title=r.Name}).ToList();
        if(!choices.Any(c=>c.Key==selected)){choices.Insert(0,new {Key=Guid.Empty,Title="Choose one"});selected=Guid.Empty;}
        var box=new ComboBox{ItemsSource=choices,DisplayMemberPath="Title",SelectedValuePath="Key",SelectedValue=selected,Margin=new Thickness(0)};
        System.Windows.Automation.AutomationProperties.SetName(box,name);
        box.SelectionChanged+=(_,_)=>{if(box.SelectedValue is Guid id && selected!=id)changed(id);};
        body.Children.Add(box);
    }

    // Unknown access counts as allowed. Entra has the last word when the flow is created.
    bool CanCreateFlow=>graph!=null && graph.Missing(["EventListener.ReadWrite.All"]).Length==0;

    // Flow names can't repeat, so a used name gets a number.
    string FreeFlowName()
    {
        string first=AnsweredFlow.Name,name=first;
        for(int i=2;Live?.In(Graph.Flows).Any(f=>string.Equals(f.Name.Trim(),name,StringComparison.OrdinalIgnoreCase))==true;i++)name=$"{first}-{i}";
        return name;
    }

    async void CreateFlowFromAnswers()
    {
        OpenFlowTemplates(AnsweredFlow,Plan.Names==true,FreeFlowName());
        // The answers are complete, so go straight to the review.
        await SubmitFlowTemplate(DesignGo);
    }

    GuideMove AppMove()
    {
        if(graph==null)return Reconnect(Plan.AppChecked);
        if(Live==null)return new("Check this tenant",RefreshGuide);
        if(ReviewLab().Ready)return new("Continue   →",null,"Check again",RefreshGuide);
        return testAppSaved?new("Check again",RefreshGuide,"Run the script again…",RunTestAppScript):
            new("Create it with PowerShell…",RunTestAppScript,"Check again",RefreshGuide);
    }

    void DrawTestApp(StackPanel body)
    {
        if(NotConnected(body,Plan.AppChecked?"The test app was set up correctly when you were last connected.":"Reconnect to create or check the test app."))return;
        var review=ReviewLab();
        var flow=review.Flow!;
        var linked=flow.Related.Where(r=>r.Area==Graph.Apps && !r.SystemApp && !r.DesktopClient && Guid.TryParse(r.Id,out var id) && id!=Guid.Empty).OrderBy(r=>r.Name).ToArray();
        if(review.Ready)
        {
            body.Children.Add(FileSummary(review.Client!.Name,"Linked to "+flow.Name+". Turned on, limited to this tenant, and open to new customers.","\uE73E"));
            if(linked.Length>1)
            {
                Heading(body,"Use a different app");
                PickItem(body,"Test app",linked,Plan.App,id=>SelectLabTarget(Plan.Flow,id));
            }
            return;
        }
        if(testAppSaved)Tip(body,"Finish the steps in PowerShell, then choose Check again. If it stopped partway, run the script again. It continues where it left off.");
        else
        {
            Words(body,"A PowerShell script can do all of this. It shows what it would change, and asks you to confirm the tenant first:");
            Numbered(body,null,
                "Creates an app named **EEID Tools - User Sign-In (Wizard) - "+flow.Name.Replace("*","")+"**, without a secret.",
                "Lets new customers use it, because assignment is off. Use it only for this test.",
                "Approves sign-in, basic profile and offline access for this app only.",
                "Links it to your sign-in flow.");
        }
        if(linked.Length>0)
        {
            Heading(body,"Or use an app that is already linked");
            PickItem(body,"Test app",linked,Plan.App,id=>SelectLabTarget(Plan.Flow,id));
            if(Plan.App!=Guid.Empty)Tip(body,review.AppIssue!,true);
        }
        var manual=new StackPanel{Margin=new Thickness(0,12,0,0)};
        Numbered(manual,null,
            $"In [Entra]({Portal}), open **App registrations → New registration**. Name it Customer sign-in lab, for this directory only.",
            "Under **Authentication**, add **Mobile and desktop applications** with http://localhost. Don’t add a secret.",
            "Under **API permissions**, remove User.Read. Add the delegated Microsoft Graph permissions openid, profile and offline_access, then grant admin consent.",
            "Under **Enterprise applications**, open the app and check that **Assignment required** is No.",
            "Under **External Identities → User flows → "+flow.Name.Replace("*","")+" → Applications**, add the app. Then choose Check again here.");
        body.Children.Add(new Expander{Header="Create it in the Entra admin center instead",Content=manual,Margin=new Thickness(0,16,0,0)});
    }

    GuideMove TryMove()
    {
        if(graph==null)return Plan.TestedAt!=null?new("See the results   →"):Reconnect(false);
        if(Live==null)return new("Check this tenant",RefreshGuide);
        if(!ReviewLab().Ready || graph.LabAuthority==null)return new("Check again",RefreshGuide);
        return Plan.TestedAt==null?new("Sign in as a customer   ↗",RunLab):new("See the results   →",null,"Sign in again   ↗",RunLab);
    }

    void DrawTry(StackPanel body)
    {
        var links=WizardLinks();
        if(graph==null && Plan.TestedAt!=null){DrawTested(body,null,links);return;}
        if(NotConnected(body,"Reconnect to sign in as a customer."))return;
        var review=ReviewLab();
        if(!review.Ready || graph!.LabAuthority==null)
        {
            Tip(body,review.FlowIssue??review.AppIssue??"The tenant’s onmicrosoft.com domain couldn’t be found.",true);
            return;
        }
        if(Plan.TestedAt!=null)
        {
            DrawTested(body,review.Test,links);
            if(labMessage!=null)Tip(body,labMessage,true);
            return;
        }
        body.Children.Add(FileSummary(review.Flow!.Name,"Opens in your browser through "+review.Client!.Name,"\uE774"));
        body.Children.Add(new Border{Height=16});
        if(Plan.Managed==true)Numbered(body,links,
            $"Create a test customer who signs in with {(Plan.Password==true?"an email and password":"an email code")}. [Create one here](users)",
            "Use a private browser window, so your administrator account isn’t signed in.",
            "Choose **Sign in as a customer** and finish signing in. Then come back here.");
        else Numbered(body,links,
            "Use an inbox you control that isn’t an administrator’s.",
            "Choose **Sign in as a customer**. In the browser, choose the option to create an account.",
            "Finish the form, then come back here. This creates a real account in the tenant.");
        Words(body,"The app doesn’t keep the customer’s sign-in, and never shows names or email addresses from it.",top:6);
        if(labMessage!=null)Tip(body,labMessage,true);
    }

    void DrawTested(StackPanel body,LabEvidence? test,Dictionary<string,Action> links)
    {
        body.Children.Add(FileSummary("A customer signed in",$"{Plan.TestedAt!.Value.ToLocalTime():d MMM yyyy, HH:mm}   ·   Right tenant and right app","\uE73E"));
        body.Children.Add(new Border{Height=12});
        void Line(bool ok,string text)
        {
            var row=new DockPanel{Margin=new Thickness(0,0,0,4)};
            row.Children.Add(new TextBlock{Text=ok?"\uE73E":"\uE946",FontFamily=Icons,Width=26,Foreground=ok?Teal:Muted,Margin=new Thickness(0,4,0,0)});
            var words=new StackPanel();
            Rich(words,text,!ok,links:links).Margin=new Thickness(0);
            row.Children.Add(words);
            body.Children.Add(row);
        }
        Line(Plan.TestedMatch,Plan.TestedMatch?"The account exists in the tenant.":test==null?"The account wasn’t looked up.":"The account wasn’t found yet. It can take a minute. [Look again](lookup)");
        Line(Plan.TestedAgain,Plan.TestedAgain?"The same customer signed in again.":"Sign in again with the same account to test a returning customer.");
        if(test!=null)Line(test.HasEmail,test.HasEmail?"The app received the customer’s email address.":"The app didn’t receive an email address.");
        body.Children.Add(new Border{Height=10});
        Option(body,"",Plan.Managed==true?"I used an account created beforehand":"I registered a new customer",
            "The app can’t tell how the account was created.",Plan.Attested,on=>Answered(()=>Plan.Attested=on),Plan.Attested?"Confirmed by you":"");
    }

    void DrawResults(StackPanel body)
    {
        var links=WizardLinks();
        var mfa=Plan.App==Guid.Empty?null:MfaFor(Plan.App);
        var found=ReviewLab().Findings(Plan,LearningTenant,mfa);
        string check=Live!=null && Plan.App!=Guid.Empty && !helpDesk?mfa==null?" [Check the test app](mfa)":" [Check again](mfa)":"";
        void Group(string title,LearningReview.Outcome status,string icon,Brush color)
        {
            var rows=found.Where(f=>f.Status==status).ToArray();
            if(rows.Length==0)return;
            Heading(body,$"{title}   ·   {rows.Length}",body.Children.Count==0?0:18);
            foreach(var (_,detail) in rows)
            {
                var row=new DockPanel{Margin=new Thickness(0,0,0,5)};
                row.Children.Add(new TextBlock{Text=icon,FontFamily=Icons,FontSize=14,Width=26,Foreground=color,Margin=new Thickness(0,3,0,0)});
                var words=new StackPanel();
                Rich(words,detail.Contains("Start it in report-only")?detail+(graph!=null && !helpDesk?" [Set up MFA](setup)":" [How to test it](pilot)")+check:
                    detail.EndsWith("the username (UPN).") || detail.StartsWith("Create the attribute")?detail+" [See how](identity)":detail,links:links).Margin=new Thickness(0);
                row.Children.Add(words);
                body.Children.Add(row);
            }
        }
        Group("Still open",LearningReview.Outcome.Open,"\uE7BA",Frozen("#9A6204"));
        Group("Verified by the app",LearningReview.Outcome.Verified,"\uE73E",Teal);
        Group("Confirmed by you",LearningReview.Outcome.Manual,"\uE77B",Teal);
        Tip(body,LearningReview.Limit+" Delete the test app and the test customer when you no longer need them.");
    }
}
