using System.Buffers.Binary;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Eeid;

// How a PowerShell tab works:
//   the app  <-- private connection -->  a helper (this program, started again without a window)  <-->  PowerShell
// The helper owns PowerShell, so a script goes on when the app closes, and the app can come back to it.
// The app keeps the sign-in. A tab asks for access when it needs it and only gets a token that ends by itself.

internal enum ShellState { Starting, Ready, Running, Waiting, Finished, Failed, Stopped }

// Everything a tab needs to start. It goes over the private connection, not on a command line or in a file.
internal sealed record ShellSpec(string Name,Guid Tenant,string TenantName,string Domain,Guid Client,string Account,string User,string Folder)
{
    // What to run first. Afterwards the tab waits for commands, like any other.
    public ShellJob? Job {get;init;}
    // Nobody is signed in here. Its scripts sign in by themselves, because they need more than the app may do.
    public bool Own {get;init;}
    public int Columns {get;init;}=110;
    public int Rows {get;init;}=14;
}

// A script that the app starts in a tab. An open tab can take one after the other.
internal sealed record ShellJob(string Title)
{
    public string? Script {get;init;}
    // A script file to run in place, or null when Script holds the text.
    public string? File {get;init;}
    public Dictionary<string,string?> Parameters {get;init;}=[];
    // Who this changes, so the app doesn't change the same people at the same time.
    public string[] People {get;init;}=[];
    public bool Conversion {get;init;}
}

// Takes: the tab can run a script at its prompt. Result: how the last script ended. Process: its PowerShell, 0 until that has started.
internal sealed record ShellHello(ShellSpec Spec,ShellState State,DateTimeOffset Started,int Columns,int Rows,ShellJob? Job=null,ShellState? Result=null,bool Takes=false,int Process=0);
internal sealed record ShellNews(ShellState State,string Note="",ShellState? Result=null,bool Takes=false,int Process=0);
internal sealed record ShellAsk(int Id,string[] Scopes,bool Browser);
internal sealed record ShellAnswer(int Id,string? Token=null,DateTimeOffset? Expires=null,string? Error=null);

// App to helper, then helper to app.
internal enum ShellKind:byte { Open=1,Input,Resize,Stop,End,Answer,Run,Hello=32,Screen,Output,Size,News,Ask }

internal sealed class ShellPipe(PipeStream stream):IDisposable
{
    const int Largest=64*1024*1024;
    readonly SemaphoreSlim turn=new(1,1);
    readonly byte[] head=new byte[5];
    internal PipeStream Stream=>stream;

    internal static string Name(Guid id)=>"eeid-tools-tab-"+id.ToString("N");

    internal Task Send<T>(ShellKind kind,T value,CancellationToken ct=default)=>Send(kind,JsonSerializer.Serialize(value),ct);

    internal async Task Send(ShellKind kind,string text="",CancellationToken ct=default)
    {
        var bytes=new byte[5+Encoding.UTF8.GetByteCount(text)];
        bytes[0]=(byte)kind;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(1),bytes.Length-5);
        Encoding.UTF8.GetBytes(text,bytes.AsSpan(5));
        await turn.WaitAsync(ct);
        try{await stream.WriteAsync(bytes,ct);}
        finally{turn.Release();}
    }

    // Null when the other side is gone.
    internal async Task<(ShellKind Kind,string Text)?> Read(CancellationToken ct=default)
    {
        try
        {
            await stream.ReadExactlyAsync(head,ct);
            int length=BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(1));
            if(length is <0 or >Largest)return null;
            var body=new byte[length];
            await stream.ReadExactlyAsync(body,ct);
            return ((ShellKind)head[0],Encoding.UTF8.GetString(body));
        }
        catch(Exception error) when(error is IOException or ObjectDisposedException or InvalidOperationException){return null;}
    }

    public void Dispose()=>stream.Dispose();
}

// The helpers that are running, so the next start of the app can find them. Only an ID, a process and a time: nothing about the tenant.
internal sealed record ShellRecord(Guid Id,int Process,DateTime Started)
{
    internal static string Folder(string root)=>Path.Combine(root,"tabs");
    static string At(string folder,Guid id)=>Path.Combine(folder,id.ToString("N")+".json");

    internal void Save(string folder)
    {
        Directory.CreateDirectory(folder);
        System.IO.File.WriteAllText(At(folder,Id),JsonSerializer.Serialize(this));
    }

    internal static void Remove(string folder,Guid id)
    {
        try{System.IO.File.Delete(At(folder,id));}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){ /* The next start of the app removes it. */ }
    }

    // Windows gives the same number to a new process later, so the time has to match too.
    internal bool Alive
    {
        get
        {
            try
            {
                using var process=System.Diagnostics.Process.GetProcessById(Process);
                return Math.Abs((process.StartTime.ToUniversalTime()-Started).TotalSeconds)<2;
            }
            catch(Exception error) when(error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception){return false;}
        }
    }

    internal static ShellRecord[] Find(string folder)
    {
        List<ShellRecord> found=[];
        if(!Directory.Exists(folder))return [];
        foreach(var path in Directory.EnumerateFiles(folder,"*.json"))
        {
            try
            {
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path),"N",out var id))continue;
                var record=JsonSerializer.Deserialize<ShellRecord>(System.IO.File.ReadAllText(path));
                if(record?.Id==id && record.Alive)found.Add(record);
                else Remove(folder,id);
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException or JsonException){ /* Still being written, or damaged. */ }
        }
        return found.OrderBy(r=>r.Started).ToArray();
    }
}
