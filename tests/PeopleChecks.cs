using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using Eeid;

// A tenant with a password customer, an email code customer and an administrator. Changes are live.
sealed class PeopleChecks : HttpMessageHandler
{
    public static readonly Guid Tenant=Guid.Parse("11111111-1111-1111-1111-111111111111"),App=Guid.Parse("44444444-4444-4444-4444-444444444444");
    public static readonly Guid Ana=new(1,0,0,new byte[8]),Ben=new(2,0,0,new byte[8]),Root=new(3,0,0,new byte[8]),Cleo=new(4,0,0,new byte[8]),Portal=new(0xA,0,0,new byte[8]),Beta=new(0xB,0,0,new byte[8]),Mail=new(0xC,0,0,new byte[8]);
    public const string Tier=ProfileFake.Prefix+"Tier",Level=ProfileFake.Prefix+"Level",Vip=ProfileFake.Prefix+"Vip";
    static object Id(string type,string issuer,string value)=>new{signInType=type,issuer,issuerAssignedId=value};
    readonly Dictionary<Guid,Dictionary<string,object?>> users=new()
    {
        [Ana]=new(){["displayName"]="Ana Silva",["givenName"]="Ana",["surname"]="Silva",["city"]="Porto",["accountEnabled"]=true,["userType"]="Member",["userPrincipalName"]="ana_1@example.org",
            ["createdDateTime"]="2026-03-01T09:00:00Z",["creationType"]="LocalAccount",["identities"]=new[]{Id("emailAddress","example.org","ana@example.org"),Id("userName","example.org","ana_1"),Id("userPrincipalName","example.org","ana_1@example.org")},[Tier]="Gold",[Level]=2},
        [Ben]=new(){["displayName"]="Ben Ode",["accountEnabled"]=false,["userType"]="Member",["mail"]="ben@example.org",["identities"]=new[]{Id("federated","mail","ben@example.org"),Id("userPrincipalName","example.org","ben_1@example.org")}},
        [Cleo]=new(){["displayName"]="Cleo Park",["userPrincipalName"]="cleo_1@example.org",["accountEnabled"]=true,["userType"]="Member",["creationType"]="LocalAccount",["identities"]=new[]{Id("emailAddress","example.org","cleo@example.org"),Id("userPrincipalName","example.org","cleo_1@example.org")}},
        [Root]=new(){["displayName"]="Root Admin",["accountEnabled"]=true,["userType"]="Member",["userPrincipalName"]="root@example.org",["identities"]=new[]{Id("userPrincipalName","example.org","root@example.org")}}
    };
    readonly Dictionary<Guid,HashSet<Guid>> groups=new(){[Portal]=[Ana],[Beta]=[],[Mail]=[Ana]};
    public readonly List<string> Writes=[];
    public JsonElement LastPatch;
    public object[] Policies=[];
    public bool? Defaults;
    public int Refuse;
    public bool NoFax;
    // The tenant setting for usernames. Null refuses to say.
    public bool? Names;
    public int NameReads;
    public bool HideGroups;
    public bool LoseAnswers;
    public readonly HashSet<Guid> RoleGroups=[];
    readonly Dictionary<Guid,(string Name,string Alias)> named=new(){[Portal]=("Portal","portal"),[Beta]=("Beta testers","beta-testers"),[Mail]=("Portal","mail")};
    public JsonElement LastBody;
    public static readonly Guid Rule=new(0xD,0,0,new byte[8]),Operators=new(0xE,0,0,new byte[8]);
    // A group with a rule, and the one that decides who may use the help desk app.
    public void MoreGroups()
    {
        (groups[Rule],named[Rule])=([],("Portal by rule","rule"));
        (groups[Operators],named[Operators])=([],("EEID Tools - Help desk Operators","operators"));
    }
    public object? this[Guid person,string field]{get=>users[person].GetValueOrDefault(field);set=>users[person][field]=value;}
    // A member list that also says how people sign in.
    public bool FullMembers;
    // What Account Portal leaves behind: the new account has the sign-in and the contact email. Before 28 December 2026, the old one kept the contact email.
    public static readonly Guid Old=new(5,0,0,new byte[8]),New=new(6,0,0,new byte[8]);
    public void Replace(bool kept=false)
    {
        users[Old]=new(){["displayName"]="Dia Moe",["accountEnabled"]=true,["userType"]="Member",["mail"]=kept?"dia@example.org":Old+"@archived.invalid",["userPrincipalName"]="dia_1@example.org",["identities"]=new[]{Id("federated","mail",Old+"@archived.invalid"),Id("userPrincipalName","example.org","dia_1@example.org")}};
        users[New]=new(){["displayName"]="Dia Moe",["accountEnabled"]=true,["userType"]="Member",["creationType"]="LocalAccount",["mail"]=kept?null:"dia@example.org",["userPrincipalName"]="dia_2@example.org",["identities"]=new[]{Id("emailAddress","example.org","dia@example.org"),Id("userPrincipalName","example.org","dia_2@example.org")}};
    }
    public void Join(Guid group,Guid member)=>groups[group].Add(member);
    public void Quit(Guid group,Guid member)=>groups[group].Remove(member);
    public bool Member(Guid group,Guid person)=>groups[group].Contains(person);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        static HttpResponseMessage Json(object item)=>new(){Content=JsonContent.Create(item)};
        string path=request.RequestUri!.AbsolutePath[6..],query=Uri.UnescapeDataString(request.RequestUri.Query);
        var parts=path.Split('/');
        if(request.Method!=HttpMethod.Get)
        {
            Writes.Add(request.Method+" "+path);
            if(path=="identity/signInIdentifiers/Username" && request.Method==HttpMethod.Patch)
            {
                LastPatch=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                if(Refuse==403)return new(HttpStatusCode.Forbidden);
                Names=LastPatch.GetProperty("isEnabled").GetBoolean();
                return Json(new{name="Username",isEnabled=Names});
            }
            if(Refuse>0 && path.StartsWith(Refuse==403?"users/":"groups/"))return new(HttpStatusCode.Forbidden);
            if(request.Method==HttpMethod.Post && parts.Length==1)
            {
                LastBody=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                if(LoseAnswers)throw new HttpRequestException("Lost");
                var id=Guid.NewGuid();
                if(path=="users"){users[id]=LastBody.EnumerateObject().Where(f=>f.Name!="passwordProfile").ToDictionary(f=>f.Name,f=>(object?)f.Value);users[id]["userType"]="Member";}
                else if(path=="groups"){groups[id]=[];named[id]=(LastBody.GetProperty("displayName").GetString()!,LastBody.GetProperty("mailNickname").GetString()!);}
                else throw new Exception("Unexpected write");
                return Json(new{id});
            }
            if(parts[0]=="groups")
            {
                if(request.Method==HttpMethod.Delete){if(!path.EndsWith("/$ref"))throw new Exception("Only memberships may be removed");groups[Guid.Parse(parts[1])].Remove(Guid.Parse(parts[3]));}
                else groups[Guid.Parse(parts[1])].Add(Guid.Parse((await request.Content!.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("@odata.id").GetString()!.Split('/').Last()));
                return new(HttpStatusCode.NoContent);
            }
            if(request.Method!=HttpMethod.Patch || parts.Length!=2)throw new Exception("Unexpected write");
            LastPatch=await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
            if(LoseAnswers)throw new HttpRequestException("Lost");
            if(NoFax && LastPatch.TryGetProperty("faxNumber",out _))return new(HttpStatusCode.BadRequest){Content=JsonContent.Create(new{error=new{code="Request_BadRequest"}})};
            foreach(var field in LastPatch.EnumerateObject())users[Guid.Parse(parts[1])][field.Name]=field.Value.ValueKind==JsonValueKind.Null?null:field.Value;
            return new(HttpStatusCode.NoContent);
        }
        Dictionary<string,object?> Show(Guid id)=>new(users[id]){["id"]=id};
        if(path=="organization")return Json(new{value=new[]{new{id=Tenant,tenantType="CIAM",displayName="Contoso External",verifiedDomains=new[]{new{isDefault=true,name="example.org"}}}}});
        if(path=="identity/signInIdentifiers/Username"){NameReads++;return Names==null?new(HttpStatusCode.Forbidden):Json(new Dictionary<string,object>{["@odata.type"]="#microsoft.graph.exampleIdentifier",["name"]="Username",["isEnabled"]=Names});}
        if(path=="applications")return Json(new{value=new[]{new{id=Guid.NewGuid(),appId="33333333-3333-3333-3333-333333333333",displayName="b2c-extensions-app. Do not modify. Used by AADB2C for storing user data."}}});
        if(path.EndsWith("/extensionProperties"))return Json(new{value=new[]{(Tier,"String"),(Level,"Integer"),(Vip,"Boolean")}.Select(a=>new{name=a.Item1,dataType=a.Item2,targetObjects=new[]{"User"}})});
        if(path=="identity/conditionalAccess/policies")return Policies.Length==0?new(HttpStatusCode.Forbidden):Json(new{value=Policies});
        if(path=="policies/identitySecurityDefaultsEnforcementPolicy")return Defaults==null?new(HttpStatusCode.Forbidden):Json(new{isEnabled=Defaults});
        if(path.Contains("/authenticationMethodConfigurations/"))return Json(new{state=path.EndsWith("/sms")?"enabled":"disabled",includeTargets=new[]{new{id="all_users"}},excludeTargets=Array.Empty<object>()});
        if(path=="identity/identityProviders" || path.StartsWith("identity/authenticationEventsFlows/"))return Json(new{value=new[]{new{id="EmailOtpSignup-OAUTH",displayName="Email code",identityProviderType="EmailOTP"}}});
        if(path=="users")
        {
            if(query.Contains("id in ("))return Json(new{value=users.Where(u=>query.Contains($"'{u.Key}'")).Select(u=>Show(u.Key))});
            if(query.Contains("$search"))return new(HttpStatusCode.BadRequest);
            bool Match(Dictionary<string,object?> user)=>JsonSerializer.SerializeToElement(user["identities"]).EnumerateArray().Any(i=>
                query.Contains($"i/issuerAssignedId eq '{i.GetProperty("issuerAssignedId").GetString()}' and i/issuer eq '{i.GetProperty("issuer").GetString()}'")) ||
                new[]{"displayName","surname","mail"}.Any(f=>user.GetValueOrDefault(f) is string value && query.Split($"startswith({f},'") is [_,var rest] && value.StartsWith(rest.Split('\'')[0],StringComparison.OrdinalIgnoreCase));
            return Json(new{value=users.Where(u=>Match(u.Value)).Select(u=>Show(u.Key))});
        }
        object Group(Guid id)=>new{id,displayName=named[id].Name,description="",securityEnabled=true,mailEnabled=id==Mail,groupTypes=id==Rule?new[]{"DynamicMembership"}:[],onPremisesSyncEnabled=(bool?)null,isAssignableToRole=false};
        if(path=="groups" && query.Contains("$search"))return new(HttpStatusCode.BadRequest);
        if(path=="groups" && query.Split("startswith(displayName,'") is [_,var start])
            return HideGroups?new(HttpStatusCode.Forbidden):Json(new{value=named.Where(g=>g.Value.Name.StartsWith(start.Split('\'')[0],StringComparison.OrdinalIgnoreCase)).Select(g=>Group(g.Key))});
        if(path=="groups")return Json(new{value=named.Where(g=>query.Contains($"displayName eq '{g.Value.Name}'") || query.Contains($"mailNickname eq '{g.Value.Alias}'")).Select(g=>new{id=g.Key})});
        if(parts[0]=="groups" && !groups.ContainsKey(Guid.Parse(parts[1])))return new(HttpStatusCode.NotFound);
        if(parts[0]=="groups" && parts.Length==3 && parts[2]=="members")return Json(new{value=groups[Guid.Parse(parts[1])].Select(id=>{
            var member=FullMembers && users.ContainsKey(id)?Show(id):new Dictionary<string,object?>{["id"]=id};
            member["@odata.type"]=users.ContainsKey(id)?"#microsoft.graph.user":"#microsoft.graph.group";
            return member;})});
        if(parts[0]=="groups")return Json(new{id=parts[1],displayName=named[Guid.Parse(parts[1])].Name,securityEnabled=true,mailEnabled=Guid.Parse(parts[1])==Mail,groupTypes=Array.Empty<string>(),onPremisesSyncEnabled=(bool?)null,isAssignableToRole=false});
        var person=Guid.Parse(parts[1]);
        if(!users.ContainsKey(person))return new(HttpStatusCode.NotFound);
        if(path.EndsWith("/memberOf",StringComparison.OrdinalIgnoreCase) || path.EndsWith("/transitiveMemberOf"))return HideGroups?new(HttpStatusCode.Forbidden):Json(new{value=groups.Where(g=>g.Value.Contains(person)).Select(g=>new Dictionary<string,object>{["@odata.type"]="#microsoft.graph.group",["id"]=g.Key,["displayName"]=g.Key==Portal?"Portal":g.Key==Beta?"Beta testers":"Mail list",["securityEnabled"]=true,["mailEnabled"]=g.Key==Mail,["groupTypes"]=Array.Empty<string>(),["onPremisesSyncEnabled"]=null!,["isAssignableToRole"]=RoleGroups.Contains(g.Key)?(object)true:null!})
            .Concat(person==Root?[new(){["@odata.type"]="#microsoft.graph.directoryRole",["id"]=Guid.NewGuid(),["displayName"]="Global Administrator"}]:[])});
        if(path.EndsWith("/methods"))return Json(new{value=new[]{new Dictionary<string,object>{["@odata.type"]="#microsoft.graph.passwordAuthenticationMethod"},new(){["@odata.type"]="#microsoft.graph.phoneAuthenticationMethod",["phoneNumber"]="+1 5550100"}}});
        if(query.Contains("signInActivity"))return new(HttpStatusCode.Forbidden);
        if(query.Length>1500)throw new Exception("The address is too long");
        return Json(Show(person));
    }

    public static async Task<(Graph Graph,PeopleChecks Fake)> Connect()
    {
        var fake=new PeopleChecks();
        var graph=new Graph(new HttpClient(new Graph.Watch(fake)),_=>Task.FromResult("fake"),Tenant){Pause=(_,_)=>Task.CompletedTask};
        await graph.VerifyTenant(default);
        return(graph,fake);
    }

    // A policy that asks everyone for MFA in every app, with the named parts replaced.
    public static JsonElement Policy(string name="Require MFA",string state="enabled",object? include=null,object? exclude=null,object? users=null,object? grant=null,object? filter=null,Dictionary<string,object>? when=null)
    {
        Dictionary<string,object?> conditions=new(){
            ["applications"]=new{includeApplications=include??new[]{"All"},excludeApplications=exclude??Array.Empty<string>(),applicationFilter=filter},
            ["users"]=users??new{includeUsers=new[]{"All"}},["clientAppTypes"]=new[]{"all"},["platforms"]=null,["locations"]=null,["signInRiskLevels"]=Array.Empty<string>(),["userRiskLevels"]=Array.Empty<string>()};
        foreach(var (key,value) in when??[])conditions[key]=value;
        return JsonSerializer.SerializeToElement(new{displayName=name,state,conditions,grantControls=grant??new{@operator="OR",builtInControls=new[]{"mfa"}}});
    }

    static void CheckMfa(Action<bool,string> check)
    {
        MfaVerdict For(params JsonElement[] policies)=>MfaVerdict.For(policies,App);
        void Expect(MfaAnswer answer,string part,string reason,params JsonElement[] policies)
        {
            var found=For(policies);
            check(found.Answer==answer && (found.Title+" "+found.Detail).Contains(part),reason+(found.Answer==answer?"":$" ({found.Answer}: {found.Detail})"));
        }
        string id=App.ToString(),other=Guid.NewGuid().ToString();
        Expect(MfaAnswer.Required,"covers every app in the tenant. Nobody is excluded","A baseline policy for all resources requires MFA for the app",Policy());
        Expect(MfaAnswer.Required,"names this app","A policy that names the app requires MFA for it",Policy(include:new[]{other,id.ToUpperInvariant()}));
        Expect(MfaAnswer.Required,"excludes 1 account, 1 group","People left out of the policy are pointed out",Policy(users:new{includeUsers=new[]{"All"},excludeUsers=new[]{other},excludeGroups=new[]{other}}));
        Expect(MfaAnswer.No,"excludes this app","An excluded app isn't covered by the baseline",Policy(exclude:new[]{id}));
        Expect(MfaAnswer.Required,"names this app","Another policy can still cover an app the baseline excludes",Policy(exclude:new[]{id}),Policy("Portal",include:new[]{id}));
        Expect(MfaAnswer.No,"target other apps","A policy for another app doesn't count",Policy(include:new[]{other}));
        Expect(MfaAnswer.No,"No Conditional Access policy","No policies means nothing requires MFA");
        Expect(MfaAnswer.No,"but the policy is off","A policy that is off doesn't count",Policy(state:"disabled"));
        Expect(MfaAnswer.ReportOnly,"report-only","Report-only isn't enforcement",Policy(state:"enabledForReportingButNotEnforced"));
        Expect(MfaAnswer.Partly,"only for 2 groups","A pilot group isn't everyone",Policy(users:new{includeGroups=new[]{other,id}}));
        Expect(MfaAnswer.Partly,"1 administrator role","A policy for administrators doesn't cover customers",Policy(users:new{includeRoles=new[]{other}}));
        Expect(MfaAnswer.Partly,"another control is accepted","An OR rule can be met without MFA",Policy(grant:new{@operator="OR",builtInControls=new[]{"mfa","compliantDevice"}}));
        Expect(MfaAnswer.Required,"every app","An AND rule still needs MFA",Policy(grant:new{@operator="AND",builtInControls=new[]{"mfa","compliantDevice"}}));
        Expect(MfaAnswer.Required,"every app","An authentication strength that grants MFA counts",Policy(grant:new{@operator="OR",builtInControls=Array.Empty<string>(),authenticationStrength=new{requirementsSatisfied="mfa"}}));
        Expect(MfaAnswer.No,"No Conditional Access policy","A strength that allows one factor doesn't count",Policy(grant:new{@operator="OR",builtInControls=Array.Empty<string>(),authenticationStrength=new{requirementsSatisfied="none"}}));
        Expect(MfaAnswer.Partly,"certain locations and risky sign-ins","Conditions that narrow the policy are named",Policy(when:new(){["locations"]=new{includeLocations=new[]{"All"},excludeLocations=new[]{"AllTrusted"}},["signInRiskLevels"]=new[]{"high"}}));
        Expect(MfaAnswer.Required,"every app","Conditions that include everything don't narrow it",Policy(when:new(){["locations"]=new{includeLocations=new[]{"All"},excludeLocations=Array.Empty<string>()},["platforms"]=new{includePlatforms=new[]{"all"}},["clientAppTypes"]=new[]{"browser","mobileAppsAndDesktopClients"}}));
        Expect(MfaAnswer.Possible,"chooses apps with a filter","An app filter is left for Entra to decide",Policy(filter:new{mode="exclude",rule="CustomSecurityAttribute.A_B -eq \"C\""}));
        Expect(MfaAnswer.Required,"names this app","A named app is covered whatever the filter says",Policy(include:new[]{id},filter:new{mode="include",rule="x"}));
        Expect(MfaAnswer.No,"other apps or people","A policy for nobody doesn't count",Policy(users:new{includeUsers=new[]{"None"}}));
        Expect(MfaAnswer.No,"No Conditional Access policy","Policies for services and block rules are ignored",Policy(when:new(){["clientApplications"]=new{includeServicePrincipals=new[]{"ServicePrincipalsInMyTenant"}}}),Policy(grant:new{@operator="OR",builtInControls=new[]{"block"}}));
        MfaVerdict With(bool? defaults,params JsonElement[] policies)=>MfaVerdict.For(policies,App,defaults);
        check(With(true) is {Answer:MfaAnswer.NotGuaranteed,Title:"MFA isn’t guaranteed for this app"} soft && soft.Detail.StartsWith("No Conditional Access policy asks for it. Security defaults protect admins") &&
            With(false) is {Answer:MfaAnswer.No,Title:"Nothing requires MFA for this app",Detail:"No policy asks for it, and security defaults are off."} &&
            With(null) is {Answer:MfaAnswer.No,Title:"No policy requires MFA for this app"} unsure && unsure.Detail.EndsWith("couldn’t be checked."),"The answer without a policy depends on security defaults");
        check(With(true,Policy()).Answer==MfaAnswer.Required && With(true,Policy(state:"enabledForReportingButNotEnforced")) is {Answer:MfaAnswer.ReportOnly} waiting && waiting.Detail.EndsWith("still on.") &&
            With(false,Policy(exclude:new[]{id})).Detail=="“Require MFA” excludes this app. Security defaults are off.","Policies count first, whatever security defaults say");
        MethodEvidence[] off=[new("Email OTP","disabled"),new("SMS","disabled"),new("Passkeys (FIDO2)","enabled for all")],codes=[new("Email OTP","enabled for all"),new("SMS","disabled")];
        check(For(Policy()).Blocked(off,false)!.Contains("can’t finish signing in") && For().Blocked(off,false)==null && For(Policy()).Blocked([new("SMS","unverified")],false)==null,"MFA without any second factor turned on is a warning");
        check(For(Policy()).Blocked(codes,true)!.Contains("can’t count twice") && For(Policy()).Blocked(codes,false)==null,"An email code can't be both the first and the second factor");
    }

    public static async Task Run(Action<bool,string> check)
    {
        CheckMfa(check);
        var (graph,fake)=await Connect();
        async Task Reject(Func<Task> action,string part,string reason)
        {
            string said="";
            try{await action();}catch(InvalidDataException e){said=e.Message;}
            check(said.Contains(part),reason+(said.Contains(part)?"":": "+said));
        }
        async Task<Guid[]> Search(string text)=>(await graph.SearchPeople(text,default)).Found.Select(p=>p.Id).ToArray();
        check((await Search("ana@example.org")).SequenceEqual([Ana]) && (await Search("ben@example.org")).SequenceEqual([Ben]) && (await Search("ana_1")).SequenceEqual([Ana]) &&
            (await Search("sil")).SequenceEqual([Ana]) && (await Search(Ben.ToString())).SequenceEqual([Ben]) && (await Search("nobody")).Length==0 && (await Search("O'Brien")).Length==0,
            "People are found by email, email code address, username, name and object ID");
        check(await graph.OnePerson("ben@example.org",default)==Ben && await graph.OnePerson("ana_1",default)==Ana && await graph.OnePerson("x@example.org",default)==null,"One person is found by any sign-in name");

        var custom=await graph.FindAttributes(default);
        var ana=(await graph.ReadPerson(Ana,custom,default))!;
        check(ana.Name=="Ana Silva" && ana.SignIn=="ana@example.org" && ana.Kind=="Email and password" && ana.Alias=="ana_1" && ana.UsernameIssue==null && ana.Text(Tier)=="Gold" && ana.Text(Level)=="2" && ana.Text(Vip)=="" &&
            ana.Groups.Select(g=>g.Name).SequenceEqual(["Mail list","Portal"]) && ana.Groups[0].Fixed!.StartsWith("Email group") && ana.Groups[1].Fixed==null && ana.Locked==null,"One person is read with custom attributes, groups and username");
        var ben=(await graph.ReadPerson(Ben,custom,default))!;
        PersonProfile Ways(params object[] ways)=>new(Ana,new(){["identities"]=System.Text.Json.JsonSerializer.SerializeToElement(ways)},[],[],null,"example.org");
        check(Ways(Id("federated","mail","a@example.org"),Id("emailAddress","example.org","a@example.org")).Kind=="Email and password" && Ways(Id("federated","mail","a@example.org"),Id("userName","example.org","a_1")).Kind=="Email code",
            "With both sign-ins Entra asks for a password, and with a code and a username for a code");
        check(ben.Kind=="Email code" && ben.SignIn=="ben@example.org" && !ben.Enabled && ben.UsernameIssue!=null,"An email code customer can't have a username");
        var many=Enumerable.Range(0,60).Select(i=>new UpdateField(-1,ProfileFake.Prefix+"Attribute"+i)).ToArray();
        check(await graph.ReadPerson(Ana,many,default)!=null && await graph.ReadPerson(Guid.NewGuid(),custom,default)==null,"Many attributes are read in parts, and a missing user is reported");
        var facts=await graph.ReadFacts(Ana,default);
        check(facts.Factors.SequenceEqual(["Password","Phone, ends in 00"]) && facts.FactorIssue==null && facts.LastSignIn==null && facts.SignInIssue!.Contains("P1"),"Second factors are read even when sign-in activity isn't available");

        UpdateField F(string name)=>custom.FirstOrDefault(f=>f.Name==name)??new(-1,name);
        PersonEdit Edit(PersonProfile person,string name,object? value)=>new(F(name),person.Value(name),value);
        var saved=await graph.SavePerson(ana,[Edit(ana,"city",null),Edit(ana,Tier,"Silver"),Edit(ana,Vip,true),Edit(ana,"mobilePhone","+1 555 0100"),Edit(ana,"Username","ana_2")],[new(Portal,"Portal",false),new(Beta,"Beta testers",true)],default);
        check(saved.All(s=>s.Problem==null) && saved.Select(s=>s.Name).SequenceEqual(["Details","Mobile phone","Username","Remove from Portal","Add to Beta testers"]) && fake[Ana,"city"]==null && fake[Ana,"displayName"] is "Ana Silva" &&
            fake.Writes.Count==5 && !fake.Member(Portal,Ana) && fake.Member(Beta,Ana),"Details, phone, username and groups are saved in separate requests, and a blank clears a value");
        var after=(await graph.ReadPerson(Ana,custom,default))!;
        check(after.Text(Tier)=="Silver" && after.Value(Vip) is true && after.Alias=="ana_2" && after.Text(Level)=="2" && after.Identities.Length==3,"Everything that wasn't changed stays as it was");
        // Lists, dates and choices.
        saved=await graph.SavePerson(after,[Edit(after,"employeeHireDate","2026-01-31"),Edit(after,"employeeType","Contractor"),Edit(after,"ageGroup","NotAdult"),Edit(after,"consentProvidedForMinor","Granted"),
            Edit(after,"businessPhones","+1 555 0101"),Edit(after,"mobilePhone","+1 555 0102"),Edit(after,"otherMails","a@example.org, b@example.org"),Edit(after,"faxNumber","+1 555 0103")],[],default);
        check(saved.All(s=>s.Problem==null) && saved.Select(s=>s.Name).SequenceEqual(["Details","Phone numbers","Other emails","Fax number"]) && fake[Ana,"employeeHireDate"] is JsonElement{ValueKind:JsonValueKind.String} hired && hired.GetString()=="2026-01-31T00:00:00Z" &&
            fake[Ana,"businessPhones"] is JsonElement{ValueKind:JsonValueKind.Array} lines && lines.GetArrayLength()==1 && fake[Ana,"otherMails"] is JsonElement mails && mails.GetArrayLength()==2,"Dates and lists are sent the way Entra stores them");
        after=(await graph.ReadPerson(Ana,custom,default))!;
        check(after.Text("employeeHireDate")=="2026-01-31" && after.Text("otherMails")=="a@example.org, b@example.org" && after.Text("businessPhones")=="+1 555 0101" && after.Text("ageGroup")=="NotAdult","New attributes read back as they were typed");
        saved=await graph.SavePerson(after,[Edit(after,"otherMails",null),Edit(after,"businessPhones",null),Edit(after,"employeeHireDate",null)],[],default);
        check(saved.All(s=>s.Problem==null) && fake[Ana,"otherMails"] is JsonElement{ValueKind:JsonValueKind.Array} none && none.GetArrayLength()==0 && fake[Ana,"employeeHireDate"]==null,"A cleared list is sent empty, not as nothing");
        after=(await graph.ReadPerson(Ana,custom,default))!;
        fake.NoFax=true;
        saved=await graph.SavePerson(after,[Edit(after,"faxNumber",null),Edit(after,"city","Braga")],[],default);
        check(saved.Select(s=>(s.Name,s.Problem==null)).SequenceEqual([("Details",true),("Fax number",false)]) && UpdateField.FaxRefused && !UpdateField.ForFiles.Contains("faxNumber") && UpdateField.ForFiles.Contains("employeeType"),
            "If Entra refuses a fax number, everything else is saved and the files stop offering it");
        UpdateField.FaxRefused=false;
        fake.NoFax=false;
        (object? Value,string? Issue) Typed(string name,string text)=>PersonProfile.Parse(new(-1,name),name,text);
        check(Typed("otherMails"," a@b.example ; c@d.example,a@b.example").Value is "a@b.example, c@d.example" && Typed("otherMails","a@b").Issue!=null && Typed("employeeHireDate","2026-02-30").Issue!=null && Typed("ageGroup","Adult").Issue==null && Typed("ageGroup","Old").Issue!=null &&
            Typed("employeeHireDate","") is {Value:null,Issue:null},"Each new attribute says what it accepts");
        check(PersonProfile.Editable.Length==PersonProfile.Editable.Distinct().Count() && UpdateField.Standard.Keys.Concat(UpdateField.CreateOnly.Keys).Concat(UpdateField.OnePerson.Keys).ToHashSet().SetEquals(PersonProfile.Editable),"Every attribute is in one group");
        after=(await graph.ReadPerson(Ana,custom,default))!;
        int writes=fake.Writes.Count;
        await Reject(()=>graph.SavePerson(ana,[Edit(ana,Tier,"Bronze")],[],default),"changed in Entra after you opened","A change made elsewhere stops the save");
        await Reject(()=>graph.SavePerson(after,[Edit(after,Level,"high")],[],default),"Check the values","A value of the wrong type is never sent");
        await Reject(()=>graph.SavePerson(after,[Edit(after,"displayName",null)],[],default),"Check the values","The display name can't be cleared");
        await Reject(()=>graph.SavePerson(after,[new(new(-1,"accountEnabled"),true,"false")],[],default),"Check the values","Only details on the page can be saved");
        await Reject(()=>graph.SavePerson(after,[new(new(-1,Tier,"Boolean"),null,true)],[],default),"no longer matches this tenant","An attribute with another type is refused");
        var root=(await graph.ReadPerson(Root,custom,default))!;
        check(root.Administrator && root.Locked!=null && root.Groups[0].Role,"Administrators are read-only");
        await Reject(()=>graph.SavePerson(root,[Edit(root,"city","Oslo")],[],default),"administrator role","An administrator can't be changed here");
        check(fake.Writes.Count==writes,"Refused changes send nothing");
        saved=await graph.SavePerson(after,[Edit(after,"city","Oslo")],[new(Mail,"Mail list",false),new(Beta,"Beta testers",false)],default);
        check(saved[0].Problem==null && saved[1].Problem!.Contains("security groups") && saved[2].Problem=="Not tried" && fake.Member(Beta,Ana),"The first problem stops the rest, and says what was saved");
        fake.HideGroups=true;
        check((await graph.ReadPerson(Ana,custom,default))! is {GroupIssue:not null,Groups.Length:0},"Missing group access is explained");
        check(Graph.SaveScopes([Edit(after,"city","A")],false).SequenceEqual(["User.ReadUpdate.All"]) && Graph.SaveScopes([Edit(after,"mobilePhone","1"),Edit(after,"Username","a")],true)
            .SequenceEqual(["User-Phone.ReadWrite.All","User.ManageIdentities.All","GroupMember.ReadWrite.All"]) &&
            Graph.SaveScopes([Edit(after,"businessPhones","1"),Edit(after,"mobilePhone","1"),Edit(after,"otherMails","a@b.example")],false).SequenceEqual(["User-Phone.ReadWrite.All","User-Mail.ReadWrite.All"]),"Each save asks only for the access it needs");
    }
}
