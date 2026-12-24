using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Eeid;

internal record SignInRoute(Guid TenantId,Guid ClientId,string Label,string Endpoint,string Guidance,
    string? Redirect=null)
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
            options.Add(new(tenant.Id,client,saml?"SAML · Start at the application":"Start at the application",start,
                "Verify the website below before opening it. Start sign-in there to test the full application session."));
        if(saml)
        {
            options.Add(new(tenant.Id,client,"SAML · My Apps shortcut",
                $"https://myapps.microsoft.com/signin/{client}?tenantId={tenant.Id}",
                "My Apps may use a workforce session. For a customer user flow, start at the application. The service provider receives the SAML assertion."));
            return options.ToArray();
        }
        if(app.Kind is not ("OIDC" or AppKind.None or AppKind.Unreported) ||
            !Guid.TryParse(app.Fields.GetValueOrDefault("Application object"),out _))return options.ToArray();
        if(CustomerAuthority(tenant,domains) is not {} host)return options.ToArray();
        string authority=host+"/oauth2/v2.0/authorize";
        bool tester=Companion.IsTester(app.Fields.GetValueOrDefault("Registration name")??app.Name);
        foreach(var redirect in redirects.Distinct(StringComparer.Ordinal))
        {
            if(!Usable(redirect,true))continue;
            if(tester && Companion.TestAddress(redirect)==redirect)
                options.Insert(0,new(tenant.Id,client,"OIDC · Sign in with SSO Test App",redirect,
                    "Start SSO Test App first. In the window that opens, import the profile that the setup saved, then sign in with a test customer. It shows every claim."));
            else options.Add(new(tenant.Id,client,"OIDC · Preview sign-in → "+redirect,authority,
                "Sign-in preview only. The callback receives a PKCE-protected code that cannot be redeemed. The app may show an error after sign-in. Start at the app for a complete session.",redirect));
        }
        return options.ToArray();
    }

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
