using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// Saves one app twice: a page to read, and a snapshot to compare later.
public partial class MainWindow
{
    sealed class ExportPlan
    {
        internal InventoryItem? App;
        internal Guid Tenant;
        internal bool Mfa,Consent;
        internal string Report="",File="";
        internal TenantConfig? Saved;
    }

    ExportPlan export=new();
    // Tests choose the file without a dialog.
    internal Func<string>? PickExport;

    void ExportApp(object sender,RoutedEventArgs e)
    {
        if(running==null && drawnApp is {} row && CanExport(row))StartExport(row);
    }

    bool CanExport(InventoryItem? row)=>!helpDesk && row is {SystemApp:false} && LiveApp(row) && Guid.TryParse(row.Id,out _);

    internal void StartExport(InventoryItem app)
    {
        // The optional parts are on when they need nothing more than what is already allowed.
        bool Allowed(string scope)=>graph is {} directory && directory.Missing([scope]).Length==0;
        export=new(){App=app,Tenant=graph!.Tenant.Id,Mfa=Allowed("Policy.Read.All"),Consent=Allowed("Directory.Read.All")};
        OpenGuide(new("Apps","Export an app",[
            new("Contents","What should the export include?","You get two files: a report to read or print, and one to compare later. Nothing in the tenant changes.",DrawExport)
                {Next="Export…",Needs=()=>graph?.Tenant.Id==export.Tenant?null:"Connect to the app’s tenant again",Leave=SaveApp},
            new("Saved","The app is exported","",DrawExported){Next="Finish"}
        ]){Need=()=>export.Saved!=null?null:new("Export an app",["Application.Read.All","EventListener.Read.All","IdentityProvider.Read.All","OrganizationalBranding.Read.All",..export.Mfa?["Policy.Read.All"]:Array.Empty<string>(),..export.Consent?["Directory.Read.All"]:Array.Empty<string>()],[]),
            Closed=()=>{
                var client=export.App?.Id;
                export=new();
                if(currentPage==NavApplications && Guid.TryParse(client,out var id) && inventory!=null)SelectApp(id);
            }});
    }

    void DrawExport(StackPanel body)
    {
        if(export.App is not {} app)return;
        body.Children.Add(FileSummary(app.Name,$"{app.Kind}   ·   {app.Id}","\uE74C"));
        Heading(body,"Always included");
        Words(body,"Status, assigned groups and their roles, user flow, theme, addresses, token settings, API permissions, app roles, events, and the names and end dates of secrets.");
        Heading(body,"Also include");
        var grid=CardGrid(body,2);
        Option(grid,"\uE72E","MFA","If customers need MFA here, and which policy decides it.",export.Mfa,on=>{export.Mfa=on;DrawScreen();UpdateAccess();},"Needs Policy.Read.All");
        Option(grid,"\uE716","Consent for signed-in people","Which delegated permissions were granted, and for how many people.",export.Consent,on=>{export.Consent=on;DrawScreen();UpdateAccess();},"Needs Directory.Read.All");
        Tip(body,"Never included: secret values, certificates, people’s names and anything about customers. The part of an address after ? is left out too, because it can hold secrets.");
    }

    async Task<bool> SaveApp()
    {
        if(graph is not {} directory || export.App is not {} app || directory.Tenant.Id!=export.Tenant)return false;
        string? report=PickExport?.Invoke();
        if(report==null)
        {
            var dialog=new SaveFileDialog{Filter="Report and file to compare|*.html",FileName=ExportName(app.Name)+".html",Title="Save the report. The file to compare is saved next to it"};
            if(dialog.ShowDialog(this)!=true)return false;
            report=dialog.FileName;
        }
        string snapshot=Path.ChangeExtension(report,".json");
        if(File.Exists(snapshot) && !Ask("Replace the other file too?",$"{Path.GetFileName(snapshot)} is already in this folder. Both files use the same name.","Replace"))return false;
        return await ExportTo(report);
    }

    // Windows doesn't allow every character in a file name.
    internal static string ExportName(string app)
    {
        string name=string.Concat(app.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'-':c)).Trim(' ','.','-');
        return (name==""?"App":name[..Math.Min(name.Length,80)].TrimEnd(' ','.'))+$" {DateTime.Now:yyyy-MM-dd}";
    }

    async Task<bool> ExportTo(string report)
    {
        if(graph is not {} directory || export.App is not {} app)return false;
        var plan=export;
        return await ConfigBusy("Reading the app…",async ct=>
        {
            var source=await directory.Capture(Areas.Apps,ct,only:new(app.Id,app.Name,plan.Mfa,plan.Consent));
            if(source.OnlyApp is not {Length:>0})throw new InvalidDataException("The app is no longer in this tenant. Refresh Apps.");
            string page=OneAppReport.Html(source),file=Path.ChangeExtension(report,".json");
            await SaveSnapshot(file,source,ct);
            await File.WriteAllTextAsync(report,page,ct);
            (plan.Saved,plan.Report,plan.File)=(source,report,file);
            Status.Text="App exported.";
        });
    }

    void DrawExported(StackPanel body)
    {
        if(export.Saved is not {} saved)return;
        body.Children.Add(FileSummary(Path.GetFileName(export.Report),"The report. Open it in a browser to read or print it.","\uE8A5"));
        body.Children.Add(new Border{Height=10});
        body.Children.Add(FileSummary(Path.GetFileName(export.File),"The file to compare. Use it under Configuration, Backup & restore, Compare, to see what changed.","\uE74E"));
        var actions=Actions(body,12);
        void Open(string path)
        {
            try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo{FileName=path,UseShellExecute=true})?.Dispose();}
            catch(Exception){Status.Text="Open it yourself: "+path;}
        }
        Action(actions,"Open report   ↗",()=>Open(export.Report));
        Action(actions,"Open folder",()=>Open(Path.GetDirectoryName(export.File)!));
        Action(actions,"See what’s inside",()=>ShowSnapshot(saved));
        if(AppList.Gaps(saved) is {Length:>0} gaps)Tip(body,"Couldn’t be read: "+string.Join(", ",gaps)+". Both files say why.",true);
        Tip(body,"Keep both files private. They hold IDs and settings of your tenant. They describe the app. To be able to put it back, use Backup & restore.");
    }
}
