namespace Eeid;

internal sealed record AppAlert(string Text,string Look);

internal record InventoryItem(string Area,string Id,string Name,string Kind,Dictionary<string,string> Fields)
{
    internal List<InventoryItem> Related {get;}=[];
    internal string[] ProviderKeys {get;init;}=[];
    internal bool LabRedirect {get;init;}
    internal bool LabScopes {get;init;}
    internal SignInRoute[] SignIns {get;init;}=[];
    internal AppParts Parts {get;init;}=AppParts.Empty;
    public string Detail => string.Join("\n\n",Fields.Where(p=>p.Value.Length>0).Select(p=>p.Key+"\n"+p.Value));
    // Company branding cannot use the modern settings, so it is always legacy.
    public string UxTag=>Area==Graph.Branding?SignInDesign.Legacy:Area==Graph.Themes?Fields.GetValueOrDefault(SignInDesign.Field)??"":"";
    public bool FirstParty=>Fields.GetValueOrDefault("Ownership")==AppOwnership.Microsoft;
    public bool ExtensionStore=>Area==Graph.Apps && Guid.TryParse(Fields.GetValueOrDefault("Application object"),out _) &&
        AppOwnership.IsStoreName(Fields.GetValueOrDefault("Registration name")??Name);
    public bool SystemApp=>FirstParty || ExtensionStore;
    public bool ToolApp=>Area==Graph.Apps && !SystemApp &&
        (Fields.ContainsKey("EEID client") || new[]{Name,Fields.GetValueOrDefault("Registration name"),Fields.GetValueOrDefault("Enterprise name")}
            .Any(n=>n!=null && n.StartsWith("EEID Tools - ",StringComparison.OrdinalIgnoreCase)));
    public bool DesktopClient=>Fields.ContainsKey("EEID client") || Fields.GetValueOrDefault("Tool purpose")=="Operator desktop client";
    // The second line of an app in the list, then only what needs a look.
    public string Line=>string.Join("   ·   ",new[]{Kind,Fields.GetValueOrDefault("Tool purpose") ?? (ExtensionStore?"Stores custom attributes":FirstParty?"Microsoft":
        AppKind.Flows(Fields) is {Length:>0} flows?string.Join(", ",flows):"No user flow")}.Where(t=>!t.StartsWith(Kind+" ")).Distinct());
    public AppAlert[] Alerts=>[..Parts.Credentials.Any(c=>c.Expired)?[new AppAlert("Secret expired",nameof(Tone.Bad))]:Parts.Credentials.Any(c=>c.Soon)?[new AppAlert("Secret expiring",nameof(Tone.Warn))]:Array.Empty<AppAlert>(),
        ..Fields.GetValueOrDefault("Enabled")=="false"?[new AppAlert("Disabled",nameof(Tone.Warn))]:Array.Empty<AppAlert>()];
    public string Hint => Fields.GetValueOrDefault("Area") ?? Fields.GetValueOrDefault("Tool purpose") ?? (ExtensionStore?"Microsoft system app · tenant attribute store":null) ??
        Fields.GetValueOrDefault("Listener type") ?? Fields.GetValueOrDefault("Ownership") ?? Fields.GetValueOrDefault("Credential review") ?? Fields.GetValueOrDefault("User flows") ??
        Fields.GetValueOrDefault("Applications") ?? Id;
}

internal record Inventory(Tenant Tenant,DateTimeOffset ReadAt,InventoryItem[] Items,Dictionary<string,string> Issues)
{
    internal IEnumerable<InventoryItem> In(string area)=>Items.Where(i=>i.Area==area);
}
