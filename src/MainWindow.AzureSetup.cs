using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// The last steps of every setup that ends in Azure Automation: who sets it up, and the folder for another team.
public partial class MainWindow
{
    class AzurePlan
    {
        internal bool? HandOff;
        internal bool Hourly;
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
        Choice(ways,"\uE753","Set it up here","Sign in to Azure. The app creates everything, runs a test and turns the job on. You confirm each part.",plan.HandOff==false,()=>{plan.HandOff=false;plan.Folder=null;});
        Choice(ways,"\uE8FA","Hand off to my cloud team","Save a folder with the runbook, a deployment script and instructions they can follow without this app.",plan.HandOff==true,()=>{plan.HandOff=true;plan.Folder=null;});
        if(plan.HandOff!=false)return;
        Heading(body,"What you need");
        foreach(var (name,detail) in new[]{("An Azure subscription","In your workforce tenant, with the Contributor role. For an Automation account that already exists, Automation Contributor is enough."),
            ("An administrator who can approve permissions","A Global Administrator or Privileged Role Administrator of this external tenant. It can be someone else: you get a link to send."),
            ("About 15 minutes","You can stop after any part and continue later.")})
            Rich(body,$"**{name}.** {detail}",muted:true);
    }

    // Setting it up here goes on in a guide of its own.
    static GuideMove AzureMove(AzurePlan plan,Action open)=>plan.HandOff==false?new("Set it up in Azure   →",open):new("Continue   →");

    static string? AzureNeeds(AzurePlan plan)=>plan.HandOff==null?"Choose an option":null;

    // Before saving: what is in the folder. After saving: who gets it.
    void DrawFolder(StackPanel body,AzurePlan plan,string holds,(string Name,string Example,string Meaning)[] files,string tell,Func<string,string> save)
    {
        if(plan.Folder==null)
        {
            Words(body,"Send this folder to the team that runs Azure. "+holds);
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
        Heading(body,"What to tell them");
        Words(body,"Start with START-HERE.md. The job makes no changes until they set ApplyTo."+tell);
    }
}
