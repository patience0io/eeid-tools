using System.Windows;
using System.Windows.Controls;

namespace Eeid;

// Converting people who keep their account. New accounts are made in PowerShell, a few at a time.
public partial class MainWindow
{
    static bool CanConvert(Result row)=>row.Status is Switcher.Keeps or Switcher.Fresh && row.Id.HasValue && row.Id==row.Person.SourceObjectId;
    int Keeping=>rows.Count(r=>r.Status==Switcher.Keeps && CanConvert(r));
    int NeedNew=>rows.Count(r=>r.Status==Switcher.Fresh && CanConvert(r));
    int Switched=>rows.Count(r=>r.Status==Switcher.Done);
    int SwitchTurn=>Turn(Keeping,Switched);
    // The direction of the last conversion on this page.
    Goal? switchedTo;

    void DrawConvert(bool ready)
    {
        int keep=ready?Keeping:0,fresh=ready?NeedNew:0,turn=SwitchTurn;
        bool here=keep>0 || fresh==0 || helpDesk;
        Apply.Visibility=here?Visibility.Visible:Visibility.Collapsed;
        Migration.Visibility=here?Visibility.Collapsed:Visibility.Visible;
        Apply.IsEnabled=keep>0;
        Migration.IsEnabled=fresh>0;
        Apply.Content=keep==0?"Convert people   →":turn<keep?$"Convert the first {turn}   →":Counted(Switched>0?"Convert the other":"Convert",keep,"person","people")+"   →";
        Migration.Content=fresh>0?$"Convert {HowMany(fresh)} in PowerShell   →":"Start conversion   →";
        Apply.ToolTip=keep>0?null:graph==null?ConnectFirst:helpDesk && fresh>0?"They need a new account, which only Full administration can make.":Switched>0?"Everyone who can be converted is done.":"Nobody on this list can be converted.";
        Migration.ToolTip=fresh>0?null:Apply.ToolTip;
    }

    // Lines under the list: who needs something else, and the way back.
    void DrawSwitchNotes(StackPanel body)
    {
        if(graph==null || !Assess || Federating)return;
        void Line(string text,Dictionary<string,Action> links){Rich(body,text,false,body.Children.Count==0?8:0,links);body.Visibility=Visibility.Visible;}
        if(Switched is >0 and var done && switchedTo==Mode)
            Line($"**{HowMany(done)}** {(done==1?"is":"are")} converted. [Undo](undo)",new(){["undo"]=()=>_=UndoHere()});
        if(rows.Count(r=>r.Status==Switcher.Keeps && r.Detail.StartsWith(Switcher.Asked,StringComparison.Ordinal)) is >0 and var both)
            Line($"**{HowMany(both)}** {(both==1?"has":"have")} both an email code and a password sign-in. Entra already asks them for the password. Converting removes the {(Mode==Goal.ToOtp?"password sign-in":"email code")}.",[]);
        if(rows.Count(r=>r.Status==Switcher.Keeps && r.NoContact) is >0 and var empty)
            Line($"**{HowMany(empty)}** {(empty==1?"has":"have")} no contact email. Converting fills in the address they sign in with.",[]);
        if(helpDesk && NeedNew is >0 and var others)
            Line($"**{HowMany(others)}** need{(others==1?"s":"")} a new account. Ask someone with Full administration access to convert {(others==1?"this person":"them")}.",[]);
        else if(NeedNew is >0 and var fresh && Keeping>0)
            Line($"**{HowMany(fresh)}** need{(fresh==1?"s":"")} a new account. You can convert {(fresh==1?"this person":"them")} in PowerShell afterwards.",[]);
    }

    string SwitchKey()=>string.Join(',',Indexes)+"|"+FlowId.Text.Trim();
    static string SwitchKind(Goal goal)=>goal==Goal.ToOtp?"to-code":"to-password";

    // People who were converted in a run that stopped before its end.
    void SkipSwitched()
    {
        if(!Assess || Federating || graph is not {} directory || file==null || rows.Length<Bulk.From)return;
        foreach(var (record,done) in RunFile.Earlier(Scripts.Runs,SwitchKind(Mode),file.Digest,SwitchKey(),directory.Tenant.Id))
            if(record>0 && record<=rows.Length && rows[record-1].Status=="Unchecked" && done.State==Switcher.Done){rows[record-1]=new(rows[record-1].Person,Switcher.Done,"Converted earlier with this file",done.Id);earlier++;}
        if(earlier>0)switchedTo=Mode;
    }

    async Task ConvertHere()
    {
        if(graph is not {} directory || inspected?.Matches!=true)return;
        var goal=Mode;
        int all=Keeping,count=Math.Min(all,SwitchTurn);
        var going=rows.Where(r=>r.Status==Switcher.Keeps && CanConvert(r)).Take(count).ToArray();
        if(going.Length==0 || Overlaps(directory,going.SelectMany(r=>new[]{r.Person.Email,r.Id?.ToString()})))return;
        string who=(count<all?"the first ":"")+HowMany(count);
        int stuck=goal==Goal.ToOtp?going.Count(r=>r.Detail==Switcher.OneWay):0;
        int empty=going.Count(r=>r.NoContact);
        string message=(goal==Goal.ToOtp?"They keep their account and ID. From now on they get a code by email each time they sign in. They stop using a password.":
            "They keep their account, ID and groups. They are signed out everywhere, and choose Forgot password to set a password.")+
            (empty>0?$"\n\n{HowMany(empty)} {(empty==1?"has":"have")} no contact email. The app fills in the address they sign in with. Undo leaves it there.":"")+"\n\nYou can undo this on the same page.";
        if(!Confirm(directory.Tenant,$"Convert {who}?",$"Convert {who}",count<all?OthersWait+"\n\n"+message:message+HowLong(count,goal==Goal.ToOtp?1:3),
            stuck==0?null:[$"{HowMany(stuck)} may need a new account to go back to a password later. Entra doesn’t say that {(stuck==1?"this account was":"these accounts were")} made with one."]))return;
        await SwitchPeople(directory,goal,false,SwitchTurn);
    }

    async Task UndoHere()
    {
        if(graph is not {} directory || switchedTo is not {} goal || running!=null)return;
        var back=goal==Goal.ToOtp?Goal.ToPassword:Goal.ToOtp;
        var going=rows.Where(r=>r.Status==Switcher.Done).ToArray();
        if(going.Length==0 || Overlaps(directory,going.SelectMany(r=>new[]{r.Person.Email,r.Id?.ToString()})))return;
        int both=back==Goal.ToOtp?going.Count(r=>r.Detail.StartsWith(Switcher.HadBoth,StringComparison.Ordinal)):0;
        if(!Confirm(directory.Tenant,$"Undo {HowMany(going.Length)}?",$"Undo {HowMany(going.Length)}",
            (back==Goal.ToPassword?"They sign in with their email address and a password again. They are signed out everywhere. Anyone who forgot the password chooses Forgot password.":"From now on they get a code by email each time they sign in, and no longer use a password.")+
            " The account and its ID stay."+HowLong(going.Length,back==Goal.ToOtp?1:3),
            both==0?null:[$"{HowMany(both)} had both sign-ins before, and Entra asked {(both==1?"this person":"them")} for a password. After Undo {(both==1?"this person gets":"they get")} a code."]))return;
        await SwitchPeople(directory,back,true,int.MaxValue);
    }

    async Task SwitchPeople(Graph directory,Goal goal,bool back,int most)
    {
        Apply.IsEnabled=Migration.IsEnabled=false;
        string verb=back?"Going back":"Converting people";
        await Busy(log:verb,message:verb+"…",detail:KeepOpen,action:async ct=>{
            await directory.SwitchingAccess(goal,!back && rows.Any(r=>r.Status==Switcher.Keeps && r.NoContact),ct);
            refreshNeeded=true;
            using var record=!back && file!=null && rows.Length>=Bulk.From?new RunFile(Scripts.Runs,SwitchKind(goal),file.Digest,SwitchKey(),directory.Tenant.Id):null;
            // The record is about people who are converted. Those who went back aren't.
            if(back)RunFile.Forget(Scripts.Runs,SwitchKind(switchedTo!.Value),file!.Digest,SwitchKey(),directory.Tenant.Id);
            var before=rows.ToArray();
            Outcome outcome;
            Awake.Keep(true);
            try{outcome=await new Switcher(directory,goal){Saved=r=>{if(r.Status==Switcher.Done)record?.Add(r.Person.Record,r.Status,r.Id);}}.Run(rows,Paced(verb),ct,most,back);}
            finally{Awake.Keep(false);}
            // Going back is a run of its own.
            ran=back || switchedTo!=goal?outcome.Time:ran+outcome.Time;
            LogResult(rows.Select(r=>r.Status));
            if(back)
            {
                // Whoever went back can be converted again.
                for(int i=0;i<rows.Length;i++)
                    if(before[i].Status==Switcher.Done && rows[i]!=before[i] && rows[i].Status==Switcher.Done)rows[i]=rows[i] with{Status=Switcher.Keeps,Detail=goal==Goal.ToPassword?"Back to a password":"Back to an email code"};
            }
            else
            {
                switchedTo=goal;
                if(rows.All(r=>r.Status!=Switcher.Keeps))record?.Finish();
            }
            ShowRows();
            DrawApply(false,rows.Any(CanConvert));
            DrawCreateLeftover(true);
            int open=rows.Count(r=>r.Status==(back?Switcher.Done:Switcher.Keeps));
            Status.Text=outcome.Halted?outcome.Why:ct.IsCancellationRequested?"Stopped. Continue here"+(back?".":", or later with the same file."):
                back?"Undone. Everyone keeps the same account.":open>0?"The first ones are converted. Try one of them, then convert the others.":
                NeedNew>0?helpDesk?"Done. The others need a new account, which only Full administration can make.":"Done. The others need a new account, which PowerShell makes.":"Done. Export the results before you leave this page.";
        });
    }
}
