using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eeid.Archive;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace Eeid;

// Backup & restore: export a tenant's setup, import it here or in another tenant, and see what changed.
public partial class MainWindow
{
    enum SnapshotTask { None, Save, Compare, Import, Deleted }
    enum ImportScope { All, Parts, App }

    sealed class SnapshotPlan:AccountList
    {
        internal SnapshotTask Task;
        // Customers have a file of their own, because it is encrypted. Null until chosen.
        internal bool? Customers;
        internal ImportScope Scope;
        internal Areas Areas=Areas.Everything;
        internal string App="";
        internal TenantConfig? First,Second;
        // The connected tenant as it was last read.
        internal TenantConfig? Now;
        // Null until chosen. True compares with the connected tenant.
        internal bool? Live;
        internal string Folder="",Saved="",Issue="",Undo="";
        internal bool Applied;
        internal RunTime Took;

        // What is different in another tenant. Each one is a page that only shows when it is needed.
        internal Dictionary<string,string[]> Addresses=[];
        internal Unclear[] Twins=[];
        internal (string Id,string Name,string Client)[] Providers=[];
        internal bool Policies;
        internal Answers Answers=new();
        internal readonly Dictionary<string,string> Secrets=new(StringComparer.OrdinalIgnoreCase);
        internal List<DeletedItem> Kept=[];
        internal void Forget()
        {
            (Now,Applied,Undo,Policies)=(null,false,"",false);
            (Addresses,Twins,Providers,Kept)=([],[],[],[]);
            Secrets.Clear();
        }
        TenantConfig? focused;
        // One app with everything it needs, or the whole file.
        internal TenantConfig? Source
        {
            get
            {
                if(Scope!=ImportScope.App || First==null || App=="")return First;
                return focused??=TenantConfig.Parse(Restore.Focus(First.Json,App));
            }
        }
        internal void Refocus()=>focused=null;
    }

    SnapshotPlan snap=new();
    ConfigPlan? livePlan,displayedPlan;
    DataGridTemplateColumn pickColumn=null!;
    static readonly (Areas Area,string Icon,string Title,string Detail)[] SnapshotAreas=[
        (Areas.Apps,"\uE74C","Apps","Addresses, roles, permissions, assigned groups and SAML settings."),
        (Areas.Claims,"\uE8D4","Claims and NameID","What an app is told about a customer, such as an ID of your own."),
        (Areas.Flows,"\uE8AB","User flows","Sign-up questions, sign-in methods and linked apps."),
        (Areas.Attributes,"\uE8EC","Custom attributes","The fields themselves. Their values belong to customers."),
        (Areas.Groups,"\uE902","Groups","Security groups and smart group rules. Not who is in them."),
        (Areas.Providers,"\uE77B","Identity providers","Google, Facebook, Apple and others."),
        (Areas.Extensions,"\uE968","Custom extensions","APIs that are called during sign-in and sign-up."),
        (Areas.Themes,"\uE790","Themes","Designs for single apps, with images and texts."),
        (Areas.Branding,"\uE91B","Company branding","Colors, text, images and custom CSS in every language."),
        (Areas.Authentication,"\uE715","Email codes","Whether customers can use a code from their email."),
        (Areas.Mfa,"\uE72E","MFA and sign-in policies","Conditional Access, named locations and sign-in methods.")];

    // The permissions to read and to change each part. Claims have no permission that only reads.
    static readonly Dictionary<Areas,(string[] Read,string[] Write)> SnapshotScopes=new()
    {
        [Areas.Branding]=(["Organization.Read.All"],["OrganizationalBranding.ReadWrite.All"]),
        [Areas.Flows]=(["EventListener.Read.All","Application.Read.All","IdentityUserFlow.Read.All","IdentityProvider.Read.All"],["EventListener.ReadWrite.All"]),
        [Areas.Authentication]=(["Policy.Read.AuthenticationMethod"],["Policy.ReadWrite.AuthenticationMethod"]),
        [Areas.Apps]=(["Application.Read.All","GroupMember.Read.All","EventListener.Read.All","IdentityProvider.Read.All","OrganizationalBranding.Read.All"],["Application.ReadWrite.All","AppRoleAssignment.ReadWrite.All"]),
        [Areas.Attributes]=(["IdentityUserFlow.Read.All","Application.Read.All"],["IdentityUserFlow.ReadWrite.All"]),
        [Areas.Providers]=(["IdentityProvider.Read.All"],["IdentityProvider.ReadWrite.All"]),
        [Areas.Groups]=(["GroupMember.Read.All"],["Group.ReadWrite.All"]),
        [Areas.Extensions]=(["CustomAuthenticationExtension.Read.All","EventListener.Read.All","Application.Read.All"],["CustomAuthenticationExtension.ReadWrite.All","EventListener.ReadWrite.All"]),
        [Areas.Themes]=(["OrganizationalBranding.Read.All","EventListener.Read.All","Application.Read.All"],["OrganizationalBranding.ReadWrite.All","EventListener.ReadWrite.All"]),
        [Areas.Mfa]=(["Policy.Read.All","Policy.Read.AuthenticationMethod","SignInIdentifier.Read.All","Application.Read.All","GroupMember.Read.All"],["Policy.ReadWrite.ConditionalAccess","Policy.ReadWrite.AuthenticationMethod","SignInIdentifier.ReadWrite.All"]),
        [Areas.Claims]=(["Policy.ReadWrite.ApplicationConfiguration","Application.Read.All"],[])
    };

    void SetupSnapshots()
    {
        ConfigGrid.SelectionChanged+=(_,_)=>ShowDifference.IsEnabled=ConfigGrid.SelectedItem is ConfigChange;
        // A grouped list would select its first line by itself.
        ConfigGrid.IsSynchronizedWithCurrentItem=false;
        ConfigAll.Click+=(_,_)=>ListChanges();
        ConfigSave.Tag=ScriptExport.For(Goal.ImportConfig);
        pickColumn=PickColumn("Include",nameof(ConfigChange.Chosen),nameof(ConfigChange.Writable),nameof(ConfigChange.Label),(item,on)=>{
            if(livePlan is not {} plan || snap.Applied)return;
            plan.Pick((ConfigChange)item,on);
            snap.Secrets.Clear();
            ConfigGrid.Items.Refresh();
            DrawResultButtons();
            DrawSteps();
            UpdateAccess();
        });
        ConfigGrid.Columns.Insert(0,pickColumn);
        var title=new FrameworkElementFactory(typeof(TextBlock));
        title.SetBinding(TextBlock.TextProperty,new Binding("Name"));
        title.SetValue(TextBlock.FontWeightProperty,FontWeights.SemiBold);
        title.SetValue(TextBlock.ForegroundProperty,Ink);
        title.SetValue(TextBlock.MarginProperty,new Thickness(10,14,0,6));
        // The usual template indents the rows, so they no longer line up with the column titles.
        var group=new FrameworkElementFactory(typeof(StackPanel));
        group.AppendChild(new(typeof(ContentPresenter)));
        group.AppendChild(new(typeof(ItemsPresenter)));
        var holder=new Style(typeof(GroupItem));
        holder.Setters.Add(new Setter(TemplateProperty,new ControlTemplate(typeof(GroupItem)){VisualTree=group}));
        ConfigGrid.GroupStyle.Add(new GroupStyle{HeaderTemplate=new DataTemplate{VisualTree=title},ContainerStyle=holder});
    }

    // A column of checkboxes. The page decides what a tick changes, because one choice can bring others along.
    static DataGridTemplateColumn PickColumn(string title,string on,string shown,string name,Action<object,bool> pick)
    {
        var box=new FrameworkElementFactory(typeof(CheckBox));
        box.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,new Binding(on){Mode=BindingMode.OneWay});
        box.SetBinding(VisibilityProperty,new Binding(shown){Mode=BindingMode.OneWay,Converter=new BooleanToVisibilityConverter()});
        box.SetBinding(AutomationProperties.NameProperty,new Binding(name){Mode=BindingMode.OneWay});
        box.SetValue(HorizontalAlignmentProperty,HorizontalAlignment.Center);
        box.SetValue(VerticalAlignmentProperty,VerticalAlignment.Center);
        box.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,new RoutedEventHandler((sender,_)=>{
            var item=(CheckBox)sender;
            pick(item.DataContext,item.IsChecked==true);
        }));
        return new(){Header=title,CellTemplate=new DataTemplate{VisualTree=box},Width=70};
    }

    void StartSnapshots(object sender,RoutedEventArgs e)=>StartSnapshots(Areas.Everything);

    void Snapshots(object sender,RoutedEventArgs e)=>StartSnapshots(currentPage==NavBranding?Areas.Branding|Areas.Themes:currentPage==NavAuthentication?Areas.Flows|Areas.Attributes|Areas.Providers|Areas.Extensions|Areas.Authentication:
        currentPage==NavApplications?Areas.Apps|Areas.Claims:Areas.Everything);

    internal void StartSnapshots(Areas areas)
    {
        snap=new(){Areas=areas,Scope=areas==Areas.Everything?ImportScope.All:ImportScope.Parts};
        crowd=new();
        gone=new();
        ClearComparison();
        bool Saves()=>snap.Task==SnapshotTask.Save && snap.Customers==false;
        bool Compares()=>snap.Task==SnapshotTask.Compare;
        // The chosen file decides whether this is about the setup or about customers.
        bool Imports()=>snap.Task==SnapshotTask.Import && snap.Customers!=true;
        OpenGuide(new("Configuration","Backup & restore",[
            new("Start","What do you want to do?","Microsoft’s own backup doesn’t cover external tenants, so keep your own.",body=>{
                void Pick(SnapshotTask task)
                {
                    if(snap.Task==task)return;
                    snap.Task=task;
                    snap.Customers=null;
                    ClearComparison();
                }
                var ways=CardGrid(body,2);
                Choice(ways,"\uE74E","Export or back up","Save this tenant’s setup, or its customers, to a file.",snap.Task==SnapshotTask.Save,()=>Pick(SnapshotTask.Save));
                Choice(ways,"\uE8B5","Import or restore","Undo changes in this tenant, or bring a setup to another one. You see every change first.",snap.Task==SnapshotTask.Import,()=>Pick(SnapshotTask.Import));
                Choice(ways,"\uE8AB","Compare","See what changed since a backup, or how two tenants differ. Changes nothing.",snap.Task==SnapshotTask.Compare,()=>Pick(SnapshotTask.Compare));
                Choice(ways,"\uE777","Bring back something deleted","Entra keeps people, groups and apps for 30 days after they were deleted.",snap.Task==SnapshotTask.Deleted,()=>Pick(SnapshotTask.Deleted));
            }){Needs=()=>snap.Task==SnapshotTask.None?"Choose an option":snap.Task!=SnapshotTask.Compare && graph==null?"Connect a tenant to continue":null},

            new("Export","What do you want to save?","",body=>{
                Choice(body,"\uE713","The setup","Apps, user flows, groups, branding and policies. To undo changes, or to set up another tenant the same way.",snap.Customers==false,()=>snap.Customers=false);
                Choice(body,"\uE716","Customers","Who they are, how they sign in, their groups and app roles. In an encrypted file of its own.",snap.Customers==true,()=>snap.Customers=true);
            }){Included=()=>snap.Task==SnapshotTask.Save,Needs=()=>snap.Customers==null?"Choose an option":null},
            new("Contents","What should it include?","Customers, passwords and secrets are never in this file.",DrawSnapshotAreas)
                {Included=Saves,Next="Save backup…",Needs=AreaNeeds,Leave=SaveSnapshotFile},
            new("Saved","Your backup is saved","",DrawSaved){Included=Saves,Next="Finish"},
            ..CustomerExport(()=>snap.Task==SnapshotTask.Save && snap.Customers==true),

            new("Backup","Which backup?","",DrawFirst)
                {Included=()=>Compares() || snap.Task==SnapshotTask.Import,Title=()=>snap.Task==SnapshotTask.Import?"What do you want to import?":"Which backup?",Needs=FirstNeeds},
            new("Compare with","What do you want to compare it with?","",DrawSecond)
                {Included=Compares,Needs=()=>snap.Live==null || snap.Live==false && snap.Second==null?"Choose an option":snap.Live==true && graph==null?"Connect a tenant to continue":null},
            new("Contents","Which settings?","",DrawSnapshotAreas){Included=Compares,Needs=AreaNeeds},
            new("Contents","How much of it?","Nothing changes yet. First you see what would be different.",DrawSnapshotAreas){Included=Imports,Needs=AreaNeeds,Leave=ReadDestination},
            new("Deleted","Bring these back first?","",DrawKept){Included=()=>Imports() && snap.Kept.Count>0,Move=()=>new(Counted("Bring back",snap.Kept.Count,"item"),()=>_=BringBackKept(),"Make new ones",()=>{snap.Kept.Clear();ShowScreen(guide!.After(guide.Current)!);})},
            new("Addresses","","",DrawAddresses){Included=()=>Imports() && snap.Addresses.Count>0,Title=()=>$"Which addresses does {graph?.Tenant.Name} use?"},
            new("Matches","Which ones belong together?","",DrawTwins){Included=()=>Imports() && snap.Twins.Length>0,Needs=()=>snap.Twins.All(t=>snap.Answers.Matches.ContainsKey(t.Kind+":"+t.Id))?null:"Answer each one"},
            new("Providers","","",DrawProviders){Included=()=>Imports() && snap.Providers.Length>0,Title=()=>$"Which client IDs are for {graph?.Tenant.Name}?",Needs=()=>snap.Providers.All(p=>snap.Answers.ClientIds.GetValueOrDefault(p.Id) is {Length:>0})?null:"Enter each client ID"},
            new("Accounts","Which emergency accounts are left out?","The backup has MFA policies. These accounts let you back in if one stops working for your admins.",body=>DrawAccounts(body,snap)){Included=()=>Imports() && snap.Policies,Needs=()=>snap.AccountIssue},
            new("Preview","","Untick what you don’t want. Select a line and choose View details to see exactly what is sent."){Included=Imports,Page=ConfigPage,Enter=()=>_=RunComparison()},
            new("Secrets","Which secrets are new here?","A backup never holds secrets. These stay in memory and are gone after the import.",DrawSecrets)
                {Included=()=>Imports() && !snap.Applied && livePlan?.Secrets.Any()==true,Needs=()=>livePlan?.Secrets.All(s=>snap.Secrets.GetValueOrDefault(s.Key) is {Length:>0})==true?null:"Enter each secret",Move=()=>new(ImportText+"   →",()=>_=ImportNow())},
            new("Result","","",DrawImported){Included=Imports,Title=ImportedTitle,Next="Finish"},
            ..CustomerImport(()=>snap.Task==SnapshotTask.Import && snap.Customers==true),

            new("Result","","Differences are listed first. Select one to see the details."){Included=Compares,Page=ConfigPage,Enter=()=>_=RunComparison()},
            ..DeletedScreens(()=>snap.Task==SnapshotTask.Deleted)
        ]){Need=SnapshotNeed,Closed=()=>{ClearComparison();snap=new();crowd=new();gone=new();},
            TenantChanged=cleared=>{
                // A chosen backup stays, so a setup can go from one tenant to the next.
                ClearComparison();
                snap.Answers=new();
                snap.Accounts.Clear();
                gone.Forget();
                crowd.Forget();
                if(cleared && (snap.Task is SnapshotTask.Save or SnapshotTask.Deleted))guide!.Current=guide.Included[0];
                else if(snap.Task==SnapshotTask.Import && guide!.Included.FirstOrDefault(s=>s.Name=="Backup") is {} file && Array.IndexOf(guide.Included,guide.Current)>Array.IndexOf(guide.Included,file))guide.Current=file;
            }});
    }

    AccessNeed? SnapshotNeed()
    {
        if(snap.Task==SnapshotTask.Deleted)return DeletedNeed();
        if(snap.Customers==true)return CustomerNeed();
        if(snap.Task==SnapshotTask.None || snap.Task==SnapshotTask.Save && snap.Customers==null || snap.Task==SnapshotTask.Compare && snap.Live!=true)return null;
        var parts=SnapshotScopes.Where(p=>Chosen.HasFlag(p.Key)).Select(p=>p.Value).ToArray();
        List<string> read=[..parts.SelectMany(p=>p.Read)];
        if(AppToRead is {} app)read.AddRange([..app.Mfa?["Policy.Read.All"]:Array.Empty<string>(),..app.Consent?["Directory.Read.All"]:Array.Empty<string>()]);
        // Once the changes are known, only what they need is asked for.
        string[] write=snap.Task!=SnapshotTask.Import?[]:livePlan is {} plan?Graph.WriteScopes(plan.Rows):[..parts.SelectMany(p=>p.Write).Distinct()];
        return new(snap.Task==SnapshotTask.Save?"Export the setup":snap.Task==SnapshotTask.Compare?"Compare tenants":"Import a setup",[..read.Distinct().Except(write)],write);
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

    // Settings that every chosen file holds.
    Areas Available=>snap.Task switch
    {
        SnapshotTask.Import=>snap.Source?.Restorable??Areas.None,
        // An app's own list already has its claims.
        SnapshotTask.Compare=>(snap.First?.Included??Areas.None) & (snap.Live==false?snap.Second?.Included??Areas.None:Areas.Everything) & ~Areas.Claims,
        _=>Areas.Everything
    };
    Areas Chosen=>(snap.Scope==ImportScope.Parts?snap.Areas:Areas.Everything) & Available;
    string? AreaNeeds()=>Chosen==Areas.None?"Choose at least one":snap.Scope==ImportScope.App && snap.App==""?"Choose an app":graph==null && (snap.Task!=SnapshotTask.Compare || snap.Live==true)?"Connect a tenant to continue":null;

    static (string Id,string Name)[] AppsIn(TenantConfig? file)=>file==null?[]:[..(JsonNode.Parse(file.Json)!["setup"]?["applications"] as JsonArray??[]).Select(a=>(a!["id"]!.ToString(),a["name"]?.ToString()??"")).OrderBy(a=>a.Item2,StringComparer.CurrentCultureIgnoreCase)];

    void DrawSnapshotAreas(StackPanel body)
    {
        void Scope(ImportScope scope){if(snap.Scope==scope)return;snap.Scope=scope;ClearComparison();UpdateAccess();}
        bool import=snap.Task==SnapshotTask.Import;
        var ways=CardGrid(body,import?3:2);
        Choice(ways,import?"":"\uE8B3","Everything",import?"All parts in the backup.":"Best for a backup.",snap.Scope==ImportScope.All,()=>Scope(ImportScope.All));
        Choice(ways,import?"":"\uE762","Only some parts","Choose them yourself.",snap.Scope==ImportScope.Parts,()=>Scope(ImportScope.Parts));
        var apps=import?AppsIn(snap.First):[];
        if(import)Choice(ways,"","One app","With its flow, groups, theme and claims.",snap.Scope==ImportScope.App,()=>Scope(ImportScope.App),apps.Length==0?"This backup can’t restore apps":"",offered:apps.Length>0);
        if(snap.Scope==ImportScope.App)
        {
            Heading(body,"Which app?");
            // Two apps can have the same name.
            string Shown((string Id,string Name) app)=>apps.Count(a=>a.Name==app.Name)>1?$"{app.Name}  ·  {app.Id}":app.Name;
            var list=Pick("App",apps.Select(Shown),apps.Where(a=>a.Id==snap.App).Select(Shown).FirstOrDefault(),text=>{snap.App=apps.First(a=>Shown(a)==text).Id;snap.Refocus();ClearComparison();UpdateAccess();});
            list.Width=520;
            list.HorizontalAlignment=HorizontalAlignment.Left;
            body.Children.Add(list);
        }
        if(snap.Scope==ImportScope.Parts)
        {
            Heading(body,"Which parts?");
            var grid=CardGrid(body,2);
            foreach(var (area,icon,title,detail) in SnapshotAreas)
            {
                if(area==Areas.Claims && snap.Task==SnapshotTask.Compare)continue;
                bool offered=Available.HasFlag(area);
                string note=offered?area==Areas.Claims && !import?"Reading it needs a permission that can also change it":"":import || snap.Live==true?"Not in this backup":"Not in both backups";
                Option(grid,icon,title,detail,offered && snap.Areas.HasFlag(area),on=>{snap.Areas=on?snap.Areas|area:snap.Areas&~area;ClearComparison();DrawScreen();UpdateAccess();},note,offered:offered);
            }
        }
        if(import && snap.First is {} file && file.Gaps.Length>0)Tip(body,"Not in this backup, because it couldn’t be read back then: "+string.Join(", ",file.Gaps.Select(g=>g.Title))+".",true);
        if(import && (Chosen & Areas.Mfa)!=0 && snap.Scope==ImportScope.All)Tip(body,"MFA policies that are missing start in report-only, so an import never locks anyone out.");
        if(snap.Task!=SnapshotTask.Save)return;
        if(snap.Scope==ImportScope.All)Tip(body,"To read claims and NameID, Microsoft only offers a permission that can also change them. This app just reads them here. Choose Only some parts to leave them out.");
        Tip(body,"Keep the file private. It holds your tenant’s IDs and settings.");
        Action(Actions(body,10),"Save as PowerShell…",()=>SaveScript(new Button{Tag=ScriptExport.For(Goal.ExportConfig)},new()));
    }

    // Shows a backup the same way everywhere: whose it is, when, and what is inside.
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
        if(saved.Gaps.Length>0)
        {
            Tip(body,"Some parts couldn’t be read, so they aren’t in the file. An import never treats them as empty.",true);
            body.Children.Add(GuideTable("Parts that couldn’t be read",saved.Gaps.Select(g=>new GroupLine(g.Title,g.Reason,"","Warn")).ToArray(),("Part",nameof(GroupLine.Person),1),("Why",nameof(GroupLine.Group),2)));
        }
        Fold(body,"backup.not","Not in this file","",inside=>{
            foreach(var (title,detail) in new[]{("Customers","They have a file of their own, which is encrypted. Choose Export, then Customers."),("Secrets and certificates","Make new ones after an import. The file says which apps had them."),
                ("Administrators and their roles","Set these up in each tenant."),("Custom domains","A domain belongs to one tenant at a time."),("Sign-in and audit logs","Entra keeps these for a limited time.")})
                Line(inside,title,detail);
        });
        Tip(body,"To undo changes later, choose Import or restore. To set up another tenant the same way, connect to it first.");
    }

    string? FirstNeeds()
    {
        if(snap.Task==SnapshotTask.Import && snap.Customers==true)return CustomerFileNeeds();
        if(snap.First is not {} first)return "Choose a file";
        return snap.Task!=SnapshotTask.Import?null:first.Restorable==Areas.None?"Choose a backup of the setup":graph==null?"Connect a tenant to continue":null;
    }

    void DrawFirst(StackPanel body)
    {
        bool import=snap.Task==SnapshotTask.Import;
        if(import && snap.Customers==true){DrawCustomerFile(body);return;}
        if(snap.First==null)Words(body,import?"Choose a backup of the setup, or an encrypted file with customers.":"Choose a file that was saved here or by the export script.");
        Action(snap.First is {} first?DrawSnapshot(body,first):Actions(body,0),snap.First==null?"Choose file…":"Choose another…",ChooseFirst,quiet:snap.First!=null);
        if(snap.Issue!="")Tip(body,snap.Issue,true);
        if(!import || snap.First is not {} source)return;
        if(source.Restorable==Areas.None){Tip(body,"This file only describes "+(source.OnlyApp!=null?"an app":"apps")+". You can compare it, but not import it. Save a new backup to be able to restore apps.",true);return;}
        if(graph==null)return;
        bool same=source.TenantId==graph.Tenant.Id;
        Heading(body,"What this does");
        body.Children.Add(FileSummary(same?"Undo changes in "+graph.Tenant.Name:$"Bring the setup of {source.TenantName} to {graph.Tenant.Name}",
            same?"This backup is from the tenant you are connected to.":"This backup is from another tenant. IDs are matched by name, and you say what differs, such as addresses.",same?"\uE777":"\uE8AB"));
        if(!source.Restorable.HasFlag(Areas.Apps))Tip(body,"This backup is from an older version. It can’t restore apps, groups, themes or policies.",true);
    }

    void DrawSecond(StackPanel body)
    {
        var ways=CardGrid(body,2);
        Choice(ways,"\uE774",graph==null?"The connected tenant":$"{graph.Tenant.Name} now",graph==null?"Connect a tenant first.":"Reads the current settings and changes nothing.",snap.Live==true,()=>{snap.Live=true;ClearComparison();},offered:graph!=null);
        Choice(ways,"\uE8E5","Another backup","Compare two files without connecting.",snap.Live==false,()=>{snap.Live=false;ClearComparison();});
        if(snap.Live!=false)return;
        Heading(body,"The other backup");
        Action(snap.Second is {} second?DrawSnapshot(body,second):Actions(body,0),snap.Second==null?"Choose file…":"Choose another…",()=>{
            if(ReadSnapshotFile(ChooseBackup(false)) is not {} loaded)return;
            snap.Second=loaded;
            ClearComparison();
            DrawScreen();
        },quiet:snap.Second!=null);
        if(snap.Issue!="")Tip(body,snap.Issue,true);
    }

    string? ChooseBackup(bool customers)
    {
        var dialog=new OpenFileDialog{Filter=customers?$"Backups|*.json;*{PeopleFile.Extension}|Journal of an import|*.jsonl":"Backups|*.json",Title="Choose a backup"};
        return dialog.ShowDialog(this)==true?dialog.FileName:null;
    }

    void ChooseFirst()
    {
        if(ChooseBackup(snap.Task==SnapshotTask.Import) is {} path)OpenBackup(path);
    }

    internal void OpenBackup(string path)
    {
        if(snap.Task==SnapshotTask.Import && (PeopleFile.Is(path) || path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)))
        {
            snap.Customers=true;
            snap.First=null;
            OpenCustomerFile(path);
            DrawScreen();
            UpdateAccess();
            return;
        }
        if(ReadSnapshotFile(path) is not {} loaded)return;
        snap.Customers=null;
        UseSnapshots(loaded);
        snap.Folder=Path.GetDirectoryName(path)??"";
        UpdateAccess();
    }

    TenantConfig? ReadSnapshotFile(string? path)
    {
        if(path==null)return null;
        snap.Issue="";
        try{return TenantConfig.Parse(File.ReadAllText(path));}
        catch(InvalidDataException ex){snap.Issue=ex.Message;}
        catch(Exception){snap.Issue="Cannot read this file. Check that it isn’t open or blocked.";}
        DrawScreen();
        return null;
    }

    internal void UseSnapshots(TenantConfig first,TenantConfig? second=null)
    {
        snap.First=first;
        snap.Second=second;
        snap.App="";
        snap.Refocus();
        if(snap.Scope==ImportScope.App)snap.Scope=ImportScope.All;
        ClearComparison();
        if(second!=null)snap.Live=false;
        DrawScreen();
    }

    async Task<bool> ConfigBusy(string message,Func<CancellationToken,Task> action,string? detail=null,string? log=null)
    {
        bool done=false;
        await Busy(message,async ct=>
        {
            try{await action(ct);done=true;}
            catch(GraphError ex){Status.Text=$"Could not read every setting ({ex.Status}). Check your access, or try fewer settings.";}
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot write the file. Check the folder permissions.";}
        },detail,log:log);
        return done;
    }

    async Task<bool> SaveSnapshotFile()
    {
        if(graph==null)return false;
        var dialog=new SaveFileDialog{Filter="Backup|*.json",FileName=$"backup-{Slug(graph.Tenant.Name)}-{DateTime.Now:yyyyMMdd-HHmm}.json"};
        return dialog.ShowDialog(this)==true && await SaveSnapshotTo(dialog.FileName);
    }

    internal Task<bool> SaveSnapshotTo(string path)=>ConfigBusy("Reading the settings…",async ct=>
    {
        var source=await graph!.Capture(Chosen,ct);
        ct.ThrowIfCancellationRequested();
        await SaveSnapshot(path,source,ct);
        snap.First=source;
        snap.Saved=path;
        Status.Text=source.Gaps.Length==0?"Backup saved.":"Backup saved, but not every part could be read.";
    });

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

    // ---- What is different here ----

    // Reads the tenant once, and finds out which questions this import needs.
    async Task<bool> ReadDestination()
    {
        if(graph is not {} directory || snap.Source is not {} source)return false;
        var plan=snap;
        var chosen=Chosen;
        plan.Forget();
        bool done=await ConfigBusy(log:"Reading the tenant",message:$"Reading {directory.Tenant.Name}…",action:async ct=>{
            var now=await directory.Capture(chosen,ct);
            var first=ConfigPlan.Compare(source,now,chosen,null,true);
            var kept=await directory.StillKept(first,ct);
            ct.ThrowIfCancellationRequested();
            var parts=Graph.SectionNames(chosen);
            plan.Twins=Restore.Ambiguous(source.Json,now.Json,parts);
            if(source.TenantId!=now.TenantId)
            {
                plan.Addresses=Restore.Addresses(source.Json,parts);
                bool New(string kind,string id)=>first.Rows.Any(r=>r.Operation?.Key==kind+":"+id);
                plan.Providers=[..(JsonNode.Parse(source.Json)!["setup"]?["providers"] as JsonArray??[]).Where(p=>p!["clientId"]?.ToString() is {Length:>0} && New("providers",p["id"]!.ToString())).Select(p=>(p!["id"]!.ToString(),p["displayName"]?.ToString()??p["id"]!.ToString(),p["clientId"]!.ToString()))];
                plan.Policies=first.Rows.Any(r=>r.Operation?.Key?.StartsWith("policies:")==true);
            }
            plan.Kept=kept;
            plan.Now=now;
            Status.Text="Nothing was changed.";
        });
        return done && snap==plan && graph==directory;
    }

    void DrawKept(StackPanel body)
    {
        Words(body,"You deleted these in the last 30 days, and Entra still has them. Bringing them back keeps their IDs, so apps and members keep working. The import then links the apps to their user flow and theme again.");
        body.Children.Add(GuideTable("Deleted items",snap.Kept.Select(k=>new GroupLine(k.Name,k.Kind==DeletedKind.Apps?"App":"Group",$"{k.DaysLeft(DateTimeOffset.UtcNow)} days left","Good")).ToArray(),("Name",nameof(GroupLine.Person),1.5),("What",nameof(GroupLine.Group),1),("Kept for",nameof(GroupLine.Outcome),1)));
    }

    internal async Task BringBackKept()
    {
        if(graph is not {} directory || running!=null)return;
        var plan=snap;
        var items=plan.Kept.ToArray();
        await ConfigBusy("Bringing them back…",async ct=>{
            refreshNeeded=true;
            foreach(var kind in items.GroupBy(i=>i.Kind))await directory.RestoreDeleted([..kind],ct,(done,all)=>Count("Bringing them back",done,all));
        },KeepOpen);
        if(snap!=plan || guide==null)return;
        if(items.FirstOrDefault(i=>i.Result!="Back") is {} left){Status.Text=$"{left.Name}: {(left.Problem==""?"Not brought back.":left.Problem)}";return;}
        // Entra's lists can run behind. An app that isn't listed yet would be made a second time, with another client ID.
        for(int look=1;;look++)
        {
            // What came back can already have the right settings.
            if(!await ReadDestination() || guide==null || snap.Now is not {} now)return;
            if(items.FirstOrDefault(i=>!Lists(now,i)) is not {} late)break;
            if(look>=5){Status.Text=$"Entra doesn’t list {late.Name} yet. Wait a minute, then continue.";return;}
            await Task.Delay(directory.LinkWait*look);
            if(snap!=plan || guide==null)return;
        }
        ShowScreen(guide.After(guide.Included.Last(s=>s.Name=="Contents"))!);
    }

    static bool Lists(TenantConfig tenant,DeletedItem item)=>JsonNode.Parse(tenant.Json)!["index"]?[item.Kind==DeletedKind.Apps?"applications":"groups"] is not JsonArray names ||
        names.Any(n=>string.Equals(n!["id"]?.ToString(),item.Kind==DeletedKind.Apps?item.Client:item.Id,StringComparison.OrdinalIgnoreCase));

    void DrawSavedAnswers(StackPanel body)
    {
        Action(Actions(body,14),"Use saved answers…",()=>{
            var dialog=new OpenFileDialog{Filter="Saved answers|*.json",Title="Choose saved answers"};
            if(dialog.ShowDialog(this)!=true)return;
            try{UseAnswers(File.ReadAllText(dialog.FileName));}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException){Status.Text="This isn’t a file with saved answers.";}
        });
    }

    internal void UseAnswers(string json)
    {
        snap.Answers=Answers.Parse(json);
        foreach(var id in snap.Answers.Emergency.Where(id=>snap.Accounts.All(a=>a.Id.ToString()!=id)))snap.Accounts.Add(new(Guid.Parse(id),"Emergency account",id,"Work account",true));
        DrawScreen();
        Status.Text="Answers filled in. Check them before you continue.";
    }

    void DrawAddresses(StackPanel body)
    {
        Words(body,$"The backup of {snap.First?.TenantName} uses these addresses. Enter the ones for {graph?.Tenant.Name}. Leave a box empty to keep the address.");
        foreach(var (address,uses) in snap.Addresses)
        {
            bool local=address.StartsWith("localhost",StringComparison.OrdinalIgnoreCase) || address.StartsWith("127.");
            Row(body,address,local?"Only works on a developer’s own computer":string.Join(", ",uses),
                Input("New address for "+address,snap.Answers.Addresses.GetValueOrDefault(address,""),text=>{
                    // A pasted address can come with https:// and a path.
                    text=Uri.TryCreate(text,UriKind.Absolute,out var full) && full.Host!=""?full.Authority:text.TrimEnd('/');
                    if(text=="")snap.Answers.Addresses.Remove(address);else snap.Answers.Addresses[address]=text;
                },"Such as www.example.com"));
        }
        DrawSavedAnswers(body);
    }

    void DrawTwins(StackPanel body)
    {
        Words(body,"More than one item here has the same name, so this app can’t tell which one is meant.");
        foreach(var twin in snap.Twins)
        {
            const string make="Make a new one";
            string Shown((string Id,string Name) choice)=>$"{choice.Name}  ·  {choice.Id}";
            string key=twin.Kind+":"+twin.Id;
            string? now=snap.Answers.Matches.TryGetValue(key,out var id)?id==""?make:twin.Choices.Where(c=>c.Id==id).Select(Shown).FirstOrDefault():null;
            Row(body,twin.Name,twin.Kind=="applications"?"App  ·  "+twin.Id:"Group  ·  "+twin.Id,Pick(twin.Name,twin.Choices.Select(Shown).Append(make),now,text=>snap.Answers.Matches[key]=text==make?"":twin.Choices.First(c=>Shown(c)==text).Id));
        }
        if(snap.Addresses.Count==0)DrawSavedAnswers(body);
    }

    void DrawProviders(StackPanel body)
    {
        Words(body,"Customers see the name behind this client ID when they sign in. Most teams register a separate one for each tenant.");
        foreach(var (id,name,client) in snap.Providers)
            Row(body,name,"In the backup: "+client,Input("Client ID for "+name,snap.Answers.ClientIds.GetValueOrDefault(id,""),text=>{if(text=="")snap.Answers.ClientIds.Remove(id);else snap.Answers.ClientIds[id]=text;}));
        Tip(body,$"Add {graph?.Tenant.Name}’s own sign-in address as a redirect URI at each provider, or its sign-in fails.");
    }

    void DrawSecrets(StackPanel body)
    {
        foreach(var (key,label) in livePlan?.Secrets.DistinctBy(s=>s.Key)??[])Row(body,char.ToUpperInvariant(label[0])+label[1..],"",Hidden(label,snap.Secrets.GetValueOrDefault(key,""),text=>snap.Secrets[key]=text));
    }

    // Typed text that never shows. It stays in memory only.
    PasswordBox Hidden(string name,string value,Action<string> set)
    {
        var box=new PasswordBox{Password=value,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(box,name);
        box.PasswordChanged+=(_,_)=>{set(box.Password);CheckScreen();};
        return box;
    }

    // ---- The result ----

    void ClearComparison()
    {
        livePlan=displayedPlan=null;
        snap.Forget();
        ConfigGrid.ItemsSource=null;
        ConfigPair.Text=ConfigSummary.Text="";
        ConfigAll.IsChecked=false;
        DrawResultButtons();
    }

    bool Recovering=>displayedPlan!=null && !snap.Applied && livePlan is {Writes:not Areas.None};
    string ImportText=>Counted("Import",livePlan?.Rows.Count(r=>r.Picked)??0,"setting");

    void DrawResultButtons()
    {
        ConfigReport.IsEnabled=ConfigAll.IsEnabled=displayedPlan!=null;
        ConfigScript.IsEnabled=true;
        bool secrets=Recovering && livePlan!.Secrets.Any();
        ConfigScript.Content=displayedPlan==null?"Check again":snap.Applied || secrets?"Continue   →":Recovering?ImportText+"   →":"Finish";
        // A script asks for the file again, so choices made on this page would be lost without the answers.
        ConfigSave.Visibility=Recovering && snap.Scope!=ImportScope.App?Visibility.Visible:Visibility.Collapsed;
        ConfigBlank.Visibility=ConfigGrid.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
    }

    async Task RunComparison()
    {
        // Coming back after an import shows what it did.
        if(snap.Applied && displayedPlan!=null){DrawResultButtons();return;}
        var ready=snap.Task==SnapshotTask.Import?snap.Now:null;
        livePlan=displayedPlan=null;
        ConfigGrid.ItemsSource=null;
        ConfigPair.Text=ConfigSummary.Text="";
        ConfigPrompt.Text="Reading the settings…";
        ConfigNote.Text="";
        DrawResultButtons();
        if(snap.Source is not {} first)return;
        if(snap.Task==SnapshotTask.Compare && snap.Live==false){PresentConfig(first,snap.Second!,false);return;}
        if(graph is not {} directory)return;
        if(ready!=null){PresentConfig(first,ready,true);return;}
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
        bool import=snap.Task==SnapshotTask.Import;
        string? answers=null;
        if(import)
        {
            snap.Now=target;
            snap.Answers.Emergency=[..snap.Accounts.Select(a=>a.Id.ToString())];
            answers=snap.Answers.Serialize();
        }
        var plan=ConfigPlan.Compare(first,target,Chosen,answers,import);
        displayedPlan=plan;
        livePlan=live && import?plan:null;
        // Comparing reads from then to now. Importing reads from now to what it becomes.
        ThenColumn.Header=import?"In the backup":Titled(first);
        NowColumn.Header=live?$"{target.TenantName} now":Titled(target);
        ThenColumn.DisplayIndex=import?4:3;
        NowColumn.DisplayIndex=import?3:4;
        pickColumn.Visibility=ActionColumn.Visibility=import?Visibility.Visible:Visibility.Collapsed;
        ComparisonColumn.Visibility=import?Visibility.Collapsed:Visibility.Visible;
        ResultColumn.Visibility=Visibility.Collapsed;
        ConfigPair.Text=import?$"{Titled(first)}   →   {target.TenantName}":$"{Titled(first)}   compared with   {(live?target.TenantName+" now":Titled(target))}";
        ConfigSummary.Text=string.Join("   ·   ",plan.Rows.GroupBy(r=>import?r.Plan:r.Comparison).OrderBy(g=>g.Key is "Same" or "Already the same").Select(g=>$"{g.Count():N0} {ConfigChange.Count(g.Key)}"));
        if(plan.Skipped.Length>0)ConfigSummary.Text+=(ConfigSummary.Text==""?"":"\n")+"Not compared, because only one side has it: "+string.Join(", ",plan.Skipped);
        ConfigPrompt.Text=plan.Rows.Length==0?"There is nothing to compare in these settings":import?"Everything matches the backup":"No differences";
        ConfigNote.Text=plan.Rows.Length==0?"Neither side has any of the chosen settings.":import?"There is nothing to import.":"Everything you chose is the same on both sides.";
        ListChanges();
        DrawSteps();
        UpdateAccess();
    }

    void ListChanges()
    {
        if(displayedPlan is not {} plan)return;
        bool import=livePlan!=null || snap.Applied;
        var rows=plan.Rows.Where(r=>ConfigAll.IsChecked==true || r.Action!="Same" && !(import && r.Action=="Preserve")).ToArray();
        if(!import)ConfigGrid.ItemsSource=rows.OrderBy(r=>r.Action=="Same"?3:r.Writable?0:r.Action=="Manual"?1:2).ToArray();
        else
        {
            var view=new ListCollectionView(rows.OrderBy(r=>Array.IndexOf(ConfigChange.Groups,r.Group)).ToArray());
            view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ConfigChange.Group)));
            ConfigGrid.ItemsSource=view;
        }
        DrawResultButtons();
    }

    void NextFromResult(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        if(displayedPlan==null){snap.Now=null;_=RunComparison();}
        else if(Recovering && !livePlan!.Secrets.Any())_=ImportNow();
        // Nothing to import means there is no result to show.
        else if(snap.Task==SnapshotTask.Import && !snap.Applied && !Recovering)Back(sender,e);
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
                backup=new{plan.Source.TenantName,plan.Source.TenantId,plan.Source.Captured},
                comparedWith=new{plan.Target.TenantName,plan.Target.TenantId,plan.Target.Captured},
                settings=plan.Rows.Select(r=>new{r.Section,r.Setting,Backup=r.After,Other=r.Before,r.Comparison,Plan=livePlan==null?null:r.Plan,Result=r.Result==""?null:r.Result})
            };
            File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true,DefaultIgnoreCondition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull}));
            Status.Text="Comparison saved. Keep it private, it holds tenant settings and IDs.";
        }
        catch(Exception){Status.Text="Cannot save the comparison. Check the folder permissions.";}
    }

    internal async Task ImportNow()
    {
        if(graph is not {} directory || running!=null || livePlan is not {} plan || !Recovering || !Confirm(RecoveryDialog()))return;
        if(SaveUndo(plan) is not {} undo)return;
        bool sent=await ConfigBusy("Importing…",async ct=>
        {
            refreshNeeded=true;
            await directory.ApplyConfig(plan,ct,snap.Secrets,(done,all)=>Count("Importing",done,all));
        },KeepOpen);
        LogResult(plan.Rows.Where(r=>r.Result!="").Select(r=>r.Result));
        snap.Secrets.Clear();
        if(plan!=livePlan || guide==null)return;
        if(plan.Rows.All(r=>r.Result==""))
        {
            // Nothing was sent, so the file has nothing to undo.
            try{File.Delete(undo);}catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            string why=Status.Text;
            livePlan=displayedPlan=null;
            snap.Now=null;
            ShowScreen(guide.Included.Single(s=>s.Name=="Preview"));
            Status.Text=why;
            return;
        }
        var report=new ImportReport(plan);
        Status.Text=report.Open.Length==0 && sent?"Import complete.":"Not everything was imported. See what is left.";
        snap.Applied=true;
        snap.Took=new(lastTook);
        snap.Undo=undo;
        ResultColumn.Visibility=Visibility.Visible;
        ListChanges();
        ShowScreen(guide.Included.Last(s=>s.Name=="Result"));
    }

    internal Window RecoveryDialog()
    {
        var plan=livePlan!;
        bool same=plan.Source.TenantId==plan.Target.TenantId;
        var rows=plan.Rows.Where(r=>r.Picked).ToArray();
        int taken=rows.Count(r=>r.Action=="Remove");
        var message=$"From   {Titled(plan.Source)}\n{plan.Source.TenantId}\n\n{rows.Length:N0} setting{(rows.Length==1?"":"s")} in {string.Join(", ",rows.Select(r=>r.Section).Distinct().Select(s=>s=="MFA and sign-in"?s:s.ToLowerInvariant()))}.\n\nToday’s settings are saved first, so you can undo this. An undo changes settings back. It doesn’t delete what was added. Apps and flows in use follow the changes right away.";
        List<string> risks=[];
        if(plan.Writes.HasFlag(Areas.Authentication))risks.Add("Change the email code setting for the whole tenant. Email verification and password reset may be affected.");
        if(taken>0)risks.Add(taken==1?"Take away 1 setting that isn’t in the backup.":$"Take away {taken} settings that aren’t in the backup.");
        return ConfirmationDialog(graph!.Tenant,same?"Undo changes in this tenant?":$"Import this setup into {graph.Tenant.Name}?","Import",message,[..risks]);
    }

    // Today's settings go next to the backup, before anything changes. Without that file nothing is imported.
    string? SaveUndo(ConfigPlan plan)
    {
        string name=$"undo-{Slug(plan.Target.TenantName)}-{DateTime.Now:yyyyMMdd-HHmmss}.json";
        bool Write(string path)
        {
            try
            {
                using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
                using var output=new StreamWriter(stream);
                output.Write(plan.Target.Serialize());
                return true;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
        }
        if(snap.Folder!="" && Path.Combine(snap.Folder,name) is var beside && Write(beside))return beside;
        var picker=new SaveFileDialog{Filter="Backup|*.json",FileName=name,Title="Where should today’s settings be saved first?"};
        if(picker.ShowDialog(this)==true && Write(picker.FileName))return picker.FileName;
        Status.Text="Nothing was imported, because today’s settings couldn’t be saved first.";
        return null;
    }

    string ImportedTitle()
    {
        if(displayedPlan is not {} plan)return "";
        var report=new ImportReport(plan);
        return report.Open.Length==0?Counted("",report.Applied,"setting").Trim()+(report.Applied==1?" is":" are")+" imported":$"{report.Applied} of {report.Applied+report.Open.Length} settings are imported";
    }

    void DrawImported(StackPanel body)
    {
        if(displayedPlan is not {} plan || !snap.Applied)return;
        var report=new ImportReport(plan);
        if(report.Open.Length>0)
        {
            Tip(body,"Everything else is in place. Solve this first, then import the same file again. It only does what is left.",true);
            body.Children.Add(GuideTable("Not imported",report.Open,("Setting",nameof(ConfigChange.Label),1.2),("What happened",nameof(ConfigChange.Outcome),2)));
        }
        if(report.Apps is {Length:>0} apps)
        {
            Heading(body,"New client IDs",report.Open.Length>0?18:0);
            body.Children.Add(GuideTable("New client IDs",apps,("App",nameof(NewApp.App),1),("In the backup",nameof(NewApp.Old),1.3),("New here",nameof(NewApp.New),1.3)));
        }
        if(report.ToDo() is {Length:>0} todo)
        {
            Heading(body,"What is left for you",report.Open.Length==0 && report.Apps.Length==0?0:18);
            Numbered(body,null,[..todo.Select(t=>$"**{t.Title}.** {t.Detail}")]);
        }
        DrawTook(body,snap.Took);
        var actions=Actions(body,8);
        Action(actions,"Check the tenant now",()=>{livePlan=displayedPlan=null;snap.Now=null;snap.Applied=false;ShowScreen(guide!.Included.Single(s=>s.Name=="Preview"));},quiet:report.Open.Length==0);
        Action(actions,"Save this list…",()=>SaveText($"import-{Slug(plan.Target.TenantName)}-{DateTime.Now:yyyyMMdd-HHmm}.txt","Text|*.txt",report.Save(),"List saved."));
        if(plan.Source.TenantId!=plan.Target.TenantId)
            Action(actions,"Save my answers…",()=>SaveText($"answers-{Slug(plan.Target.TenantName)}.json","Saved answers|*.json",snap.Answers.Serialize(),"Answers saved. Use them the next time you bring this setup here."));
        if(snap.Undo!="")
        {
            Heading(body,"To undo this");
            body.Children.Add(FileSummary(Path.GetFileName(snap.Undo),"Import this file. It holds the settings from before.","\uE7A7"));
        }
    }

    void SaveText(string name,string filter,string text,string done)
    {
        var dialog=new SaveFileDialog{Filter=filter,FileName=name};
        if(dialog.ShowDialog(this)!=true)return;
        try{File.WriteAllText(dialog.FileName,text);Status.Text=done;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot save the file. Check the folder permissions.";}
    }

    // ---- Look inside ----

    sealed record Part(string Name,JsonNode? Node,JsonObject? Asset=null);
    bool comparing;

    void ShowSnapshot(TenantConfig snapshot)
    {
        comparing=false;
        InspectorLabel.Text="INSIDE THE BACKUP";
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
        // What an import can put back, part by part.
        foreach(var part in Setup.Parts)
        {
            if(doc["setup"]?[part.Key] is not {} saved)continue;
            if(saved is JsonArray items)foreach(var item in items)parts.Add(new(part.Title+"  ›  "+(item?["name"]??item?["displayName"]??item?["id"]),item));
            else parts.Add(new(part.Title,saved));
        }
        if(doc["setup"]?["applications"]==null && doc["apps"] is JsonArray apps)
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
        var changes=new JsonArray([..row.Differences(row.Setting).Select(d=>new JsonObject{["setting"]=d.Path,["now"]=d.Now?.DeepClone(),["backup"]=d.Then?.DeepClone()})]);
        InspectorLabel.Text=(snap.Task==SnapshotTask.Import?row.Plan:row.Comparison).ToUpperInvariant();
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
        SnapshotNote.Text=comparing?snap.Task==SnapshotTask.Import?"Only ticked settings are changed. Everything else stays as it is.":"Read only. Nothing is changed.":
            part.Asset==null?"Read only.":"The file is stored in the backup. Save a copy to look at it.";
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
