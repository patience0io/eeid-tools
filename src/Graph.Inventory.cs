using System.Text.Json.Nodes;
using Eeid.Archive;

namespace Eeid;

public sealed partial class Graph
{
    Func<string,CancellationToken,Task<string>>? inventoryToken;
    internal string[] Domains {get;private set;}=[];
    string[] signInDomains=[];
    internal const string Apps="Applications", Providers="Identity providers", Listeners="Event listeners", Attributes="Custom attributes",
        ExtensionsArea="Custom extensions", Flows="User flows", Branding="Branding", Themes="Themes", ThemeLinks="Theme assignments", EmailPolicy="Email policy";

    internal async Task<UpdateField[]> FindAttributes(CancellationToken ct,bool interactive=true)
    {
        Graph client=this;
        if(interactive)
        {
            if(authorize!=null) await authorize(["Organization.Read.All","Application.Read.All"],ct);
            await VerifyTenant(ct);
        }
        else if(inventoryToken!=null) client=new Graph(http,cancel=>inventoryToken("Application.Read.All",cancel),expected);
        List<JsonNode> registrations=[];
        await foreach(var entry in client.Pages("applications?$select=id,appId,displayName&$filter=startswith(displayName,'b2c-extensions-app')",ct))
            registrations.Add(JsonNode.Parse(entry.GetRawText())!);
        return await client.StoreFields(registrations,ct);
    }

    async Task<UpdateField[]> StoreFields(IEnumerable<JsonNode> apps,CancellationToken ct)
    {
        var stores=apps.Where(a=>AppOwnership.IsStoreName(Text(a["displayName"]))).ToArray();
        if(stores.Length==0) return [];
        if(stores.Length!=1 || !Guid.TryParse(Id(stores[0]),out var obj) || obj==Guid.Empty ||
            !Guid.TryParse(Text(stores[0]["appId"]),out var owner) || owner==Guid.Empty)
            throw new System.IO.InvalidDataException("Cannot identify a unique b2c-extensions-app. Check App registrations.");
        return await Extensions(owner,ct);
    }

    // The smallest of these that the registration has.
    string CountScope(string[] scopes)=>scopes.FirstOrDefault(s=>Known(s))??scopes[0];

    internal async Task<Inventory> Discover(Action<string> progress,CancellationToken ct,bool helpDesk=false,bool labOnly=false,bool export=false)
    {
        await VerifyTenant(ct);
        List<InventoryItem> items=[];
        Dictionary<string,string> issues=[];
        items.Add(new("Directory","tenant","Tenant","External ID",new(){
            ["Default domain"]=Tenant.Issuer,["Verified domains"]=string.Join("\n",Domains)}));
        if(!helpDesk && !labOnly && !export)
            try
            {
                progress(SignInDesign.Preview);
                if(await ReadModernUx(ct) is bool on)items[0].Fields[SignInDesign.Preview]=on?"On":"Off";
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Exception){} // Undocumented setting. The banner asks the user to check Entra.
        async Task Read(string area,string scope,Func<Graph,Task> action)
        {
            ct.ThrowIfCancellationRequested();
            // A snapshot of apps only reads what an app can use.
            if(export && area is ("Users" or "Groups" or Attributes or EmailPolicy or Branding))return;
            if(labOnly && area is not ("Registrations" or "Enterprise apps" or Flows))return;
            if(helpDesk && area is not ("Users" or "Groups" or "Registrations" or "Enterprise apps" or Flows or Attributes))return;
            progress(area);
            try
            {
                // Isolate optional silent permissions from the active workflow's token scope.
                var client=inventoryToken==null ? this : new Graph(http,cancel=>inventoryToken(scope,cancel),expected){Tenant=Tenant};
                await action(client);
                return;
            }
            catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
            catch(Microsoft.Identity.Client.MsalUiRequiredException){issues[area]="Check consent for "+scope;}
            catch(GraphError ex) when(ex.Status is 401 or 403){issues[area]=$"Check {scope} and your directory role ({ex.Status})";}
            catch(GraphError ex){issues[area]=$"Graph HTTP {ex.Status} · "+(ex.Status is 400 or 404 or 501?"May be unsupported":"Retry refresh");}
            catch(Exception){issues[area]="Incomplete response or connection error. Retry refresh.";}
            items.RemoveAll(i=>i.Area==area);
        }
        async Task<List<JsonNode>> List(Graph client,string path,bool beta=false)
        {
            List<JsonNode> list=[];
            await foreach(var entry in client.Pages(path,ct,beta)) list.Add(JsonNode.Parse(entry.GetRawText())!);
            return list;
        }
        foreach(string area in new[]{"Users","Groups"})
            await Read(area,CountScope(area=="Users"?["User.ReadBasic.All","User.Read.All"]:["Group.ReadBasic.All","GroupMember.Read.All"]),async client=>{
                string path=area.ToLowerInvariant();
                long total=0;
                try
                {
                    var page=await client.GroupRead(path+"?$count=true&$select=id&$top=1",ct);
                    if(page.TryGetProperty("@odata.count",out var count)){total=count.GetInt64();path="";}
                }
                catch(GraphError e) when(e.Status is 400 or 501){}
                if(path!="") await foreach(var _ in client.Pages(path+"?$select=id&$top=999",ct))
                {
                    if(++total%1000==0) progress($"{area} · {total:N0} counted");
                }
                items.Add(new(area,area,area,"Count",new(){["Total"]=total.ToString()}));
            });

        List<JsonNode> apps=[],principals=[],flows=[],listeners=[];
        string registrationsPath=helpDesk?"applications?$select=id,appId,displayName,web,spa,publicClient,signInAudience,requiredResourceAccess":
            "applications?$select=id,appId,displayName,signInAudience,web,spa,publicClient,identifierUris,requiredResourceAccess,keyCredentials,passwordCredentials,appRoles,api,groupMembershipClaims,isFallbackPublicClient";
        await Read("Registrations","Application.Read.All",async client=>{
            if(helpDesk){apps=await List(client,registrationsPath);return;}
            try { apps=await List(client,registrationsPath+",nativeAuthenticationApisEnabled,isDisabled"); }
            catch(GraphError e) when(e.Status is 400 or 501){apps=await List(client,registrationsPath);}
        });
        if(issues.TryGetValue("Registrations",out var appIssue)) issues[Attributes]=appIssue;
        else await Read(Attributes,"Application.Read.All",async client=>{
            try
            {
                foreach(var field in await client.StoreFields(apps,ct))
                    items.Add(new(Attributes,field.Name,field.Name[43..],field.Type,new(){
                        ["Store client ID"]=field.AppId.ToString(),["Usage"]="Update users and smart groups · single-value user attribute"}));
            }
            catch(System.IO.InvalidDataException ex){issues[Attributes]=ex.Message;}
        });
        await Read("Enterprise apps","Application.Read.All",async client=>principals=await List(client,
            helpDesk?"servicePrincipals?$select=id,appId,displayName,servicePrincipalType,preferredSingleSignOnMode,accountEnabled,appRoleAssignmentRequired,loginUrl,replyUrls,appOwnerOrganizationId":
            "servicePrincipals?$select=id,appId,displayName,servicePrincipalType,preferredSingleSignOnMode,accountEnabled,appRoleAssignmentRequired,loginUrl,logoutUrl,replyUrls,servicePrincipalNames,preferredTokenSigningKeyThumbprint,keyCredentials,passwordCredentials,appOwnerOrganizationId,applicationTemplateId,samlSingleSignOnSettings"));
        if(issues.ContainsKey("Registrations") || issues.ContainsKey("Enterprise apps"))
        {
            issues[Apps]="Incomplete inventory. "+(issues.GetValueOrDefault("Registrations")??issues["Enterprise apps"]);
            issues.Remove("Registrations");
            issues.Remove("Enterprise apps");
        }
        await Read(Flows,"EventListener.Read.All",async client=>{
            string json=await Snapshot.Capture(Tenant.Id,Tenant.Name,["flows"],
                // The inventory reads the names of apps and providers itself.
                (kind,path)=>kind.StartsWith("try ")?Task.FromResult("!0"):client.ReadSnapshot(kind,path,ct));
            flows=JsonNode.Parse(json)!["flows"]!.AsArray().OfType<JsonNode>().ToList();
        });
        await Read(Listeners,"EventListener.Read.All",async client=>
            // Theme assignments are listeners too. They are shown with the themes instead.
            listeners=(await List(client,ListenerRoot)).Where(l=>TypeName(l)!=ThemeEvent).ToList());
        await Read(Providers,"IdentityProvider.Read.All",async client=>{
            foreach(var provider in await List(client,"identity/identityProviders"))
            {
                var id=Id(provider);
                items.Add(new(Providers,id,Name(provider),TypeName(provider),new(){
                    ["Provider type"]=Text(provider["identityProviderType"]),["Issuer"]=Address(provider["issuer"]),
                    ["Client ID"]=Text(provider["clientId"]),["Domain"]=Text(provider["domain"]),
                    ["User flows"]=Links(Flows,flows.Where(f=>ProviderIds(f).Contains(id)).Select(Name))}));
            }
        });
        await Read(ExtensionsArea,"CustomAuthenticationExtension.Read.All",async client=>{
            foreach(var extension in await List(client,"identity/customAuthenticationExtensions"))
            {
                var id=Id(extension);
                items.Add(new(ExtensionsArea,id,Name(extension),TypeName(extension),new(){
                    ["Endpoint host"]=Uri.TryCreate(Text(extension["endpointConfiguration"]?["targetUrl"]),UriKind.Absolute,out var url)?url.Host:"",
                    ["Authentication"]=TypeName(extension["authenticationConfiguration"]),
                    ["User flows"]=Links(Flows,flows.Where(f=>Handlers(f).Any(h=>h.id==id)).Select(Name)),
                    ["Event listeners"]=Links(Listeners,listeners.Where(l=>ExtensionId(l)==id).Select(Name))}));
            }
        });
        await Read(EmailPolicy,"Policy.Read.AuthenticationMethod",async client=>{
            var policy=await client.GroupRead(EmailPath,ct);
            var node=JsonNode.Parse(policy.GetRawText())!;
            items.Add(new(EmailPolicy,"email","Email authentication",Text(node["state"]),new(){
                ["External email OTP"]=Text(node["allowExternalIdToUseEmailOtp"])}));
        });
        await Read(Branding,"Organization.Read.All",async client=>{
            var def=JsonNode.Parse(await client.ReadSnapshot("default",BrandPath,ct));
            if(def==null) return;
            void Brand(JsonNode data,string locale)
            {
                Dictionary<string,string> details=[];
                foreach(var key in new[]{"backgroundColor","headerBackgroundColor","signInPageText","usernameHintText","customAccountDisplayName","customCannotAccessYourAccountText"})
                    if(data[key] is JsonValue) details[key]=Text(data[key]);
                foreach(var key in new[]{"loginPageTextVisibilitySettings","loginPageLayoutConfiguration"})
                    if(data[key] is JsonObject settings)
                        foreach(var pair in settings)
                            if(pair.Value is JsonValue value && (value.TryGetValue<bool>(out _) || pair.Key=="layoutTemplateType"))
                                details[pair.Key]=Text(value);
                details["Asset references"]=Join(Snapshot.Streams.Where(s=>data[s+"RelativeUrl"]!=null || data[s+"@odata.mediaReadLink"]!=null));
                items.Add(new(Branding,locale,locale=="0"?"Company default":locale,locale=="0"?"Default":"Localization",details));
            }
            Brand(def,"0");
            foreach(var locale in await List(client,BrandPath+"/localizations"))
            {
                string id=Snapshot.Locale(locale["id"]);
                if(id!="0") Brand(JsonNode.Parse((await client.GroupRead(BrandPath+"/localizations/"+id,ct)).GetRawText())!,id);
            }
        });
        await Read(Themes,"OrganizationalBranding.Read.All",async client=>{
            foreach(var theme in (await client.ListThemes(ct)).Select(t=>JsonNode.Parse(t.GetRawText())!))
                items.Add(new(Themes,Id(theme),Text(theme["name"],Id(theme)),"Theme",new(){["Default theme"]=Text(theme["isDefaultTheme"]),
                    [SignInDesign.Field]=await client.ThemeDesign(Id(theme),ct)}));
        });

        List<ThemeUse> uses=[];
        await Read(ThemeLinks,"EventListener.Read.All",async client=>uses=await client.ReadThemeUses(ct));

        string Links(string area,IEnumerable<string> names)=>issues.ContainsKey(area)?"Unavailable":Join(names,"None listed");
        var registrations=apps.ToLookup(a=>Text(a["appId"]),StringComparer.OrdinalIgnoreCase);
        var enterprise=principals.Where(s=>Text(s["servicePrincipalType"])!="ManagedIdentity").ToLookup(a=>Text(a["appId"]),StringComparer.OrdinalIgnoreCase);
        var ids=registrations.Concat(enterprise).Select(g=>g.Key).Distinct(StringComparer.OrdinalIgnoreCase).Where(k=>Guid.TryParse(k,out _));
        string Describe(string area,string id)=>items.FirstOrDefault(i=>i.Area==area && i.Id.Equals(id,StringComparison.OrdinalIgnoreCase)) is {} match
            ? match.Name+"  ·  "+id : id;
        foreach(var id in ids)
        {
            var app=registrations[id].FirstOrDefault();
            var sp=enterprise[id].FirstOrDefault();
            var related=flows.Where(f=>AppIds(f).Contains(id,StringComparer.OrdinalIgnoreCase)).ToList();
            var mode=Text(sp?["preferredSingleSignOnMode"]).ToLowerInvariant();
            var native=Text(app?["nativeAuthenticationApisEnabled"],"Not returned");
            Dictionary<string,string> fields=new(){
                ["Native authentication APIs"]=native,
                ["Sign-in experience"]=native=="all"?"Native APIs enabled. Verify embedded screens and browser fallback in the client.":
                    mode=="saml"?"SAML browser redirect. Verify the hosted experience.": "Verify hosted pages, embedded native screens or a separate BYO UX site in the client.",
                ["Ownership"]=AppOwnership.Classify(id,Text(sp?["appOwnerOrganizationId"]),Tenant.Id,app!=null),
                ["Owner tenant"]=Text(sp?["appOwnerOrganizationId"]),
                ["Application template"]=Text(sp?["applicationTemplateId"]),
                ["SAML relay state"]=Address(sp?["samlSingleSignOnSettings"]?["relayState"]),
                ["Public client fallback"]=Text(app?["isFallbackPublicClient"]),
                ["Group claims"]=Text(app?["groupMembershipClaims"]),
                ["App roles"]=Join(ArrayOf(app?["appRoles"]).Select(r=>Text(r["value"])+" · "+Id(r))),
                ["Exposed API scopes"]=Join(ArrayOf(app?["api"]?["oauth2PermissionScopes"]).Select(r=>Text(r["value"])+" · "+Id(r))),
                ["Application object"]=Text(app?["id"]),["Enterprise object"]=Text(sp?["id"]),
                ["Registration name"]=Text(app?["displayName"]),["Enterprise name"]=Text(sp?["displayName"]),
                ["Audience"]=Text(app?["signInAudience"]),["Enabled"]=Text(sp?["accountEnabled"]),
                ["ID token implicit grant"]=Text(app?["web"]?["implicitGrantSettings"]?["enableIdTokenIssuance"]),
                ["Access token implicit grant"]=Text(app?["web"]?["implicitGrantSettings"]?["enableAccessTokenIssuance"]),
                ["Assignment required"]=Text(sp?["appRoleAssignmentRequired"]),["Reported SSO mode"]=mode==""?"Not specified":mode,
                ["User flows"]=Links(Flows,related.Select(Name)),
                ["Event listeners"]=Links(Listeners,listeners.Where(l=>AppIds(l).Contains(id,StringComparer.OrdinalIgnoreCase)).Select(Name)),
                ["Web redirects"]=Addresses(app?["web"]?["redirectUris"]),["SPA redirects"]=Addresses(app?["spa"]?["redirectUris"]),
                ["Public client redirects"]=Addresses(app?["publicClient"]?["redirectUris"]),
                ["Reply URLs"]=Addresses(sp?["replyUrls"]),["Identifier URIs"]=Addresses(app?["identifierUris"]),
                ["Service principal names"]=Addresses(sp?["servicePrincipalNames"]),
                ["Login URL"]=Address(sp?["loginUrl"]),["Logout URL"]=Address(sp?["logoutUrl"]??app?["web"]?["logoutUrl"]),
                ["Signing thumbprint"]=Text(sp?["preferredTokenSigningKeyThumbprint"]),
                ["Requested API permissions"]=Join(ArrayOf(app?["requiredResourceAccess"]).SelectMany(api=>ArrayOf(api["resourceAccess"])
                    .Select(p=>Text(api["resourceAppId"])+" · "+Text(p["type"])+" · "+Id(p))))};
            if(!helpDesk && !labOnly)fields["Theme"]=issues.ContainsKey(Themes)?"Unavailable":Links(ThemeLinks,uses.Where(u=>u.Apps.Contains(Guid.Parse(id)))
                .Select(u=>items.FirstOrDefault(i=>i.Area==Themes && SameTheme(i.Id,u.Theme))?.Name??u.Theme));
            var (kind,why)=AppKind.Read(fields);
            var parts=AppParts.Read(app,sp,kind,why);
            int expired=parts.Credentials.Count(c=>c.Expired),soon=parts.Credentials.Count(c=>c.Soon);
            foreach(var (record,origin) in new[]{(app,"Registration"),(sp,"Enterprise")})
                foreach(var (key,label) in new[]{("keyCredentials","certificates / keys"),("passwordCredentials","password credentials")})
                {
                    List<string> metadata=[];
                    foreach(var credential in ArrayOf(record?[key]))
                    {
                        var end=Text(credential["endDateTime"]);
                        metadata.Add($"{Text(credential["keyId"])}  {Text(credential["type"])} {Text(credential["usage"])}\n{Text(credential["startDateTime"])} → {end}");
                    }
                    if(metadata.Count>0) fields[origin+" "+label]=Join(metadata);
                }
            if(Text(app?["isDisabled"]).Equals("true",StringComparison.OrdinalIgnoreCase))fields["Deactivated"]="true";
            if(expired+soon>0) fields["Credential review"]=$"{expired} expired · {soon} due within 30 days";
            if(ConnectedClient!=Guid.Empty && Guid.Parse(id)==ConnectedClient)fields["EEID client"]="Active desktop registration";
            static bool Cut(JsonNode? node)=>node is JsonArray list?list.Any(Cut):Text(node).AsSpan().IndexOfAny('?','#')>=0;
            var row=new InventoryItem(Apps,id,Name((app??sp)!),kind,fields){Parts=parts,
                Shortened=[..new[]{("Web redirects",app?["web"]?["redirectUris"]),("SPA redirects",app?["spa"]?["redirectUris"]),("Public client redirects",app?["publicClient"]?["redirectUris"]),("Reply URLs",sp?["replyUrls"]),
                    ("Identifier URIs",app?["identifierUris"]),("Login URL",sp?["loginUrl"]),("Logout URL",sp?["logoutUrl"]??app?["web"]?["logoutUrl"])}.Where(p=>Cut(p.Item2)).Select(p=>p.Item1)],
                LabRedirect=ArrayOf(app?["publicClient"]?["redirectUris"]).Any(r=>Text(r) is "http://localhost" or "http://localhost/"),
                LabScopes=CustomerLab.OnlyOidc(app?["requiredResourceAccess"])};
            if(row.ExtensionStore)
            {
                fields.Remove("Sign-in experience");
                fields.Remove("Native authentication APIs");
                fields["Purpose"]="External ID stores custom user attributes here. Do not modify or delete this registration.";
                fields["Detection"]="Recognized by its local registration name. The client ID is unique to this tenant.";
                fields["Custom attributes"]=Links(Attributes,items.Where(i=>i.Area==Attributes).Select(i=>i.Name+" · "+i.Kind));
                row=row with{Kind="Extension store"};
            }
            else if(!row.SystemApp)
            {
                row=AppOwnership.IdentifyTool(row);
                var redirects=ArrayOf(app?["web"]?["redirectUris"]).Concat(ArrayOf(app?["spa"]?["redirectUris"]))
                    .Select(r=>Text(r)).ToArray();
                row=row with{SignIns=SignInRoute.Discover(row,Tenant,signInDomains,Text(sp?["loginUrl"]),Text(app?["web"]?["homePageUrl"]),
                    ArrayOf(sp?["replyUrls"]).Select(r=>Text(r)),redirects)};
            }
            items.Add(row);
        }
        foreach(var flow in flows)
        {
            var appIds=AppIds(flow).ToArray();
            var related=listeners.Where(l=>AppIds(l).Intersect(appIds,StringComparer.OrdinalIgnoreCase).Any()).ToList();
            items.Add(new(Flows,Id(flow),Name(flow),"User flow",new(){
                ["Fluent readiness"]=!ProviderIds(flow).Any()?"Unverified providers":
                    ProviderIds(flow).All(p=>p is FlowSpec.Password or FlowSpec.Otp)?"Local email providers only":"Review possible federation",
                ["Sign-up allowed"]=Text(flow["onInteractiveAuthFlowStart"]?["isSignUpAllowed"]),
                ["Applications"]=Join(appIds.Select(id=>Describe(Apps,id)),"None listed"),
                ["Identity providers"]=Join(ProviderIds(flow).Select(id=>Describe(Providers,id))),
                ["Attributes"]=Join(ArrayOf(flow["onAttributeCollection"]?["attributes"]).Select(Name)),
                ["Sign-up inputs"]=string.Join("\n",ArrayOf(flow["onAttributeCollection"]?["attributeCollectionPage"]?["views"] ??
                    flow["onAttributeCollection"]?["views"]).SelectMany(view=>
                    ArrayOf(view["inputs"]).Select(input=>string.Join(" · ",new[]{"attribute","label","inputType","required","hidden","editable"}
                        .Where(key=>input[key] is JsonValue && (key!="editable" || Text(input[key]).Equals("false",StringComparison.OrdinalIgnoreCase))).Select(key=>key+" = "+Text(input[key])))))),
                ["Flow extensions"]=Join(Handlers(flow).Select(h=>h.stage+" · "+Describe(ExtensionsArea,h.id))),
                ["Listeners sharing an app"]=Links(Listeners,related.Select(Name)),
                ["Extensions via shared apps"]=Links(Listeners,related.Select(ExtensionId).Where(x=>x!="").Select(id=>Describe(ExtensionsArea,id)))})
                {ProviderKeys=ProviderIds(flow).ToArray()});
        }
        foreach(var listener in listeners)
            items.Add(ListenerRow(listener,new(){
                ["Applications"]=Join(AppIds(listener).Select(id=>Describe(Apps,id)),"None explicitly listed"),
                ["Extension"]=Describe(ExtensionsArea,ExtensionId(listener)),["Priority"]=Text(listener["priority"])}));
        foreach(var theme in items.Where(i=>i.Area==Themes))
            theme.Fields["Applications"]=Links(ThemeLinks,uses.Where(u=>SameTheme(u.Theme,theme.Id)).SelectMany(u=>u.Apps).Select(a=>Describe(Apps,a.ToString())));
        var index=items.ToLookup(i=>(i.Area,i.Id.ToUpperInvariant()));
        void Link(string area,string key,string other,string otherId)
        {
            if(key=="" || otherId=="")return;
            var left=index[(area,key.ToUpperInvariant())];
            var right=index[(other,otherId.ToUpperInvariant())];
            if(left.Count()!=1 || right.Count()!=1)return;
            left.First().Related.Add(right.First());
            right.First().Related.Add(left.First());
        }
        foreach(var attribute in items.Where(i=>i.Area==Attributes))
            Link(Attributes,attribute.Id,Apps,attribute.Fields["Store client ID"]);
        foreach(var f in flows)
        {
            foreach(var app in AppIds(f))Link(Flows,Id(f),Apps,app);
            foreach(var provider in ProviderIds(f))Link(Flows,Id(f),Providers,provider);
            foreach(var (_,id) in Handlers(f))Link(Flows,Id(f),ExtensionsArea,id);
        }
        foreach(var listener in listeners)
        {
            foreach(var app in AppIds(listener))Link(Listeners,Id(listener),Apps,app);
            Link(Listeners,Id(listener),ExtensionsArea,ExtensionId(listener));
        }
        foreach(var use in uses)
            foreach(var app in use.Apps)Link(Themes,use.Theme,Apps,app.ToString());
        ct.ThrowIfCancellationRequested();
        return new(Tenant,DateTimeOffset.UtcNow,items.ToArray(),issues);
    }

    internal static InventoryItem ListenerRow(JsonNode listener,Dictionary<string,string> fields)
    {
        string type=TypeName(listener),handler=TypeName(listener["handler"]);
        var stage=type switch {
            "onInteractiveAuthFlowStartListener"=>"Start sign-in",
            "onAuthenticationMethodLoadStartListener"=>"Load authentication methods",
            "onAttributeCollectionListener"=>"Collect sign-up attributes",
            "onUserCreateStartListener"=>"Create user",
            _=>""};
        var custom=listener["handler"]?["customExtension"]!=null;
        var managed=stage!="" && handler==type[..^"Listener".Length]+"ExternalUsersSelfServiceSignUp";
        var group=custom?"Custom":managed?"Built-in":"Unclassified";
        fields["Listener type"]=type;
        fields["Handler"]=handler;
        fields["Detection"]=custom?"The handler references a custom authentication extension.":
            managed?"Microsoft built-in handler for a self-service sign-up flow. This identifies the handler, not its creator.":
            "No recognized handler returned. An unnamed listener alone cannot establish its origin.";
        string name=Text(listener["displayName"]);
        if(string.IsNullOrWhiteSpace(name)) name=stage!=""?stage:Id(listener);
        return new(Listeners,Id(listener),name,group,fields);
    }

    static string Text(JsonNode? value,string fallback="")=>value is JsonValue ? value.ToString():fallback;
    static string Id(JsonNode node)=>Text(node["id"]);
    static string Name(JsonNode node)=>Text(node["displayName"],Id(node));
    static string TypeName(JsonNode? node)=>Text(node?["@odata.type"],"Unspecified").Replace("#microsoft.graph.","");
    static IEnumerable<JsonNode> ArrayOf(JsonNode? node)=>(node as JsonArray)?.OfType<JsonNode>()??[];
    static IEnumerable<string> AppIds(JsonNode node)=>ArrayOf(node["conditions"]?["applications"]?["includeApplications"]).Select(a=>Text(a["appId"]));
    static IEnumerable<string> ProviderIds(JsonNode node)=>ArrayOf(node["onAuthenticationMethodLoadStart"]?["identityProviders"]).Select(Id);
    static string ExtensionId(JsonNode node)=>Text(node["handler"]?["customExtension"]?["id"]);
    static IEnumerable<(string stage,string id)> Handlers(JsonNode flow)
    {
        foreach(var name in new[]{"onAttributeCollectionStart","onAttributeCollectionSubmit","onAuthenticationMethodLoadStart","onInteractiveAuthFlowStart"})
            if(flow[name]?["customExtension"]?["id"] is JsonValue id) yield return (name,Text(id));
    }
    static string Join(IEnumerable<string> values,string fallback="")=>string.Join("\n",values.Where(s=>s!="").Distinct().Order(StringComparer.Ordinal).DefaultIfEmpty(fallback));
    static string Address(JsonNode? value)
    {
        var raw=Text(value).Split('?','#')[0];
        return Uri.TryCreate(raw,UriKind.Absolute,out var uri) && uri.UserInfo!="" ? uri.Host : raw;
    }
    static string Addresses(JsonNode? values)=>Join(ArrayOf(values).Select(Address));
}
