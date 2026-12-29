using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// Takes a dev or test tenant back to how a new one looks. Backs up first, and shows every item before it goes.
public partial class MainWindow
{
    sealed class ResetPlan
    {
        internal ResetGoal Goal;
        internal Guid Tenant;
        internal ResetScan? Scan;
        // What wasn't there, or was different, when the tenant was read again.
        internal string[] News=[];
        internal ResetPart? Inside;
        internal string Text="";
        internal TenantConfig? Backup;
        internal string BackupPath="";
        internal bool GapsOk;
        // Null until chosen. False lets the customers go without a file.
        internal bool? SaveCustomers;
        internal string Typed="",Journal="";
        // Something was sent to Entra.
        internal bool Started;
        internal bool Ran;
        internal RunTime Took;
        internal bool Setup=>Goal is ResetGoal.Everything or ResetGoal.Setup;
        internal void Forget(){Scan=null;News=[];Inside=null;Text="";Typed="";Journal="";Started=Ran=false;Took=default;ForgetFiles();}
        internal void ForgetFiles(){Backup=null;BackupPath="";GapsOk=false;SaveCustomers=null;}
    }

    ResetPlan reset=new();

    void OpenResetGuide(object sender,RoutedEventArgs e)=>StartReset();

    internal void StartReset()
    {
        reset=new();
        crowd=new(){Who=Crowd.Everyone};
        bool Ready()=>reset.Scan!=null;
        bool Asks()=>Ready() && CustomersGo;
        OpenGuide(new("Configuration","Reset this tenant",[
            new("Start","What do you want to reset?","For dev and test tenants. You see everything first, and nothing is deleted before the last page.",body=>{
                void Pick(ResetGoal goal){if(reset.Goal==goal)return;reset.Goal=goal;reset.Forget();UpdateAccess();}
                Choice(body,"\uE777","Everything","The setup and the customers. The tenant looks like new.",reset.Goal==ResetGoal.Everything,()=>Pick(ResetGoal.Everything));
                Choice(body,"\uE713","Setup only","Apps, user flows, groups, themes, branding and policies. Customers stay, but their groups and app roles go.",reset.Goal==ResetGoal.Setup,()=>Pick(ResetGoal.Setup));
                Choice(body,"\uE716","Customers only","All customer accounts. The setup stays as it is.",reset.Goal==ResetGoal.Customers,()=>Pick(ResetGoal.Customers));
                Tip(body,"Administrators, this app’s own access and Microsoft’s apps always stay.");
            }){Needs=()=>reset.Goal==ResetGoal.None?"Choose an option":graph==null?"Connect a tenant to continue":null,Leave=async()=>reset.Scan!=null || await LookAtTenant()},
            new("What goes","What goes?","Untick what you want to keep.",DrawGoes){Included=()=>reset.Goal!=ResetGoal.None,Needs=()=>reset.Scan is not {} scan?"":scan.Going.Length==0?"Choose at least one":null},
            new("What stays","What stays?","",DrawStays){Included=()=>reset.Goal!=ResetGoal.None},
            new("Back up","Save the setup first","If you need something back, this file is the only way for most of it.",DrawResetBackup){Included=()=>reset.Setup,
                Needs=()=>reset.Backup is {Gaps.Length:>0} && !reset.GapsOk?"Try again, or tick the box":null,
                Move=()=>reset.Backup==null?new("Save backup…",()=>_=SaveResetBackup()):new("Continue   →")},
            new("Customers","Save the customers too?","",DrawResetCustomers){Included=()=>reset.Goal is ResetGoal.Everything or ResetGoal.Customers && (!Ready() || CustomersGo),Needs=()=>reset.SaveCustomers==null?"Choose an option":null},
            // The same questions as in an export of customers. Everyone goes in the file.
            ..CustomerExport(()=>Asks() && reset.SaveCustomers==true)[1..^1],
            new("Review","","",DrawResetReview){Included=()=>reset.Goal!=ResetGoal.None,Title=()=>$"Reset {graph?.Tenant.Name}?",Needs=ReviewNeeds,Move=()=>new("Reset this tenant",()=>_=ResetNow())},
            new("Result","","",DrawResetResult){Included=()=>reset.Goal!=ResetGoal.None,Title=ResetTitle,Next="Finish"}
        ]){Need=ResetNeed,Closed=()=>{reset=new();crowd=new();},TenantChanged=cleared=>{
            // Ticks and files belong to one tenant.
            if(!cleared && reset.Tenant!=default && reset.Tenant==graph?.Tenant.Id)return;
            reset=new();
            crowd=new(){Who=Crowd.Everyone};
            guide!.Current=guide.Included[0];
        }});
    }

    bool CustomersGo=>reset.Scan?.Going.Any(i=>i.Part==ResetPart.Customers && i.Unsure=="")==true;

    AccessNeed? ResetNeed()
    {
        if(reset.Goal==ResetGoal.None)return null;
        // The backup reads more than the reset deletes, such as claims.
        string[] read=[..ResetScan.ReadsOf(reset.Goal),..reset.Setup?SnapshotScopes.Values.SelectMany(p=>p.Read):[],..reset.SaveCustomers==true?Graph.PeopleScopes(crowd.Mfa):[]];
        string[] write=reset.Scan is {} scan?scan.WriteScopes:[..ResetScan.WritesOf(reset.Goal).Except(Graph.ModernWrites)];
        return new("Reset a tenant",[..read.Distinct().Except(write)],write);
    }

    // Reads the tenant. After a reset it keeps the ticks, so it can go on where it stopped.
    internal async Task<bool> LookAtTenant()
    {
        if(graph is not {} directory || running!=null)return false;
        var plan=reset;
        return await ConfigBusy("Looking at the tenant…",async ct=>{
            var found=await directory.ReadReset(plan.Goal,[],ShowReading,ct);
            string[] news=plan.Scan is {} before?found.Take(before):[];
            UseScan(plan,found,news);
            plan.Tenant=directory.Tenant.Id;
            Status.Text="Nothing was changed.";
        }) && reset==plan;
    }

    // What nobody agreed to isn't in the saved files either.
    void UseScan(ResetPlan plan,ResetScan scan,string[] news)
    {
        plan.Scan=scan;
        plan.News=news;
        plan.Typed="";
        if(news.Length==0)return;
        plan.ForgetFiles();
        crowd=new(){Who=Crowd.Everyone};
    }

    static string PartCount(ResetPart part,int count)
    {
        var (_,_,_,one,many,_,_)=ResetScan.Parts.Single(p=>p.Part==part);
        return $"{count:N0} {(count==1?one:many)}";
    }
    static bool IsDefaults(ResetItem item)=>item.Part==ResetPart.Policies && item.Id==ResetScan.Defaults;

    // Public names, so the table can show them.
    sealed class ResetLine(ResetItem item,ResetScan scan)
    {
        internal ResetItem Item=>item;
        public string Name=>item.Name;
        public string Detail=>item.Detail==item.Name?"":item.Detail;
        public string Kind=>ResetScan.Parts.Single(p=>p.Part==item.Part).Title is var title && item.Part==ResetPart.Customers?"People":item.Part==ResetPart.Preview?"Setting":title;
        public string Why=>item.Stays!=""?item.Stays:item.Unsure;
        public bool Chosen=>item.Chosen;
        public bool Shown=>item.Stays=="";
        string Keeper=>item.Stays==""&&item.Chosen?scan.Keeper(item):"";
        public string Happens=>item.Stays!=""?"Stays: "+char.ToLowerInvariant(item.Stays[0])+item.Stays[1..]:!item.Chosen?"Stays":Keeper!=""?"Stays, because "+Keeper+" needs it":IsDefaults(item) || item.Part==ResetPart.Preview?"Will be changed":"Will be deleted";
        public string Tone=>scan.Goes(item)?"Warn":"Plain";
    }

    void DrawGoes(StackPanel body)
    {
        if(reset.Scan is not {} scan)return;
        if(reset.News.Length>0)
            Tip(body,"The tenant changed since you looked: "+string.Join(", ",reset.News.Take(8))+(reset.News.Length>8?$" and {reset.News.Length-8:N0} more":"")+". "+(reset.Ran?"":"Nothing was deleted. ")+"Look at the list again, and save new files.",true);
        if(scan.Unread.Count>0)
            Tip(body,"Couldn’t be read, so it stays: "+string.Join(" ",scan.Unread.Select(u=>ResetScan.Parts.Single(p=>p.Part==u.Key).Title+". "+u.Value)),true);
        if(reset.News.Length+scan.Unread.Count>0)body.Children.Add(new Border{Height=16});
        var cards=new StackPanel();
        body.Children.Add(cards);
        var parts=ResetScan.Parts.Where(p=>scan.Of(p.Part).Any(i=>i.Stays=="" && i.Unsure=="")).ToArray();
        void Cards()
        {
            cards.Children.Clear();
            var grid=CardGrid(cards,parts.Length==1?1:2);
            foreach(var (part,icon,title,_,_,_,_) in parts)
            {
                var sure=scan.Of(part).Where(i=>i.Stays=="" && i.Unsure=="").ToArray();
                var items=sure.Where(i=>!IsDefaults(i)).ToArray();
                int picked=items.Count(i=>i.Chosen),kept=items.Count(i=>i.Chosen && !scan.Goes(i));
                string detail=part switch{ResetPart.Preview=>"Is turned off.",ResetPart.Branding=>"Back to Microsoft’s own look.",_ when items.Length==0=>"",_=>(picked==items.Length || picked==0?PartCount(part,items.Length):$"{picked:N0} of {PartCount(part,items.Length)}")+"."};
                if(part==ResetPart.Policies && scan.Goes(sure.FirstOrDefault(IsDefaults)??sure[0]) && sure.Any(IsDefaults))detail=(detail+" Security defaults are turned on, so administrators still need MFA.").Trim();
                Option(grid,icon,title,detail,sure.Any(i=>i.Chosen),on=>{foreach(var item in sure)item.Chosen=on;},kept>0?$"{PartCount(part,kept)} {(kept==1?"stays":"stay")}, because something you keep needs {(kept==1?"it":"them")}":"");
            }
        }
        if(parts.Length==0){Tip(body,scan.Unread.Count>0?"There is nothing else to reset.":"There is nothing to reset. This tenant already looks like new.");}
        else Cards();

        var open=ResetScan.Parts.Where(p=>scan.Of(p.Part).Any(i=>i.Stays=="")).ToArray();
        if(open.Length==0)return;
        Heading(body,"Look inside");
        var picker=Pick("Part to look inside",open.Select(p=>p.Title),open.Where(p=>p.Part==reset.Inside).Select(p=>p.Title).FirstOrDefault(),title=>{reset.Inside=open.Single(p=>p.Title==title).Part;reset.Text="";});
        Row(body,"Keep single items","Choose a part to see every item in it",picker);
        if(reset.Inside is not {} inside || !scan.Of(inside).Any())return;
        var lines=scan.Of(inside).Select(i=>new ResetLine(i,scan)).OrderBy(l=>!l.Shown).ThenBy(l=>l.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();
        ResetLine[] Found()=>[..lines.Where(l=>reset.Text=="" || (l.Name+" "+l.Detail).Contains(reset.Text,StringComparison.OrdinalIgnoreCase))];
        var table=GuideTable("Items to reset",Found(),("Name",nameof(ResetLine.Name),1.1),("About",nameof(ResetLine.Detail),1.3),("What happens",nameof(ResetLine.Happens),1.2));
        table.MaxHeight=360;
        table.Columns.Insert(0,PickColumn("Reset",nameof(ResetLine.Chosen),nameof(ResetLine.Shown),nameof(ResetLine.Name),(line,on)=>{
            ((ResetLine)line).Item.Chosen=on;
            table.Items.Refresh();
            Cards();
            DrawSteps();
            CheckScreen();
        }));
        if(lines.Length>8)Row(body,"Search","",Input("Search items",reset.Text,text=>{reset.Text=text;table.ItemsSource=Found();}));
        body.Children.Add(table);
    }

    // Checks tick single items the way the table does.
    internal void TickReset(string name,bool on){reset.Scan!.Open.Single(i=>i.Name==name).Chosen=on;DrawScreen();}

    void DrawStays(StackPanel body)
    {
        if(reset.Scan is not {} scan)return;
        var unsure=scan.Items.Where(i=>i.Unsure!="").ToArray();
        if(unsure.Length>0)
        {
            Heading(body,"These stay, unless you tick them",0);
            var table=GuideTable("Not sure about these",unsure.Select(i=>new ResetLine(i,scan)).ToArray(),("Name",nameof(ResetLine.Name),1.2),("Kind",nameof(ResetLine.Kind),.7),("Why it stays",nameof(ResetLine.Why),1.6));
            table.Columns.Insert(0,PickColumn("Reset",nameof(ResetLine.Chosen),nameof(ResetLine.Shown),nameof(ResetLine.Name),(line,on)=>{((ResetLine)line).Item.Chosen=on;table.Items.Refresh();DrawSteps();CheckScreen();UpdateAccess();}));
            body.Children.Add(table);
        }
        Heading(body,"These always stay",unsure.Length>0?20:0);
        var always=scan.Items.Where(i=>i.Stays!="").ToArray();
        if(always.Length>0)body.Children.Add(GuideTable("Always stays",always.Select(i=>new ResetLine(i,scan)).ToArray(),("Name",nameof(ResetLine.Name),1.2),("Kind",nameof(ResetLine.Kind),.7),("Why",nameof(ResetLine.Why),1.6)));
        string[] more=[..reset.Setup && scan.MicrosoftApps>0?[$"{scan.MicrosoftApps:N0} of Microsoft’s own apps"]:Array.Empty<string>(),"custom domains","the tenant’s name","administrator roles","subscriptions","sign-in and audit logs"];
        Words(body,"Also "+string.Join(", ",more[..^1])+" and "+more[^1]+".",top:12);
        if(reset.Setup)Words(body,"Sign-in methods, email codes and the username setting aren’t changed either. Check them under Sign-in if you changed them.");
    }

    // ---- Files first ----

    void DrawResetBackup(StackPanel body)
    {
        if(reset.Backup is not {} saved)
        {
            Words(body,"It holds apps, claims, user flows, groups, attributes, providers, extensions, themes, branding and policies. "+(CustomersGo?"Customers get a file of their own on the next page.":""));
            Tip(body,"Secrets and certificates can’t be saved. Apps that come back from this file need new ones."+
                (reset.Scan?.Going.Any(i=>i.Part==ResetPart.Apps && Archive.Setup.OwnTool(i.Name) && !Archive.Setup.TestApp(i.Name))==true?" Apps that this tool uses for email or Azure jobs aren’t in the file. Entra keeps them for 30 days.":""),true);
            return;
        }
        body.Children.Add(FileSummary(Path.GetFileName(reset.BackupPath),"Saved and checked  ·  "+saved.Inventory,"\uE74E"));
        if(saved.Gaps.Length>0)
        {
            Tip(body,"Some parts couldn’t be read, so they aren’t in the file.",true);
            body.Children.Add(GuideTable("Parts that couldn’t be read",saved.Gaps.Select(g=>new GroupLine(g.Title,g.Reason,"","Warn")).ToArray(),("Part",nameof(GroupLine.Person),1),("Why",nameof(GroupLine.Group),2)));
            body.Children.Add(new Border{Height=12});
            Option(body,"\uE7BA","Go on without them","I know that these can’t be put back.",reset.GapsOk,on=>reset.GapsOk=on);
        }
        // After a first round the tenant is half empty, so the first backup is the one to keep.
        if(!reset.Ran)Action(Actions(body,12),"Save another…",()=>_=SaveResetBackup());
        Tip(body,"Keep the file private. To bring the setup back, choose Backup & restore, then Import or restore.");
    }

    async Task SaveResetBackup()
    {
        if(graph is not {} directory || running!=null)return;
        var dialog=new SaveFileDialog{Filter="Backup|*.json",FileName=$"before-reset-{Slug(directory.Tenant.Name)}-{DateTime.Now:yyyyMMdd-HHmm}.json"};
        if(dialog.ShowDialog(this)==true)await SaveResetBackupTo(dialog.FileName);
    }

    internal async Task<bool> SaveResetBackupTo(string path)
    {
        if(graph is not {} directory || running!=null)return false;
        var plan=reset;
        bool good=await ConfigBusy("Reading the settings…",async ct=>{
            await SaveSnapshot(path,await directory.Capture(Areas.Everything,ct),ct);
            // A file counts only when it can be opened again.
            var saved=TenantConfig.Parse(await File.ReadAllTextAsync(path,ct));
            if(saved.TenantId!=directory.Tenant.Id)throw new InvalidDataException("The file couldn’t be read back. Save it again.");
            (plan.Backup,plan.BackupPath,plan.GapsOk)=(saved,path,false);
            Status.Text="Backup saved.";
        });
        if(reset==plan)DrawScreen();
        return good;
    }

    void DrawResetCustomers(StackPanel body)
    {
        void Pick(bool save){if(reset.SaveCustomers==save)return;reset.SaveCustomers=save;crowd=new(){Who=Crowd.Everyone};UpdateAccess();}
        Choice(body,"\uE72E","Yes, in an encrypted file","Who they are, how they sign in, their groups and app roles. Passwords and MFA methods can’t be saved.",reset.SaveCustomers==true,()=>Pick(true));
        Choice(body,"\uE74D","No, I don’t need them","Fine for test accounts. Entra still keeps them for 30 days.",reset.SaveCustomers==false,()=>Pick(false));
    }

    // ---- Reset ----

    bool FilesReady=>(!reset.Setup || reset.Backup is {} saved && saved.TenantId==graph?.Tenant.Id && (saved.Gaps.Length==0 || reset.GapsOk)) && (!CustomersGo || reset.SaveCustomers==false || crowd.Saved!="");
    // The whole domain. The short name is too easy to type out of habit.
    bool DomainTyped=>graph!=null && reset.Typed.Trim().Equals(graph.Tenant.Issuer,StringComparison.OrdinalIgnoreCase);
    string? ReviewNeeds()=>reset.Scan is not {Going.Length:>0}?"Choose what to reset first":!FilesReady?"Save the files first":!DomainTyped?"Type the domain":null;

    void DrawResetReview(StackPanel body)
    {
        if(reset.Scan is not {} scan || graph is not {} directory)return;
        var going=scan.Going;
        body.Children.Add(new Border{Background=(System.Windows.Media.Brush)Resources["TenantHighlight"],CornerRadius=new CornerRadius(10),Padding=new Thickness(18,14,18,14),Margin=new Thickness(0,0,0,16),Child=new StackPanel{Children={
            new TextBlock{Text=directory.Tenant.Name,FontSize=22,FontWeight=FontWeights.SemiBold,Foreground=Ink},
            new TextBlock{Text=directory.Tenant.Issuer+"   ·   "+directory.Tenant.Id,Foreground=Muted,Margin=new Thickness(0,4,0,0)}}}});
        void Fact(string label,string value)=>Row(body,label,"",new TextBlock{Text=value,TextWrapping=TextWrapping.Wrap,LineHeight=21});
        string Counts(Func<ResetPart,bool> which)=>string.Join(", ",ResetScan.Parts.Where(p=>which(p.Part)).Select(p=>(p.Part,Count:going.Count(i=>i.Part==p.Part && !IsDefaults(i)))).Where(p=>p.Count>0).Select(p=>PartCount(p.Part,p.Count)));
        bool Back(ResetPart part)=>part is ResetPart.Customers or ResetPart.Groups or ResetPart.Apps;
        if(Counts(Back) is {Length:>0} soft)Fact("Deleted, but kept for 30 days",soft);
        if(Counts(p=>!Back(p) && p!=ResetPart.Preview) is {Length:>0} hard)Fact("Deleted for good",hard);
        string[] changes=[..going.Any(IsDefaults)?["Security defaults are turned on"]:Array.Empty<string>(),..going.Any(i=>i.Part==ResetPart.Preview)?["Modernized UX preview is turned off"]:Array.Empty<string>()];
        if(changes.Length>0)Fact("Changed",string.Join(", ",changes));
        string[] files=[..reset.Backup!=null?[Path.GetFileName(reset.BackupPath)]:Array.Empty<string>(),..crowd.Saved!=""?[Path.GetFileName(crowd.Saved)]:Array.Empty<string>()];
        Fact("Saved first",files.Length==0?"Nothing":string.Join("\n",files));
        if(going.Any(i=>i.Part==ResetPart.Customers && i.Unsure!=""))Fact("Not in a file",Counted("",going.Count(i=>i.Part==ResetPart.Customers && i.Unsure!=""),"account that isn’t a customer","accounts that aren’t customers").Trim());
        Tip(body,(going.Any(i=>i.Part is ResetPart.Apps or ResetPart.Flows)?"Customers can’t sign in to these apps any more, starting right away. ":CustomersGo?"These customers can’t sign in any more, starting right away. ":"")+"Stopping later doesn’t undo what is already deleted.",true);
        body.Children.Add(new Border{Height=18});
        Row(body,$"Type {directory.Tenant.Issuer}","The whole domain, to show this is the right tenant",Input("Type the tenant domain",reset.Typed,text=>reset.Typed=text));
    }

    internal async Task ResetNow()
    {
        if(graph is not {} directory || running!=null || reset.Scan is not {} before || reset.Tenant!=directory.Tenant.Id || ReviewNeeds()!=null)return;
        var plan=reset;
        var known=before.WriteScopes;
        string folder=Path.GetDirectoryName(plan.BackupPath!=""?plan.BackupPath:crowd.Saved) is {Length:>0} place?place:"";
        await ConfigBusy("Checking the tenant once more…",async ct=>{
            var now=await directory.ReadReset(plan.Goal,known,ShowReading,ct);
            ct.ThrowIfCancellationRequested();
            UseScan(plan,now,now.Take(before));
            if(plan.News.Length>0 || now.Going.Length==0){Status.Text=plan.News.Length>0?"The tenant changed, so nothing was deleted.":"There is nothing left to reset.";return;}
            if(folder!="")plan.Journal=Path.Combine(folder,$"reset-{Slug(directory.Tenant.Name)}-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl");
            plan.Started=plan.Ran=refreshNeeded=true;
            await directory.RunReset(now,plan.Journal==""?null:new(plan.Journal),(title,done,all)=>ShowReading(title,done,all),ct);
            Status.Text=now.Going.All(i=>i.Result=="Gone")?"The reset is done.":"Not everything is gone.";
        },KeepOpen);
        if(plan.Ran)
        {
            plan.Took+=new RunTime(lastTook);
            LogResult(plan.Scan!.Going.Select(i=>i.Result==""?"Not reached":i.Result));
        }
        if(reset!=plan || guide==null)return;
        if(plan.News.Length>0 || plan.Scan!.Going.Length==0)ShowScreen(guide.Included.Single(s=>s.Name=="What goes"));
        else if(plan.Started && plan.Scan!=before)ShowScreen(guide.Included.Single(s=>s.Name=="Result"));
    }

    string ResetTitle()=>reset.Scan is not {} scan || !reset.Started?"":scan.Going.All(i=>i.Result=="Gone")?reset.Goal==ResetGoal.Customers?"The customers are gone":$"{graph?.Tenant.Name} is reset":scan.Going.Any(i=>i.Result=="")?"The reset stopped early":"Not everything is gone";

    void DrawResetResult(StackPanel body)
    {
        if(reset.Scan is not {} scan || !reset.Started)return;
        var going=scan.Going;
        var left=going.Where(i=>i.Result!="Gone").ToArray();
        string gone=string.Join(", ",ResetScan.Parts.Select(p=>(p.Part,Count:going.Count(i=>i.Part==p.Part && i.Result=="Gone" && !IsDefaults(i)))).Where(p=>p.Count>0 && p.Part!=ResetPart.Preview).Select(p=>PartCount(p.Part,p.Count)));
        if(gone!="")Words(body,"Deleted: "+gone+".",muted:false);
        if(going.Any(i=>IsDefaults(i) && i.Result=="Gone"))Words(body,"Security defaults are on, so administrators need MFA.",muted:false);
        if(going.Any(i=>i.Part==ResetPart.Preview && i.Result=="Gone"))
            Words(body,scan.PreviewHidden?"Entra accepted turning off the modernized UX preview. The app can’t read it back, so look in Entra under Custom branding, then Branding themes.":"The modernized UX preview is off.",muted:false);
        if(left.Length>0)
        {
            var tried=left.Where(i=>i.Result!="").ToArray();
            int rest=left.Length-tried.Length;
            Tip(body,(tried.Length>0?"Some items are still there. ":"")+(rest>0?Counted("",rest,"item wasn’t","items weren’t").Trim()+" reached. ":"")+"Choose Check what’s left to go on. Your files stay valid, so you don’t have to save them again.",true);
            if(tried.Length>0){
                var table=GuideTable("Not deleted",tried.Select(i=>new GroupLine(i.Name,i.Part==ResetPart.Preview?"Setting":ResetScan.Parts.Single(p=>p.Part==i.Part).Title,i.Problem,"Warn")).ToArray(),("Name",nameof(GroupLine.Person),1),("Kind",nameof(GroupLine.Group),.5),("What Entra said",nameof(GroupLine.Outcome),2.2));
                // Entra's answer is what helps, so it is never cut off.
                table.RowHeight=double.NaN;
                table.MinRowHeight=34;
                body.Children.Add(table);
            }
        }
        DrawTook(body,reset.Took);
        var actions=Actions(body,10);
        if(left.Length>0)Action(actions,"Check what’s left",()=>_=CheckLeft(),quiet:false);
        else if(reset.Setup)Action(actions,"Import a setup",()=>{reset=new();StartSnapshots(Areas.Everything);snap.Task=SnapshotTask.Import;ShowScreen(guide!.Included.Single(s=>s.Name=="Backup"));},quiet:false);
        if(left.Length==0)Action(actions,"Check what’s left",()=>_=CheckLeft());
        Heading(body,"Good to know",20);
        List<string> notes=[];
        if(going.Any(i=>i.Result=="Gone" && i.Part is ResetPart.Customers or ResetPart.Groups or ResetPart.Apps))notes.Add("**Something you need back?** Entra keeps customers, groups and apps for 30 days. Choose Backup & restore, then Bring back something deleted.");
        if(reset.Backup!=null)notes.Add($"**The rest is in your backup**, {Path.GetFileName(reset.BackupPath)}. Import it to bring back flows, themes, branding and policies.");
        notes.Add("**It can take a few minutes** before every page in Entra shows it.");
        Numbered(body,null,[..notes]);
        if(reset.Journal!="" && File.Exists(reset.Journal)){body.Children.Add(new Border{Height=14});body.Children.Add(FileSummary(Path.GetFileName(reset.Journal),"The IDs of what was deleted, next to your backup. No names.","\uE9F9"));}
    }

    internal async Task CheckLeft()
    {
        var plan=reset;
        if(!await LookAtTenant() || reset!=plan || guide==null)return;
        plan.Started=false;
        ShowScreen(guide.Included.Single(s=>s.Name=="What goes"));
    }
}
