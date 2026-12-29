using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// Customers in an encrypted file: save them, look inside, and put them back here or in another tenant.
public partial class MainWindow
{
    enum Crowd { None, Everyone, Group, List }

    sealed class CrowdPlan
    {
        // Export
        internal Crowd Who;
        internal Guid GroupId;
        internal string GroupName="",FileName="",Issue="";
        internal Import? List;
        internal int Column=-1;
        internal PersonKey Key;
        internal bool Recalled;
        internal string Field="";
        internal bool Mfa;
        internal string Phrase="",Again="",Saved="";
        // Import
        internal string Path="";
        internal bool Locked;
        internal PeopleFile? File;
        internal PeopleParts Parts=PeopleParts.All;
        internal string Only="";
        internal bool Create=true,Off;
        internal PeopleNow? Now;
        internal PersonRow[] Rows=[];
        internal string[] Missing=[];
        internal bool Tried,Applied;
        internal RunTime Took;
        internal string Recovery="";
        internal PeopleJournal? Journal;
        // Undo
        internal PeopleJournal.Entry[]? Entries;
        internal (int Deleted,int Kept)? Undone;
        internal PeopleChoice Choice=>new(Parts,Only,Off,Create);
        internal bool Same=>File!=null && Now!=null && File.TenantId==Now.File.TenantId;
        internal int Todo=>Rows.Count(r=>r.Writable);
        internal void Forget(){Now=null;Rows=[];Missing=[];Tried=Applied=false;Recovery="";Journal=null;Undone=null;}
    }

    CrowdPlan crowd=new();
    static string Crowded(int count)=>count==1?"1 customer":$"{count:N0} customers";

    AccessNeed? CustomerNeed()
    {
        if(snap.Task==SnapshotTask.Save)return new("Export customers",Graph.PeopleScopes(crowd.Mfa),[]);
        if(crowd.Entries!=null)return new("Undo an import of customers",["User.Read.All","GroupMember.Read.All"],["User.DeleteRestore.All"]);
        if(crowd.File==null)return null;
        List<string> write=[];
        if(crowd.Rows.Length>0)write.AddRange(PeoplePlan.Scopes(crowd.Rows));
        else
        {
            if(crowd.Create)write.Add("User.Create");
            if(crowd.File.TenantId==graph?.Tenant.Id)write.Add("User.DeleteRestore.All");
            if(crowd.Parts.HasFlag(PeopleParts.Profile))write.Add("User.ReadUpdate.All");
            if(crowd.Parts.HasFlag(PeopleParts.SignIn))write.Add(SignInSwitch.Permission);
            if(crowd.Parts.HasFlag(PeopleParts.Groups) && crowd.File.Groups.Length>0)write.Add("GroupMember.ReadWrite.All");
            if(crowd.Parts.HasFlag(PeopleParts.Roles) && crowd.File.Apps.Length>0)write.Add("AppRoleAssignment.ReadWrite.All");
        }
        return new("Import customers",Graph.PeopleScopes(false),[..write]);
    }

    // ---- Export ----

    GuideScreen[] CustomerExport(Func<bool> included)=>[
        new("Customers","Which customers?","Administrators and guests are always left out.",DrawCrowd){Included=included,Needs=()=>crowd.Who switch{Crowd.None=>"Choose an option",Crowd.Group when crowd.GroupId==default=>"Choose a group",
            Crowd.List when crowd.List==null=>"Choose a file",Crowd.List when crowd.Column<0=>"Choose the column",_=>null}},
        new("Recognize","How do your apps know who someone is?","This is what your apps read from the NameID or a claim. An import finds people by it.",DrawPersonKey){Included=included,
            Needs=()=>crowd.Key==PersonKey.None?"Choose an option":crowd.Key==PersonKey.OwnId && crowd.Field==""?"Choose the attribute":null,Leave=ReadCustomers,Enter=RecallPersonKey},
        new("Check","","Nothing is saved yet.",DrawCrowdCheck){Included=included,Title=()=>crowd.File is {} file?Crowded(file.People.Length)+" found":"",Needs=()=>crowd.File is not {People.Length:>0}?"There is nobody to save":null},
        new("Passphrase","Choose a passphrase","It encrypts the file. Nobody can open the file without it, so keep it in your password manager.",DrawPassphrase){Included=included,Next="Save file…",
            Needs=()=>crowd.Phrase.Length<PeopleFile.Shortest?$"Use at least {PeopleFile.Shortest} characters":crowd.Phrase!=crowd.Again?"Enter the same passphrase twice":null,Leave=SaveCustomers},
        new("Saved","Your customers are saved","",DrawCustomersSaved){Included=included,Next="Finish"}];

    void DrawCrowd(StackPanel body)
    {
        void Pick(Crowd who){if(crowd.Who==who)return;crowd.Who=who;crowd.File=null;crowd.Issue="";}
        var ways=CardGrid(body,3);
        Choice(ways,"","Everyone","All customers in this tenant.",crowd.Who==Crowd.Everyone,()=>Pick(Crowd.Everyone));
        Choice(ways,"","A group","Members of one group.",crowd.Who==Crowd.Group,()=>Pick(Crowd.Group));
        Choice(ways,"","A list","People from a file.",crowd.Who==Crowd.List,()=>Pick(Crowd.List));
        if(crowd.Who==Crowd.Group)
        {
            Heading(body,"Which group?");
            var picker=new DirectoryPicker();
            picker.Configure(graph?.Tenant.Id,LookupKind.SecurityGroups);
            if(crowd.GroupId!=default)picker.SetCreated(new(crowd.GroupId,crowd.GroupName));
            picker.Requested+=FindTargets;
            picker.TextChanged+=(_,_)=>{
                Guid.TryParse(picker.Text,out var id);
                if(id!=crowd.GroupId)crowd.File=null;
                (crowd.GroupId,crowd.GroupName)=(id,picker.Entry.Text);
                CheckScreen();
            };
            body.Children.Add(picker);
        }
        if(crowd.Who==Crowd.List)
        {
            Heading(body,"Which file?");
            if(crowd.List is {} file)body.Children.Add(FileSummary(crowd.FileName,$"{file.Records.Count:N0} rows"));
            Action(Actions(body,10),crowd.List==null?"Choose file…":"Choose another…",()=>{
                var dialog=new OpenFileDialog{Filter="CSV file|*.csv",Title="Choose a list"};
                if(dialog.ShowDialog(this)==true)UseCrowdList(dialog.FileName);
            },quiet:crowd.List!=null);
            if(crowd.List is {} list)Row(body,"Who is this?","Email address, username or object ID",this.Pick("Column with the person",list.Headers,crowd.Column<0?null:list.Headers[crowd.Column],name=>{crowd.Column=Array.IndexOf(list.Headers,name);crowd.File=null;}));
            if(crowd.Issue!="")Tip(body,crowd.Issue,true);
        }
        if(crowd.Who!=Crowd.None)
        {
            body.Children.Add(new Border{Height=16});
            Option(body,"\uE72E","Note which MFA methods they have","A method can’t be saved or put back. This tells you who has to set it up again.",crowd.Mfa,on=>{crowd.Mfa=on;crowd.File=null;UpdateAccess();},"Needs one more permission, and an administrator role");
        }
    }

    internal void UseCrowdList(string path)
    {
        crowd.Issue="";
        crowd.File=null;
        try
        {
            crowd.List=Import.Read(path);
            crowd.FileName=Path.GetFileName(path);
            crowd.Column=Array.FindIndex(crowd.List.Headers,h=>new[]{"email","objectid","username","mail","id"}.Contains(h.Replace(" ","").ToLowerInvariant()));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException or FormatException){crowd.List=null;crowd.Issue=Import.Explain(ex);}
        DrawScreen();
    }

    void DrawPersonKey(StackPanel body)
    {
        void Pick(PersonKey key){crowd.Key=key;crowd.File=null;crowd.Recalled=false;}
        if(crowd.Recalled)Words(body,"Filled in with what you decided for this tenant. You can choose something else.");
        Choice(body,"\uE715","Their email address","The most common choice. It also works in another tenant.",crowd.Key==PersonKey.Email,()=>Pick(PersonKey.Email));
        Choice(body,"\uE8EC","An ID of your own","A customer number or another ID in a custom attribute. It also works in another tenant.",crowd.Key==PersonKey.OwnId,()=>{Pick(PersonKey.OwnId);if(customFields.Count==0)_=LoadCrowdFields();});
        if(crowd.Key==PersonKey.OwnId)
        {
            var names=customFields.Values.Select(Label).Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
            if(names.Length>0)Row(body,"Which attribute?","",this.Pick("Attribute with the ID",names,names.Contains(crowd.Field)?crowd.Field:null,name=>{crowd.Field=name;crowd.File=null;}));
            else Tip(body,"No custom attributes were found in this tenant.",true);
        }
        Choice(body,"\uE8D7","Their object ID in Entra","It stays the same when someone is brought back within 30 days. Someone who has to be created gets a new one, and you get a list of old and new IDs.",crowd.Key==PersonKey.ObjectId,()=>Pick(PersonKey.ObjectId));
        Choice(body,"\uE9CE","I’m not sure","People are then found by their email address. Test one sign-in per app after an import.",crowd.Key==PersonKey.Unsure,()=>Pick(PersonKey.Unsure));
    }

    // Starts with the answer from the New tenant wizard or Apps.
    void RecallPersonKey()
    {
        if(crowd.Key!=PersonKey.None || Decision is not {} plan || !AppIdentity.Decided(plan.Key))return;
        crowd.Key=plan.Key!.Value;
        crowd.Recalled=true;
        if(crowd.Key==PersonKey.OwnId && customFields.Count==0)_=LoadCrowdFields();
        else {RecallCrowdField();DrawScreen();}
    }

    // Only an attribute that this tenant has.
    void RecallCrowdField()
    {
        if(crowd is {Key:PersonKey.OwnId,Field:""} && OwnAttribute(Decision?.KeyName??"") is {} found)crowd.Field=Label(found);
    }

    async Task LoadCrowdFields()
    {
        if(graph==null || running!=null)return;
        await Busy("Reading custom attributes…",async ct=>{await ReadAttributes(ct,true);Status.Text="";});
        RecallCrowdField();
        if(guide?.Current.Name=="Recognize")DrawScreen();
    }

    internal async Task<bool> ReadCustomers()
    {
        if(graph is not {} directory)return false;
        var plan=crowd;
        plan.File=null;
        HashSet<string>? only=plan.Who!=Crowd.List?null:new(plan.List!.Records.Select(r=>r[plan.Column].Trim()).Where(v=>v!=""),StringComparer.OrdinalIgnoreCase);
        var ask=new PeopleAsk(plan.Key,plan.Key==PersonKey.OwnId?plan.Field:"",plan.Who==Crowd.Group?plan.GroupId:null,only,plan.Mfa);
        return await ConfigBusy("Reading customers…",async ct=>{
            var now=await directory.ReadPeople(ask,false,ShowReading,ct);
            plan.File=now.File.Trim();
            Status.Text="Nothing was saved yet.";
        }) && crowd==plan;
    }

    void ShowReading(string text,int done,int all)=>Dispatcher.Invoke(()=>{if(all>0)Count(text,done,all);else Status.Text=done>0?$"{text}   {done:N0}":text+"…";});

    void DrawCrowdCheck(StackPanel body)
    {
        if(crowd.File is not {} file)return;
        var (blank,twice)=file.Check();
        string key=file.Key switch{PersonKey.OwnId=>file.KeyField,PersonKey.ObjectId=>"object ID",_=>"email address"};
        void Fact(string label,string value)=>Row(body,label,"",new TextBlock{Text=value});
        Fact("Sign in with a password",$"{file.People.Count(p=>p.Password):N0}");
        Fact("Sign in with a code or another provider",$"{file.People.Count(p=>!p.Password):N0}");
        Fact("Groups they are in",$"{file.Groups.Length:N0}");
        Fact("Apps they have a role in",$"{file.Apps.Length:N0}");
        if(crowd.Mfa)Fact("Have an MFA method",$"{file.People.Count(p=>p.Mfa.Length>0):N0}");
        if(blank.Length==0 && twice.Length==0){Tip(body,$"Everyone has their own {key}, so an import can recognize each person.");}
        else
        {
            Tip(body,(blank.Length>0?$"{Crowded(blank.Length)} without {(key=="email address"?"an":"a")} {key}. ":"")+(twice.Length>0?$"{Crowded(twice.Length)} share {(twice.Length==2?"one":"the same")} {key}. ":"")+"They are saved, but an import can’t tell who they are in another tenant.",true);
            body.Children.Add(GuideTable("People to check",blank.Select(p=>new GroupLine(p.Name,p.Account,"No "+key,"Warn")).Concat(twice.OrderBy(p=>p.Key(file.Key,file.KeyField)).Select(p=>new GroupLine(p.Name,p.Account,"Shared: "+p.Key(file.Key,file.KeyField),"Warn"))).Take(500).ToArray(),
                ("Person",nameof(GroupLine.Person),1),("Account",nameof(GroupLine.Group),1.3),("Problem",nameof(GroupLine.Outcome),1.2)));
        }
        Tip(body,"Passwords and MFA methods can’t be read from Entra, so they are never in the file.");
    }

    void DrawPassphrase(StackPanel body)
    {
        Row(body,"Passphrase",$"At least {PeopleFile.Shortest} characters. A few random words work well",Hidden("Passphrase",crowd.Phrase,text=>crowd.Phrase=text));
        Row(body,"The same again","",Hidden("Repeat the passphrase",crowd.Again,text=>crowd.Again=text));
        Tip(body,"The file holds personal data. Delete it when you no longer need it. The passphrase can’t be recovered.",true);
    }

    async Task<bool> SaveCustomers()
    {
        if(crowd.File is not {} file)return false;
        var dialog=new SaveFileDialog{Filter="Customers, encrypted|*"+PeopleFile.Extension,FileName=$"customers-{Slug(file.TenantName)}-{DateTime.Now:yyyyMMdd-HHmm}{PeopleFile.Extension}"};
        return dialog.ShowDialog(this)==true && await SaveCustomersTo(dialog.FileName);
    }

    internal Task<bool> SaveCustomersTo(string path)
    {
        var (file,phrase,plan)=(crowd.File!,crowd.Phrase,crowd);
        return ConfigBusy("Encrypting…",async ct=>{
            var data=await Task.Run(()=>file.Seal(phrase),ct);
            await File.WriteAllBytesAsync(path,data,ct);
            plan.Saved=path;
            plan.Phrase=plan.Again="";
            Status.Text="File saved.";
        });
    }

    void DrawCustomersSaved(StackPanel body)
    {
        if(crowd.Saved=="" || crowd.File is not {} file)return;
        body.Children.Add(FileSummary(Path.GetFileName(crowd.Saved),Crowded(file.People.Length)+", encrypted","\uE72E"));
        Heading(body,"Good to know");
        Numbered(body,null,"**Save the setup too.** This file names groups, apps and attributes, but doesn’t hold them. Import the setup first.",
            "**People who come back need a new password.** They choose Forgot password on the sign-in page, so check that recovery works.",
            "**Someone deleted less than 30 days ago is brought back**, with the same object ID and password.");
    }

    // ---- Import ----

    GuideScreen[] CustomerImport(Func<bool> included)=>[
        new("Contents","What do you want to import?","Someone who is still there is only updated. An empty value in the file never clears anything.",DrawCrowdChoices){Included=()=>included() && crowd.Entries==null,
            Needs=()=>crowd.Parts==PeopleParts.None && !crowd.Create?"Choose at least one":null,Leave=CheckCustomers},
        new("Preview","","Nothing has changed yet.",DrawCrowdPreview){Included=()=>included() && crowd.Entries==null,Title=()=>crowd.Todo==0?"There is nothing to import":"What will happen",Move=CrowdMove},
        new("Result","","",DrawCrowdResult){Included=()=>included() && crowd.Entries==null,Title=()=>crowd.Rows.Any(r=>r.State is PersonState.Failed or PersonState.Unsure)?"Not everyone was imported":Crowded(crowd.Rows.Count(r=>r.State==PersonState.Done))+" imported",Next="Finish"},
        new("Undo","","",DrawCrowdUndo){Included=()=>included() && crowd.Entries!=null,Title=()=>crowd.Undone is {} done?$"{Counted("",done.Deleted,"account").Trim()} deleted":"Delete the accounts that this import made?",
            Needs=()=>crowd.Undone==null && graph!=null && crowd.Entries!.Any(e=>e.Tenant!=graph.Tenant.Id.ToString())?"Connect to the tenant of this import":null,
            Move=()=>crowd.Undone!=null || CrowdMade==0?new("Finish"):new(Counted("Delete",CrowdMade,"account"),()=>_=UndoCustomers())}];

    int CrowdMade=>crowd.Entries?.Where(e=>e.State=="created").DistinctBy(e=>e.New).Count()??0;

    void OpenCustomerFile(string path)
    {
        crowd=new(){Path=path};
        if(!path.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)){crowd.Locked=true;return;}
        try{crowd.Entries=PeopleJournal.Read(path);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){crowd.Issue=ex is InvalidDataException?ex.Message:"Cannot read this file. Check that it isn’t open or blocked.";}
    }

    string? CustomerFileNeeds()=>crowd.Entries!=null?graph==null?"Connect a tenant to continue":null:crowd.Locked?"Open the file with its passphrase":crowd.File==null?"Choose a file":graph==null?"Connect a tenant to continue":null;

    void DrawCustomerFile(StackPanel body)
    {
        void Another()=>Action(Actions(body,10),"Choose another…",ChooseFirst);
        if(crowd.Entries is {} entries){body.Children.Add(FileSummary(Path.GetFileName(crowd.Path),$"The journal of an import. It made {Counted("",CrowdMade,"account").Trim()}","\uE7A7"));Another();return;}
        if(crowd.File is not {} file)
        {
            if(crowd.Locked)
            {
                body.Children.Add(FileSummary(Path.GetFileName(crowd.Path),"Customers, encrypted","\uE72E"));
                Heading(body,"Passphrase");
                var line=new DockPanel();
                var open=new Button{Content="Open",Margin=new Thickness(10,0,0,0)};
                open.Click+=(_,_)=>_=UnlockCustomers();
                DockPanel.SetDock(open,Dock.Right);
                line.Children.Add(open);
                var box=Hidden("Passphrase",crowd.Phrase,text=>crowd.Phrase=text);
                box.KeyDown+=(_,e)=>{if(e.Key==System.Windows.Input.Key.Enter){e.Handled=true;_=UnlockCustomers();}};
                line.Children.Add(box);
                body.Children.Add(line);
            }
            if(crowd.Issue!="")Tip(body,crowd.Issue,true);
            Another();
            return;
        }
        body.Children.Add(FileSummary($"{Crowded(file.People.Length)} of {file.TenantName}, {file.Captured.ToLocalTime():d MMM yyyy, HH:mm}",
            string.Join("  ·  ",new[]{Counted("",file.Groups.Length,"group").Trim(),Counted("",file.Apps.Length,"app").Trim(),Counted("",file.Fields.Length,"custom attribute").Trim()}),"\uE716"));
        Another();
        if(graph==null)return;
        bool same=file.TenantId==graph.Tenant.Id;
        Heading(body,"What this does");
        body.Children.Add(FileSummary(same?"Put customers back in "+graph.Tenant.Name:$"Bring customers of {file.TenantName} to {graph.Tenant.Name}",
            same?"Finds everyone again, updates what changed, and brings back who is gone.":"Finds people by "+(file.Key==PersonKey.OwnId?file.KeyField:"email address")+". Everyone else is made new, with a new object ID.",same?"\uE777":"\uE8AB"));
        if(!same)Tip(body,"These are real people. In a test tenant, a password reset, a sign-in code or an app can send them real emails.",true);
    }

    internal async Task UnlockCustomers()
    {
        var plan=crowd;
        if(running!=null || !plan.Locked || plan.Phrase=="")return;
        plan.Issue="";
        await Busy("Opening the file…",async ct=>{
            try
            {
                if(new FileInfo(plan.Path).Length>1_000_000_000)throw new InvalidDataException("This file is too large.");
                var data=await File.ReadAllBytesAsync(plan.Path,ct);
                plan.File=await Task.Run(()=>PeopleFile.Open(data,plan.Phrase),ct);
                (plan.Locked,plan.Phrase)=(false,"");
                Status.Text="";
            }
            catch(InvalidDataException ex){plan.Issue=ex.Message;Status.Text="";}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){plan.Issue="Cannot read this file. Check that it isn’t open or blocked.";Status.Text="";}
        });
        if(crowd!=plan || guide==null)return;
        DrawScreen();
        UpdateAccess();
    }

    void DrawCrowdChoices(StackPanel body)
    {
        if(crowd.File is not {} file)return;
        if(file.Groups.Length>0)
        {
            const string all="Everyone in the file";
            string Shown(NamedItem g)=>file.Groups.Count(o=>o.Name==g.Name)>1?$"{g.Name}  ·  {g.Id}":g.Name;
            Row(body,"Who?","Everyone, or the members of one group",Pick("Who to import",file.Groups.Select(Shown).Prepend(all),file.Groups.Where(g=>g.Id==crowd.Only).Select(Shown).FirstOrDefault()??all,text=>{crowd.Only=text==all?"":file.Groups.First(g=>Shown(g)==text).Id;crowd.Forget();}));
            Heading(body,"What?",10);
        }
        void Part(Panel into,PeopleParts part,string icon,string title,string detail,bool offered=true)=>
            Option(into,icon,title,detail,offered && crowd.Parts.HasFlag(part),on=>{crowd.Parts=on?crowd.Parts|part:crowd.Parts&~part;crowd.Forget();UpdateAccess();},offered?"":"Not in this file",offered:offered);
        var grid=CardGrid(body,2);
        Part(grid,PeopleParts.Profile,"\uE77B","Details","Name, address and custom attributes.");
        Part(grid,PeopleParts.Groups,"\uE902","Groups","Adds people. Never takes anyone out.",file.Groups.Length>0);
        Part(grid,PeopleParts.Roles,"\uE74C","App roles","Roles that a person has by name.",file.Apps.Length>0);
        Part(grid,PeopleParts.SignIn,"\uE72E","Sign-in on or off","Blocks and unblocks people as in the file.");
        Heading(body,"People who aren’t here");
        Option(body,"\uE8FA","Create them","With the same way to sign in. People with a password set a new one through Forgot password.",crowd.Create,on=>{crowd.Create=on;crowd.Forget();UpdateAccess();});
        if(crowd.Create)Option(body,"\uE769","Start with sign-in turned off","For a test, or until you have told people. Turn it on later under Users.",crowd.Off,on=>{crowd.Off=on;crowd.Forget();});
    }

    internal async Task<bool> CheckCustomers()
    {
        if(graph is not {} directory || crowd.File is not {} file)return false;
        var plan=crowd;
        plan.Forget();
        return await ConfigBusy("Reading customers…",async ct=>{
            bool same=file.TenantId==directory.Tenant.Id;
            var now=await directory.ReadPeople(new(file.Key,file.KeyField),same,ShowReading,ct);
            var made=PeoplePlan.Build(file,now,plan.Choice);
            if(made.Rows.Any(r=>r.State==PersonState.Create && r.Saved.Password))plan.Recovery=await directory.RecoveryReview(ct);
            ct.ThrowIfCancellationRequested();
            (plan.Now,plan.Rows,plan.Missing)=(now,made.Rows,made.Missing);
            Status.Text="Check complete. Nothing was changed.";
        }) && crowd==plan;
    }

    DataGrid CrowdTable()=>GuideTable("Customers in this import",crowd.Rows.OrderBy(r=>r.State switch{PersonState.Failed or PersonState.Unsure or PersonState.Check=>0,PersonState.Create or PersonState.BringBack=>1,PersonState.Update=>2,PersonState.Done=>3,_=>4}).ToArray(),
        ("Person",nameof(PersonRow.Person),1),("Account",nameof(PersonRow.Account),1.3),(crowd.Applied?"Result":"What happens",nameof(PersonRow.Outcome),1.5));

    void DrawCrowdPreview(StackPanel body)
    {
        if(crowd.Now==null)return;
        int Of(PersonState state)=>crowd.Rows.Count(r=>r.State==state);
        string[] counts=[..new[]{(Of(PersonState.Create),"to create"),(Of(PersonState.BringBack),"to bring back"),(Of(PersonState.Update),"to update"),(Of(PersonState.Check),"to check yourself"),(Of(PersonState.Same),"stay as they are"),(Of(PersonState.Done),"done")}
            .Where(c=>c.Item1>0).Select(c=>$"**{c.Item1:N0}** {c.Item2}")];
        Rich(body,string.Join("   ·   ",counts),true);
        if(crowd.Tried)Tip(body,"The first one is done. Look at that account, or sign in with it, before you import the others.");
        body.Children.Add(CrowdTable());
        if(crowd.Missing.Length>0)Tip(body,"Not in this tenant, so it is left out: "+string.Join(", ",crowd.Missing.Take(8))+(crowd.Missing.Length>8?$" and {crowd.Missing.Length-8} more":"")+". Import the setup first to include it.",true);
        if(Of(PersonState.Check)>0)Tip(body,"People to check yourself are left out. Nothing is guessed about them.",true);
        if(crowd.Recovery!="")Tip(body,"Password recovery: "+crowd.Recovery);
        if(!crowd.Same && Of(PersonState.Create)>0)Tip(body,"Everyone who is created gets a new object ID. You get a list of old and new IDs afterwards.");
    }

    GuideMove CrowdMove()
    {
        int left=crowd.Todo;
        if(left==0)return crowd.Rows.Any(r=>r.State==PersonState.Done)?new("Continue   →"):new("Finish",()=>Back(this,new()));
        return !crowd.Tried && left>1?new("Import 1 first",()=>_=ImportCustomers(1)):new(Counted("Import",left,crowd.Tried?"other":"customer"),()=>_=ImportCustomers(left));
    }

    internal async Task ImportCustomers(int most)
    {
        if(graph is not {} directory || running!=null || crowd is not {File:{} file,Now:{} now} plan || plan.Todo==0)return;
        var rows=plan.Rows;
        // Someone new shows more than someone who only changes.
        var turn=rows.Select((r,i)=>(r,i)).Where(p=>p.r.Writable).OrderBy(p=>p.r.State switch{PersonState.Create=>0,PersonState.BringBack=>1,_=>2}).Take(most).Select(p=>p.i).ToHashSet();
        if(turn.Count>1)
        {
            int Of(PersonState state)=>turn.Count(i=>rows[i].State==state);
            string text=string.Join("\n",new[]{(Of(PersonState.Create),"created"),(Of(PersonState.BringBack),"brought back"),(Of(PersonState.Update),"updated")}.Where(c=>c.Item1>0).Select(c=>$"{c.Item1:N0} {c.Item2}"));
            if(!Confirm(directory.Tenant,$"Import {Crowded(turn.Count)}?","Import",$"From   {file.TenantName}, {file.Captured.ToLocalTime():d MMM yyyy, HH:mm}\n\n{text}"+HowLong(turn.Count),plan.Same?[]:["These are real people. Apps and password resets in this tenant can send them real emails."]))return;
        }
        if(plan.Journal==null)
        {
            string name=$"import-{Slug(directory.Tenant.Name)}-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl";
            try{plan.Journal=new(Path.Combine(Path.GetDirectoryName(plan.Path)??"",name));}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException)
            {
                var picker=new SaveFileDialog{Filter="Journal|*.jsonl",FileName=name,Title="Where should the journal of this import go?"};
                if(picker.ShowDialog(this)!=true)return;
                try{plan.Journal=new(picker.FileName);}
                catch(Exception again) when(again is IOException or UnauthorizedAccessException){Status.Text="Nothing was imported, because the journal can’t be written there.";return;}
            }
        }
        await ConfigBusy("Importing customers…",async ct=>{
            await directory.PeopleAccess(turn.Select(i=>rows[i]),ct);
            refreshNeeded=true;
            var part=turn.Order().Select(i=>rows[i]).ToArray();
            Awake.Keep(true);
            Outcome outcome;
            try{outcome=await Eeid.Crowd.Run(directory,part,r=>r.Writable,r=>directory.ImportPerson(r,plan.Choice,now.Store,plan.Journal,ct),Paced("Importing customers"),ct,r=>r.State is PersonState.Failed or PersonState.Unsure);}
            finally{Awake.Keep(false);}
            int at=0;
            foreach(var i in turn.Order())rows[i]=part[at++];
            plan.Took+=outcome.Time;
            LogResult(part.Select(r=>r.State));
            Status.Text=outcome.Halted?outcome.Why:ct.IsCancellationRequested?"Stopped. The list shows who is done.":part.Any(r=>r.State is PersonState.Failed or PersonState.Unsure)?"Not everyone was imported. See the list.":most==1?"The first one is done.":"Import complete.";
        },KeepOpen);
        if(crowd!=plan || guide==null)return;
        if(rows.Any(r=>r.State==PersonState.Done))plan.Tried=true;
        if(plan.Todo>0 || rows.All(r=>r.State is PersonState.Same or PersonState.Check)){DrawScreen();return;}
        plan.Applied=true;
        ShowScreen(guide.Included.Last(s=>s.Name=="Result"));
    }

    void DrawCrowdResult(StackPanel body)
    {
        if(crowd is not {Applied:true,File:{} file})return;
        body.Children.Add(CrowdTable());
        DrawTook(body,crowd.Took,12);
        var made=crowd.Journal is {} log && File.Exists(log.Path)?ReadJournal(log.Path):[];
        var created=made.Where(e=>e.State=="created").ToArray();
        var actions=Actions(body,12);
        if(crowd.Rows.Any(r=>r.State is PersonState.Failed or PersonState.Unsure))Action(actions,"Check again",async()=>{crowd.Applied=false;if(await CheckCustomers() && guide!=null)ShowScreen(guide.Included.Last(s=>s.Name=="Preview"));},quiet:false);
        if(created.Length>0)Action(actions,"Save old and new IDs…",()=>{
            var names=file.People.ToDictionary(p=>p.Id);
            string text="Name,Account,OldObjectId,NewObjectId\r\n"+string.Concat(created.Select(e=>names.TryGetValue(e.Old,out var p)?$"{DirectoryReport.Cell(p.Name)},{DirectoryReport.Cell(p.Account)},{e.Old},{e.New}\r\n":""));
            var dialog=new SaveFileDialog{Filter="CSV file|*.csv",FileName=$"object-ids-{DateTime.Now:yyyyMMdd-HHmm}.csv"};
            if(dialog.ShowDialog(this)!=true)return;
            try{File.WriteAllText(dialog.FileName,text,Import.Spreadsheet);Status.Text="Saved. Keep it private, it holds names and addresses.";}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot save the file. Check the folder permissions.";}
        });
        if(created.Length>0)
        {
            Heading(body,"What is left for you");
            List<string> todo=[];
            if(crowd.Rows.Any(r=>r.State==PersonState.Done && r.Saved.Password))todo.Add("**Tell people to set a new password.** They choose Forgot password on the sign-in page. Email customers under Users can write to all of them.");
            if(crowd.Off)todo.Add("**Turn sign-in on** when you are ready. Use Turn sign-in on or off under Users.");
            todo.Add(file.Key==PersonKey.ObjectId?"**Give your apps the new object IDs.** Save the list above and change them in each app.":"**Sign in once to every app.** Check that the app recognizes the person.");
            if(file.People.Any(p=>p.Mfa.Length>0))todo.Add($"**{Crowded(file.People.Count(p=>p.Mfa.Length>0))} had an MFA method.** Everyone who was created sets it up at the next sign-in.");
            Numbered(body,null,[..todo]);
        }
        if(crowd.Journal is {} journal)
        {
            Heading(body,"To undo this");
            body.Children.Add(FileSummary(Path.GetFileName(journal.Path),"Import this journal to delete the accounts that were made. It holds object IDs and nothing else.","\uE7A7"));
        }
    }

    static PeopleJournal.Entry[] ReadJournal(string path)
    {
        try{return PeopleJournal.Read(path);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or InvalidDataException){return [];}
    }

    void DrawCrowdUndo(StackPanel body)
    {
        if(crowd.Undone is {} done)
        {
            Tip(body,done.Kept==0?"Entra keeps deleted accounts for 30 days.":$"{Counted("",done.Kept,"account").Trim()} stayed, because it has an administrator role by now or Entra refused. Look at those in Entra.",done.Kept>0);
            return;
        }
        Words(body,$"This import made {Counted("",CrowdMade,"account").Trim()}. Entra keeps deleted accounts for 30 days, so you can still bring them back.");
        int updated=crowd.Entries!.Count(e=>e.State!="created");
        if(updated>0)Tip(body,$"{Counted("",updated,"account").Trim()} that {(updated==1?"was":"were")} already here, or came back, will stay. Their changes aren’t undone.");
        if(graph!=null && !crowd.Entries!.All(e=>e.Tenant==graph.Tenant.Id.ToString()))Tip(body,"This journal belongs to another tenant. Connect to that one.",true);
    }

    internal async Task UndoCustomers()
    {
        if(graph is not {} directory || running!=null || crowd.Entries is not {} entries)return;
        var plan=crowd;
        if(!Confirm(directory.Tenant,$"Delete {Counted("",CrowdMade,"account").Trim()}?","Delete","Only accounts that this import made are deleted. Anything that changed in them since then goes with them.",["These people can’t sign in any more."]))return;
        await ConfigBusy("Deleting accounts…",async ct=>{
            refreshNeeded=true;
            plan.Undone=await directory.UndoPeople(entries,Paced("Deleting accounts"),ct);
            Status.Text="Done.";
        },KeepOpen);
        if(crowd==plan && guide!=null)DrawScreen();
    }
}
