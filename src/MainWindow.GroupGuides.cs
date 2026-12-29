using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;

namespace Eeid;

// Create groups, add members and remove members. Each one works for one or for many.
public partial class MainWindow
{
    sealed class GroupWork:PersonSearch
    {
        internal Goal Mode=Goal.CreateGroup;
        // One group to create, or one person to add or remove.
        internal bool? One;
        internal string Name="",Alias="",App="",FileName="",Issue="";
        internal bool AliasTyped,Fixed;
        internal readonly List<DirectoryChoice> Groups=[];
        internal Import? File;
        internal int Column=-1;
        internal GroupPlan? Plan;
        // A list checked without a tenant.
        internal GroupRow[]? Offline;
        internal bool Adding=>Mode==Goal.AddMembers;
        internal int Changes=>Plan?.Rows.Count(r=>r.Changes)??0;
        internal void Forget(){Plan=null;Offline=null;Issue="";}
    }

    sealed record GroupLine(string Person,string Group,string Outcome,string Tone);

    GroupWork work=new();
    // Handed back to the app page that asked for a group.
    DirectoryChoice? createdGroup;

    void OpenGroupTask(object sender,RoutedEventArgs e)
    {
        if(sender==OpenSmartGroup)StartSmart();
        else if(sender==OpenGroups)StartNewGroups();
        else StartMembers(sender==OpenRemoval?Goal.RemoveMembers:Goal.AddMembers);
    }

    void StartNewGroups(GroupSpec? prepared=null,string app="")
    {
        work=new(){App=app,Name=prepared?.Name??"",Alias=prepared?.Alias??"",AliasTyped=prepared!=null,Fixed=prepared!=null};
        if(prepared!=null)work.One=true;
        ClearDrafts();
        OpenGuide(new("Groups","Create groups",[
            new("Groups","What do you want to create?","These are security groups. You choose who belongs, and an app can use the group to decide who gets in.",DrawNewGroups){Needs=NewGroupsIssue},
            ..GroupEnd()
        ]){Need=()=>AccessNeed.For(Goal.CreateGroup),Closed=()=>{work=new();ClearDrafts();},TenantChanged=_=>{
            work.Forget();
            guide!.Current=guide.Included[0];}});
    }

    void StartMembers(Goal mode,DirectoryChoice? group=null,string app="")
    {
        work=new(){Mode=mode,App=app};
        if(group!=null)work.Groups.Add(group);
        bool adding=mode==Goal.AddMembers;
        var plan=new GuidePlan("Groups",adding?"Add members":"Remove members",[
            new("Groups",adding?"Which group should they join?":"Which group should they leave?","Choose more than one if the same people belong in each.",DrawTargets)
                {Needs=()=>work.Groups.Count==0?"Choose a group":null},
            new("People",adding?"Who should be added?":"Who should be removed?","",DrawMembers){Needs=MembersIssue},
            ..GroupEnd()
        ]){Need=()=>AccessNeed.For(mode),Closed=()=>work=new(),TenantChanged=cleared=>{
            // Groups, people and results belong to the tenant they came from.
            if(cleared)work=new(){Mode=mode};
            work.Forget();
            guide!.Current=guide.Included[cleared?0:Math.Min(1,Array.IndexOf(guide.Included,guide.Current))];}};
        // The group is already known when an app opened this.
        if(group!=null)plan.Current=plan.Included[1];
        OpenGuide(plan);
    }

    GuideScreen[] GroupEnd()=>[
        new("Check","","",DrawGroupCheck){Title=GroupQuestion,Enter=()=>_=CheckGroups(),
            Needs=()=>work.Offline!=null?"Connect a tenant to make these changes":work.Plan==null?"Check first":work.Plan.CanApply?null:work.Plan.Rows.Any(r=>r.Action=="Unresolved")?"Fix the list first":"There is nothing to change",
            Move=()=>new(GroupVerb(),ConfirmGroups)},
        new("Done","","",DrawGroupDone){Title=GroupResult,Move=()=>new(returnToClient==null?"Finish":"Back to the app",()=>Back(this,new()))}];

    static string PeopleCount(int count)=>count==1?"1 person":$"{count:N0} people";

    // ---- Create ----

    void DrawNewGroups(StackPanel body)
    {
        if(work.App!="")Tip(body,work.Fixed?$"This group is for testers of {work.App}. Keep the name, because the app page uses it to recognize the group.":$"You can assign the new group to {work.App} when you return.");
        if(work.App!="")body.Children.Add(new Border{Height=14});
        if(!work.Fixed)
        {
            var ways=CardGrid(body,2);
            Choice(ways,"\uE716","One group","Enter a name.",work.One==true,()=>work.One=true);
            Choice(ways,"\uE9D5","Several groups","Type the names or use a CSV.",work.One==false,()=>work.One=false);
        }
        if(work.One==false)
        {
            Heading(body,"The groups");
            GroupCreate.Visibility=Visibility.Visible;
            Borrow(GroupCreate,body);
            return;
        }
        if(work.One!=true)return;
        if(!work.Fixed)Heading(body,"The group");
        TextBox alias=null!;
        bool filling=false;
        Row(body,"Name","People see this in Entra and in access requests",Input("Group name",work.Name,text=>{
            work.Name=text;
            if(work.AliasTyped)return;
            filling=true;
            alias.Text=GroupSpec.Suggest(text);
            filling=false;
        }));
        alias=Input("Short name",work.Alias,text=>{work.Alias=text;work.AliasTyped|=!filling && text!="";});
        Row(body,"Short name","Entra needs one for every group. It has no spaces",alias);
    }

    string? NewGroupsIssue()
    {
        if(work.One==null)return "Choose an option";
        if(work.One==true && work.Name=="")return "Enter a name";
        try{GroupsRequest().Validate();return null;}
        catch(InvalidDataException ex){return work.One==true?ex.Message.Replace("Row 1 needs","This group needs"):ex.Message;}
    }

    // ---- Groups and people ----

    void DrawTargets(StackPanel body)
    {
        if(work.App!="")Tip(body,$"Opened from {work.App}. A change here applies everywhere this group is used.");
        GroupPicker(body,id=>work.Groups.Any(g=>g.Id==id),group=>work.Groups.Add(group));
        if(work.Groups.Count==0)
        {
            Words(body,graph==null?"Without a tenant, paste the group’s object ID.":"Search by name or paste an object ID. Groups that fill themselves, sync from elsewhere or give administrator roles can’t be used.",top:10);
            return;
        }
        Heading(body,work.Groups.Count==1?"1 group":$"{work.Groups.Count} groups");
        foreach(var group in work.Groups.ToArray())ListLine(body,group.Name,group.Name==UnnamedGroup?group.Identifier:"","Take off the list",()=>work.Groups.Remove(group));
    }

    const string UnnamedGroup="Group by ID";

    // Choosing a group adds it straight away, so nobody has to press a second button.
    void GroupPicker(StackPanel body,Func<Guid,bool> taken,Action<DirectoryChoice> add)
    {
        var picker=new DirectoryPicker();
        picker.Configure(graph?.Tenant.Id,LookupKind.SecurityGroups);
        picker.Requested+=FindTargets;
        picker.TextChanged+=(_,_)=>{
            if(!Guid.TryParse(picker.Text,out var id) || id==Guid.Empty)return;
            string name=Guid.TryParse(picker.Entry.Text,out _)?UnnamedGroup:picker.Entry.Text;
            if(taken(id)){Status.Text="This group is already in the list.";picker.Clear();return;}
            add(new(id,name));
            Status.Text="Ready";
            DrawScreen();
        };
        body.Children.Add(picker);
    }

    void ListLine(Panel body,string name,string note,string button,Action run,bool faded=false,bool offered=true)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,0,4),MinHeight=34};
        if(button!="")
        {
            var change=new Button{Content=button,Style=(Style)Resources["Quiet"],Padding=new Thickness(10,5,10,5),IsEnabled=offered};
            System.Windows.Automation.AutomationProperties.SetName(change,button+" "+name);
            change.Click+=(_,_)=>{run();DrawScreen();};
            DockPanel.SetDock(change,Dock.Right);
            row.Children.Add(change);
        }
        if(note!="")
        {
            var state=new TextBlock{Text=note,FontSize=13,Foreground=Muted,Margin=new Thickness(12,0,12,0),VerticalAlignment=VerticalAlignment.Center};
            DockPanel.SetDock(state,Dock.Right);
            row.Children.Add(state);
        }
        row.Children.Add(new TextBlock{Text=name,VerticalAlignment=VerticalAlignment.Center,Foreground=faded?Muted:Ink,TextDecorations=faded?TextDecorations.Strikethrough:null});
        body.Children.Add(row);
    }

    void DrawMembers(StackPanel body)
    {
        var ways=CardGrid(body,2);
        Choice(ways,"\uE77B","One person","Search by name, email or username.",work.One==true,()=>work.One=true);
        Choice(ways,"\uE9D5","A list of people","Use a CSV with one row for each person.",work.One==false,()=>work.One=false);
        if(work.One==true)
        {
            Heading(body,"Find the person");
            if(graph==null)Words(body,"Connect a tenant to search it. Without one, you can check a list and save a script.");
            else DrawPersonSearch(body,work);
            return;
        }
        if(work.One!=false)return;
        Heading(body,"The list");
        if(work.File is {} file)body.Children.Add(FileSummary(work.FileName,$"{file.Records.Count:N0} row{(file.Records.Count==1?"":"s")} · {file.Headers.Length} column{(file.Headers.Length==1?"":"s")}"));
        else if(work.Issue!="")Tip(body,work.Issue,true);
        else Words(body,"It needs a column with an object ID or sign-in email. Other columns are ignored. A report saved from Find users works too.");
        if(work.File?.Busy==true)Tip(body,OpenElsewhere);
        Action(Actions(body,10),work.File==null?"Choose CSV…":"Choose another file…",()=>{
            var open=new OpenFileDialog{Filter="CSV|*.csv",Title="Choose the list"};
            if(open.ShowDialog(this)==true)LoadMembers(open.FileName);
        },quiet:work.File!=null);
        if(work.File is not {} list)return;
        body.Children.Add(new Border{Height=12});
        Row(body,"Who each row is","The column with the object ID or sign-in email",Pick("Who each row is",list.Headers,work.Column<0?null:list.Headers[work.Column],name=>work.Column=Array.IndexOf(list.Headers,name)));
    }

    internal void LoadMembers(string path)
    {
        work.File=null;
        work.Issue="";
        try
        {
            var file=Import.Read(path);
            work.File=file;
            work.FileName=Path.GetFileName(path);
            work.Column=SignInSwitch.Column(file);
        }
        catch(Exception ex){work.Issue=Import.Explain(ex);}
        DrawScreen();
    }

    string? MembersIssue()
    {
        if(work.One==null)return "Choose an option";
        if(work.One==true)return graph==null?"Connect a tenant to continue":work.Chosen==null?work.Found is {Length:>0}?"Choose a person":"Search for a person":null;
        if(work.File==null)return "Choose a file";
        if(work.Column<0)return "Choose the column";
        try{GroupsRequest().Validate();return null;}
        catch(InvalidDataException ex){return ex.Message;}
    }

    // ---- Check ----

    GroupRequest GroupsRequest()
    {
        if(work.Mode==Goal.CreateGroup)return new(Goal.CreateGroup,Definitions:work.One==true?[new(work.Name,work.Alias)]:[..drafts.Select(d=>d.Snapshot())]);
        var ids=work.Groups.Select(g=>g.Id).ToArray();
        var file=work.One==true?Import.Make(["ObjectId"],[work.Chosen!.Id.ToString()]):work.File!;
        int column=work.One==true?0:work.Column;
        // A column is read as object IDs only when every cell is one.
        return new(work.Mode,ids.FirstOrDefault(),AdditionalGroups:ids[1..],File:file,Column:column,ById:file.Records.Count>0 && file.Records.All(r=>Guid.TryParse(r[column].Trim(),out _)));
    }

    internal async Task CheckGroups()
    {
        if(running!=null)return;
        var plan=work;
        plan.Forget();
        try
        {
            var request=GroupsRequest();
            var rows=request.Validate();
            if(graph is not {} directory){plan.Offline=rows;DrawScreen();return;}
            await Busy(plan.Mode==Goal.CreateGroup?"Checking the names…":"Checking who is in the group…",async ct=>{
                try
                {
                    var found=await new Groups(directory).Preview(request,GroupProgress,ct);
                    ct.ThrowIfCancellationRequested();
                    plan.Plan=found;
                    // Groups added by ID get their real names.
                    foreach(var row in found.Rows.DistinctBy(r=>r.TargetId))
                        if(plan.Groups.FindIndex(g=>g.Id==row.TargetId) is >=0 and var at)plan.Groups[at]=plan.Groups[at] with{Name=row.TargetName};
                    Status.Text="Check complete. Nothing was changed.";
                }
                catch(GraphError error) when(error.Status is 403 or 404){Status.Text=error.Status==404?"A group no longer exists. Go back and choose it again.":"Entra refused this check. Your role may not allow it, or access is missing.";}
                catch(InvalidDataException ex){Status.Text=ex.Message;}
            });
        }
        catch(InvalidDataException ex){Status.Text=ex.Message;}
        if(work!=plan || guide==null)return;
        if(plan.Plan==null)plan.Issue=Status.Text;
        DrawScreen();
    }

    string GroupTargets()=>work.Groups.Count==1?work.Groups[0].Name:$"{work.Groups.Count} groups";

    string GroupVerb()=>work.Mode==Goal.CreateGroup?work.Changes>1?$"Create {work.Changes:N0} groups":"Create group":
        work.One==true || work.Changes==0?work.Adding?"Add to group":"Remove from group":$"{(work.Adding?"Add":"Remove")} {PeopleCount(Persons(r=>r.Changes))}";

    int Persons(Func<GroupRow,bool> which)=>work.Plan?.Rows.Where(which).Select(r=>r.Record).Distinct().Count()??0;

    string GroupQuestion()
    {
        if(work.Offline is {} rows)return work.Mode==Goal.CreateGroup?rows.Length==1?"The name can be used":"The list looks right":"The list looks right";
        if(work.Plan is not {} plan)return work.Mode==Goal.CreateGroup?"Checking the names":"Checking who is in the group";
        if(work.Mode==Goal.CreateGroup)return work.Changes switch{0=>plan.Rows.Length==1?"This group already exists":"These groups already exist",1=>$"Create {plan.Rows.First(r=>r.Changes).Label}?",_=>$"Create {work.Changes:N0} groups?"};
        if(Persons(r=>r.Action=="Unresolved") is >0 and var lost)return $"{PeopleCount(lost)} couldn’t be found";
        string who=work.One==true?plan.Rows[0].Label:PeopleCount(Persons(r=>r.Changes));
        if(work.Changes==0)return work.One==true?$"{who} is {(work.Adding?"already":"not")} in {(work.Groups.Count==1?GroupTargets():"these groups")}":work.Adding?"Everyone is already in the group":"Nobody on the list is in the group";
        return work.Adding?$"Add {who} to {GroupTargets()}?":$"Remove {who} from {GroupTargets()}?";
    }

    void DrawGroupCheck(StackPanel body)
    {
        if(work.Issue!=""){Tip(body,work.Issue,true);Action(Actions(body,12),"Check again",()=>_=CheckGroups());return;}
        if(work.Offline is {} rows)
        {
            Words(body,work.Mode==Goal.CreateGroup?"Connect a tenant to see if these names are free and to create the groups here, or save a script to run later.":
                $"{PeopleCount(rows.Length)} for {(work.Groups.Count==1?"1 group":$"{work.Groups.Count} groups")}. Connect a tenant to see who would change"+(helpDesk?".":", or save a script to run later."));
            if(!helpDesk)Action(Actions(body,10),"Save as PowerShell…",SaveGroupScript);
            return;
        }
        if(work.Plan is not {} plan){Words(body,"This only reads your tenant. Nothing is changed.");return;}
        DrawGroupRows(body);
        if(plan.Rows.Any(r=>r.Action=="Unresolved"))
        {
            Tip(body,"Nothing is changed until everyone on the list is found. Correct or remove those rows in the file, then choose it again.",true);
            Action(Actions(body,12),"Check again",()=>_=CheckGroups());
            return;
        }
        if(work.Changes==0)return;
        if(work.App!="" && work.Mode!=Goal.CreateGroup)Tip(body,$"This applies everywhere {(work.Groups.Count==1?"this group is":"these groups are")} used, not only in {work.App}.");
        else if(work.Mode==Goal.CreateGroup)Tip(body,"New groups start empty and don’t open any app until you assign them."+(plan.Rows.Any(r=>!r.Changes)?" Groups that already exist are left as they are.":""));
        else Tip(body,work.Adding?"They get access to every app this group opens, the next time they sign in.":"They can lose access to apps that use this group. Their accounts and other groups stay as they are.");
        if(!helpDesk && (work.Mode==Goal.CreateGroup || work.One==false))Action(Actions(body,10),"Save as PowerShell…",SaveGroupScript);
    }

    static string GroupOutcome(GroupRow row)=>row.Status switch{
        "Completed"=>row.Action switch{"Create"=>"Created","Add"=>"Added",_=>"Removed"},
        "Unknown"=>"Not confirmed. Check it in Entra","Not run"=>"Not changed",
        var status when status.StartsWith("Failed")=>$"Refused by Entra ({status[7..]})",
        _=>row.Action switch{"Create"=>"Will be created","Blocked"=>"Already exists","Add"=>"Will be added","Remove"=>"Will be removed","Keep"=>"Already a member","Absent"=>"Not a member",
            _=>row.Detail=="Retry preview"?"Entra was busy. Check again":"Not found, or more than one match"}};

    static string GroupTone(GroupRow row)=>row.Status is "Unknown" || row.Status.StartsWith("Failed") || row.Action is "Unresolved" or "Blocked"?"Warn":row.Changes && row.Status is "Preview" or "Completed"?"Good":"";

    void DrawGroupRows(StackPanel body)
    {
        var plan=work.Plan!;
        bool applied=plan.Rows.Any(r=>r.Status!="Preview"),create=work.Mode==Goal.CreateGroup;
        if(work.One==true)
        {
            var first=plan.Rows[0];
            body.Children.Add(create?FileSummary(first.Label,"Security group   ·   "+first.Detail,"\uE716"):FileSummary(first.Label,work.Chosen!.SignIn,"\uE77B"));
            body.Children.Add(new Border{Height=14});
            if(create)
            {
                if(first.Action=="Blocked")Tip(body,"A group with this name or short name is already in your tenant. Go back and choose another name, or add members to the group you have.",true);
                else ColumnPreview(body,first.Id is {} id?[("Object ID",id.ToString(),"Identifies the group in files and scripts")]:[("Members","None","You add them after this"),("Email","None","Security groups can’t receive mail")],"Detail","Value","What it means");
                return;
            }
            ColumnPreview(body,plan.Rows.Select(r=>(r.TargetName,r.Action is "Keep" or "Remove"?"Member":"Not a member",GroupOutcome(r))),"Group",applied?"Before":"Now",applied?"Result":"What happens");
            return;
        }
        Words(body,string.Join("   ·   ",plan.Rows.GroupBy(r=>GroupOutcome(r)).OrderBy(g=>g.First().Changes?0:1).Select(g=>$"{g.Count():N0} {char.ToLowerInvariant(g.Key[0])+g.Key[1..]}")),muted:false);
        var lines=plan.Rows.OrderBy(r=>GroupTone(r) switch{"Warn"=>0,"Good"=>1,_=>2}).ThenBy(r=>r.Record).Select(r=>new GroupLine(r.Label,create?r.Detail:r.TargetName,GroupOutcome(r),GroupTone(r))).ToArray();
        body.Children.Add(GuideTable(create?"Groups in this list":"People in this list",lines,(create?"Group":"Person",nameof(GroupLine.Person),1.3),(create?"Short name":"Group",nameof(GroupLine.Group),1.2),(applied?"Result":"What happens",nameof(GroupLine.Outcome),1.2)));
    }

    // A plain table for results inside a step. The last column says what happens.
    DataGrid GuideTable(string name,Array rows,params (string Title,string Field,double Width)[] columns)
    {
        var table=new DataGrid{ItemsSource=rows,AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
            HorizontalGridLinesBrush=Frozen("#EBF0F5"),Background=System.Windows.Media.Brushes.White,BorderBrush=Edge,RowHeight=34,ColumnHeaderHeight=34,MaxHeight=300,Margin=new Thickness(0,8,0,0)};
        System.Windows.Automation.AutomationProperties.SetName(table,name);
        foreach(var (title,field,width) in columns)
            table.Columns.Add(new DataGridTextColumn{Header=title,Binding=new Binding(field){Mode=BindingMode.OneWay},Width=new DataGridLength(width,DataGridLengthUnitType.Star),
                ElementStyle=(Style)ConfigGrid.Resources[field==columns[^1].Field?"ConfigPlanned":"ConfigCell"]});
        return table;
    }

    // ---- Apply ----

    // A list or several new groups need the tenant's domain typed. One person or one group doesn't.
    void ConfirmGroups()
    {
        if(graph==null || running!=null || work.Plan is not {CanApply:true} plan)return;
        if(work.One!=true)
        {
            int leaving=plan.Rows.Count(r=>r.Action=="Remove");
            var names=string.Join("\n",work.Mode==Goal.CreateGroup?plan.Rows.Where(r=>r.Changes).Take(12).Select(r=>r.Label):work.Groups.Take(12).Select(g=>g.Name));
            int more=(work.Mode==Goal.CreateGroup?work.Changes:work.Groups.Count)-12;
            if(!Confirm(graph.Tenant,GroupQuestion(),GroupVerb(),names+(more>0?$"\nand {more:N0} more":""),
                leaving>0?[$"{PeopleCount(Persons(r=>r.Action=="Remove"))} can lose access to apps that use {(work.Groups.Count==1?"this group":"these groups")}."]:[]))return;
        }
        _=RunGroups();
    }

    internal async Task RunGroups()
    {
        if(graph is not {} directory || running!=null || work.Plan is not {CanApply:true} chosen)return;
        var plan=work;
        await Busy(plan.Mode==Goal.CreateGroup?"Creating groups…":plan.Adding?"Adding people…":"Removing people…",async ct=>{
            try
            {
                refreshNeeded=true;
                await new Groups(directory).Apply(chosen,GroupProgress,ct);
                Status.Text=chosen.Rows.Any(r=>r.Changes && r.Status!="Completed")?"Stopped before the end.":"Finished.";
            }
            catch(InvalidDataException ex){Status.Text=ex.Message;}
        },KeepOpen);
        if(chosen.Rows.Any(r=>r.Action=="Create" && r.Status!="Preview")){GroupId.InvalidateChoices();ReportId.InvalidateChoices();}
        if(work!=plan || guide==null)return;
        // Everything is checked again just before writing. If that fails, nothing was sent.
        if(chosen.Rows.All(r=>r.Status=="Preview")){plan.Plan=null;plan.Issue=Status.Text;DrawScreen();return;}
        createdGroup=plan.Mode==Goal.CreateGroup && chosen.Rows is [{Status:"Completed",Id:{} id} only]?new(id,only.Label):null;
        ShowScreen(guide.Included.Single(s=>s.Name=="Done"));
    }

    string GroupResult()
    {
        if(work.Plan is not {} plan)return "";
        int done=plan.Rows.Count(r=>r.Status=="Completed");
        if(done<work.Changes)return done==0?"Nothing was confirmed":"Not everything was changed";
        if(work.Mode==Goal.CreateGroup)return done==1?$"{plan.Rows.First(r=>r.Changes).Label} was created":$"{done:N0} groups were created";
        string who=work.One==true?plan.Rows[0].Label:PeopleCount(Persons(r=>r.Changes));
        return $"{who} {(work.One==true || Persons(r=>r.Changes)==1?"was":"were")} {(work.Adding?"added to":"removed from")} {GroupTargets()}";
    }

    void DrawGroupDone(StackPanel body)
    {
        if(work.Plan is not {} plan)return;
        DrawGroupRows(body);
        bool open=plan.Rows.Any(r=>r.Changes && r.Status!="Completed"),create=work.Mode==Goal.CreateGroup;
        if(open)Tip(body,plan.Rows.Any(r=>r.Status=="Failed 403")?"Entra refused this. Your role may not allow it, or this app registration lacks a permission."+(work.Changes>1?" The rest was not tried.":""):
            "It stopped at the first problem. Checking again shows what is left. A new group can take a minute to appear.",true);
        else if(createdGroup!=null)Tip(body,returnToClient==null?"The group is empty. Add members, then assign it to an app on the Apps page.":$"Go back to assign it to {work.App}. The group is empty until you add members.");
        var actions=Actions(body,12);
        if(open)Action(actions,"Check again",()=>ShowScreen(guide!.Included.Single(s=>s.Name=="Check")),quiet:false);
        if(createdGroup is {} made && !open)Action(actions,"Add members",()=>{string app=work.App;CloseGuide();StartMembers(Goal.AddMembers,made,app);});
        if(work.One!=true)Action(actions,"Save the results…",()=>ExportGroups(plan));
        if(open || returnToClient!=null)return;
        if(create)Action(actions,"Create another group",()=>{CloseGuide();StartNewGroups();});
        else if(work.One==true)Action(actions,work.Adding?"Add someone else":"Remove someone else",()=>{
            work.Forget();
            work.Found=null;work.Chosen=null;work.Text=work.Note="";
            ShowScreen(guide!.Included.Single(s=>s.Name=="People"));
        });
    }

    void SaveGroupScript()
    {
        try
        {
            var tool=ScriptExport.For(work.Mode);
            var code=ScriptExport.Build(work.Mode,graph?.Tenant.Id,group:GroupsRequest());
            var dialog=ScriptDialog(tool.FileName);
            if(dialog.ShowDialog(this)!=true)return;
            File.WriteAllText(dialog.FileName,code);
            Status.Text="Script saved. It shows a preview first."+(work.Mode==Goal.CreateGroup?"":" Keep the CSV with it, because the script reads the list from there.");
            ScriptSaved(dialog.FileName);
        }
        catch(InvalidDataException ex){Status.Text=ex.Message;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot save the script. Check the folder permissions.";}
    }
}
