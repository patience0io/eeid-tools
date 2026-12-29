using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Windows.Threading;

namespace Eeid;

// One PowerShell tab, seen from the app. Everything public here runs on the window's thread and never waits for PowerShell.
internal sealed class ShellTab:IDisposable
{
    const int Slice=200_000;
    readonly ShellPipe pipe;
    readonly Dispatcher window=Dispatcher.CurrentDispatcher;
    readonly CancellationTokenSource closing=new();
    readonly TaskCompletionSource<ShellState> ended=new(TaskCreationOptions.RunContinuationsAsynchronously);
    readonly Queue<(ShellKind Kind,string Text)> arrived=[];
    readonly SemaphoreSlim room=new(1,1);
    CancellationTokenSource? asking;
    int waiting;
    bool scheduled;

    internal Guid Id {get;}
    internal ShellSpec Spec {get;}
    internal DateTimeOffset Started {get;}
    // The script that runs now, and how the last one ended.
    internal ShellJob? Job {get;private set;}
    internal ShellState? Last {get;private set;}
    internal Task<ShellState> Over=>over.Task;
    // The PowerShell in it. A setup script proves with this that the answer came from here.
    internal int Process {get;private set;}
    bool takes;
    TaskCompletionSource<ShellState> over=new(TaskCreationOptions.RunContinuationsAsynchronously);
    // It was already running when the app opened.
    internal bool Returned {get;}
    internal TerminalScreen Screen {get;private set;}
    internal ShellState State {get;private set;}
    internal string Note {get;private set;}="";
    // The helper is gone although nobody closed the tab.
    internal bool Lost {get;private set;}
    internal bool Live=>!Lost && State is ShellState.Starting or ShellState.Ready or ShellState.Running or ShellState.Waiting;
    // Something is under way that closing would cut off.
    internal bool Working=>Live && (Job!=null || State!=ShellState.Ready);
    // It waits at its prompt and can run a script there.
    internal bool Free=>takes && Live && !Working;
    internal Task<ShellState> Ended=>ended.Task;
    internal Func<ShellTab,string[],bool,CancellationToken,Task<ShellAnswer>>? Access {get;set;}
    internal event Action? Drawn,Changed;

    ShellTab(Guid id,ShellPipe pipe,ShellHello hello,bool returned)
    {
        (Id,this.pipe,Spec,State,Started,Returned)=(id,pipe,hello.Spec,hello.State,hello.Started,returned);
        (Job,Last,takes,Process)=(hello.Job,hello.Result,hello.Takes,hello.Process);
        Screen=new(hello.Columns,hello.Rows);
        if(!Live)ended.TrySetResult(State);
        _=Task.Run(Listen);
    }

    internal static string Program=>Path.GetFileNameWithoutExtension(Environment.ProcessPath)=="EeidTools"?Environment.ProcessPath!:Path.Combine(AppContext.BaseDirectory,"EeidTools.exe");

    internal static async Task<ShellTab> Open(ShellSpec spec,string records)
    {
        var id=Guid.NewGuid();
        using var helper=PseudoConsole.Detach(Program,ShellHost.Argument,id.ToString("N"),records);
        var pipe=await Connect(id,helper.Id,TimeSpan.FromSeconds(20))??throw new IOException("The helper didn't answer.");
        await pipe.Send(ShellKind.Open,spec);
        return await Greet(id,pipe,false)??throw new IOException("The helper didn't start.");
    }

    // Null when it is gone, or when another window of the app is using it.
    internal static async Task<ShellTab?> Return(ShellRecord record)
    {
        try{return await Connect(record.Id,record.Process,TimeSpan.FromSeconds(1)) is {} pipe?await Greet(record.Id,pipe,true):null;}
        catch(Exception error) when(error is IOException or JsonException){return null;}
    }

    static async Task<ShellPipe?> Connect(Guid id,int process,TimeSpan patience)
    {
        var stream=new NamedPipeClientStream(".",ShellPipe.Name(id),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        try
        {
            await stream.ConnectAsync((int)patience.TotalMilliseconds);
            // Only the helper that was started may answer.
            if(PseudoConsole.Server(stream.SafePipeHandle)==process)return new(stream);
        }
        catch(Exception error) when(error is TimeoutException or IOException or UnauthorizedAccessException){ }
        await stream.DisposeAsync();
        return null;
    }

    internal static async Task<ShellTab?> Greet(Guid id,ShellPipe pipe,bool returned)
    {
        using var patience=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            if(await pipe.Read(patience.Token) is {Kind:ShellKind.Hello} hello && JsonSerializer.Deserialize<ShellHello>(hello.Text) is {} said)return new(id,pipe,said,returned);
        }
        catch(OperationCanceledException){ }
        pipe.Dispose();
        return null;
    }

    // ---- What arrives ----

    async Task Listen()
    {
        try
        {
            while(await pipe.Read(closing.Token) is {} message)
            {
                await room.WaitAsync(closing.Token);
                lock(arrived)
                {
                    arrived.Enqueue(message);
                    waiting+=message.Text.Length;
                    // A busy window reads no more for now. The helper keeps the script going and sends one picture later.
                    if(waiting<Slice*4)room.Release();
                    Schedule();
                }
            }
        }
        catch(OperationCanceledException){return;}
        lock(arrived){arrived.Enqueue((ShellKind.End,""));Schedule();}
    }

    void Schedule()
    {
        if(scheduled)return;
        scheduled=true;
        // After typing and drawing, so a flood of output never blocks the window.
        window.BeginInvoke(DispatcherPriority.Background,Take);
    }

    void Take()
    {
        int done=0;
        bool drawn=false,changed=false;
        while(done<Slice)
        {
            (ShellKind Kind,string Text) message;
            lock(arrived)
            {
                if(!arrived.TryDequeue(out message))break;
                int before=waiting;
                waiting-=message.Text.Length;
                if(before>=Slice*4 && waiting<Slice*4)room.Release();
            }
            done+=message.Text.Length+1;
            switch(message.Kind)
            {
                case ShellKind.Output:Screen.Write(message.Text);drawn=true;break;
                case ShellKind.Screen:
                    int line=message.Text.IndexOf('\n');
                    var size=message.Text[..line].Split(' ');
                    Screen=new(int.Parse(size[0]),int.Parse(size[1]));
                    Screen.Write(message.Text[(line+1)..]);
                    drawn=true;
                    break;
                case ShellKind.Size:
                    var next=message.Text.Split(' ');
                    Screen.Resize(int.Parse(next[0]),int.Parse(next[1]));
                    drawn=true;
                    break;
                case ShellKind.News:
                    var news=JsonSerializer.Deserialize<ShellNews>(message.Text)!;
                    (State,Note,takes,Process)=(news.State,news.Note,news.Takes,news.Process);
                    changed=true;
                    if(news.Result is {} result)Finish(result);
                    // The next command makes the last result old.
                    else if(State==ShellState.Running && Job==null)Last=null;
                    if(!Live)ended.TrySetResult(State);
                    break;
                case ShellKind.Ask:_=Reply(JsonSerializer.Deserialize<ShellAsk>(message.Text)!);break;
                case ShellKind.End:
                    if(Live)
                    {
                        Lost=true;
                        State=ShellState.Failed;
                        Note="PowerShell ended unexpectedly.";
                        changed=true;
                        if(Job!=null)Finish(ShellState.Failed);
                    }
                    ended.TrySetResult(State);
                    break;
            }
        }
        lock(arrived)
        {
            scheduled=false;
            if(arrived.Count>0)Schedule();
        }
        if(drawn)Drawn?.Invoke();
        if(changed)Changed?.Invoke();
    }

    async Task Reply(ShellAsk ask)
    {
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(closing.Token);
        asking=stop;
        ShellAnswer answer;
        try{answer=Access is {} access?await access(this,ask.Scopes,ask.Browser,stop.Token):new(0,Error:"closed");}
        catch(OperationCanceledException){answer=new(0,Error:"Sign-in was stopped.");}
        catch(Exception){answer=new(0,Error:"The app couldn’t get access. Check your connection.");}
        finally{asking=null;}
        Send(ShellKind.Answer,JsonSerializer.Serialize(answer with{Id=ask.Id}));
    }

    // ---- What the person does ----

    async void Send(ShellKind kind,string text="")
    {
        try{await pipe.Send(kind,text,closing.Token);}
        catch(Exception error) when(error is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){ /* Listen notices that the helper is gone. */ }
    }

    void Finish(ShellState result)
    {
        if(Job==null)return;
        (Job,Last)=(null,result);
        over.TrySetResult(result);
    }

    // Starts a script at the prompt of this tab. Only when it is Free.
    internal Task<ShellState> Run(ShellJob job)
    {
        over=new(TaskCreationOptions.RunContinuationsAsynchronously);
        (Job,Last)=(job,null);
        Send(ShellKind.Run,JsonSerializer.Serialize(job));
        Changed?.Invoke();
        return Over;
    }

    // Puts a command at the prompt instead of what someone had started to type there. False when the prompt never came.
    internal async Task<bool> Command(string text,bool run)
    {
        for(int i=0;i<600 && Live && State!=ShellState.Ready;i++)await Task.Delay(100);
        if(!Live || State!=ShellState.Ready)return false;
        // Escape, written the way Windows describes keys to a console. A plain one would change the letter after it.
        const string clear="\x1b[27;1;27;1;0;1_\x1b[27;1;27;0;0;1_";
        Type((takes?clear:"")+text+(run?"\r":""));
        return true;
    }

    // Returns when a command that was just started is over, or the tab is closed.
    internal async Task Settled()
    {
        for(int i=0;i<50 && Free;i++)await Task.Delay(100);
        while(Live && !Free)await Task.Delay(200);
    }

    internal void Type(string text){if(Live)Send(ShellKind.Input,text);}
    internal void Resize(int columns,int rows){if(Live && (columns!=Screen.Columns || rows!=Screen.Rows))Send(ShellKind.Resize,$"{columns} {rows}");}
    internal void Stop(){asking?.Cancel();if(Live)Send(ShellKind.Stop);}

    // Ends PowerShell and the helper.
    internal async Task End()
    {
        asking?.Cancel();
        if(!Lost)
        {
            using var patience=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try{await pipe.Send(ShellKind.End,"",patience.Token).ConfigureAwait(false);}
            catch(Exception error) when(error is IOException or OperationCanceledException or ObjectDisposedException or InvalidOperationException){ }
        }
        Dispose();
        ended.TrySetResult(ShellState.Stopped);
        over.TrySetResult(ShellState.Stopped);
    }

    // Lets go of the tab. The helper and its script stay.
    public void Dispose()
    {
        closing.Cancel();
        pipe.Dispose();
    }
}
