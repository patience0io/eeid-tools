using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// Tenant automation: jobs that keep running in Azure after the app is closed.
public partial class MainWindow
{
    sealed class NamePlan:AzurePlan
    {
        internal UnknownPerson[]? Found;
        internal bool LastFirst,Partial;
        // Null until a schedule is chosen. Once means a CSV for Update profiles and nothing in Azure.
        internal bool? Once;
        internal string SavedList="";
    }

    NamePlan names=new();

    void StartAutomation(object sender,RoutedEventArgs e)
    {
        Home.Visibility=Visibility.Collapsed;
        AutomationPage.Visibility=Visibility.Visible;
        DrawJobs();
    }

    void OpenSmartFromAutomation(object sender,RoutedEventArgs e)
    {
        ShowPage(NavGroups);
        StartSmart();
    }

    void OpenNameSample(object sender,RoutedEventArgs e)
    {
        CloseDesigner(sender,e);
        StartNames(sender,e);
    }

    void StartNames(object sender,RoutedEventArgs e)
    {
        AutomationPage.Visibility=Visibility.Collapsed;
        names=new(){Hourly=true};
        OpenGuide(new("Tenant automation","Populate unknown display names",[
            new("Check","Who is called “unknown”?","Entra uses this name when a user flow doesn’t ask for a display name. Apps and emails then greet people as “unknown”.",DrawNameCheck)
                {Needs=()=>graph==null?"Connect a tenant to continue":null,Enter=()=>_=CheckNames(false)},
            new("Name","How should the name look?","It is built from the first and last name in each person’s profile.",DrawNameStyle),
            new("Schedule","How often should it run?","New customers stay unknown until the next run.",DrawNameSchedule){Needs=()=>names.Once==null?"Choose an option":null},
            new("Azure","Who will set it up in Azure?","It runs as an Azure Automation job in a workforce tenant with an Azure subscription.",body=>DrawAzure(body,names))
                {Included=()=>names.Once==false,Needs=()=>AzureNeeds(names),Move=()=>AzureMove(names,()=>OpenJob(NameJob(),guide))},
            new("Save","Save the setup folder","",body=>DrawFolder(body,names,"It holds the runbook and your choices, but no passwords, keys or customer names.",[
                    ("START-HERE.md","Set it up, step by step","What the job does and the order of the steps"),(NameHandoff.File,"The runbook","Your choices and this tenant are built in"),
                    ("Deploy.ps1","Creates the job as a draft","Shows what it would do first. Never publishes"),("PERMISSIONS.md","Access for the job","The app, certificate and Graph permissions"),
                    ("TEST-PLAN.md","Checks before going live","Five short tests"),("ROLLBACK.md","Stop or undo","How to find and reverse changes")],
                "",parent=>SetupFolder.Save(parent,"Display names",BuildNames().Files())))
                {Included=()=>names.Once==false && names.HandOff!=false,Next="Finish",Needs=()=>names.Folder==null?"Save the folder":null},
            new("List","Save the names and apply them","",DrawNameList){Included=()=>names.Once==true,Next="Finish",Needs=()=>names.SavedList==""?"Save the list":null}
        ]){Need=()=>new("Populate display names",["User.Read.All"],[]),Closed=()=>names=new(),
            TenantChanged=cleared=>{if(!cleared)return;names=new(){Hourly=true};guide!.Current=guide.Included[0];}});
    }

    internal NameHandoff BuildNames()=>new(graph!.Tenant.Id,graph.Tenant.Name,names.LastFirst,names.Partial,names.Hourly);

    AzureJob NameJob()
    {
        var hand=BuildNames();
        // The job names up to 500 people in one run.
        JobCount[]? expected=names.Found is {} found?[new(hand.Tenant.ToString(),"Display names",Math.Min(500,found.Count(p=>p.Name(names.LastFirst,names.Partial)!=null)))]:null;
        return new(NameHandoff.Book,AzureJob.NameFor(NameHandoff.Book,hand.Tenant,[]),hand.Tenant,hand.TenantName,"Unknown display names",names.Hourly,hand.Runbook(),["User.Read.All"],expected);
    }

    async Task CheckNames(bool again)
    {
        if(graph is not {} directory || names.Found!=null && !again || running!=null || directory.Missing(["User.Read.All"]).Length>0)return;
        var plan=names;
        await Busy("Looking for people called unknown…",async ct=>{
            plan.Found=await directory.UnknownPeople(n=>Status.Text=$"Found {n:N0} so far…",ct);
            Status.Text="Check complete. Nothing was changed.";
        });
        if(names==plan && guide?.Current.Name=="Check")DrawScreen();
    }

    void DrawNameCheck(StackPanel body)
    {
        if(graph==null){Tip(body,"Connect a tenant to see how many people are affected. The check only reads names.");return;}
        if(names.Found is not {} found)
            Words(body,"The check counts them and changes nothing.");
        else
        {
            int full=found.Count(p=>p.Name(false,false)!=null),half=found.Count(p=>p.Name(false,true)!=null)-full,none=found.Length-full-half;
            body.Children.Add(found.Length==0?FileSummary("Nobody is called unknown right now","You can still set this up for customers who sign up later.","\uE73E"):
                FileSummary($"{People(found.Length)} called unknown",string.Join("   ·   ",new[]{full>0?$"{full:N0} with a first and last name":"",half>0?$"{half:N0} with only one of them":"",none>0?$"{none:N0} with neither":""}.Where(t=>t!="")),"\uE77B"));
            if(none>0 && full+half==0)Tip(body,"There is no name to use yet. Ask for first and last name in the user flow first.",true);
        }
        Action(Actions(body,10),names.Found==null?"Check this tenant":"Check again",()=>_=CheckNames(true));
        if(FlowsWithoutNames() is not {} missing)return;
        Heading(body,"New customers");
        if(missing.Length==0)Words(body,"Your sign-up flows ask for a first and last name, so the job has what it needs.");
        else Tip(body,$"{(missing.Length==1?"This sign-up flow doesn’t":"These sign-up flows don’t")} ask for both names: {string.Join(", ",missing.Take(5))}{(missing.Length>5?$" and {missing.Length-5} more":"")}. Add First name and Last name to the flow in Entra, or its customers stay unknown.",true);
    }

    static string People(int count)=>count==1?"1 person is":$"{count:N0} people are";

    // Sign-up flows that don't collect both names. Null when the tenant hasn't been read.
    string[]? FlowsWithoutNames()
    {
        if(inventory==null || refreshNeeded || inventory.Issues.ContainsKey(Graph.Flows))return null;
        var flows=inventory.In(Graph.Flows).Where(f=>f.Fields.GetValueOrDefault("Sign-up allowed")=="true").ToArray();
        if(flows.Length==0)return null;
        static bool Asks(InventoryItem flow,params string[] any)=>any.Any(n=>(flow.Fields.GetValueOrDefault("Attributes")??"").Contains(n,StringComparison.OrdinalIgnoreCase));
        return [..flows.Where(f=>!Asks(f,"Given name","givenName","First name") || !Asks(f,"Surname","Last name")).Select(f=>f.Name)];
    }

    void DrawNameStyle(StackPanel body)
    {
        var sample=names.Found?.FirstOrDefault(p=>p.Name(false,false)!=null)??new(default,"Ada","Lovelace");
        var looks=CardGrid(body,2);
        Choice(looks,"\uE77B",sample.Name(false,false)!,"First name, then last name.",!names.LastFirst,()=>{names.LastFirst=false;names.Folder=null;names.SavedList="";});
        Choice(looks,"\uE77B",sample.Name(true,false)!,"Last name first, like a directory.",names.LastFirst,()=>{names.LastFirst=true;names.Folder=null;names.SavedList="";});
        Heading(body,"If someone has only one of the two names");
        var rest=CardGrid(body,2);
        Answer(rest,"Leave them for now","They stay unknown until the other name is filled in.",!names.Partial,()=>{names.Partial=false;names.Folder=null;names.SavedList="";});
        Answer(rest,"Use the one they have",$"“{sample.First}” still reads better than “unknown”.",names.Partial,()=>{names.Partial=true;names.Folder=null;names.SavedList="";});
    }

    void DrawNameSchedule(StackPanel body)
    {
        int now=names.Found?.Count(p=>p.Name(names.LastFirst,names.Partial)!=null)??0;
        Choice(body,"\uE823","Every hour","Customers get their name soon after they sign up. Runs in Azure Automation.",names.Once==false && names.Hourly,()=>{names.Once=false;names.Hourly=true;names.Folder=null;},"Recommended");
        Choice(body,"\uE787","Every day","Enough when few people sign up. Runs in Azure Automation.",names.Once==false && !names.Hourly,()=>{names.Once=false;names.Hourly=false;names.Folder=null;});
        Choice(body,"\uE9D5","Just once",now>0?$"Save the {now:N0} name{(now==1?"":"s")} found now as a CSV and apply them with Update profiles. Nothing is set up in Azure.":
            "Save the names found now and apply them with Update profiles. The check found nobody to name.",names.Once==true,()=>names.Once=true,offered:now>0);
    }

    void DrawNameList(StackPanel body)
    {
        var (text,count)=Graph.NameFile(names.Found??[],names.LastFirst,names.Partial);
        if(names.SavedList=="")
        {
            Words(body,$"The CSV has {count:N0} row{(count==1?"":"s")}: an object ID and the new display name. Remove anyone you don’t want to change.");
            Action(Actions(body,8),"Save the list…",()=>{
                var dialog=new SaveFileDialog{Filter="CSV file|*.csv",FileName="display-names.csv"};
                if(dialog.ShowDialog(this)!=true)return;
                try{File.WriteAllText(dialog.FileName,text,new System.Text.UTF8Encoding(true));names.SavedList=dialog.FileName;DrawScreen();}
                catch(Exception){Status.Text="Cannot save the list. Check folder permissions.";}
            },quiet:false);
            return;
        }
        body.Children.Add(FileSummary(Path.GetFileName(names.SavedList),names.SavedList));
        Heading(body,"Apply them");
        Words(body,"Update profiles shows every change before you approve it.");
        Action(Actions(body,4),"Open Update profiles   →",()=>{
            string list=names.SavedList;
            CloseGuide();
            ShowPage(NavUsers);
            StartUpdates(this,new());
            change.Own=true;
            ShowScreen(guide!.Included.Single(s=>s.Name=="File"));
            LoadUpdateFile(list);
        },quiet:false);
    }
}
