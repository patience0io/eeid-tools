using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Eeid;

// What a large run already did, written as it goes. Row numbers, object IDs and results only.
// When the same file is used again after a stop or a crash, those people are skipped.
internal sealed class RunFile : IDisposable
{
    internal sealed record Done(string State,Guid? Id);
    static readonly TimeSpan Kept=TimeSpan.FromDays(30);
    readonly object gate=new();
    readonly StreamWriter? writer;
    readonly string path;
    // The run goes on without its record when the disk is full or locked. The page says so.
    internal bool Broken {get;private set;}

    static string Name(string folder,string kind,string digest,string mapping,Guid tenant)=>
        Path.Combine(folder,$"{kind}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tenant+"|"+digest+"|"+mapping)))[..24]}.jsonl");

    // Continues an unfinished run of the same file with the same columns, or starts a new one.
    internal RunFile(string folder,string kind,string digest,string mapping,Guid tenant)
    {
        path=Name(folder,kind,digest,mapping,tenant);
        try
        {
            Directory.CreateDirectory(folder);
            foreach(var old in Directory.EnumerateFiles(folder,"*.jsonl"))
                if(File.GetLastWriteTimeUtc(old)<DateTime.UtcNow-Kept)File.Delete(old);
            bool open=Earlier(folder,kind,digest,mapping,tenant).Count>0;
            writer=new StreamWriter(new FileStream(path,open?FileMode.Append:FileMode.Create,FileAccess.Write,FileShare.Read)){AutoFlush=true};
            // A crash can leave half a line. The next one starts below it.
            if(open)writer.WriteLine();
            else writer.WriteLine(JsonSerializer.Serialize(new{Tenant=tenant,Kind=kind,Started=DateTimeOffset.UtcNow}));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Broken=true;}
    }

    internal void Add(int record,string state,Guid? id)
    {
        lock(gate)
        {
            if(Broken || writer==null)return;
            try{writer.WriteLine(JsonSerializer.Serialize(new{R=record,S=state,I=id}));}
            catch(Exception e) when(e is IOException or ObjectDisposedException){Broken=true;}
        }
    }

    // Everyone had a turn, so using the file again starts fresh.
    internal void Finish()
    {
        lock(gate)
        {
            if(Broken || writer==null)return;
            try{writer.WriteLine("{\"End\":true}");}catch(IOException){Broken=true;}
        }
    }

    public void Dispose(){lock(gate)writer?.Dispose();}

    // The people an unfinished run already changed. Empty when there is none.
    internal static Dictionary<int,Done> Earlier(string folder,string kind,string digest,string mapping,Guid tenant)
    {
        var path=Name(folder,kind,digest,mapping,tenant);
        Dictionary<int,Done> done=[];
        try
        {
            if(!File.Exists(path) || File.GetLastWriteTimeUtc(path)<DateTime.UtcNow-Kept)return [];
            using var reader=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite));
            bool first=true;
            while(reader.ReadLine() is {} line)
            {
                JsonElement entry;
                try{entry=JsonSerializer.Deserialize<JsonElement>(line);}catch(JsonException){if(first)return [];continue;}
                if(entry.ValueKind!=JsonValueKind.Object)return [];
                if(first)
                {
                    if(!entry.TryGetProperty("Tenant",out var owner) || owner.ValueKind!=JsonValueKind.String || owner.GetString()!=tenant.ToString())return [];
                    first=false;
                    continue;
                }
                if(entry.TryGetProperty("End",out _))return [];
                if(entry.TryGetProperty("R",out var r) && r.TryGetInt32(out int record) && entry.TryGetProperty("S",out var s) && s.GetString() is {} state)
                    done[record]=new(state,entry.TryGetProperty("I",out var i) && i.ValueKind==JsonValueKind.String && i.TryGetGuid(out var id)?id:null);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException){return [];}
        return done;
    }

    internal static void Forget(string folder,string kind,string digest,string mapping,Guid tenant)
    {
        try{File.Delete(Name(folder,kind,digest,mapping,tenant));}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
    }
}
