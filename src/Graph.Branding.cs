using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

internal sealed record ThemeTarget(string Name,Guid Client,Guid ObjectId)
{
    public string Label=>$"{Name}   ·   {Client}";
    public string ThemeName=>$"EEID modern - {Name[..Math.Min(64,Name.Length)]} - {Client.ToString()[..8]}";
}

internal sealed record ThemeField(string Name,string Current,string Desired);

public sealed partial class Graph
{
    async Task BrandingAccess(CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","OrganizationalBranding.ReadWrite.All","Application.Read.All"],ct);
        await VerifyTenant(ct);
    }

    // Returns an unfinished theme from an earlier attempt, so trying again continues instead of stopping on its name.
    async Task<Guid?> CheckThemeTarget(ThemeTarget app,CancellationToken ct)
    {
        JsonElement application;
        try{application=await GroupRead($"applications/{app.ObjectId}?$select=id,appId,displayName",ct);}
        catch(GraphError e) when(e.Status==404){throw new InvalidDataException("Graph can't find the selected app (HTTP 404). Refresh Applications and choose it again.");}
        if(application.GetProperty("id").GetGuid()!=app.ObjectId || application.GetProperty("appId").GetGuid()!=app.Client ||
            application.GetProperty("displayName").GetString()!=app.Name)
            throw new InvalidDataException("The selected app changed. Refresh Applications before continuing.");
        int count=0;
        foreach(var theme in await ListThemes(ct))
        {
            if(string.Equals(theme.GetProperty("name").GetString(),app.ThemeName,StringComparison.OrdinalIgnoreCase))
            {
                if(!(theme.TryGetProperty("isDefaultTheme",out var flag) && flag.ValueKind==JsonValueKind.True) &&
                    theme.TryGetProperty("id",out var id) && id.TryGetGuid(out var key) && key!=Guid.Empty && !await HasLanguage(key,ct))return key;
                throw new InvalidDataException("This theme name already exists. Inspect the existing theme and its assignments in Entra.");
            }
            count++;
        }
        if(count>=5) throw new InvalidDataException("This tenant has five themes. Review existing themes in Entra before adding another.");
        return null;
    }

    // A tenant without themes may answer 404 instead of an empty list. Creating one then reports its own error.
    internal async Task<List<JsonElement>> ListThemes(CancellationToken ct)
    {
        List<JsonElement> themes=[];
        try{await foreach(var theme in Pages(BrandPath+"/themes",ct,true))themes.Add(theme);}
        catch(GraphError e) when(e.Status==404 && themes.Count==0){}
        return themes;
    }

    async Task<bool> HasLanguage(Guid theme,CancellationToken ct)
    {
        try
        {
            await foreach(var _ in Pages($"{BrandPath}/themes/{theme}/localizations",ct,true))return true;
            return false;
        }
        catch(GraphError e) when(e.Status==404){return false;}
    }

    // A new theme can take a while to appear on every Graph server. Until then, requests under it return 404.
    internal TimeSpan ThemeWait {get;set;}=TimeSpan.FromSeconds(3);
    async Task<T> WhenVisible<T>(Func<Task<T>> request)
    {
        for(int attempt=1;;attempt++)
        {
            try{return await request();}
            catch(GraphError e) when(e.Status==404 && attempt<6){await Task.Delay(ThemeWait*attempt);}
        }
    }

    // Entra keeps a theme's settings for every browser language under locale 0. Its own pages edit the same place.
    const string Everyone="0";
    async Task AddSettings(Guid theme,object settings)
    {
        JsonElement result;
        try{result=await WhenVisible(()=>Send($"{BrandPath}/themes/{theme}/localizations",CancellationToken.None,settings,HttpMethod.Post,true,Everyone));}
        catch(GraphError e) when(e.Status==404)
            {throw new InvalidDataException("The theme was created, but Graph can't find it yet to add its settings (HTTP 404). Wait a few minutes, then try again. The app will continue with the same theme. Graph's answer: "+e.Detail);}
        if(result.ValueKind==JsonValueKind.Object && result.TryGetProperty("locale",out var locale) && locale.GetString() is {Length:>0} found && found!=Everyone)
            throw new InvalidDataException("Check the new theme's settings in Entra before assigning it.");
    }

    async Task<Guid> NewTheme(ThemeTarget app,CancellationToken ct)
    {
        JsonElement theme;
        // Send the name only, as Entra does. Graph answers 404 "Resource '' does not exist" when isDefaultTheme is included,
        // although its published example has it. Without it, the theme is not the default.
        try{theme=await Send(BrandPath+"/themes",ct,new{name=app.ThemeName},HttpMethod.Post,true);}
        catch(GraphError e) when(e.Status==404){throw new InvalidDataException($"Graph refused to create the theme itself (HTTP 404). Create it in Entra with the saved template files. Graph's answer: {e.Detail}");}
        if(theme.TryGetProperty("isDefaultTheme",out var flag) && flag.ValueKind==JsonValueKind.True ||
            !theme.TryGetProperty("id",out var id) || !id.TryGetGuid(out var key) || key==Guid.Empty ||
            theme.GetProperty("name").GetString()!=app.ThemeName)
            throw new InvalidDataException("Could not verify the new theme is non-default. Check its scope in Entra before continuing.");
        return key;
    }
}
