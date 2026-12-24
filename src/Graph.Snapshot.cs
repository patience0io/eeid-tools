using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Eeid.Archive;

namespace Eeid;

public sealed partial class Graph
{
    internal static string[] SectionNames(Areas selected)=>new[]{Areas.Branding,Areas.Flows,Areas.Authentication}
        .Where(area=>selected.HasFlag(area)).Select(area=>area.ToString().ToLowerInvariant()).ToArray();

    async Task<string> ReadSnapshot(string kind,string path,CancellationToken ct)
    {
        if (kind is not ("asset" or "probe"))
        {
            try { return (await GroupRead(path,ct)).GetRawText(); }
            catch (GraphError e) when (kind=="default" && e.Status==404) { return "null"; }
        }
        for (int attempt=0;;attempt++)
        {
            using var req=new HttpRequestMessage(HttpMethod.Get,"https://graph.microsoft.com/v1.0/"+path);
            req.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await token(ct));
            using var response=await http.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,ct);
            var code=(int)response.StatusCode;
            if (kind=="probe" && code==404) return "";
            if (code==200)
            {
                await response.Content.LoadIntoBufferAsync(8*1024*1024,ct);
                return Convert.ToBase64String(await response.Content.ReadAsByteArrayAsync(ct));
            }
            if (attempt>=4 || code is not (408 or 429 or >=500))
                throw new InvalidDataException($"Could not download {path.Split('/')[^1]} (HTTP {code}). No partial snapshot was saved.");
            var retry=response.Headers.RetryAfter;
            var wait=retry?.Delta ?? (retry?.Date-DateTimeOffset.UtcNow) ?? TimeSpan.Zero;
            await Task.Delay(wait>TimeSpan.Zero ? wait : TimeSpan.FromSeconds(1<<attempt),ct);
        }
    }

    async Task ApplySnapshot(ConfigPlan plan,CancellationToken ct)
    {
        foreach (var row in plan.Rows.Where(r=>r.Writable))
        {
            if (ct.IsCancellationRequested) break;
            var op=row.Operation!;
            using var request=new HttpRequestMessage(new HttpMethod(op.Method!),"https://graph.microsoft.com/v1.0/"+op.Path);
            request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await token(ct));
            if (op.Path==BrandPath) request.Headers.TryAddWithoutValidation("Accept-Language","0");
            if (op.Method=="PUT")
            {
                request.Content=new ByteArrayContent(Convert.FromBase64String(op.Payload!));
                request.Content.Headers.ContentType=new MediaTypeHeaderValue(op.MediaType!);
            }
            else request.Content=new StringContent(op.Payload!,Encoding.UTF8,"application/json");
            try
            {
                // Stop is checked between writes. Let a submitted write report its result.
                using var response=await http.SendAsync(request,CancellationToken.None);
                var code=(int)response.StatusCode;
                if (code!=(op.Method=="POST" && op.Action!="Add attribute" ? 201 : 204))
                {
                    row.Result=code is >=400 and <500 and not 408 ? $"Failed {code}" : "Unknown";
                    break;
                }
                row.Result="Applied";
            }
            catch (Exception) { row.Result="Unknown"; break; }
        }
    }
}
