using System.IO;

namespace Eeid;

internal static class Deployment
{
    internal const string DefaultRuntime="EEID-PowerShell74";

    // Reads the runbook next to it, so the reviewed file is the one that is uploaded. It asks where to put it.
    internal static string ForFolder(Guid target,string file,string book)=>ScriptExport.Template("Deploy").Replace("__FILE__",file).Replace("__RUNTIME__",DefaultRuntime).Replace("__BOOK__",book).Replace("__TARGET__",target.ToString());
}

// A folder another team can use without this app. It never holds a password or key.
internal static class SetupFolder
{
    internal static string Resource(string file)
    {
        using var stream=typeof(SetupFolder).Assembly.GetManifestResourceStream("Automation."+file)
            ?? throw new InvalidOperationException("Missing runbook.");
        using var reader=new StreamReader(stream);
        return reader.ReadToEnd();
    }

    // The runbook only works for the tenant it was made for.
    internal static string Pin(string runbook,Guid tenant)=>runbook.Replace("# SHARED",Resource("Graph.ps1"))
        .Replace("$ErrorActionPreference = 'Stop'",$"if($TenantId -ne [guid]'{tenant}'){{throw 'Unexpected external tenant.'}}\n$ErrorActionPreference = 'Stop'");

    // Shared by every START-HERE.md.
    internal static string Steps(string runbook,string often,Guid tenant,string alert)=>$"""
        1. Create the app and certificate in `PERMISSIONS.md`.
        2. In PowerShell 7.4 or later, open this folder and check the Azure target. This makes no changes:

           ```powershell
           ./Deploy.ps1 -HostTenant <Azure tenant ID> -Subscription <subscription ID> -ResourceGroup <name> -Account <name> -Region eastus
           ```

        3. Run the same command with `-Prepare` to create the Automation account if it doesn't exist. Costs may apply.
        4. In the Automation account, add a **Runtime environment** with PowerShell 7.4 and the `Microsoft.Graph.Authentication` package. Then upload the certificate under **Certificates**.
        5. Run the same command with `-ImportDraft`. It uploads `{runbook}` as a draft and checks it. It never publishes or schedules.
        6. Follow `TEST-PLAN.md`.
        7. Publish the runbook, link a schedule that runs {often}, and set **ApplyTo** to `{tenant}`. Without ApplyTo it only previews.
        8. {alert}
        """;

    // Creates a new folder. Existing folders are never changed.
    internal static string Save(string parent,string title,Dictionary<string,string> files)
    {
        string name="EEID-"+string.Concat(title.Select(c=>char.IsAsciiLetterOrDigit(c)?c:'-')).Trim('-'),folder=Path.Combine(parent,name);
        for(int i=2;Directory.Exists(folder) || File.Exists(folder);i++)folder=Path.Combine(parent,name+"-"+i);
        Directory.CreateDirectory(folder);
        foreach(var (file,text) in files)File.WriteAllText(Path.Combine(folder,file),text.ReplaceLineEndings());
        return folder;
    }
}
