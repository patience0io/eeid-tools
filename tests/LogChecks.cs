using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using Eeid;

// The log helps to find a problem. It must never hold a name, an address, a token or the contents of a file.
static class LogChecks
{
    sealed class Reply(Func<HttpRequestMessage,HttpResponseMessage> answer):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(answer(request));
    }
    // Breaks off in the middle, like a lost connection.
    sealed class Broken:HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream,TransportContext? context)=>Task.FromException(new IOException("gone"));
        protected override bool TryComputeLength(out long length){length=0;return false;}
    }

    static string folder="";
    static string Read(string path){using var reader=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete));return reader.ReadToEnd();}
    // The log is open, so it is read through a copy.
    internal static string Copy(){string path=Path.Combine(folder,"copy.txt");File.WriteAllText(path,Read(Log.Current));return path;}

    internal static async Task Run(Action<bool,string> check)
    {
        folder=Directory.CreateTempSubdirectory("eeid-log-").FullName;
        string old=Path.Combine(folder,"EEID-Tools-20250101-000000.log"),other=Path.Combine(folder,"notes.txt");
        foreach(var path in new[]{old,other}){File.WriteAllText(path,"x");File.SetLastWriteTimeUtc(path,DateTime.UtcNow.AddDays(-40));}
        check(Log.Start(folder) && !File.Exists(old) && File.Exists(other) && Read(Log.Current).Contains(Product.Name+" "+Product.Version),"A log starts, and only logs older than 30 days go");
        string first=Log.Current;
        check(Log.Start(folder) && Log.Current!=first && File.Exists(first),"Each start has a log of its own");

        // What people type or own
        string name="Alex";
        check(Log.Plain("Creating accounts…")=="Creating accounts…" && Log.Plain($"Creating {name} {DateTime.Now.Ticks}")=="" && Log.Plain(null)=="","Only fixed sentences of the app are written");
        Log.Hide("Contoso Retail",null,"abc");
        string id="11111111-1111-1111-1111-111111111111";
        (string From,string To)[] texts=[
            ("Another object with the same value for property userPrincipalName already exists.","Another object with the same value for property userPrincipalName already exists."),
            ("Invalid value specified for property 'mail' of resource 'User'.","Invalid value specified for property 'mail' of resource 'User'."),
            ($"Resource '{id}' does not exist.",$"Resource '{id}' does not exist."),
            ("The value 'Alex O'Brien' isn't valid for \"Shop app\" or “Winter”.","The value (value) isn't valid for (value) or (value)."),
            ("No user alex.smith+1@shop.example.org here","No user (address) here"),
            ("In CONTOSO RETAIL nothing was found","In (name) nothing was found"),
            ("Bearer eyJ0eXAiOiJKV1QiLCJhbGci.eyJhdWQiOiIwMDAw.c2ln failed","Bearer (token) failed"),
            (@"Could not find C:\Users\Operator\my list.csv","Could not find (path)"),
            ("No such host is known. (shop.contoso.com:443)","No such host is known. ((host):443)"),
            ("Try graph.microsoft.com","Try graph.microsoft.com")];
        foreach(var (from,to) in texts)check(Log.Clean(from)==to,$"Cleaned: {Log.Clean(from)}");
        (string From,string To)[] places=[
            ("https://graph.microsoft.com/v1.0/users?$filter=mail eq 'alex@example.org'","v1.0/users"),
            ($"https://graph.microsoft.com/beta/users/{id}/authentication/methods",$"beta/users/{id}/authentication/methods"),
            ("https://graph.microsoft.com/v1.0/users/alex@example.org/memberOf/microsoft.graph.group/$count","v1.0/users/(name)/memberOf/microsoft.graph.group/$count"),
            ("https://graph.microsoft.com/v1.0/domains/contoso.com","v1.0/domains/(name)"),
            ("https://graph.microsoft.com/v1.0/groups(uniqueName='Shop')","v1.0/groups(uniqueName='…')"),
            ($"https://management.azure.com/subscriptions/{id}/resourceGroups/shop/providers/Microsoft.Automation/automationAccounts/shopjobs/runbooks/Winter?api-version=1",
                $"azure/subscriptions/{id}/resourceGroups/(name)/providers/Microsoft.Automation/automationAccounts/(name)/runbooks/(name)"),
            ("https://login.shop.example.org/x","(host)/x")];
        foreach(var (from,to) in places)check(Log.Where(new(from))==to,$"Where it went: {Log.Where(new(from))}");

        // A refusal is logged, and whoever asked can still read it.
        HttpClient Client(Func<HttpRequestMessage,HttpResponseMessage> answer)=>new(new Graph.Watch(new Reply(answer)));
        using(var web=Client(_=>new(HttpStatusCode.Forbidden){Headers={{"request-id",id}},Content=new StringContent("{\"error\":{\"code\":\"Authorization_RequestDenied\",\"message\":\"alex@example.org can't use 'Shop app'\"}}",Encoding.UTF8,"application/json")}))
        {
            using var answer=await web.PostAsync("https://graph.microsoft.com/v1.0/users?x=alex@example.org",new StringContent("secret body"));
            check((await answer.Content.ReadAsStringAsync()).Contains("Shop app"),"The answer stays readable after it was logged");
            string line=Read(Log.Current).Split('\n').Last(l=>l.Trim()!="");
            check(Regex.IsMatch(line,@"WARN\s+Request\s+POST v1\.0/users  403  \d+ ms  Authorization_RequestDenied  \(address\) can't use \(value\)  request ID "+id),"A refused request: "+line.Trim());
        }
        using(var web=Client(_=>new(HttpStatusCode.BadGateway){Content=new Broken()}))
        {
            using var answer=await web.GetAsync("https://graph.microsoft.com/v1.0/users",HttpCompletionOption.ResponseHeadersRead);
            check((int)answer.StatusCode==502 && await answer.Content.ReadAsStringAsync()=="","An answer that breaks off is still an answer");
        }
        using(var web=Client(_=>throw new HttpRequestException("No such host is known. (shop.example.org:443)")))
        {
            string said="";
            try{await web.GetAsync("https://graph.microsoft.com/v1.0/users");}catch(HttpRequestException e){said=e.Message;}
            check(said.Contains("shop") && Read(Log.Current).Contains("GET v1.0/users  no answer after") && !Read(Log.Current).Contains("shop"),"No connection is logged without the name of the server");
        }
        check(Log.Why(new InvalidDataException($"{name} {DateTime.Now.Ticks} is in the file twice"))=="InvalidDataException: " && Log.Why(new GraphError(409))=="GraphError: 409","An error the app wrote itself stays out when it holds a name");

        // Many at once, and more than fits
        Log.Most=20_000;
        string start=Log.Current;
        await Task.WhenAll(Enumerable.Range(0,8).Select(n=>Task.Run(()=>{for(int i=0;i<60;i++)Log.Info("Check",$"line {n}-{i} "+new string('x',60));})));
        Log.Most=20*1024*1024;
        var parts=Directory.GetFiles(folder,"EEID-Tools-*.log").Select(Read).ToArray();
        check(Log.Current!=start && Read(start).TrimEnd().EndsWith("The log goes on in the next file.") && parts.Sum(p=>Regex.Count(p,@"line \d-\d+ x"))==480,"A full log goes on in a new file, and no line is lost");
        Log.End();
        Log.Info("Check","after the end");
        check(Log.Current=="" && !new RunTime(TimeSpan.FromSeconds(50),100).Text.Contains("log"),"Without a log, the app goes on and offers no link");

        (double Seconds,string Text)[] times=[(0.2,"less than a second"),(1,"1 second"),(42,"42 seconds"),(59.7,"1 min"),(585,"9 min 45 s"),(3600,"1 h"),(11700,"3 h 15 min")];
        foreach(var (seconds,text) in times)check(RunTime.Said(TimeSpan.FromSeconds(seconds))==text,$"{seconds} s is {text}");
        var both=new RunTime(TimeSpan.FromSeconds(5),20)+new RunTime(TimeSpan.FromSeconds(580),4979,2);
        check(both.Text=="Took **9 min 45 s** for 4,999 people, about 9 a second. Microsoft asked the app to slow down twice.","Two parts of one file count together: "+both.Text);
    }

    internal static void Begin()
    {
        folder=Directory.CreateTempSubdirectory("eeid-log-").FullName;
        Log.Start(folder);
        Log.Watch();
    }

    // Everything the checks did in the window is in the log by now, with hundreds of made-up people, apps and tenants.
    internal static void End(Action<bool,string> check)
    {
        string text=Read(Log.Current);
        string[] lines=text.Split('\n');
        check(lines.Length>1000 && lines.Count(l=>l.Contains("  Task "))>100 && lines.Count(l=>l.Contains("  Request "))>300 && text.Contains("  Page ") && text.Contains("  Speed ") && text.Contains("  Result "),$"The log followed the app: {lines.Length:N0} lines");
        var found=lines.Where(l=>Regex.IsMatch(l,@"@|example\.(org|com)|onmicrosoft|contoso|eyJ|\b(Alex|Sam|Casey|Jordan|Robin|Winter|Oslo)\b|[A-Z]:\\Users",RegexOptions.IgnoreCase)).Distinct().ToArray();
        check(found.Length==0,"Nobody and nothing private is in it"+(found.Length==0?"":": "+string.Join(" | ",found.Take(8).Select(l=>l.Trim()))));
        Log.End();
    }
}
