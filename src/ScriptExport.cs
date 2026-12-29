using System.IO;
using System.Text.RegularExpressions;

namespace Eeid;

public enum Goal { Provision, ToPassword, ToOtp, TenantDetails, Update, CreateGroup, AddMembers, RemoveMembers, Reconcile, ExportConfig, ImportConfig, TenantUsers, AppSignIns }
public enum ScriptInput { None, Users, FlowUsers, Updates, Group, Configuration, Report }

public sealed record Tool(Goal Id, string Title, ScriptInput Input, string Template,
    string[] ReadScopes, string? WriteScope = null)
{
    public string FileName => $"EEID-{Id}.ps1";
    public bool CanApply => WriteScope != null || Id == Goal.ImportConfig;
    public string Arguments => (Input == ScriptInput.None || Id is Goal.CreateGroup or Goal.Reconcile ? "" : @"-Csv .\input.csv ") + "-TenantId <GUID> -ClientId <GUID>";
}

public static class ScriptExport
{
    // The UI and the export tests use the same catalog. Every entry requires a script.
    public static IReadOnlyList<Tool> Tools { get; } =
    [
        new(Goal.Provision, "Create new accounts", ScriptInput.Users, "Provision", ["User.Read.All"], "User.Create"),
        new(Goal.Update, "Update users", ScriptInput.Updates, "Update", ["User.Read.All"], "User.ReadUpdate.All"),
        new(Goal.CreateGroup, "Create security groups", ScriptInput.Group, "CreateGroup", ["GroupMember.Read.All"], "Group.ReadWrite.All"),
        new(Goal.AddMembers, "Add members", ScriptInput.Group, "Membership", ["GroupMember.Read.All","User.Read.All"], "GroupMember.ReadWrite.All"),
        new(Goal.RemoveMembers, "Remove members", ScriptInput.Group, "Membership", ["GroupMember.Read.All","User.Read.All"], "GroupMember.ReadWrite.All"),
        new(Goal.Reconcile, "Build a smart group", ScriptInput.Group, "Membership", ["GroupMember.Read.All","User.Read.All"], "GroupMember.ReadWrite.All"),
        new(Goal.ToPassword, "Email code → password", ScriptInput.FlowUsers, "Assess", ["User.Read.All", "EventListener.Read.All","IdentityProvider.Read.All"]),
        new(Goal.ToOtp, "Password → email code", ScriptInput.FlowUsers, "Assess", ["User.Read.All", "EventListener.Read.All","IdentityProvider.Read.All"]),
        new(Goal.TenantDetails, "Tenant details", ScriptInput.None, "TenantDetails", []),
        new(Goal.ExportConfig, "Export configuration", ScriptInput.Configuration, "ExportConfig", []),
        new(Goal.ImportConfig, "Compare and import", ScriptInput.Configuration, "ImportConfig", []),
        new(Goal.TenantUsers, "Tenant users", ScriptInput.Report, "Report", ["User.ReadBasic.All"]),
        new(Goal.AppSignIns, "Application sign-ins", ScriptInput.Report, "Report", ["AuditLog.Read.All"])
    ];

    public static Tool For(Goal id) => Tools.Single(t => t.Id == id);

    internal static string Template(string name,string extension=".ps1.template")
    {
        using var stream = typeof(ScriptExport).Assembly.GetManifestResourceStream(name+extension)
            ?? throw new InvalidOperationException($"Missing PowerShell template for {name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().TrimEnd();
    }

    public static string Build(Goal id, Guid? tenant, Import? file = null, int[]? columns = null, Guid flow = default, UpdateMap? updates = null, GroupRequest? group = null, Areas areas = Areas.All, Guid? reportId=null,int days=7, UpdateField[]? more=null, bool later=false)
    {
        var tool = For(id);
        bool migrate=tool.Input==ScriptInput.FlowUsers && file?.Column("ObjectId")>=0;
        var parameters = new List<string>();
        var scopes = tool.ReadScopes.Prepend("Organization.Read.All").ToList();
        var operation = Template(tool.Template);
        var usage = tool.Arguments;
        string input;
        switch (tool.Input)
        {
            case ScriptInput.Report:
                if (days is <1 or >30 || reportId==Guid.Empty) throw new InvalidDataException("Check the report parameters.");
                usage="-TenantId <GUID> -ClientId <GUID> -ExportPath .\\report.csv";
                parameters.Add("    [string]$ExportPath,");
                if(id==Goal.TenantUsers)parameters.Add("    [switch]$IncludeUsername,");
                if (id!=Goal.TenantUsers)
                {
                    parameters.Add(reportId.HasValue ? $"    [guid]$ReportId='{reportId}'," : "    [Parameter(Mandatory)][guid]$ReportId,");
                    usage+=" -ReportId <GUID>";
                }
                if (id==Goal.AppSignIns) parameters.Add($"    [ValidateRange(1,30)][int]$Days={days},");
                input=$"$report='{id}'\nif ($report -ne 'TenantUsers' -and $ReportId -eq [guid]::Empty) {{ throw 'Check report ID.' }}\nif ($ValidateOnly) {{ $report; return }}";
                operation=Template("GroupRead")+"\n"+operation;
                break;
            case ScriptInput.Configuration:
                var export = id == Goal.ExportConfig;
                usage = (export ? @"-ExportPath .\source.json" : @"-Template .\source.json") + " -TenantId <GUID> -ClientId <GUID>";
                parameters.Add(export ? "    [Parameter(Mandatory)][string]$ExportPath," :
                    "    [Parameter(Mandatory)][string]$Template, [string]$CompareWith, [string]$BackupPath, [string]$AnswersPath,\n" +
                    "    # Also takes away links that the backup doesn't have.\n    [switch]$RemoveExtras,");
                if (areas==Areas.None) throw new InvalidDataException("Select one or more configuration sections.");
                var enabled = string.Join(",", Graph.SectionNames(areas).Select(a=>$"'{a}'"));
                parameters.Add($"    [ValidateSet({enabled})][string[]]$Areas = @({enabled}),");
                const string ns="namespace Eeid.Archive;";
                var core=Template("Snapshot",".cs").Replace(ns,"using static Eeid.Archive.Snapshot;\n"+ns);
                foreach (var file2 in export ? new[]{"Setup"} : ["Setup","Restore","SetupPlan"]) core+="\n"+Template(file2,".cs").Split(ns)[1];
                input = Template("ConfigInput").Replace("@CORE@",core) + "\n" + (export
                    ? "if ($ValidateOnly) { $Areas; return }"
                    : Template("ConfigCompare"));
                operation = Template("GroupRead") + "\n" + Template("ConfigRead") + "\n" + operation;
                if (export)
                {
                    input=input.Replace("Eeid.Archive","Eeid.ExportArchive");
                    operation=operation.Replace("Eeid.Archive","Eeid.ExportArchive");
                }
                break;
            case ScriptInput.Group:
                if (group == null || group.Mode != id) throw new InvalidDataException("Choose the group operation first.");
                group.Validate();
                if(group.Conditions.Any(c=>c.Field.Extension)) scopes.Add("Application.Read.All");
                if(group.UsesMfa) scopes.Add(Graph.MfaScope);
                var config = System.Text.Json.JsonSerializer.Serialize(new {
                    Mode=id.ToString(), group.Targets, group.Definitions, group.ById, group.Prune,
                    Scoped=group.File != null,group.Any,group.Limit,Conditions=group.Conditions.Select(c=>c.ForScript()),
                    Rules=group.Values?.Select(v=>new{Id=v.Group,Conditions=group.For(v.Group).Conditions.Select(c=>c.ForScript())})
                }).Replace("@", "\\u0040").Replace("'", "\\u0027");
                input = $"$config = '{config}' | ConvertFrom-Json\n";
                if (group.File != null)
                {
                    parameters.Add("    [Parameter(Mandatory)][string]$Csv,");
                    if (id == Goal.Reconcile) usage = @"-Csv .\input.csv " + usage;
                    input += CsvInput(group.File, []).Replace("@COLUMNS@", group.Column.ToString())
                        .Replace("@TARGET@",id.ToString()).Replace("@FLOW@", "$null");
                }
                else input += "if ($ValidateOnly) { $config; return }";
                operation = Template("SmartRule")+"\n"+Template("GroupRead") + "\n" + operation
                    .Replace("@ADD@",id == Goal.RemoveMembers ? "" : Template("AddMember"))
                    .Replace("@REMOVE@",group.Removes ? Template("RemoveMember") : "");
                break;
            case ScriptInput.Updates:
                operation=Template("GroupRead")+"\n"+Template("Attributes")+"\n"+Template("Batch")+"\n"+operation;
                if (file == null || updates == null) throw new InvalidDataException("Load a CSV and choose update fields.");
                var rows = updates.Prepare(file);
                if (!rows.Any(r => r.Status == "Unchecked")) throw new InvalidDataException("No valid records to update.");
                if (updates.Extensions) scopes.Add("Application.Read.All");
                parameters.Add("    [Parameter(Mandatory)][string]$Csv,");
                input = CsvInput(file, rows.Where(r => r.Status != "Unchecked").Select(r => r.Record))
                    .Replace("@COLUMNS@", updates.Key.ToString())
                    .Replace("@TARGET@", "Update")
                    .Replace("@FLOW@", "$null")
                    + $"\n$byId = ${updates.ById}\n{Mapping(updates.Fields)}";
                break;
            case ScriptInput.None:
                input = "if ($ValidateOnly) { [pscustomobject]@{ ExpectedTenant=$expectedTenant; Status='Offline only' }; return }";
                break;
            case ScriptInput.Users:
            case ScriptInput.FlowUsers:
                if (file == null || columns?.Length != 4)
                    throw new InvalidDataException("Choose a CSV and map its columns first.");
                parameters.Add("    [Parameter(Mandatory)][string]$Csv,");
                input = UserInput(file, columns, tool, flow, more);
                if (id==Goal.Provision)
                {
                    parameters.Add("    [switch]$ReviewRecovery,");
                    var extra=(more??[]).Where(f=>f.Name!="Username").ToArray();
                    input+="\n"+Mapping(extra);
                    operation=Template("Attributes")+"\n"+Template("Batch")+"\n"+operation;
                    input+=later?"\n# Email code customers get an account that can switch to a password later.\n$later=$true":"\n$later=$false";
                    if(extra.Any(f=>f.Extension))
                    {
                        scopes.Add("Application.Read.All");
                        operation=Template("GroupRead")+"\n"+operation;
                    }
                }
                if (id==Goal.Provision) input += $"\n$usernameIndex={file.UsernameColumn(more)}\n$typeIndex={file.Column("AccountType")}\n$domainIndex={file.Column("SourceDomain")}\n$subjectIndex={file.Column("SourceObjectId")}";
                if (migrate)
                {
                    input += $"\n$objectIndex={file!.Column("ObjectId")}";
                    parameters.Add("    [string]$Journal,");
                    operation=Template(id==Goal.ToPassword?"Replace":"Conversion");
                    if (id==Goal.ToPassword)
                    {
                        scopes.AddRange(["Directory.Read.All","Policy.Read.AuthenticationMethod"]);
                        parameters.Add("    [switch]$Finish, [switch]$Undo, [string[]]$Only=@(), [string[]]$NewAccount=@(),");
                        input+="\nif ($Finish -and $Undo) { throw 'Choose -Finish or -Undo.' }\nif (($Finish -or $Undo) -and !$Journal) { throw 'Add -Journal with the file from the conversion.' }";
                    }
                }
                if(tool.Input==ScriptInput.FlowUsers)operation=Template("GroupRead")+"\n"+Template("LocalProvider")+"\n"+operation;
                break;
            default:
                throw new InvalidOperationException("Unsupported script input.");
        }

        var writeScope = "";
        if (tool.CanApply || migrate)
        {
            parameters.Add("    [switch]$Apply,");
            input = "if ($ValidateOnly -and $Apply) { throw 'Choose validation or apply.' }\n" + input;
            if (tool.WriteScope != null) writeScope = $"if ($Apply) {{ $scopes += '{tool.WriteScope}' }}";
        }
        if(id==Goal.Update && updates!.Fields.Any(f=>f.Name=="Username"))writeScope="if($Apply){$scopes+='User.ManageIdentities.All'}";
        if(id==Goal.TenantUsers)writeScope="if($IncludeUsername){$scopes+='User.Read.All'}";
        if(id==Goal.Provision && later)writeScope+="\nif ($Apply) { $scopes += 'User.ManageIdentities.All' }";
        if(id==Goal.Provision)writeScope+="\nif ($ReviewRecovery) { $scopes += 'Policy.Read.AuthenticationMethod' }";
        if (tool.Input == ScriptInput.Configuration)
            writeScope = Template("ConfigScopes") + (id == Goal.ImportConfig ? "\n" + Template("ConfigWriteScopes") : "");
        if (migrate)
            writeScope = id==Goal.ToOtp ? "if ($Apply) { $scopes += @('User.ManageIdentities.All','User.ReadUpdate.All') }" :
                "if ($Finish) { $scopes += 'UserAuthenticationMethod.Read.All'; if ($Apply) { $scopes += 'GroupMember.ReadWrite.All' } }\n" +
                "elseif ($Apply) { $scopes += @('User.ReadWrite.All','User.ManageIdentities.All','User.EnableDisableAccount.All','User.RevokeSessions.All','UserAuthenticationMethod.ReadWrite.All') }";
        var script = Template("Session")
            .Replace("@TITLE@", tool.Title)
            .Replace("@USAGE@", $@".\{tool.FileName} {usage}")
            .Replace("@GUIDANCE@", migrate ? "Preview first. For changes supply -Apply -Journal <new file.jsonl>. Read the Convert users guide first."
                : !tool.CanApply ? "Read-only. Use -ValidateOnly for offline checks."
                : "Preview by default. Review the proposed changes before using -Apply.")
            .Replace("@PARAMETERS@", string.Join(Environment.NewLine, parameters))
            .Replace("@TENANT@", tenant?.ToString() ?? "")
            .Replace("@INPUT@", input)
            .Replace("@SCOPES@", string.Join(",", scopes.Select(s => $"'{s}'")))
            .Replace("@WRITE_SCOPE@", writeScope)
            .Replace("@OPERATION@", operation);
        if (Regex.IsMatch(script, "@[A-Z_]+@")) throw new InvalidOperationException("Incomplete PowerShell template.");
        return script.ReplaceLineEndings(Environment.NewLine) + Environment.NewLine;
    }

    // The input CSV stays separate. Only validated metadata is substituted.
    internal static string Pilot(Federation target,Import file,int email,ChangePreset preset)
    {
        if(target.Tenant==Guid.Empty || target.Flow==Guid.Empty || target.Provider.Kind!=preset.Kind ||
           target.Provider.Kind is not (SignInKind.Workforce or SignInKind.CustomOidc) ||
           string.IsNullOrEmpty(target.Provider.Id) || string.IsNullOrEmpty(target.Provider.Issuer))
            throw new InvalidDataException("Select a verified provider and flow.");
        var rows=Federation.Map(file,email,preset);
        if(rows.Any(r=>r.Status!="Unchecked"))throw new InvalidDataException("Resolve every mapping issue before exporting.");
        var metadata=System.Text.Json.JsonSerializer.Serialize(new {
            target.Provider.Id,target.Provider.Issuer,target.Preview,
            Workforce=preset.Kind==SignInKind.Workforce
        }).Replace("'","\\u0027").Replace("@","\\u0040");
        var input=CsvInput(file,[]).Replace("@COLUMNS@",$"{email},{file.Column("ObjectId")},{file.Column(preset.Subject!)}")
            .Replace("@FLOW@",$"'{target.Flow}'").Replace("@TARGET@",preset.Kind.ToString());
        return Template("Session").Replace("@TITLE@","Federation pilot · read only")
            .Replace("@USAGE@",@".\EEID-FederationCheck.ps1 -Csv .\input.csv -TenantId <GUID> -ClientId <GUID>")
            .Replace("@GUIDANCE@","Use synthetic users after test sign-in. This check cannot convert accounts.")
            .Replace("@PARAMETERS@","    [Parameter(Mandatory)][string]$Csv,")
            .Replace("@TENANT@",target.Tenant.ToString()).Replace("@INPUT@",input)
            .Replace("@SCOPES@","'Organization.Read.All','IdentityProvider.Read.All','EventListener.Read.All','User.Read.All'")
            .Replace("@WRITE_SCOPE@","").Replace("@OPERATION@",Template("GroupRead")+"\n"+Template("Federation")
                .Replace("@PROVIDER@",metadata)).ReplaceLineEndings(Environment.NewLine)+Environment.NewLine;
    }

    static string Mapping(UpdateField[] fields)=>"$mapping = @('"+System.Text.Json.JsonSerializer.Serialize(fields.Select(f=>
        new{f.Column,f.Name,f.Type,App=f.Extension?f.AppId.ToString():""}))+"' | ConvertFrom-Json)";

    static string UserInput(Import file, int[] columns, Tool tool, Guid flow, UpdateField[]? more)
    {
        bool assess = tool.Input == ScriptInput.FlowUsers;
        if (assess && flow == Guid.Empty) throw new InvalidDataException("Enter the target user flow object GUID first.");
        var mapped = file.Map(columns[0], columns[1], columns[2], columns[3], assess, more);
        if (assess && file.Column("ObjectId")>=0 && mapped.Any(r=>r.Status!="Unchecked"))
            throw new InvalidDataException("Resolve every invalid or duplicate row before exporting.");
        if (!mapped.Any(r => r.Status == "Unchecked")) throw new InvalidDataException("No valid rows to export.");
        return CsvInput(file, mapped.Where(r => r.Status != "Unchecked").Select(r => r.Person.Record))
            .Replace("@FLOW@", assess ? $"'{flow}'" : "$null")
            .Replace("@TARGET@", tool.Id == Goal.ToOtp ? "EmailOTP" : assess ? "EmailPassword" : "Provision")
            .Replace("@COLUMNS@", string.Join(",", assess ? [columns[0], -1, -1, -1] : columns));
    }

    static string CsvInput(Import file, IEnumerable<int> excluded)
    {
        if (!Regex.IsMatch(file.Digest, @"\A[A-F0-9]{64}\z")) throw new InvalidDataException("Reload the original CSV.");
        return Template("UserInput").Replace("@DIGEST@", file.Digest)
            .Replace("@SKIP@", string.Join(",", excluded));
    }
}
