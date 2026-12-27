using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace Eeid;

public partial class MainWindow
{
    Import? groupFile;
    GroupPlan? groupPlan;

    sealed class GroupDraft(GroupSpec spec,Action changed)
    {
        string name=spec.Name,alias=spec.Alias;
        public string Name { get=>name; set { if (name!=value) { name=value; changed(); } } }
        public string Alias { get=>alias; set { if (alias!=value) { alias=value; changed(); } } }
        public GroupSpec Snapshot()=>new(name.Trim(),alias.Trim());
    }

    readonly System.Collections.ObjectModel.ObservableCollection<GroupDraft> drafts=[];

    void DraftsChanged()
    {
        DraftCount.Text=drafts.Count==1 ? "1 group" : $"{drafts.Count:N0} groups";
        CheckScreen();
    }

    void AddGroupRow(object sender,RoutedEventArgs e)
    {
        var row=new GroupDraft(new("",""),CheckScreen);
        drafts.Add(row);
        DraftsChanged();
        GroupDrafts.ScrollIntoView(row);
    }

    void RemoveGroupRow(object sender,RoutedEventArgs e)
    {
        if (sender is Button {DataContext:GroupDraft draft} && drafts.Remove(draft)) DraftsChanged();
    }

    internal void AppendGroups(GroupSpec[] incoming)
    {
        if (drafts.Count==1 && drafts[0].Snapshot()==new GroupSpec("","")) drafts.Clear();
        foreach (var item in incoming) drafts.Add(new(item,CheckScreen));
        DraftsChanged();
    }

    void ClearDrafts()
    {
        drafts.Clear();
        AppendGroups([new("","")]);
    }

    async void ImportGroups(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog {Filter="CSV files|*.csv"};
        if (dialog.ShowDialog(this)!=true) return;
        await Busy("Reading security groups…",async ct=>{
            try
            {
                var incoming=await Task.Run(()=>GroupSpec.FromCsv(Import.Read(dialog.FileName)),ct);
                ct.ThrowIfCancellationRequested();
                AppendGroups(incoming);
                Status.Text=$"Added {incoming.Length:N0} groups. Check the names before you continue.";
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Status.Text=Import.Explain(ex); }
        });
    }

    void SaveGroupTemplate(object sender,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog {FileName="security-groups.csv",Filter="CSV files|*.csv"};
        if (dialog.ShowDialog(this)!=true) return;
        try
        {
            File.WriteAllText(dialog.FileName,"DisplayName,MailNickname\r\nCustomer Support,customer-support\r\nPartner Portal,partner-portal\r\n");
            Status.Text="Replace the example groups before importing the CSV.";
        }
        catch (Exception) { Status.Text="Could not save the group template. Check folder access."; }
    }

    void SetupGroups()
    {
        RuleOperator.ItemsSource=SmartCondition.Operators;
        RuleOperator.SelectedIndex=0;
        RuleOperator.SelectionChanged+=(_,_)=>ResetGroups();
        RuleJoin.SelectionChanged+=(_,_)=>ResetGroups();
        RuleLimit.TextChanged+=(_,_)=>ResetGroups();
        GroupField.ItemsSource = UpdateField.Standard.Keys;
        GroupType.ItemsSource = new[] { "String","Integer","Boolean" };
        GroupType.SelectedIndex = 0;
        GroupField.SelectedItem = "department";
        GroupId.TextChanged+=(_,_)=>ResetGroups();
        GroupValue.TextChanged += (_,_) => ResetGroups();
        GroupDrafts.ItemsSource=drafts;
        ClearDrafts();
        GroupField.AddHandler(TextBoxBase.TextChangedEvent, new TextChangedEventHandler((_,_) =>{
            var field=customFields.GetValueOrDefault(GroupField.Text.Trim());
            GroupType.IsEnabled=field==null;
            GroupField.ToolTip=field?.Name;
            if(field!=null) GroupType.SelectedItem=field.Type;
            else if(UpdateField.Standard.ContainsKey(GroupField.Text.Trim())) GroupType.SelectedIndex=0;
            ResetGroups();
        }));
        foreach (var box in new[] { GroupField,GroupType,GroupColumn,GroupKey })
            box.SelectionChanged += (_,_) => ResetGroups();
        foreach (var box in new[] { GroupScoped,GroupPrune })
        {
            box.Checked += (_,_) => ResetGroups();
            box.Unchecked += (_,_) => ResetGroups();
        }
        ResetGroups();
    }

    // The rule editor, for CSV lists and saved rules.
    internal void StartRule()
    {
        Home.Visibility = GroupCreate.Visibility = Visibility.Collapsed;
        GroupPage.Visibility = Visibility.Visible;
        ResetGroups();
        Status.Text = "Preview in the connected tenant or save a standalone script.";
    }

    void ClearGroups()
    {
        groupFile = null;
        GroupColumn.ItemsSource = null;
        GroupFileName.Text = "Select a user list";
        GroupId.Clear();
        pinned.Clear();
        RuleJoin.SelectedIndex=RuleOperator.SelectedIndex=0;
        RuleLimit.Text="100";
        GroupValue.Clear();
        GroupField.SelectedItem = "department";
        GroupType.SelectedIndex = 0;
        GroupPrune.IsChecked = GroupScoped.IsChecked = false;
    }

    void ResetGroups()
    {
        // The wizard keeps its own rule and preview. Hidden controls on this page must not clear them.
        if (guide != null) return;
        UpdateSmartControls();
        groupPlan = null;
        GroupTable.ItemsSource = null;
        GroupBlank.Visibility = Visibility.Visible;
        GroupBlankText.Text = "Your group preview will appear here";
        GroupReport.IsEnabled = false;
        DrawGroupApply();
        GroupSummary.Text = "";
        PlanGroups.Content = graph == null ? "Validate" : "Preview changes";
        var scoped = GroupScoped.IsChecked == true;
        if (!scoped) GroupPrune.IsChecked = false;
        GroupPrune.IsEnabled = scoped;
        TargetColumn.Visibility=Visibility.Collapsed;
        MemberIdColumn.Visibility=Visibility.Visible;
        GroupCsv.Visibility = scoped ? Visibility.Visible : Visibility.Collapsed;
        GroupHint.Text = scoped ? "Only listed users are managed. Missing values are skipped. Removals require a separate confirmation."
            : "Assigned group • adds enabled customers on demand. Review app access granted by this group.";
        GroupBanner.Text = graph == null ? "Offline   •   Connect for a directory preview" : "Preview required before applying";
    }

    async void ChooseGroupFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "CSV files|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        ResetGroups();
        groupFile = null;
        GroupColumn.ItemsSource = null;
        GroupFileName.Text = "Select a user list";
        await Busy("Reading CSV…", async ct =>
        {
            try
            {
                var file = await Task.Run(() => Import.Read(dialog.FileName), ct);
                ct.ThrowIfCancellationRequested();
                LoadGroupUsers(file,dialog.SafeFileName);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested) { Status.Text = Import.Explain(ex); }
        });
    }

    internal void LoadGroupUsers(Import file,string filename)
    {
        groupFile = file;
        GroupFileName.Text = filename;
        GroupColumn.ItemsSource = file.Headers;
        var i = Array.FindIndex(file.Headers, h => h.ToLowerInvariant() is "userid" or "objectid" or "id");
        GroupKey.SelectedIndex = i >= 0 ? 0 : 1;
        GroupColumn.SelectedIndex = i >= 0 ? i : Array.FindIndex(file.Headers,h => h.ToLowerInvariant() is "email" or "signinemail" or "mail");
        Status.Text = $"{file.Records.Count:N0} records loaded. Check the match type and column.";
    }

    GroupRequest GroupSettings()
    {
        if (!Guid.TryParse(GroupId.Text,out var id) || id==Guid.Empty) throw new InvalidDataException("Select a security group or paste its object ID.");
        bool csv = GroupScoped.IsChecked == true;
        if (csv && groupFile == null) throw new InvalidDataException("Choose a CSV to identify the managed users.");
        var first = CurrentCondition();
        return new(Goal.Reconcile,id,File:csv ? groupFile : null,Column:GroupColumn.SelectedIndex,ById:GroupKey.SelectedIndex==0,
            Attribute:first.Field,Operator:first.Operator,Expected:first.Value,Prune:GroupPrune.IsChecked==true,
            More:pinned.ToArray(),Any:RuleJoin.SelectedIndex==1,Limit:int.TryParse(RuleLimit.Text,out int limit)?limit:0);
    }

    void GroupProgress(int count,int total)
    {
        // A scan doesn't know the total before it is done.
        if(total==0)Status.Text=$"Read {count:N0} people";
        else Count(wait.Title,count,total);
    }

    async void PreviewGroups(object sender,RoutedEventArgs e)
    {
        ResetGroups();
        GroupRequest request;
        try
        {
            request = GroupSettings();
            var local = request.Validate();
            if (graph == null)
            {
                GroupTable.ItemsSource = local.Select(r => r with { Status="Offline" }).ToArray();
                GroupBlank.Visibility = local.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
                GroupBlankText.Text = "Rule validated locally. Connect to find matches.";
                Status.Text = "The rule looks fine. Connect a tenant to see who it matches, or save a script to run yourself.";
                return;
            }
        }
        catch (InvalidDataException ex) { Status.Text = ex.Message; return; }
        await RunPreview(request);
    }

    async Task RunPreview(GroupRequest request)
    {
        await Busy(request.UsesMfa?"Reading people and their MFA methods…":"Reading group and directory data…", async ct =>
        {
            try
            {
                var plan = await new Groups(graph!).Preview(request,GroupProgress,ct);
                ct.ThrowIfCancellationRequested();
                groupPlan = plan;
                GroupTable.ItemsSource = plan.Rows;
                GroupBlank.Visibility = plan.Rows.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
                GroupBlankText.Text = "No eligible users matched this rule";
                GroupSummary.Text = plan.Summary;
                GroupBanner.Text = request.Targets.Length>1 ? plan.Name : $"{plan.Name}   •   {request.GroupId}";
                DrawGroupApply(plan.CanApply);
                GroupReport.IsEnabled = plan.Rows.Length > 0;
                Status.Text = plan.CanApply ? "Review the target and actions. The plan will be checked again before writing."
                    : plan.Emptied!=null ? "Nobody matches this rule, so the group would be emptied. Check the attribute first."
                    : plan.ExceedsLimit ? "Above the change limit. Narrow the rule or review the limit." : plan.Rows.Any(r => r.Action=="Unresolved") ? "Resolve all unmatched users before applying." : "No eligible changes. Review the preview.";
            }
            catch (InvalidDataException ex) { Status.Text = ex.Message; }
            catch (GraphError ex) { Status.Text = $"Group check failed (HTTP {ex.Status}). Verify the target, tenant and permissions."; }
        });
    }

    void DrawGroupApply(bool ready=false)
    {
        GroupApply.IsEnabled=ready;
        GroupApply.Content=ready && groupPlan is {} plan?Counted("Apply",plan.Rows.Count(r=>r.Changes),"change")+"   →":"Apply changes   →";
        GroupApply.ToolTip=ready?null:graph==null?ConnectFirst:"Preview the rule first. It needs at least one change and nothing left to resolve.";
    }

    async void ApplyGroups(object sender,RoutedEventArgs e)=>await ApplyPlan();

    async Task ApplyPlan()
    {
        if (graph == null || groupPlan is not { CanApply:true } plan || !GroupApply.IsEnabled) return;
        if (plan.Request.Mode != Goal.CreateGroup && Overlaps(graph, plan.Rows.Where(r=>r.Changes).Select(r=>r.Id?.ToString()))) return;
        var target = string.Join("\n",plan.Rows.DistinctBy(r=>r.TargetId).Select(r=>$"{r.TargetName}  ·  {r.TargetId}"));
        var detail = $"{plan.Name}\n{target}\n\n{plan.Summary}";
        var removals = plan.Rows.Count(r => r.Action=="Remove");
        string[] risks=removals>0 ? [$"Remove {removals:N0} direct membership{(removals==1 ? "" : "s")}. These users may lose access to apps."] : [];
        if (!Confirm(graph.Tenant,"Apply group changes?","Apply changes",detail,risks)) return;
        DrawGroupApply();
        await Busy(plan.Request.Mode==Goal.CreateGroup?"Creating groups…":"Changing members…", async ct =>
        {
            try
            {
                refreshNeeded=true;
                await new Groups(graph).Apply(plan,GroupProgress,ct);
                GroupTable.Items.Refresh();
                var done = plan.Rows.Count(r=>r.Status=="Completed");
                Status.Text = done == plan.Rows.Count(r=>r.Changes) ? "Completed. Export the results before leaving."
                    : $"Stopped after {done:N0} changes. Verify unknown writes before previewing again.";
            }
            catch (InvalidDataException ex) { Status.Text = ex.Message; }
            catch (GraphError ex) { Status.Text = $"Group recheck failed (HTTP {ex.Status}). Verify roles and run another preview."; }
        },KeepOpen);
    }

    void ExportGroups(object sender,RoutedEventArgs e){if(groupPlan is {} plan)ExportGroups(plan);}

    void ExportGroups(GroupPlan plan)
    {
        var dialog = new SaveFileDialog { FileName=$"eeid-groups-{DateTime.Now:yyyyMMdd-HHmmss}.csv", Filter="CSV files|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var writer = new StreamWriter(dialog.FileName);
            bool create = plan.Request.Mode == Goal.CreateGroup;
            writer.WriteLine("TenantId,GroupId,Operation,Record,UserId,Action,Status"+(create ? ",DisplayName,MailNickname" : ""));
            foreach (var row in plan.Rows)
            {
                var fields=create ? $",{DirectoryReport.Cell(row.Label)},{DirectoryReport.Cell(row.Detail)}" : "";
                writer.WriteLine($"{plan.Tenant},{(create ? row.Id : row.TargetId)},{plan.Request.Mode},{row.Record},{(create ? null : row.Id)},{row.Action},{row.Status}{fields}");
            }
            Status.Text = "Results exported. Protect reports as directory data.";
        }
        catch (Exception) { Status.Text = "Unable to write the report. Check folder access."; }
    }
}
