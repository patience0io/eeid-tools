using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// Turn sign-in on or off, for one person or a list.
public partial class MainWindow
{
    sealed class SwitchPlan:PersonSearch
    {
        internal bool? On,List;
        internal Import? File;
        internal string FileName="",Issue="";
        internal int Column=-1;
        internal SwitchRow[] Rows=[];
        internal bool Checked;
        internal RunTime Took;
        internal SwitchRow[] Ready=>Rows.Where(r=>r.State==SwitchState.Ready).ToArray();
    }

    SwitchPlan access=new();

    void StartSwitch(object sender,RoutedEventArgs e)
    {
        access=new();
        OpenGuide(new("Users","Turn sign-in on or off",[
            new("Start","What do you want to do?","The account, its groups and its details stay as they are.",body=>{
                Choice(body,"\uE72E","Turn sign-in off","These people can’t sign in to any app until you turn it on again.",access.On==false,()=>{access.On=false;access.Checked=false;UpdateAccess();});
                Choice(body,"\uE785","Turn sign-in on","These people can sign in again, with the groups and app access they still have.",access.On==true,()=>{access.On=true;access.Checked=false;UpdateAccess();});
                Words(body,"To delete or restore someone, use Users in the Entra admin center. Entra keeps deleted users for 30 days.",top:14);
            }){Needs=()=>access.On==null?"Choose an option":graph==null?"Connect a tenant to continue":null},
            new("People","Who is it for?","Only customers can be changed. Administrators, guests and work accounts are always left out.",DrawSwitchPeople)
                {Needs=()=>access.List switch{null=>"Choose an option",false=>access.Chosen==null?access.Found is {Length:>0}?"Choose a person":"Search for a person":null,
                    _=>access.File==null?"Choose a file":access.Column<0?"Choose the column":null}},
            new("Check","","",DrawSwitchCheck){Title=SwitchQuestion,Enter=()=>_=CheckSwitch(),Needs=()=>!access.Checked?"Check the list first":access.Ready.Length==0?"There is nobody to change":null,
                Move=()=>new(access.Ready.Length>1?$"Turn {OnOff} for {access.Ready.Length:N0} people":$"Turn sign-in {OnOff}",ConfirmSwitch)},
            new("Done","","",DrawSwitchDone){Title=()=>{int done=access.Rows.Count(r=>r.State==SwitchState.Done);return $"Sign-in is {OnOff} for {(done==1?access.Rows.Single(r=>r.State==SwitchState.Done).Person:$"{done:N0} people")}";},
                Needs=()=>null,Next="Finish"}
        ]){Need=()=>access.On==null?null:new("Turn sign-in on or off",["User.Read.All","GroupMember.Read.All"],[SignInSwitch.Permission]),Closed=()=>access=new(),
            TenantChanged=cleared=>{if(!cleared)return;access=new(){On=access.On};guide!.Current=guide.Included[0];}});
    }

    string OnOff=>access.On==true?"on":"off";

    void DrawSwitchPeople(StackPanel body)
    {
        var ways=CardGrid(body,2);
        Choice(ways,"\uE77B","One person","Search by name, email or username.",access.List==false,()=>{access.List=false;access.Checked=false;});
        Choice(ways,"\uE9D5","A list of people","Use a CSV with one row for each person.",access.List==true,()=>{access.List=true;access.Checked=false;});
        if(access.List==false){Heading(body,"Find the person");DrawPersonSearch(body,access);return;}
        if(access.List!=true)return;
        Heading(body,"The list");
        if(access.File is {} file)body.Children.Add(FileSummary(access.FileName,$"{file.Records.Count:N0} row{(file.Records.Count==1?"":"s")} · {file.Headers.Length} column{(file.Headers.Length==1?"":"s")}"));
        else if(access.Issue!="")Tip(body,access.Issue,true);
        else Words(body,"It needs a column with an object ID, sign-in email or username. Other columns are ignored. A report saved from Find users works too.");
        if(access.File?.Busy==true)Tip(body,OpenElsewhere);
        Action(Actions(body,10),access.File==null?"Choose CSV…":"Choose another file…",()=>{
            var open=new OpenFileDialog{Filter="CSV|*.csv",Title="Choose the list"};
            if(open.ShowDialog(this)==true)LoadSwitchFile(open.FileName);
        },quiet:access.File!=null);
        if(access.File is not {} list)return;
        body.Children.Add(new Border{Height=12});
        Row(body,"Who each row is","The column with the object ID, email or username",Pick("Who each row is",list.Headers,access.Column<0?null:list.Headers[access.Column],name=>{access.Column=Array.IndexOf(list.Headers,name);access.Checked=false;}));
    }

    internal void LoadSwitchFile(string path)
    {
        access.File=null;
        access.Issue="";
        access.Checked=false;
        try
        {
            var file=Import.Read(path);
            access.File=file;
            access.FileName=Path.GetFileName(path);
            access.Column=SignInSwitch.Column(file);
        }
        catch(Exception ex){access.Issue=Import.Explain(ex);}
        DrawScreen();
    }

    internal async Task CheckSwitch()
    {
        if(graph is not {} directory || running!=null || access is not {On:{} on,List:{} many})return;
        var plan=access;
        plan.Checked=false;
        plan.Issue="";
        var rows=many?SignInSwitch.Rows(plan.File!,plan.Column):[new SwitchRow(1,plan.Chosen!.Id.ToString(),plan.Chosen.Id,plan.Chosen.Name,plan.Chosen.SignIn)];
        plan.Rows=[];
        await Busy("Checking each person…",async ct=>{
            await directory.SwitchAccess(false,ct);
            var outcome=await Eeid.Crowd.Run(directory,rows,r=>r.State==SwitchState.Unchecked,r=>directory.Switch(r,on,false,ct),Paced("Checking each person"),ct,r=>r.State==SwitchState.Failed);
            if(outcome.Halted){Status.Text=outcome.Why;return;}
            if(rows.Any(r=>r.State==SwitchState.Unchecked))throw new OperationCanceledException();
            SignInSwitch.RejectRepeats(rows);
            plan.Rows=rows;
            plan.Checked=true;
            Status.Text="Check complete. Nothing was changed.";
        });
        if(access!=plan || guide==null)return;
        if(!plan.Checked)plan.Issue=Status.Text;
        DrawScreen();
    }

    string SwitchQuestion()=>!access.Checked?"Checking who can be changed":access.Ready.Length switch{0=>"There is nobody to change",1=>$"Turn sign-in {OnOff} for {access.Ready[0].Person}?",var some=>$"Turn sign-in {OnOff} for {some:N0} people?"};

    void DrawSwitchCheck(StackPanel body)
    {
        if(!access.Checked)
        {
            if(access.Issue=="")Words(body,"This reads each account and its administrator roles. Nothing is changed.");
            else{Tip(body,access.Issue,true);Action(Actions(body,12),"Check again",()=>_=CheckSwitch());}
            return;
        }
        if(access.Issue!="")Tip(body,access.Issue,true);
        DrawSwitchRows(body);
        if(access.Ready.Length==0)return;
        Tip(body,access.On==true?"They get back the groups and app access they still have. If someone was blocked for a reason, check those first.":
            "Apps they already have open can keep working until that sign-in ends, usually within an hour.");
        bool fits=access.Ready.Length<=SignInSwitch.Most;
        var save=Action(Actions(body,10),"Save as PowerShell…",SaveSwitchScript);
        save.IsEnabled=fits;
        if(!fits)save.ToolTip=$"A script holds at most {SignInSwitch.Most:N0} people. The app itself has no limit.";
    }

    void DrawSwitchRows(StackPanel body)
    {
        var rows=access.Rows;
        if(rows.Length==1)
        {
            var row=rows[0];
            body.Children.Add(FileSummary(row.Person,row.SignIn,"\uE77B"));
            body.Children.Add(new Border{Height=14});
            if(row.State==SwitchState.Ready)ColumnPreview(body,[("Sign-in",row.Now,access.On==true?"On":"Off")],"What changes","Now","After");
            else Tip(body,row.Note+".",row.State!=SwitchState.Done && row.State!=SwitchState.Same);
            return;
        }
        Words(body,string.Join("   ·   ",rows.GroupBy(r=>r.State).OrderBy(g=>g.Key is SwitchState.Skipped or SwitchState.Same).ThenBy(g=>g.Key).Select(g=>$"{g.Count():N0} {g.Key switch{SwitchState.Ready=>"will be turned "+OnOff,SwitchState.Same=>"already "+OnOff,
            SwitchState.Skipped=>"left out",SwitchState.Done=>"turned "+OnOff,SwitchState.Unsure=>"to check",_=>"not changed"}}")),muted:false);
        body.Children.Add(GuideTable("People in this list",rows.OrderBy(r=>r.State switch{SwitchState.Failed or SwitchState.Unsure=>0,SwitchState.Ready or SwitchState.Done=>1,SwitchState.Skipped=>2,_=>3}).ThenBy(r=>r.Record).ToArray(),
            ("Person",nameof(SwitchRow.Person),1.1),("Signs in with",nameof(SwitchRow.Account),1.4),("Now",nameof(SwitchRow.Now),0.4),(access.Checked?"What happens":"Result",nameof(SwitchRow.Outcome),1.5)));
    }

    // A list needs the tenant's domain typed, one person doesn't.
    void ConfirmSwitch()
    {
        if(graph==null || running!=null || access.Ready is not {Length:>0} ready)return;
        if(Overlaps(graph,ready.SelectMany(r=>new[]{r.Key,r.Id.ToString()})))return;
        if(ready.Length>1 && !Confirm(graph.Tenant,$"Turn sign-in {OnOff} for {ready.Length:N0} people?",$"Turn sign-in {OnOff}",
            (access.On==true?"They can sign in again, with the groups and app access they still have.":"They can’t sign in to any app until you turn it on again. Their accounts, groups and details stay.")+HowLong(ready.Length)))return;
        _=RunSwitch();
    }

    internal async Task RunSwitch()
    {
        if(graph is not {} directory || running!=null || access is not {On:{} on,Checked:true})return;
        var plan=access;
        plan.Issue="";
        var rows=plan.Rows.ToArray();
        bool started=false;
        await Busy(log:on?"Turning sign-in on":"Turning sign-in off",message:$"Turning sign-in {OnOff}…",action:async ct=>{
            await directory.SwitchAccess(true,ct);
            started=true;
            Awake.Keep(true);
            Outcome outcome;
            try{outcome=await Eeid.Crowd.Run(directory,rows,r=>r.State==SwitchState.Ready,r=>directory.Switch(r,on,true,ct),Paced($"Turning sign-in {OnOff}"),ct,r=>r.State is SwitchState.Failed or SwitchState.Unsure);}
            finally{Awake.Keep(false);}
            plan.Took=outcome.Time;
            LogResult(rows.Select(r=>r.State));
            Status.Text=outcome.Halted?outcome.Why:"Finished.";
        },detail:rows.Length>1?KeepOpen:null);
        if(access!=plan || guide==null)return;
        if(!started){plan.Issue=Status.Text;DrawScreen();return;}
        for(int i=0;i<rows.Length;i++)if(rows[i].State==SwitchState.Ready)rows[i]=rows[i] with{State=SwitchState.Failed,Note="Stopped before it was changed"};
        plan.Rows=rows;
        plan.Checked=false;
        ShowScreen(guide.Included.Single(s=>s.Name=="Done"));
    }

    void DrawSwitchDone(StackPanel body)
    {
        DrawSwitchRows(body);
        DrawTook(body,access.Took,12);
        bool open=access.Rows.Any(r=>r.State is SwitchState.Failed or SwitchState.Unsure);
        if(open)Tip(body,"Not everyone was changed. Checking the list again shows who is left.",true);
        var actions=Actions(body,12);
        if(open)Action(actions,"Check the list again",()=>ShowScreen(guide!.Included.Single(s=>s.Name=="Check")),quiet:false);
        if(access.Rows.Length==1)return;
        Action(actions,"Save the results…",()=>{
            var dialog=new SaveFileDialog{Filter="CSV file|*.csv",FileName=$"sign-in-{OnOff}-{DateTime.Now:yyyyMMdd-HHmm}.csv"};
            if(dialog.ShowDialog(this)!=true)return;
            try{File.WriteAllText(dialog.FileName,SignInSwitch.Report(access.Rows),Import.Spreadsheet);Status.Text="Saved. The same file can be used to turn these people back later. Keep it private.";}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot save the file. Check the folder permissions.";}
        });
    }

    void SaveSwitchScript()
    {
        if(graph==null || access.On is not {} on)return;
        var dialog=ScriptDialog($"EEID-SignIn-{(on?"On":"Off")}.ps1");
        if(dialog.ShowDialog(this)!=true)return;
        try{File.WriteAllText(dialog.FileName,SignInSwitch.Script(graph.Tenant.Id,graph.ConnectedClient,on,[..access.Ready.Select(r=>r.Id)]));Status.Text="Script saved. It shows a preview first and holds user IDs, so keep it private.";ScriptSaved(dialog.FileName);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot save the script. Check the folder permissions.";}
    }

    // From a person's own page. Everything typed there stays.
    internal async Task SwitchPerson(PersonProfile person)
    {
        if(graph is not {} directory || running!=null)return;
        var plan=find;
        bool on=!person.Enabled;
        string word=on?"on":"off";
        if(Overlaps(directory,[person.Id.ToString(),person.SignIn]))return;
        if(!Ask($"Turn sign-in {word} for {person.Name}?",on?"They can sign in again, with the groups and app access they still have.":
            "They can’t sign in to any app until you turn it on again. Apps they already have open can keep working for up to an hour. Their account, groups and details stay.",$"Turn sign-in {word}"))return;
        var row=new SwitchRow(1,person.Id.ToString(),person.Id,person.Name,person.SignIn);
        string said="";
        await Busy(log:on?"Turning sign-in on":"Turning sign-in off",message:$"Turning sign-in {word}…",action:async ct=>{
            await directory.SwitchAccess(true,ct);
            SwitchRow[] one=[row];
            await Runner.Waves(one,r=>r.State==SwitchState.Unchecked,r=>directory.Switch(r,on,true,ct),(_,_)=>{},ct);
            row=one[0];
            Status.Text=said=row.State==SwitchState.Done?$"Sign-in is {word}.":row.Note==""?"Nothing was changed.":row.Note+".";
        });
        if(find!=plan || guide==null || plan.Person!=person)return;
        if(row.On is {} now)plan.Person=person with{Values=new(person.Values){["accountEnabled"]=System.Text.Json.JsonSerializer.SerializeToElement(now)}};
        plan.Saved=[row.State==SwitchState.Done?new("Sign-in",null):new("Sign-in",said==""?Status.Text:said)];
        DrawScreen();
    }
}
