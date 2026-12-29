using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Eeid.Archive;

namespace Eeid;

public sealed partial class Graph
{
    static readonly Areas[] Sections=[Areas.Branding,Areas.Flows,Areas.Authentication,Areas.Apps,Areas.Attributes,Areas.Providers,Areas.Groups,Areas.Extensions,Areas.Themes,Areas.Mfa,Areas.Claims];
    internal static string[] SectionNames(Areas selected)=>Sections.Where(area=>selected.HasFlag(area)).Select(area=>area.ToString().ToLowerInvariant()).ToArray();

    async Task<string> ReadSnapshot(string kind,string path,CancellationToken ct)
    {
        // Optional parts say why they can't be read instead of stopping the whole backup. They never open a sign-in page.
        if (kind.StartsWith("try "))
        {
            bool beta=path.StartsWith("beta/");
            try { return (await Reader(kind[4..]).GroupRead(beta?path[5..]:path,ct,beta)).GetRawText(); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (GraphError e) { return "!"+e.Status; }
            catch (Microsoft.Identity.Client.MsalUiRequiredException) { return "!401"; }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException) { return "!0"; }
        }
        if (kind is not ("asset" or "probe" or "part"))
        {
            try { return (await GroupRead(path,ct)).GetRawText(); }
            catch (GraphError e) when (kind=="default" && e.Status==404) { return "null"; }
        }
        for (int attempt=0;;attempt++)
        {
            using var req=new HttpRequestMessage(HttpMethod.Get,Address(path));
            req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await token(ct));
            using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            var code=(int)response.StatusCode;
            if (kind=="probe" && code==404 || kind=="part" && code is 400 or 404) return "";
            if (code==200)
            {
                await response.Content.LoadIntoBufferAsync(8*1024*1024,ct);
                return Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(ct));
            }
            if (attempt>=4 || code is not (408 or 429 or >=500))
                throw new InvalidDataException($"Could not download {path.Split('/')[^1]} (HTTP {code}). No partial backup was saved.");
            var retry=response.Headers.RetryAfter;
            var wait=retry?.Delta ?? (retry?.Date-DateTimeOffset.UtcNow) ?? TimeSpan.Zero;
            await Task.Delay(wait>TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1<<attempt),ct);
        }
    }

    static string Address(string path)=>"https://graph.microsoft.com/"+(path.StartsWith("beta/")?"":"v1.0/")+path;

    async Task ApplySnapshot(ConfigPlan plan,IReadOnlyDictionary<string,string> secrets,Action<int,int>? progress,CancellationToken ct)
    {
        var made=secrets.ToDictionary(p=>"secret:"+p.Key,p=>p.Value,StringComparer.OrdinalIgnoreCase);
        HashSet<string> gone=[];
        var rows=plan.Rows.Where(r=>r.Picked).ToArray();
        bool clear=true;
        for (int at=0;at<rows.Length;at++)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Invoke(at+1,rows.Length);
            var row=rows[at];
            // What this one needs was refused, so sending it would only fail as well.
            if (Steps.Needs(row.Operation!).Any(k=>!made.ContainsKey("new:"+k))) { row.Result="Skipped"; row.Problem="Something it needs could not be created."; continue; }
            bool first=true;
            foreach (var op in row.Operation!.Follow.Prepend(row.Operation))
            {
                var (result,problem)=await SendChange(op,made,gone);
                if (result=="Applied") { first=false; continue; }
                // The object itself is there. Only a part of it is missing.
                row.Result=first?result:"Partly";
                row.Problem=(first?"":op.Setting+": ")+problem;
                break;
            }
            if (row.Result=="Not run") row.Result="Applied";
            // After an answer that never came, or a sign-in that ended, nothing more is sent.
            if (row.Result=="Unknown" || row.Problem.EndsWith("(401)")) { clear=false; break; }
        }
        if (clear) await ConfirmLinks(rows,made);
        foreach (var (key,value) in made) if (key.StartsWith("new:")) plan.Made[key[4..]]=value;
    }

    // Nobody can sign in to an app without its flow, so every new link is looked up once more. One that Entra didn't keep is made again.
    async Task ConfirmLinks(ConfigChange[] rows,Dictionary<string,string> made)
    {
        var open=rows.Where(r=>r.Result=="Applied").Select(r=>(Row:r,Link:Steps.Link(r.Operation!,made)!)).Where(l=>l.Link!=null).ToList();
        for (int attempt=0;open.Count>0;attempt++)
        {
            foreach (var list in open.GroupBy(l=>l.Link[0]).ToArray())
            {
                var apps=await LinkedTo(list.Key);
                if (apps==null) { if (attempt>=3) foreach (var (row,_) in list) row.Problem="Couldn’t be checked. Look at the app’s page."; continue; }
                open.RemoveAll(l=>l.Link[0]==list.Key && apps.Contains(l.Link[1]));
            }
            if (open.Count==0 || attempt>=3) break;
            await Task.Delay(ChangeWait*(attempt+1));
            // It may only be slow to show, so the first look alone changes nothing.
            if (attempt==1)
                foreach (var (_,link) in open)
                    await SendChange(new("","",null,null,"Add",link[0],"POST",new System.Text.Json.Nodes.JsonObject{["@odata.type"]=AppCondition,["appId"]=link[1]}.ToJsonString()),made,[]);
        }
        foreach (var (row,_) in open.Where(l=>l.Row.Problem=="")) { row.Result="Not linked"; row.Problem="Entra accepted this link but doesn’t show it. Choose it on the app’s page."; }
    }

    // The apps in a link list. Null when Entra didn't say.
    async Task<HashSet<string>?> LinkedTo(string path)
    {
        bool beta=path.StartsWith("beta/");
        try
        {
            var apps=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await foreach (var app in Pages(beta?path[5..]:path,CancellationToken.None,beta)) apps.Add(app.GetProperty("appId").GetString()??"");
            return apps;
        }
        catch (Exception e) when (e is GraphError or HttpRequestException or TaskCanceledException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException) { return null; }
    }

    // Stop is checked between writes. Let a submitted write report its result.
    async Task<(string Result,string Problem)> SendChange(Delta op,Dictionary<string,string> made,HashSet<string> gone)
    {
        bool young=Steps.Needs(op).Length>0;
        string path=Steps.Fill(op.Path!,made,false);
        // A link is there or it isn't, so after an unclear answer it can be looked up instead of stopping everything else.
        var link=Steps.Link(op,made);
        async Task<bool?> Landed()=>link==null || await LinkedTo(link[0]) is not {} apps?null:apps.Contains(link[1]);
        for (int attempt=0;;attempt++)
        {
            using var request=new HttpRequestMessage(new HttpMethod(op.Method!),Address(path));
            try { request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await token(CancellationToken.None)); }
            catch (Exception) { return ("Not run","Sign in again, then check again. (401)"); }
            if ((op.Language ?? (path==BrandPath?"0":null)) is {} language) request.Headers.TryAddWithoutValidation("Accept-Language",language);
            if (op.Method=="PUT" && op.MediaType!=null)
            {
                request.Content=new ByteArrayContent(Convert.FromBase64String(op.Payload!));
                request.Content.Headers.ContentType=new MediaTypeHeaderValue(op.MediaType);
            }
            else if (op.Payload!=null) request.Content=new StringContent(Steps.Fill(Steps.Layout(op.Payload,gone),made,true),Encoding.UTF8,"application/json");
            try
            {
                using var response=await http.SendAsync(request,CancellationToken.None);
                var code=(int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    if (op.Key==null) return ("Applied","");
                    if (op.Method=="DELETE") { gone.Add(op.Key); return ("Applied",""); }
                    string id=System.Text.Json.Nodes.JsonNode.Parse(await response.Content.ReadAsStringAsync())?[op.Take]?.ToString()??"";
                    if (id=="") return ("Unknown","Graph didn’t return the new ID.");
                    made["new:"+op.Key]=id;
                    return ("Applied","");
                }
                var error=await Refusal(request,response,CancellationToken.None);
                // A new object can take a while to show on every Graph server.
                bool again=code==429 || (young || link!=null) && code is 400 or 404 && attempt<5 || link!=null && code is 408 or 409 or >=500 && attempt<5;
                if (link!=null && code is not (401 or 403 or 429))
                {
                    if (await Landed() is not {} there) again&=code is >=400 and <500 and not 408;
                    else if (there) return ("Applied","");
                    else if (!again) return ($"Failed {code}",error.Reason.TrimStart(' ','·')+$" ({code})");
                }
                if (!again || attempt>=8) return code is >=400 and <500 and not 408 ? ($"Failed {code}",error.Reason.TrimStart(' ','·')+$" ({code})") : ("Unknown","Graph didn’t confirm this change. Check it in Entra.");
                await Task.Delay(error.Wait is {} wait && wait>TimeSpan.Zero?wait:ChangeWait*(attempt+1));
            }
            catch (Exception e) when (e is not InvalidDataException)
            {
                var there=await Landed();
                if (there==true) return ("Applied","");
                if (there==null || attempt>=5) return ("Unknown","Graph didn’t confirm this change. Check it in Entra.");
                await Task.Delay(ChangeWait*(attempt+1));
            }
        }
    }

    internal TimeSpan ChangeWait {get;set;}=TimeSpan.FromSeconds(2);
}
