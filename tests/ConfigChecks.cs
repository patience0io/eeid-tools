using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Eeid;

sealed class ConfigChecks : HttpMessageHandler
{
    static readonly Guid Tenant = Guid.Parse("11111111-1111-1111-1111-111111111111");
    static readonly Guid FlowId = Guid.Parse("55555555-5555-5555-5555-555555555555");
    // Built on first use. A static initializer would wait for itself on the reading thread.
    static TenantConfig? captured;
    public static TenantConfig Destination=>captured??=Task.Run(DetailedFixture).GetAwaiter().GetResult();
    public static TenantConfig Source=>Pilot();

    // Another tenant with its own branding, a renamed flow and email codes turned on.
    internal static TenantConfig Pilot()
    {
        var doc=Eeid.Archive.Snapshot.Parse(Destination.Json);
        doc["tenantId"]="22222222-2222-2222-2222-222222222222";
        doc["tenantName"]="Contoso Pilot";
        doc["branding"]!["default"]!["backgroundColor"]="#135F63";
        doc["branding"]!["default"]!["usernameHintText"]="Your email";
        var flows=doc["flows"]!.AsArray();
        var customers=flows.Single(f=>f!["displayName"]!.ToString()=="Customers")!;
        customers["id"]="66666666-6666-6666-6666-666666666666";
        customers["onInteractiveAuthFlowStart"]!["isSignUpAllowed"]=false;
        flows.Single(f=>f!["displayName"]!.ToString()=="Test only")!["displayName"]="Registration";
        doc["authentication"]!["state"]="enabled";
        return TenantConfig.Parse(doc.ToJsonString());
    }

    bool changed, absent, deny, missingFile;
    readonly List<(string Path,byte[] Bytes)> files=[];
    readonly List<(string Path,string Method,JsonElement Body)> writes = [];
    static object Flow(string name,Guid id) => new Dictionary<string,object>{
        ["@odata.type"]="#microsoft.graph.externalUsersSelfServiceSignUpEventsFlow",["id"]=id,["displayName"]=name,
        ["onInteractiveAuthFlowStart"]=new{isSignUpAllowed=true},["conditions"]=new{secret="DO_NOT_EXPORT"},
        ["onAuthenticationMethodLoadStart"]=new{identityProviders=new[]{new {id=FlowSpec.Password}}}
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        HttpResponseMessage Json(object body)=>new(){Content=JsonContent.Create(body)};
        var url=request.RequestUri!;
        var path=url.AbsolutePath[6..];
        if (path.EndsWith("/branding") && request.Headers.GetValues("Accept-Language").Single()!="0")
            throw new Exception("Incorrect branding locale");
        if (request.Method!=HttpMethod.Get)
        {
            if (request.Method==HttpMethod.Put)
            {
                files.Add((path,await request.Content!.ReadAsByteArrayAsync(ct)));
                return new(HttpStatusCode.NoContent);
            }
            writes.Add((path,request.Method.Method,await request.Content!.ReadFromJsonAsync<JsonElement>(ct)));
            if (request.Method==HttpMethod.Post) return new(HttpStatusCode.Created){Content=JsonContent.Create(new{id=Guid.NewGuid()})};
            return new(HttpStatusCode.NoContent);
        }
        if (path=="organization") return Json(new {value=new[]{new{id=Tenant,displayName="Contoso Test",tenantType="CIAM",verifiedDomains=new[]{new{name="example.org",isDefault=true}}}}});
        if (path==$"organization/{Tenant}/branding")
        {
            if (absent) return new(HttpStatusCode.NotFound);
            if (deny) return new(HttpStatusCode.Forbidden);
            return Json(new{backgroundColor=changed ? "#333333" : "#112233",signInPageText="Test tenant",extra="retained",
                bannerLogoRelativeUrl="images/brand",customCSSRelativeUrl="css/style",customTermsOfUseUrl="https://example.org/terms",
                loginPageLayoutConfiguration=new {isHeaderShown=true,layoutTemplateType="default"}});
        }
        if (path.EndsWith("/branding/localizations")) return Json(new {value=new[]{new{id="0"},new{id="fr-FR"}}});
        if (path.EndsWith("/localizations/fr-FR")) return Json(new {id="fr-FR",signInPageText="Bienvenue",headerLogoRelativeUrl="logo"});
        if (path.EndsWith("/localizations/0/customCSS")) return missingFile ? new(HttpStatusCode.NotFound) :
            new(){Content=new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes("body { color: navy; }"))};
        if (path.EndsWith("/localizations/0/bannerLogo") || path.EndsWith("/localizations/fr-FR/headerLogo"))
            return new(){Content=new ByteArrayContent(Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR5kAAAAASUVORK5CYII="))};
        if (path.Contains("/branding/localizations/")) return new(HttpStatusCode.NotFound);
        if (path.EndsWith("/attributes")) return Json(new{value=new[]{new{id="email",userFlowAttributeType="builtIn"},new{id="givenName",userFlowAttributeType="builtIn"}}});
        if (path.EndsWith("/authenticationEventsFlows/"+FlowId) || path.EndsWith("/authenticationEventsFlows/"+Tenant))
        {
            var main=path.EndsWith(FlowId.ToString());
            var flow=(Dictionary<string,object>)Flow(main ? "Customers" : "Test only",main ? FlowId : Tenant);
            flow["onAttributeCollection"]=new {attributeCollectionPage=new {views=new[]{new {title="Sign up",inputs=new[]{
                new {attribute="email",label="Email address",required=true},new {attribute="givenName",label="First name",required=false}
            }}}}};
            flow["conditions"]=new { applications=new {includeApplications=new[]{new {appId=FlowId}}},clientSecret="DO_NOT_EXPORT" };
            return Json(flow);
        }
        if (path=="identity/authenticationEventsFlows")
        {
            if (url.Query=="?page=2") return Json(new{value=new[]{Flow("Test only",Tenant)}});
            return Json(new Dictionary<string,object>{{"value",new[]{Flow("Customers",FlowId)}},{"@odata.nextLink","https://graph.microsoft.com/v1.0/identity/authenticationEventsFlows?page=2"}});
        }
        if (path.EndsWith("/email")) return Json(new{state="disabled",allowExternalIdToUseEmailOtp="default",includeTargets=new[]{"all_users"}});
        // Names that flows refer to. The other parts have a tenant of their own in SimTenant.
        if (path=="applications") return Json(new{value=new[]{new{appId=FlowId,displayName="Customer portal"}}});
        if (path is "identity/userFlowAttributes" or "identity/identityProviders") return Json(new{value=Array.Empty<object>()});
        throw new Exception("Unknown path "+path);
    }

    internal static Graph Directory()
    {
        var graph=new Graph(new HttpClient(new ConfigChecks()),_=>Task.FromResult("mock"),Tenant);
        Task.Run(()=>graph.VerifyTenant(default)).GetAwaiter().GetResult();
        return graph;
    }

    static readonly Guid Portal=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),Orders=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002"),Old=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003"),New=Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004");
    static InventoryItem App(Guid id,string name,string redirect,string role="Reader · 1")=>new(Graph.Apps,id.ToString(),name,"OIDC",new(){["Web redirects"]=redirect,["Enabled"]="true",["App roles"]=role,["Credentials"]="hidden"});
    internal static readonly InventoryItem[] Apps=[App(Portal,"Customer portal","https://portal.contoso.com/signin"),App(Orders,"Orders","https://orders.contoso.com"),App(Old,"Loyalty pilot","https://pilot.contoso.com")];
    internal static readonly InventoryItem[] ChangedApps=[App(Portal,"Customer portal","https://portal.contoso.com/signin\nhttps://portal-new.contoso.com/signin"),App(Orders,"Orders","https://orders.contoso.com","Reader · 2"),App(New,"Partner site","https://partners.contoso.com")];
    internal static TenantConfig WithApps(TenantConfig snapshot,InventoryItem[] apps)
    {
        var doc=System.Text.Json.Nodes.JsonNode.Parse(snapshot.Json)!;
        doc["apps"]=AppList.Build(apps);
        return TenantConfig.Parse(doc.ToJsonString());
    }

    static void CheckApps(Action<bool,string> check)
    {
        var list=AppList.Build([..Apps,App(Guid.NewGuid(),"EEID Tools - Pilot",""),App(Guid.NewGuid(),"Graph","") with{Fields=new(){["Ownership"]=AppOwnership.Microsoft}}]);
        check(list.Count==3 && !list.ToJsonString().Contains("hidden") && list[0]!["settings"]!["App roles"]!.ToString()=="Reader","The app list leaves out Microsoft and tool apps, credentials and role IDs");
        var before=WithApps(Destination,Apps);
        var after=WithApps(Destination,ChangedApps);
        check(before.Included==(Areas.All|Areas.Apps) && before.Inventory.EndsWith("3 apps") && Destination.Included==Areas.All,"A snapshot says when it holds apps");
        var rows=ConfigPlan.Compare(before,after,Areas.Apps).Rows;
        check(rows.Single(r=>r.Setting=="Customer portal / Web redirects") is {Comparison:"Changed",Writable:false} && rows.Single(r=>r.Setting=="Loyalty pilot").Comparison=="Removed" &&
            rows.Single(r=>r.Setting=="Partner site").Comparison=="Added" && rows.Single(r=>r.Setting=="Orders").Comparison=="Same","Apps are compared by ID in one tenant");
        var other=System.Text.Json.Nodes.JsonNode.Parse(after.Json)!;
        other["tenantId"]="22222222-2222-2222-2222-222222222222";
        foreach(var app in other["apps"]!.AsArray())app!["id"]=Guid.NewGuid().ToString();
        rows=ConfigPlan.Compare(before,TenantConfig.Parse(other.ToJsonString()),Areas.Apps).Rows;
        check(rows.Single(r=>r.Setting=="Loyalty pilot").Comparison=="Missing" && rows.Single(r=>r.Setting=="Partner site").Comparison=="Extra" && rows.Single(r=>r.Setting=="Orders").Comparison=="Same" &&
            rows.Single(r=>r.Setting=="Customer portal / Web redirects").Comparison=="Different","Apps are matched by name across tenants");
        other["apps"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject{["id"]=Guid.NewGuid().ToString(),["name"]="Orders",["kind"]="OIDC",["settings"]=new System.Text.Json.Nodes.JsonObject()});
        check(ConfigPlan.Compare(before,TenantConfig.Parse(other.ToJsonString()),Areas.Apps).Rows.Single(r=>r.Setting=="Orders") is {Comparison:not "Same",Before:"2 apps with this name"},"Two apps with one name are never matched by guessing");
        other["apps"]![0]!["id"]=other["apps"]![1]!["id"]!.ToString();
        try{TenantConfig.Parse(other.ToJsonString());throw new Exception("Duplicate app accepted");}
        catch(InvalidDataException){check(true,"A snapshot with two apps under one ID is refused");}
        // Files from version 1.0 don't list what they hold, and have no groups or themes.
        var old=System.Text.Json.Nodes.JsonNode.Parse(before.Json)!;
        foreach(var app in old["apps"]!.AsArray())app!.AsObject().Remove("holds");
        var themed=WithApps(Destination,[..Apps.Select(a=>a with{Fields=new(a.Fields){["Theme"]="Winter"}})]);
        var plan=ConfigPlan.Compare(TenantConfig.Parse(old.ToJsonString()),themed,Areas.Apps);
        check(plan.Rows.All(r=>r.Comparison=="Same") && plan.Skipped.Contains("Theme"),"Settings that an older snapshot didn't save are named, not shown as changes");
        var unread=System.Text.Json.Nodes.JsonNode.Parse(WithApps(Destination,[..Apps.Select(a=>a with{Fields=new(a.Fields){["Theme"]="Unavailable"}})]).Json)!;
        check(unread["apps"]![0]!["unread"]!["Theme"]!=null && ConfigPlan.Compare(themed,TenantConfig.Parse(unread.ToJsonString()),Areas.Apps) is {Skipped:["Theme"]} && AppList.Gaps(TenantConfig.Parse(unread.ToJsonString())).Single()=="Theme","A setting that couldn't be read is never compared as empty");
        try{ConfigPlan.Compare(before,Destination,Areas.Apps);throw new Exception("Missing apps accepted");}
        catch(InvalidDataException){check(true,"A snapshot without apps is never read as a tenant without apps");}
    }

    public static async Task<TenantConfig> DetailedFixture()
    {
        using var client=new HttpClient(new ConfigChecks());
        return await new Graph(client,_=>Task.FromResult("mock"),Tenant).Capture(Areas.All,default);
    }

    public static async Task Run(Action<bool,string> check)
    {
        CheckApps(check);
        var folder=AppContext.BaseDirectory;
        var brandingScript=ScriptExport.Build(Goal.ExportConfig,null,areas:Areas.Branding);
        check(brandingScript.Contains("[ValidateSet('branding')]") && !brandingScript.Contains("$Apply"),"Script honors selected sections");
        File.WriteAllText(Path.Combine(folder,"source.json"),Source.Serialize());
        File.WriteAllText(Path.Combine(folder,"destination.json"),Destination.Serialize());
        var fake=new ConfigChecks();
        using var client=new HttpClient(fake);
        var graph=new Graph(client,_=>Task.FromResult("fake"),Tenant);
        var live=await graph.Capture(Areas.All,default);
        check(live.Inventory.StartsWith("2 user flows") && live.Included==Areas.All && live.TenantName=="Contoso Test" && !live.Serialize().Contains("DO_NOT_EXPORT") && live.Serialize().Contains(FlowId.ToString())
            && live.Serialize().Contains("First name") && live.Serialize().Contains("includeApplications"),"Raw flow detail survives paging with secrets removed");
        File.WriteAllText(Path.Combine(folder,"detailed.json"),live.Serialize());
        fake.missingFile=true;
        try { await graph.Capture(Areas.Branding,default); throw new Exception("Partial capture silently saved"); }
        catch (InvalidDataException) { check(true,"Missing advertised asset blocks snapshot"); }
        fake.missingFile=false;
        var raw=Eeid.Archive.Snapshot.Parse(live.Serialize());
        var missing=raw.DeepClone();
        missing["flows"]!.AsArray().RemoveAt(0);
        var recreate=ConfigPlan.Compare(live,TenantConfig.Parse(missing.ToJsonString()),Areas.Flows);
        var payload=recreate.Rows.Single(r=>r.Action=="Create flow").Operation!.Payload!;
        check(payload.Contains("attributeCollectionPage") && !payload.Contains("conditions") && !payload.Contains(FlowId.ToString()),
            "Create flow restores page and definitions without source IDs or bindings");
        var reduced=raw.DeepClone();
        reduced["flows"]![0]!["onAttributeCollection"]!["attributes"]!.AsArray().RemoveAt(1);
        var additions=ConfigPlan.Compare(live,TenantConfig.Parse(reduced.ToJsonString()),Areas.Flows);
        check(additions.Rows.Single(r=>r.Action=="Add attribute").Operation!.Path!.EndsWith("/attributes/$ref"),
            "Missing built-in flow attribute uses a reference");
        var noFrench=raw.DeepClone();
        noFrench["branding"]!["localizations"]!.AsArray().Clear();
        noFrench["branding"]!["assets"]!.AsArray().RemoveAt(0);
        var localePlan=ConfigPlan.Compare(live,TenantConfig.Parse(noFrench.ToJsonString()),Areas.Branding);
        check(localePlan.Rows.Where(r=>r.Writable).Select(r=>r.Action).SequenceEqual(["Create locale","Update","Upload"]),
            "Create missing localization before localized settings and assets");
        var wrongPath=raw.DeepClone();
        wrongPath["branding"]!["localizations"]![0]!["id"]="../users";
        try { TenantConfig.Parse(wrongPath.ToJsonString()); throw new Exception("Untrusted locale accepted"); }
        catch (InvalidDataException) { check(true,"Reject untrusted localization route"); }
        var assets=raw["branding"]!["assets"]!.AsArray();
        check(assets.Count==3 && raw["branding"]!["localizations"]![0]!["signInPageText"]!.ToString()=="Bienvenue",
            "Localized branding, logos and CSS embedded");
        var css=assets.Single(a=>a!["field"]!.ToString()=="customCSS")!;
        var updated=System.Text.Encoding.UTF8.GetBytes("body { color: teal; }");
        css["base64"]=Convert.ToBase64String(updated);
        try { TenantConfig.Parse(raw.ToJsonString()); throw new Exception("Corrupt stream accepted"); }
        catch (InvalidDataException) { check(true,"Reject mismatched asset digest"); }
        css["sha256"]=Eeid.Archive.Snapshot.Hash(updated);
        css["size"]=updated.Length;
        var revised=TenantConfig.Parse(raw.ToJsonString().Replace("First name","Preferred name").Replace("Bienvenue","Bonjour")
            .Replace("https://example.org/terms","https://example.org/updated").Replace("Customers","Renamed"));
        var restore=ConfigPlan.Compare(revised,live,Areas.All);
        check(restore.Rows.Any(r=>r.Action=="Upload") && restore.Rows.Any(r=>r.Writable && r.Setting.Contains("onAttributeCollection"))
            && restore.Rows.Any(r=>r.Writable && r.Setting.Contains("displayName")),"Same-tenant snapshot restores renamed flow by ID and full attribute page");
        await graph.ApplyConfig(restore,default);
        check(fake.files.Single().Bytes.SequenceEqual(updated) && fake.writes.Any(w=>w.Path.EndsWith("/localizations/fr-FR")) &&
            fake.writes.Any(w=>w.Body.TryGetProperty("onAttributeCollection",out var page) &&
            page.GetProperty("attributeCollectionPage").GetProperty("views")[0].GetProperty("inputs").GetArrayLength()==2),
            "Restore writes binary streams, localized text and complete ordered flow inputs");
        fake.writes.Clear();
        var foreign=TenantConfig.Parse(revised.Serialize().Replace("Renamed","Customers").Replace(Tenant.ToString(),Guid.NewGuid().ToString()));
        var cross=ConfigPlan.Compare(foreign,live,Areas.All);
        check(cross.Rows.Any(r=>r.Setting.EndsWith("customCSS") && r.Action=="Manual") &&
            cross.Rows.Any(r=>r.Setting.EndsWith("customTermsOfUseUrl") && r.Action=="Manual"),
            "Cross-tenant restore holds CSS and external URLs for review");
        var source=TenantConfig.Parse(Source.Serialize());
        var plan=ConfigPlan.Compare(source,live,Areas.All);
        check(plan.Rows.Where(r=>r.Writable).Select(r=>r.Action+" "+r.Setting).Order().SequenceEqual(["Create flow Registration","Update Customers / onInteractiveAuthFlowStart","Update Default / backgroundColor","Update Default / usernameHintText","Update state"]) &&
            plan.Rows.Any(r=>r.Setting=="Test only" && r.Action=="Preserve"),"Only changed settings are written and flows that exist only in the destination are kept");
        check(ConfigPlan.Compare(live,TenantConfig.Parse(live.Serialize()),Areas.All).Writes==Areas.None,"Same configuration is a no-op");
        var otherWay=TenantConfig.Parse(live.Serialize().Replace("\"id\": \"EmailPassword-OAUTH\"","\"id\": \"EmailOtpSignup-OAUTH\""));
        check(otherWay.Serialize()!=live.Serialize() && !ConfigPlan.Compare(source,otherWay,Areas.Flows).Rows.Any(r=>r.Writable && r.Setting.StartsWith("Customers / on")),"A flow with another sign-in method is never patched");
        foreach (var invalid in new[]{"{\"version\": 1,\"tenantId\": \"22222222-2222-2222-2222-222222222222\",\"tenantName\": \"Other\",\"flows\": []}","[]","","{}",
            Source.Serialize().Replace("\"version\":3","\"version\":4"),Source.Serialize().Replace("\"version\":3","\"version\":3,\"version\":3")})
        {
            try { TenantConfig.Parse(invalid); throw new Exception("Invalid snapshot accepted"); }
            catch (InvalidDataException) { check(true,"Refuse a snapshot in another format, a damaged one or an unclear one"); }
        }
        fake.changed=true;
        try { await graph.ApplyConfig(plan,default); throw new Exception("Stale plan accepted"); }
        catch (InvalidDataException) { check(fake.writes.Count==0,"Changed destination blocks writes"); }
        fake.changed=false;
        await graph.ApplyConfig(plan,default);
        check(fake.writes.Count==5 && fake.files.Count==1 && plan.Rows.Where(r=>r.Writable).All(r=>r.Result=="Applied"),"Apply reviewed configuration only");
        check(fake.writes.Single(w=>w.Method=="POST").Body is var made && !made.TryGetProperty("conditions",out _) && made.GetProperty("displayName").GetString()=="Registration","A flow is created without the other tenant's apps");
        check(fake.writes.Single(w=>w.Path.EndsWith("/authenticationEventsFlows/"+FlowId)).Body.GetProperty("onInteractiveAuthFlowStart").GetProperty("isSignUpAllowed").GetBoolean()==false,"A matching flow is updated by the destination's own ID");
        check(fake.writes.Where(w=>w.Path.EndsWith("/branding")).All(w=>w.Body.EnumerateObject().Count()==1) && fake.writes.Single(w=>w.Path.EndsWith("/email")).Body.EnumerateObject().Count()==2,"Each update sends one setting");
        fake.absent=true;
        var noBrand=await graph.Capture(Areas.Branding,default);
        check(ConfigPlan.Compare(source,noBrand,Areas.Branding).Rows.First(r=>r.Writable) is {Action:"Create locale",Setting:"fr-FR"},"Without any branding, adding a language comes first, because Entra makes the default with it");
        var plain=System.Text.Json.Nodes.JsonNode.Parse(source.Json)!;
        plain["branding"]!["localizations"]=new System.Text.Json.Nodes.JsonArray();
        plain["branding"]!["assets"]=new System.Text.Json.Nodes.JsonArray([..plain["branding"]!["assets"]!.AsArray().Where(a=>a!["locale"]!.ToString()=="0").Select(a=>a!.DeepClone())]);
        check(ConfigPlan.Compare(TenantConfig.Parse(plain.ToJsonString()),noBrand,Areas.Branding).Writes==Areas.None,"Without any branding and languages, the default is set up in Entra");
        fake.absent=false; fake.deny=true;
        try { await graph.Capture(Areas.Branding,default); throw new Exception("Missing access treated as absent"); }
        catch (GraphError e) { check(e.Status==403,"Denied reads stop capture"); }
    }
}
