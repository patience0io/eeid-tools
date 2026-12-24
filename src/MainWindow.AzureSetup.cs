using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// The last steps of every setup that ends in Azure Automation: who deploys it, and the folder they need.
public partial class MainWindow
{
    class AzurePlan
    {
        internal bool? HandOff;
        internal bool Hourly;
        internal string Host="",Subscription="",ResourceGroup="",Account="",Region="eastus";
        internal string? Folder;
        internal string Often=>Hourly?"every hour":"every day";
    }

    // Text people copy into Entra or PowerShell.
    static Border CodeLine(string text)
    {
        var box=new TextBox{Text=text,IsReadOnly=true,BorderThickness=new Thickness(0),Background=System.Windows.Media.Brushes.Transparent,FontFamily=new("Cascadia Mono, Consolas"),FontSize=13,TextWrapping=TextWrapping.Wrap};
        AutomationProperties.SetName(box,"Text to copy");
        return new Border{Background=Frozen("#F1F6F9"),BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(8),Padding=new Thickness(8,4,8,4),Child=box};
    }

    void DrawAzure(StackPanel body,AzurePlan plan)
    {
        var ways=CardGrid(body,2);
        Choice(ways,"\uE8FA","Hand off to my cloud team","Save a folder with the runbook, a deployment script and instructions they can follow without this app.",plan.HandOff==true,()=>{plan.HandOff=true;plan.Folder=null;});
        Choice(ways,"\uE756","I’ll deploy it myself","Enter your Azure details and get the PowerShell steps in order.",plan.HandOff==false,()=>{plan.HandOff=false;plan.Folder=null;});
        if(plan.HandOff!=false)return;
        Heading(body,"Where it runs");
        void Ask(string label,string detail,string value,Action<string> set)=>Row(body,label,detail,Input(label,value,text=>{set(text);plan.Folder=null;}));
        Ask("Azure tenant ID","The workforce tenant with the subscription",plan.Host,t=>plan.Host=t);
        Ask("Subscription ID","",plan.Subscription,t=>plan.Subscription=t);
        Ask("Resource group","New or existing",plan.ResourceGroup,t=>plan.ResourceGroup=t);
        Ask("Automation account","New or existing",plan.Account,t=>plan.Account=t);
        Ask("Region","A code such as eastus or westeurope",plan.Region,t=>plan.Region=t.ToLowerInvariant());
    }

    Deployment? AzureTarget(AzurePlan plan,string book)=>plan.HandOff!=false || graph==null?null:new(graph.Tenant.Id,Guid.TryParse(plan.Host,out var host)?host:default,Guid.TryParse(plan.Subscription,out var sub)?sub:default,
        plan.ResourceGroup,plan.Account,plan.Region,Deployment.DefaultRuntime,book);

    string? AzureNeeds(AzurePlan plan)
    {
        if(plan.HandOff==null)return "Choose an option";
        if(plan.HandOff==true)return null;
        if(!Guid.TryParse(plan.Host,out var host) || host==default)return "Enter the Azure tenant ID";
        if(host==graph?.Tenant.Id)return "Use the workforce tenant, not this external one";
        if(!Guid.TryParse(plan.Subscription,out var sub) || sub==default)return "Enter the subscription ID";
        if(plan.ResourceGroup=="")return "Enter a resource group";
        try{Deployment.ForFolder(graph!.Tenant.Id,AzureTarget(plan,"Runbook"),"Runbook.ps1","Runbook");return null;}
        catch(InvalidDataException){return plan.Account.Length<6?"Use at least 6 letters, digits or hyphens for the account":"Use letters, digits and hyphens in Azure names";}
    }

    // Before saving: what is in the folder. After saving: who gets it, or the steps in order.
    void DrawFolder(StackPanel body,AzurePlan plan,string holds,(string Name,string Example,string Meaning)[] files,string tell,Func<string,string> save)
    {
        bool hand=plan.HandOff==true;
        if(plan.Folder==null)
        {
            Words(body,(hand?"Send this folder to the team that runs Azure. ":"")+holds);
            ColumnPreview(body,files,"File","What it is","Details");
            Action(Actions(body,14),"Save folder…",()=>{
                var dialog=new OpenFolderDialog{Title="Choose where to create the setup folder"};
                if(dialog.ShowDialog(this)!=true)return;
                try{plan.Folder=save(dialog.FolderName);DrawScreen();}
                catch(InvalidDataException ex){Status.Text=ex.Message;}
                catch(Exception){Status.Text="Cannot save the folder. Check folder permissions.";}
            },quiet:false);
            return;
        }
        body.Children.Add(FileSummary(Path.GetFileName(plan.Folder),plan.Folder));
        Action(Actions(body,10),"Open folder",()=>{
            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo{FileName=plan.Folder!,UseShellExecute=true})?.Dispose();}
            catch(Exception){Status.Text="Open this folder yourself: "+plan.Folder;}
        });
        if(hand){Heading(body,"What to tell them");Words(body,"Start with START-HERE.md. The job makes no changes until they set ApplyTo."+tell);return;}
        Heading(body,"Do these in order");
        (string Title,string Detail,string Code)[] steps=[
            ("Create the app and certificate","Follow PERMISSIONS.md. Start with the preview permissions only.",""),
            ("Check the Azure target","Open PowerShell 7.4 in the folder. This shows what exists and changes nothing.","./Deploy.ps1"),
            ("Create what is missing","You confirm before anything is created. Costs may apply.","./Deploy.ps1 -Prepare"),
            ("Add the runtime and certificate",$"In the Automation account, add a PowerShell 7.4 runtime environment named {Deployment.DefaultRuntime} with Microsoft.Graph.Authentication. Upload the certificate. Then run the check again. It should say Ready for -ImportDraft.","./Deploy.ps1"),
            ("Upload the draft","The script reads it back to check it.","./Deploy.ps1 -ImportDraft"),
            ("Test, then publish",$"Follow TEST-PLAN.md. Publish, add a schedule that runs {plan.Often}, and set ApplyTo to {graph?.Tenant.Id}.","")];
        for(int i=0;i<steps.Length;i++)
        {
            Heading(body,$"{i+1}.  {steps[i].Title}",i==0?0:12);
            Words(body,steps[i].Detail);
            if(steps[i].Code!="")body.Children.Add(CodeLine(steps[i].Code));
        }
    }
}
