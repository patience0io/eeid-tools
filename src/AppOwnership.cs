namespace Eeid;

internal static class AppOwnership
{
    public const string Microsoft="Microsoft first-party",Local="Tenant-owned",External="External publisher",Unknown="Owner unknown";
    internal const string StoreName="b2c-extensions-app. Do not modify. Used by AADB2C for storing user data.";

    // Tenant-specific client IDs. Use the registration name for protection, never as publisher proof.
    internal static bool IsStoreName(string? name)=>string.Equals(name,"b2c-extensions-app",StringComparison.OrdinalIgnoreCase)
        || string.Equals(name,StoreName,StringComparison.OrdinalIgnoreCase)
        || string.Equals(name,StoreName[..^1],StringComparison.OrdinalIgnoreCase);

    // Microsoft Learn: verify-first-party-apps-sign-in, reference-service-principal-table.
    // Only exact IDs. Publisher text, names and verified publisher badges are not proof of ownership.
    static readonly HashSet<string> Owners=new(StringComparer.OrdinalIgnoreCase){
        "f8cdef31-a31e-4b4a-93e4-5f571e91255a","72f988bf-86f1-41af-91ab-2d7cd011db47"};
    static readonly HashSet<string> KnownClients=new(StringComparer.OrdinalIgnoreCase){
        "14d82eec-204b-4c2f-b7e8-296a70dab67e", // Microsoft Graph Command Line Tools
        "00000003-0000-0000-c000-000000000000",
        "f0ae4899-d877-4d3c-ae25-679e38eea492",
        "c8e14c19-0ae6-4966-bd07-17e5ffa8e4ce",
        "c6e44401-4d0a-4542-ab22-ecd4c90d28d7",
        "47ee738b-3f1a-4fc7-ab11-37e4822b007e",
        "fc03f97a-9db0-4627-a216-ec98ce54e018",
        "0736f41a-0425-4b46-bdb5-1563eff02385",
        "98785600-1bb7-4fb9-b9fa-19afe2c8a360",
        "913c6de4-2a4a-4a61-a9ce-945d2b2ce2e0",
        "f3723d34-6ff5-4ceb-a148-d99dcd2511fc",
        "bb2a2e3a-c5e7-4f0a-88e0-8e01fd3fc1f4",
        "c0be6b4c-212d-4ca9-8a35-fd260fe22342",
        "04687a56-4fc2-4e36-b274-b862fb649733",
        "00000012-0000-0000-c000-000000000000",
        "3ab9b3bc-762f-4d62-82f7-7e1d653ce29f",
        "00000003-0000-0ff1-ce00-000000000000",
        "a6aa9161-5291-40bb-8c5c-923b567bee3b",
        "06dd8193-75af-46d0-84bb-9b9bcaa89e8b",
        "9d4afbbc-06a4-49e0-8005-4e5afd1d4fec",
    };

    internal static string Classify(string client,string owner,Guid tenant,bool registered)
    {
        if(Owners.Contains(owner) || KnownClients.Contains(client)) return Microsoft;
        if(Guid.TryParse(owner,out var home) && home!=Guid.Empty)
            return home==tenant ? Local : registered ? Unknown : External;
        return registered ? Local : Unknown;
    }

    internal static string Of(InventoryItem app,Guid tenant)=>Classify(app.Id,app.Fields.GetValueOrDefault("Owner tenant")??"",
        tenant,Guid.TryParse(app.Fields.GetValueOrDefault("Application object"),out _));

    internal static InventoryItem IdentifyTool(InventoryItem app)
    {
        if(!app.ToolApp)return app;
        var fields=app.Fields;
        string name=fields.GetValueOrDefault("Registration name")??app.Name;
        bool local=fields.GetValueOrDefault("Ownership")==Local && fields.GetValueOrDefault("Audience")=="AzureADMyOrg";
        bool Has(string field,string url)=>fields.GetValueOrDefault(field)?.Split('\n')
            .Any(x=>x.Trim().TrimEnd('/').Equals(url,StringComparison.Ordinal))==true;
        bool desktop=app.DesktopClient || local && Product.Clients.Contains(name)
            && Has("Public client redirects","http://localhost");
        bool validation=local && Companion.IsTester(name) &&
            fields.GetValueOrDefault("SPA redirects")?.Split('\n').Any(x=>Companion.TestAddress(x)!=null)==true;
        bool pages=local && Companion.IsPages(name) && Has("Web redirects",Companion.PagesEnd);
        if(!(desktop || validation || pages) || app.Kind is not ("OIDC" or AppKind.None or AppKind.Unreported))return app;
        fields["Tool purpose"]=desktop?"Operator desktop client":pages?"Sign-in page preview":"SSO Test App · OIDC";
        fields["Sign-in experience"]=desktop?"Microsoft-hosted browser sign-in via MSAL on the desktop.":
            pages?"Shows the sign-in pages of its user flow. It never gets a token.":"Microsoft-hosted browser sign-in, started from SSO Test App.";
        fields["Detection"]=fields.ContainsKey("EEID client")?"Active desktop client ID.":
            "Inferred from the local registration name and redirect configuration. Verify ownership before use.";
        return app with {Kind="OIDC"};
    }
}
