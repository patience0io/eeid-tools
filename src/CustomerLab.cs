using Microsoft.Identity.Client;
using System.Security.Claims;
using System.Text.Json.Nodes;

namespace Eeid;

internal static class CustomerLab
{
    // Delegated Microsoft Graph OpenID Connect permissions, including MSAL's default offline_access.
    static readonly string[] Scopes=["37f7f235-527c-4136-accd-4a02d197296e","14dad69e-099b-42c9-810b-d002981feec1","7427e0e9-2fba-42fe-b0c0-848c9e6a8182"];
    internal static bool OnlyOidc(JsonNode? declarations)=>
        declarations is JsonArray {Count:1} resources && resources[0]?["resourceAppId"]?.ToString()=="00000003-0000-0000-c000-000000000000" &&
        resources[0]?["resourceAccess"] is JsonArray entries && entries.All(e=>e?["type"]?.ToString()=="Scope") &&
        entries.Select(e=>e?["id"]?.ToString()??"").ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(Scopes);

    internal static LabEvidence Inspect(ClaimsPrincipal principal,Guid tenant,Guid flow,Guid client,LabEvidence? previous)
    {
        Guid Claim(string key)=>Guid.TryParse(principal.FindFirst(key)?.Value,out var id)?id:Guid.Empty;
        var oid=Claim("oid");
        if(tenant==Guid.Empty || client==Guid.Empty || flow==Guid.Empty || Claim("tid")!=tenant || Claim("aud")!=client ||
            oid==Guid.Empty || string.IsNullOrWhiteSpace(principal.FindFirst("sub")?.Value))throw new InvalidOperationException();
        return new(tenant,flow,client,oid,DateTimeOffset.UtcNow,false,
            principal.HasClaim(c=>c.Type is "email" or "emails"),principal.HasClaim(c=>c.Type=="name"),
            previous?.Tenant==tenant && previous.Flow==flow && previous.Client==client && previous.Subject==oid);
    }

    internal static AcquireTokenInteractiveParameterBuilder Request(Guid client,string authority,IMsalHttpClientFactory? transport=null)
    {
        var builder=PublicClientApplicationBuilder.Create(client.ToString()).WithAuthority(authority).WithRedirectUri("http://localhost");
        if(transport!=null)builder.WithHttpClientFactory(transport);
        return builder.Build().AcquireTokenInteractive(["openid","profile"]).WithUseEmbeddedWebView(false).WithPrompt(Prompt.ForceLogin);
    }
}

public sealed partial class Graph
{
    internal string? LabAuthority=>SignInRoute.CustomerAuthority(Tenant,signInDomains);
    internal async Task<LabEvidence> TestCustomer(LearningPlan plan,Inventory inventory,LabEvidence? previous,CancellationToken ct)
    {
        var review=LearningReview.Assess(plan,Tenant.Id,inventory,previous);
        if(!review.Ready || plan.App==ConnectedClient || LabAuthority is not {} authority)throw new InvalidOperationException();
        // Never reuse the operator MSAL instance or send the customer's tokens to Graph.
        var result=await InBrowser(CustomerLab.Request(plan.App,authority),ct);
        ct.ThrowIfCancellationRequested();
        return CustomerLab.Inspect(result.ClaimsPrincipal,Tenant.Id,plan.Flow,plan.App,review.Test);
    }

    internal async Task<bool> ConfirmCustomer(LabEvidence evidence,CancellationToken ct)
    {
        if(evidence.Tenant!=Tenant.Id || evidence.Subject==Guid.Empty)return false;
        var reader=inventoryToken==null?this:new Graph(http,cancel=>inventoryToken("User.ReadBasic.All",cancel),expected);
        var user=await reader.Send($"users/{evidence.Subject}?$select=id",ct);
        return user.GetProperty("id").GetGuid()==evidence.Subject;
    }
}
