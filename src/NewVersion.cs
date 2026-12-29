using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

// Knows when a newer version is out. It never downloads or installs anything.
// GitHub sees an internet address and the name of the app: no ID, no tenant, not even the version that asks.
internal static partial class NewVersion
{
    internal const string Repository="patience0io/eeid-tools";
    const string Address="https://api.github.com/repos/"+Repository+"/releases?per_page=20";
    // Organizations can turn the daily check off for everyone.
    internal const string Variable="EEID_TOOLS_UPDATECHECK";
    internal static readonly TimeSpan Daily=TimeSpan.FromDays(1),Monthly=TimeSpan.FromDays(30);

    // Security is set when any version after this one fixes a security problem.
    internal sealed record News(Version Latest,bool Security);

    static readonly HttpClient Client=new(new Log.Wire(new SocketsHttpHandler{MaxAutomaticRedirections=2})){Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=8*1024*1024};

    internal static bool Blocked(string? variable)=>variable?.Trim().ToLowerInvariant() is "off" or "0" or "false" or "no";

    // The page of a version is made here. An address in an answer is never opened.
    internal static string Page(Version version)=>$"https://github.com/{Repository}/releases/tag/v{version.ToString(3)}";

    [GeneratedRegex(@"\Av(\d{1,4})\.(\d{1,4})\.(\d{1,4})\z")] private static partial Regex Tag();
    [GeneratedRegex(@"^#{1,4}[ \t]*Security\b",RegexOptions.Multiline|RegexOptions.IgnoreCase)] private static partial Regex SecurityHeading();

    internal static News? Read(JsonElement releases,Version own)
    {
        if(releases.ValueKind!=JsonValueKind.Array)return null;
        Version? latest=null;
        bool security=false;
        foreach(var one in releases.EnumerateArray())
        {
            static bool Is(JsonElement item,string name)=>item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.True;
            if(one.ValueKind!=JsonValueKind.Object || Is(one,"draft") || Is(one,"prerelease") || !one.TryGetProperty("tag_name",out var tag) || tag.ValueKind!=JsonValueKind.String ||
                Tag().Match(tag.GetString()!) is not {Success:true} found)continue;
            Version version=new(int.Parse(found.Groups[1].Value),int.Parse(found.Groups[2].Value),int.Parse(found.Groups[3].Value));
            if(latest==null || version>latest)latest=version;
            if(version>own && one.TryGetProperty("body",out var body) && body.ValueKind==JsonValueKind.String && SecurityHeading().IsMatch(body.GetString()!))security=true;
        }
        return latest==null?null:new(latest,security);
    }

    // Null when GitHub gave no usable answer. A lost connection is an HttpRequestException, so it can be tried again soon.
    internal static async Task<News?> Ask(Version own,HttpClient? http=null,CancellationToken ct=default)
    {
        using var request=new HttpRequestMessage(HttpMethod.Get,Address);
        request.Headers.TryAddWithoutValidation("User-Agent","EEID-Tools");
        request.Headers.TryAddWithoutValidation("Accept","application/vnd.github+json");
        try
        {
            using var response=await (http??Client).SendAsync(request,ct);
            if(!response.IsSuccessStatusCode)return null;
            using var body=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return Read(body.RootElement,own);
        }
        catch(JsonException){return null;}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw new HttpRequestException("No answer.");}
    }

    // What was chosen in Setup. It is in the file that Setup keeps next to the version folders. Null for the portable app.
    internal static bool? FromSetup(string folder)
    {
        try
        {
            folder=Path.TrimEndingDirectorySeparator(folder);
            string file=Path.Combine(Path.GetDirectoryName(folder)??"","versions.ini");
            if(!File.Exists(Path.Combine(folder,"installed.files")) || !File.Exists(file))return null;
            bool ours=false;
            foreach(var line in File.ReadLines(file).Take(100).Select(l=>l.Trim()))
                if(line.StartsWith('['))ours=line.Equals("[Updates]",StringComparison.OrdinalIgnoreCase);
                else if(ours && line.StartsWith("Notify=",StringComparison.OrdinalIgnoreCase))return line[7..].Trim() switch{"1"=>true,"0"=>false,_=>null};
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){}
        return null;
    }
}

// What this person chose, and what GitHub said last. Part of window.json.
internal sealed class VersionSettings
{
    // Null until someone chooses. Then it is on.
    public bool? Notify {get;set;}
    // The choice in Setup that was taken over already.
    public bool? Setup {get;set;}
    public DateTimeOffset? Asked {get;set;}
    // When the reminder was last shown, or the notices were turned off.
    public DateTimeOffset? Reminded {get;set;}
    public string Latest {get;set;}="";
    public bool Security {get;set;}

    internal bool On=>Notify??true;

    // A new choice in Setup counts. But a box that is ticked by default never turns on what someone turned off here.
    internal void Take(bool? setup)
    {
        if(setup is not {} chosen || chosen==Setup)return;
        if(!chosen || Setup==false || Notify==null)Notify=chosen;
        Setup=chosen;
    }

    internal void Choose(bool on,DateTimeOffset now)
    {
        Notify=on;
        if(!on)Reminded=now;
    }

    // A clock that was set back must not stop the checks for good.
    static bool Over(DateTimeOffset? last,TimeSpan time,DateTimeOffset now)=>last is not {} before || now-before>=time || before>now+TimeSpan.FromHours(1);
    internal bool Due(DateTimeOffset now)=>On && Over(Asked,NewVersion.Daily,now);

    // Once a month for people without notices. The month starts when they turn them off.
    internal bool RemindNow(DateTimeOffset now)
    {
        if(On)return false;
        if(Reminded==null){Reminded=now;return false;}
        return Over(Reminded,NewVersion.Monthly,now) && Over(Asked,NewVersion.Monthly,now);
    }

    internal void Keep(NewVersion.News news)=>(Latest,Security)=(news.Latest.ToString(3),news.Security);
    internal NewVersion.News? Newer(Version own)=>Version.TryParse(Latest,out var latest) && latest.Build>=0 && latest>own?new(latest,Security):null;
}
