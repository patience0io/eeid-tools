using System.IO;
using System.Text.Json.Nodes;
using Eeid;
using Eeid.Archive;

// Exports a whole tenant, breaks it or starts with an empty one, imports, and exports again.
static class SetupChecks
{
    internal static readonly byte[] Pixel=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR5kAAAAASUVORK5CYII=");
    const string Google="Google-OAUTH",Reader="30000000-0000-0000-0000-000000000001",Scope="30000000-0000-0000-0000-000000000002";

    internal static SimTenant Development()
    {
        var t=new SimTenant("11111111-1111-1111-1111-111111111111","Contoso Development","contosodev.onmicrosoft.com");
        t.Add(SimTenant.Attributes,new(){["displayName"]="Loyalty Number",["description"]="Membership number",["dataType"]="string"});
        t.Add(SimTenant.Attributes,new(){["displayName"]="HumanId",["description"]="Permanent ID",["dataType"]="string"});
        t.Add(SimTenant.Providers,new(){["@odata.type"]="#microsoft.graph.socialIdentityProvider",["displayName"]="Google",["identityProviderType"]="Google",["clientId"]="dev-client",["clientSecret"]="******"});
        JsonObject Group(string name,string about="")=>t.Add(SimTenant.Groups,new(){["displayName"]=name,["description"]=about,["mailEnabled"]=false,["securityEnabled"]=true,["mailNickname"]=name.Replace(" ",""),["groupTypes"]=new JsonArray()});
        var staff=Group("Portal testers");
        var gold=Group("Gold members","{\"rule\":\""+t.Attribute("LoyaltyNumber")+"\"}");
        JsonObject App(string name,JsonObject more,JsonObject service)
        {
            more["displayName"]=name;
            more["signInAudience"]="AzureADMyOrg";
            var app=t.Add(SimTenant.Apps,more);
            service["appId"]=app["appId"]!.ToString();
            return t.Add(SimTenant.Services,service);
        }
        var api=App("Orders API",new(){["api"]=new JsonObject{["oauth2PermissionScopes"]=new JsonArray(new JsonObject{["id"]=Scope,["value"]="Orders.Read",["type"]="User",["isEnabled"]=true})}},new());
        t.One(SimTenant.Apps,"Orders API")["identifierUris"]=new JsonArray("api://"+api["appId"]);
        var portal=App("Customer portal",new(){["web"]=new JsonObject{["redirectUris"]=new JsonArray("https://dev.contoso.com/signin","http://localhost:5000/signin"),["homePageUrl"]="https://dev.contoso.com"},
            ["appRoles"]=new JsonArray(new JsonObject{["id"]=Reader,["displayName"]="Reader",["value"]="Reader",["isEnabled"]=true,["allowedMemberTypes"]=new JsonArray("User")}),
            ["requiredResourceAccess"]=new JsonArray(new JsonObject{["resourceAppId"]=api["appId"]!.ToString(),["resourceAccess"]=new JsonArray(new JsonObject{["id"]=Scope,["type"]="Scope"})}),
            ["optionalClaims"]=new JsonObject{["idToken"]=new JsonArray(new JsonObject{["name"]=t.Attribute("HumanId"),["source"]="user"})},
            ["passwordCredentials"]=new JsonArray(new JsonObject{["displayName"]="Web",["endDateTime"]="2027-06-01T00:00:00Z"})},new(){["appRoleAssignmentRequired"]=true});
        t.One(SimTenant.Apps,"Orders API")["api"]!["preAuthorizedApplications"]=new JsonArray(new JsonObject{["appId"]=portal["appId"]!.ToString(),["delegatedPermissionIds"]=new JsonArray(Scope)});
        t.Assign(portal["id"]!.ToString(),staff["id"]!.ToString(),Reader);
        t.Assign(portal["id"]!.ToString(),gold["id"]!.ToString());
        var saml=App("Partner site",new(){["identifierUris"]=new JsonArray("https://partners.dev.contoso.com/saml"),["web"]=new JsonObject{["redirectUris"]=new JsonArray("https://partners.dev.contoso.com/acs")}},
            new(){["preferredSingleSignOnMode"]="saml",["tags"]=new JsonArray("WindowsAzureActiveDirectoryIntegratedApp")});
        t.Claims(saml["id"]!.ToString(),new(){["includeBasicClaimSet"]=true,["claims"]=new JsonArray(new JsonObject{["@odata.type"]="#microsoft.graph.samlNameIdClaim",["nameIdFormat"]="persistent",
            ["configurations"]=new JsonArray(new JsonObject{["attribute"]=new JsonObject{["@odata.type"]="#microsoft.graph.sourcedAttribute",["source"]="user",["id"]=t.Attribute("HumanId")}})})});
        t.AddFlow("Customers",[FlowSpec.Password,Google],[portal["appId"]!.ToString()],("givenName","First name"),(t.Attribute("LoyaltyNumber"),"Loyalty number"));
        t.AddFlow("Partners",["EmailOtpSignup-OAUTH"],[saml["appId"]!.ToString()]);
        var extension=t.Add(SimTenant.Extensions,new(){["@odata.type"]="#microsoft.graph.onTokenIssuanceStartCustomExtension",["displayName"]="Add order count",["description"]="",["authenticationConfiguration"]=new JsonObject{["@odata.type"]="#microsoft.graph.azureAdTokenAuthentication",["resourceId"]="api://"+api["appId"]},
            ["endpointConfiguration"]=new JsonObject{["@odata.type"]="#microsoft.graph.httpRequestEndpoint",["targetUrl"]="https://hooks.dev.contoso.com/token?code=SECRETKEY"}});
        t.Add(SimTenant.Listeners,new(){["@odata.type"]="#microsoft.graph.onTokenIssuanceStartListener",["conditions"]=new JsonObject{["applications"]=new JsonObject{["includeApplications"]=new JsonArray(new JsonObject{["appId"]=portal["appId"]!.ToString()})}},
            ["handler"]=new JsonObject{["@odata.type"]="#microsoft.graph.onTokenIssuanceStartCustomExtensionHandler",["customExtension"]=new JsonObject{["id"]=extension["id"]!.ToString()}}});
        var theme=t.Add(SimTenant.Themes,new(){["name"]="Portal"});
        theme["languages"]=new JsonArray(new JsonObject{["locale"]="0",["signInPageText"]="Welcome",["customTermsOfUseUrl"]="https://dev.contoso.com/terms"});
        t.File(theme["id"]!.ToString(),"0","bannerLogo","image/png",Pixel);
        t.Add(SimTenant.Listeners,new(){["@odata.type"]="#microsoft.graph.onPageRenderStartListener",["conditions"]=new JsonObject{["applications"]=new JsonObject{["includeApplications"]=new JsonArray(new JsonObject{["appId"]=portal["appId"]!.ToString()})}},
            ["handler"]=new JsonObject{["brandingTheme"]=new JsonObject{["id"]=theme["id"]!.ToString()}}});
        var office=t.Add(SimTenant.Locations,new(){["@odata.type"]="#microsoft.graph.ipNamedLocation",["displayName"]="Office",["isTrusted"]=true,["ipRanges"]=new JsonArray(new JsonObject{["@odata.type"]="#microsoft.graph.iPv4CidrRange",["cidrAddress"]="203.0.113.0/24"})});
        t.Add(SimTenant.Policies,new(){["displayName"]="Require MFA",["state"]="enabled",["conditions"]=new JsonObject{["clientAppTypes"]=new JsonArray("all"),["applications"]=new JsonObject{["includeApplications"]=new JsonArray("All"),["excludeApplications"]=new JsonArray()},
            ["users"]=new JsonObject{["includeUsers"]=new JsonArray("All"),["excludeUsers"]=new JsonArray("40000000-0000-0000-0000-000000000001"),["excludeGroups"]=new JsonArray(staff["id"]!.ToString()),["includeGroups"]=new JsonArray()},
            ["locations"]=new JsonObject{["includeLocations"]=new JsonArray("All"),["excludeLocations"]=new JsonArray(office["id"]!.ToString())}},["grantControls"]=new JsonObject{["operator"]="OR",["builtInControls"]=new JsonArray("mfa")}});
        t.Brand=new(){["id"]="0",["backgroundColor"]="#112233",["signInPageText"]="Hello"};
        t.Languages.Add(new JsonObject{["id"]="fr-FR",["signInPageText"]="Bonjour"});
        return t;
    }

    internal static SimTenant Production()=>new("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com"){Usernames=new(){["@odata.type"]="#microsoft.graph.usernameSignInIdentifier",["name"]="Username",["isEnabled"]=false}};

    static string List(IEnumerable<ConfigChange> rows)=>string.Join("\n",rows.Select(r=>$"  {r.Action} | {r.Setting} | {r.Before} -> {r.After} | {r.Result} {r.Note}"));
    static async Task<ConfigPlan> Import(SimTenant t,TenantConfig source,string? answers=null,Dictionary<string,string>? secrets=null,Action<ConfigPlan>? pick=null,Areas areas=Areas.Everything)
    {
        var graph=t.Connect();
        var plan=ConfigPlan.Compare(source,await graph.Capture(areas,default),source.Restorable & areas,answers,true);
        pick?.Invoke(plan);
        if(plan.Writes!=Areas.None)await graph.ApplyConfig(plan,default,secrets);
        t.Settle();
        return plan;
    }

    // Apps have to be back in their flow and theme after a reset, also the ones that are only there to test.
    static async Task Links(Action<bool,string,Func<string>?> check,Action<ConfigPlan,string,string[]> same,string answers)
    {
        const string preview="EEID Tools - User Sign-In (Preview) - Customers",mail="EEID Tools - Customer emails";
        var dev=Development();
        string App(string name)
        {
            var app=dev.Add(SimTenant.Apps,new(){["displayName"]=name,["signInAudience"]="AzureADMyOrg",["spa"]=new JsonObject{["redirectUris"]=new JsonArray("https://localhost")}});
            dev.Add(SimTenant.Services,new(){["appId"]=app["appId"]!.ToString()});
            return app["appId"]!.ToString();
        }
        static string[] In(JsonNode item)=>[..item["conditions"]!["applications"]!["includeApplications"]!.AsArray().Select(a=>a!["appId"]!.ToString()).Order()];
        JsonNode Theme(SimTenant t)=>t[SimTenant.Listeners].Single(l=>l!["@odata.type"]!.ToString().EndsWith("onPageRenderStartListener"))!;
        string test=App(preview),portal=dev.One(SimTenant.Apps,"Customer portal")["appId"]!.ToString();
        App(mail);
        foreach(var place in new[]{dev.One(SimTenant.Flows,"Customers"),Theme(dev)})place["conditions"]!["applications"]!["includeApplications"]!.AsArray().Add(new JsonObject{["appId"]=test});
        var backup=TenantConfig.Parse((await dev.Connect().Capture(Areas.Everything,default)).Serialize());
        var saved=JsonNode.Parse(backup.Json)!;
        check(saved["setup"]!["applications"]!.AsArray().Any(a=>a!["id"]!.ToString()==test) && saved["setup"]!["applications"]!.AsArray().All(a=>a!["name"]!.ToString()!=mail),"A backup holds test apps, but not the apps that do work for this tool",null);
        check(saved["setup"]!["listeners"]!.AsArray().Count==1,"A backup leaves out the events that belong to a user flow",null);
        // A backup can know an app by its name only, such as one that does work for this tool.
        var partial=JsonNode.Parse(backup.Json)!;
        var apps=partial["setup"]!["applications"]!.AsArray();
        apps.Remove(apps.Single(a=>a!["id"]!.ToString()==test));
        var named=TenantConfig.Parse(partial.ToJsonString());

        void Wipe()
        {
            foreach(var name in new[]{"Customers","Partners"})dev.Remove(SimTenant.Flows,name);
            dev[SimTenant.Listeners].Clear();
            dev[SimTenant.Themes].Clear();
            foreach(var app in new[]{preview,"Customer portal"})dev.Delete(SimTenant.Apps,dev.One(SimTenant.Apps,app));
        }
        async Task BringBack(TenantConfig file)
        {
            var graph=dev.Connect();
            var kept=await graph.StillKept(ConfigPlan.Compare(file,await graph.Capture(Areas.Everything,default),Areas.Everything,null,true),default);
            check(kept.Select(k=>k.Client).Order().SequenceEqual(new[]{test,portal}.Order()),"Every deleted app that a flow or theme needs is offered first",()=>string.Join(", ",kept.Select(k=>k.Name)));
            await graph.RestoreDeleted([..kept],default);
        }
        foreach(var (file,which) in new[]{(backup,"a complete backup"),(named,"a backup with only the name of an app")})
        {
            Wipe();
            await BringBack(file);
            dev.Slow=true;
            var plan=await Import(dev,file);
            check(plan.Rows.Where(r=>r.Picked).All(r=>r.Result=="Applied") && In(dev.One(SimTenant.Flows,"Customers")).SequenceEqual(new[]{test,portal}.Order()) && In(Theme(dev)).SequenceEqual(new[]{test,portal}.Order()),"After a reset, apps are back in their flow and theme from "+which,()=>List(plan.Rows.Where(r=>r.Action!="Same")));
            check(plan.Rows.All(r=>r.Action!="Manual"),"Nothing about links is left to do by hand from "+which,()=>List(plan.Rows.Where(r=>r.Action=="Manual")));
            check(dev[SimTenant.Listeners].Count==2,"No event of a user flow is made a second time from "+which,()=>dev[SimTenant.Listeners].ToJsonString());
            same(await Import(dev,file),"A second import finds every link from "+which,["Policy Require MFA"]);
        }

        // The app is gone for good, and the file doesn't hold it.
        Wipe();
        dev.Bin.Clear();
        var lost=await Import(dev,named);
        check(lost.Rows.Where(r=>r.Setting.EndsWith("App "+preview)).ToArray() is {Length:2} open && open.All(r=>r.Action=="Manual" && r.Note.Contains("This backup doesn’t hold its settings")),"A link that can’t be made says why",()=>List(lost.Rows.Where(r=>r.Action=="Manual")));

        // Test apps belong to one tenant.
        var other=Production();
        var secrets=ConfigPlan.Compare(backup,await other.Connect().Capture(Areas.Everything,default),Areas.Everything,answers,true).Secrets.ToDictionary(s=>s.Key,s=>s.Key.StartsWith("extensions:")?"https://hooks.contoso.com/token?code=NEW":"prod-secret");
        var copied=await Import(other,backup,answers,secrets);
        check(other[SimTenant.Apps].All(a=>!a!["displayName"]!.ToString().StartsWith("EEID Tools")) && copied.Rows.Where(r=>r.Setting.Contains("EEID Tools") || r.Setting=="Test apps").ToArray() is [{Action:"Manual",Setting:"Test apps"}] && In(other.One(SimTenant.Flows,"Customers")).Length==1,
            "Test apps aren’t copied to another tenant, and one line says so",()=>List(copied.Rows.Where(r=>r.Action!="Same")));

        // Entra confirms a link and drops it, or its answer gets lost.
        foreach(var (name,damage) in new (string,Action<SimTenant>)[]{("that Entra dropped",t=>t.Forget=2),("whose answer was lost",t=>t.Lose="^POST .*includeApplications$")})
        {
            var target=Production();
            damage(target);
            var done=await Import(target,backup,answers,secrets);
            check(done.Rows.Where(r=>r.Picked).All(r=>r.Result=="Applied") && In(target.One(SimTenant.Flows,"Customers")).Length==1 && In(target.One(SimTenant.Flows,"Partners")).Length==1,"A link "+name+" is made again",()=>List(done.Rows.Where(r=>r.Picked && r.Result!="Applied")));
        }
        var stubborn=Production();
        stubborn.Forget=99;
        var never=await Import(stubborn,backup,answers,secrets);
        check(never.Rows.Single(r=>r.Setting=="Customers / App Customer portal") is {Result:"Not linked",Problem.Length:>0},"A link that Entra never shows isn’t called done",()=>List(never.Rows.Where(r=>r.Picked)));
    }

    public static async Task Run(Action<bool,string> pass)
    {
        // The rows are only worth reading when something is wrong.
        void check(bool ok,string message,Func<string>? rows=null)=>pass(ok,ok || rows==null?message:message+"\n"+rows());
        void Same(ConfigPlan plan,string message,params string[] except)
        {
            var left=plan.Rows.Where(r=>r.Action!="Same" && !except.Any(e=>r.Setting.StartsWith(e))).ToArray();
            check(left.Length==0,message,()=>List(left));
        }
        var dev=Development();
        var backup=TenantConfig.Parse((await dev.Connect().Capture(Areas.Everything,default)).Serialize());
        check(backup.Gaps.Length==0 && backup.Restorable==Areas.Everything,"A full backup covers every part",()=>string.Join(", ",backup.Gaps)+" "+backup.Restorable);
        check(!backup.Json.Contains("SECRETKEY") && !backup.Json.Contains("******") && backup.Json.Contains("https://hooks.dev.contoso.com/token"),"A backup leaves out secrets, also the ones inside addresses");
        Same(await Import(dev,backup),"Nothing changed means nothing to import");
        check(dev.Writes.Count==0,"An import without changes sends nothing");
        foreach(string bad in new[]{"{{secret:providers:Google-OAUTH}}","{{new:groups:x}}"})
        {
            bool refused=false;
            try{TenantConfig.Parse(backup.Json.Replace("Membership number",bad));}catch(InvalidDataException){refused=true;}
            check(refused,"A backup can’t bring a placeholder along");
        }

        // The same tenant, damaged in every part.
        string Id(string kind,string name)=>dev.One(kind,name)["id"]!.ToString();
        dev.One(SimTenant.Flows,"Customers")["onAuthenticationMethodLoadStart"]!["identityProviders"]=new JsonArray(new JsonObject{["id"]=FlowSpec.Password});
        dev.One(SimTenant.Flows,"Customers")["conditions"]!["applications"]!["includeApplications"]=new JsonArray();
        var asked=dev.One(SimTenant.Flows,"Customers")["onAttributeCollection"]!;
        asked["attributes"]!.AsArray().RemoveAt(2);
        asked["attributeCollectionPage"]!["views"]![0]!["inputs"]!.AsArray().RemoveAt(2);
        dev.Remove(SimTenant.Flows,"Partners");
        dev.One(SimTenant.Apps,"Customer portal")["web"]!["redirectUris"]=new JsonArray("https://wrong.contoso.com");
        dev.Assigned(Id(SimTenant.Services,"Customer portal")).RemoveAt(0);
        dev.Claims(Id(SimTenant.Services,"Partner site"),null);
        dev.One(SimTenant.Groups,"Gold members")["description"]="";
        dev.One(SimTenant.Attributes,"Loyalty Number")["description"]="Changed";
        dev.Brand!["backgroundColor"]="#FFFFFF";
        dev.Remove(SimTenant.Policies,"Require MFA");
        dev.Methods[0]!["state"]="disabled";
        dev.Slow=true;
        var repaired=await Import(dev,backup);
        check(repaired.Rows.Where(r=>r.Picked).All(r=>r.Result=="Applied"),"Every damage in one tenant is repaired",()=>List(repaired.Rows.Where(r=>r.Picked)));
        check(dev.One(SimTenant.Policies,"Require MFA")["state"]!.ToString()=="enabledForReportingButNotEnforced","A policy that is made again only reports");
        Same(await Import(dev,backup),"A second import finds nothing left","Policy Require MFA");

        // An empty tenant.
        var production=Production();
        production.Slow=true;
        production.Foreign.AddRange([dev.Id.ToString(),dev.Store,"contosodev","dev.contoso.com","40000000-0000-0000-0000-000000000001",
            ..new[]{SimTenant.Apps,SimTenant.Groups,SimTenant.Extensions,SimTenant.Themes,SimTenant.Locations,SimTenant.Policies,SimTenant.Flows}.SelectMany(k=>dev[k]).SelectMany(i=>new[]{i!["id"]!.ToString(),i["appId"]?.ToString()??""}).Where(i=>i!="")]);
        check(Restore.Addresses(backup.Json,Graph.SectionNames(Areas.Everything)).Keys.SequenceEqual(["dev.contoso.com","hooks.dev.contoso.com","localhost:5000","partners.dev.contoso.com"]),"Every address outside Microsoft is asked about",()=>string.Join(", ",Restore.Addresses(backup.Json,Graph.SectionNames(Areas.Everything)).Keys));
        const string rescue="50000000-0000-0000-0000-000000000001";
        string answers=new Answers{Addresses=new(){["dev.contoso.com"]="www.contoso.com",["hooks.dev.contoso.com"]="hooks.contoso.com",["partners.dev.contoso.com"]="partners.contoso.com"},ClientIds=new(){[Google]="prod-client"},Emergency=[rescue]}.Serialize();
        // The PowerShell suite imports the same files with the exported script.
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"setup.json"),backup.Json);
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"answers.json"),answers);
        foreach(var goal in new[]{Goal.ExportConfig,Goal.ImportConfig})
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory,goal+"All.ps1"),ScriptExport.Build(goal,Guid.Parse("22222222-2222-2222-2222-222222222222"),areas:Areas.Everything));
        var plan=ConfigPlan.Compare(backup,await production.Connect().Capture(Areas.Everything,default),Areas.Everything,answers,true);
        check(plan.Rows.All(r=>r.Action!="Manual"),"Nothing is left to do by hand in an empty tenant",()=>List(plan.Rows.Where(r=>r.Action=="Manual")));
        var secrets=plan.Secrets.ToDictionary(s=>s.Key,s=>s.Key.StartsWith("extensions:")?"https://hooks.contoso.com/token?code=NEW":"prod-secret");
        check(secrets.Count==2,"Only the secrets that are needed are asked for",()=>string.Join(", ",secrets.Keys)+"\n"+List(plan.Rows));
        bool asks=false;
        try{await Import(production,backup,answers);}catch(InvalidDataException){asks=true;}
        check(asks && production.Writes.Count==0,"Nothing is sent while a secret is missing");
        var copied=await Import(production,backup,answers,secrets);
        check(copied.Rows.Where(r=>r.Picked).All(r=>r.Result=="Applied"),"A whole setup is copied to an empty tenant",()=>List(copied.Rows.Where(r=>r.Picked && r.Result!="Applied")));
        var portal=production.One(SimTenant.Apps,"Customer portal");
        var api=production.One(SimTenant.Apps,"Orders API");
        check(portal["web"]!["redirectUris"]!.ToJsonString().Contains("https://www.contoso.com/signin") && portal["web"]!["redirectUris"]!.ToJsonString().Contains("http://localhost:5000") &&
            portal["requiredResourceAccess"]![0]!["resourceAppId"]!.ToString()==api["appId"]!.ToString() && api["identifierUris"]![0]!.ToString()=="api://"+api["appId"] &&
            portal["optionalClaims"]!["idToken"]![0]!["name"]!.ToString()==production.Attribute("HumanId"),"Copied apps point at the other tenant’s own IDs and addresses");
        check(production.Claims(production.One(SimTenant.Services,"Partner site")["id"]!.ToString())!.ToJsonString() is {} nameId && nameId.Contains("samlNameIdClaim") && nameId.Contains(production.Attribute("HumanId")),"A NameID with an ID of your own is copied");
        check(production.One(SimTenant.Policies,"Require MFA") is {} policy && policy["state"]!.ToString()=="enabledForReportingButNotEnforced" && policy["conditions"]!["users"]!["excludeUsers"]!.AsArray().Single()!.ToString()==rescue,"A copied policy only reports and leaves out the emergency account");
        check(production.One(SimTenant.Extensions,"Add order count")["endpointConfiguration"]!["targetUrl"]!.ToString().EndsWith("code=NEW") && production.Assigned(production.One(SimTenant.Services,"Customer portal")["id"]!.ToString()).Count==2 && production.Files==1,"The full address, the groups and the theme’s logo are there");
        check(copied.Made.TryGetValue("applications:"+dev.One(SimTenant.Apps,"Customer portal")["appId"],out var client) && client==portal["appId"]!.ToString(),"The old and the new client ID are known afterwards");
        int sent=production.Writes.Count;
        Same(await Import(production,backup,answers),"Importing again changes nothing","Policy Require MFA");
        check(production.Writes.Count==sent,"The second import sends nothing");

        // Things that only this tenant has are kept unless someone chooses otherwise.
        production.AddFlow("Own flow",[FlowSpec.Password],[]);
        production.One(SimTenant.Flows,"Customers")["onAuthenticationMethodLoadStart"]!["identityProviders"]!.AsArray().Add(new JsonObject{["id"]="Facebook-OAUTH"});
        production.Add(SimTenant.Providers,new(){["@odata.type"]="#microsoft.graph.socialIdentityProvider",["displayName"]="Facebook",["identityProviderType"]="Facebook"});
        var collection=production.One(SimTenant.Flows,"Customers")["onAttributeCollection"]!;
        collection["attributes"]!.AsArray().Add(new JsonObject{["id"]="surname",["displayName"]="Surname",["userFlowAttributeType"]="builtIn",["dataType"]="string"});
        collection["attributeCollectionPage"]!["views"]![0]!["inputs"]!.AsArray().Insert(1,SimTenant.Input("surname","Last name"));
        var kept=await Import(production,backup,answers);
        check(kept.Rows.Count(r=>r.Action=="Remove" && !r.Chosen && r.Result=="")==2 && production.Writes.Count==sent,"Extras are listed and stay",()=>List(kept.Rows.Where(r=>r.Action!="Same")));
        var cleaned=await Import(production,backup,answers,null,p=>{foreach(var r in p.Rows.Where(r=>r.Action=="Remove"))p.Pick(r,true);});
        check(cleaned.Rows.Where(r=>r.Picked).All(r=>r.Result=="Applied") && collection["attributeCollectionPage"]!["views"]![0]!["inputs"]!.AsArray().Count==3 && production.One(SimTenant.Flows,"Own flow")!=null,"Chosen extras are taken off, and other flows stay",()=>List(cleaned.Rows.Where(r=>r.Picked)));

        // One refused change only stops what needs it.
        var broken=Production();
        broken.Refuse=("^POST applications$",403);
        var partly=await Import(broken,backup,answers,secrets);
        check(partly.Rows.Where(r=>r.Setting=="Customer portal").Single().Result=="Failed 403" && partly.Rows.Single(r=>r.Setting=="Customers / App Customer portal").Result=="Skipped" &&
            partly.Rows.Single(r=>r.Area==Areas.Flows && r.Setting=="Customers").Result=="Applied" && broken[SimTenant.Policies].Count==1,"A refused app skips only what needs it");
        var ended=Production();
        ended.Refuse=("^POST identity/identityProviders$",401);
        var stopped=await Import(ended,backup,answers,secrets);
        check(stopped.Rows.Count(r=>r.Result.StartsWith("Failed"))==1 && stopped.Rows.Count(r=>r.Result=="Not run")>10,"A sign-in that ended stops the import");

        // Choosing works in both directions.
        var picks=ConfigPlan.Compare(backup,await Production().Connect().Capture(Areas.Everything,default),Areas.Everything,answers,true);
        var google=picks.Rows.Single(r=>r.Setting=="Google");
        picks.Pick(google,false);
        check(!picks.Rows.Single(r=>r.Setting=="Customer portal").Operation!.Payload!.Contains("Google") && picks.Rows.Single(r=>r.Setting=="Orders API").Chosen,"Leaving out a provider keeps the apps");
        picks.Pick(picks.Rows.Single(r=>r.Setting=="Customer portal"),false);
        check(picks.Rows.Where(r=>r.Picked).All(r=>!r.Setting.Contains("App Customer portal")),"Leaving out an app leaves out its links");
        picks.Pick(picks.Rows.Single(r=>r.Setting=="Customers / App Customer portal"),true);
        check(picks.Rows.Single(r=>r.Setting=="Customer portal").Chosen,"Choosing a link brings its app back");

        // Two groups with one name.
        var twins=Production();
        foreach(int n in new[]{1,2})twins.Add(SimTenant.Groups,new(){["displayName"]="Portal testers",["description"]="Number "+n,["securityEnabled"]=true,["mailEnabled"]=false,["groupTypes"]=new JsonArray()});
        string there=(await twins.Connect().Capture(Areas.Everything,default)).Json;
        var open=Restore.Ambiguous(backup.Json,there,Graph.SectionNames(Areas.Everything));
        check(open.Single() is {Kind:"groups",Name:"Portal testers",Choices.Length:2},"Two groups with one name are asked about");
        string choice=new Answers{Matches=new(){["groups:"+open[0].Id]=open[0].Choices[1].Id}}.Serialize();
        check(Restore.Ambiguous(backup.Json,there,Graph.SectionNames(Areas.Everything),choice).Length==0,"The answer is used");

        // One app with what it needs.
        var focused=TenantConfig.Parse(Restore.Focus(backup.Json,dev.One(SimTenant.Apps,"Customer portal")["appId"]!.ToString()));
        var single=Production();
        var one=await Import(single,focused,answers,secrets);
        check(one.Rows.Where(r=>r.Picked).All(r=>r.Result=="Applied") && single[SimTenant.Flows].Count==1 && single[SimTenant.Themes].Count==1 && single[SimTenant.Policies].Count==0 && single[SimTenant.Apps].Count==3,"One app comes with its flow, API, groups and theme only",()=>List(one.Rows));

        await Links(check,Same,answers);

        // A part that this tenant doesn't show is never treated as empty.
        var closed=Production();
        closed.Refuse=("^GET groups",403);
        var hidden=await Import(closed,backup,answers,secrets);
        check(!closed.Writes.Contains("POST groups") && hidden.Rows.Any(r=>r.Area==Areas.Groups && r.Action=="Manual"),"Groups that can’t be read are never made twice");
    }
}
