using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Eeid;
using Eeid.Archive;

sealed class InventoryChecks:HttpMessageHandler
{
    readonly Guid tenant=Guid.NewGuid(),app=Guid.NewGuid(),flow=Guid.NewGuid(),samlClient=Guid.NewGuid();
    internal static readonly Guid GraphApi=Guid.Parse("00000003-0000-0000-c000-000000000000"),GraphObject=new(7,0,0,new byte[8]),
        ReadAll=Guid.Parse("df021288-bdef-4463-88db-98f22de89214"),WriteAll=Guid.Parse("62a82d76-70ea-41e2-9197-370581804d09"),ReadMe=Guid.Parse("e1fe6dd8-ba31-4d61-89e7-88639da4683d");
    bool deny;
    // What Graph preview addresses answer after Microsoft changed them.
    string? changed;
    int stores,schemaReads;
    readonly List<string> requests=[];
    readonly Guid store=Guid.NewGuid();
    int beta,writes;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var url=request.RequestUri!;
        if(request.Method!=HttpMethod.Get) writes++;
        if(url.AbsolutePath.StartsWith("/beta/")) beta++;
        string path=url.AbsolutePath[6..];
        requests.Add(path);
        if(changed!=null && url.AbsolutePath.StartsWith("/beta/"))return Task.FromResult(new HttpResponseMessage(changed==""?HttpStatusCode.BadRequest:HttpStatusCode.OK){
            Content=new StringContent(changed,System.Text.Encoding.UTF8,"application/json")});
        Task<HttpResponseMessage> Response(object data)=>Task.FromResult(new HttpResponseMessage {Content=JsonContent.Create(data)});
        Task<HttpResponseMessage> List(params object[] rows)=>Response(new{value=rows});
        if(path=="organization")return List(new{id=tenant,displayName="Contoso External",tenantType="CIAM",verifiedDomains=new[]{
            new{name="contoso.onmicrosoft.com",isDefault=false,isInitial=true},new{name="customers.example.org",isDefault=true,isInitial=false},
            new{name="other.onmicrosoft.com",isDefault=false,isInitial=false}}});
        if(path=="users" && request.Headers.GetValues("ConsistencyLevel").Single()=="eventual")
            return Response(new Dictionary<string,object>{{"@odata.count",2548}});
        if(path=="groups")return url.Query.Contains("$count")?Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)):List(new{id=1},new{id=2});
        if(path=="applications")
        {
            if(deny)return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
            if(stores>0)return List(Enumerable.Range(0,stores).Select(i=>(object)new{id=Guid.NewGuid(),appId=i==0?store:Guid.NewGuid(),
                displayName=AppOwnership.StoreName,web=new{implicitGrantSettings=new{enableIdTokenIssuance=true}}}).ToArray());
            return Response(new Dictionary<string,object>{
                ["value"]=new[]{new{id=tenant,appId=app,displayName="Customer portal",signInAudience="AzureADMyOrg",nativeAuthenticationApisEnabled="all",
                    web=new{redirectUris=new[]{"https://portal.example.org/redirect?token=OMIT","https://portal.example.org/signin"},
                        implicitGrantSettings=new{enableIdTokenIssuance=true}},
                    spa=new{redirectUris=new[]{"http://localhost:3000/"}},
                    requiredResourceAccess=new[]{new{resourceAppId=GraphApi,resourceAccess=new[]{new{id=ReadAll,type="Role"},new{id=ReadMe,type="Scope"}}},new{resourceAppId=samlClient,resourceAccess=new[]{new{id=store,type="Scope"}}}},
                    passwordCredentials=new[]{new{secretText="OMIT",hint="OMIT",keyId=flow,endDateTime="2020-01-01T00:00:00Z"}},
                    keyCredentials=new[]{new{key="OMIT",keyId=app,type="AsymmetricX509Cert",endDateTime="2040-01-01T00:00:00Z"}}}}});
        }
        if(path==$"applications(appId='{store}')/extensionProperties")
        {
            schemaReads++;
            var prefix=$"extension_{store:N}_";
            if(url.Query=="?page=2") return List(new{name=prefix+"Loyalty",dataType="Integer",targetObjects=new[]{"User"}});
            return Response(new Dictionary<string,object>{
                ["@odata.nextLink"]="https://graph.microsoft.com/v1.0/"+path+"?page=2",
                ["value"]=new object[]{
                    new{name=prefix+"Synced",dataType="String",targetObjects=new[]{"User"},isSyncedFromOnPremises=true},
                    new{name=prefix+"Multiple",dataType="Boolean",targetObjects=new[]{"User"},isMultiValued=true},
                    new{name=prefix+"Group",dataType="String",targetObjects=new[]{"Group"}},
                    new{name=$"extension_{tenant:N}_Wrong",dataType="Integer",targetObjects=new[]{"User"}}}});
        }
        if(path==$"servicePrincipals(appId='{GraphApi}')")return Response(new{id=GraphObject,appId=GraphApi,displayName="Microsoft Graph",
            appRoles=new[]{new{id=ReadAll,value="User.Read.All",displayName="Read all users' full profiles"},new{id=WriteAll,value="Group.ReadWrite.All",displayName="Read and write all groups"}},
            oauth2PermissionScopes=new[]{new{id=ReadMe,value="User.Read",adminConsentDisplayName="Sign in and read user profile"}}});
        if(path==$"servicePrincipals/{flow}/appRoleAssignments")return List(new{resourceId=GraphObject,appRoleId=ReadAll},new{resourceId=GraphObject,appRoleId=WriteAll});
        if(path==$"servicePrincipals/{flow}/oauth2PermissionGrants")return List(new{clientId=flow,consentType="AllPrincipals",resourceId=GraphObject,scope="openid  User.Read"});
        if(path==$"servicePrincipals/{flow}")return Response(new{id=flow,appId=app,displayName="Customer portal",accountEnabled=true,appRoleAssignmentRequired=false,
            servicePrincipalType="Application",appOwnerOrganizationId=tenant,appRoles=new[]{new{id=app,displayName="Support",isEnabled=true,allowedMemberTypes=new[]{"User"}}}});
        if(path==$"servicePrincipals/{flow}/appRoleAssignedTo")
            return List(new{id="direct",resourceId=flow,principalType="User",principalId=flow,principalDisplayName="Direct user",appRoleId=app},
                new{id="service",resourceId=flow,principalType="ServicePrincipal",principalId=app,principalDisplayName="Workload",appRoleId=app},
                new{id="role_a",resourceId=flow,principalType="Group",principalId=tenant,principalDisplayName="Portal support",appRoleId=app},
                new{id="role_b",resourceId=flow,principalType="Group",principalId=tenant,principalDisplayName="Portal support",appRoleId=Guid.Empty});
        if(path=="servicePrincipals")
        {
            if(url.Query=="?page=2")return List(new{appId=samlClient,displayName="Legacy SSO",appOwnerOrganizationId=tenant,preferredSingleSignOnMode="saml",
                replyUrls=new[]{"https://sso.example.org/acs"},samlSingleSignOnSettings=new{relayState="/portal?token=OMIT"}},
                new{appId=flow,displayName="Microsoft lookalike"}, new{appId=Guid.NewGuid(),servicePrincipalType="ManagedIdentity"},
                new{appId=Guid.NewGuid(),displayName="Platform service",appOwnerOrganizationId="F8CDEF31-A31E-4B4A-93E4-5F571E91255A"},
                new{appId="f0ae4899-d877-4d3c-ae25-679e38eea492",displayName="AAD App Management"});
            return Response(new Dictionary<string,object>{{"@odata.nextLink","https://graph.microsoft.com/v1.0/servicePrincipals?page=2"},
                {"value",new[]{new{id=flow,appId=app,displayName="Customer portal",preferredSingleSignOnMode="oidc",accountEnabled=true,appRoleAssignmentRequired=false,appOwnerOrganizationId=tenant}}}});
        }
        var conditions=new{applications=new{includeApplications=new[]{new{appId=app}}}};
        var f=new Dictionary<string,object>{{"id",flow},{"displayName","Customer sign-up"},{"@odata.type",Snapshot.FlowType},{"conditions",conditions},
            {"onAttributeCollectionStart",new{customExtension=new{id="ext"}}},
            {"onAuthenticationMethodLoadStart",new{identityProviders=new[]{new{id="provider"}}}},{"onInteractiveAuthFlowStart",new{isSignUpAllowed=true}}};
        if(path==Snapshot.Flows)return List(f);
        if(path==Snapshot.Flows+"/"+flow)return Response(f);
        if(path==Snapshot.Email)return Response(new{state="enabled"});
        if(path=="identity/identityProviders" && url.AbsolutePath.StartsWith("/beta/"))
            return List(new Dictionary<string,string>{{"id","provider"},{"displayName","Workforce"},{"clientSecret","OMIT"},
                {"@odata.type","#microsoft.graph.oidcIdentityProvider"},{"issuer","https://login.microsoftonline.com/contoso.onmicrosoft.com/v2.0"}});
        if(path=="identity/identityProviders")return List(new{id="provider",displayName="Customer ID",clientSecret="OMIT"});
        if(path.EndsWith("/identityProviders"))return deny ? Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)) : List(new{id="provider"});
        if(path=="identity/authenticationEventListeners" && url.AbsolutePath.StartsWith("/beta/"))
        {
            if(!Uri.UnescapeDataString(url.Query).Contains("isOf('microsoft.graph.onPageRenderStartListener')"))throw new Exception("Only theme listeners are read from the preview address");
            return List(new{id="look",handler=new{brandingTheme=new{id="fresh"}},conditions},new{id="empty",handler=new{brandingTheme=new{id="stream"}},conditions=new{applications=new{includeApplications=Array.Empty<object>()}}});
        }
        if(path=="identity/authenticationEventListeners")return List(new{id="listener",displayName="Claims",handler=new{customExtension=new{id="ext"}},conditions});
        if(path=="identity/customAuthenticationExtensions")return List(new{id="ext",displayName="Rewards",endpointConfiguration=new{targetUrl="https://example.org/OMIT?code=OMIT"}});
        if(path.EndsWith("/branding"))return Response(new{backgroundColor="#123456",bannerLogoRelativeUrl="logo"});
        if(path.EndsWith("/branding/localizations"))return List(new{id="0"},new{id="fr-FR"});
        if(path.EndsWith("/fr-FR"))return Response(new{id="fr-FR",signInPageText="Bienvenue"});
        if(path==$"organization/{tenant}")return Response(new{isFluentBrandingEnabled=true});
        if(path.EndsWith("/themes"))return List(new{id="theme",name="Summer",isDefaultTheme=true},new{id="fresh",name="Winter",isDefaultTheme=false},new{id="stream",name="Autumn",isDefaultTheme=false});
        if(path.EndsWith("/themes/fresh/localizations"))return List(new{locale="en-US",designTokensRelativeUrl="tokens"});
        if(path.EndsWith("/themes/stream/localizations") || path.EndsWith("/themes/theme/localizations"))return List(new{locale="en-US",signInPageText="Hi"});
        if(path.EndsWith("/themes/stream/localizations/en-US/designTokens"))return Response(new{lightTheme=new{}});
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }

    static void CheckDetails(Action<bool,string> check)
    {
        (string Kind,string Why) Kind(params (string Key,string Value)[] fields)=>AppKind.Read(fields.ToDictionary(f=>f.Key,f=>f.Value));
        var registered=("Application object",Guid.NewGuid().ToString());
        check(Kind(("Reported SSO mode","saml"),("Web redirects","https://a.example/acs")).Kind=="SAML" && Kind(("Reported SSO mode","Not specified"),("SPA redirects","http://localhost:1")).Kind=="OIDC" &&
            Kind(("User flows","Sign-up"),registered) is {Kind:"OIDC"} linked && linked.Why.Contains("user flow") && Kind(("User flows","None listed"),registered).Kind==AppKind.None && Kind(("User flows","Unavailable")).Kind==AppKind.Unreported,
            "The sign-in type says what is known and how");
        var registration=System.Text.Json.Nodes.JsonNode.Parse("""{"passwordCredentials":[{"keyId":"1","displayName":"CI","endDateTime":"2020-01-01T00:00:00Z"},{"keyId":"2","endDateTime":"2090-01-01T00:00:00Z"}]}""");
        var enterprise=System.Text.Json.Nodes.JsonNode.Parse("""{"keyCredentials":[{"keyId":"3","customKeyIdentifier":"X","usage":"Sign","endDateTime":"2020-02-01T00:00:00Z"},{"keyId":"4","customKeyIdentifier":"X","usage":"Verify","endDateTime":"2020-02-01T00:00:00Z"}],"passwordCredentials":[{"keyId":"3","customKeyIdentifier":"X","endDateTime":"2020-02-01T00:00:00Z"}]}""");
        var found=AppCredential.Read(registration,enterprise,true);
        check(found.Length==3 && found.Count(c=>c.Expired)==2 && found.Count(c=>c.Kind=="Signing certificate")==1 && found[0].Name=="CI","One signing certificate counts once, whatever entries Entra keeps for it");
        Guid api=Guid.NewGuid(),gone=Guid.NewGuid(),app=Guid.NewGuid(),me=Guid.NewGuid(),odd=Guid.NewGuid();
        var names=new ApiNames(Guid.NewGuid(),"Orders API",new(){[app]=("Orders.Read.All","Read all orders")},new(){[me]=("Orders.Read","Read your orders")});
        AppPermission[] asked=[new(api,me,false),new(api,app,true),new(gone,odd,true)];
        PermissionGroup[] Build(RoleGrant[]? granted,DelegatedGrant[]? delegated)=>PermissionGroup.Build(asked,id=>id==api?names:null,granted,delegated,id=>id==names.Object?names:null);
        var first=Build([],null);
        check(first.Length==2 && first[0] is {Api:"Orders API",Note:""} && first[0].Rows.Select(r=>(r.Name,r.Consent)).SequenceEqual([("Orders.Read.All","Not granted"),("Orders.Read","Requested")]) && first[1].Note=="Not found in this tenant" && first[1].Rows[0].Name==odd.ToString(),
            "Permissions are grouped by API, and an unknown one keeps its ID");
        check(Build([new(names.Object,app)],[new(names.Object,false,["orders.read"]),new(names.Object,false,["Orders.Read"])])[0].Rows.Select(r=>r.Consent).SequenceEqual(["Granted","For 2 people"]) && Build(null,[])[0].Rows.Select(r=>r.Consent).SequenceEqual(["Not checked","Not granted"]),
            "Consent is never shown as granted without a grant");
        check(new AccessCount(0,0,false).Text.StartsWith("Nobody") && new AccessCount(2,0,false).Text=="2 groups can sign in" && new AccessCount(1,1000,true).Text=="1 group and more than 1,000 people can sign in","The access sentence counts groups and people");
    }

    internal static async Task<(Graph,Inventory)> Run(Action<bool,string> check)
    {
        var handler=new InventoryChecks();
        var pilotHandler=new InventoryChecks();
        var pilotGraph=new Graph(new HttpClient(new Graph.Watch(pilotHandler)),_=>Task.FromResult("fixture"),pilotHandler.tenant);
        var standard=await pilotGraph.DiscoverSignIn(default);
        check(pilotHandler.beta==0 && standard.Status(SignInKind.Workforce)=="Unable to verify","No silent provider preview requests");
        var pilotCatalog=await pilotGraph.DiscoverSignIn(default,true);
        var selected=pilotCatalog.Choices(SignInKind.Workforce).Single();
        check(pilotCatalog.Compatible(selected).Single().Id==pilotHandler.flow && selected.WorkforceDomain=="contoso.onmicrosoft.com" &&
            !JsonSerializer.Serialize(pilotCatalog).Contains("OMIT"),"Associate provider by ID and discard secret fields");
        await pilotGraph.VerifyFederation(new(pilotHandler.tenant,pilotHandler.flow,selected,true),default);
        pilotHandler.deny=true;
        var denied=await pilotGraph.DiscoverSignIn(default,true);
        check(denied.Status(SignInKind.Workforce)=="Unable to verify" && pilotHandler.writes==0,"Denied flow read cannot verify federation");
        var graph=new Graph(new HttpClient(new Graph.Watch(handler)),_=>Task.FromResult("fixture"),handler.tenant){ConnectedClient=Guid.NewGuid()};
        var data=await graph.Discover(_=>{},default);
        foreach(var answer in new[]{"","{}","[]","null","<html/>","""{"value":null}""","""{"value":"text"}""","""{"value":[{"id":5,"locale":[],"name":{}}],"isFluentBrandingEnabled":"yes"}"""})
        {
            handler.changed=answer;
            var after=await graph.Discover(_=>{},default);
            string[] areas=[Graph.Apps,Graph.Flows,Graph.Providers,Graph.Listeners,Graph.EmailPolicy,"Users","Groups"];
            check(areas.All(a=>!after.Issues.ContainsKey(a) && after.In(a).Count()==data.In(a).Count()) && !after.In("Directory").Single().Fields.ContainsKey(SignInDesign.Preview) &&
                (after.Issues.ContainsKey(Graph.Themes) || after.In(Graph.Themes).All(t=>t.UxTag!=SignInDesign.Modern)),
                "Everything else still loads when a preview address answers "+(answer==""?"with an error":answer));
        }
        handler.changed=null;
        handler.requests.Clear();
        check(AppOwnership.Classify("14d82eec-204b-4c2f-b7e8-296a70dab67e",Guid.NewGuid().ToString(),handler.tenant,false)==AppOwnership.Microsoft,"Microsoft Graph Command Line Tools recognized by ID");
        check(data.In(Graph.Apps).Single(x=>x.Kind=="OIDC").Fields["Native authentication APIs"]=="all" &&
            data.In(Graph.Flows).Single().Fields["Fluent readiness"].Contains("federation"),"Detect native capability and flag non-email providers");
        check(data.Issues.Count==0 && handler.writes==0 && data.In("Directory").Single().Fields[SignInDesign.Preview]=="On","Every refresh reads themes and the modernized UX setting without writes");
        var designs=data.In(Graph.Themes).ToDictionary(t=>t.Name,t=>t.UxTag);
        check(designs["Summer"]==SignInDesign.Legacy && designs["Winter"]==SignInDesign.Modern && designs["Autumn"]==SignInDesign.Modern &&
            data.In(Graph.Branding).All(b=>b.UxTag==SignInDesign.Legacy),"Company branding and classic themes are legacy. Themes with modern styling are modern");
        check(data.In("Users").Single().Fields["Total"]=="2548" && data.In("Groups").Single().Fields["Total"]=="2","Inventory count and ID-only fallback");
        var apps=data.In(Graph.Apps).Where(a=>!a.FirstParty).ToArray();
        check(data.In(Graph.Apps).Count(a=>a.FirstParty)==2 && apps.Single(a=>a.Kind==AppKind.Unreported).Fields["Ownership"]==AppOwnership.Unknown,
            "Microsoft owner and published IDs recognized without trusting display names");
        check(apps.Length==3 && apps.Single(i=>i.Kind=="OIDC").Fields["User flows"]=="Customer sign-up" &&
            apps.Any(i=>i.Kind=="SAML") && apps.Any(i=>i.Kind==AppKind.Unreported),"Inventory merge, pagination and unspecified protocol");
        var themed=apps.Single(i=>i.Kind=="OIDC");
        check(themed.Fields["Theme"]=="Winter" && themed.Related.Single(r=>r.Area==Graph.Themes).Name=="Winter" && apps.Single(i=>i.Kind=="SAML").Fields["Theme"]=="None listed" &&
            data.In(Graph.Themes).Single(t=>t.Name=="Winter").Related.Single()==themed && data.In(Graph.Themes).Select(t=>t.Hint).SequenceEqual(["Default for apps without their own","1 app","Not used by an app"]),
            "Apps name their theme, and themes name their apps");
        CheckDetails(check);
        check(data.In(Graph.Flows).Single().Related.Count==3 && data.In(Graph.Flows).Single().Fields["Flow extensions"].Contains("Rewards") && data.In(Graph.Providers).Single().Detail.Contains("Customer sign-up"),
            "Inventory follows flow, provider and app listener links");
        string json=JsonSerializer.Serialize(data.Items.Select(i=>i.Fields));
        check(!json.Contains("OMIT") && json.Contains("expired"),"Inventory excludes credential values, keys, URL queries and extension endpoints");
        var kept=await graph.Capture(Areas.Apps,default);
        check(kept.Included==Areas.Apps && kept.Inventory=="3 apps" && !kept.Json.Contains("OMIT") && !kept.Json.Contains("expired") && handler.writes==0,"A snapshot of only apps reads them and leaves out credentials: "+kept.Inventory);
        var saved=System.Text.Json.Nodes.JsonNode.Parse(kept.Json)!["apps"]!.AsArray().Single(a=>a!["name"]!.ToString()=="Customer portal")!;
        string Part(System.Text.Json.Nodes.JsonNode from,string name)=>from["settings"]![name]?.ToString()??"";
        check(Part(saved,AppList.Groups)=="Portal support · Default access\nPortal support · Support" && Part(saved,AppList.People)=="1" && Part(saved,"Theme")=="Winter" && Part(saved,AppList.Asked).Contains("Microsoft Graph · User.Read.All · Application") &&
            Part(saved,AppList.Granted).Contains("Group.ReadWrite.All") && Part(saved,AppList.Methods)=="Customer ID" && Part(saved,AppList.Extensions)=="Rewards" && Part(saved,"App roles")=="" && !kept.Json.Contains("Direct user") && kept.OnlyApp==null,
            "Every app in a snapshot has its groups, theme and permission names, and never a person's name");
        check(!AppList.Holds(saved).Contains(AppList.Mfa) && !AppList.Holds(saved).Contains(AppList.Credentials) && saved["shortened"]!.AsArray().Single()!.ToString()=="Web redirects","A snapshot says what it didn't read and where an address was shortened");
        var alone=await graph.Capture(Areas.Apps,default,only:new(handler.app.ToString(),"Customer portal",true,true));
        var single=System.Text.Json.Nodes.JsonNode.Parse(alone.Json)!["apps"]!.AsArray().Single()!;
        check(alone.OnlyApp=="Customer portal" && Part(single,AppList.Delegated)=="Microsoft Graph · User.Read · Everyone\nMicrosoft Graph · openid · Everyone" && Part(single,AppList.Credentials).Contains("Client secret · expired 2020-01-01") && !alone.Json.Contains("OMIT") &&
            single["unread"]![AppList.Mfa]!.ToString().Contains("Policy.Read.All") && single["about"]!["App registration"]!.ToString()==handler.tenant.ToString() && handler.writes==0,"One app can be saved with its consent, secret end dates and IDs. MFA says why it's missing");
        check(ConfigPlan.Compare(alone,kept,Areas.Apps) is {Rows:[{Comparison:"Same",Setting:"Customer portal"}]} near && near.Skipped.Contains(AppList.Mfa) && near.Skipped.Contains(AppList.Credentials) && !near.Skipped.Contains("Theme"),"A one-app snapshot is compared with only that app, and only on what both sides know");
        var byName=await graph.Capture(Areas.Apps,default,only:new(Guid.NewGuid().ToString(),"legacy sso",false,false));
        check(byName.OnlyApp=="Legacy SSO" && ConfigPlan.Compare(alone,byName,Areas.Apps).Rows.Any(r=>r.Setting=="Customer portal / Name" && r.Before=="Legacy SSO"),"An app in another tenant is found by its name, and two one-app files are compared directly");
        var gone=await graph.Capture(Areas.Apps,default,only:new(Guid.NewGuid().ToString(),"No such app",false,false));
        check(gone.OnlyApp=="" && ConfigPlan.Compare(alone,gone,Areas.Apps).Rows.Single() is {Setting:"Customer portal",Comparison:"Removed"},"An app that no longer exists is shown as removed");
        var html=OneAppReport.Html(TenantConfig.Parse(alone.Json.Replace("Portal support","<img src=x onerror=alert(1)>")));
        check(!html.Contains("<img") && html.Contains("&lt;img") && html.Contains("Winter") && html.Contains("Couldn’t be read.") && html.Contains("was left out") && !html.Contains("OMIT") && !html.Contains("<script") && html.Contains("default-src 'none'") && !html.Contains("Direct user"),"The report escapes names, runs nothing and says what is missing");
        if(Environment.GetEnvironmentVariable("EEID_REPORT") is {Length:>0} sample)System.IO.File.WriteAllText(sample,OneAppReport.Html(alone));
        var portal=apps.Single(a=>a.Kind=="OIDC");
        var viewer=portal.SignIns.First();
        var launch=new Uri(viewer.CreateUrl());
        var args=System.Web.HttpUtility.ParseQueryString(launch.Query);
        var second=System.Web.HttpUtility.ParseQueryString(new Uri(viewer.CreateUrl()).Query);
        check(launch.GetLeftPart(UriPartial.Path)==$"https://contoso.ciamlogin.com/{handler.tenant}/oauth2/v2.0/authorize" &&
            args["client_id"]==handler.app.ToString() && args["scope"]=="openid" && args["redirect_uri"]=="https://portal.example.org/signin" &&
            args["response_type"]=="code" && args["code_challenge_method"]=="S256" && args["response_mode"]=="fragment" && args["prompt"]=="login" &&
            args["nonce"]!=second["nonce"] && args["state"]!=second["state"],"OIDC sign-in pins the tenant, client and redirect with fresh state and nonce");
        var preview=portal.SignIns.Last().CreateUrl();
        check(portal.SignIns.Length==2 && preview.Contains("response_type=code&code_challenge_method=S256") &&
            !preview.Contains("code_verifier") && Uri.UnescapeDataString(preview).Contains("http://localhost:3000/"),
            "Local SPA sign-in preview uses PKCE and ignores sanitized query URLs");
        var enterprise=apps.Single(a=>a.Kind=="SAML");
        check(enterprise.SignIns.Single().CreateUrl()==$"https://myapps.microsoft.com/signin/{enterprise.Id}?tenantId={handler.tenant}",
            "SAML shortcut uses selected app and tenant IDs");
        var spStart=SignInRoute.Discover(enterprise,data.Tenant,graph.Domains,"https://sso.example.org/start","",[],[]);
        check(spStart.Length==2 && spStart.First().CreateUrl()=="https://sso.example.org/start","SAML offers the SP login before the My Apps shortcut");
        var validation=portal with{Name="EEID Tools - User Flow Validation - Customer sign-up",Fields=new(portal.Fields)};
        SignInRoute[] Tester(InventoryItem app,string address="https://localhost:3000/")=>SignInRoute.Discover(app,data.Tenant,["contoso.onmicrosoft.com"],"","",[],[address]);
        validation.Fields.Remove("Registration name");
        check(validation.ToolApp && Tester(validation).Single() is {Redirect:null} start && start.CreateUrl()=="https://localhost:3000/" && start.Way==SignInWay.Tester && start.Guidance.Contains("import the profile") &&
            Tester(portal).Single().Redirect!=null && Tester(validation with{Fields=new(validation.Fields){["Enabled"]="false"}}).Length==0,
            "A test registration starts at SSO Test App, and only while it is enabled");
        check(Tester(validation,"http://localhost:3000/").Single() is {Way:SignInWay.Pages,Redirect:"http://localhost:3000/"},"SSO Test App needs https, so an older test app with http only shows the sign-in pages");
        InventoryItem Its(InventoryItem app,string name)=>app with{Name=name,Fields=new(app.Fields){["Registration name"]=name}};
        var both=SignInRoute.Discover(Its(portal,"EEID Tools - SSO Test App (OIDC Spa)"),data.Tenant,["contoso.onmicrosoft.com"],"","",[],["https://localhost:3000/","https://test.example.org/"]);
        check(both.All(r=>r.Way==SignInWay.Tester && r.Guidance.Contains("Sign in with OIDC") && !r.Guidance.Contains("profile")) && both.Select(r=>r.Label).ToHashSet().SetEquals(["SSO Test App   ·   https://localhost:3000","SSO Test App   ·   https://test.example.org"]) &&
            both.Single(r=>r.Endpoint.Contains("localhost")).Guidance.StartsWith("Start SSO Test App first") && !both.Single(r=>r.Endpoint.Contains("example")).Guidance.Contains("Start SSO"),"A copy on this PC and one on the web are told apart");
        SignInRoute[] Saml(string name,params string[] replies)=>SignInRoute.Discover(Its(enterprise,name),data.Tenant,["contoso.onmicrosoft.com"],"","",replies,[]);
        check(Saml("EEID Tools - SSO Test App (SAML 2.0)","https://localhost:3000/api/sso","http://localhost:3000/api/sso","https://test.example.org/app/api/sso") is [{Way:SignInWay.Tester,Endpoint:"https://localhost:3000/"} own,{Way:SignInWay.MyApps}] && own.Guidance.Contains("Sign in with SAML 2.0") &&
            Saml("Payroll","https://localhost:3000/api/sso") is [{Way:SignInWay.MyApps}],"The SAML app of SSO Test App starts there too, and no other SAML app does");
        check(SignInRoute.Discover(portal,data.Tenant,graph.Domains,"javascript:x","file:///x",[],
            ["http://evil.example.org/","https://evil.example.org/?token=bad","https://example.org/#x","https://me@example.org/"]).Length==0 &&
            SignInRoute.Discover(portal,data.Tenant,["contoso.example.org"],"","",[],["http://localhost:3000/"]).Length==0 &&
            !data.In(Graph.Apps).Any(a=>a.SystemApp && a.SignIns.Length>0),"Sign-in rejects unsafe links, missing authority, and system apps");
        var privateLaunch=PrivateBrowser.Recognize(@"C:\Program Files\Edge\msedge.exe")!.Open(viewer.CreateUrl());
        check(!privateLaunch.UseShellExecute && privateLaunch.ArgumentList.Count==2 && privateLaunch.ArgumentList[0]=="-inprivate" &&
            PrivateBrowser.Recognize("chrome.exe")?.Flag=="--incognito" && PrivateBrowser.Recognize("firefox.exe")?.Flag=="-private-window" &&
            PrivateBrowser.Recognize("other.exe")==null,"Private launch separates arguments and refuses unsupported browsers");
        handler.stores=1;
        var withStore=await graph.Discover(_=>{},default);
        var stored=withStore.In(Graph.Apps).Single(a=>a.ExtensionStore);
        check(stored.SystemApp && !stored.FirstParty && stored.Kind=="Extension store" &&
            !AppOwnership.IsStoreName("b2c-extensions-app. Demo"),"Extension store is a system app without asserting publisher ownership");
        var attr=withStore.In(Graph.Attributes).Single();
        check(attr.Kind=="Integer" && attr.Name=="Loyalty" && attr.Related.Single()==stored && handler.schemaReads==2 &&
            (await graph.FindAttributes(default)).Single().Name==attr.Id,"Custom attributes page through owned user definitions and omit unsupported fields");
        handler.stores=2;
        var ambiguous=await graph.Discover(_=>{},default);
        check(handler.schemaReads==4 && ambiguous.Issues.ContainsKey(Graph.Attributes) && !ambiguous.In(Graph.Attributes).Any(),
            "Ambiguous extension stores skip schema lookup");
        foreach(string stage in new[]{"onInteractiveAuthFlowStart","onAuthenticationMethodLoadStart","onAttributeCollection","onUserCreateStart"})
        {
            var listener=new System.Text.Json.Nodes.JsonObject{["id"]=Guid.NewGuid().ToString(),["@odata.type"]="#microsoft.graph."+stage+"Listener"};
            check(Graph.ListenerRow(listener,[]).Kind=="Unclassified","Unnamed listener without handler remains unclassified");
            listener["handler"]=new System.Text.Json.Nodes.JsonObject{["@odata.type"]="#microsoft.graph."+stage+"ExternalUsersSelfServiceSignUp"};
            check(Graph.ListenerRow(listener,[]).Kind=="Built-in","Recognize built-in handler for "+stage);
            listener["handler"]!["customExtension"]=new System.Text.Json.Nodes.JsonObject{["id"]="ext"};
            check(Graph.ListenerRow(listener,[]).Kind=="Custom","Custom extension takes priority over built-in listener hints");
        }
        handler.stores=0;
        handler.requests.Clear();
        var scoped=await graph.Discover(_=>{},default,helpDesk:true);
        check(scoped.In(Graph.Flows).Single().Related.Any(a=>a.Area==Graph.Apps) &&
            handler.requests.Contains("users") && handler.requests.Contains("groups") && !handler.requests.Any(p=>p is "identity/authenticationEventListeners" or "identity/identityProviders" or "identity/customAuthenticationExtensions" ||
                p.Contains("/branding") || p==Snapshot.Email),"The help desk reads its counts and apps, but no policy, branding or listeners");
        var assigned=await graph.AssignedGroups(handler.flow,default);
        check(assigned.Single().Id==handler.tenant && assigned[0].Roles.Contains("Support") && assigned[0].Roles.Contains("Default access"),
            "App access merges group roles and excludes direct user and service assignments");
        handler.deny=true;
        var partial=await graph.Discover(_=>{},default);
        check(partial.Issues.ContainsKey(Graph.Apps),"Missing application permissions are reported");
        check(handler.writes==0 && partial.In(Graph.Themes).Count()==3 &&
            partial.In(Graph.Branding).Count()==2,
            "Inventory denied registrations never appear as missing. Theme reads stay read only");
        try{await graph.Capture(Areas.Apps,default);throw new Exception("Partial apps accepted");}
        catch(System.IO.InvalidDataException ex){check(ex.Message.Contains("Could not read every app"),"A snapshot never holds only part of the apps");}
        handler.deny=false;
        return (graph,data);
    }
}
