using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Eeid;

internal sealed record ThemeLink(string Id,string Name);

// Gives an app its own theme, changes it or takes it away. An app has one theme at most, so the old link goes first.
internal sealed record ThemeMove(Guid Tenant,Guid Client,string App,ThemeLink? From,ThemeLink? To,string Fallback)
{
    internal string Title=>To==null?"Remove this app’s theme?":From==null?"Assign this theme?":"Change this app’s theme?";
    internal string Action=>To==null?"Remove theme":From==null?"Assign theme":"Change theme";
    internal string Preview=>$"{App}\nClient ID   {Client}\n\n{From?.Name??Fallback}   →   {To?.Name??Fallback}\n"+
        "Only the look of the sign-in pages changes. Who can sign in, and how, stays the same."+
        (From!=null && To!=null?"\nThe app has no theme of its own for a moment. If the new one fails, the old one is restored.":"");
}

// Entra keeps one record per theme, with the apps that use it.
internal sealed record ThemeUse(string Id,string Theme,Guid[] Apps);

public sealed partial class Graph
{
    // Entra's own pages use these addresses. Microsoft hasn't documented them for themes yet, so every caller also points to Entra.
    const string ListenerRoot="identity/authenticationEventListeners",ThemeEvent="onPageRenderStartListener",
        AppCondition="#microsoft.graph.authenticationConditionApplication";
    static string ThemeApps(string listener)=>$"{ListenerRoot}/{Uri.EscapeDataString(listener)}/conditions/applications/includeApplications";

    internal async Task<List<ThemeUse>> ReadThemeUses(CancellationToken ct)
    {
        List<ThemeUse> uses=[];
        await foreach(var entry in Pages($"{ListenerRoot}?$filter={Uri.EscapeDataString($"isOf('microsoft.graph.{ThemeEvent}')")}",ct,true))
        {
            var node=JsonNode.Parse(entry.GetRawText())!;
            string id=Id(node),theme=Text((node["handler"] as JsonObject)?["brandingTheme"] is JsonObject brand?brand["id"]:null);
            if(id!="" && theme!="")uses.Add(new(id,theme,[..AppIds(node).Select(a=>Guid.TryParse(a,out var app)?app:default).Where(a=>a!=default).Distinct()]));
        }
        return uses;
    }

    static bool SameTheme(string? a,string? b)=>string.Equals(a,b,StringComparison.OrdinalIgnoreCase);

    // The old link is already gone here, so finish or restore even if the user presses Stop.
    // A new theme, or a removed link, can take a while to show on every Graph server.
    async Task LinkTheme(ThemeLink theme,Guid client,bool restoring=false)
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                var use=(await ReadThemeUses(CancellationToken.None)).FirstOrDefault(u=>SameTheme(u.Theme,theme.Id));
                // An earlier try may have landed even though its answer was lost.
                if(use?.Apps.Contains(client)==true)return;
                var app=new Dictionary<string,object>{["@odata.type"]=AppCondition,["appId"]=client.ToString()};
                if(use!=null)await Send(ThemeApps(use.Id),CancellationToken.None,app,HttpMethod.Post,true);
                else await Send(ListenerRoot,CancellationToken.None,new Dictionary<string,object>{
                    ["@odata.type"]="#microsoft.graph."+ThemeEvent,["priority"]=500,
                    ["handler"]=new Dictionary<string,object>{["@odata.type"]="#microsoft.graph.onPageRenderStartBrandingOverrideHandler",["brandingTheme"]=new{id=theme.Id,name=theme.Name}},
                    ["conditions"]=new{applications=new{includeAllApplications=false,includeApplications=new[]{app}}}},HttpMethod.Post,true);
                return;
            }
            catch(Exception e) when(e is GraphError or HttpRequestException or JsonException or TaskCanceledException)
            {
                bool retry=e is GraphError{Status:400 or 404 or 408 or 409 or 429 or >=500} or HttpRequestException or TaskCanceledException;
                if(!retry || attempt>=(restoring?5:4))throw;
                await Task.Delay(e is GraphError{Wait:{} wait} && wait>TimeSpan.Zero?wait:LinkWait*(attempt+1));
            }
        }
    }

    internal async Task MoveTheme(ThemeMove move,CancellationToken ct)
    {
        if(move.Tenant!=expected || move.Client==Guid.Empty || move.Client==ConnectedClient)
            throw new InvalidDataException("Tenant or app changed. Refresh and review again.");
        if(SameTheme(move.From?.Id,move.To?.Id))throw new InvalidDataException("The app already uses this theme.");
        if(authorize!=null)await authorize(["Organization.Read.All","OrganizationalBranding.Read.All","EventListener.ReadWrite.All"],ct);
        await VerifyTenant(ct);
        if(move.To!=null && !(await ListThemes(ct)).Select(t=>JsonNode.Parse(t.GetRawText())!).Any(t=>SameTheme(Id(t),move.To.Id) && Text(t["name"])==move.To.Name))
            throw new InvalidDataException("The theme was renamed or removed. Refresh and review again.");
        var current=(await ReadThemeUses(ct)).Where(u=>u.Apps.Contains(move.Client)).ToArray();
        if(current.Length>1 || !SameTheme(current.FirstOrDefault()?.Theme,move.From?.Id))
            throw new InvalidDataException("The app’s theme changed after you opened this. Refresh and review again. No changes made.");
        ct.ThrowIfCancellationRequested();
        if(current.Length==1)await Send(ThemeApps(current[0].Id)+"/"+move.Client,ct,method:HttpMethod.Delete,beta:true);
        if(move.To==null)return;
        try{await LinkTheme(move.To,move.Client);}
        catch(Exception failure)
        {
            string reason=failure is GraphError e?$" (HTTP {e.Status})":"";
            if(move.From==null)throw new InvalidDataException($"Entra did not accept the theme{reason}. Assign it in Entra under Custom branding.");
            try{await LinkTheme(move.From,move.Client,true);}
            catch(Exception){throw new InvalidDataException($"The app has no theme of its own now. The new theme failed{reason} and {move.From.Name} could not be restored. Assign one in Entra under Custom branding.");}
            throw new InvalidDataException($"Entra did not accept the new theme{reason}. {move.From.Name} was restored.");
        }
    }
}
