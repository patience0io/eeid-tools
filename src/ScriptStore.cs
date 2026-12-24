using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;

namespace Eeid;

internal sealed class ScriptStore(string root)
{
    internal static readonly string LocalRoot=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Patience0","eeid-tools");

    internal string Folder(Tenant? tenant)
    {
        if(tenant==null) return Path.Combine(root,"Unbound","Scripts");
        if(tenant.Id==Guid.Empty) throw new InvalidDataException("Reconnect to verify the tenant.");
        var domain=tenant.Issuer.ToLowerInvariant();
        // Only use a plain DNS name as a path segment. Keep the ID even if a domain is later reassigned.
        if(domain.Length>120 || !domain.Contains('.') || domain.EndsWith('.') ||
            domain.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='-' && c!='.') ||
            Uri.CheckHostName(domain)!=UriHostNameType.Dns ||
            System.Text.RegularExpressions.Regex.IsMatch(domain,@"^(con|prn|aux|nul|com\d|lpt\d)\."))
            domain="Tenants";
        return Path.Combine(root,domain,tenant.Id.ToString(),"Scripts");
    }

    internal string Ensure(Tenant? tenant)=>Directory.CreateDirectory(Folder(tenant)).FullName;

    internal bool CanSave(string path,Tenant? tenant)
    {
        var file=Path.GetFullPath(path);
        bool Under(string folder)=>file.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))+
            Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        return !Under(root) || Under(Folder(tenant));
    }
}

public partial class MainWindow
{
    internal ScriptStore Scripts {get;set;}=new(ScriptStore.LocalRoot);

    void UpdateScriptFolder()
    {
        ScriptFolder.Content=graph==null?"Offline scripts":"Tenant scripts";
        try { ScriptFolder.ToolTip=Scripts.Ensure(graph?.Tenant); }
        catch(Exception) { ScriptFolder.ToolTip="Could not create the scripts folder. Check Local AppData access."; }
    }

    void OpenScriptFolder(object sender,RoutedEventArgs args)
    {
        try
        {
            var folder=Scripts.Ensure(graph?.Tenant);
            using var process=System.Diagnostics.Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={folder}});
        }
        catch(Exception){Status.Text="Could not open the scripts folder. Check Local AppData access.";}
    }

    SaveFileDialog ScriptDialog(string name,bool unbound=false)
    {
        var tenant=unbound?null:graph?.Tenant;
        var folder=Scripts.Ensure(tenant);
        var dialog=new SaveFileDialog { FileName=name, InitialDirectory=folder, DefaultDirectory=folder,
            Filter="PowerShell script|*.ps1",
            Title=tenant==null?"Save unbound file  ·  Verify the tenant before running":$"Save script  ·  {tenant.Issuer}  ·  {tenant.Id}" };
        dialog.FileOk+=(_,e)=>{
            if(Scripts.CanSave(dialog.FileName,tenant)) return;
            e.Cancel=true;
            MessageBox.Show(this,"Choose the suggested scripts folder or save outside this app’s folder.\n\n"+folder,
                "Different tenant folder",MessageBoxButton.OK,MessageBoxImage.Warning);
        };
        return dialog;
    }
}
