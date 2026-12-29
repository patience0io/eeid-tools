using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Eeid;

// Says when a newer version is out, asks at most once a day, and stays quiet for people who don't want it.
static class VersionChecks
{
    // Answers like GitHub and counts the questions.
    internal sealed class Hub(Func<HttpResponseMessage> answer):HttpMessageHandler
    {
        internal readonly List<HttpRequestMessage> Asked=[];
        internal Func<HttpResponseMessage> Answer=answer;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct){Asked.Add(request);return Task.FromResult(Answer());}
    }
    internal static HttpResponseMessage Json(string text,HttpStatusCode code=HttpStatusCode.OK)=>new(code){Content=new StringContent(text,Encoding.UTF8,"application/json")};
    internal static string Releases(params (string Tag,string Body,bool Hidden)[] all)=>JsonSerializer.Serialize(all.Select(r=>new{tag_name=r.Tag,body=r.Body,draft=false,prerelease=r.Hidden,html_url="https://example.com/bad"}));

    internal static async Task Run(Action<bool,string> check)
    {
        Version own=new(1,2,0);
        string Read(params (string,string,bool)[] all)=>NewVersion.Read(JsonDocument.Parse(Releases(all)).RootElement,own) is {} n?$"{n.Latest}{(n.Security?" security":"")}":"none";
        check(Read(("v1.1.0","",false),("v1.10.0","",false),("v1.9.0","",false))=="1.10.0","The highest version counts, not the first in the list");
        check(Read(("v2.0.0","",true),("v1.3","",false),("v1.4.0-rc1","",false),("v1.5.0\n","",false),("nightly","",false),("v1.2.0","",false))=="1.2.0","Prereleases and other tags don't count");
        check(Read(("v1.4.0","## New\n- x",false),("v1.3.0","- a\r\n### Security\r\n- fix",false))=="1.4.0 security","A security fix in a version that was skipped still counts");
        check(Read(("v1.3.0","Works with Security defaults",false),("v1.2.0","## Security",false))=="1.3.0","Only a heading counts, and only in a newer version");
        check(Read()=="none" && NewVersion.Read(JsonDocument.Parse("{\"message\":\"no\"}").RootElement,own)==null,"An answer without versions is no answer");
        check(NewVersion.Page(new(1,3,0))=="https://github.com/patience0io/eeid-tools/releases/tag/v1.3.0","The link is made by the app");

        var hub=new Hub(()=>Json(Releases(("v1.3.0","",false))));
        using var http=new HttpClient(hub);
        check((await NewVersion.Ask(own,http))?.Latest==new Version(1,3,0),"GitHub names the latest version");
        var sent=hub.Asked[0];
        check(sent.RequestUri!.ToString()=="https://api.github.com/repos/patience0io/eeid-tools/releases?per_page=20" && sent.Content==null && sent.Headers.Authorization==null &&
            sent.Headers.UserAgent.ToString()=="EEID-Tools" && sent.Headers.Select(h=>h.Key).Order().SequenceEqual(["Accept","User-Agent"]),"The question holds no ID, no tenant and not the own version");
        foreach(var bad in new[]{Json("no",HttpStatusCode.Forbidden),Json("<html>"),Json("",HttpStatusCode.NotFound)})
        {
            hub.Answer=()=>bad;
            check(await NewVersion.Ask(own,http)==null,$"No usable answer ({(int)bad.StatusCode}) is no problem");
        }
        check(new[]{"off"," OFF ","0","False","no"}.All(NewVersion.Blocked) && new[]{null,"","on","1","default"}.All(v=>!NewVersion.Blocked(v)),"An organization can turn it off");

        // When to ask and when to remind
        DateTimeOffset now=new(2027,1,10,9,0,0,TimeSpan.Zero);
        var some=new VersionSettings();
        check(some.On && some.Due(now) && !some.RemindNow(now),"It is on until someone turns it off");
        some.Asked=now;
        check(!some.Due(now.AddHours(23)) && some.Due(now.AddHours(24)) && !some.Due(now.AddMinutes(-30)) && some.Due(now.AddDays(-3)),"Once a day, also after the clock was wrong");
        some.Choose(false,now);
        check(!some.Due(now.AddDays(90)) && !some.RemindNow(now.AddDays(29)) && some.RemindNow(now.AddDays(30)),"Without notices it never asks GitHub, and reminds after a month");
        some.Asked=now.AddDays(20);
        check(!some.RemindNow(now.AddDays(30)) && some.RemindNow(now.AddDays(50)),"Someone who just checked isn't reminded");
        var fresh=new VersionSettings();fresh.Take(false);
        check(!fresh.On && !fresh.RemindNow(now) && fresh.Reminded==now && fresh.RemindNow(now.AddDays(31)),"After a choice in Setup the month starts with the first start");

        // Setup and the app
        string Take(bool? mine,bool? before,bool? setup){var s=new VersionSettings{Notify=mine,Setup=before};s.Take(setup);return s.On?"on":"off";}
        check(Take(null,null,true)=="on" && Take(null,null,false)=="off" && Take(null,null,null)=="on","Setup decides at first, and the portable app starts with on");
        check(Take(false,true,true)=="off" && Take(false,null,true)=="off","Running Setup again doesn't turn on what was turned off in the app");
        check(Take(true,true,false)=="off" && Take(false,false,true)=="on","A changed box in Setup counts");
        string root=Directory.CreateTempSubdirectory("eeid-version-").FullName,app=Path.Combine(root,"1.2.0");
        Directory.CreateDirectory(app);
        string ini=Path.Combine(root,"versions.ini");
        File.WriteAllText(ini,"[Versions]\r\nCurrent=1.2.0\r\nNotify=1\r\n[Updates]\r\nNotify=0\r\n");
        check(NewVersion.FromSetup(app)==null,"A portable copy doesn't read a file of someone else");
        File.WriteAllText(Path.Combine(app,"installed.files"),"");
        check(NewVersion.FromSetup(app+Path.DirectorySeparatorChar)==false,"The choice in Setup is read");
        File.WriteAllText(ini,"[Versions]\r\nCurrent=1.1.0\r\n");
        check(NewVersion.FromSetup(app)==null,"An older Setup had no choice");
        Directory.Delete(root,true);
        check(new VersionSettings{Latest="1.3.0"}.Newer(own)!=null && new VersionSettings{Latest="1.2.0"}.Newer(own)==null && new VersionSettings{Latest="1.1.0"}.Newer(own)==null && new VersionSettings{Latest="x"}.Newer(own)==null,"After an update the notice goes away");
    }
}
