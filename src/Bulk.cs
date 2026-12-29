using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

// Large jobs. Each person still has their own small requests, but these travel 20 at a time and at the pace Microsoft allows.
// https://learn.microsoft.com/graph/throttling-limits: 3,000 changes per 150 seconds for one app in one tenant.
internal sealed class Bulk : IDisposable
{
    internal const int PerRequest=20;
    // Just under the limit of 20 a second, so other work with the same app still gets through.
    internal const double PerSecond=19;
    // Below this, a job runs person by person as it always did.
    internal const int From=40;

    sealed class Item(string path,HttpMethod method,object? body,CancellationToken stop)
    {
        internal string Path=>path;
        internal HttpMethod Method=>method;
        internal object? Body=>body;
        internal CancellationToken Stop=>stop;
        internal int Tries;
        internal readonly TaskCompletionSource<JsonElement> Answer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        int taken;
        internal bool Take()=>Interlocked.Exchange(ref taken,1)==0;
        internal void Return()=>Interlocked.Exchange(ref taken,0);
        // Nothing left this computer, so nothing can have changed.
        internal void Drop()=>Answer.TrySetException(method==HttpMethod.Get?new OperationCanceledException(stop):new NotSentException());
    }

    // Reads and changes have separate lines, so waiting for the change limit never holds up a read.
    sealed class Lane(bool writes,int most)
    {
        internal bool Writes=>writes;
        internal int Most=most,Busy;
        internal readonly int Widest=most;
        internal readonly Queue<Item> Line=new();
        internal readonly SemaphoreSlim Bell=new(0);
        internal DateTimeOffset Hold;
    }

    readonly Graph graph;
    readonly CancellationTokenSource end=new();
    readonly Lane reads=new(false,12),writes=new(true,6);
    static readonly TimeSpan Credit=TimeSpan.FromSeconds(5);
    double rate=PerSecond;
    DateTimeOffset next;

    internal Bulk(Graph graph)
    {
        this.graph=graph;
        _=Task.Run(()=>Pump(reads));
        _=Task.Run(()=>Pump(writes));
    }

    // No new changes from here on. Those that are waiting go back unsent.
    internal void Halt()
    {
        closed=true;
        lock(writes.Line)while(writes.Line.TryDequeue(out var item))if(item.Take())item.Drop();
    }
    volatile bool closed;

    // Set when the sign-in ended in the middle. Nothing more can be sent.
    internal string Ended="";
    // How often Entra asked to slow down, and how many changes it made.
    internal int Slowed,Changed;
    void SignedOut(List<Item> part)
    {
        Ended="Your sign-in ended. Connect again, then choose the same file to go on.";
        foreach(var i in part)i.Answer.TrySetException(i.Method==HttpMethod.Get?new GraphError(401):new NotSentException());
    }

    // Stops the lines. Answers that are still on their way are given to whoever waits for them.
    public void Dispose()=>end.Cancel();

    internal async Task<JsonElement> Send(string path,HttpMethod method,object? body,CancellationToken stop)
    {
        var item=new Item(path,method,body,stop);
        if(stop.IsCancellationRequested || closed && method!=HttpMethod.Get){item.Drop();return await item.Answer.Task;}
        Put(item);
        using var _=stop.Register(()=>{if(item.Take())item.Drop();});
        return await item.Answer.Task;
    }

    void Put(Item item)
    {
        var lane=item.Method==HttpMethod.Get?reads:writes;
        lock(lane.Line)lane.Line.Enqueue(item);
        lane.Bell.Release();
    }

    async Task Pump(Lane lane)
    {
        try
        {
            while(true)
            {
                await lane.Bell.WaitAsync(end.Token);
                while(true)
                {
                    int waiting;
                    lock(lane.Line)waiting=lane.Busy<lane.Most?lane.Line.Count:0;
                    if(waiting==0)break;
                    // Others usually ask at the same moment. A short wait fills the request.
                    if(waiting<PerRequest)await Task.Delay(10,end.Token);
                    await Holding(lane);
                    List<Item> part=[];
                    lock(lane.Line)while(part.Count<PerRequest && lane.Line.TryDequeue(out var item))if(!item.Answer.Task.IsCompleted)part.Add(item);
                    if(part.Count==0)continue;
                    if(lane.Writes)await Pace(part.Count);
                    if(closed && lane.Writes)foreach(var item in part)if(item.Take())item.Drop();
                    part.RemoveAll(i=>!i.Take());
                    if(part.Count==0)continue;
                    lock(lane.Line)lane.Busy++;
                    _=Ship(lane,part);
                }
            }
        }
        catch(OperationCanceledException)
        {
            lock(lane.Line)while(lane.Line.TryDequeue(out var item))if(item.Take())item.Drop();
        }
    }

    async Task Holding(Lane lane)
    {
        while(true)
        {
            TimeSpan left;
            lock(lane.Line)left=lane.Hold-graph.Now();
            if(left<=TimeSpan.Zero)return;
            await graph.Pause(left,end.Token);
        }
    }

    async Task Pace(int count)
    {
        TimeSpan wait;
        lock(writes.Line)
        {
            var now=graph.Now();
            // A short pause may be caught up. That is at most 95 changes, still under the limit.
            if(next<now-Credit)next=now-Credit;
            wait=next-now;
            next+=TimeSpan.FromSeconds(count/rate);
        }
        if(wait>TimeSpan.Zero)await graph.Pause(wait,end.Token);
    }

    async Task Ship(Lane lane,List<Item> part)
    {
        try
        {
            JsonElement body=default;
            try{body=await graph.Together(part.Select(i=>(i.Method,i.Path,i.Body)).ToArray());}
            // Refused as a whole, so nothing in it was done.
            catch(GraphError e) when(e.Status==429){Slow(lane,e.Wait);foreach(var i in part)Again(i,e);return;}
            catch(GraphError e) when(!lane.Writes && e.Status is 408 or >=500){Hold(lane,Backoff(part));foreach(var i in part)Again(i,e);return;}
            catch(GraphError e) when(e.Status==401){SignedOut(part);return;}
            catch(Microsoft.Identity.Client.MsalException){SignedOut(part);return;}
            catch(GraphError e){foreach(var i in part)i.Answer.TrySetException(e);return;}
            catch(NotSentException)
            {
                foreach(var i in part)i.Drop();
                return;
            }
            catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException)
            {
                // A change may have happened. Only its owner can find out.
                if(lane.Writes)foreach(var i in part)i.Answer.TrySetException(new HttpRequestException("No answer."));
                else{Hold(lane,Backoff(part));foreach(var i in part)Again(i,new HttpRequestException("No answer."));}
                return;
            }
            Dictionary<string,JsonElement> got=[];
            if(body.TryGetProperty("responses",out var list) && list.ValueKind==JsonValueKind.Array)
                foreach(var one in list.EnumerateArray())if(one.TryGetProperty("id",out var id) && id.GetString() is {} key)got[key]=one;
            bool slow=false;
            for(int n=0;n<part.Count;n++)
            {
                var item=part[n];
                if(!got.TryGetValue(n.ToString(System.Globalization.CultureInfo.InvariantCulture),out var one) || !one.TryGetProperty("status",out var code) || !code.TryGetInt32(out int status))
                {
                    if(lane.Writes)item.Answer.TrySetException(new HttpRequestException("No answer."));
                    else Again(item,new HttpRequestException("No answer."));
                    continue;
                }
                var said=one.TryGetProperty("body",out var text)?text:default;
                if(status is >=200 and <300){if(lane.Writes)Interlocked.Increment(ref Changed);item.Answer.TrySetResult(said.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null?default:said);continue;}
                var error=graph.Refused(status,After(one),$"{item.Method} {item.Path.Split('?')[0]}",said);
                // Being too fast is one line for all of them, in Slow.
                if(status is not (429 or 404))Log.Warn("Request",$"in $batch: {item.Method} {Log.Where(new Uri("https://graph.microsoft.com/v1.0/"+item.Path))}  {status}  {Log.Said(said)}");
                if(status==429){slow=true;Slow(lane,error.Wait);Again(item,error);}
                else if(!lane.Writes && status is 408 or >=500 && item.Method==HttpMethod.Get){Hold(lane,Backoff([item]));Again(item,error);}
                else item.Answer.TrySetException(error);
            }
            if(!slow)Faster(lane);
        }
        catch(Exception e){foreach(var i in part)i.Answer.TrySetException(e);}
        finally
        {
            lock(lane.Line)lane.Busy--;
            lane.Bell.Release();
        }
    }

    static TimeSpan? After(JsonElement one)=>one.TryGetProperty("headers",out var headers) && headers.ValueKind==JsonValueKind.Object && headers.TryGetProperty("Retry-After",out var after) &&
        int.TryParse(after.ToString(),out int seconds)?TimeSpan.FromSeconds(Math.Clamp(seconds,0,300)):null;

    static TimeSpan Backoff(List<Item> part)=>TimeSpan.FromSeconds(Math.Min(30,1<<Math.Min(5,part.Max(i=>i.Tries))));

    void Hold(Lane lane,TimeSpan wait)
    {
        lock(lane.Line)
        {
            var until=graph.Now()+wait;
            if(until>lane.Hold)lane.Hold=until;
        }
    }

    // Entra asked to slow down. Wait as long as it says, then go on with less.
    void Slow(Lane lane,TimeSpan? wait)
    {
        lock(lane.Line)
        {
            // Twenty refusals in one answer count once.
            if(lane.Hold<=graph.Now())
            {
                lane.Most=Math.Max(1,lane.Most/2);
                if(lane.Writes)rate=Math.Max(2,rate*0.7);
                Slowed++;
                Log.Warn("Speed",$"Microsoft asked to slow down{(wait is {} s?$" and wait {s.TotalSeconds:0} s":"")}. Now {(lane.Writes?$"{rate:0.#} changes a second":$"{lane.Most} reads at a time")}");
            }
        }
        Hold(lane,wait is {} w && w>TimeSpan.Zero?w:TimeSpan.FromSeconds(2));
    }

    void Faster(Lane lane)
    {
        lock(lane.Line)
        {
            if(lane.Most<lane.Widest)lane.Most++;
            if(lane.Writes)rate=Math.Min(PerSecond,rate*1.02);
        }
    }

    // A refusal for being too fast means nothing happened, so it is safe to send again.
    void Again(Item item,Exception why)
    {
        if(++item.Tries>=10){item.Answer.TrySetException(why);return;}
        item.Return();
        if(item.Stop.IsCancellationRequested || end.IsCancellationRequested){if(item.Take())item.Drop();return;}
        Put(item);
    }
}

// How a job went as a whole. Why is set when it stopped by itself.
internal sealed record Outcome(string Why="",RunTime Time=default)
{
    internal bool Halted=>Why!="";
}

internal static class Crowd
{
    // More than one in twenty means something else is wrong, such as a role that ended.
    internal static bool TooMany(int failed,int done)=>failed>=PerHalt && failed*20>done;
    // A short break in the network can lose six requests with 20 people each, so that alone is not enough.
    internal const int PerHalt=150;
    internal const string Halted="Stopped, because too many people didn’t work. Look at the first ones, fix the cause and check the file again.";

    // Runs a few hundred people side by side. The caller's thread only shows the progress.
    internal static async Task<Outcome> Run<T>(Graph graph,T[] rows,Func<T,bool> eligible,Func<T,Task<(T row,TimeSpan? retry)>> process,
        Action<int,int> progress,CancellationToken ct,Func<T,bool>? failed=null,Func<T,string?>? stop=null,Action<T>? saved=null,int most=int.MaxValue,int width=400)
    {
        var turn=Enumerable.Range(0,rows.Length).Where(i=>eligible(rows[i])).Take(most).ToArray();
        var clock=System.Diagnostics.Stopwatch.StartNew();
        // The speed of the whole job, for the page and the log.
        Outcome Over(string why,int people,int slowed=0,int changed=0)
        {
            RunTime time=new(clock.Elapsed,people,slowed);
            if(turn.Length>0)Log.Info("Speed",$"{people:N0} of {turn.Length:N0} people in {RunTime.Said(time.Took)}, {people/Math.Max(0.001,time.Took.TotalSeconds):0.0} a second"+
                (changed>0?$", {changed:N0} changes, {changed/Math.Max(0.001,time.Took.TotalSeconds):0.0} a second":"")+(slowed>0?$", slowed down {slowed}×":"")+(why!=""?". Stopped by itself. "+Log.Plain(why):ct.IsCancellationRequested?". Stopped by hand":""));
            return new(why,time);
        }
        if(turn.Length<Bulk.From)
        {
            // A few people go one by one, as before.
            string why="";
            var part=turn.Select(i=>rows[i]).ToArray();
            using var halt=CancellationTokenSource.CreateLinkedTokenSource(ct);
            await Runner.Waves(part,eligible,async row=>{
                var answer=await process(row);
                if(answer.retry==null)saved?.Invoke(answer.row);
                if(stop?.Invoke(answer.row) is {} reason){why=reason;halt.Cancel();}
                return answer;
            },progress,halt.Token);
            int gone=part.Count(r=>!eligible(r));
            for(int n=0;n<part.Length;n++)rows[turn[n]]=part[n];
            return Over(why,gone);
        }
        using var bulk=graph.StartBulk();
        int next=-1,done=0,bad=0;
        string halted="";
        async Task Work()
        {
            while(!ct.IsCancellationRequested && Volatile.Read(ref halted)=="")
            {
                int n=Interlocked.Increment(ref next);
                if(n>=turn.Length)return;
                int i=turn[n];
                var before=rows[i];
                for(int attempt=0;;attempt++)
                {
                    var (row,retry)=await process(before);
                    rows[i]=row;
                    if(retry==null || attempt==4 || ct.IsCancellationRequested)break;
                    try{await graph.Pause(retry.Value>TimeSpan.Zero?retry.Value:TimeSpan.FromSeconds(2<<attempt),ct);}
                    catch(OperationCanceledException){break;}
                }
                saved?.Invoke(rows[i]);
                int so=Interlocked.Increment(ref done);
                string? over=bulk.Ended is {Length:>0} ended?ended:stop?.Invoke(rows[i]) is {} reason?reason:
                    failed?.Invoke(rows[i])==true && TooMany(Interlocked.Increment(ref bad),so)?Halted:null;
                // The first reason counts. The others follow from it.
                if(over!=null && Interlocked.CompareExchange(ref halted,over,"")=="")bulk.Halt();
            }
        }
        var work=Task.WhenAll(Enumerable.Range(0,Math.Min(width,turn.Length)).Select(_=>Task.Run(Work)));
        progress(0,turn.Length);
        var told=clock.Elapsed;
        while(!work.IsCompleted)
        {
            await Task.WhenAny(work,Task.Delay(200));
            progress(Volatile.Read(ref done),turn.Length);
            if(clock.Elapsed-told<TimeSpan.FromSeconds(30))continue;
            told=clock.Elapsed;
            Log.Info("Speed",$"{Volatile.Read(ref done):N0} of {turn.Length:N0} people so far, {done/told.TotalSeconds:0.0} a second");
        }
        await work;
        return Over(halted,done,bulk.Slowed,bulk.Changed);
    }
}

public sealed partial class Graph
{
    Bulk? bulk;
    internal Func<DateTimeOffset> Now {get;init;}=()=>DateTimeOffset.UtcNow;

    internal sealed class BulkTurn(Graph graph,Bulk own):IDisposable
    {
        internal string Ended=>own.Ended;
        internal int Slowed=>own.Slowed;
        internal int Changed=>own.Changed;
        internal void Halt()=>own.Halt();
        public void Dispose(){graph.bulk=null;own.Dispose();}
    }
    // While this is open, everything sent to Graph 1.0 travels together.
    internal BulkTurn StartBulk()=>new(this,bulk=new Bulk(this));

    internal async Task<JsonElement> Together((HttpMethod Method,string Path,object? Body)[] parts)
    {
        object One((HttpMethod Method,string Path,object? Body) p,int i)
        {
            Dictionary<string,object> request=new(){["id"]=i.ToString(System.Globalization.CultureInfo.InvariantCulture),["method"]=p.Method.Method,["url"]="/"+p.Path};
            Dictionary<string,string> headers=[];
            if(p.Path.Contains("$count=true",StringComparison.Ordinal))headers["ConsistencyLevel"]="eventual";
            if(p.Body!=null){headers["Content-Type"]="application/json";request["body"]=p.Body;}
            if(headers.Count>0)request["headers"]=headers;
            return request;
        }
        long start=System.Diagnostics.Stopwatch.GetTimestamp();
        var answer=await Send("$batch",CancellationToken.None,new{requests=parts.Select(One).ToArray()});
        Log.Together(answer,parts.Length,System.Diagnostics.Stopwatch.GetElapsedTime(start));
        return answer;
    }

    internal GraphError Refused(int status,TimeSpan? wait,string request,JsonElement body)
    {
        var (code,said)=Said(body);
        return new(status,wait,request,code,said);
    }

    // ---- Reading everyone once ----

    // For a large file it can be faster to read the whole tenant than to search for each person.
    // Only the people the file asks about are kept. Changes never rely on this: everyone is read again right before.
    sealed class Sweep(HashSet<string> wanted)
    {
        readonly Dictionary<string,List<JsonElement>> found=new(StringComparer.OrdinalIgnoreCase);
        internal static string Who(string issuer,string value)=>$"i|{issuer}|{value}";
        internal static string Mail(string value)=>"m|"+value;
        internal static string Id(Guid value)=>"u|"+value;
        internal void Add(JsonElement user)
        {
            List<string> keys=[Id(user.GetProperty("id").GetGuid())];
            if(Property(user,"mail") is {} mail)keys.Add(Mail(mail));
            if(user.TryGetProperty("identities",out var ids) && ids.ValueKind==JsonValueKind.Array)
                foreach(var i in ids.EnumerateArray())if(Property(i,"issuer") is {} issuer && Property(i,"issuerAssignedId") is {} value)keys.Add(Who(issuer,value));
            if(!keys.Any(wanted.Contains))return;
            var kept=user.Clone();
            foreach(var key in keys.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if(!found.TryGetValue(key,out var list))found[key]=list=[];
                list.Add(kept);
            }
        }
        // Null when the file didn't ask for this, so Entra has to be asked.
        internal IReadOnlyList<JsonElement>? Ask(string key)=>wanted.Contains(key) || found.ContainsKey(key)?found.TryGetValue(key,out var list)?list:[]:null;
    }
    Sweep? sweep;

    // Answers searches from one read of the tenant when that is clearly faster. Searches go about 200 a second, and a page of 999 people takes a second or two.
    internal async Task<IDisposable?> ReadEveryone(int people,IEnumerable<(string Kind,string Value,string Issuer)> questions,IEnumerable<string> fields,Action<int,int> progress,CancellationToken ct)
    {
        const int Smallest=2000;
        if(people<Smallest)return null;
        HashSet<string> wanted=new(StringComparer.OrdinalIgnoreCase);
        foreach(var (kind,value,issuer) in questions)
            wanted.Add(kind switch{"mail"=>Sweep.Mail(value),"id"=>Sweep.Id(Guid.Parse(value)),_=>Sweep.Who(issuer,value)});
        int total;
        try{total=(await Send("users?$count=true&$top=1&$select=id",ct)).GetProperty("@odata.count").GetInt32();}
        catch(Exception e) when(e is GraphError or KeyNotFoundException or InvalidOperationException or HttpRequestException or FormatException){return null;}
        if(total/999.0*2>wanted.Count/200.0)return null;
        var all=new Sweep(wanted);
        int read=0;
        try
        {
            await foreach(var user in Pages("users?$select="+string.Join(',',new[]{"id","identities","mail"}.Concat(fields).Distinct())+"&$top=999",ct))
            {
                all.Add(user);
                if(++read%999==0)progress(Math.Min(read,total),total);
            }
        }
        // Searching for each person is slower, but still works.
        catch(Exception e) when(e is GraphError or HttpRequestException or InvalidDataException or JsonException){return null;}
        ct.ThrowIfCancellationRequested();
        sweep=all;
        return new EndSweep(this);
    }
    sealed class EndSweep(Graph graph):IDisposable{public void Dispose()=>graph.sweep=null;}

    static Guid? Only(IReadOnlyList<JsonElement> hits)=>hits.Count switch{0=>null,1=>hits[0].GetProperty("id").GetGuid(),_=>throw new GraphError(409)};

    // How many users and apps the tenant holds and may hold. Null when Entra doesn't say.
    internal async Task<(int Used,int Total)?> Room(CancellationToken ct)
    {
        try
        {
            var quota=(await Send("organization?$select=id,directorySizeQuota",ct,beta:true)).GetProperty("value")[0].GetProperty("directorySizeQuota");
            int used=quota.GetProperty("used").GetInt32(),total=quota.GetProperty("total").GetInt32();
            return total>0?(used,total):null;
        }
        catch(Exception e) when(e is GraphError or KeyNotFoundException or InvalidOperationException or HttpRequestException or FormatException or JsonException or IndexOutOfRangeException){return null;}
    }
}
