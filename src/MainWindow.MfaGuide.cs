using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

public partial class MainWindow
{
    // ---- Set up MFA for the whole tenant ----

    // Accounts that a policy leaves out, on any page that asks for them.
    class AccountList
    {
        internal readonly List<PersonMatch> Accounts=[];
        internal bool NoAccounts;
        internal string Find="",Note="";
        internal PersonMatch[]? Found;
        internal string? AccountIssue=>Accounts.Count>0 || NoAccounts?null:"Add an emergency account";
    }

    sealed class MfaPlan:AccountList
    {
        internal MfaApproach? Pick;
        // Apps left out of "unless excluded", and apps picked for "if included".
        internal readonly HashSet<Guid> LeftOut=[],Chosen=[];
        internal bool AdminReady;
        internal string Problem="";
        internal MfaResult? Result;
        internal Guid[] Apps=>[..Pick==MfaApproach.IfIncluded?Chosen:LeftOut];
    }

    MfaPlan mfa=new();
    // Null until the policies were read.
    internal MfaSetup? MfaNow=>KnownPolicies is {Raw:{} raw} known?MfaSetup.Read(raw,known.Defaults):null;
    bool MfaPolicyPick=>mfa.Pick is MfaApproach.UnlessExcluded or MfaApproach.IfIncluded;
    bool MfaCurrent=>mfa.Pick!=null && mfa.Pick==MfaNow?.Active;

    async void SetUpMfa(object sender,RoutedEventArgs e)=>await OpenMfaGuide();

    internal async Task OpenMfaGuide()
    {
        if(graph is not {} directory || running!=null)return;
        if(MfaNow==null)await ReadPolicies();
        if(graph!=directory)return;
        mfa=new();
        var plan=new GuidePlan("Security","Set up MFA",[
            new("Choose","How should this tenant ask for MFA?","This is one choice for the whole tenant. Nothing changes until you review it.",DrawMfaChoice)
                {Needs=()=>MfaNow==null?"The policies couldn’t be read":mfa.Pick==null?"Choose an option":null,Next="Continue   →"},
            new("Apps","","",DrawMfaApps){Included=()=>MfaPolicyPick && !MfaCurrent,Title=()=>mfa.Pick==MfaApproach.IfIncluded?"Which apps need MFA?":"Can customers of every app pass MFA?",Needs=MfaAppsNeed},
            new("Accounts","Which emergency accounts are left out?","They let you back in if MFA stops working for your admins. Microsoft recommends two.",DrawMfaAccounts)
                {Included=()=>MfaPolicyPick && !MfaCurrent,Needs=()=>mfa.AccountIssue},
            new("Review","","",DrawMfaReview){Included=()=>MfaPolicyPick && !MfaCurrent,Title=()=>MfaSaved()?"The policy is ready":"Create the policy in report-only mode?",
                Move=()=>MfaSaved()?new("Continue   →"):new(MfaNow?.Policy(MfaSetup.Names(mfa.Pick!.Value).Last())==null?"Create in report-only mode":"Update the policy",()=>_=SaveMfaPlan())},
            new("Switch over","","",DrawMfaSwitch){Title=MfaSwitchTitle,Needs=MfaSwitchNeed,Move=MfaSwitchMove}
        ]){Need=MfaNeed,Closed=()=>mfa=new(),TenantChanged=_=>{mfa=new();guide!.Current=guide.Included[0];}};
        if(MfaNow is {} setup)
        {
            // Start from what the policies already say, so changing one answer never drops the others.
            mfa.LeftOut.UnionWith(setup.Policy(MfaSetup.Everywhere)?.Apps??[]);
            mfa.Chosen.UnionWith(setup.Policy(MfaSetup.Chosen)?.Apps??[]);
            mfa.NoAccounts=setup.Ours.Length>0 && setup.Ours.All(p=>p.Accounts.Length==0);
            var plans=mfa;
            await NameAccounts(directory,[..setup.Ours.SelectMany(p=>p.Accounts).Distinct()]);
            if(graph!=directory || mfa!=plans)return;
            mfa.Pick=setup.Ready;
            if(mfa.Pick!=null)plan.Current=plan.Included.Last();
        }
        OpenGuide(plan);
    }

    // The policy holds only object IDs.
    async Task NameAccounts(Graph directory,Guid[] ids)
    {
        // Names are a nicety, so they never ask for more access.
        if(ids.Length>0 && directory.Missing(["User.Read.All"]).Length==0)await Busy("Reading emergency accounts…",async ct=>{
            foreach(var id in ids)
            {
                PersonMatch? person=null;
                try{person=(await directory.SearchPeople(id.ToString(),ct)).Found.FirstOrDefault();}
                catch(GraphError){ /* The ID is enough to keep the account left out. */ }
                mfa.Accounts.Add(person??new(id,id.ToString(),"","Work account",true));
            }
            Status.Text="";
        });
        foreach(var id in ids.Where(i=>mfa.Accounts.All(a=>a.Id!=i)))mfa.Accounts.Add(new(id,id.ToString(),"","Work account",true));
    }

    AccessNeed? MfaNeed()=>guide?.Current.Name switch{
        "Accounts"=>new("Set up MFA",["Policy.Read.All","User.Read.All"],[]),
        "Review"=>new("Set up MFA",["Policy.Read.All"],["Policy.ReadWrite.ConditionalAccess"]),
        "Switch over" when !MfaCurrent=>new("Set up MFA",["Policy.Read.All"],["Policy.ReadWrite.ConditionalAccess","Policy.ReadWrite.SecurityDefaults"]),
        _=>new("Set up MFA",["Policy.Read.All"],[])};

    void DrawMfaChoice(StackPanel body)
    {
        if(MfaNow is not {} setup)
        {
            Tip(body,"The policies couldn’t be read. This needs Policy.Read.All and a role that can view Conditional Access, such as Security Reader.",true);
            Action(Actions(body,12),"Try again",async()=>{await ReadPolicies();DrawScreen();});
            return;
        }
        if(setup.Active==MfaApproach.None)
        {
            Tip(body,setup.Defaults==false?"Nothing asks for MFA in this tenant right now.":"No policy asks for MFA, and security defaults couldn’t be read.",true);
            body.Children.Add(new Border{Height=14});
        }
        void Pick(MfaApproach option,string icon,string title,string detail,Border? tag,string note="",bool offered=true)
        {
            Border?[] tags=[setup.Active==option?Chips.Make("Current",Tone.Good):null,setup.Waiting(option)?Chips.Make("Report-only",Tone.Warn,"Created, but nobody is asked yet."):null,setup.Active==option?null:tag];
            var card=Card(new RadioButton{Style=(Style)FindResource("BrandChoice"),GroupName=Guid.NewGuid().ToString("N"),IsChecked=mfa.Pick==option,IsEnabled=offered},icon,title,detail,note,note!="",
                ()=>{if(mfa.Pick!=option){mfa.Result=null;mfa.Problem="";}mfa.Pick=option;UpdateAccess();},[..tags.OfType<Border>()]);
            Place(body,card);
        }
        bool blocked=setup.Enabled.Length>0 && setup.Defaults!=true;
        if(setup.Others.Length>0)Pick(MfaApproach.Own,"\uE8A5","Your own policies",$"{List(setup.Others)} {(setup.Others.Length==1?"asks":"ask")} for MFA. This app never edits a policy it didn’t create.",null);
        Pick(MfaApproach.Defaults,"\uE72E","Security defaults","Protects admins. Microsoft decides when anyone else is asked, so there is no guarantee for customers.",null,
            blocked?"Not possible while your own policies are on":"",!blocked);
        Pick(MfaApproach.UnlessExcluded,"\uE83D","MFA unless excluded","Every app needs MFA, including apps you add later. You can leave an app out from its own page.",Chips.Make("Recommended",Tone.Good));
        Pick(MfaApproach.IfIncluded,"\uE71D","MFA if included","Only the apps you pick need MFA. New apps start without it, and admins need a second policy.",Chips.Make("Not recommended",Tone.Warn));
        foreach(var name in setup.Reworked)Tip(body,$"“{name}” was changed in Entra, or exists twice. This app no longer edits it.",true);
        if(mfa.Problem!="")Tip(body,mfa.Problem,true);
    }

    static string List(string[] names)=>names.Length switch{0=>"",1=>$"“{names[0]}”",2=>$"“{names[0]}” and “{names[1]}”",_=>$"“{names[0]}”, “{names[1]}” and {names.Length-2} more"};

    // Conditional Access only accepts apps that have an enterprise app in the tenant.
    InventoryItem[] MfaApps()=>[..(Live?.In(Graph.Apps)??[]).Where(a=>!a.SystemApp && !a.DesktopClient && !a.ExtensionStore && Enterprise(a)!=default && Guid.TryParse(a.Id,out _)).OrderBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase)];
    string? MfaGap(InventoryItem app)=>MfaVerdict.Gap(KnownPolicies!.Methods,StartsWithCode(Guid.Parse(app.Id)));
    bool NoFactor=>MfaVerdict.Gap(KnownPolicies!.Methods,false)!=null;
    bool FactorsUnknown=>KnownPolicies!.Methods.All(m=>m.State=="unverified");

    string? MfaAppsNeed()
    {
        if(NoFactor)return "Turn on a second factor first";
        var gaps=MfaApps().Where(a=>MfaGap(a)!=null).Select(a=>Guid.Parse(a.Id)).ToArray();
        return mfa.Pick==MfaApproach.IfIncluded?mfa.Chosen.Count==0?"Choose at least one app":gaps.Any(mfa.Chosen.Contains)?"Turn on another second factor first":null:
            gaps.All(mfa.LeftOut.Contains)?null:"Turn on another second factor, or leave these apps out";
    }

    void DrawMfaApps(StackPanel body)
    {
        var apps=MfaApps();
        const string methods="https://entra.microsoft.com/#view/Microsoft_AAD_IAM/AuthenticationMethodsMenuBlade/~/AdminAuthMethods";
        void Recheck()
        {
            var actions=Actions(body,14);
            Action(actions,"Open authentication methods   ↗",()=>OpenWeb(methods));
            Action(actions,"Check again",async()=>{await ReadPolicies();DrawScreen();});
        }
        if(NoFactor)
        {
            Tip(body,"No second factor is turned on, so nobody could finish signing in. Turn on SMS or an authenticator app in Entra, then check again.",true);
            Recheck();
            return;
        }
        if(FactorsUnknown)Tip(body,"The second factors couldn’t be read. Check in Entra that at least one is on. Customers who sign in with an email code need SMS or an authenticator app.",true);
        if(mfa.Pick==MfaApproach.IfIncluded)
        {
            Words(body,"Admins need MFA too. A second policy covers the admin portals, because security defaults have to be off.");
            if(apps.Length==0)Tip(body,"There are no apps to choose from. Refresh the tenant on the Apps page first.",true);
            var grid=CardGrid(body,2);
            foreach(var app in apps)
            {
                var id=Guid.Parse(app.Id);
                bool gap=MfaGap(app)!=null;
                Option(grid,"",app.Name,AppKind.Flows(app.Fields) is {Length:>0} flows?string.Join(", ",flows):"No user flow",mfa.Chosen.Contains(id),on=>{if(on)mfa.Chosen.Add(id);else mfa.Chosen.Remove(id);},
                    gap?"Its customers sign in with an email code, so they need SMS or an authenticator app":"",gap,!gap || mfa.Chosen.Contains(id));
            }
            if(apps.Any(a=>MfaGap(a)!=null))Recheck();
            return;
        }
        var stuck=apps.Where(a=>MfaGap(a)!=null).ToArray();
        int ready=apps.Length-stuck.Length;
        if(apps.Length>0 && !FactorsUnknown)body.Children.Add(FileSummary(stuck.Length==0?apps.Length==1?"Your app is ready":$"All {apps.Length} apps are ready":$"{ready} of {apps.Length} apps are ready","Their customers have a second factor they can use.","\uE73E"));
        if(stuck.Length>0)
        {
            Heading(body,stuck.Length==1?"1 app needs a decision":$"{stuck.Length} apps need a decision");
            Words(body,(stuck.Length==1?"Its":"Their")+" customers sign in with an email code. An email code can’t also be the second factor, so they need SMS or an authenticator app.");
            foreach(var app in stuck)
            {
                var id=Guid.Parse(app.Id);
                Option(body,"",$"Leave out {app.Name}",MfaSetup.ExclusionLimit(app)??"Its customers sign in without MFA. You can add it back from its page.",mfa.LeftOut.Contains(id),on=>{if(on)mfa.LeftOut.Add(id);else mfa.LeftOut.Remove(id);});
            }
            Recheck();
        }
        // An app that was left out earlier stays out unless it is put back here.
        foreach(var app in apps.Where(a=>mfa.LeftOut.Contains(Guid.Parse(a.Id)) && !stuck.Contains(a)).ToArray())
            Option(body,"",$"Leave out {app.Name}","It was left out before. Its customers sign in without MFA.",true,on=>{if(!on)mfa.LeftOut.Remove(Guid.Parse(app.Id));});
    }

    void DrawMfaAccounts(StackPanel body)=>DrawAccounts(body,mfa);

    void DrawAccounts(StackPanel body,AccountList list)
    {
        foreach(var account in list.Accounts.ToArray())
        {
            var remove=new Button{Content="Remove",Style=(Style)FindResource("Quiet"),Padding=new Thickness(12,6,12,6),HorizontalAlignment=HorizontalAlignment.Right};
            AutomationProperties.SetName(remove,"Remove "+account.Name);
            remove.Click+=(_,_)=>{list.Accounts.Remove(account);DrawScreen();};
            Row(body,account.Name,account.SignIn==""?"Already left out by the policy":account.SignIn,remove,true);
        }
        var line=new DockPanel{Margin=new Thickness(0,6,0,10)};
        var search=new Button{Content="Search",Margin=new Thickness(10,0,0,0)};
        search.Click+=(_,_)=>_=SearchAccounts(list);
        DockPanel.SetDock(search,Dock.Right);
        line.Children.Add(search);
        var box=Input("Name or sign-in name of an admin account",list.Find,text=>list.Find=text);
        box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;_=SearchAccounts(list);}};
        line.Children.Add(box);
        Words(body,"Name or sign-in name of an admin account",muted:false,top:list.Accounts.Count==0?0:14).FontWeight=FontWeights.SemiBold;
        body.Children.Add(line);
        if(list.Note!="")Words(body,list.Note,top:10);
        foreach(var person in (list.Found??[]).Where(p=>list.Accounts.All(a=>a.Id!=p.Id)))
        {
            // A customer account can't recover the tenant.
            bool admin=person.Kind=="Work account";
            var add=new Button{Content="Leave out",Style=(Style)FindResource("Quiet"),Padding=new Thickness(12,6,12,6),HorizontalAlignment=HorizontalAlignment.Right,IsEnabled=admin && person.Enabled};
            AutomationProperties.SetName(add,"Leave out "+person.Name);
            add.Click+=(_,_)=>{list.Accounts.Add(person);list.NoAccounts=false;DrawScreen();};
            Row(body,person.Name,!admin?"A customer account, so it can’t manage the tenant":!person.Enabled?"Sign-in is off":person.SignIn,add);
        }
        body.Children.Add(new Border{Height=16});
        if(list.Accounts.Count==0)Option(body,"","I don’t have emergency accounts yet",list==snap?"You can continue and add them in Entra before you turn a policy on.":"You can continue and add them later from this page.",list.NoAccounts,on=>list.NoAccounts=on,
            "If MFA stops working for every admin, nobody can turn the policy off",true);
        else Tip(body,(list.Accounts.Count==1?"Add a second account if you can. ":"")+"This policy won’t ask these accounts for MFA, but Microsoft still does when they open the admin center. Give each one its own passkey.");
    }

    internal Task SearchAccounts()=>SearchAccounts(mfa);
    async Task SearchAccounts(AccountList list)
    {
        if(graph is not {} directory || running!=null)return;
        var plan=list;
        plan.Found=null;
        plan.Note="";
        if(plan.Find.Trim().Length<2){plan.Note="Enter at least two characters.";DrawScreen();return;}
        await Busy("Searching accounts…",async ct=>{
            var (found,more)=await directory.SearchPeople(plan.Find.Trim(),ct);
            plan.Found=[..found.OrderBy(p=>p.Kind!="Work account").Take(8)];
            plan.Note=found.Length==0?"No account was found.":more || found.Length>8?"More accounts match. Enter more of the name to narrow it down.":"";
            Status.Text="";
        });
        if(plan.Found==null && plan.Note=="")plan.Note=Status.Text;
        if((mfa==plan || snap==plan) && guide!=null)DrawScreen();
    }

    // True when Entra already holds exactly these policies in report-only mode.
    bool MfaSaved()=>MfaNow is {} setup && mfa.Pick is {} pick && MfaPolicyPick && MfaSetup.Names(pick).All(n=>setup.Policy(n) is {State:"Report only"} p &&
        p.Accounts.ToHashSet().SetEquals(mfa.Accounts.Select(a=>a.Id)) && (n==MfaSetup.Admins || p.Apps.ToHashSet().SetEquals(mfa.Apps)));

    string AppNames(Guid[] ids)=>string.Join(", ",ids.Take(4).Select(i=>Live?.In(Graph.Apps).FirstOrDefault(a=>Guid.TryParse(a.Id,out var id) && id==i)?.Name??i.ToString()))+(ids.Length>4?$" and {ids.Length-4} more":"");

    void DrawMfaReview(StackPanel body)
    {
        if(MfaNow is not {} setup || mfa.Pick is not {} pick || graph==null)return;
        body.Children.Add(FileSummary(graph.Tenant.Name,graph.Tenant.Id.ToString(),"\uE72E"));
        body.Children.Add(new Border{Height=14});
        string left=mfa.Accounts.Count==0?"Nobody":string.Join(", ",mfa.Accounts.Select(a=>a.Name));
        ColumnPreview(body,MfaSetup.Names(pick).Select(n=>(n["EEID Tools - ".Length..],n==MfaSetup.Everywhere?mfa.Apps.Length==0?"Everyone, in every app":"Everyone, in every app except "+AppNames(mfa.Apps):
            n==MfaSetup.Admins?"Everyone who opens an admin portal":"Everyone, in "+AppNames(mfa.Apps),left)),"Policy","Who needs MFA","Accounts left out");
        Tip(body,setup.Defaults==true?"Security defaults stay on for now. In report-only mode, Entra records what the policy would do and asks nobody for anything new.":
            "In report-only mode, Entra records what the policy would do and asks nobody for anything new.");
        if(pick==MfaApproach.UnlessExcluded && setup.Defaults==true)
            Words(body,"After the switch, older sign-in protocols stay blocked, because they can’t do MFA. Signing in with a device code is allowed again, but needs MFA.",top:12);
        if(mfa.Problem!="")Tip(body,mfa.Problem,true);
    }

    internal async Task SaveMfaPlan()
    {
        if(graph is not {} directory || running!=null || MfaNow is not {} setup || mfa.Pick is not {} pick)return;
        var plan=mfa;
        plan.Problem="";
        bool saved=false;
        await Busy("Saving the policy in report-only mode…",async ct=>{
            try{await directory.SaveMfa(setup,pick,plan.Apps,[..plan.Accounts.Select(a=>a.Id)],ct);saved=true;}
            catch(InvalidDataException ex){plan.Problem=ex.Message;}
            catch(GraphError ex){plan.Problem=Refused(ex);}
            await RereadPolicies(directory);
            Status.Text=saved?"The policy is in report-only mode. Nobody is asked for anything new.":plan.Problem;
        });
        if(!saved && plan.Problem=="")plan.Problem=Status.Text;
        if(mfa!=plan || guide==null)return;
        if(saved && MfaSaved())ShowScreen(guide.Included.Last());else DrawScreen();
    }

    // After a change, old answers must never pass for current ones.
    async Task RereadPolicies(Graph directory)
    {
        try{KeepPolicies(directory,await directory.Requirements(null,CancellationToken.None));}
        catch(Exception){KeepPolicies(directory,new([],[],false));}
    }

    static string Refused(GraphError ex)=>$"Entra refused the change (HTTP {ex.Status}{ex.Reason})."+(ex.Status==403?" Your account needs the Conditional Access Administrator role.":"");

    // ---- Switch over ----

    string MfaSwitchTitle()=>mfa.Result is {} done?done.Title:MfaCurrent?mfa.Pick switch{MfaApproach.Defaults=>"Security defaults stay on",MfaApproach.Own=>"Your own policies stay as they are",_=>"This is what the tenant uses now"}:
        mfa.Pick==MfaApproach.Defaults?"Go back to security defaults?":"Switch over when you’re ready";
    string? MfaSwitchNeed()=>MfaCurrent || mfa.Result?.Done==true || !MfaPolicyPick || mfa.AdminReady?null:"Confirm the admin sign-in first";

    GuideMove MfaSwitchMove()=>MfaCurrent || mfa.Result?.Done==true?new("Finish"):mfa.Pick==MfaApproach.Defaults?
        new("Turn on security defaults…",()=>_=RunMfaSwitch(MfaApproach.Defaults)):new("Switch over…",()=>_=RunMfaSwitch(mfa.Pick!.Value));

    void DrawMfaSwitch(StackPanel body)
    {
        if(MfaNow is not {} setup)
        {
            if(mfa.Result is {} last)Tip(body,$"{last.Title}. {last.Detail}",!last.Done);
            Tip(body,"The current settings couldn’t be read.",true);
            Action(Actions(body,12),"Try again",async()=>{await ReadPolicies();DrawScreen();});
            return;
        }
        if(mfa.Result is {} result)
        {
            Tip(body,result.Detail,!result.Done);
            if(result.Alarm)Action(Actions(body,12),"Open Entra   ↗",()=>OpenWeb(Portal),false);
            body.Children.Add(new Border{Height=12});
        }
        if(mfa.Problem!=""){Tip(body,mfa.Problem,true);body.Children.Add(new Border{Height=12});}
        void State(string name,string detail,string word,Tone tone)
        {
            var chip=Chips.Make(word,tone);
            chip.HorizontalAlignment=HorizontalAlignment.Right;
            Row(body,name,detail,chip);
        }
        State("Security defaults","The tenant’s basic protection",setup.Defaults switch{true=>"On",false=>"Off",_=>"Couldn’t be read"},setup.Defaults==true?Tone.Good:Tone.Plain);
        foreach(var policy in setup.Ours)State(policy.Name,policy.Name==MfaSetup.Everywhere?policy.Apps.Length==0?"Every app":"Every app except "+AppNames(policy.Apps):policy.Name==MfaSetup.Admins?"Admin portals":policy.Apps.Length==0?"No apps":AppNames(policy.Apps),
            policy.State=="Report only"?"Report-only":policy.State,policy.On?Tone.Good:policy.State=="Report only"?Tone.Warn:Tone.Plain);
        if(mfa.Pick==MfaApproach.Own)foreach(var name in setup.Others)State(name,"Not created by this app","On",Tone.Good);
        if(MfaCurrent)
        {
            if(mfa.Pick==MfaApproach.Defaults)Words(body,"Admins are asked for MFA. Customers may be asked at times, but Microsoft doesn’t say when. Choose MFA unless excluded if every customer has to use it.",top:14);
            else if(mfa.Pick==MfaApproach.Own)Words(body,"Change them in Entra. Apps shows what they mean for each app.",top:14);
            else
            {
                Words(body,mfa.Pick==MfaApproach.UnlessExcluded?"To leave one app out, open it on the Apps page and choose Exclude this app.":"To change which apps need MFA, open an app on the Apps page.",top:14);
                if(setup.Enabled.Length==0)Action(Actions(body,6),"Go back to security defaults…",()=>_=RunMfaSwitch(MfaApproach.Defaults));
            }
            return;
        }
        if(mfa.Pick==MfaApproach.Defaults)
        {
            Tip(body,setup.Ours.Any(p=>p.On)?"This app’s policy goes back to report-only, then security defaults turn on. Customers may no longer be asked for MFA.":"Admins are asked for MFA. Customers may be asked at times, but there is no guarantee.",true);
            return;
        }
        if(mfa.Result==null)
        {
            Heading(body,"Before you switch",20);
            Numbered(body,null,"Let the policy report for a few days. In the [Entra admin center]("+Portal+"), open a sign-in under **Sign-in logs** and look at the **Report-only** tab.",
                "Sign in to the admin center in a private window and complete MFA, so you know an admin can still get in.",
                "Tell customers what they will be asked for the next time they sign in.");
        }
        Option(body,"\uE77B","An admin signed in with MFA","I checked this in a private window, with an account that the policy covers.",mfa.AdminReady,on=>mfa.AdminReady=on);
    }

    internal async Task RunMfaSwitch(MfaApproach target)
    {
        if(graph is not {} directory || running!=null || MfaNow is not {} setup)return;
        var plan=mfa;
        bool back=target==MfaApproach.Defaults;
        var names=back?setup.Ours.Where(p=>p.On).Select(p=>p.Name).ToArray():MfaSetup.Names(target);
        if(!Ask(back?"Turn on security defaults?":"Switch the whole tenant to this policy?",$"Tenant: {directory.Tenant.Name}\n\n"+(back?
            (names.Length==0?"":$"Back to report-only: {List(names)}\n")+"Security defaults: on\n\nCustomers may no longer be asked for MFA.":
            (setup.Defaults==true?"Security defaults: off\n":"")+$"Turned on: {List(names)}\n"+(setup.Ours.Where(p=>p.On && !names.Contains(p.Name)).Select(p=>p.Name).ToArray() is {Length:>0} old?$"Turned off: {List(old)}\n":"")+
            $"\nEveryone it covers needs MFA from their next sign-in, except {(plan.Accounts.Count==0?"nobody":string.Join(", ",plan.Accounts.Select(a=>a.Name)))}."+(setup.Defaults==true?"\n\nEntra needs security defaults off before the policy can be on, so there is a gap of a few seconds. If the policy doesn’t turn on, the app turns security defaults back on.":"")),back?"Turn on security defaults":"Switch over"))return;
        plan.Result=null;
        plan.Problem="";
        await Busy(back?"Turning on security defaults…":"Switching over. Keep the app open…",async ct=>{
            try{plan.Result=await directory.SwitchMfa(setup,target,ct);}
            catch(InvalidDataException ex){plan.Problem=ex.Message;}
            catch(GraphError ex){plan.Problem="Nothing was changed. "+Refused(ex);}
            await RereadPolicies(directory);
            Status.Text=plan.Result?.Title??plan.Problem;
        });
        if(plan.Result==null && plan.Problem=="")plan.Problem=Status.Text;
        if(mfa!=plan || guide==null)return;
        if(plan.Result?.Done==true)plan.Pick=target;
        ShowScreen(guide.Included.Last());
    }

    // ---- MFA for one app ----

    async Task ChangeAppMfa(InventoryItem row,bool required)
    {
        if(graph is not {} directory || running!=null || MfaNow is not {} setup || !Guid.TryParse(row.Id,out var app))return;
        bool everywhere=setup.Active==MfaApproach.UnlessExcluded;
        string policy=everywhere?MfaSetup.Everywhere:MfaSetup.Chosen;
        string? limit=required?null:everywhere?MfaSetup.ExclusionLimit(row):null;
        string message=$"App: {row.Name}\nPolicy: “{policy}”\n\n"+(required?"Everyone who signs in to this app needs MFA from their next sign-in.":"This policy no longer asks for MFA in this app. Other apps stay the same.")+
            (limit==null?"":"\n\n"+limit)+(required && MfaVerdict.Gap(KnownPolicies!.Methods,StartsWithCode(app)) is {} gap?"\n\n"+gap:"");
        if(!Ask(required?"Require MFA for this app?":everywhere?"Exclude this app from MFA?":"Remove this app from the policy?",message,required?"Require MFA":everywhere?"Exclude this app":"Remove this app"))return;
        await Busy("Changing the policy…",async ct=>{
            string note;
            try{await directory.SetAppMfa(setup,app,required,ct);note=required?$"{row.Name} needs MFA now.":$"The policy no longer covers {row.Name}.";}
            catch(InvalidDataException ex){note=ex.Message;}
            catch(GraphError ex){note=Refused(ex);}
            await RereadPolicies(directory);
            Status.Text=note;
        });
        if(OnApps)FilterInventory();
    }

    // What the MFA line of one app says, and what its button does.
    (string Text,Tone Tone,string Button,Action Run) MfaLine(InventoryItem row)
    {
        var app=Guid.Parse(row.Id);
        void Read()=>_=ReadPolicies();
        void Details()=>OpenRequirements(true,app);
        void Guide()=>_=OpenMfaGuide();
        if(MfaFor(app) is not {} found)return("Not checked",Tone.Plain,"Check MFA",Read);
        if(found.Answer==MfaAnswer.Unknown || MfaNow is not {} setup)return(found.Chip.Text,found.Chip.Tone,"Try again",Read);
        var (text,tone)=found.Blocked(KnownPolicies!.Methods,StartsWithCode(app))!=null?("Can’t be completed",Tone.Bad):found.Chip;
        bool covered=found.Answer is MfaAnswer.Required or MfaAnswer.Partly or MfaAnswer.Possible;
        if(setup.Active==MfaApproach.UnlessExcluded)
            return setup.Policy(MfaSetup.Everywhere)!.Apps.Contains(app)?(covered?text:"Excluded",covered?tone:Tone.Warn,"Require MFA again",()=>_=ChangeAppMfa(row,true)):(text,tone,"Exclude this app",()=>_=ChangeAppMfa(row,false));
        if(setup.Active==MfaApproach.IfIncluded)
            return setup.Policy(MfaSetup.Chosen)!.Apps.Contains(app)?(text,tone,"Remove this app",()=>_=ChangeAppMfa(row,false)):(covered?text:"Not required",covered?tone:Tone.Plain,"Add this app",()=>_=ChangeAppMfa(row,true));
        if(setup.Active==MfaApproach.Own)return(text,tone,"Details",Details);
        if(setup.Ready!=null)return(text,tone,"Switch over",Guide);
        return(found.Answer==MfaAnswer.No && setup is {Active:MfaApproach.None,Defaults:false} && found.Rules.Length==0?"No MFA":text,tone,"Set up MFA",Guide);
    }
}
