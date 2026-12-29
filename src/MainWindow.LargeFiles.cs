using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

// How long something takes, in words for people.
internal static class Pace
{
    internal static string About(double seconds)=>seconds<50?"less than a minute":seconds<3000?Whole(Math.Ceiling(seconds/60),"minute"):
        seconds<36000?Half(seconds/3600):Whole(Math.Round(seconds/3600),"hour");
    static string Whole(double n,string unit)=>$"about {n:0} {unit}{(n==1?"":"s")}";
    static string Half(double hours)
    {
        double n=Math.Max(1,Math.Round(hours*2)/2);
        return $"about {n.ToString("0.#",System.Globalization.CultureInfo.CurrentCulture)} hour{(n==1?"":"s")}";
    }
    // Microsoft's limit decides. Each person can need more than one change.
    internal static double Seconds(int changes)=>changes/Bulk.PerSecond;
}

// Create users and Update users with files of any size.
public partial class MainWindow
{
    // With more people than this, a few go first.
    internal const int TryFrom=1000,TryFirst=20;
    int earlier;

    static class Awake
    {
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint state);
        // The screen may turn off, but the computer stays on until the job ends.
        internal static void Keep(bool on)=>SetThreadExecutionState(on?0x80000001:0x80000000);
    }

    // Counts people, and says how long the rest takes once that is known.
    Action<int,int> Paced(string title,string after="")
    {
        var clock=Stopwatch.StartNew();
        List<(double At,int Done)> seen=[];
        return (done,total)=>{
            double now=clock.Elapsed.TotalSeconds;
            if(seen.Count==0 || now-seen[^1].At>=2)seen.Add((now,done));
            // The last minute and a half says more than the start.
            while(seen.Count>2 && now-seen[0].At>90)seen.RemoveAt(0);
            double rate=now-seen[0].At>0?(done-seen[0].Done)/(now-seen[0].At):0;
            wait.Left=total>=Bulk.From && done<total && now-seen[0].At>=8 && rate>0?$"{(rate>=1?$"{rate:0} a second":$"{rate*60:0} a minute")}  ·  {Pace.About((total-done)/rate)} left":"";
            Count(title,done,total,after);
        };
    }

    // ---- The record of a run ----

    string CreateKey()=>string.Join(',',Indexes)+"|"+string.Join(',',Extras().Select(f=>$"{f.Column}={f.Name}"))+(create.Later?"|later":"");
    static string UpdateKey(UpdateMap map)=>$"{map.Key}|{map.ById}|"+string.Join(',',map.Fields.Select(f=>$"{f.Column}={f.Name}"));

    // People who were done in a run that stopped before its end.
    void SkipCreated()
    {
        earlier=0;
        if(Assess || graph is not {} directory || file==null || rows.Length<Bulk.From)return;
        foreach(var (record,done) in RunFile.Earlier(Scripts.Runs,"create",file.Digest,CreateKey(),directory.Tenant.Id))
            if(record<=0 || record>rows.Length || rows[record-1].Status!="Unchecked")continue;
            // Only the last step is missing.
            else if(done.State==Runner.Half && rows[record-1].Person.Later)rows[record-1]=new(rows[record-1].Person,"Ready",Runner.HalfNote,done.Id);
            else if(done.State=="Created"){rows[record-1]=new(rows[record-1].Person,"Created","Created earlier with this file",done.Id);earlier++;}
    }

    void SkipUpdated()
    {
        earlier=0;
        if(graph is not {} directory || updateFile==null || reviewedMap==null || updates.Length<Bulk.From)return;
        foreach(var (record,done) in RunFile.Earlier(Scripts.Runs,"update",updateFile.Digest,UpdateKey(reviewedMap),directory.Tenant.Id))
            if(record>0 && record<=updates.Length && updates[record-1].Status=="Unchecked" && done.State=="Updated"){updates[record-1]=updates[record-1] with{Status="Updated",Id=done.Id};earlier++;}
    }

    // ---- Who goes now ----

    static int Turn(int ready,int changed)=>ready>TryFrom && changed==0?TryFirst:int.MaxValue;
    int CreateTurn=>Turn(rows.Count(r=>r.Status=="Ready"),rows.Count(r=>r.Status=="Created"));
    int UpdateTurn=>Turn(updates.Count(r=>r.Status=="Ready"),updates.Count(r=>r.Status=="Updated"));

    static string HowLong(int people,int changes=1)=>people<Bulk.From?"":$"\n\nThis takes {Pace.About(Pace.Seconds(people*changes))}, because Microsoft allows about 20 changes a second. You can stop and go on later with the same file.";
    const string OthersWait="Look at these people in Entra first. The others wait until you continue.";

    // ---- What is left over ----

    static readonly string[] Fine=["Created","Existing","Ready","Updated","Unchanged","Blank",Switcher.Keeps,Switcher.Fresh,Switcher.Done,"Review","Sign-up","Check flow"];
    static bool Again(string status)=>status is "Unknown" or "Deferred" or "Unchecked" || status.StartsWith("Failed",StringComparison.Ordinal);

    // One line under the list, only when there is something to do about it.
    void DrawLeftover(StackPanel body,string[] statuses,bool applied,Action again,Action everyone,Action save)
    {
        body.Children.Clear();
        int open=statuses.Count(Again),wrong=statuses.Count(s=>!Fine.Contains(s));
        body.Visibility=Visibility.Collapsed;
        if(graph==null)return;
        Dictionary<string,Action> links=new(){["again"]=again,["everyone"]=everyone,["save"]=save};
        if(earlier>0)
        {
            Rich(body,$"**{HowMany(earlier)}** {(earlier==1?"was":"were")} done earlier with this file and {(earlier==1?"is":"are")} skipped. [Check everyone again](everyone)",false,8,links);
            body.Visibility=Visibility.Visible;
        }
        if(body==CreateLeftover)DrawSwitchNotes(body);
        if(applied)DrawTook(body,ran,body.Children.Count>0?0:8);
        if(wrong==0)return;
        string text=applied?$"**{HowMany(wrong)}** didn’t go through.":$"**{HowMany(wrong)}** can’t go ahead and {(wrong==1?"is":"are")} left out. Everyone else can.";
        if(open>0)text+=$" [Check {(open==wrong?"them":HowMany(open))} again](again)";
        text+=(open>0?"  ·  ":" ")+"[Save these rows as a CSV](save)";
        Rich(body,text,false,body.Children.Count>0?0:8,links);
        body.Visibility=Visibility.Visible;
    }

    // "4,979 Created, 1 Invalid". The words are the app's own.
    static void LogResult(IEnumerable<string> statuses)=>LogCounts(statuses.Select(s=>s.StartsWith("Failed",StringComparison.Ordinal)?"Failed":Log.Plain(s) is {Length:>0} known?known:"Other"));
    static void LogResult<T>(IEnumerable<T> states) where T:struct,Enum=>LogCounts(states.Select(s=>s.ToString()));
    static void LogCounts(IEnumerable<string> words)=>
        Log.Info("Result",string.Join(", ",words.GroupBy(s=>s).OrderByDescending(g=>g.Count()).Select(g=>$"{g.Count():N0} {g.Key}")));

    void DrawCreateLeftover(bool applied=false)=>DrawLeftover(CreateLeftover,Federating?[]:[..rows.Select(r=>r.Status)],applied,
        async()=>{
            for(int i=0;i<rows.Length;i++)if(Again(rows[i].Status))rows[i]=Result.Pending(rows[i].Person);
            await Process(false);
        },
        ()=>{if(Assess)RunFile.Forget(Scripts.Runs,SwitchKind(Mode),file!.Digest,SwitchKey(),graph!.Tenant.Id);else RunFile.Forget(Scripts.Runs,"create",file!.Digest,CreateKey(),graph!.Tenant.Id);Check(this,new());},
        ()=>SaveLeftover(file!,rows.Where(r=>!Fine.Contains(r.Status)).Select(r=>r.Person.Record)));

    void DrawUpdateLeftover(bool applied=false)=>DrawLeftover(UpdateLeftover,[..updates.Select(r=>r.Status)],applied,
        async()=>{
            for(int i=0;i<updates.Length;i++)if(Again(updates[i].Status))updates[i]=updates[i] with{Status="Unchecked",Changes=null,Id=reviewedMap!.ById?updates[i].Id:null};
            await RunUpdates(false);
        },
        ()=>{RunFile.Forget(Scripts.Runs,"update",updateFile!.Digest,UpdateKey(reviewedMap!),graph!.Tenant.Id);PreviewChanges(this,new());},
        ()=>SaveLeftover(updateFile!,updates.Where(r=>!Fine.Contains(r.Status)).Select(r=>r.Record)));

    // Tests answer here instead of in a window.
    internal Func<string,string?>? SavingAs {get;set;}

    // The same columns as the original file, so it can be corrected and used again.
    void SaveLeftover(Import from,IEnumerable<int> records)
    {
        string name=$"to-fix-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
        string? path=SavingAs?.Invoke(name);
        if(SavingAs==null)
        {
            var dialog=new SaveFileDialog{FileName=name,Filter="CSV|*.csv"};
            if(dialog.ShowDialog(this)!=true)return;
            path=dialog.FileName;
        }
        if(path==null)return;
        try
        {
            var part=Import.Make(from.Headers,[..records.Select(r=>from.Records[r-1])]);
            File.WriteAllBytes(path,[..Import.Spreadsheet.GetPreamble(),..part.Bytes!]);
            Status.Text=$"Saved {HowMany(part.Records.Count)}. Correct the rows, then choose this file here.";
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Status.Text="The file can’t be saved there. Choose another place.";}
    }

    // ---- Room in the tenant ----

    string roomNote="";
    async Task LearnRoom(Graph directory,int more,CancellationToken ct)
    {
        roomNote="";
        if(more<100 || await directory.Room(ct) is not {} room || room.Used+more<=room.Total)return;
        roomNote=$"I know this tenant has room for {Math.Max(0,room.Total-room.Used):N0} more users and apps, so the rest of this file will fail. Microsoft Support can raise the limit of {room.Total:N0}.";
    }
}
