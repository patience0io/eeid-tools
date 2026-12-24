using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

internal enum SignInKind { Password, EmailOtp, Workforce, CustomOidc, Other }

internal sealed record SignInProvider(string Id,string Name,SignInKind Kind,string? Issuer,string? WorkforceDomain)
{
    public override string ToString()=>Name+(Issuer==null?"":"  ·  "+Issuer);

    internal static SignInProvider Read(JsonElement item)
    {
        string Get(string key)=>item.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String?v.GetString()!:"";
        var id=Get("id");
        var type=Get("identityProviderType");
        var kind=type switch {
            "EmailPassword"=>SignInKind.Password, "EmailOTP"=>SignInKind.EmailOtp,
            _=>SignInKind.Other
        };
        string? issuer=null,domain=null;
        if(Get("@odata.type").Equals("#microsoft.graph.oidcIdentityProvider",StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(Get("issuer"),UriKind.Absolute,out var url) && url.Scheme=="https" &&
            url.UserInfo=="" && url.Query=="" && url.Fragment=="" &&
            (url.OriginalString==url.AbsoluteUri || url.AbsolutePath=="/" && url.OriginalString+"/"==url.AbsoluteUri))
        {
            issuer=url.OriginalString;
            if(url.Host=="login.microsoftonline.com")
            {
                var parts=url.AbsolutePath.Split('/');
                if(url.IsDefaultPort && parts.Length==3 && parts[2]=="v2.0")
                {
                    if(Regex.IsMatch(parts[1],@"^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.onmicrosoft\.com$",RegexOptions.IgnoreCase))
                        domain=parts[1].ToLowerInvariant();
                    if(domain!=null || Guid.TryParseExact(parts[1],"D",out var tid) && tid!=Guid.Empty)
                        kind=SignInKind.Workforce;
                }
            }
            else kind=SignInKind.CustomOidc;
        }
        return new(id,Get("displayName") is {Length:>0} name ? name : id,kind,issuer,domain);
    }
}

internal sealed record SignInFlow(Guid Id,string Name,SignInProvider[]? Providers)
{
    public override string ToString()=>Name+"  ·  "+Id;
}

internal sealed record SignInCatalog(Guid TenantId,SignInProvider[] Providers,SignInFlow[] Flows,bool Preview)
{
    internal SignInProvider[] Choices(SignInKind kind)=>Providers.Where(p=>p.Kind==kind && p.Id!="" &&
        Providers.Count(x=>x.Id==p.Id)==1).OrderBy(p=>p.Name).ToArray();

    internal SignInFlow[] Compatible(SignInProvider provider)=>Flows.Where(f=>f.Providers is {} list &&
        list.Count(x=>x.Id==provider.Id && (x.Kind==provider.Kind || x.Kind==SignInKind.Other))==1 &&
        (provider.Kind is SignInKind.Workforce or SignInKind.CustomOidc ||
         list.Count(x=>x.Kind is SignInKind.Password or SignInKind.EmailOtp)==1))
        .OrderBy(f=>f.Name).ToArray();

    internal string Status(SignInKind kind)
    {
        var choices=Choices(kind);
        if(choices.Any(p=>Compatible(p).Length>0))
            return kind==SignInKind.Password ? "Available" : "Review required";
        if(Flows.Any(f=>f.Providers==null) || choices.Length==0 && (Providers.Any(p=>p.Kind==kind) ||
            kind is SignInKind.Workforce or SignInKind.CustomOidc && !Preview)) return "Unable to verify";
        return choices.Length==0 ? "Not configured" : "No matching flow";
    }
}

public sealed partial class Graph
{
    internal const string ProviderRoot="identity/identityProviders";
    static string FlowProviders(Guid flow)=>$"identity/authenticationEventsFlows/{flow}/microsoft.graph.externalUsersSelfServiceSignUpEventsFlow/"+
        "onAuthenticationMethodLoadStart/microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp/identityProviders";

    internal async Task<SignInCatalog> DiscoverSignIn(CancellationToken ct,bool preview=false)
    {
        if(authorize!=null) await authorize(["Organization.Read.All","IdentityProvider.Read.All","EventListener.Read.All"],ct);
        await VerifyTenant(ct);
        List<SignInProvider> providers=[];
        await foreach(var item in Pages(ProviderRoot,ct,preview)) providers.Add(SignInProvider.Read(item));
        List<SignInFlow> flows=[];
        await foreach(var item in Pages(FlowPath,ct))
        {
            if(!item.TryGetProperty("@odata.type",out var type) || type.GetString()!=FlowType)continue;
            var id=item.GetProperty("id").GetGuid();
            var name=item.GetProperty("displayName").GetString()??id.ToString();
            List<SignInProvider> linked=[];
            try
            {
                await foreach(var p in Pages(FlowProviders(id),ct)) linked.Add(SignInProvider.Read(p));
                flows.Add(new(id,name,linked.ToArray()));
            }
            catch(GraphError e) when(e.Status is 403 or 404 or 400) { flows.Add(new(id,name,null)); }
        }
        return new(expected,providers.ToArray(),flows.ToArray(),preview);
    }
}
