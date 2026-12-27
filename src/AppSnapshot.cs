using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Eeid;

// One app to read on its own. The two optional parts need more permissions than the rest.
internal sealed record AppChoice(string Id,string Name,bool Mfa,bool Consent);

// What a snapshot knows about an app beyond the inventory. A part that couldn't be read says why, and is never treated as empty.
internal sealed class AppExtra
{
    internal readonly Dictionary<string,string> Settings=[],Unread=[];
}

public sealed partial class Graph
{
    internal async Task<JsonArray> ReadApps(AppChoice? only,CancellationToken ct)
    {
        var found=await Discover(_=>{},ct,export:true);
        if(found.Issues.ContainsKey(Apps))throw new System.IO.InvalidDataException("Could not read every app. Check Application.Read.All, or leave out Apps.");
        var all=found.In(Apps).Where(a=>!a.SystemApp).ToArray();
        var rows=only==null?all.Where(a=>!a.ToolApp).ToArray():all.Where(a=>a.Id.Equals(only.Id,StringComparison.OrdinalIgnoreCase)).ToArray();
        // The same app in another tenant has another ID.
        if(only!=null && rows.Length==0)rows=all.Where(a=>a.Name.Trim().Equals(only.Name.Trim(),StringComparison.OrdinalIgnoreCase)).ToArray();
        if(only!=null && rows.Length>1)throw new System.IO.InvalidDataException($"{rows.Length} apps are called {only.Name}, so it isn’t clear which one to use.");

        Dictionary<Guid,ApiNames?> apis=[],objects=[];
        foreach(var api in rows.SelectMany(r=>r.Parts.Permissions).Select(p=>p.Api).Distinct())
            try
            {
                var names=await ReadApi(api,client:true,ct);
                apis[api]=names;
                if(names!=null)objects[names.Object]=names;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception){} // The apps that use it say so.
        Dictionary<string,AppExtra> extras=[];
        // A few at a time keeps large tenants quick without running into Graph's limits.
        foreach(var part in rows.Chunk(5))
            foreach(var (id,extra) in await Task.WhenAll(part.Select(async row=>(row.Id,await ReadExtra(row,found,apis,objects,only!=null,ct)))))extras[id]=extra;
        if(only!=null && rows.FirstOrDefault() is {} app)await ReadOptional(only,app,extras[app.Id],objects,ct);
        return AppList.Build(rows,extras,found.Issues,only!=null);
    }

    static string Why(Exception error,string scope)=>error is GraphError{Status:401 or 403} or Microsoft.Identity.Client.MsalUiRequiredException?$"Check {scope} and your Entra role.":"Entra didn’t answer as expected. Try again.";

    async Task<AppExtra> ReadExtra(InventoryItem row,Inventory found,Dictionary<Guid,ApiNames?> apis,Dictionary<Guid,ApiNames?> objects,bool one,CancellationToken ct)
    {
        var extra=new AppExtra();
        async Task Part(string scope,string[] settings,Func<Task> read)
        {
            try{await read();}
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception ex){foreach(var name in settings){extra.Settings.Remove(name);extra.Unread[name]=Why(ex,scope);}}
        }
        Guid.TryParse(row.Fields.GetValueOrDefault("Enterprise object"),out var enterprise);
        await Part("Application.Read.All",[AppList.Groups,AppList.People],async()=>{
            HashSet<Guid> people=[];
            HashSet<string> groups=[];
            if(enterprise!=default)
            {
                Dictionary<Guid,(string Value,string Title)>? roles=null;
                await foreach(var item in Reader("Application.Read.All").Pages($"servicePrincipals/{enterprise}/appRoleAssignedTo?$select=principalId,principalDisplayName,principalType,appRoleId",ct))
                {
                    string? kind=item.GetProperty("principalType").GetString();
                    var who=item.GetProperty("principalId").GetGuid();
                    // People are only counted. Their names never leave this method.
                    if(kind=="User")people.Add(who);
                    if(kind!="Group")continue;
                    var role=item.GetProperty("appRoleId").GetGuid();
                    if(role!=Guid.Empty)roles??=(await ReadApi(enterprise,client:false,ct))?.Roles??[];
                    string name=role==Guid.Empty?"Default access":roles!.TryGetValue(role,out var known)?known.Title==""?known.Value:known.Title:role.ToString();
                    groups.Add((item.GetProperty("principalDisplayName").GetString()??who.ToString())+" · "+name);
                }
            }
            extra.Settings[AppList.Groups]=Join(groups);
            extra.Settings[AppList.People]=people.Count.ToString();
        });
        string Api(ApiNames? names,Guid id)=>names?.Name??id.ToString();
        await Part("Application.Read.All",[AppList.Asked],()=>{
            if(row.Parts.Permissions.Any(p=>!apis.ContainsKey(p.Api)))throw new InvalidOperationException();
            extra.Settings[AppList.Asked]=Join(row.Parts.Permissions.Select(p=>{
                var names=apis[p.Api];
                (string Value,string) found=("","");
                bool known=names!=null && (p.Application?names.Roles:names.Scopes).TryGetValue(p.Id,out found);
                return $"{Api(names,p.Api)} · {(known?found.Value:p.Id)} · {(p.Application?"Application":"Delegated")}";
            }));
            return Task.CompletedTask;
        });
        await Part("Application.Read.All",[AppList.Granted],async()=>{
            var grants=enterprise==default?[]:await AppGrants(enterprise,ct);
            List<string> lines=[];
            foreach(var grant in grants)
            {
                var names=await Resource(grant.Resource,objects,ct);
                lines.Add($"{Api(names,grant.Resource)} · {(names!=null && names.Roles.TryGetValue(grant.Role,out var role)?role.Value:grant.Role==Guid.Empty?"Default access":grant.Role)}");
            }
            extra.Settings[AppList.Granted]=Join(lines);
        });

        var flows=row.Related.Where(r=>r.Area==Flows).ToArray();
        void Known(string setting,string[] areas,string value)
        {
            if(areas.Select(a=>found.Issues.GetValueOrDefault(a)).FirstOrDefault(i=>i!=null) is {} issue)extra.Unread[setting]=issue+".";
            else extra.Settings[setting]=value;
        }
        Known(AppList.Methods,[Flows,Providers],Join(flows.SelectMany(f=>f.ProviderKeys).Select(key=>MethodName(key,found))));
        Known(AppList.SignUp,[Flows],Join(flows.Select(f=>f.Fields.GetValueOrDefault("Sign-up allowed")?.ToLowerInvariant()??"")));
        Known(AppList.Extensions,[Listeners,ExtensionsArea,Flows],Join(row.Related.Where(r=>r.Area is Listeners or Flows).SelectMany(r=>r.Related).Where(r=>r.Area==ExtensionsArea).Select(r=>r.Name)));
        if(one)extra.Settings[AppList.Credentials]=Join(row.Parts.Credentials.Select(c=>$"{(c.Name==""?"No name":c.Name)} · {c.Kind} · {(c.Ends is {} end?(c.Expired?"expired ":"until ")+end.UtcDateTime.ToString("yyyy-MM-dd"):"no end date")}"));
        return extra;
    }

    async Task<ApiNames?> Resource(Guid id,Dictionary<Guid,ApiNames?> objects,CancellationToken ct)
    {
        lock(objects)if(objects.TryGetValue(id,out var known))return known;
        var names=await ReadApi(id,client:false,ct);
        lock(objects)objects[id]=names;
        return names;
    }

    // These two can ask for a permission, so they run last and only when chosen.
    async Task ReadOptional(AppChoice only,InventoryItem app,AppExtra extra,Dictionary<Guid,ApiNames?> objects,CancellationToken ct)
    {
        var client=Guid.Parse(app.Id);
        if(only.Mfa)
        {
            var review=await Requirements(null,ct);
            var answer=review.For(client);
            if(answer.Answer==MfaAnswer.Unknown)extra.Unread[AppList.Mfa]=answer.Detail;
            else
            {
                var flows=app.Related.Where(r=>r.Area==Flows).ToArray();
                bool code=flows.Length>0 && flows.All(f=>f.ProviderKeys.Contains(FlowSpec.Otp) && !f.ProviderKeys.Contains(FlowSpec.Password));
                extra.Settings[AppList.Mfa]=string.Join("\n",new[]{answer.Title,answer.Detail,answer.Blocked(review.Methods,code)}.Where(t=>t is {Length:>0}));
                extra.Settings[AppList.Policies]=Join(answer.Rules.Where(r=>r.Covers!=false || r.Scope=="This app is excluded").Select(r=>$"{r.Name} · {r.State} · {r.Scope}"));
            }
        }
        if(!only.Consent)return;
        try
        {
            List<string> lines=[];
            if(Guid.TryParse(app.Fields.GetValueOrDefault("Enterprise object"),out var enterprise))
                foreach(var scope in (await DelegatedGrants(enterprise,ct)).SelectMany(g=>g.Scopes.Distinct().Select(s=>(g.Resource,Scope:s,g.Everyone))).GroupBy(g=>(g.Resource,g.Scope)))
                {
                    int people=scope.Count(s=>!s.Everyone);
                    lines.Add($"{(await Resource(scope.Key.Resource,objects,ct))?.Name??scope.Key.Resource.ToString()} · {scope.Key.Scope} · {(scope.Any(s=>s.Everyone)?"Everyone":people==1?"1 person":$"{people} people")}");
                }
            extra.Settings[AppList.Delegated]=Join(lines);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception ex){extra.Unread[AppList.Delegated]=Why(ex,"Directory.Read.All");}
    }

    internal static string MethodName(string key,Inventory? data)=>key==FlowSpec.Password?"Email with password":key==FlowSpec.Otp?"Email one-time passcode":
        data?.In(Providers).FirstOrDefault(p=>p.Id.Equals(key,StringComparison.OrdinalIgnoreCase))?.Name??key;
}

// One page about one app, for people. It is written from the snapshot, so both files always say the same.
internal static class OneAppReport
{
    // Always: an empty value is worth saying.
    static readonly (string Title,(string Setting,string Label,bool Always)[] Rows)[] Sections=[
        ("Who can sign in",[("Enabled","Sign-in",true),("Deactivated","App registration",false),("Assignment required","Assignment required",true),(AppList.Groups,"Assigned groups and roles",true),(AppList.People,"People assigned directly",true),("Audience","Accounts",false)]),
        ("Sign-in experience",[("User flows","User flow",true),(AppList.SignUp,"New customers can register",false),(AppList.Methods,"Sign-in methods",false),("Theme","Theme",true),(AppList.Mfa,"MFA",true),(AppList.Policies,"MFA policies",false),("Native authentication APIs","Native sign-in APIs",false)]),
        ("Addresses",[("Web redirects","Web",false),("SPA redirects","Single-page app",false),("Public client redirects","Mobile and desktop",false),("Reply URLs","Reply URLs",false),("Identifier URIs","Entity ID or application ID URI",false),("Login URL","Sign-on URL",false),("Logout URL","Sign-out URL",false)]),
        ("Tokens",[("ID token implicit grant","ID tokens straight to the browser",false),("Access token implicit grant","Access tokens straight to the browser",false),("Public client fallback","Public client flows",false),("Group claims","Group claims",false),("Reported SSO mode","Sign-on mode in Entra",false)]),
        ("API permissions",[(AppList.Asked,"Requested by the app",true),(AppList.Granted,"Granted to the app itself",true),(AppList.Delegated,"Granted for signed-in people",true)]),
        ("Roles and exposed API",[("App roles","App roles",true),("Exposed API scopes","Exposed scopes",true)]),
        ("Certificates and secrets",[(AppList.Credentials,"Name, type and end date",true)]),
        ("Events",[("Event listeners","Event listeners",true),(AppList.Extensions,"Custom extensions",true)])];

    static string Say(string setting,string value)=>(setting,value.ToLowerInvariant()) switch{
        ("Enabled","true")=>"On",("Enabled","false")=>"Off. Nobody can sign in.",("Deactivated","true")=>"Deactivated. Nobody can sign in.",
        ("Assignment required","true")=>"Yes. Only assigned people and groups can sign in.",("Assignment required","false")=>"No. Anyone in the directory can sign in.",
        ("Audience",_)=>Accounts(value),("Reported SSO mode",_)=>value.ToLowerInvariant() switch{"saml"=>"SAML","oidc"=>"OIDC","password"=>"Password","not specified"=>"Not reported",_=>value},("Native authentication APIs","none")=>"Off",("Native authentication APIs","all")=>"On",
        (_,"none listed" or "none explicitly listed" or "")=>"None",(_,"true")=>"Yes",(_,"false")=>"No",(_,"not returned" or "not specified")=>"Not reported",_=>value};

    internal static string Accounts(string audience)=>audience switch{"AzureADMyOrg"=>"This tenant only","AzureADMultipleOrgs"=>"Any Entra tenant",
        "AzureADandPersonalMicrosoftAccount"=>"Any Entra tenant and personal Microsoft accounts","PersonalMicrosoftAccount"=>"Personal Microsoft accounts only",_=>audience};

    internal static string Html(TenantConfig snapshot)
    {
        var app=JsonNode.Parse(snapshot.Json)!["apps"]![0]!;
        var settings=app["settings"]!.AsObject();
        var unread=app["unread"] as JsonObject??[];
        var holds=AppList.Holds(app);
        static string E(string? text)=>WebUtility.HtmlEncode(text??"");
        static string Lines(string text)=>string.Join("",text.Split('\n').Select(l=>$"<div>{E(l)}</div>"));
        var page=new StringBuilder();
        string name=app["name"]!.ToString();
        page.Append($$$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'">
            <title>{{{E(name)}}} - app report</title>
            <style>
            *{box-sizing:border-box}
            body{margin:0;background:#f2f6f9;color:#162f42;font:15px/1.5 "Segoe UI",system-ui,sans-serif;-webkit-print-color-adjust:exact;print-color-adjust:exact}
            header{background:#143c4c;color:#fff;padding:30px 0 26px}
            header small{color:#8bd3c7;font-weight:600;letter-spacing:.06em;font-size:12px}
            h1{margin:4px 0 6px;font-size:28px;line-height:1.25;font-weight:600;overflow-wrap:anywhere}
            header p{margin:0;color:#d5e4ea;overflow-wrap:anywhere}
            .in{max-width:940px;margin:0 auto;padding:0 28px}
            .chips{margin-top:14px;display:flex;flex-wrap:wrap;gap:8px}
            .chip{border-radius:6px;padding:3px 11px;font-size:13px;font-weight:600;background:#dfe9ef;color:#254963}
            .good{background:#d7f0ea;color:#0d5c55}.warn{background:#fff0cf;color:#6b4305}
            main.in{padding-top:22px;padding-bottom:36px}
            section{background:#fff;border:1px solid #d6e1ea;border-radius:10px;padding:16px 22px 8px;margin-bottom:14px;break-inside:avoid}
            h2{margin:0 0 8px;font-size:16px;font-weight:600;color:#126c69}
            dl{margin:0;display:grid;grid-template-columns:230px 1fr}
            dt,dd{margin:0;padding:8px 0;border-top:1px solid #edf2f6}
            dt{color:#52677c;padding-right:18px}
            dd{overflow-wrap:anywhere}
            .quiet{color:#52677c}.amber{color:#6b4305}
            .note{background:#fff3d9;color:#6b4305;border-radius:8px;padding:11px 16px;margin-bottom:14px}
            footer{color:#52677c;font-size:13px}
            @media(max-width:640px){dl{grid-template-columns:1fr}dd{border:0;padding-top:0}}
            @media print{body{background:#fff;font-size:12px}header{padding:18px 0}.in{max-width:none}}
            </style></head><body>
            """);
        string enabled=settings["Enabled"]?.ToString()??"";
        var chips=new List<(string Text,string Look)>();
        if(settings["Deactivated"]?.ToString()=="true")chips.Add(("Deactivated","warn"));
        else if(enabled!="")chips.Add(enabled=="true"?("Enabled","good"):("Disabled","warn"));
        chips.Add((app["kind"]!.ToString(),""));
        if(app["about"]?["Owner"]?.ToString() is {Length:>0} owner)chips.Add((owner,""));
        page.Append($"<header><div class=\"in\"><small>APP REPORT</small><h1>{E(name)}</h1><p>{E(snapshot.TenantName)} &nbsp;·&nbsp; {E(snapshot.Captured.ToLocalTime().ToString("d MMMM yyyy, HH:mm"))}</p><div class=\"chips\">");
        foreach(var (text,look) in chips)page.Append($"<span class=\"chip {look}\">{E(text)}</span>");
        page.Append("</div></div></header><main class=\"in\">");
        if(unread.Count>0)page.Append("<div class=\"note\"><b>Some parts couldn’t be read.</b> They are marked below. A missing part doesn’t mean it’s empty.</div>");
        foreach(var (title,rows) in Sections)
        {
            var body=new StringBuilder();
            foreach(var (setting,label,always) in rows)
            {
                string? value=settings[setting]?.ToString();
                string cell=unread[setting] is {} reason?$"<span class=\"amber\">Couldn’t be read. {E(reason.ToString())}</span>":
                    value is {Length:>0}?Lines(Say(setting,value)):!always?"":holds.Contains(setting)?"<span class=\"quiet\">None</span>":"<span class=\"quiet\">Not included in this export</span>";
                if(cell!="")body.Append($"<dt>{E(label)}</dt><dd>{cell}</dd>");
            }
            if(title=="Addresses" && app["shortened"] is JsonArray{Count:>0} cut)
                body.Append($"<dt>Shortened</dt><dd class=\"amber\">Everything after ? or # was left out, because it can hold secrets: {E(string.Join(", ",cut))}</dd>");
            if(body.Length>0)page.Append($"<section><h2>{E(title)}</h2><dl>{body}</dl></section>");
        }
        page.Append($"<section><h2>IDs</h2><dl><dt>Client ID</dt><dd>{E(app["id"]!.ToString())}</dd>");
        foreach(var (label,value) in app["about"] as JsonObject??[])if(label!="Owner")page.Append($"<dt>{E(label)}</dt><dd>{E(value?.ToString())}</dd>");
        page.Append($"<dt>Tenant ID</dt><dd>{E(snapshot.TenantId.ToString())}</dd></dl></section>");
        page.Append("<footer>Secret values, certificates and people’s names are never part of this report. Keep it private, because it holds IDs and settings of your tenant.</footer></main></body></html>");
        return page.ToString();
    }
}
