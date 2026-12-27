using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

public sealed partial class Graph
{
    internal async Task GroupAccess(GroupRequest request, bool apply, CancellationToken ct)
    {
        var tool = ScriptExport.For(request.Mode);
        var scopes = new List<string>{"Organization.Read.All"};
        scopes.AddRange(tool.ReadScopes);
        if (apply) scopes.Add(tool.WriteScope!);
        var extensions=request.Conditions.Select(c=>c.Field).Where(f=>f.Extension).Distinct().ToArray();
        if (extensions.Length>0) scopes.Add("Application.Read.All");
        if (request.UsesMfa) scopes.Add(MfaScope);
        if (authorize != null) await authorize(scopes.ToArray(), ct);
        await VerifyTenant(ct);
        if (extensions.Length>0)
            await VerifyExtensions(new UpdateMap(0,true,extensions), ct);
    }

    internal async Task<JsonElement> GroupRead(string path, CancellationToken ct,bool beta=false)
    {
        for (int retry = 0; ; retry++)
        {
            try { return await Send(path, ct,beta:beta); }
            catch (GraphError e) when (retry < 4 && e.Status is 429 or 408 or >= 500)
            {
                await Task.Delay(e.Wait is { TotalSeconds: > 0 } wait ? wait : TimeSpan.FromSeconds(1 << retry), ct);
            }
        }
    }

    internal async IAsyncEnumerable<JsonElement> Pages(string path,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct,bool beta=false)
    {
        string root = beta ? "https://graph.microsoft.com/beta/" : "https://graph.microsoft.com/v1.0/";
        var endpoint = path.Split('?')[0];
        var visited = new HashSet<string>();
        while (visited.Add(path))
        {
            var page = await GroupRead(path, ct,beta);
            foreach (var item in page.GetProperty("value").EnumerateArray())
            {
                ct.ThrowIfCancellationRequested();
                yield return item;
            }
            if (!page.TryGetProperty("@odata.nextLink", out var next)) yield break;
            var link = next.GetString();
            if (link == null || !link.StartsWith(root + endpoint + "?", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected next page. No changes sent.");
            path = link[root.Length..];
        }
        throw new InvalidDataException("Repeated directory page. No changes sent.");
    }

    internal async Task<Guid> CreateSecurityGroup(GroupSpec request, CancellationToken ct)
    {
        var group = await Send("groups", ct, new {
            displayName=request.Name, mailNickname=request.Alias, groupTypes=Array.Empty<string>(),
            mailEnabled=false, securityEnabled=true
        });
        return group.GetProperty("id").GetGuid();
    }

    internal async Task ChangeMember(Guid group, Guid user, bool remove, CancellationToken ct)
    {
        // Only the membership reference can be deleted. Never send DELETE to a user resource.
        var result = remove
            ? await Send($"groups/{group}/members/{user}/$ref", ct, method:HttpMethod.Delete)
            : await Send($"groups/{group}/members/$ref", ct,
                new Dictionary<string,string>{{"@odata.id",$"https://graph.microsoft.com/v1.0/directoryObjects/{user}"}}, HttpMethod.Post);
        if (result.ValueKind != JsonValueKind.Undefined) throw new InvalidDataException();
    }
}
