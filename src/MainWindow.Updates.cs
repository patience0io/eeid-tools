using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Checks")]

namespace Eeid;

public partial class MainWindow
{
    Import? updateFile;
    UpdateMap? reviewedMap;
    UpdateRow[] updates = [];
    readonly List<(ComboBox Field, ComboBox Name, ComboBox Type)> bindings = [];
    Dictionary<string,UpdateField> customFields=[];
    string[] UpdateTargets()=>["Ignore","Username",..UpdateField.ForFiles,..customFields.Keys,"Directory extension"];

    internal void SetAttributes(IEnumerable<UpdateField> fields,bool reset=false)
    {
        var old=customFields;
        customFields=fields.Where(f=>f.Extension && f.Supported).ToDictionary(f=>"Custom · "+f.Name[43..]);
        LoadAttributes.Visibility=LoadGroupAttributes.Visibility=graph==null?Visibility.Collapsed:Visibility.Visible;
        LoadAttributes.Content=LoadGroupAttributes.Content=customFields.Count==0?"Find custom attributes":"Refresh attributes";
        AttributeNote.Text=(customFields.Count>0?"Custom fields include their detected type. ":"")+
            "Choose Directory extension for a full Graph name or to look up another app by client ID.";
        var group=GroupField.Text;
        GroupField.ItemsSource=UpdateField.Standard.Keys.Concat(customFields.Keys).ToArray();
        GroupField.Text=(reset && group.StartsWith("extension_",StringComparison.Ordinal) ||
            old.ContainsKey(group) && old[group]!=customFields.GetValueOrDefault(group))?"":group;
        var targets=UpdateTargets();
        foreach(var (field,name,type) in bindings)
        {
            var selected=field.SelectedItem as string??"Ignore";
            if(reset)
            {
                name.ItemsSource=null;
                name.Text="";
                if(selected=="Directory extension") selected="Ignore";
            }
            field.ItemsSource=targets;
            field.SelectedItem=old.ContainsKey(selected) && old[selected]!=customFields.GetValueOrDefault(selected)?"Ignore":selected;
            if(selected=="Directory extension" && customFields.Values.FirstOrDefault(f=>f.Name==name.Text) is {} known)
                type.SelectedItem=known.Type;
        }
        if(file!=null)MatchExtras(reset);
    }

    async void FindCustom()
    {
        await Busy("Finding custom user attributes…",ct=>ReadAttributes(ct,true));
        DrawScreen();
    }

    async void ReloadAttributes(object sender,RoutedEventArgs e)=>
        await Busy("Finding custom user attributes…",ct=>ReadAttributes(ct,true));

    async Task ReadAttributes(CancellationToken ct,bool interactive)
    {
        if(graph==null)return;
        try
        {
            var fields=await graph.FindAttributes(ct,interactive);
            ct.ThrowIfCancellationRequested();
            SetAttributes(fields);
            Status.Text=fields.Length==0?"No supported user attributes found in b2c-extensions-app.":
                $"Custom attributes found  ·  {fields.Length}. Choose a Custom entry in the attribute list.";
        }
        catch(InvalidDataException ex){Status.Text=ex.Message;}
        catch(Exception ex) when(ex is GraphError or Microsoft.Identity.Client.MsalException)
        { Status.Text="Custom attributes unavailable. Check Application.Read.All and choose Find custom attributes."; }
    }

    string updateName="";
    string? updateIssue;

    void ClearUpdateFile()
    {
        updateFile = null;
        updateIssue = null;
        bindings.Clear();
        FieldRows.Children.Clear();
        MatchColumn.ItemsSource = null;
        UpdateFileName.Text = "Use a header row and one record per user.";
        ResetChanges();
    }

    void ResetChanges()
    {
        updates = [];
        (earlier,ran) = (0,default);
        reviewedMap = null;
        DiffTable.ItemsSource = null;
        PreviewUpdates.Visibility = Visibility.Visible;
        MapPane.Visibility = guide==null?Visibility.Visible:Visibility.Collapsed;
        EditUpdates.Visibility = Visibility.Collapsed;
        DiffTable.Visibility = guide==null?Visibility.Collapsed:Visibility.Visible;
        UpdateExport.IsEnabled = false;
        DrawCommit();
        DrawUpdateLeftover();
        UpdateScript.IsEnabled = PreviewUpdates.IsEnabled = updateFile != null;
        PreviewUpdates.Content = graph == null ? "Validate file" : "Preview changes";
        UpdateSummary.Text = "";
        UpdateStep.Text = "01   /   MATCH & MAP";
        UpdateAccess();
    }

    async void ChooseUpdates(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter="CSV files|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        LoadUpdateFile(dialog.FileName);
    }

    internal async void LoadUpdateFile(string path)
    {
        ClearUpdateFile();
        await Busy("Reading CSV…", async ct =>
        {
            try
            {
                var loaded = await Task.Run(() => Import.Read(path), ct);
                if(graph!=null && inventory==null && customFields.Count==0)
                    await ReadAttributes(ct,false);
                ct.ThrowIfCancellationRequested();
                LoadUpdates(loaded, Path.GetFileName(path));
                Status.Text = loaded.Records.Count==1?"1 row loaded.":$"{loaded.Records.Count:N0} rows loaded.";
            }
            catch (Exception ex) when(!ct.IsCancellationRequested) { Status.Text = updateIssue = Import.Explain(ex); }
        });
        DrawScreen();
    }

    internal void LoadUpdates(Import loaded, string filename)
    {
        updateFile = loaded;
        updateName = filename;
        UpdateFileName.Text = $"{filename}   •   Records   {loaded.Records.Count:N0}";
        MatchColumn.ItemsSource = loaded.Headers;
        var targets = UpdateTargets();
        foreach (var header in loaded.Headers)
        {
            var row = new DockPanel { Margin=new Thickness(0,0,0,6) };
            var label = new TextBlock { Text=header, ToolTip=header, Width=166, VerticalAlignment=VerticalAlignment.Center,
                TextWrapping=TextWrapping.NoWrap, TextTrimming=TextTrimming.CharacterEllipsis };
            var field = new ComboBox { ItemsSource=targets, Width=182, SelectedIndex=0 };
            var type = new ComboBox { ItemsSource=new[] { "String","Integer","Boolean" }, Width=100, SelectedIndex=0 };
            var name = new ComboBox { IsEditable=true, IsTextSearchEnabled=false, ToolTip="Full extension name or owning app client ID" };
            var lookup = new Button { Content="Look up", Style=(Style)Resources["Quiet"], Padding=new Thickness(10,6,10,6) };
            lookup.Click += async (_, _) => await Lookup(name);
            name.SelectionChanged += (_, _) =>
            {
                if (name.SelectedItem is UpdateField definition) type.SelectedItem = definition.Type;
            };
            name.DisplayMemberPath = "Name";
            System.Windows.Automation.AutomationProperties.SetName(field, header + " target");
            System.Windows.Automation.AutomationProperties.SetName(name, header + " extension name");
            System.Windows.Automation.AutomationProperties.SetName(type, header + " extension type");
            field.SelectionChanged += (_, _) =>
            {
                bool manual=field.SelectedItem as string=="Directory extension";
                var picked=customFields.GetValueOrDefault(field.SelectedItem as string??"");
                lookup.Visibility = name.Visibility = manual ? Visibility.Visible : Visibility.Collapsed;
                type.Visibility=manual || picked!=null ? Visibility.Visible : Visibility.Collapsed;
                type.IsEnabled=manual;
                field.Width=picked==null?182:300;
                field.ToolTip=picked==null?null:picked.Type+" · "+picked.Name;
                if(picked!=null) type.SelectedItem=picked.Type;
                UpdateAccess();
            };
            lookup.Visibility = type.Visibility = name.Visibility = Visibility.Collapsed;
            DockPanel.SetDock(lookup, Dock.Right);
            DockPanel.SetDock(type, Dock.Left);
            row.Children.Add(label);
            row.Children.Add(field);
            row.Children.Add(lookup);
            row.Children.Add(type);
            row.Children.Add(name);
            bindings.Add((field, name, type));
            FieldRows.Children.Add(row);
            var normalized = header.Replace(" ","");
            var standard = UpdateField.Standard.Keys.FirstOrDefault(n => n.Equals(normalized, StringComparison.OrdinalIgnoreCase));
            if(normalized.Equals("Username",StringComparison.OrdinalIgnoreCase))field.SelectedItem="Username";
            else if (standard != null) field.SelectedItem = standard;
            else if (FieldAliases.TryGetValue(normalized,out var alias)) field.SelectedItem = alias;
            else if (customFields.Keys.FirstOrDefault(k=>k[9..].Equals(normalized,StringComparison.OrdinalIgnoreCase)) is {} friendly) field.SelectedItem = friendly;
            else if (header.StartsWith("extension_", StringComparison.Ordinal))
            {
                var known=customFields.FirstOrDefault(p=>p.Value.Name==header);
                field.SelectedItem=known.Key??targets[^1];
                if(known.Key==null) name.Text = header;
            }
        }
        var key = Array.FindIndex(loaded.Headers, h => h.ToLowerInvariant() is "id" or "objectid" or "userid");
        MatchKind.SelectedIndex = key >= 0 ? 0 : 1;
        MatchColumn.SelectedIndex = key >= 0 ? key : Array.FindIndex(loaded.Headers, h => h.ToLowerInvariant() is "email" or "mail" or "signinemail");
        RefreshMatch();
        ResetChanges();
    }

    async Task Lookup(ComboBox name)
    {
        if (graph == null) { Status.Text = "Connect a tenant to look up extensions, or enter the full name and type offline."; return; }
        if (!Guid.TryParse(name.Text.Trim(), out var appId))
        {
            Status.Text = "Enter the extension owner's application (client) GUID in the extension box, then choose Look up.";
            return;
        }
        await Busy("Checking user extension definitions…", async ct =>
        {
            try
            {
                await graph.AuthorizeUpdates(true, false, ct);
                var options = await graph.Extensions(appId, ct);
                name.ItemsSource = options;
                name.Text = "";
                Status.Text = options.Length == 0 ? "No supported cloud user extensions found." : "Select a directory extension to fill its type.";
            }
            catch (GraphError) { Status.Text = "Check the extension owner's client ID, tenant and Application.Read.All consent."; }
        });
        if (name.Items.Count > 0) name.IsDropDownOpen = true;
    }

    void RefreshMatch()
    {
        for (int i=0; i<bindings.Count; i++)
        {
            bindings[i].Field.IsEnabled = i != MatchColumn.SelectedIndex;
            if (!bindings[i].Field.IsEnabled) bindings[i].Field.SelectedIndex = 0;
        }
    }

    internal UpdateMap CurrentMap()
    {
        var fields = new List<UpdateField>();
        for (int i=0; i<bindings.Count; i++)
        {
            var (field,name,type) = bindings[i];
            if (field.SelectedIndex <= 0) continue;
            if(customFields.TryGetValue((string)field.SelectedItem,out var custom))
            {
                fields.Add(custom with{Column=i});
                continue;
            }
            if (field.SelectedItem as string == "Directory extension" && !name.Text.Trim().StartsWith("extension_", StringComparison.Ordinal))
                throw new InvalidDataException($"Choose or enter the full directory extension name for column {i+1}.");
            fields.Add(field.SelectedItem as string == "Directory extension"
                ? new(i, name.Text.Trim(), (string)type.SelectedItem)
                : new(i, (string)field.SelectedItem));
        }
        return new(MatchColumn.SelectedIndex, MatchKind.SelectedIndex == 0, fields.ToArray());
    }

    void EditMapping(object sender, RoutedEventArgs e)
    {
        ResetChanges();
        Status.Text = "Review mappings and preview again before applying.";
    }

    async void PreviewChanges(object sender, RoutedEventArgs e)
    {
        ResetChanges();
        try
        {
            reviewedMap = CurrentMap();
            updates = reviewedMap.Prepare(updateFile!);
        }
        catch (InvalidDataException ex) { Status.Text = ex.Message; return; }
        SkipUpdated();
        if (graph != null) await RunUpdates(false);
        else
        {
            ShowChanges(false, false);
            Status.Text = "The file looks fine. Connect a tenant to compare current values, or save a script to run yourself.";
        }
    }

    async Task RunUpdates(bool apply)
    {
        CommitUpdates.IsEnabled = false;
        await Busy(apply?"Updating people…":"Comparing people…", async ct =>
        {
            var map=reviewedMap!;
            using var record=apply && updates.Length>=Bulk.From?new RunFile(Scripts.Runs,"update",updateFile!.Digest,UpdateKey(map),graph!.Tenant.Id):null;
            Outcome outcome;
            Awake.Keep(true);
            try
            {
                outcome=await new Updates(graph!, map){Reading=Paced("Reading everyone in the tenant"),
                    Saved=apply?r=>{if(r.Status=="Updated")record?.Add(r.Record,r.Status,r.Id);}:null}.Run(updates, apply, Paced(apply ? "Updating people" : "Comparing people"), ct, apply?UpdateTurn:int.MaxValue);
            }
            catch (InvalidDataException ex) { Status.Text = ex.Message; return; }
            catch (GraphError ex) { Status.Text = $"Check tenant, application ID and delegated permissions (HTTP {ex.Status})."; return; }
            finally { Awake.Keep(false); }
            if(apply && updates.All(r=>r.Status!="Ready"))record?.Finish();
            ran=apply?ran+outcome.Time:default;
            LogResult(updates.Select(r=>r.Status));
            bool ready = ShowChanges(apply, !apply && (ct.IsCancellationRequested || outcome.Halted));
            string lost=record?.Broken==true?" The app couldn’t keep a record of this run, so export the results.":"";
            Status.Text = outcome.Halted ? outcome.Why
                : ct.IsCancellationRequested ? apply ? "Stopped. Continue here, or later with the same file."+lost : "Stopped. Check the file again to continue."
                : apply && ready ? "The first ones are updated. Look at them in Entra, then update the others."+lost
                : apply ? "Export results. Review conflicts and verify unknown writes before a new preview."
                : ready ? "Only Ready changes will be applied. Hover over a cell for its full value."
                : "No eligible run. Check skipped records and resolve directory errors before retrying.";
        },apply?KeepOpen:null);
    }

    bool ShowChanges(bool applied, bool stopped)
    {
        UpdateStep.Text = applied ? "03   /   RESULTS" : "02   /   REVIEW";
        MapPane.Visibility = PreviewUpdates.Visibility = Visibility.Collapsed;
        EditUpdates.Visibility = DiffTable.Visibility = Visibility.Visible;
        UpdateExport.IsEnabled = true;
        // One person who can't be read doesn't hold up the others.
        bool ready = graph != null && !stopped && updates.Any(r => r.Status == "Ready");
        DrawCommit(ready);
        DrawUpdateLeftover(applied);
        UpdateSummary.Text = graph == null ? "Local validation only" :
            $"Records   {updates.Length:N0}   •   {(applied ? "Updated" : "Ready")}   {updates.Count(r => r.Status == (applied ? "Updated" : "Ready")):N0}";
        DiffTable.ItemsSource = updates.SelectMany(r =>
        {
            var fields = r.Changes ?? r.Values.Select(p => new Change(p.Key, null, p.Value)).ToArray();
            return fields.DefaultIfEmpty().Select(c => new { r.Record, r.Key, Attribute=c?.Name,
                Before=r.Changes == null ? "—" : c == null ? "" : c.Before?.ToString() ?? "(unset)",
                After=c?.After, r.Status, r.Id });
        }).ToArray();
        return ready;
    }

    void DrawCommit(bool ready=false)
    {
        CommitUpdates.IsEnabled=ready;
        int waiting=updates.Count(r=>r.Status=="Ready"),turn=UpdateTurn;
        CommitUpdates.Content=!ready?"Update people   →":turn<waiting?$"Update the first {turn}   →":Counted(updates.Any(r=>r.Status=="Updated")?"Update the other":"Update",waiting,"person","people")+"   →";
        CommitUpdates.ToolTip=ready?null:graph==null?ConnectFirst:"Nobody on this list is ready to be updated.";
    }

    async void ApplyUpdates(object sender, RoutedEventArgs e)
    {
        if (graph == null || !CommitUpdates.IsEnabled || reviewedMap == null) return;
        int all = updates.Count(r => r.Status == "Ready");
        var ready = updates.Where(r => r.Status == "Ready").Take(UpdateTurn).ToArray();
        string first = ready.Length < all ? "the first " : "";
        if (Overlaps(graph, ready.SelectMany(r => new[] { r.Key, r.Id?.ToString() }))) return;
        if (!Confirm(graph.Tenant, $"Update {first}{ready.Length:N0} users?", $"Update {first}{ready.Length:N0} users",
            (first == "" ? "" : OthersWait + "\n\n") + $"{ready.Sum(r => r.Changes!.Length):N0} field changes. {updates.Length-all:N0} records skipped. Changed identities or values will be flagged for review." + (first == "" ? HowLong(ready.Length) : ""))) return;
        await RunUpdates(true);
    }

    void SaveUpdates(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName=$"eeid-updates-{DateTime.Now:yyyyMMdd-HHmmss}.csv", Filter="CSV files|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var output = new StreamWriter(dialog.FileName);
            output.WriteLine("TenantId,Record,UserId,Status,Attributes");
            foreach (var row in updates)
                output.WriteLine($"{graph?.Tenant.Id},{row.Record},{row.Id},{row.Status},{string.Join("|", row.Changes?.Select(c => c.Name) ?? [])}");
            Status.Text = "Results saved. Original and proposed profile values are omitted.";
        }
        catch (Exception) { Status.Text = "Unable to save report. Check file access."; }
    }
}
