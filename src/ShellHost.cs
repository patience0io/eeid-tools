using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Eeid;

// The helper behind one PowerShell tab. It has no window. See ShellLink.cs for how the parts fit together.
internal sealed class ShellHost
{
    internal const string Argument="--powershell-tab";
    // An app that doesn't come back can't leave helpers behind forever.
    static readonly TimeSpan First=TimeSpan.FromSeconds(30),Idle=TimeSpan.FromSeconds(20),Longest=TimeSpan.FromHours(24);
    const int Much=1_000_000;

    readonly object gate=new();
    readonly Queue<(ShellKind Kind,string Text)> outbox=[];
    readonly StringBuilder fresh=new();
    readonly SemaphoreSlim news=new(0);
    readonly TaskCompletionSource ended=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly CancellationTokenSource leaving=new(),quitting=new();
    readonly DateTimeOffset opened=DateTimeOffset.Now;
    ShellSpec spec=null!;
    TerminalScreen screen=null!;
    PseudoConsole? console;
    ShellPipe? app;
    ShellState state;
    // The script the app wants to run, and whether PowerShell has it already.
    ShellJob? job;
    bool begun,started,stopping;
    // How it ended. It is told once the prompt is back, never before the last lines.
    ShellState? outcome,last;
    // It ended while no app was there to see it.
    bool unseen,takes;
    // F24, pressed and released, as Windows describes keys to a console. Tab.ps1 listens for it.
    const string StartKey="\x1b[135;0;0;1;0;1_\x1b[135;0;0;0;0;1_";
    readonly string folder=Path.Combine(Path.GetTempPath(),"EEID-"+Guid.NewGuid().ToString("N"));
    FileStream? script;
    int scripts;
    string note="";
    bool resend,told;
    (int Id,TaskCompletionSource<ShellAnswer> Reply)? asking;
    int asked;

    internal static int Run(string id,string? records)
    {
        if(!Guid.TryParseExact(id,"N",out var name))return 2;
        PseudoConsole.AllowStop();
        try{return new ShellHost().Serve(name,records is {Length:>0}?records:ShellRecord.Folder(ScriptStore.LocalRoot)).GetAwaiter().GetResult();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or Win32Exception){return 1;}
    }

    async Task<int> Serve(Guid id,string records)
    {
        // Only this Windows account can connect, at the same level of rights, and only one app at a time.
        await using var pipe=new NamedPipeServerStream(ShellPipe.Name(id),PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance,65536,65536);
        using(var patience=new CancellationTokenSource(First))
        {
            try{await pipe.WaitForConnectionAsync(patience.Token);}
            catch(OperationCanceledException){return 3;}
        }
        // The connection stays private until it is closed. ShellPipe only reads and writes.
        var link=new ShellPipe(pipe);
        if(await link.Read() is not {Kind:ShellKind.Open} open || JsonSerializer.Deserialize<ShellSpec>(open.Text) is not {} wanted)return 4;
        spec=wanted with{Job=null};
        job=wanted.Job;
        screen=new(spec.Columns,spec.Rows){Answer=text=>console?.Write(text)};
        new ShellRecord(id,Environment.ProcessId,Process.GetCurrentProcess().StartTime.ToUniversalTime()).Save(records);
        try
        {
            _=Task.Run(Work);
            while(!leaving.IsCancellationRequested)
            {
                await Talk(link);
                try{pipe.Disconnect();}
                catch(Exception error) when(error is IOException or InvalidOperationException){ /* The app closed it first. */ }
                if(leaving.IsCancellationRequested || !await Wait(pipe))break;
            }
        }
        finally
        {
            leaving.Cancel();
            // A script that is still going is asked to stop first, so it can clean up behind itself.
            if(state is ShellState.Running or ShellState.Waiting)
            {
                console?.Write("\x03");
                for(int i=0;i<25 && !ended.Task.IsCompleted && (state is ShellState.Running or ShellState.Waiting);i++)await Task.Delay(100);
            }
            quitting.Cancel();
            console?.Close();
            // Gives PowerShell a moment to end by itself, so scripts can close their files.
            await Task.WhenAny(ended.Task,Task.Delay(3000));
            ShellRecord.Remove(records,id);
        }
        return 0;
    }

    // ---- The app ----

    async Task Talk(ShellPipe link)
    {
        lock(gate)
        {
            outbox.Clear();
            fresh.Clear();
            app=link;
            resend=true;
            unseen=false;
            outbox.Enqueue((ShellKind.Hello,JsonSerializer.Serialize(new ShellHello(spec,state,opened,screen.Columns,screen.Rows,job==null?null:job with{Script=null},last,takes,console?.Child.Id??0))));
        }
        news.Release();
        using var gone=CancellationTokenSource.CreateLinkedTokenSource(leaving.Token);
        var writing=Task.Run(()=>Tell(link,gone.Token));
        while(await link.Read(gone.Token).ContinueWith(t=>t.IsCompletedSuccessfully?t.Result:null) is {} message)
            if(!Hear(message.Kind,message.Text))break;
        lock(gate){app=null;asking?.Reply.TrySetResult(new(0,Error:"closed"));}
        gone.Cancel();
        await writing;
    }

    bool Hear(ShellKind kind,string text)
    {
        switch(kind)
        {
            case ShellKind.Input:console?.Write(text);break;
            case ShellKind.Resize:
                var size=text.Split(' ');
                if(size.Length!=2 || !int.TryParse(size[0],out int columns) || !int.TryParse(size[1],out int rows))break;
                lock(gate)
                {
                    // What was written before this still belongs to the old size.
                    Flush();
                    screen.Resize(Math.Clamp(columns,20,500),Math.Clamp(rows,2,200));
                    outbox.Enqueue((ShellKind.Size,$"{screen.Columns} {screen.Rows}"));
                    console?.Resize(screen.Columns,screen.Rows);
                }
                news.Release();
                break;
            case ShellKind.Stop:
                lock(gate)
                {
                    asking?.Reply.TrySetResult(new(0,Error:"stopped"));
                    // A script that is just being handed over would miss it. It is stopped once it starts.
                    if(job!=null && !started){stopping=true;break;}
                }
                console?.Write("\x03");
                break;
            case ShellKind.Answer:
                var answer=JsonSerializer.Deserialize<ShellAnswer>(text)!;
                lock(gate)if(asking is {} open && open.Id==answer.Id)open.Reply.TrySetResult(answer);
                break;
            case ShellKind.Run:
                var next=JsonSerializer.Deserialize<ShellJob>(text)!;
                lock(gate)
                {
                    if(job!=null || !takes){Say(state,"This tab can’t run another script now.",ShellState.Stopped);break;}
                    (job,begun,started,stopping,outcome,last)=(next,false,false,false,null,null);
                }
                console?.Write(StartKey);
                _=Task.Run(()=>Begin(next));
                break;
            case ShellKind.End:leaving.Cancel();return false;
        }
        return true;
    }

    // Sends what is new. An app that is slow or busy never holds up the script: it gets one picture of the screen afterwards.
    async Task Tell(ShellPipe link,CancellationToken gone)
    {
        try
        {
            while(true)
            {
                await news.WaitAsync(gone);
                while(true)
                {
                    (ShellKind Kind,string Text) next;
                    lock(gate)
                    {
                        if(outbox.Count==0 && !resend)Flush();
                        if(outbox.Count>0 && !(resend && outbox.Peek().Kind!=ShellKind.Hello))next=outbox.Dequeue();
                        else if(resend)
                        {
                            // The picture includes everything up to now.
                            resend=false;
                            fresh.Clear();
                            next=(ShellKind.Screen,$"{screen.Columns} {screen.Rows}\n{screen.Snapshot()}");
                        }
                        else break;
                    }
                    await link.Send(next.Kind,next.Text,gone);
                }
            }
        }
        catch(Exception error) when(error is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException){ /* The app is gone. */ }
    }

    void Flush()
    {
        if(fresh.Length==0)return;
        if(app!=null && !resend)outbox.Enqueue((ShellKind.Output,fresh.ToString()));
        fresh.Clear();
    }

    // True when an app came back.
    async Task<bool> Wait(NamedPipeServerStream pipe)
    {
        bool idle;
        lock(gate)idle=job==null && state==ShellState.Ready && !unseen;
        using var patience=CancellationTokenSource.CreateLinkedTokenSource(leaving.Token);
        patience.CancelAfter(idle?Idle:Longest);
        while(true)
        {
            try{await pipe.WaitForConnectionAsync(patience.Token);return true;}
            catch(OperationCanceledException)
            {
                // Work in progress has no limit. Everything else ends here.
                lock(gate)if(leaving.IsCancellationRequested || state!=ShellState.Running)return false;
                patience.Dispose();
                return await WaitForWork(pipe);
            }
        }
    }

    async Task<bool> WaitForWork(NamedPipeServerStream pipe)
    {
        while(!leaving.IsCancellationRequested)
        {
            using var patience=CancellationTokenSource.CreateLinkedTokenSource(leaving.Token);
            patience.CancelAfter(TimeSpan.FromHours(1));
            try{await pipe.WaitForConnectionAsync(patience.Token);return true;}
            catch(OperationCanceledException){lock(gate)if(state!=ShellState.Running)return false;}
        }
        return false;
    }

    // ---- PowerShell ----

    // Without an answer at an open prompt, the key was lost, for example to Ctrl+C. A script that starts much later would surprise everyone.
    async Task Begin(ShellJob wanted)
    {
        while(true)
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
            lock(gate)
            {
                if(job!=wanted || begun || told)return;
                if(state!=ShellState.Ready)continue;
                job=null;
                Say(state,"PowerShell didn’t start the script. Nothing was changed.",last=ShellState.Stopped);
                return;
            }
        }
    }

    // The prompt is back, so a script that had begun is over.
    void Prompted()
    {
        lock(gate)
        {
            if(job==null || !begun){Say(ShellState.Ready);return;}
            last=outcome??ShellState.Stopped;
            (job,begun,outcome,unseen)=(null,false,null,app==null);
            Drop();
            Say(ShellState.Ready,"",last);
        }
    }

    void Say(ShellState now,string why="",ShellState? result=null)
    {
        lock(gate)
        {
            if(told || state==now && note==why && result==null)return;
            (state,note)=(now,why);
            if(now==ShellState.Running && job==null)last=null;
            told=now is ShellState.Finished or ShellState.Failed or ShellState.Stopped;
            if(app!=null)
            {
                Flush();
                outbox.Enqueue((ShellKind.News,JsonSerializer.Serialize(new ShellNews(now,why,result,takes,console?.Child.Id??0))));
            }
        }
        news.Release();
    }

    void Show(string text)
    {
        lock(gate)
        {
            screen.Write(text);
            if(app!=null)fresh.Append(text);
            if(fresh.Length+outbox.Sum(o=>o.Kind==ShellKind.Output?o.Text.Length:0)>Much)
            {
                fresh.Clear();
                var rest=outbox.Where(o=>o.Kind is not (ShellKind.Output or ShellKind.Size)).ToArray();
                outbox.Clear();
                foreach(var item in rest)outbox.Enqueue(item);
                resend=true;
            }
        }
        news.Release();
    }

    // Written once and then held, so nothing can change a script between here and PowerShell.
    FileStream Place(string name,string text)
    {
        var path=Path.Combine(folder,name);
        var bytes=new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(text)).ToArray();
        using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))output.Write(bytes);
        var held=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(System.IO.File.ReadAllBytes(path).SequenceEqual(bytes))return held;
        held.Dispose();
        throw new IOException();
    }

    // A script is only on disk while it runs.
    void Drop()
    {
        if(script is not {} old)return;
        script=null;
        old.Dispose();
        try{System.IO.File.Delete(old.Name);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){ /* It goes with its folder. */ }
    }

    async Task Work()
    {
        FileStream? start=null;
        try
        {
            Directory.CreateDirectory(folder);
            var link=Guid.NewGuid().ToString("N");
            start=Place("Tab.ps1",ScriptExport.Template("Tab"));
            string[] arguments=["-NoLogo","-NoProfile","-NoExit","-File",start.Name,"-Link",link];
            await using var pipe=new NamedPipeServerStream(link,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance);
            console=Launch(arguments);
            var reading=Task.Factory.StartNew(()=>console.ReadAll(Show),TaskCreationOptions.LongRunning);
            var talking=Task.Run(()=>Listen(pipe,quitting.Token));
            await console.Child.WaitForExitAsync();
            // The last lines can still be on their way.
            var closing=Task.Run(console.Close);
            await Task.WhenAny(Task.WhenAll(reading,closing),Task.Delay(5000));
            await Task.WhenAny(talking,Task.Delay(500));
            lock(gate)
            {
                bool cut=job!=null;
                (job,unseen)=(null,app==null);
                if(cut)last=ShellState.Failed;
                if(cut || state==ShellState.Starting)Say(ShellState.Failed,cut?"PowerShell closed before the script ended.":"PowerShell couldn’t start.",cut?last:null);
                else Say(ShellState.Finished);
            }
        }
        catch(Win32Exception){Say(ShellState.Failed,PowerShellHost.Help);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){Say(ShellState.Failed,"The tab couldn’t be prepared. Check that your temporary folder has room and can be written to.");}
        finally
        {
            lock(gate)Drop();
            start?.Dispose();
            try{if(Directory.Exists(folder))Directory.Delete(folder,true);}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){ /* Windows cleans its temporary folder. */ }
            ended.TrySetResult();
        }
    }

    PseudoConsole Launch(string[] arguments)
    {
        foreach(var host in PowerShellHost.Available())
        {
            try{return new(host.Executable,arguments,Directory.Exists(spec.Folder)?spec.Folder:Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),screen.Columns,screen.Rows);}
            catch(Win32Exception ex) when(ex.NativeErrorCode is 2 or 3 or 193){ /* A stale Store alias. Try the next one. */ }
        }
        throw new Win32Exception(2);
    }

    // The tab's own line to this helper, apart from what it shows: its state, and requests for access.
    async Task Listen(NamedPipeServerStream pipe,CancellationToken gone)
    {
        try
        {
            await pipe.WaitForConnectionAsync(gone);
            if(PseudoConsole.Client(pipe.SafePipeHandle)!=console!.Child.Id)return;
            using var reader=new StreamReader(pipe,new UTF8Encoding(false),false,4096,true);
            await using var writer=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
            await writer.WriteLineAsync(JsonSerializer.Serialize(new{run=job!=null,name=spec.Name,tenant=spec.Tenant,tenantName=spec.TenantName,
                domain=spec.Domain,client=spec.Client,user=spec.User,own=spec.Own}).AsMemory(),gone);
            while(await reader.ReadLineAsync(gone) is {} line)
            {
                using var message=JsonDocument.Parse(line);
                var root=message.RootElement;
                if(root.TryGetProperty("state",out var said))switch(said.GetString())
                {
                    case "done":outcome=ShellState.Finished;break;
                    case "failed":outcome=ShellState.Failed;break;
                    case "started":
                        bool stop;
                        lock(gate)(started,stop)=(true,stopping);
                        Say(ShellState.Running);
                        if(stop)console?.Write("\x03");
                        break;
                    case "ready":
                        lock(gate)takes=root.TryGetProperty("takes",out var able) && able.GetBoolean();
                        Prompted();
                        break;
                    case "waiting":Say(ShellState.Waiting);break;
                    default:Say(ShellState.Running);break;
                }
                else if(root.TryGetProperty("work",out _))await writer.WriteLineAsync(Hand().AsMemory(),gone);
                else if(root.TryGetProperty("scopes",out var scopes))
                {
                    var answer=await Ask(scopes.EnumerateArray().Select(s=>s.GetString()!).ToArray(),root.GetProperty("browser").GetBoolean());
                    await writer.WriteLineAsync(JsonSerializer.Serialize(new{token=answer.Token,expires=answer.Expires?.ToUniversalTime().ToString("O"),error=answer.Error}).AsMemory(),gone);
                }
            }
        }
        catch(Exception error) when(error is OperationCanceledException or IOException or JsonException or ObjectDisposedException or InvalidOperationException){ /* PowerShell ended. */ }
    }

    // PowerShell asks for the script it should run.
    string Hand()
    {
        lock(gate)
        {
            if(job is not {} next || begun)return "{}";
            if(stopping)
            {
                (job,last)=(null,ShellState.Stopped);
                Say(state,"Stopped before it began.",last);
                return "{}";
            }
            begun=true;
            string? path=next.File;
            if(next.Script is {} text)
            {
                try{path=(script=Place($"Script{++scripts}.ps1",text)).Name;}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException)
                {
                    (job,begun,last)=(null,false,ShellState.Failed);
                    Say(state,"The script couldn’t be prepared. Check that your temporary folder has room and can be written to.",last);
                    return "{}";
                }
            }
            return JsonSerializer.Serialize(new{script=path,parameters=next.Parameters,title=next.Title});
        }
    }

    async Task<ShellAnswer> Ask(string[] scopes,bool browser)
    {
        TaskCompletionSource<ShellAnswer> reply=new(TaskCreationOptions.RunContinuationsAsynchronously);
        lock(gate)
        {
            if(app==null)return new(0,Error:"closed");
            asking=(++asked,reply);
            outbox.Enqueue((ShellKind.Ask,JsonSerializer.Serialize(new ShellAsk(asked,scopes,browser))));
        }
        news.Release();
        await Task.WhenAny(reply.Task,Task.Delay(TimeSpan.FromMinutes(browser?6:1)));
        lock(gate)asking=null;
        return reply.Task.IsCompletedSuccessfully?reply.Task.Result:new(0,Error:"No answer from the app.");
    }
}
