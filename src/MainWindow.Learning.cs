using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// Saved answers, live checks and the test sign-in behind the New tenant wizard.
public partial class MainWindow
{
    readonly LearningStore learning;
    LabEvidence? evidence;
    string? labMessage;
    bool browsingGuides;
    // The wizard sent the person to another page, so the menu offers the way back.
    bool wizardAway;

    // Without a connection, the wizard keeps showing the tenant it was used for last.
    Guid LearningTenant=>graph?.Tenant.Id??learning.Last;
    // Answers given before connecting are offered to a tenant once.
    bool Offered=>graph!=null && learning.Plans.TryGetValue(Guid.Empty,out var draft) && draft.Begun &&
        learning.Plans.GetValueOrDefault(graph.Tenant.Id)?.Asked!=true;
    LearningPlan Plan=>learning.For(Offered?Guid.Empty:LearningTenant);
    Inventory? Live=>!refreshNeeded && graph!=null && inventory?.Tenant.Id==graph.Tenant.Id?inventory:null;
    LearningReview ReviewLab()=>LearningReview.Assess(Plan,LearningTenant,Live,evidence);

    void RestoreLearning()
    {
        evidence=null;
        labMessage=null;
        testAppSaved=false;
        flowSaved=null;
        DrawStart();
    }

    void SaveLearning()
    {
        if(graph!=null && !Offered && Plan.Begun)learning.Last=graph.Tenant.Id;
        learning.Save();
    }

    // Keeps the last live result, so a finished step stays finished after disconnecting.
    void SyncChecks()
    {
        if(Live==null || Offered)return;
        var review=ReviewLab();
        if(flowSaved is {} made && review.FlowIssue!=null &&
            Live.In(Graph.Flows).Where(f=>f.Name.Trim()==made).ToArray() is [var created] && Guid.TryParse(created.Id,out var flow))
        {
            flowSaved=null;
            Plan.Select(flow);
            review=ReviewLab();
        }
        if(review.FlowIssue==null && Plan.App==Guid.Empty && Matching(review) is [var only])
        {
            Plan.Select(Plan.Flow,Guid.Parse(only.Id));
            review=ReviewLab();
        }
        Plan.FlowChecked=review.FlowIssue==null;
        Plan.AppChecked=review.Ready;
    }

    // Apps linked to the chosen flow that are safe to use for the test.
    InventoryItem[] Matching(LearningReview review)=>review.Flow?.Related.Where(app=>app.Area==Graph.Apps && Guid.TryParse(app.Id,out var id) &&
        LearningReview.Assess(new(){Managed=Plan.Managed,Password=Plan.Password,Flow=Plan.Flow,App=id},LearningTenant,Live,null).Ready).ToArray()??[];

    void DrawStart()
    {
        // Without a connection, a finished tenant makes room for a new one.
        bool begun=Plan.Begun && (graph!=null || Plan.TestedAt==null);
        int step=Math.Min(FirstOpen(),LearningPlan.LastStep);
        string resume=$"Continue at step {step+1} of {WizardSteps.Length}: {WizardSteps[step]}. Your answers are saved.";
        System.Windows.Automation.AutomationProperties.SetHelpText(TenantWizard,begun?resume:"Plan, create and protect an external tenant, then sign in as a test customer.");
        System.Windows.Automation.AutomationProperties.SetHelpText(StartFresh,begun && graph==null?resume:"Follow a wizard from the first decisions to a test sign-in.");
        ExistingRoles.Visibility=browsingGuides?Visibility.Collapsed:Visibility.Visible;
        GuideShelf.Visibility=browsingGuides?Visibility.Visible:Visibility.Collapsed;
        StartOver.Visibility=browsingGuides && begun?Visibility.Visible:Visibility.Collapsed;
        NavGuides.Visibility=wizardAway?Visibility.Collapsed:Visibility.Visible;
        ResumeLearning.Visibility=wizardAway?Visibility.Visible:Visibility.Collapsed;
        WelcomeTitle.Text=browsingGuides?"Guides":"Welcome";
        WelcomeNote.Text=browsingGuides?"Step-by-step help for the setup that happens outside this app.":
            "Manage customers, groups and sign-in for a Microsoft Entra external tenant.";
    }

    void ConfirmStartOver(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        int done=Enumerable.Range(0,LearningPlan.LastStep).Count(StepDone);
        if(ShowNotice("Start the wizard over?",
            $"This clears your answers and confirmed steps {(Offered || LearningTenant==Guid.Empty?"in the plan you made without a tenant":"for "+(graph?.Tenant.Name??LearningTenant.ToString()))}.\n\n"+
            $"{done} of {WizardSteps.Length} steps are done.\n\n"+
            "Your connections and other tenants’ progress stay. Nothing changes in Entra.","Start over"))
            RestartGuides();
    }

    internal void RestartGuides()
    {
        // Without a connection the last tenant and the offline plan share one place in the wizard.
        if(Offered || graph==null){learning.Plans.Remove(Guid.Empty);if(graph==null)learning.Plans.Remove(learning.Last);learning.Last=Guid.Empty;}
        else learning.Plans[LearningTenant]=new(){Asked=true};
        wizardAway=false;
        RestoreLearning();
        SaveLearning();
        if(guide is {Rail:true} plan)ShowScreen(plan.Included[0]);
        else HomeScroll.ScrollToTop();
        Status.Text=learning.Unavailable?"The wizard starts from the beginning. Saved progress couldn’t be changed on this device.":"The wizard starts from the beginning.";
    }

    void UseOfflineAnswers()
    {
        if(graph==null || !learning.Plans.Remove(Guid.Empty,out var draft))return;
        draft.Asked=true;
        draft.Created=true;
        learning.Plans[graph.Tenant.Id]=draft;
        AfterOffer("Your answers are now saved for "+graph.Tenant.Name+".");
    }

    // The offline answers stay available for another tenant.
    void KeepAnswersSeparate()
    {
        if(graph==null)return;
        learning.For(graph.Tenant.Id).Asked=true;
        AfterOffer("Your answers were kept for another tenant.");
    }

    void AfterOffer(string message)
    {
        evidence=null;
        SaveLearning();
        SyncChecks();
        ShowScreen(guide!.Included[FirstOpen()]);
        Status.Text=message;
    }

    void ConnectLab(bool setup)
    {
        SetRegistration(false);
        if(!setup){ShowConnection(0);return;}
        SetPermissions(permissionTasks,false);
        SetPermissions(permissionTasks.Where(box=>((PermissionTask)box.Content).Name is
            "Verify a lab account" or "Inspect applications" or "Inspect flows and event listeners" ||
            allowFlow && ((PermissionTask)box.Content).Name=="Create, import or assign user flows"),true);
        BeginSetup(StartFresh,new());
    }

    void SelectLabTarget(Guid flow,Guid client=default)
    {
        Plan.Select(flow,client);
        evidence=null;
        labMessage=null;
        SyncChecks();
        SaveLearning();
        DrawScreen();
    }

    async void RefreshGuide()
    {
        if(graph==null || running!=null)return;
        evidence=null;
        labMessage=null;
        refreshNeeded=true;
        await Busy("Checking the connected tenant…",ReadInventory);
        SyncChecks();
        SaveLearning();
        DrawScreen();
    }

    async void RunLab()
    {
        if(graph==null || running!=null || Live==null || !ReviewLab().Ready)return;
        var previous=evidence;
        evidence=null;
        labMessage="The sign-in didn’t finish. Check that the test app has admin consent, that the sign-in method is turned on in Entra, and that you used a test customer.";
        await Busy("Checking the app and flow again…",async ct=>{
            try
            {
                var fresh=await graph.Discover(_=>{},ct,helpDesk:true,labOnly:true);
                ct.ThrowIfCancellationRequested();
                var preflight=LearningReview.Assess(Plan,LearningTenant,fresh,null);
                if(!preflight.Ready)
                {
                    refreshNeeded=true;
                    labMessage=preflight.FlowIssue??preflight.AppIssue;
                    Status.Text="The test stopped before opening the browser.";
                    return;
                }
                Status.Text="Complete the customer sign-in in your browser…";
                Browse("Sign in as your test customer","Your browser shows the page your customers see. Use a test customer, not your own account.","Cancel the test");
                var next=await graph.TestCustomer(Plan,Live,previous,ct);
                RecordTest(next);
                labMessage=previous!=null && !next.Repeated?"A different account signed in. Use the same account again to test a returning customer.":null;
                await CheckCustomer(ct);
            }
            catch(OperationCanceledException){labMessage="The test was stopped. Close the customer tab. An account may have been created already.";throw;}
            catch(Exception){Status.Text="The customer test didn’t finish.";}
        });
        SaveLearning();
        DrawScreen();
    }

    internal void RecordTest(LabEvidence result)
    {
        if(!result.Repeated)Plan.Attested=false;
        evidence=result;
        Plan.Record(result);
    }

    async void RetryCustomer()
    {
        if(running!=null || ReviewLab().Test==null)return;
        await Busy("Looking up the customer’s account…",CheckCustomer);
        SaveLearning();
        DrawScreen();
    }

    async Task CheckCustomer(CancellationToken ct)
    {
        if(graph==null || evidence is not {} result)return;
        try
        {
            bool matched=await graph.ConfirmCustomer(result,ct);
            ct.ThrowIfCancellationRequested();
            evidence=result with{DirectoryMatch=matched};
            Plan.Record(evidence);
        }
        catch(OperationCanceledException){throw;}
        catch(Exception){ /* Sign-in and account lookup have independent outcomes. */ }
        Status.Text=evidence.DirectoryMatch?"The customer signed in, and the account exists in the tenant.":"The customer signed in. The account couldn’t be looked up yet.";
    }

    void SaveSummary()
    {
        SyncChecks();
        var picker=new SaveFileDialog{Filter="Text summary|*.txt",FileName=$"new-tenant-{LearningTenant}.txt"};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            File.WriteAllText(picker.FileName,ReviewLab().Summary(Plan,LearningTenant,Live?.ReadAt,Plan.App==Guid.Empty?null:MfaFor(Plan.App)));
            Status.Text="Saved a summary without customer data or tokens. It contains tenant, flow and app IDs.";
        }
        catch(Exception){Status.Text="Could not save the summary. Check folder permissions.";}
    }

    internal string TestAppScript()
    {
        var review=ReviewLab();
        if(graph==null || review.FlowIssue!=null || review.Flow is not {} flow)throw new InvalidDataException("Check the sign-in flow first.");
        return AppScript(flow,Companion.Lab,"publicClient","http://localhost","openid","profile","offline_access");
    }

    // One script for both small test apps. It finishes an earlier attempt and never changes an app it doesn't recognize.
    string AppScript(InventoryItem flow,string prefix,string kind,string redirect,params string[] wanted)=>
        ScriptExport.Template("TestApp").Replace("__TENANT__",graph!.Tenant.Id.ToString()).Replace("__CLIENT__",graph.ConnectedClient.ToString())
            .Replace("__FLOW__",Guid.Parse(flow.Id).ToString()).Replace("__PREFIX__",prefix).Replace("__KIND__",kind).Replace("__REDIRECT__",redirect)
            .Replace("__WANTED__",string.Join(",",wanted.Select(w=>$"'{w}'")))
            .Replace("__NAME__",Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(flow.Name)));

    internal string FlowScript()
    {
        if(graph==null)throw new InvalidDataException("Connect to the tenant first.");
        var flow=AnsweredFlow;
        return new FlowDraft(graph.Tenant.Id,flow,FreeFlowName(),flow.SignUp && Plan.Names==true).Script();
    }

    void RunFlowScript()
    {
        string name=FreeFlowName();
        RunScript("EEID-CreateFlow.ps1","Create a user flow",FlowScript,()=>flowSaved=name,"Organization.Read.All","EventListener.ReadWrite.All");
    }

    void RunTestAppScript()=>RunScript("EEID-CreateTestApp.ps1","Create a test app",TestAppScript,()=>testAppSaved=true,"Organization.Read.All","Application.ReadWrite.All","EventListener.ReadWrite.All","Directory.Read.All");

    async void RunScript(string file,string title,Func<string> script,Action saved,params string[] scopes)
    {
        var picker=ScriptDialog(file);
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            File.WriteAllText(picker.FileName,script());
            saved();
            if(await RunSaved(picker.FileName,title,scopes))Status.Text="Review and confirm in PowerShell, then choose Check again.";
        }
        catch(InvalidDataException ex){Status.Text=ex.Message;}
        catch(System.ComponentModel.Win32Exception){Status.Text=PowerShellHost.Help+" The script was saved.";}
        catch(Exception){Status.Text="Could not save or start the script. Check the folder and your PowerShell installation.";}
        DrawScreen();
    }
}
