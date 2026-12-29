using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

// What the app did, in one text file for each start. It stays on this computer.
// People send logs to others. So names, addresses, file contents and tokens must never get in here:
//   - text of the app goes through Plain, which only lets fixed sentences pass
//   - text of Microsoft or Windows goes through Clean, which takes out addresses, names and quoted values
//   - what is sent to Microsoft is never written, only where it went and what came back
internal static partial class Log
{
    static readonly TimeSpan Kept=TimeSpan.FromDays(30);
    // A file that Notepad still opens. After that the log goes on in a new one.
    internal static long Most {get;set;}=20*1024*1024;
    static readonly object gate=new();
    static StreamWriter? writer;
    static string folder="";
    static readonly HashSet<string> names=new(StringComparer.OrdinalIgnoreCase);

    // The file of this start. Empty when there is none, such as on a full disk.
    internal static string Current {get;private set;}="";

    internal static bool Start(string where)
    {
        noting=true;
        try{if(!Begin(where))return false;}finally{noting=false;}
        Info("App",$"{Product.Name} {Product.Version}, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}");
        return true;
    }

    static bool Begin(string where)
    {
        lock(gate)
        {
            End();
            folder=where;
            try
            {
                Directory.CreateDirectory(folder);
                foreach(var old in Directory.EnumerateFiles(folder,"EEID-Tools-*.log"))
                    try{if(File.GetLastWriteTimeUtc(old)<DateTime.UtcNow-Kept)File.Delete(old);}catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
            Open();
            return Current!="";
        }
    }

    static void Open()
    {
        string name=$"EEID-Tools-{DateTime.Now:yyyyMMdd-HHmmss}";
        for(int n=1;n<100;n++)
        {
            string path=Path.Combine(folder,name+(n==1?"":"-"+n)+".log");
            try
            {
                // Others may read it, or delete it, while the app is open.
                writer=new(new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete),new UTF8Encoding(false)){AutoFlush=true};
                Current=path;
                writer.WriteLine("This log has no names, email addresses, file contents or sign-ins. It does have IDs from your tenant, so only share it with people you trust.");
                writer.WriteLine($"Times are local, UTC{DateTimeOffset.Now:zzz}.");
                writer.WriteLine();
                return;
            }
            catch(IOException) when(File.Exists(path)){ /* Another window started in the same second. */ }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){break;}
        }
        (writer,Current)=(null,"");
    }

    internal static void End()
    {
        lock(gate)
        {
            try{writer?.Dispose();}catch(IOException){}
            (writer,Current)=(null,"");
        }
    }

    internal static void Info(string area,string text)=>Write("     ",area,text);
    internal static void Warn(string area,string text)=>Write("WARN ",area,text);
    internal static void Error(string area,string text)=>Write("ERROR",area,text);

    static void Write(string level,string area,string text)
    {
        // A problem with the file itself must not come back here through Note.
        bool before=noting;
        noting=true;
        try{Put(level,area,text);}finally{noting=before;}
    }

    static void Put(string level,string area,string text)
    {
        lock(gate)
        {
            if(writer==null)return;
            try
            {
                if(writer.BaseStream.Length>Most){writer.WriteLine("The log goes on in the next file.");writer.Dispose();Open();}
                writer?.WriteLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {level}  {area,-10}  {text}");
            }
            // The app goes on without a log when the disk is full.
            catch(Exception e) when(e is IOException or ObjectDisposedException){End();}
        }
    }

    // ---- What may be written ----

    // Only a sentence that stands in the code as it is. Anything put together at run time could hold a name, so it is left out.
    internal static string Plain(string? text)=>text==null?"":string.IsInterned(text)??"";

    // Names of the tenant and the person who signed in. Microsoft can repeat them in a message.
    internal static void Hide(params string?[] all)
    {
        lock(names)foreach(var name in all)if(name?.Trim() is {Length:>3} text)names.Add(text);
    }

    // Words that Microsoft puts in quotes and that say which setting is wrong.
    static readonly HashSet<string> Known=new(StringComparer.OrdinalIgnoreCase){"id","mail","mailNickname","displayName","givenName","surname","identities","issuer","issuerAssignedId","signInType",
        "userPrincipalName","otherMails","proxyAddresses","passwordProfile","password","passwordPolicies","accountEnabled","creationType","members","owners","appId","appRoles","identifierUris","redirectUris",
        "User","Users","Group","Groups","Application","ServicePrincipal","DirectoryObject","Organization","Authorization","value"};

    internal static string Clean(string? text)
    {
        if(string.IsNullOrWhiteSpace(text))return "";
        if(text.Length>2000)text=text[..2000];
        text=Token().Replace(text,"(token)");
        text=Address().Replace(text,"(address)");
        text=Folder().Replace(text,"(path)");
        lock(names)foreach(var name in names.OrderByDescending(n=>n.Length))text=text.Replace(name,"(name)",StringComparison.OrdinalIgnoreCase);
        text=Quoted().Replace(text,m=>{
            string inside=m.Groups[1].Success?m.Groups[1].Value:m.Groups[2].Success?m.Groups[2].Value:m.Groups[3].Value;
            return Known.Contains(inside) || Guid.TryParse(inside,out _)?m.Value:"(value)";
        });
        text=Host().Replace(text,m=>m.Value.EndsWith(".microsoft.com",StringComparison.Ordinal) || m.Value.EndsWith(".microsoftonline.com",StringComparison.Ordinal) ||
            m.Value.EndsWith(".azure.com",StringComparison.Ordinal) || m.Value.StartsWith("microsoft.",StringComparison.Ordinal)?m.Value:"(host)");
        text=Space().Replace(text," ").Trim();
        return text.Length>400?text[..400]+"…":text;
    }

    [GeneratedRegex(@"eyJ[\w-]{10,}(\.[\w-]*)*")] private static partial Regex Token();
    [GeneratedRegex(@"[^\s'""<>(),;:“”‘’]+@[^\s'""<>(),;:“”‘’]+")] private static partial Regex Address();
    [GeneratedRegex(@"[A-Za-z]:\\[^\r\n""'<>|:]*|\\\\[^\r\n""'<>|:]+")] private static partial Regex Folder();
    [GeneratedRegex(@"(?<!\w)'(.*?)'(?!\w)|""(.*?)""|[“‘](.*?)[”’](?!\w)",RegexOptions.Singleline)] private static partial Regex Quoted();
    [GeneratedRegex(@"\b(?:[\w-]+\.)+[a-z]{2,}\b")] private static partial Regex Host();
    [GeneratedRegex(@"\s+")] private static partial Regex Space();

    // Where a request went. Searches hold the address of a person, so everything after ? is left out.
    internal static string Where(Uri? uri)
    {
        if(uri==null)return "";
        string[] parts=uri.AbsolutePath.Trim('/').Split('/');
        if(uri.Host=="management.azure.com")
        {
            // Azure takes turns: a kind, then the name someone gave it.
            for(int i=0,at=0;i<parts.Length;i++)
            {
                if(parts[i].Equals("providers",StringComparison.OrdinalIgnoreCase)){i++;at=0;continue;}
                if(at++%2==1 && !Guid.TryParse(parts[i],out _))parts[i]="(name)";
            }
            return "azure/"+string.Join('/',parts);
        }
        for(int i=0;i<parts.Length;i++)
        {
            string part=Uri.UnescapeDataString(parts[i]);
            if(part.StartsWith('$') || part is "v1.0" or "beta" || part.StartsWith("microsoft.graph.",StringComparison.Ordinal) || Guid.TryParse(part,out _))continue;
            parts[i]=part.StartsWith("extension_",StringComparison.Ordinal) || part.Any(c=>c is '@' or '.' or ' ' or '\\')?"(name)":Inside().Replace(part,m=>Guid.TryParse(m.Groups[1].Value,out _)?m.Value:"'…'");
        }
        return (uri.Host=="graph.microsoft.com"?"":uri.Host=="api.github.com" || uri.Host.EndsWith(".microsoft.com",StringComparison.Ordinal) || uri.Host.EndsWith(".microsoftonline.com",StringComparison.Ordinal)?uri.Host+"/":"(host)/")+string.Join('/',parts);
    }
    [GeneratedRegex("'(.*?)'")] private static partial Regex Inside();

    internal static string Why(Exception error)
    {
        List<string> all=[];
        for(var e=error;e!=null && all.Count<4;e=e.InnerException)
            all.Add(e.GetType().Name+": "+(e switch{
                GraphError g=>g.Status.ToString(),
                // The message can name the account and the app. The codes are enough to look it up.
                Microsoft.Identity.Client.MsalException m=>$"{m.ErrorCode} {Aadsts().Match(m.Message).Value} {m.CorrelationId}".Trim(),
                // The app wrote this one, maybe with a name in it.
                InvalidDataException or MailError=>Plain(e.Message),
                _=>Clean(e.Message)}));
        return string.Join("  <  ",all);
    }
    [GeneratedRegex(@"AADSTS\d+")] private static partial Regex Aadsts();

    // For something nobody expected: also where it happened.
    internal static void Failed(string area,Exception error)=>Error(area,Why(error)+(error.StackTrace is {} trace?"\n"+trace:""));

    // ---- Everything that goes wrong ----

    static readonly ConditionalWeakTable<Exception,object> seen=new();
    static readonly Dictionary<string,int> often=[];
    [ThreadStatic] static bool noting;

    // Most problems are caught and turned into a sentence on the page. This keeps what was behind it.
    internal static void Watch()=>AppDomain.CurrentDomain.FirstChanceException+=Note;

    static void Note(object? sender,FirstChanceExceptionEventArgs args)
    {
        // These are a normal answer, or the request says it already.
        if(noting || writer==null || args.Exception is OperationCanceledException or GraphError or HttpRequestException)return;
        noting=true;
        try
        {
            lock(seen)
            {
                // Each await throws the same error again.
                if(!seen.TryAdd(args.Exception,gate))return;
                string key=args.Exception.GetType().Name+args.Exception.TargetSite?.DeclaringType+args.Exception.TargetSite?.Name;
                int count=often[key]=often.GetValueOrDefault(key)+1;
                if(count>3)return;
                Info("Caught",$"{Why(args.Exception)}  in {args.Exception.TargetSite?.DeclaringType?.FullName}.{args.Exception.TargetSite?.Name}{(count==3?"  (not listed again)":"")}");
            }
        }
        catch(Exception){ /* The log never causes a problem of its own. */ }
        finally{noting=false;}
    }

    // ---- Requests ----

    internal static string Time(TimeSpan time)=>time.TotalSeconds<10?$"{time.TotalMilliseconds:0} ms":$"{time.TotalSeconds:0} s";

    // Every request to Microsoft: where it went, the answer and how long it took.
    internal class Wire(HttpMessageHandler inner):DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            string what=$"{request.Method} {Where(request.RequestUri)}";
            long start=Stopwatch.GetTimestamp();
            try
            {
                var response=await base.SendAsync(request,ct);
                // Bulk writes one line about what is inside instead.
                if(!response.IsSuccessStatusCode || !what.EndsWith("$batch",StringComparison.Ordinal))await Answer(what,response,Stopwatch.GetElapsedTime(start),ct);
                return response;
            }
            catch(Exception e)
            {
                if(ct.IsCancellationRequested)Info("Request",$"{what}  stopped");
                else Warn("Request",$"{what}  no answer after {Time(Stopwatch.GetElapsedTime(start))}  {Why(e)}");
                throw;
            }
        }
    }

    static async Task Answer(string what,HttpResponseMessage response,TimeSpan time,CancellationToken ct)
    {
        int status=(int)response.StatusCode;
        if(status<400){Info("Request",$"{what}  {status}  {Time(time)}");return;}
        string said="";
        try
        {
            await response.Content.LoadIntoBufferAsync(1024*1024,ct);
            said=Said(JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement);
        }
        catch(JsonException){}
        // The answer broke off. Whoever asked reads an empty one, which is an answer without a reason.
        catch(Exception e) when(e is HttpRequestException or IOException or InvalidOperationException){response.Content=new ByteArrayContent([]);}
        string trace=response.Headers.TryGetValues("request-id",out var ids) && Guid.TryParse(ids.FirstOrDefault(),out var id)?$"  request ID {id}":"";
        string wait=response.Headers.RetryAfter?.Delta is {} pause?$"  wait {pause.TotalSeconds:0} s":"";
        string line=$"{what}  {status}  {Time(time)}  {said}{wait}{trace}";
        // Looking for something that isn't there is normal.
        if(status==404)Info("Request",line);else Warn("Request",line);
    }

    internal static string Said(JsonElement body)
    {
        if(body.ValueKind!=JsonValueKind.Object || !body.TryGetProperty("error",out var error) || error.ValueKind!=JsonValueKind.Object)return "";
        string Text(string name)=>error.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()!:"";
        return $"{Clean(Text("code"))}  {Clean(Text("message"))}".Trim();
    }

    // Twenty requests that went together: "20 requests  201 ×18, 429 ×2".
    internal static void Together(JsonElement body,int count,TimeSpan time)
    {
        if(writer==null)return;
        var answers=body.ValueKind==JsonValueKind.Object && body.TryGetProperty("responses",out var list) && list.ValueKind==JsonValueKind.Array?
            list.EnumerateArray().Select(r=>r.TryGetProperty("status",out var s) && s.TryGetInt32(out int n)?n:0).GroupBy(n=>n).OrderBy(g=>g.Key).Select(g=>$"{g.Key} ×{g.Count()}"):[];
        Info("Request",$"POST v1.0/$batch  {count} request{(count==1?"":"s")}: {string.Join(", ",answers)}  {Time(time)}");
    }
}

// How long a run took. Pauses between two parts of the same file don't count.
internal readonly record struct RunTime(TimeSpan Took,int People=0,int Slowed=0)
{
    public static RunTime operator+(RunTime a,RunTime b)=>new(a.Took+b.Took,a.People+b.People,a.Slowed+b.Slowed);

    internal static string Said(TimeSpan time)
    {
        int seconds=(int)Math.Round(time.TotalSeconds);
        return seconds<1?"less than a second":seconds==1?"1 second":seconds<60?$"{seconds} seconds":seconds<3600?$"{seconds/60} min"+(seconds%60==0?"":$" {seconds%60} s"):
            $"{seconds/3600} h"+(seconds%3600/60==0?"":$" {seconds%3600/60} min");
    }

    // For a page. The marks are those of Rich.
    internal string Text
    {
        get
        {
            string text=$"Took **{Said(Took)}**";
            if(People>0)
            {
                double rate=People/Math.Max(0.001,Took.TotalSeconds);
                text+=$" for {(People==1?"1 person":$"{People:N0} people")}";
                if(People>=Bulk.From && Took.TotalSeconds>=1)text+=rate>=1?$", about {rate:0} a second":$", about {rate*60:0} a minute";
            }
            text+=".";
            if(Slowed>0)text+=$" Microsoft asked the app to slow down {(Slowed==1?"once":Slowed==2?"twice":$"{Slowed} times")}.";
            return text+(Log.Current==""?"":"  [Open log file](log)");
        }
    }
}
