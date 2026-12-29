using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Eeid;

// The ways to try a sign-in. Pages only shows the sign-in, Start opens the app itself.
internal enum SignInWay { Pages, Start, MyApps, Tester }

internal record SignInRoute(Guid TenantId,Guid ClientId,string Label,string Endpoint,string Guidance,
    string? Redirect=null,SignInWay Way=SignInWay.Start)
{
    internal static string? CustomerAuthority(Tenant tenant,string[] domains)
    {
        var names=domains.Select(d=>d.ToLowerInvariant()).Where(d=>Regex.IsMatch(d,@"\A[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.onmicrosoft\.com\z"))
            .Distinct().ToArray();
        return names.Length==1?$"https://{names[0].Split('.')[0]}.ciamlogin.com/{tenant.Id}":null;
    }

    internal static SignInRoute[] Discover(InventoryItem app,Tenant tenant,string[] domains,
        string login,string home,IEnumerable<string> replies,IEnumerable<string> redirects)
    {
        if(app.Area!=Graph.Apps || app.SystemApp || app.Fields.ContainsKey("EEID client") ||
            !Guid.TryParse(app.Id,out var client) || client==Guid.Empty || tenant.Id==Guid.Empty ||
            app.Fields.GetValueOrDefault("Enabled")=="false") return [];
        List<SignInRoute> options=[];
        bool saml=app.Kind=="SAML";
        var targets=replies.ToArray();
        // Use original directory values only. The inventory's display strings omit query strings and fragments.
        var start=new[]{login,home}.FirstOrDefault(url=>Usable(url,false) &&
            !targets.Contains(url,StringComparer.Ordinal) && !redirects.Contains(url,StringComparer.Ordinal));
        if(start!=null)
            options.Add(new(tenant.Id,client,"Start at the app",start,
                "Check the website above before you open it. Then sign in there, the way a customer does."+(saml?" The app gets the SAML answer.":"")));
        string name=app.Fields.GetValueOrDefault("Registration name")??app.Name;
        if(saml)
        {
            if(name.StartsWith(Companion.OwnSaml,StringComparison.Ordinal))
                foreach(var reply in targets.Distinct(StringComparer.Ordinal))
                    if(reply.EndsWith("/api/sso",StringComparison.Ordinal) && Tester(reply[..^"api/sso".Length],"Sign in with SAML 2.0") is {} test)options.Add(test);
            options.Add(new(tenant.Id,client,"Start from My Apps",
                $"https://myapps.microsoft.com/signin/{client}?tenantId={tenant.Id}",
                "My Apps can use an employee session you already have. For what a customer sees, start at the app if you can. The app gets the SAML answer.",Way:SignInWay.MyApps));
            return options.ToArray();
        }
        if(app.Kind is not ("OIDC" or AppKind.None or AppKind.Unreported) ||
            !Guid.TryParse(app.Fields.GetValueOrDefault("Application object"),out _))return options.ToArray();
        if(CustomerAuthority(tenant,domains) is not {} host)return options.ToArray();
        string authority=host+"/oauth2/v2.0/authorize";
        bool tester=Companion.IsTester(name);
        foreach(var redirect in redirects.Distinct(StringComparer.Ordinal))
        {
            if(!Usable(redirect,true))continue;
            if(tester && Tester(redirect,"Sign in with OIDC") is {} test)options.Insert(0,test);
            else options.Add(new(tenant.Id,client,redirect,authority,
                redirect==Companion.PagesEnd?PagesNote:
                "Shows the user flow and theme as a customer sees them. The app then gets a code that can’t be used, so it may show an error. Start at the app for a complete sign-in.",redirect,SignInWay.Pages));
        }
        return options.ToArray();

        // SSO Test App only runs over https. An older test app with an http address still shows the sign-in pages.
        SignInRoute? Tester(string address,string button)=>!address.StartsWith("https://",StringComparison.Ordinal) || Companion.TestAddress(address)!=address?null:
            new(tenant.Id,client,"SSO Test App   ·   "+address.TrimEnd('/'),address,
                (address.StartsWith(Companion.LocalAddress,StringComparison.Ordinal)?"Start SSO Test App first. ":"")+"In the window that opens, "+
                (Companion.IsOwn(name)?$"choose {button} and use a test customer.":"open Tools, then Custom Sign-in Builder, and import the profile that the setup saved. Then sign in with a test customer.")+
                " It shows every claim.",Way:SignInWay.Tester);
    }

    internal const string PagesNote="When the sign-in is done, the browser says it can’t open localhost. That is expected: it means everything before it worked.";

    static bool Usable(string raw,bool callback)
    {
        if(raw.Length is 0 or >2048 || raw.Any(c=>c<=' ' || c>126) || raw.IndexOfAny(['?','#','\\','"','@'])>=0 ||
            !Uri.TryCreate(raw,UriKind.Absolute,out var uri) || !uri.IsWellFormedOriginalString() || uri.UserInfo!="")return false;
        if(callback && uri.Host is "localhost" or "127.0.0.1" or "[::1]")return uri.Scheme is "http" or "https";
        return uri.Scheme=="https" && uri.HostNameType==UriHostNameType.Dns && uri.Host.Contains('.') && !uri.IsLoopback;
    }

    static string RandomValue()=>Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    internal string CreateUrl()
    {
        if(Redirect==null)return Endpoint;
        string query=$"?client_id={ClientId}&redirect_uri={Uri.EscapeDataString(Redirect)}&scope=openid&prompt=login"+
            $"&response_mode=fragment&state={RandomValue()}&nonce={RandomValue()}";
        // A preview stops at the redirect. No listener or verifier is retained by the desktop client.
        var challenge=System.Buffers.Text.Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(RandomValue())));
        return Endpoint+query+"&response_type=code&code_challenge_method=S256&code_challenge="+challenge;
    }
}

internal record PrivateBrowser(string Name,string Exe,string Flag)
{
    [DllImport("shlwapi.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int AssocQueryStringW(uint flags,uint kind,string association,string verb,StringBuilder path,ref uint length);

    internal static PrivateBrowser? Default()
    {
        var path=new StringBuilder(32768);
        uint length=(uint)path.Capacity;
        // ASSOCF_IS_PROTOCOL, ASSOCSTR_EXECUTABLE. Never parse or run a registry command template.
        if(AssocQueryStringW(0x1000,2,"https","open",path,ref length)!=0 || !File.Exists(path.ToString()))return null;
        return Recognize(path.ToString());
    }

    internal static PrivateBrowser? Recognize(string exe)=>Path.GetFileName(exe).ToLowerInvariant() switch{
        "msedge.exe"=>new("Edge",exe,"-inprivate"),
        "chrome.exe"=>new("Chrome",exe,"--incognito"),
        "brave.exe"=>new("Brave",exe,"--incognito"),
        "firefox.exe"=>new("Firefox",exe,"-private-window"),
        _=>null};

    internal ProcessStartInfo Open(string url)=>new(Exe){UseShellExecute=false,ArgumentList={Flag,url}};
}
