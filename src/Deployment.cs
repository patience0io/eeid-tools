using System.IO;
using System.Text.RegularExpressions;

namespace Eeid;

// Where a runbook runs. The Azure tenant is never the external tenant it changes.
internal record Deployment(Guid Target,Guid Host,Guid Subscription,string ResourceGroup,string Account,string Region,string Runtime,string Book)
{
    internal const string DefaultRuntime="EEID-PowerShell74";

    void Check()
    {
        if(Host==Guid.Empty || Target==Guid.Empty || Subscription==Guid.Empty || Host==Target ||
            !Regex.IsMatch(ResourceGroup,@"\A[A-Za-z0-9_-]{1,90}\z") ||
            !Regex.IsMatch(Account,@"\A[A-Za-z][A-Za-z0-9-]{4,48}[A-Za-z0-9]\z") ||
            !Regex.IsMatch(Region,@"\A[a-z0-9]{2,48}\z") ||
            new[]{Runtime,Book}.Any(n=>!Regex.IsMatch(n,@"\A[A-Za-z][A-Za-z0-9-]{0,62}\z")))
            throw new InvalidDataException("Check the distinct host and target IDs, subscription and Azure names. Use short letters, digits and hyphens. Enter a region code such as eastus.");
    }

    // Reads the runbook next to it, so the reviewed file is the one that is uploaded. Without Azure details it asks for them.
    internal static string ForFolder(Guid target,Deployment? azure,string file,string book)
    {
        azure?.Check();
        var script=ScriptExport.Template("Deploy").ReplaceLineEndings("\n").Replace("__FILE__",file);
        if(azure==null)
            script=script.Replace("[switch]$ImportDraft\n)","""
                [switch]$ImportDraft,
                    [Parameter(Mandatory)][guid]$HostTenant,
                    [Parameter(Mandatory)][guid]$Subscription,
                    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9_-]{1,90}$')][string]$ResourceGroup,
                    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9-]{4,48}[A-Za-z0-9]$')][string]$Account,
                    [Parameter(Mandatory)][ValidatePattern('^[a-z0-9]{2,48}$')][string]$Region,
                    [ValidatePattern('^[A-Za-z][A-Za-z0-9-]{0,62}$')][string]$Runtime='__RUNTIME__',
                    [ValidatePattern('^[A-Za-z][A-Za-z0-9-]{0,62}$')][string]$Book='__BOOK__'
                )
                """.ReplaceLineEndings("\n")).Replace("$hostTenant='__HOST__'\n$subscription='__SUB__'\n$rg='__RG__'\n$account='__ACCOUNT__'\n$region='__REGION__'\n$runtime='__RUNTIME__'\n$book='__BOOK__'\n","$rg=$ResourceGroup\n");
        else script=script.Replace("__HOST__",azure.Host.ToString()).Replace("__SUB__",azure.Subscription.ToString()).Replace("__RG__",azure.ResourceGroup)
            .Replace("__ACCOUNT__",azure.Account).Replace("__REGION__",azure.Region);
        return script.Replace("__RUNTIME__",azure?.Runtime??DefaultRuntime).Replace("__BOOK__",azure?.Book??book).Replace("__TARGET__",target.ToString());
    }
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
    internal static string Steps(Deployment? azure,string runbook,string often,Guid tenant,string alert)=>$"""
        1. Create the app and certificate in `PERMISSIONS.md`.
        2. In PowerShell 7.4 or later, open this folder and check the Azure target. This makes no changes:

           ```powershell
           {(azure==null?"./Deploy.ps1 -HostTenant <Azure tenant ID> -Subscription <subscription ID> -ResourceGroup <name> -Account <name> -Region eastus":"./Deploy.ps1")}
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
