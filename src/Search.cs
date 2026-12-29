using System.Text.Json;

namespace Eeid;

// Fixed says why the members can't be changed here.
internal sealed record GroupMatch(Guid Id,string Name,string About,string? Fixed);

public sealed partial class Graph
{
    // Reads with its own token, so a search never changes what a running task may do, and never opens a sign-in.
    internal Task<(PersonMatch[] Found,bool More)> QuickPeople(string text,CancellationToken ct)=>Reader("User.Read.All").LookForPeople(text,ct);

    internal Task<(GroupMatch[] Found,bool More)> QuickGroups(string text,CancellationToken ct)=>Reader("GroupMember.Read.All").LookForGroups(text,ct);

    // An object ID, the start of a name, or a word in it.
    async Task<(GroupMatch[] Found,bool More)> LookForGroups(string text,CancellationToken ct)
    {
        const int most=24;
        string select="$select="+Groups.TargetFields;
        if(Guid.TryParse(text,out var id))
        {
            try{return id==Guid.Empty?([],false):([About(await Send($"groups/{id}?{select}",ct))],false);}
            catch(GraphError e) when(e.Status==404){return([],false);}
        }
        List<string> queries=["$filter="+Uri.EscapeDataString($"startswith(displayName,'{Quoted(text)}')")+$"&$top={most+1}"];
        string word=string.Concat(text.Where(c=>c is not ('"' or '\\')));
        if(word!="")queries.Add("$search="+Uri.EscapeDataString($"\"displayName:{word}\"")+$"&$count=true&$top={most+1}");
        Dictionary<Guid,GroupMatch> found=[];
        bool more=false;
        foreach(var query in queries)
        {
            JsonElement page;
            try{page=await Send($"groups?{select}&{query}",ct);}
            catch(GraphError e) when(e.Status==400 && query.StartsWith("$search")){continue;}
            more|=page.TryGetProperty("@odata.nextLink",out _);
            foreach(var group in page.GetProperty("value").EnumerateArray())
            {
                var match=About(group);
                found.TryAdd(match.Id,match);
            }
        }
        return(found.Values.OrderBy(g=>g.Name,StringComparer.CurrentCultureIgnoreCase).Take(most).ToArray(),more || found.Count>most);
    }

    static GroupMatch About(JsonElement group)
    {
        bool rule=group.TryGetProperty("groupTypes",out var types) && types.ValueKind==JsonValueKind.Array && types.EnumerateArray().Any(t=>t.GetString()=="DynamicMembership");
        var id=group.GetProperty("id").GetGuid();
        string name=Property(group,"displayName")??id.ToString();
        return new(id,name,rule?"Dynamic group":Property(group,"description")??"",rule?"A rule decides who is in it":WhyFixed(group,"#microsoft.graph.group"));
    }

    // The groups that decide who may use this app.
    internal static bool OperatorGroup(string name)=>name.StartsWith("EEID Tools - ",StringComparison.OrdinalIgnoreCase) && name.EndsWith(" Operators",StringComparison.OrdinalIgnoreCase);
}
