using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Eeid;

internal static class SignInDesign
{
    internal const string Modern="Modern UX",Legacy="Legacy UX",Unverified="UX not verified",Field="UX design",Preview="Modernized UX";

    // Tags the design, not the tenant. Settings introduced with the preview mark a theme as modern.
    internal static bool IsModern(JsonNode localization)=>localization is JsonObject settings && settings.Any(p=>
        p.Key.StartsWith("designTokens",StringComparison.OrdinalIgnoreCase) && p.Value is JsonValue value && value.ToString()!="" ||
        p.Key.StartsWith("designTokens@",StringComparison.OrdinalIgnoreCase));
}

// The modern template. Settings follow Microsoft's published design token names.
internal sealed partial record ModernTheme(BrandKit Kit,BrandImages? Images=null)
{
    internal SignInStyle Look {get;}=SignInStyle.All.First(s=>s.Key==Kit.Style);
    BrandLogo? Mark=>Images?.Logo;
    // Words sit on the side panel only when we draw it. Photos always get the centered card.
    internal bool SidePanel=>Look.Panel && Images?.Background==null && Images?.BackgroundDark==null;
    internal bool Night=>Look.Night;
    internal static readonly ModernTheme Sample=new(BrandKit.Harbor);
    internal const string LightCard="#FFFFFF";

    // White text sits on buttons and the panel, so both have an upper brightness limit.
    const double ButtonLimit=.17,StartLimit=.06,EndLimit=.12,PageFloor=.8,TextLimit=.06;
    internal string[] LightRamp {get;}=Ramp(Kit.Button,Math.Clamp(Shade.Lum(Kit.Button),.015,ButtonLimit),.72);
    internal string[] DarkRamp {get;}=Ramp(Kit.Button,Math.Clamp(Shade.Lum(Kit.Button)*1.1,.11,.165),.8);
    internal string PanelStart {get;}=Shade.AtMost(Kit.PanelStart,StartLimit);
    internal string PanelEnd {get;}=Shade.AtMost(Kit.PanelEnd,EndLimit);
    internal string PanelMid=>Shade.Mix(PanelStart,PanelEnd,.5);
    internal string PageColor=>SidePanel?PanelMid:Night?DarkPage:LightPage;
    internal string PanelText=>Shade.Mix("#FFFFFF",PanelMid,.14);
    internal string LightPage {get;}=Shade.Lum(Kit.Page)>=PageFloor?Kit.Page:Shade.At(Kit.Page,.9);
    internal string LightText {get;}=Shade.AtMost(Kit.Text,TextLimit);
    internal string LightMuted=>Shade.At(LightText,.105,.35);
    internal string LightBorder=>Shade.At(LightText,.27,.25);
    internal string DarkPage=>Shade.At(PanelStart,.0075,.45);
    internal string DarkCard=>Shade.At(PanelStart,.021,.3);
    internal string DarkText=>"#F3F7F8";
    internal string DarkMuted=>Shade.At(PanelStart,.54,.2);
    internal string DarkBorder=>Shade.At(PanelStart,.26,.2);
    internal int CardRadius=>Kit.Corners switch{"square"=>0,"soft"=>8,_=>14};
    internal int ControlRadius=>Kit.Corners switch{"square"=>0,"soft"=>4,_=>8};

    internal Swatch[] Swatches=>[new("Buttons",LightRamp[7]),new("Panel start",PanelStart),new("Panel end",PanelEnd),new("Page",LightPage),new("Text",LightText)];
    internal string[] Adjusted=>[
        ..Shade.Lum(Kit.Button)>ButtonLimit?new[]{$"Darkened the button color from {Kit.Button} to {LightRamp[7]} so white text stays readable."}:[],
        ..SidePanel && (PanelStart!=Kit.PanelStart || PanelEnd!=Kit.PanelEnd)?new[]{"Darkened the panel so white text stays readable."}:[],
        ..LightPage!=Kit.Page?new[]{"Lightened the page color behind the sign-in box."}:[],
        ..LightText!=Kit.Text?new[]{"Darkened the text color."}:[]];

    // All 16 stops are required. Buttons use 80/70/40 in light mode and 70/80/40 in dark mode. Links use 70 and 100.
    static string[] Ramp(string brand,double button,double hover)
    {
        double[] below=[.03,.07,.13,.21,.32,.46,hover],above=[.09,.27,.39,.51,.63,.76,.88,.96];
        return [..below.Select(f=>Shade.At(brand,button*f)),Math.Abs(Shade.Lum(brand)-button)<1e-9?brand:Shade.At(brand,button),
            ..above.Select(f=>Shade.At(brand,button+(.97-button)*f))];
    }

    // Only settings that differ from Microsoft's defaults, so later accessibility fixes still reach customers.
    // Button and link colors come from the ramp, which also covers hover and pressed states.
    internal string Tokens()
    {
        string card=CardRadius+"px",control=ControlRadius+"px";
        object Mode(string fill,string[] ramp,string surface,string text,string muted,string stroke)=>new{
            themeColorRamp=ramp.Select((color,i)=>((i+1)*10,color)).ToDictionary(p=>p.Item1.ToString(),p=>p.color),
            colorStyles=new{colorNeutralBackground1=surface,colorNeutralForeground1=text,colorNeutralStroke1=stroke},
            typographyStyles=new{fontFamilyBase="'Segoe UI', system-ui, sans-serif"},
            borderStyles=new{borderRadiusMedium=control},
            backgroundStyles=new{opacity=1,fillColor=fill},
            signInContainerStyles=new{backgroundColor=surface,borderRadius=card,padding="40px",width="440px",maxWidth="440px",minWidth="0",logoPosition="center",logoSize="36px"},
            titleStyles=new{textAlign="center",color=text},
            inputStyles=new{borderRadius=control,floatingPlaceholderColor=muted,floatingPlaceholderBackgroundColor=surface},
            primaryButtonStyles=new{borderRadius=control,width="100%"},
            secondaryButtonStyles=new{borderRadius=control,width="100%",backgroundColor=surface,borderColor=stroke,color=text},
            footerStyles=new{backgroundColor=PanelStart,color=PanelText,textAlign="center"},
            tileStyles=new{mainTextColor=text,secondaryTextColor=muted}
        };
        var dark=Mode(SidePanel?PanelMid:DarkPage,DarkRamp,DarkCard,DarkText,DarkMuted,DarkBorder);
        return JsonSerializer.Serialize(new{lightTheme=Night?dark:Mode(PageColor,LightRamp,LightCard,LightText,LightMuted,LightBorder),darkTheme=dark},Plain);
    }
    static readonly JsonSerializerOptions Plain=new(){WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};

    internal object Settings(BrandDetails details)
    {
        object Link(string url,string text)=>url==""?new{isHidden=true}:new{customText=text,customUrl=url,isHidden=false};
        return new{pageBackgroundColor=PageColor,usernameHintText=Kit.Hint,
            signInPageText=Kit.Help+(details.Help==""?"":" Need help? "+details.Help),
            loginPageLayoutConfiguration=new{layoutTemplateType="default",isHeaderShown=false,isFooterShown=details.Privacy!="" || details.Terms!=""},
            privacyAndCookies=Link(details.Privacy,"Privacy"),termsOfUse=Link(details.Terms,"Terms of use")};
    }

    internal ThemeField[] Preview(BrandDetails details)=>[
        new("Organization","—",details.Organization),
        new("Style","—",Look.Name),
        new("Sign-in box","—",(Night?"Always dark":"Light and dark modes")+"  ·  button color "+LightRamp[7]),
        new("Images","—",(Images?.Background==null && Images?.BackgroundDark==null?StyleArt.Photo(Kit.Style,false)==null?"Background in your colors":Look.Name+" background":"Your background")+"  ·  "+(Mark==null?"Lock icon":"Your logo")),
        new("Sign-in text","—",Kit.Hint+"  ·  "+Kit.Help),
        new("Links","—",string.Join("  ·  ",new[]{("Help",details.Help),("Privacy",details.Privacy),("Terms",details.Terms)}.Where(l=>l.Item2!="").Select(l=>l.Item1).DefaultIfEmpty("None"))),
        new("Full page","—","Uploaded by you in Entra. Needs a custom domain.")];
}

internal sealed record FlowLink(Guid Id,string Name);

// Moves one app between user flows. Entra allows one flow per app, so the old link goes first.
internal sealed record FlowMove(Guid Tenant,Guid Client,string App,FlowLink? From,FlowLink? To)
{
    internal string Title=>To==null?"Remove this app from its user flow?":From==null?"Assign a user flow?":"Switch the user flow?";
    internal string Preview=>$"{App}\nClient ID   {Client}\n\n{From?.Name??"No user flow"}   →   {To?.Name??"No user flow"}\n"+
        (To==null?"Customers may be unable to sign up or sign in through this app.":
         From==null?"Customers will use this flow when they sign in to the app.":
         "The app has no flow for a moment while it moves. If the new link fails, the app restores the old one.");
}

public sealed partial class Graph
{
    const string FlowRoot="identity/authenticationEventsFlows";
    static string LinksOf(Guid flow)=>$"{FlowRoot}/{flow}/conditions/applications/includeApplications";
    internal TimeSpan LinkWait {get;set;}=TimeSpan.FromSeconds(2);

    // Graph hides the setting for the modernized UX, and refuses to change it, without the second one. Entra's own pages have it.
    // It lets the app do whatever the signed-in person can do, so it is only asked for by the switch and the tick in a reset.
    internal const string AsUser="Directory.AccessAsUser.All";
    internal static readonly string[] ModernWrites=["Organization.ReadWrite.All",AsUser];
    internal async Task AllowModernUx(CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All",..ModernWrites],ct);
        await VerifyTenant(ct);
    }

    // The same setting the Entra admin center uses. It is missing from the public Graph schema, so a null answer is expected some day.
    internal async Task<bool?> ReadModernUx(CancellationToken ct)
    {
        JsonElement data;
        try{data=await GroupRead($"organization/{expected}?$select=isFluentBrandingEnabled",ct,true);}
        // Without the broad permission Graph answers 404, even when the preview is on. The tenant itself was already checked.
        catch(GraphError e) when(e.Status==404){return null;}
        return data.ValueKind==JsonValueKind.Object && data.TryGetProperty("isFluentBrandingEnabled",out var state)?
            state.ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>null}:null;
    }

    internal async Task SetModernUx(bool on,CancellationToken ct)
    {
        await AllowModernUx(ct);
        if(await ReadModernUx(ct) is not bool current)
            throw new InvalidDataException("Graph did not return the preview setting. Change it in Entra instead. No changes made.");
        if(current==on)return;
        ct.ThrowIfCancellationRequested();
        await Send($"organization/{expected}",ct,new{isFluentBrandingEnabled=on},HttpMethod.Patch,true);
        for(int check=0;check<4;check++)
        {
            if(check>0)await Task.Delay(LinkWait);
            if(await ReadModernUx(CancellationToken.None)==on)return;
        }
        throw new InvalidDataException("Graph accepted the change but still shows the old setting. Wait a minute, then refresh.");
    }

    async Task<string> ThemeDesign(string theme,CancellationToken ct)
    {
        string root=$"{BrandPath}/themes/{theme}/localizations";
        try
        {
            List<string> locales=[];
            await foreach(var entry in Pages(root,ct,true))
            {
                var node=JsonNode.Parse(entry.GetRawText())!;
                if(SignInDesign.IsModern(node))return SignInDesign.Modern;
                if(Text(node["locale"]) is {Length:>0} locale)locales.Add(locale);
            }
            foreach(var locale in locales)
                try
                {
                    var tokens=await GroupRead($"{root}/{Uri.EscapeDataString(locale)}/designTokens",ct,true);
                    if(tokens.ValueKind==JsonValueKind.Object && tokens.EnumerateObject().Any())return SignInDesign.Modern;
                }
                catch(GraphError e) when(e.Status is 400 or 404){}
                catch(JsonException){} // An empty stream has no styling.
            return SignInDesign.Legacy;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){return SignInDesign.Unverified;}
    }

    async Task<List<FlowLink>> CustomerFlows(CancellationToken ct)
    {
        List<FlowLink> flows=[];
        await foreach(var flow in Pages(FlowRoot,ct))
            if(flow.TryGetProperty("@odata.type",out var type) && type.GetString()==Archive.Snapshot.FlowType)
                flows.Add(new(flow.GetProperty("id").GetGuid(),flow.GetProperty("displayName").GetString()??""));
        return flows;
    }

    async Task<bool> Linked(Guid flow,Guid client,CancellationToken ct)
    {
        await foreach(var app in Pages(LinksOf(flow),ct))
            if(Guid.TryParse(app.GetProperty("appId").GetString(),out var id) && id==client)return true;
        return false;
    }

    async Task Link(Guid flow,Guid client,bool restoring=false)
    {
        // The first link is already gone here, so finish or restore even if the user presses Stop.
        for(int attempt=0;;attempt++)
        {
            try
            {
                await Send(LinksOf(flow),CancellationToken.None,new Dictionary<string,object>{
                    ["@odata.type"]="#microsoft.graph.authenticationConditionApplication",["appId"]=client.ToString()},HttpMethod.Post);
                return;
            }
            catch(Exception e) when(e is GraphError or HttpRequestException or JsonException or TaskCanceledException)
            {
                // The write may have landed even though the answer was lost.
                bool present=false;
                try{present=await Linked(flow,client,CancellationToken.None);}catch(Exception){}
                if(present)return;
                bool retry=e is GraphError{Status:400 or 404 or 408 or 409 or 429 or >=500} or HttpRequestException;
                if(!retry || attempt>=(restoring?4:3))throw;
                await Task.Delay(e is GraphError{Wait:{} wait} && wait>TimeSpan.Zero?wait:LinkWait*(attempt+1));
            }
        }
    }

    internal async Task MoveFlow(FlowMove move,CancellationToken ct)
    {
        if(move.Tenant!=expected || move.Client==Guid.Empty || move.Client==ConnectedClient)
            throw new InvalidDataException("Tenant or app changed. Refresh and review again.");
        if(move.From?.Id==move.To?.Id)throw new InvalidDataException("The app already uses this flow.");
        if(authorize!=null)await authorize(["Organization.Read.All","EventListener.ReadWrite.All"],ct);
        await VerifyTenant(ct);
        var flows=await CustomerFlows(ct);
        if(move.To!=null && !flows.Contains(move.To))throw new InvalidDataException("The selected flow was renamed or removed. Refresh and review again.");
        List<FlowLink> current=[];
        foreach(var flow in flows)if(await Linked(flow.Id,move.Client,ct))current.Add(flow);
        if(current.Count>1 || current.FirstOrDefault()?.Id!=move.From?.Id)
            throw new InvalidDataException("The app's user flow changed after you opened this. Refresh and review again. No changes made.");
        ct.ThrowIfCancellationRequested();
        if(move.From!=null)await Send(LinksOf(move.From.Id)+"/"+move.Client,ct,method:HttpMethod.Delete);
        if(move.To==null)return;
        try{await Link(move.To.Id,move.Client);}
        catch(Exception failure)
        {
            string reason=failure is GraphError e?$" (HTTP {e.Status})":"";
            if(move.From==null)throw new InvalidDataException($"Entra did not accept the new link{reason}. Check the app and flow in Entra.");
            try{await Link(move.From.Id,move.Client,true);}
            catch(Exception){throw new InvalidDataException($"The app has no user flow now. The new link failed{reason} and {move.From.Name} could not be restored. Add the app to a flow in Entra.");}
            throw new InvalidDataException($"Entra did not accept the new link{reason}. {move.From.Name} was restored.");
        }
    }

    // Returns the parts Graph did not accept. The theme exists even when some are missing.
    internal async Task<string[]> CreateModernTheme(ModernTheme design,BrandDetails details,ThemeTarget app,CancellationToken ct)
    {
        if(details.Issue() is {Length:>0} issue)throw new InvalidDataException(issue);
        List<(string property,string label,string type,byte[] data)> files=[
            ("backgroundImage","background","image/jpeg",design.Background(false)),
            ("bannerLogo","banner logo","image/png",design.Banner(false,1)),
            ("squareLogo","square logo","image/png",design.Square()),
            ("backgroundImageDark","dark background","image/jpeg",design.Background(true)),
            ("bannerLogoDark","dark banner logo","image/png",design.Banner(true,1)),
            ("squareLogoDark","dark square logo","image/png",design.Square()),
            ("designTokens","styling","application/json",Encoding.UTF8.GetBytes(design.Tokens()))];
        // File names match what Entra's own pages send. Graph's reference doesn't list all of them yet.
        if(design.Night)files.Add(("fluentConfig","always-dark setting","application/json",Encoding.UTF8.GetBytes("{\"themeLock\":\"Dark\"}")));
        await BrandingAccess(ct);
        var started=await CheckThemeTarget(app,ct);
        ct.ThrowIfCancellationRequested();
        var key=started??await NewTheme(app,ct);
        string root=$"{BrandPath}/themes/{key}/localizations";
        await AddSettings(key,design.Settings(details));
        List<string> missing=[];
        foreach(var file in files)
        {
            try
            {
                await WhenVisible(async ()=>{
                    using var request=new HttpRequestMessage(HttpMethod.Put,$"https://graph.microsoft.com/beta/{root}/{Everyone}/{file.property}");
                    request.Headers.Authorization=new AuthenticationHeaderValue("Bearer",await token(CancellationToken.None));
                    request.Headers.TryAddWithoutValidation("Accept-Language",Everyone);
                    request.Content=new ByteArrayContent(file.data);
                    request.Content.Headers.ContentType=new MediaTypeHeaderValue(file.type);
                    using var response=await http.SendAsync(request,CancellationToken.None);
                    return response.IsSuccessStatusCode?true:throw await Refusal(request,response,CancellationToken.None);
                });
            }
            catch(GraphError e){missing.Add($"{file.label} (HTTP {e.Status}{e.Reason})");}
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException){missing.Add(file.label+" (no confirmed response)");}
        }
        return [..missing];
    }
}
