using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace Eeid;

internal record ReportRow(Guid Id,string Type,string DisplayName,string Principal,string Mail,int? Successes=null,string? Latest=null,string Username="");
internal record DirectoryReport(Guid Tenant,Goal Kind,Guid? Target,string From,string Until,ReportRow[] Rows)
{
    internal static string Cell(string value)
    {
        var trimmed=value.TrimStart();
        if (trimmed.Length>0 && "=+-@".Contains(trimmed[0])) value="'"+value;
        return "\""+value.Replace("\"","\"\"")+"\"";
    }

    internal void Write(TextWriter output)
    {
        output.WriteLine("TenantId,Report,TargetId,FromUtc,UntilUtc,ObjectId,Type,DisplayName,UserPrincipalName,Mail,Successes,LatestUtc,Username");
        foreach (var row in Rows)
            output.WriteLine($"{Tenant},{Kind},{Target},{From},{Until},{row.Id},{Cell(row.Type)},{Cell(row.DisplayName)},{Cell(row.Principal)},{Cell(row.Mail)},{row.Successes},{row.Latest},{Cell(row.Username)}");
    }
}

public sealed partial class Graph
{
    internal async Task<DirectoryReport> Report(Goal kind,Guid? id,int days,Action<int> progress,CancellationToken ct,bool usernames=false)
    {
        if (days is <1 or >30 || (kind!=Goal.TenantUsers && (!id.HasValue || id==Guid.Empty)))
            throw new InvalidDataException("Check the report inputs.");
        static string Stamp(DateTimeOffset t)=>t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ",CultureInfo.InvariantCulture);
        bool activity=kind==Goal.AppSignIns;
        var end=DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var start=end.AddDays(-days);
        usernames &= kind==Goal.TenantUsers;
        var path=kind switch {
            Goal.TenantUsers=>"users?$select=id,displayName,userPrincipalName,mail"+(usernames?",identities":""),
            Goal.AppSignIns=>"auditLogs/signIns?$filter="+Uri.EscapeDataString(
                $"appId eq '{id}' and createdDateTime ge {Stamp(start)} and createdDateTime le {Stamp(end)}"),
            _=>throw new InvalidDataException()
        };
        if (authorize!=null) await authorize(usernames?["Organization.Read.All","User.Read.All"]:["Organization.Read.All",..ScriptExport.For(kind).ReadScopes],ct);
        await VerifyTenant(ct);
        var rows=new Dictionary<Guid,ReportRow>();
        var events=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int count=0;
        await foreach (var item in Pages(path,ct))
        {
            if (++count%100==0) progress(count);
            string Field(string name)=>item.TryGetProperty(name,out var value) ? value.GetString()??"" : "";
            if (!activity)
            {
                var guid=item.GetProperty("id").GetGuid();
                if (guid==Guid.Empty) throw new InvalidDataException();
                rows[guid]=new(guid,"user",
                    Field("displayName"),Field("userPrincipalName"),Field("mail"),Username:usernames && item.TryGetProperty("identities",out var ids)?
                        string.Join(", ",ids.EnumerateArray().Where(i=>i.GetProperty("signInType").GetString()?.Equals("userName",StringComparison.OrdinalIgnoreCase)==true)
                            .Select(i=>i.GetProperty("issuerAssignedId").GetString())):"");
                continue;
            }
            if (!Guid.TryParse(Field("appId"),out var app) || app!=id ||
                !item.TryGetProperty("status",out var status) || status.ValueKind!=JsonValueKind.Object ||
                !status.TryGetProperty("errorCode",out var error) || error.ValueKind!=JsonValueKind.Number || error.GetInt32()!=0 ||
                !Guid.TryParse(Field("userId"),out var user) || user==Guid.Empty) continue;
            var time=item.GetProperty("createdDateTime").GetDateTimeOffset();
            if (time<start || time>end || Field("id")=="" || !events.Add(Field("id"))) continue;
            var stamp=Stamp(time);
            rows.TryGetValue(user,out var previous);
            var latest=previous!=null && string.CompareOrdinal(previous.Latest,stamp)>0 ? previous :
                new ReportRow(user,"user",Field("userDisplayName"),Field("userPrincipalName"),"",Latest:stamp);
            rows[user]=latest with { Successes=(previous?.Successes??0)+1 };
        }
        ct.ThrowIfCancellationRequested();
        return new(Tenant.Id,kind,id,activity ? Stamp(start) : "",Stamp(end),rows.Values.OrderBy(r=>r.DisplayName).ThenBy(r=>r.Id).ToArray());
    }
}

public partial class MainWindow
{
    DirectoryReport? report;
    int ReportDays=>DaysChoice.SelectedIndex switch {0=>1,2=>30,_=>7};
    void SetupReports()
    {
        ReportKind.ItemsSource=ScriptExport.Tools.Where(t=>t.Input==ScriptInput.Report);
        ReportKind.SelectionChanged+=(_,_)=>{ ReportId.Clear(); ConfigurePickers(); ResetReport(); };
        DaysChoice.SelectionChanged+=(_,_)=>ResetReport();
        ReportId.TextChanged+=(_,_)=>ResetReport();
        ReportTable.SelectionChanged+=(_,_)=>ReportInspect.IsEnabled=graph!=null && ReportTable.SelectedItem is ReportRow {Type:"user"};
        ReportTable.MouseDoubleClick+=(_,e)=>{if(e.OriginalSource is FrameworkElement {DataContext:ReportRow})InspectReportRow(ReportInspect,e);};
        ReportKind.SelectedIndex=0;
    }

    void UsernameReportChanged(object sender,System.Windows.RoutedEventArgs e)=>ResetReport();
    void FilterCustomers(object sender,RoutedEventArgs e)
    {
        if(report is not {Kind:Goal.TenantUsers} data)return;
        string term=ReportSearch.Text.Trim();
        ReportTable.ItemsSource=data.Rows.Where(r=>$"{r.DisplayName} {r.Mail} {r.Principal} {r.Id} {r.Username}"
            .Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
    }
    void ResetReport()
    {
        if (ReportKind.SelectedItem is not Tool tool) return;
        report=null;
        ReportTable.ItemsSource=null;
        ReportSummary.Text="";
        ReportCsv.IsEnabled=false;
        ReportScript.Tag=tool;
        ReportBlank.Visibility=Visibility.Visible;
        RunReport.IsEnabled=graph!=null;
        ReportPrompt.Text=graph==null ? "Connect a tenant to run this report" : "Run the report to preview results";
        var signIn=tool.Id==Goal.AppSignIns;
        ReportUsername.Visibility=tool.Id==Goal.TenantUsers?Visibility.Visible:Visibility.Collapsed;
        ReportSearch.Visibility=ReportUsername.Visibility;
        ReportSearch.Clear();
        ReportUsernameColumn.Visibility=tool.Id==Goal.TenantUsers && ReportUsername.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        ReportFilter.Visibility=tool.Id==Goal.TenantUsers ? Visibility.Collapsed : Visibility.Visible;
        DaysPanel.Visibility=signIn ? Visibility.Visible : Visibility.Collapsed;
        ReportIdLabel.Text="Application";
        for(int i=3;i<7;i++) ReportTable.Columns[i].Visibility=(i>=5)==signIn ? Visibility.Visible : Visibility.Collapsed;
        ReportHelp.Text=tool.Id switch {
            Goal.TenantUsers=>"All current user objects, including guests and disabled accounts. Contact mail can be blank.",
            _=>"One row per user with a successful sign-in to this client. Coverage depends on Graph licensing, roles and log retention."
        };
    }

    Guid? ReportTarget(bool required)
    {
        if (((Tool)ReportKind.SelectedItem).Id==Goal.TenantUsers) return null;
        if (!required && string.IsNullOrWhiteSpace(ReportId.Text)) return null;
        if (!Guid.TryParse(ReportId.Text,out var id) || id==Guid.Empty) throw new InvalidDataException("Select a result or enter a valid "+ReportIdLabel.Text.ToLowerInvariant()+" ID.");
        return id;
    }

    async void LoadReport(object sender,RoutedEventArgs e)
    {
        if (graph is not { } directory) return;
        ResetReport();
        await Busy("Reading directory pages…",async ct=>{
            try
            {
                var result=await directory.Report(((Tool)ReportKind.SelectedItem).Id,ReportTarget(true),ReportDays,
                    n=>Status.Text=$"Read {n:N0} records…",ct,ReportUsername.IsChecked==true);
                ct.ThrowIfCancellationRequested();
                PresentReport(result);
                Status.Text="Report ready. Review the results before exporting.";
            }
            catch (InvalidDataException) { Status.Text="Check the report ID and returned directory data. No partial report saved."; }
            catch (GraphError error) { Status.Text=$"Report failed (HTTP {error.Status}). Check the ID, consent, directory role and licensing."; }
        });
    }

    internal void PresentReport(DirectoryReport result)
    {
        report=result;
        ReportTable.ItemsSource=result.Rows;
        FilterCustomers(this,new());
        ReportSummary.Text=(result.Rows.Length==1 ? "1 row" : $"{result.Rows.Length:N0} rows")+"   •   "+
            (result.From=="" ? result.Until : $"{result.From} – {result.Until}");
        ReportBlank.Visibility=result.Rows.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        ReportPrompt.Text="No matching records returned";
        ReportCsv.IsEnabled=true;
    }

    void SaveReport(object sender,RoutedEventArgs e)
    {
        if (report==null || graph?.Tenant.Id!=report.Tenant) return;
        var dialog=new SaveFileDialog { Filter="CSV|*.csv", FileName=$"{report.Kind}-{report.Tenant}-{DateTime.Now:yyyyMMdd-HHmmss}.csv" };
        if (dialog.ShowDialog(this)!=true) return;
        try {
            using var writer=new StreamWriter(dialog.FileName,false,new UTF8Encoding(true));
            report.Write(writer);
            Status.Text="Report saved. Store this file securely.";
        } catch (Exception) { Status.Text="Unable to save report. Check the destination."; }
    }
}
