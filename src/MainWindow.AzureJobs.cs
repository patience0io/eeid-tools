using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

// Sets up a job in Azure from here: sign in, give the job access, create it, test it and turn it on.
public partial class MainWindow
{
    const string NewAccount="New Automation account…",NewGroup="New resource group…";

    sealed class JobPlan
    {
        internal required AzureJob Job;
        // The guide this came from, so its answers can still be changed.
        internal GuidePlan? From;
        internal AzureName[]? Tenants,Subscriptions,Regions;
        internal AzureAccount[]? Accounts;
        internal string[]? Groups;
        internal AzureName? Tenant,Subscription;
        internal AzureAccount? Account;
        internal string? Group;
        internal string NewName="rg-eeid-automation",NewAccount="eeid-automation",Region="eastus",Problem="";
        internal JobState? State;
        internal JobApp? App;
        internal bool Looked,Created,Missing,Asked;
        internal JobRun? Run;
        internal DateTimeOffset? On;
        internal AzurePlace? Place=>Tenant==null || Subscription==null?null:new(Guid.Parse(Tenant.Id),Tenant.Name,Guid.Parse(Subscription.Id),Subscription.Name,
            Account?.Group??Group??NewName,Account?.Name??NewAccount,Account?.Region??Region);
    }

    JobPlan? jobPlan;
    // Tests put a made-up Azure here.
    internal Func<IAzureSignIn> AzureDoor {get;set;}=()=>new AzureSession();
    internal Func<Func<Guid,CancellationToken,Task<string>>,Azure> AzureFor {get;set;}=token=>new(Azure.Client,token);
    internal Func<RegistrationResult,CancellationToken,Task<bool>>? JobApproval {get;set;}
    IAzureSignIn? azureDoor;
    Azure? azure;
    (string Account,Guid Tenant)? azureUser;
    readonly Dictionary<Guid,(string Token,DateTimeOffset Expires)> azureTokens=[];
    Azure Arm()=>azure??=AzureFor(AzureToken);
    AzureJobs Jobs()=>new(Arm());

    // ---- Signing in. Tokens stay in memory and are used for Azure only ----

    async Task<string> AzureToken(Guid tenant,CancellationToken ct)
    {
        if(azureTokens.TryGetValue(tenant,out var known) && known.Expires>DateTimeOffset.UtcNow.AddMinutes(5))return known.Token;
        azureDoor??=AzureDoor();
        try{known=await azureDoor.Token(tenant,ct);}
        catch(AzureBrowserNeeded)
        {
            await AzureInBrowser(tenant,ct);
            known=await azureDoor.Token(tenant,ct);
        }
        azureTokens[tenant]=known;
        return known.Token;
    }

    async Task<(string Account,Guid Tenant)> AzureInBrowser(Guid? tenant,CancellationToken ct)
    {
        Browse("Sign in to Azure in your browser","Use the account that manages your Azure subscription. It can be a different one from the account you use here.","Cancel sign-in");
        try{return await (azureDoor??=AzureDoor()).SignIn(tenant,ct);}
        finally{OnBrowser(null);}
    }

    void LeaveAzure()
    {
        azureDoor?.Dispose();
        azureDoor=null;
        azureUser=null;
        azureTokens.Clear();
    }

    // Problems are shown on the page, with what to do. Returns false when something stopped it.
    async Task<bool> JobBusy(string message,Func<CancellationToken,Task> action,Action<string> tell,string? detail=null)
    {
        bool done=false;
        tell("");
        await Busy(message,async ct=>{
            try{await action(ct);done=true;Status.Text="";}
            catch(AzureModuleMissing) when(jobPlan!=null){jobPlan.Missing=true;Status.Text="";}
            catch(AzureModuleMissing){tell("This needs Microsoft’s Azure sign-in module. In PowerShell, run: Install-Module Az.Accounts -Scope CurrentUser");Status.Text="";}
            catch(Exception error) when(error is AzureError or InvalidDataException or AzureBrowserNeeded){tell(error.Message);Status.Text="";}
            catch(GraphError error){tell(error.Status is 401 or 403?"Entra didn’t allow this. You need the Cloud Application Administrator role in the external tenant, and this app needs Application.ReadWrite.All.":
                "Entra didn’t accept the request."+error.Reason);Status.Text="";}
            catch(HttpRequestException){tell("No connection. Check your network, then try again.");Status.Text="";}
        },detail,stopped:"Stopped. Parts that were finished stay, and you can go on from here.");
        return done;
    }

    async Task<bool> JobWork(string message,Func<JobPlan,CancellationToken,Task> action,string? detail=null)
    {
        if(jobPlan is not {} plan || running!=null)return false;
        bool done=await JobBusy(message,ct=>action(plan,ct),text=>plan.Problem=text,detail);
        if(jobPlan!=plan)return false;
        DrawScreen();
        return done;
    }

    // ---- The guide ----

    internal void OpenJob(AzureJob job,GuidePlan? from=null,Action<JobPlanStart>? start=null)
    {
        var plan=jobPlan=new(){Job=job,From=from};
        var begin=new JobPlanStart();
        start?.Invoke(begin);
        if(begin.Place is {} place)
        {
            plan.Tenant=new(place.Tenant.ToString(),place.TenantName);
            plan.Subscription=new(place.Subscription.ToString(),place.SubscriptionName);
            plan.Account=new(place.Account,place.Group,place.Region);
            (plan.App,plan.State,plan.Created,plan.Looked)=(begin.App,begin.State,true,true);
        }
        GuideScreen[] screens=[
            new("Azure","Where should it run?","The job runs in your workforce tenant’s Azure, not in this external tenant.",DrawJobPlace){Needs=JobPlaceNeeds,Leave=LookAtJob,Enter=()=>{if(azureUser!=null && plan.Tenants==null && plan.Place==null)_=SignInAzure();},
                Move=()=>new("Continue   →",null,from==null?"":"Change the setup",()=>{jobPlan=null;OpenGuide(from!);})},
            new("Access","Give the job its own access","The job signs in with its own app registration. An administrator approves everything it needs once.",DrawJobAccess){Enter=()=>_=ReadJobAccess(),Needs=JobAccessNeeds},
            new("Create","Create it in Azure","Nothing runs yet. The job is created as a draft.",DrawJobParts){Needs=()=>graph==null?"Connect a tenant to continue":plan.State==null?"Check Azure first":null,
                Move=()=>JobPartsLeft().Length==0?new("Continue   →"):new("Create in Azure   →",()=>_=CreateJob())},
            new("Test","Run a test","Azure runs the draft and counts. A test never changes anything.",DrawJobTest){
                Move=()=>plan.Run is {Status:"Completed"}?new("Continue   →"):new(plan.Run==null?"Run the test   →":"Run it again   →",()=>_=TestJob())},
            new("Turn on","Turn it on","",DrawJobOn){Needs=()=>plan.On==null && plan.App?.Waiting(job.All).Length>0?"Approve its access first, on the Access step":null,
                Move=()=>plan.On!=null?new("Finish"):new("Turn it on   →",()=>_=TurnJobOn())}
        ];
        var guide=new GuidePlan(from?.Area??"Tenant automation","Set up the job in Azure",screens){
            Need=()=>new("Set up an Azure job",["Application.Read.All"],["Application.ReadWrite.All"]){Inline=true},
            Closed=()=>{jobPlan=null;from?.Closed();},
            // The job belongs to one tenant.
            TenantChanged=cleared=>{if(cleared)Back(this,new());}};
        if(begin.Place!=null)guide.Current=screens[plan.App?.Waiting(job.All).Length==0 && JobPartsLeft().Length==0?3:1];
        OpenGuide(guide);
    }

    internal sealed class JobPlanStart
    {
        internal AzurePlace? Place;
        internal JobApp? App;
        internal JobState? State;
    }

    // Both tenants, on every page. It is easy to mix them up.
    void JobTenants(StackPanel body)
    {
        var row=new WrapPanel{Margin=new Thickness(0,0,0,14)};
        void Add(string label,string value,Tone tone)
        {
            row.Children.Add(new TextBlock{Text=label,Foreground=Muted,FontSize=13,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(row.Children.Count==0?0:16,0,8,0)});
            row.Children.Add(Chips.Make(value,tone));
        }
        if(jobPlan?.Place is {} place)Add("Runs in",$"{place.TenantName} · {place.SubscriptionName}",Tone.Plain);
        Add("Works on",graph?.Tenant.Name??jobPlan!.Job.TenantName,Tone.Good);
        body.Children.Add(row);
        JobProblem(body);
    }

    void JobProblem(StackPanel body)
    {
        if(jobPlan is not {Problem:{Length:>0} text})return;
        Tip(body,text,true);
        ((Border)body.Children[^1]).Margin=new Thickness(0,0,0,14);
    }

    // ---- 1. Azure ----

    static Dictionary<string,AzureName> Labels(AzureName[] items)=>items.ToDictionary(i=>items.Count(o=>o.Name==i.Name)>1?$"{i.Name} · {i.Id[..8]}":i.Name);

    void DrawJobPlace(StackPanel body)
    {
        var plan=jobPlan!;
        if(plan.Missing)
        {
            JobProblem(body);
            Heading(body,"One thing to install first",0);
            Words(body,"The app signs in to Azure with Microsoft’s own PowerShell module, Az.Accounts. It isn’t on this computer yet, or it is an old version.");
            Words(body,"It is installed from the PowerShell Gallery for your Windows account only. No administrator rights are needed.");
            Action(Actions(body,6),"Install it and sign in",()=>_=InstallAzure(),quiet:false);
            return;
        }
        if(azureUser is not {} user)
        {
            JobProblem(body);
            Words(body,"Your browser opens Microsoft’s sign-in page. This app keeps the sign-in in memory and forgets it when you close the app. Your sign-in to the external tenant stays as it is.");
            Action(Actions(body,6),"Sign in to Azure   ↗",()=>_=SignInAzure(),quiet:false);
            return;
        }
        JobTenants(body);
        var account=FileSummary(user.Account,"Signed in to Azure","\uE77B");
        account.Margin=new Thickness(0,0,0,16);
        var other=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0)};
        Action(other,"Use another account",()=>{LeaveAzure();ForgetPlace(plan);DrawScreen();}).Margin=default;
        DockPanel.SetDock(other,Dock.Right);
        ((DockPanel)account.Child).Children.Insert(0,other);
        body.Children.Add(account);
        void Changed(){(plan.State,plan.Looked,plan.Created,plan.Run,plan.Problem)=(null,false,false,null,"");}
        if(plan.Tenants is {Length:>1} tenants)
        {
            var labels=Labels(tenants);
            Row(body,"Azure tenant","",Pick("Azure tenant",labels.Keys,labels.FirstOrDefault(l=>l.Value==plan.Tenant).Key,text=>{Changed();plan.Tenant=labels[text];_=LoadSubscriptions(null);}));
        }
        if(plan.Subscriptions is {Length:0})
        {
            Tip(body,$"{plan.Tenant?.Name??"This tenant"} has no subscription this account can use. Choose another tenant or account, or ask for the Contributor role on a subscription.",true);
            return;
        }
        if(plan.Subscriptions!=null)
        {
            var labels=Labels(plan.Subscriptions);
            Row(body,"Subscription","It pays for the job",Pick("Subscription",labels.Keys,labels.FirstOrDefault(l=>l.Value==plan.Subscription).Key,text=>{Changed();plan.Subscription=labels[text];_=LoadPlaces(null);}));
        }
        if(plan.Accounts!=null)
        {
            var accounts=plan.Accounts.ToDictionary(a=>$"{a.Name} · {a.Group} · {a.Region}");
            Row(body,"Automation account","Anyone who can edit the account can use the job’s access",Pick("Automation account",accounts.Keys.Prepend(NewAccount),accounts.FirstOrDefault(a=>a.Value==plan.Account).Key??NewAccount,
                text=>{Changed();plan.Account=accounts.GetValueOrDefault(text);}));
            if(plan.Account==null)
            {
                Row(body,"Name of the new account","",Input("Name of the new account",plan.NewAccount,text=>{Changed();plan.NewAccount=text;}));
                Row(body,"Resource group","",Pick("Resource group",plan.Groups!.Prepend(NewGroup),plan.Group??NewGroup,text=>{Changed();plan.Group=text==NewGroup?null:text;}));
                if(plan.Group==null)Row(body,"Name of the new group","",Input("Name of the new group",plan.NewName,text=>{Changed();plan.NewName=text;}));
                var regions=plan.Regions!.ToDictionary(r=>r.Name);
                Row(body,"Region","",Pick("Region",regions.Keys,regions.FirstOrDefault(r=>r.Value.Id==plan.Region).Key,text=>{Changed();plan.Region=regions[text].Id;}));
            }
        }
    }

    static void ForgetPlace(JobPlan plan)
    {
        (plan.Tenants,plan.Subscriptions,plan.Accounts,plan.Groups,plan.Tenant,plan.Subscription,plan.Account,plan.Group)=(null,null,null,null,null,null,null,null);
        (plan.State,plan.Looked,plan.Created,plan.Run,plan.Problem)=(null,false,false,null,"");
    }

    string? JobPlaceNeeds()=>jobPlan is not {} plan?"":azureUser==null?"Sign in to Azure":graph==null?"Connect a tenant to continue":plan.Place is not {} place?"Choose a subscription":plan.Accounts==null?"Choose a subscription":place.Issue(plan.Job.Tenant);

    async Task InstallAzure()
    {
        if(await JobWork("Installing Microsoft’s Azure module…",async (plan,ct)=>{await (azureDoor??=AzureDoor()).Install(ct);plan.Missing=false;},"About 30 MB from the PowerShell Gallery."))await SignInAzure();
    }

    async Task SignInAzure()
    {
        AzurePlace? last=graph is {} connected?display.Azure.GetValueOrDefault(connected.Tenant.Id):null;
        if(await JobWork(azureUser==null?"Signing in to Azure…":"Reading your Azure tenants…",async (plan,ct)=>{
            azureUser??=await AzureInBrowser(null,ct);
            // The external tenant can show up here too. It never runs the job.
            plan.Tenants=[..(await Arm().Tenants(azureUser.Value.Tenant,ct)).Where(t=>t.Id!=plan.Job.Tenant.ToString())];
            plan.Tenant=plan.Tenants.FirstOrDefault(t=>t.Id==last?.Tenant.ToString())??plan.Tenants.FirstOrDefault(t=>t.Id==azureUser.Value.Tenant.ToString())??plan.Tenants.FirstOrDefault();
        }))await LoadSubscriptions(last);
    }

    async Task LoadSubscriptions(AzurePlace? last)
    {
        if(jobPlan?.Tenant is not {} tenant)return;
        if(await JobWork("Reading your subscriptions…",async (plan,ct)=>{
            (plan.Subscriptions,plan.Subscription,plan.Accounts,plan.Account,plan.Group)=(null,null,null,null,null);
            plan.Subscriptions=await Arm().Subscriptions(Guid.Parse(tenant.Id),ct);
            plan.Subscription=plan.Subscriptions.FirstOrDefault(s=>s.Id==last?.Subscription.ToString())??(plan.Subscriptions.Length==1?plan.Subscriptions[0]:null);
        }) && jobPlan?.Subscription!=null)await LoadPlaces(last);
    }

    Task LoadPlaces(AzurePlace? last)=>JobWork("Reading your Automation accounts…",async (plan,ct)=>{
        if(plan.Tenant is not {} tenant || plan.Subscription is not {} chosen)return;
        (plan.Accounts,plan.Account,plan.Group)=(null,null,null);
        Guid host=Guid.Parse(tenant.Id),subscription=Guid.Parse(chosen.Id);
        // These three don't depend on each other.
        var regions=Arm().Automation(host,subscription,ct);
        var groups=Arm().ResourceGroups(host,subscription,ct);
        var accounts=await Arm().Accounts(host,subscription,ct);
        (plan.Regions,plan.Groups)=((await regions).Regions,await groups);
        if(!plan.Regions.Any(r=>r.Id==plan.Region))plan.Region=plan.Regions.FirstOrDefault()?.Id??"";
        // A group with this name is used again.
        if(plan.Groups.FirstOrDefault(g=>g.Equals(plan.NewName,StringComparison.OrdinalIgnoreCase)) is {} same)plan.Group=same;
        plan.Account=accounts.FirstOrDefault(a=>last!=null && a.Name==last.Account && a.Group.Equals(last.Group,StringComparison.OrdinalIgnoreCase));
        plan.Accounts=accounts;
    });

    // Reads what is there and what the person's role allows, before anything is created.
    async Task<bool> LookAtJob()
    {
        if(jobPlan is {Looked:true,State:not null})return true;
        return await JobWork("Checking Azure…",async (plan,ct)=>{
            var place=plan.Place!;
            var state=await Jobs().Look(place,plan.Job,ct);
            if(state.Book is {Ours:false})throw new InvalidDataException($"A runbook named {plan.Job.Name} exists in this account and wasn’t made for this tenant. Choose another account.");
            const string automation="Microsoft.Automation/automationAccounts/";
            string[] wanted=[..state.Ready?[]:new[]{"Microsoft.Automation/register/action"},..state.Group?[]:new[]{"Microsoft.Resources/subscriptions/resourceGroups/write"},
                automation+"write",automation+"runtimeEnvironments/write",automation+"runbooks/write",automation+"certificates/write",automation+"schedules/write",automation+"jobSchedules/write"];
            string scope=state.Group && state.Ready?place.GroupPath:"/subscriptions/"+place.Subscription;
            if(await Arm().Lacks(place.Tenant,scope,state.Account?wanted.Where(w=>w!=automation+"write").ToArray():wanted,ct) is {Length:>0})
                throw new InvalidDataException(state.Account?$"Your Azure role can’t create a job in {place.Account}. Ask for Automation Contributor on it. If you activate roles when you need them, do that now and continue.":
                    $"Your Azure role can’t create this in {(state.Group?place.Group:place.SubscriptionName)}. Ask for Contributor on it. If you activate roles when you need them, do that now and continue.");
            (plan.State,plan.Looked)=(state,true);
        });
    }

    // ---- 2. Access ----

    static string Means(string permission)=>permission switch
    {
        "User.Read.All"=>"Read people’s profiles","GroupMember.Read.All"=>"Read who is in each group","Application.Read.All"=>"Check that a custom attribute exists",
        Graph.MfaScope=>"See which MFA methods people set up","GroupMember.ReadWrite.All"=>"Add and remove group members","User.ReadUpdate.All"=>"Change people’s profiles",_=>permission
    };

    async Task ReadJobAccess()
    {
        if(graph is not {} directory || jobPlan is not {App:null} || directory.Missing(["Application.Read.All"]).Length>0)return;
        await JobWork("Checking the job’s access…",async (plan,ct)=>plan.App=await directory.FindJobApp(plan.Job.Name,ct));
    }

    void DrawJobAccess(StackPanel body)
    {
        var plan=jobPlan!;
        JobTenants(body);
        if(plan.App is {} app)body.Children.Add(FileSummary(app.Name,"Client ID "+app.Client,"\uE73E"));
        else Words(body,$"The app creates an app registration in {graph?.Tenant.Name} that only this job uses. It has no password.",top:0);
        Heading(body,"What the job may do");
        Permissions(body,plan.Job.All);
        Words(body,plan.Job.Smart?"It could change any security group that isn’t used for administrator roles. It only touches the groups in its rule.":"It could change any profile in the tenant. It only changes display names that are “unknown”.",top:4);
        if(plan.App?.Waiting(plan.Job.All).Length==0){Words(body,"Everything is approved. The job changes nothing until you turn it on.",top:4);return;}
        Words(body,"A Global Administrator or Privileged Role Administrator of the external tenant has to approve this on Microsoft’s page.",top:4);
        var row=Actions(body,2);
        Action(row,plan.App==null?"Create and approve   ↗":"Approve on Microsoft’s page   ↗",()=>_=ApproveJob(),quiet:false).IsEnabled=graph!=null;
        Action(row,plan.App==null?"Create and copy a link for an administrator":"Copy a link for an administrator",()=>_=CopyApproval()).IsEnabled=graph!=null;
        if(plan.Asked)Action(row,"Check again",()=>_=CheckApproval());
    }

    void Permissions(StackPanel body,string[] permissions)
    {
        foreach(var permission in permissions)
        {
            bool ok=jobPlan!.App?.Waiting([permission]).Length==0;
            Row(body,Means(permission),permission,Chips.Make(ok?"Approved":"Not approved yet",ok?Tone.Good:Tone.Plain),ok?true:null);
        }
    }

    string? JobAccessNeeds()=>jobPlan?.App is not {} app?"Create and approve its access":app.Waiting(jobPlan.Job.All) is {Length:>0}?"An administrator has to approve it":null;

    // Creates the app registration if needed, with everything the job will ask for.
    async Task<JobApp> PrepareJobApp(JobPlan plan,Graph directory,CancellationToken ct)
    {
        string[] all=plan.Job.All;
        plan.App??=await directory.FindJobApp(plan.Job.Name,ct);
        if(plan.App==null)
        {
            Status.Text="Creating the app registration…";
            plan.App=await directory.CreateJobApp(plan.Job.Name,plan.Job.Title,all,ct);
            // Microsoft's page doesn't know a new app right away.
            await Task.Delay(TimeSpan.FromSeconds(Eeid.Graph.JobPace*5),ct);
        }
        else if(plan.App.Waiting(all).Except(plan.App.Asked,StringComparer.OrdinalIgnoreCase).Any())await directory.AskForJob(plan.App,plan.Job.Name,all,ct);
        plan.Asked=true;
        return plan.App=await directory.JobAppFor(plan.App.Client,plan.Job.Name,ct)??throw new InvalidDataException("The app registration is gone. Create it again.");
    }

    // Microsoft's own page asks for the approval. This app can't approve anything by itself.
    async Task ApproveJob()
    {
        if(graph is not {} directory || !await AskAccess(guide!.Need()))return;
        await JobWork("Preparing the job’s access…",async (plan,ct)=>{
            var app=await PrepareJobApp(plan,directory,ct);
            string[] all=plan.Job.All;
            bool approved=true;
            if(app.Waiting(all).Length>0)
            {
                var result=new RegistrationResult(directory.Tenant.Id,app.Client);
                Browse("Approve the job in your browser","Sign in as an administrator of the external tenant. Microsoft lists what the job may do.");
                try{approved=JobApproval!=null?await JobApproval(result,ct):await result.Prompt([".default"],page=>{OnBrowser(page);Eeid.Graph.OpenPage(page);},ct,"Done. Return to the app.");}
                finally{OnBrowser(null);}
            }
            // Entra needs a moment before the approval shows.
            for(int i=0;i<6;i++)
            {
                plan.App=await directory.JobAppFor(app.Client,plan.Job.Name,ct)??plan.App;
                if(!approved || plan.App!.Waiting(all).Length==0)break;
                await Task.Delay(TimeSpan.FromSeconds(Eeid.Graph.JobPace),ct);
            }
            plan.Asked=plan.App!.Waiting(all).Length>0;
            if(plan.Asked)throw new InvalidDataException(approved?"Entra hasn’t confirmed the approval yet. Choose Check again in a minute.":"The approval wasn’t given. Try again, or copy a link for an administrator.");
        });
    }

    async Task CopyApproval()
    {
        if(graph is not {} directory || !await AskAccess(guide!.Need()))return;
        if(!await JobWork("Preparing the link…",(plan,ct)=>PrepareJobApp(plan,directory,ct)) || jobPlan?.App is not {} app)return;
        CopyText(app.EntraPage,"Link copied. An administrator opens it and chooses Grant admin consent. Then choose Check again.");
    }

    Task CheckApproval()=>JobWork("Checking the approval…",async (plan,ct)=>plan.App=await graph!.JobAppFor(plan.App!.Client,plan.Job.Name,ct)??plan.App);

    // ---- 3. Create ----

    JobPart[] JobPartsLeft()=>JobPartsAll().Where(p=>p.New).ToArray();

    JobPart[] JobPartsAll()
    {
        if(jobPlan is not {State:{} state,App:{} app,Place:{} place} plan || graph is not {} directory)return [];
        var parts=Jobs().Parts(place,plan.Job,state,app,(upload,ct)=>directory.RenewJobKey(app,plan.Job.Name,upload,ct));
        // The draft is uploaded once per visit. A job that is only continued keeps what it has.
        return [..parts.Select((p,i)=>i==parts.Length-1 && (plan.Created || plan.Job.Script==null)?p with{Name="The job",New=false}:p)];
    }

    void DrawJobParts(StackPanel body)
    {
        var plan=jobPlan!;
        JobTenants(body);
        bool left=JobPartsLeft().Length>0;
        if(plan.State?.Book is {} && left && plan.Job.Script!=null)Tip(body,"This job already exists and was made here. The new version is added as a draft. The old one keeps running until you turn the new one on.");
        foreach(var part in JobPartsAll())Row(body,part.Name,part.Detail,Chips.Make(part.New?"New":"Ready",part.New?Tone.Plain:Tone.Good),part.New?null:true);
        if(left)Rich(body,"Azure includes 500 job minutes a month for free. "+(plan.Job.Hourly?"Running every hour is about 720 runs a month, so expect to pay for part of it.":"Running every day normally stays below that.")+" [See the prices](https://azure.microsoft.com/pricing/details/automation/)",muted:true,top:6);
        else Words(body,"Everything is in place. The job hasn’t run yet.",top:6);
    }

    async Task CreateJob()
    {
        if(jobPlan is not {Place:{} place} plan || graph is not {} directory || running!=null)return;
        var parts=JobPartsLeft();
        if(!Confirm(directory.Tenant,"Create this job in Azure?","Create",$"{plan.Job.Title}\n\nAzure tenant   {place.TenantName}\nSubscription   {place.SubscriptionName}\nResource group   {place.Group}\nAutomation account   {place.Account}\n\n"+
            (parts.Length==1?"1 part is new.":$"{parts.Length} parts are new.")+" Nothing runs until you test it."))return;
        bool done=await JobWork("Creating the job in Azure…",async (_,ct)=>{
            ReadSteps("Creating the job in Azure",[..parts.Select(p=>p.Name)]);
            try
            {
                for(int i=0;i<parts.Length;i++)
                {
                    ReadStep(i);
                    ct.ThrowIfCancellationRequested();
                    await parts[i].Run(ct);
                }
                plan.Created=true;
            }
            finally
            {
                // Whatever happened, show what is there now.
                try
                {
                    plan.App=await directory.JobAppFor(plan.App!.Client,plan.Job.Name,CancellationToken.None)??plan.App;
                    plan.State=await Jobs().Look(place,plan.Job,CancellationToken.None);
                }
                catch(Exception error) when(error is AzureError or GraphError or HttpRequestException or InvalidDataException){ /* The first problem is the one to show. */ }
            }
        },"Installing the Graph module takes a few minutes.");
        if(jobPlan!=plan)return;
        if(plan.State?.Account==true){display.Azure[directory.Tenant.Id]=place;display.Save();}
        if(done && guide?.Current.Name=="Create" && JobPartsLeft().Length==0)ShowScreen(guide.After(guide.Current)!);
    }

    // ---- 4. Test ----

    static string Number(int? count)=>count is {} n?n.ToString("N0"):"–";

    void DrawJobTest(StackPanel body)
    {
        var plan=jobPlan!;
        JobTenants(body);
        if(plan.Run is not {} run)
        {
            Words(body,"The job signs in to the external tenant, reads everyone and counts who would change. This usually takes two to five minutes, most of it waiting for Azure to start.");
            if(plan.Job.Expected!=null)Words(body,"The numbers are then shown next to the ones from this app.");
            return;
        }
        bool good=run.Status=="Completed" && run.Counts.Length>0;
        if(good)
        {
            bool compare=plan.Job.Expected!=null;
            List<(string,string,string)> rows=[];
            bool same=true;
            foreach(var count in run.Counts)
            {
                var app=plan.Job.Expected?.FirstOrDefault(e=>e.Id.Equals(count.Id,StringComparison.OrdinalIgnoreCase));
                if(compare && (app==null || app.Add!=count.Add || app.Remove!=count.Remove))same=false;
                string Say(JobCount? c)=>c==null?"–":plan.Job.Smart?$"{Number(c.Add)} to add, {Number(c.Remove)} to remove":$"{Number(c.Add)} to name";
                rows.Add((count.Name,Say(count),compare?Say(app):""));
            }
            body.Children.Add(FileSummary("The test worked",!compare?"Nothing was changed.":same?"Azure and this app found the same numbers. Nothing was changed.":"Nothing was changed.","\uE73E"));
            Heading(body,"What a run would change");
            ColumnPreview(body,rows,plan.Job.Smart?"Group":"What","Test in Azure",compare?"In this app":"");
            if(!same)Tip(body,"The numbers differ. That is normal when people changed since you looked at them here. If the difference surprises you, go back and preview again before you turn the job on.",true);
        }
        else if(run.Status=="Completed")Tip(body,"The test finished, but Azure didn’t return any numbers. Open the job in Azure to see its output.",true);
        else
        {
            Tip(body,"The test didn’t finish. "+Advice(run.Problem),true);
        }
        if(run.Notes.Length>0 || run.Problem!="")body.Children.Add(new Border{Height=10});
        if(!good && run.Problem!="")Fold(body,"azure.problem","What Azure says","",into=>into.Children.Add(CodeLine(run.Problem.Length>2000?run.Problem[..2000]+"…":run.Problem)));
        if(run.Notes.Length>0)Fold(body,"azure.notes","Notes from the job",run.Notes.Length==1?"1 note":$"{run.Notes.Length} notes",into=>{foreach(var note in run.Notes.Take(20))Words(into,note);});
        OpenJobPage(body,plan);
    }

    void OpenJobPage(StackPanel body,JobPlan plan)
    {
        if(plan.Place is not {} place)return;
        Action(Actions(body,8),"Open in Azure   ↗",()=>OpenWeb(place.Page(plan.Job.Name)));
        Rich(body,"It runs on PowerShell 7.4. Azure’s older view [labels it 5.1](https://learn.microsoft.com/azure/automation/runtime-environment-overview#limitations).",muted:true);
    }

    internal static string Advice(string problem)=>
        problem.Contains("AADSTS700027") || problem.Contains("AADSTS7000229") || problem.Contains("AADSTS700016") || problem.Contains("AADSTS7000215")?"Entra doesn’t know the job’s new sign-in everywhere yet. Wait five minutes, then run it again.":
        problem.Contains("Authorization_RequestDenied") || problem.Contains("Forbidden",StringComparison.OrdinalIgnoreCase) || problem.Contains("Insufficient privileges")?"The approval hasn’t reached every part of Entra yet. Wait five minutes, then run it again.":
        problem.Contains("members would be removed")?"More people would be removed than your limit allows. Go back and raise the limit, or approve it with the text in the message.":
        problem.Contains("people would be added")?"More people would be added than one run may add.":
        problem.Contains("group would be emptied")?"Nobody matches the rule, so the group would be emptied. Check the attribute.":"See what Azure says, then run it again.";

    async Task TestJob()
    {
        if(jobPlan is not {Place:{} place,App:{} app} plan)return;
        await JobWork("Testing the job…",async (_,ct)=>{
            plan.Run=null;
            plan.Run=await Jobs().Test(place,plan.Job,app.Client,text=>Status.Text=text,ct);
            if(plan.Run is {Status:"Completed",Counts.Length:0})plan.Run=plan.Run with{Status="Completed without numbers"};
        },"Azure needs a few minutes to start it. Nothing is changed.");
    }

    // ---- 5. Turn on ----

    void DrawJobOn(StackPanel body)
    {
        var plan=jobPlan!;
        JobTenants(body);
        if(plan.On is {} first)
        {
            body.Children.Add(FileSummary("The job is on",$"{plan.Job.Title}, {plan.Job.Often}. Next run about {first.ToLocalTime():t}.","\uE73E"));
            Heading(body,"From now on");
            Words(body,plan.Job.Smart?"Change people’s attributes, not the group. The next run undoes changes made by hand.":"New customers get their name at the next run.");
            Rich(body,"Azure can [email you when a run fails](https://learn.microsoft.com/azure/automation/automation-alert-metric). Set that up once for the account.",muted:true);
            Words(body,"To pause the job or renew its certificate, open Tenant automation. The certificate ends after one year.");
            OpenJobPage(body,plan);
            return;
        }
        Heading(body,"What happens next",0);
        Words(body,$"It runs {plan.Job.Often}. The first run starts about 15 minutes after you turn it on.");
        Words(body,plan.Job.Smart?"Each run adds people who match and removes people who don’t, up to your limit.":"Each run names the people who are called “unknown” and changes nothing else.");
    }

    async Task TurnJobOn()
    {
        if(jobPlan is not {Place:{} place,App:{} app} plan || graph is not {} directory || running!=null)return;
        if(!Confirm(directory.Tenant,"Turn this job on?","Turn it on",$"{plan.Job.Title}\nRuns {plan.Job.Often} in {place.TenantName}.",
            [plan.Job.Smart?"The job adds and removes group members by itself.":"The job changes display names by itself.","The numbers from the test are what I expect."]))return;
        if(!await JobWork("Turning the job on…",async (_,ct)=>{
            ReadSteps("Turning the job on","Publish the job","Set the schedule","Connect them");
            plan.On=await Jobs().TurnOn(place,plan.Job,app.Client,step=>ReadStep(step),ct);
        }))return;
        azureJobs=null;
    }
}
