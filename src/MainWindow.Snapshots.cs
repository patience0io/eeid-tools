using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eeid.Archive;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// One setup to save a tenant's settings, see what changed, and put settings back.
public partial class MainWindow
{
    enum SnapshotTask { None, Save, Compare, Recover }
    sealed class SnapshotPlan
    {
        internal SnapshotTask Task;
        internal Areas Areas=Areas.Everything;
        internal TenantConfig? First,Second;
        // Null until chosen. True compares with the connected tenant.
        internal bool? Live;
        internal string Saved="",Issue="";
        internal bool Applied;
    }

    SnapshotPlan snap=new();
    ConfigPlan? livePlan,displayedPlan;
    static readonly (Areas Area,string Icon,string Title,string Detail)[] SnapshotAreas=[
        (Areas.Branding,"\uE790","Company branding","Colors, text, images and custom CSS in every language."),
        (Areas.Flows,"\uE8AB","User flows","Sign-up questions, sign-in methods and linked apps."),
        (Areas.Authentication,"\uE715","Email codes","Whether customers can use a code from their email."),
        (Areas.Apps,"\uE74C","Apps","Addresses, assigned groups, theme, roles and permissions. No secrets.")];

    void SetupSnapshots()
    {
        ConfigGrid.SelectionChanged+=(_,_)=>ShowDifference.IsEnabled=ConfigGrid.SelectedItem is ConfigChange;
        ConfigAll.Click+=(_,_)=>ListChanges();
        ConfigSave.Tag=ScriptExport.For(Goal.ImportConfig);
    }

    void StartSnapshots(object sender,RoutedEventArgs e)=>StartSnapshots(Areas.Everything);

    void Snapshots(object sender,RoutedEventArgs e)=>StartSnapshots(currentPage==NavBranding?Areas.Branding:currentPage==NavAuthentication?Areas.Flows|Areas.Authentication:
        currentPage==NavApplications?Areas.Apps:Areas.Everything);

    internal void StartSnapshots(Areas areas)
    {
        snap=new(){Areas=areas};
        ClearComparison();
        bool Reads()=>snap.Task is SnapshotTask.Compare or SnapshotTask.Recover;
        OpenGuide(new("Configuration","Snapshots & recovery",[
            new("Start","What do you want to do?","A snapshot is one file with your tenant’s settings. Microsoft’s own backup doesn’t cover external tenants.",body=>{
                void Pick(SnapshotTask task)
                {
                    if(snap.Task==task)return;
                    snap.Task=task;
                    ClearComparison();
                }
                Choice(body,"\uE74E","Save a snapshot","Keep a copy before a change, or on a regular basis.",snap.Task==SnapshotTask.Save,()=>Pick(SnapshotTask.Save));
                Choice(body,"\uE8AB","Compare","See what changed since a snapshot, or how two tenants differ. Changes nothing.",snap.Task==SnapshotTask.Compare,()=>Pick(SnapshotTask.Compare));
                Choice(body,"\uE777","Recover or copy settings","Put settings back from a snapshot, or copy them to another tenant. You approve every change first.",snap.Task==SnapshotTask.Recover,()=>Pick(SnapshotTask.Recover));
            }){Needs=()=>snap.Task==SnapshotTask.None?"Choose an option":snap.Task!=SnapshotTask.Compare && graph==null?"Connect a tenant to continue":null},
            new("Settings","What should it include?","Customers, passwords and secrets are never saved.",DrawSnapshotAreas)
                {Included=()=>snap.Task==SnapshotTask.Save,Next="Save snapshot…",Needs=AreaNeeds,Leave=SaveSnapshotFile},
            new("Saved","Your snapshot is saved","",DrawSaved){Included=()=>snap.Task==SnapshotTask.Save,Next="Finish"},
            new("Snapshot","Which snapshot?","Choose a file that was saved here or by the snapshot script.",DrawFirst)
                {Included=Reads,Needs=()=>snap.First==null?"Choose a snapshot":snap.Task==SnapshotTask.Recover && (snap.First.Included & Areas.All)==0?"Choose a snapshot with other settings":null},
            new("Compare with","What do you want to compare it with?","",DrawSecond)
                {Included=()=>snap.Task==SnapshotTask.Compare,Needs=()=>snap.Live==null || snap.Live==false && snap.Second==null?"Choose an option":snap.Live==true && graph==null?"Connect a tenant to continue":null},
            new("Settings","Which settings?","",DrawSnapshotAreas){Included=Reads,Needs=AreaNeeds},
            new("Result","","Differences are listed first. Select one to see the details."){Included=Reads,Page=ConfigPage,Enter=()=>_=RunComparison()}
        ]){Need=SnapshotNeed,Closed=()=>{ClearComparison();snap=new();},
            TenantChanged=cleared=>{
                // A chosen snapshot stays, so settings can go from one tenant to the next.
                ClearComparison();
                if(cleared && snap.Task==SnapshotTask.Save)guide!.Current=guide.Included[0];
            }});
    }

    AccessNeed? SnapshotNeed()
    {
        if(snap.Task==SnapshotTask.None || snap.Task==SnapshotTask.Compare && snap.Live!=true)return null;
        var chosen=Chosen;
        List<string> read=[],write=[];
        if(chosen.HasFlag(Areas.Branding))write.Add("OrganizationalBranding.ReadWrite.All");
        if(chosen.HasFlag(Areas.Flows)){read.Add("EventListener.Read.All");write.Add("EventListener.ReadWrite.All");}
        if(chosen.HasFlag(Areas.Authentication)){read.Add("Policy.Read.AuthenticationMethod");write.Add("Policy.ReadWrite.AuthenticationMethod");}
        if(chosen.HasFlag(Areas.Apps))read.AddRange(["Application.Read.All","EventListener.Read.All","IdentityProvider.Read.All","OrganizationalBranding.Read.All"]);
        if(AppToRead is {} app)read.AddRange([..app.Mfa?["Policy.Read.All"]:Array.Empty<string>(),..app.Consent?["Directory.Read.All"]:Array.Empty<string>()]);
        return new(snap.Task==SnapshotTask.Save?"Save a snapshot":snap.Task==SnapshotTask.Compare?"Compare tenants":"Recover settings",[..read.Distinct()],snap.Task==SnapshotTask.Recover?[..write]:[]);
    }

    // A file with one app is compared with only that app, including the optional parts that it holds.
    AppChoice? AppToRead
    {
        get
        {
            if(snap.Task!=SnapshotTask.Compare || snap.First is not {OnlyApp:{Length:>0} name} first || JsonNode.Parse(first.Json)!["apps"]![0] is not {} app)return null;
            var holds=AppList.Holds(app);
            return new(app["id"]!.ToString(),name,holds.Contains(AppList.Mfa),holds.Contains(AppList.Delegated));
        }
    }

    // Settings that every chosen file holds. Recovery leaves out apps.
    Areas Available=>(snap.Task==SnapshotTask.Save?Areas.Everything:snap.First?.Included??Areas.None) & (snap.Task==SnapshotTask.Compare && snap.Live==false?snap.Second?.Included??Areas.None:Areas.Everything) &
        (snap.Task==SnapshotTask.Recover?Areas.All:Areas.Everything);
    Areas Chosen=>snap.Areas & Available;
    string? AreaNeeds()=>Chosen==Areas.None?"Choose at least one":graph==null && (snap.Task!=SnapshotTask.Compare || snap.Live==true)?"Connect a tenant to continue":null;

    void DrawSnapshotAreas(StackPanel body)
    {
        var grid=CardGrid(body,2);
        foreach(var (area,icon,title,detail) in SnapshotAreas)
        {
            bool offered=Available.HasFlag(area);
            string note=offered?"":area==Areas.Apps && snap.Task==SnapshotTask.Recover?"Apps can only be compared":snap.Task==SnapshotTask.Recover || snap.Live==true?"Not in this snapshot":"Not in both snapshots";
            Option(grid,icon,title,detail,offered && snap.Areas.HasFlag(area),on=>{snap.Areas=on?snap.Areas|area:snap.Areas&~area;ClearComparison();DrawScreen();UpdateAccess();},note,offered:offered);
        }
        if(snap.Task!=SnapshotTask.Save)return;
        Tip(body,"Keep the file private. It holds your tenant’s IDs and settings.");
        Action(Actions(body,10),"Save as PowerShell…",()=>SaveScript(new Button{Tag=ScriptExport.For(Goal.ExportConfig)},new()));
        Words(body,"The script asks you to sign in each time"+(Chosen.HasFlag(Areas.Apps)?", and leaves out apps.":"."),top:4);
    }

    // Shows a snapshot the same way everywhere: whose it is, when, and what is inside.
    WrapPanel DrawSnapshot(StackPanel body,TenantConfig snapshot)
    {
        body.Children.Add(FileSummary(Titled(snapshot),snapshot.Inventory,"\uE74E"));
        var actions=Actions(body,10);
        Action(actions,"See what’s inside",()=>ShowSnapshot(snapshot));
        return actions;
    }

    static string Titled(TenantConfig snapshot)=>$"{(snapshot.OnlyApp is {Length:>0} app?app+" in ":"")}{snapshot.TenantName}, {snapshot.Captured.ToLocalTime():d MMM yyyy, HH:mm}";

    void DrawSaved(StackPanel body)
    {
        if(snap.First is not {} saved || snap.Saved=="")return;
        body.Children.Add(FileSummary(Path.GetFileName(snap.Saved),snap.Saved));
        Heading(body,"What’s inside");
        DrawSnapshot(body,saved);
        Tip(body,"To see later what changed, come back and choose Compare. To copy these settings to another tenant, choose Recover or copy settings while connected to that tenant.");
    }

    void DrawFirst(StackPanel body)
    {
        Action(snap.First is {} first?DrawSnapshot(body,first):Actions(body,0),snap.First==null?"Choose snapshot…":"Choose another…",()=>{
            if(ReadSnapshotFile() is not {} loaded)return;
            snap.First=loaded;
            ClearComparison();
            DrawScreen();
        },quiet:snap.First!=null);
        if(snap.Issue!="")Tip(body,snap.Issue,true);
        if(snap.Task==SnapshotTask.Recover && snap.First is {} apps && (apps.Included & Areas.All)==0)
            Tip(body,"This snapshot only holds "+(apps.OnlyApp!=null?"an app":"apps")+". You can compare apps here, but not put them back. Change them in Entra.",true);
        else if(snap.Task==SnapshotTask.Recover && snap.First is {} source && graph!=null && source.TenantId!=graph.Tenant.Id)
            Tip(body,$"This snapshot is from {source.TenantName}. You are connected to {graph.Tenant.Name}, so its settings are copied there. User flows are matched by name, and new ones start without apps.",true);
    }

    void DrawSecond(StackPanel body)
    {
        var ways=CardGrid(body,2);
        Choice(ways,"\uE774",graph==null?"The connected tenant":$"{graph.Tenant.Name} now",graph==null?"Connect a tenant first.":"Reads the current settings and changes nothing.",snap.Live==true,()=>{snap.Live=true;ClearComparison();},offered:graph!=null);
        Choice(ways,"\uE8E5","Another snapshot","Compare two files without connecting.",snap.Live==false,()=>{snap.Live=false;ClearComparison();});
        if(snap.Live!=false)return;
        Heading(body,"The other snapshot");
        Action(snap.Second is {} second?DrawSnapshot(body,second):Actions(body,0),snap.Second==null?"Choose snapshot…":"Choose another…",()=>{
            if(ReadSnapshotFile() is not {} loaded)return;
            snap.Second=loaded;
            ClearComparison();
            DrawScreen();
        },quiet:snap.Second!=null);
        if(snap.Issue!="")Tip(body,snap.Issue,true);
    }

    TenantConfig? ReadSnapshotFile()
    {
        var dialog=new OpenFileDialog{Filter="Snapshot|*.json",Title="Choose a snapshot"};
        if(dialog.ShowDialog(this)!=true)return null;
        snap.Issue="";
        try{return TenantConfig.Parse(File.ReadAllText(dialog.FileName));}
        catch(InvalidDataException ex){snap.Issue=ex.Message;}
        catch(Exception){snap.Issue="Cannot read this file. Check that it isn’t open or blocked.";}
        DrawScreen();
        return null;
    }

    internal void UseSnapshots(TenantConfig first,TenantConfig? second=null)
    {
        snap.First=first;
        snap.Second=second;
        if(second!=null)snap.Live=false;
        DrawScreen();
    }

    async Task<bool> ConfigBusy(string message,Func<CancellationToken,Task> action,string? detail=null)
    {
        bool done=false;
        await Busy(message,async ct=>
        {
            try{await action(ct);done=true;}
            catch(GraphError ex){Status.Text=$"Could not read every setting ({ex.Status}). Check your access, or try fewer settings.";}
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot write the file. Check the folder permissions.";}
        },detail);
        return done;
    }

    async Task<bool> SaveSnapshotFile()
    {
        if(graph==null)return false;
        var dialog=new SaveFileDialog{Filter="Snapshot|*.json",FileName=$"snapshot-{Slug(graph.Tenant.Name)}-{DateTime.Now:yyyyMMdd-HHmm}.json"};
        if(dialog.ShowDialog(this)!=true)return false;
        return await ConfigBusy("Reading the settings…",async ct=>
        {
            var source=await graph.Capture(Chosen,ct);
            ct.ThrowIfCancellationRequested();
            await SaveSnapshot(dialog.FileName,source,ct);
            snap.First=source;
            snap.Saved=dialog.FileName;
            Status.Text="Snapshot saved.";
        });
    }

    static string Slug(string name)=>string.Concat(name.Select(c=>char.IsAsciiLetterOrDigit(c)?char.ToLowerInvariant(c):'-')).Trim('-') is {Length:>0} text?text:"tenant";

    static async Task SaveSnapshot(string path,TenantConfig snapshot,CancellationToken ct)
    {
        var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            await File.WriteAllTextAsync(temp,snapshot.Serialize(),ct);
            ct.ThrowIfCancellationRequested();
            File.Move(temp,path,true);
        }
        finally{if(File.Exists(temp))File.Delete(temp);}
    }

    // ---- The result ----

    void ClearComparison()
    {
        livePlan=displayedPlan=null;
        snap.Applied=false;
        ConfigGrid.ItemsSource=null;
        ConfigPair.Text=ConfigSummary.Text="";
        ConfigAll.IsChecked=false;
        DrawResultButtons();
    }

    bool Recovering=>displayedPlan!=null && !snap.Applied && livePlan is {Writes:not Areas.None};

    void DrawResultButtons()
    {
        ConfigReport.IsEnabled=ConfigAll.IsEnabled=displayedPlan!=null;
        ConfigScript.IsEnabled=true;
        ConfigScript.Content=displayedPlan==null || snap.Applied?"Check again":Recovering?Counted(livePlan!.Source.TenantId==livePlan.Target.TenantId?"Recover":"Copy",livePlan.Rows.Count(r=>r.Writable),"setting")+"   →":"Finish";
        ConfigSave.Visibility=Recovering?Visibility.Visible:Visibility.Collapsed;
        ConfigBlank.Visibility=ConfigGrid.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
    }

    async Task RunComparison()
    {
        ClearComparison();
        ConfigPrompt.Text="Reading the settings…";
        ConfigNote.Text="";
        if(snap.First is not {} first)return;
        if(snap.Task==SnapshotTask.Compare && snap.Live==false){PresentConfig(first,snap.Second!,false);return;}
        if(graph is not {} directory)return;
        TenantConfig? target=null;
        var plan=snap;
        if(!await ConfigBusy("Reading the current settings…",async ct=>{
            target=await directory.Capture(Chosen,ct,only:AppToRead);
            Status.Text="Nothing was changed.";
        }))
        {
            ConfigPrompt.Text="The settings could not be read";
            ConfigNote.Text=Status.Text;
            DrawResultButtons();
            return;
        }
        if(plan==snap && graph==directory && target!=null)PresentConfig(first,target,true);
    }

    internal void PresentConfig(TenantConfig first,TenantConfig target,bool live)
    {
        var plan=ConfigPlan.Compare(first,target,Chosen);
        bool recover=snap.Task==SnapshotTask.Recover;
        displayedPlan=plan;
        livePlan=live && recover?plan:null;
        // Comparing reads from then to now. Recovering reads from now to what it becomes.
        ThenColumn.Header=recover?"In the snapshot":Titled(first);
        NowColumn.Header=live?$"{target.TenantName} now":Titled(target);
        ThenColumn.DisplayIndex=recover?3:2;
        NowColumn.DisplayIndex=recover?2:3;
        ComparisonColumn.Visibility=recover?Visibility.Collapsed:Visibility.Visible;
        ActionColumn.Visibility=recover?Visibility.Visible:Visibility.Collapsed;
        ResultColumn.Visibility=Visibility.Collapsed;
        ConfigPair.Text=recover?$"{Titled(first)}   →   {target.TenantName}":$"{Titled(first)}   compared with   {(live?target.TenantName+" now":Titled(target))}";
        ConfigSummary.Text=string.Join("   ·   ",plan.Rows.GroupBy(r=>recover?r.Plan:r.Comparison).OrderBy(g=>g.Key is "Same" or "Already the same").Select(g=>$"{g.Count():N0} {ConfigChange.Count(g.Key)}"));
        if(plan.Skipped.Length>0)ConfigSummary.Text+=(ConfigSummary.Text==""?"":"\n")+"Not compared, because only one side has it: "+string.Join(", ",plan.Skipped);
        ConfigPrompt.Text=plan.Rows.Length==0?"There is nothing to compare in these settings":"No differences";
        ConfigNote.Text=plan.Rows.Length==0?"Neither side has any of the chosen settings.":"Everything you chose is the same on both sides.";
        ListChanges();
    }

    void ListChanges()
    {
        if(displayedPlan is not {} plan)return;
        ConfigGrid.ItemsSource=plan.Rows.Where(r=>ConfigAll.IsChecked==true || r.Action!="Same").OrderBy(r=>r.Action=="Same"?3:r.Writable?0:r.Action=="Manual"?1:2).ToArray();
        DrawResultButtons();
    }

    void NextFromResult(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        if(displayedPlan==null || snap.Applied)_=RunComparison();
        else if(Recovering)ApplyConfig(sender,e);
        else GuideForward(sender,e);
    }

    void SaveConfigReport(object sender,RoutedEventArgs e)
    {
        if(displayedPlan is not {} plan)return;
        var dialog=new SaveFileDialog{Filter="Comparison|*.json",FileName=$"comparison-{DateTime.Now:yyyyMMdd-HHmm}.json"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            var report=new{
                snapshot=new{plan.Source.TenantName,plan.Source.TenantId,plan.Source.Captured},
                comparedWith=new{plan.Target.TenantName,plan.Target.TenantId,plan.Target.Captured},
                settings=plan.Rows.Select(r=>new{r.Section,r.Setting,Snapshot=r.After,Other=r.Before,r.Comparison,Plan=livePlan==null?null:r.Plan,Result=r.Result==""?null:r.Result})
            };
            File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true,DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull}));
            Status.Text="Comparison saved. Keep it private, it holds tenant settings and IDs.";
        }
        catch(Exception){Status.Text="Cannot save the comparison. Check the folder permissions.";}
    }

    async void ApplyConfig(object sender,RoutedEventArgs e)
    {
        if(graph==null || livePlan is not {} plan || !Recovering || !Confirm(RecoveryDialog()))return;
        livePlan=null;
        await ConfigBusy("Putting settings back…",async ct=>
        {
            refreshNeeded=true;
            await graph.ApplyConfig(plan,ct);
        },KeepOpen);
        bool all=plan.Rows.Where(r=>r.Writable).All(r=>r.Result=="Applied");
        if(all)Status.Text="Done. Check again to see that everything matches.";
        else if(plan.Rows.Any(r=>r.Result!=""))Status.Text="Stopped partway. The Result column shows what was changed. Check again before you retry.";
        snap.Applied=true;
        ResultColumn.Visibility=Visibility.Visible;
        ConfigGrid.Items.Refresh();
        DrawResultButtons();
    }

    internal Window RecoveryDialog()
    {
        var plan=livePlan!;
        bool same=plan.Source.TenantId==plan.Target.TenantId;
        int count=plan.Rows.Count(r=>r.Writable);
        var message=$"From   {Titled(plan.Source)}\n{plan.Source.TenantId}\n\n{count:N0} setting{(count==1?"":"s")} in {string.Join(", ",plan.Rows.Where(r=>r.Writable).Select(r=>r.Section.ToLowerInvariant()).Distinct())}. Use only a snapshot you trust. New user flows start without apps, and apps that already use a changed flow are affected right away.";
        string[] risks=plan.Writes.HasFlag(Areas.Authentication)?["Change the email code setting for the whole tenant. Email verification and password reset may be affected."]:[];
        return ConfirmationDialog(graph!.Tenant,same?"Recover these settings?":$"Copy these settings to {graph.Tenant.Name}?",same?"Recover":"Copy",message,risks,
            ("Save a snapshot of today’s settings first…",()=>BackupConfig(plan)));
    }

    string BackupConfig(ConfigPlan plan)
    {
        var picker=new SaveFileDialog{Filter="Snapshot|*.json",FileName=$"before-recovery-{Slug(plan.Target.TenantName)}-{DateTime.Now:yyyyMMdd-HHmmss}.json"};
        if(picker.ShowDialog(this)!=true)return "";
        try
        {
            using var stream=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write);
            using var output=new StreamWriter(stream);
            output.Write(plan.Target.Serialize());
            return "Saved. You can recover from this file if you change your mind.";
        }
        catch(Exception){return "Not saved. Choose a new file name in a folder you can write to.";}
    }

    // ---- Look inside ----

    sealed record Part(string Name,JsonNode? Node,JsonObject? Asset=null);
    bool comparing;

    void ShowSnapshot(TenantConfig snapshot)
    {
        comparing=false;
        InspectorLabel.Text="INSIDE THE SNAPSHOT";
        var doc=JsonNode.Parse(snapshot.Serialize())!.AsObject();
        var parts=new List<Part>();
        if(doc["flows"] is JsonArray flows)
            foreach(var flow in flows)parts.Add(new("User flow  ›  "+flow!["displayName"],flow));
        if(doc["branding"] is JsonObject branding)
        {
            foreach(var (locale,settings) in Snapshot.Locales(branding))
                parts.Add(new("Company branding  ›  "+(locale=="0"?"Default":locale),settings));
            foreach(var item in branding["assets"]!.AsArray())
            {
                var info=item!.AsObject();
                var meta=info.DeepClone().AsObject();
                meta.Remove("base64");
                parts.Add(new($"File  ›  {info["field"]}{(info["locale"]!.ToString()=="0"?"":", "+info["locale"])}",meta,info));
            }
            if(branding["default"]==null)parts.Add(new("Company branding  ›  Not set up",null));
        }
        if(doc["authentication"] is JsonNode email)parts.Add(new("Email codes",email));
        if(doc["apps"] is JsonArray apps)
            foreach(var app in apps.OrderBy(a=>a!["name"]!.ToString()))parts.Add(new("App  ›  "+app!["name"],app));
        parts.Add(new("About this file",new JsonObject{["tenantId"]=snapshot.TenantId.ToString(),["capturedUtc"]=doc["capturedUtc"]?.DeepClone(),["contents"]=snapshot.Inventory}));
        SnapshotTitle.Text=Titled(snapshot);
        DisplayParts(parts);
    }

    void DisplayParts(List<Part> parts)
    {
        SnapshotParts.ItemsSource=parts;
        SnapshotParts.SelectedIndex=0;
        Shell.IsEnabled=false;
        SnapshotPanel.Visibility=Visibility.Visible;
        SnapshotParts.Focus();
    }

    void ViewDifference(object sender,RoutedEventArgs e)
    {
        if(ConfigGrid.SelectedItem is not ConfigChange row)return;
        comparing=true;
        var changes=new JsonArray([..row.Differences(row.Setting).Select(d=>new JsonObject{["setting"]=d.Path,["now"]=d.Now?.DeepClone(),["snapshot"]=d.Then?.DeepClone()})]);
        InspectorLabel.Text=(snap.Task==SnapshotTask.Recover?row.Plan:row.Comparison).ToUpperInvariant();
        SnapshotTitle.Text=row.Label;
        static JsonNode? Read(string? value)
        {
            try{return value==null?null:value[0] is '{' or '['?JsonNode.Parse(value):JsonValue.Create(value);}
            catch(Exception ex) when(ex is JsonException or IndexOutOfRangeException){return JsonValue.Create(value);}
        }
        var parts=new List<Part>();
        if(changes.Count>0)parts.Add(new("Differences",changes));
        parts.Add(new((string)NowColumn.Header,Read(row.Before)));
        parts.Add(new((string)ThenColumn.Header,Read(row.After)));
        if(livePlan!=null && row.Operation is {Method:"PATCH" or "POST"} op)parts.Add(new($"What is sent  ›  {op.Method} {op.Path}",JsonNode.Parse(op.Payload!)));
        DisplayParts(parts);
    }

    void ViewPart(object sender,SelectionChangedEventArgs e)
    {
        if(SnapshotParts.SelectedItem is not Part part)return;
        SnapshotBody.Text=part.Node?.ToJsonString(new JsonSerializerOptions(JsonSerializerOptions.Default){WriteIndented=true})??"Not there";
        SnapshotBody.ScrollToHome();
        SaveAsset.Visibility=part.Asset==null?Visibility.Collapsed:Visibility.Visible;
        SnapshotNote.Text=comparing?snap.Task==SnapshotTask.Recover?"Only settings marked “Will be” are changed. Everything else stays as it is.":"Read only. Nothing is changed.":
            part.Asset==null?"Read only.":"The file is stored in the snapshot. Save a copy to look at it.";
    }

    void ExtractAsset(object sender,RoutedEventArgs e)
    {
        if(SnapshotParts.SelectedItem is not Part{Asset:{} file})return;
        var ext=file["contentType"]!.ToString() switch{"image/png"=>"png","image/jpeg"=>"jpg","image/x-icon"=>"ico",_=>"css"};
        var picker=new SaveFileDialog{Filter=$"Branding file|*.{ext}",FileName=$"{file["locale"]}-{file["field"]}.{ext}"};
        if(picker.ShowDialog(this)!=true)return;
        try
        {
            File.WriteAllBytes(picker.FileName,Convert.FromBase64String(file["base64"]!.ToString()));
            SnapshotNote.Text="File saved.";
        }
        catch(Exception){SnapshotNote.Text="Could not save the file. Check the folder permissions.";}
    }

    void SnapshotKeys(object sender,System.Windows.Input.KeyEventArgs e)
    {
        if(e.Key==System.Windows.Input.Key.Escape){HideSnapshot(sender,e);e.Handled=true;}
    }

    void HideSnapshot(object sender,RoutedEventArgs e)
    {
        SnapshotPanel.Visibility=Visibility.Collapsed;
        SnapshotParts.ItemsSource=null;
        SnapshotBody.Clear();
        Shell.IsEnabled=true;
        if(comparing)ConfigGrid.Focus();
        else (FindNamed(GuideBody,"See what’s inside") ?? GuideNext).Focus();
    }
}
