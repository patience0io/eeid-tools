using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

// One DNS value or command. Values that come from the deployment have nothing to copy yet.
internal sealed record DomainLine(string Label,string Value,bool Ready=true);

// Everything the custom domain guide shows for one hostname.
internal sealed record DomainPlan(string Host,string Subdomain,string TenantId)
{
    internal const string Group="rg-eeid-sign-in",File="front-door.bicep";
    const string Label=@"[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?";

    internal static DomainPlan From(string host,string subdomain,string tenant)
    {
        string Bare(string value)=>Regex.Replace(value.Trim().ToLowerInvariant(),@"\Ahttps://|/\z","");
        var name=Bare(subdomain);
        foreach(var end in new[]{".ciamlogin.com",".onmicrosoft.com"})if(name.EndsWith(end))name=name[..^end.Length];
        return new(Bare(host),name,tenant.Trim().ToLowerInvariant());
    }

    internal string Issue()
    {
        if(Host=="")return "Enter the hostname customers will see, such as login.contoso.com.";
        if(Host.Length>253 || !Regex.IsMatch(Host,$@"\A(?:{Label}\.)+[a-z]{{2,63}}\z"))return "Enter only the hostname, such as login.contoso.com.";
        if(Regex.IsMatch(Host,@"(?:\A|\.)(?:ciamlogin\.com|onmicrosoft\.com|azurefd\.net|microsoftonline\.com)\z"))return "Use a domain that you own.";
        if(Host.Count(c=>c=='.')<2)return "Use a subdomain such as login."+Host+". The root domain usually can't have the CNAME this needs.";
        if(!Regex.IsMatch(Subdomain,$@"\A{Label}\z"))return "Enter the tenant subdomain, the part before .ciamlogin.com.";
        return Guid.TryParse(TenantId,out var id) && id!=Guid.Empty?"":"Enter the tenant ID from Entra.";
    }

    internal DomainLine[] Verify=>[new("TXT record name",Host)];
    internal DomainLine[] Commands=>[
        new("1.  Sign in to the subscription that pays","az login"),
        new("2.  Create a resource group",$"az group create --name {Group} --location eastus2"),
        new("3.  Preview the deployment",Deploy("what-if")),
        new("4.  Deploy after you review it",Deploy("create")+" --query properties.outputs")];
    string Deploy(string verb)=>$"az deployment group {verb} --resource-group {Group} --template-file {File} --parameters customDomain={Host} tenantSubdomain={Subdomain}";
    internal DomainLine[] Records=>[new("TXT name","_dnsauth."+Host),new("TXT value","DNS_TXT_VALUE from the deployment",false),
        new("CNAME name",Host),new("CNAME target","FRONT_DOOR_ENDPOINT from the deployment",false)];
    internal string Authority=>$"https://{Host}/{TenantId}";
    internal string Configuration=>Authority+"/v2.0/.well-known/openid-configuration";
    internal DomainLine[] Addresses=>[new("Authority for your apps",Authority),new("Social provider redirect address",Authority+"/oauth2/authresp")];

    internal static string Template()
    {
        using var reader=new StreamReader(typeof(DomainPlan).Assembly.GetManifestResourceStream("Domain."+File)!);
        return reader.ReadToEnd();
    }

    // One anonymous read of a public document. It names the first step that is not finished.
    internal async Task<(bool Ready,string Message)> Check(HttpClient http,CancellationToken ct)
    {
        try
        {
            using var response=await http.GetAsync(Configuration,HttpCompletionOption.ResponseHeadersRead,ct);
            await using var stream=await response.Content.ReadAsStreamAsync(ct);
            var buffer=new byte[64*1024];
            int length=await stream.ReadAtLeastAsync(buffer,buffer.Length,false,ct);
            var body=System.Text.Encoding.UTF8.GetString(buffer,0,length);
            if(body.Contains("AADSTS399265"))return (false,"Front Door works, but Entra has not verified this hostname. Finish step 1.");
            if(body.Contains("AADSTS399280"))return (false,"The hostname is verified but not added as a custom URL domain. Finish the last part of step 1.");
            if(response.IsSuccessStatusCode && Mentions(body))return (true,"Working. Entra answers on this hostname for your tenant.");
            return (false,response.IsSuccessStatusCode?"Another site answers on this hostname. Check the CNAME and the Front Door origin.":
                $"The hostname answers with HTTP {(int)response.StatusCode}. If you just deployed, wait and try again. Then check the Front Door route and origin.");
        }
        catch(HttpRequestException e) when(e.HttpRequestError==HttpRequestError.NameResolutionError){return (false,"DNS does not find this hostname yet. Add the CNAME in step 3 or wait for DNS.");}
        catch(HttpRequestException e) when(e.HttpRequestError==HttpRequestError.SecureConnectionError){return (false,"The certificate is not ready. Check the _dnsauth TXT record and wait for Front Door to show Approved.");}
        catch(HttpRequestException){return (false,"Could not reach the hostname. Check the CNAME, Front Door and your connection.");}
        catch(IOException){return (false,"The connection closed early. Try again.");}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){return (false,"The hostname took too long to answer. Try again.");}
    }

    bool Mentions(string body)
    {
        try{using var document=JsonDocument.Parse(body);return document.RootElement.GetProperty("issuer").GetString()?.Contains(TenantId,StringComparison.OrdinalIgnoreCase)==true;}
        catch(Exception e) when(e is JsonException or KeyNotFoundException or InvalidOperationException){return false;}
    }
}
