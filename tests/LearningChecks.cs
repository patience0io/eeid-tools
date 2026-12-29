using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Eeid.Archive;
using Eeid;
using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Extensibility;

sealed class LearningChecks:HttpMessageHandler,IMsalHttpClientFactory,ICustomWebUi
{
    readonly Guid tenant=Guid.NewGuid(),app=Guid.NewGuid(),flow=Guid.NewGuid(),subject=Guid.NewGuid();
    Uri? signIn;
    readonly string[] oidc=["37f7f235-527c-4136-accd-4a02d197296e","14dad69e-099b-42c9-810b-d002981feec1","7427e0e9-2fba-42fe-b0c0-848c9e6a8182"];
    public HttpClient GetHttpClient()=>new(this,false);
    public Task<Uri> AcquireAuthorizationCodeAsync(Uri authorizationUri,Uri redirectUri,CancellationToken cancellationToken)
    {
        signIn=authorizationUri;
        throw new OperationCanceledException();
    }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        var uri=request.RequestUri!;
        Task<HttpResponseMessage> Page(params object[] rows)=>Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new{value=rows})});
        if(uri.AbsolutePath=="/v1.0/applications")return Page(new{id=tenant,appId=app,displayName="Lab",signInAudience="AzureADMyOrg",
            publicClient=new{redirectUris=new[]{"http://localhost"}},requiredResourceAccess=new[]{new{resourceAppId="00000003-0000-0000-c000-000000000000",
                resourceAccess=oidc.Select(id=>new{id,type="Scope"})}}});
        if(uri.AbsolutePath=="/v1.0/servicePrincipals")return Page(new{id=Guid.NewGuid(),appId=app,displayName="Lab",accountEnabled=true,appRoleAssignmentRequired=false});
        var f=new Dictionary<string,object>{{"id",flow},{"displayName","Lab"},{"@odata.type",Snapshot.FlowType},
            {"conditions",new{applications=new{includeApplications=new[]{new{appId=app}}}}},
            {"onAuthenticationMethodLoadStart",new{identityProviders=new[]{new{id=FlowSpec.Otp}}}},{"onInteractiveAuthFlowStart",new{isSignUpAllowed=true}}};
        if(uri.AbsolutePath=="/v1.0/"+Snapshot.Flows)return Page(f);
        if(uri.AbsolutePath=="/v1.0/"+Snapshot.Flows+"/"+flow)return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(f)});
        if(uri.AbsolutePath.EndsWith("/identityProviders"))return Page(new{id=FlowSpec.Otp});
        if(uri.Host=="contoso.ciamlogin.com" && uri.AbsolutePath.Contains("openid-configuration"))
            return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new{
                authorization_endpoint=$"https://contoso.ciamlogin.com/{tenant}/oauth2/v2.0/authorize",
                token_endpoint=$"https://contoso.ciamlogin.com/{tenant}/oauth2/v2.0/token",issuer=$"https://contoso.ciamlogin.com/{tenant}/v2.0"})});
        if(request.Method==HttpMethod.Get && uri.PathAndQuery==$"/v1.0/users/{subject}?$select=id")
            return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new{id=subject})});
        if(uri.AbsolutePath=="/v1.0/organization")
            return Task.FromResult(new HttpResponseMessage{Content=JsonContent.Create(new{value=new[]{new{
                id=tenant,displayName="Example Lab",tenantType="CIAM",verifiedDomains=new[]{new{name="contoso.onmicrosoft.com",isDefault=true,isInitial=true}}}}})});
        throw new Exception("Unexpected lab request "+uri.AbsolutePath);
    }

    internal static Task Run(Action<bool,string> check)=>new LearningChecks().Verify(check);
    async Task Verify(Action<bool,string> check)
    {
        var directory=Directory.CreateTempSubdirectory("eeid-lab-");
        var path=Path.Combine(directory.FullName,"state.json");
        var disk=LearningStore.Open(path);
        var plan=disk.For(tenant);
        plan.Step=7;
        plan.ChangeSignIn(false,false);
        plan.Names=false;
        plan.Select(flow,app);
        plan.Real=false;plan.Factor=SecondFactor.Sms|SecondFactor.Authenticator;plan.TwoHolders=true;
        plan.Created=plan.Admins=plan.Emergency=plan.RecoveryLater=plan.Attested=true;
        plan.TestedAt=DateTimeOffset.UtcNow;
        disk.Last=tenant;
        disk.Save();
        var loaded=LearningStore.Open(path);
        check(!loaded.Unavailable && loaded.Last==tenant && loaded.For(tenant) is {Step:7,Factor:SecondFactor.Sms|SecondFactor.Authenticator,Protected:true,Security:true,Experience:true,TestedAt:not null} back && back.App==app &&
            !loaded.For(Guid.NewGuid()).Begun && !loaded.For(Guid.Empty).Begun,"Answers and confirmed steps are saved for each tenant");
        check(!File.ReadAllText(path).Contains("Subject") && !File.ReadAllText(path).Contains("Email\":"),"Saved progress has no customer details");
        // Saved numbers keep their meaning.
        foreach(var (saved,meaning) in new[]{("0",SecondFactor.None),("1",SecondFactor.Sms),("2",SecondFactor.Email)})
        {
            File.WriteAllText(path,"{\"Plans\":{\""+tenant+"\":{\"Password\":true,\"Factor\":"+saved+"}}}");
            check(LearningStore.Open(path) is {Unavailable:false} one && one.For(tenant).Factor==meaning,"A saved second factor keeps its meaning "+saved);
        }
        File.WriteAllText(path,"{\"Plans\":{\""+tenant+"\":{\"Factor\":8}}}");
        check(LearningStore.Open(path).Unavailable,"An unknown second factor isn’t guessed at");
        using var typed=JsonDocument.Parse("{\"state\":\"enabled\",\"isSoftwareOathEnabled\":false}");
        check(Graph.MethodState(typed.RootElement)=="codes not allowed","Microsoft Authenticator without codes isn’t reported as ready");
        File.WriteAllText(path,"{");
        var broken=LearningStore.Open(path);
        broken.Save();
        check(broken.Unavailable && File.ReadAllText(path)=="{","Unreadable progress is preserved and the wizard works for the session only");
        File.WriteAllText(path,"{\"Plans\":{\""+tenant+"\":{\"Step\":10}}}");
        check(LearningStore.Open(path).Unavailable,"Progress with an unknown step isn’t guessed at");
        File.Delete(path);

        check(LearningStore.Open(path) is {Unavailable:false,Plans.Count:0,Last:var last} && last==Guid.Empty,"Without saved progress the wizard starts fresh");
        directory.Delete(true);

        var graph=new Graph(new HttpClient(new Graph.Watch(this),false),_=>Task.FromResult("fixture"),tenant);
        await graph.VerifyTenant(default);
        var live=await graph.Discover(_=>{},default,helpDesk:true,labOnly:true);
        check(LearningReview.Assess(plan,tenant,live,null).Ready && !LearningReview.Assess(plan,tenant,live with{Items=[..live.Items.Select(x=>x with{LabRedirect=false})]},null).Ready,"Live Graph response supports lab preflight");
        try {await CustomerLab.Request(app,graph.LabAuthority!,this).WithCustomWebUi(this).ExecuteAsync();}
        catch(OperationCanceledException){}
        catch(MsalException) when(signIn!=null){}
        var query=System.Web.HttpUtility.ParseQueryString(signIn!.Query);
        check(signIn.Host=="contoso.ciamlogin.com" && query["client_id"]==app.ToString() && query["response_type"]=="code" &&
            query["prompt"]=="login" && query["code_challenge_method"]=="S256" && query["redirect_uri"]!.StartsWith("http://localhost") &&
            query["scope"]!.Split(' ').ToHashSet().SetEquals(["openid","profile","offline_access"]),"MSAL lab uses interactive CIAM code flow with PKCE and only OIDC scopes");

        var row=new InventoryItem(Graph.Flows,flow.ToString(),"OMIT","User flow",new(){["Sign-up allowed"]="true"}){ProviderKeys=[FlowSpec.Otp]};
        var client=new InventoryItem(Graph.Apps,app.ToString(),"OMIT","OIDC",new(){
            ["Enabled"]="true",["Assignment required"]="false",["Audience"]="AzureADMyOrg"}){LabRedirect=true,LabScopes=true};
        row.Related.Add(client);
        client.Related.Add(row);
        var data=new Inventory(graph.Tenant,DateTimeOffset.UtcNow,[row,client],[]);
        ClaimsPrincipal Claims(Guid tid,Guid aud)=>new(new ClaimsIdentity(new Claim[]{
            new("tid",tid.ToString()),new("aud",aud.ToString()),new("oid",subject.ToString()),new("sub","OMIT"),new("email","OMIT")}));
        var first=CustomerLab.Inspect(Claims(tenant,app),tenant,flow,app,null);
        var again=CustomerLab.Inspect(Claims(tenant,app),tenant,flow,app,first);
        bool Rejected(Guid tid,Guid aud)
        {
            try { CustomerLab.Inspect(Claims(tid,aud),tenant,flow,app,null);return false; }
            catch(InvalidOperationException){return true;}
        }
        check(Rejected(Guid.NewGuid(),app) && Rejected(tenant,Guid.NewGuid()) && !first.Repeated && again.Repeated &&
            again.HasEmail && !again.HasName,"Check token context and repeat customer without displaying personal claim values");
        check(await graph.ConfirmCustomer(first,default) && !await graph.ConfirmCustomer(first with{Tenant=Guid.NewGuid()},default),
            "Account verification requests only the matching object ID in the connected tenant");
        LearningReview Review()=>LearningReview.Assess(plan,tenant,data,again);
        string summary=Review().Summary(plan,tenant,data.ReadAt);
        check(Review().Ready && summary.Contains("Confirmed by you") && summary.Contains("lab") && !summary.Contains("OMIT") &&
            !summary.Contains(subject.ToString()),"Summary separates manual sign-up from Graph lookup and excludes customer and inventory values");
        check(LearningReview.Assess(plan,tenant,null,again).Test==null && LearningReview.Assess(plan,Guid.NewGuid(),data,again).Test==null &&
            LearningReview.Assess(plan,tenant,data with{ReadAt=again.At.AddMinutes(1)},again).Test==null,"Expire evidence on refresh, dirty inventory or tenant mismatch");
        client.Fields["Assignment required"]="true";
        check(!Review().Ready && Review().Test==null,"Block operator-only app in customer playground");
        client.Fields["Assignment required"]="false";
        data.Issues[Graph.Apps]="Unavailable";
        check(!Review().Ready,"Missing permission cannot produce a verified link");
        data.Issues.Clear();
        plan.ChangeSignIn(false,true);
        check(!Review().Ready && plan is {TestedAt:null,Attested:false},"Provider must match the answers, and a new answer clears the test");
        plan.Factor=SecondFactor.Email;
        plan.ChangeSignIn(true,false);
        check(plan.Factor==null,"An email code can’t be both factors");
        plan.Factor=SecondFactor.None;
        plan.Real=true;
        var sure=MfaVerdict.For([PeopleChecks.Policy("Base[line](x)")],plan.App);
        var chosenFactor=plan.Factor;
        plan.Factor=SecondFactor.Sms;
        check(Review().Findings(plan,tenant,sure).Any(f=>f.Status==LearningReview.Outcome.Verified && f.Detail.StartsWith("MFA is required for the test app") && !f.Detail.Contains('[')) &&
            Review().Findings(plan,tenant,MfaVerdict.For([],plan.App,false)).Any(f=>f.Status==LearningReview.Outcome.Open && f.Detail.Contains("Now: Nothing requires MFA for the test app")) &&
            Review().Findings(plan,tenant,MfaVerdict.Unread).Any(f=>f.Status==LearningReview.Outcome.Open && f.Detail.EndsWith("report-only mode.")),"The wizard's results use the live policy for the test app");
        plan.Factor=chosenFactor;
        check(Review().Findings(plan,tenant).Any(f=>f.Status==LearningReview.Outcome.Open && f.Detail.Contains("before real customers")) &&
            !Review().Findings(plan,tenant).Any(f=>f.Detail.Contains("Turn on")),"Results keep a missing second factor open for real customers");
        plan.Real=false;
        plan.Factor=null;
        check(!Review().Ready,"Admin-managed registration checks sign-up setting");
        row.Fields["Sign-up allowed"]="false";
        check(Review().Ready,"Existing-user path uses the same flow with sign-up disabled");
        client.Related.Add(row);
        check(!Review().Ready,"Ambiguous flow association blocks testing");
        plan.Select(flow);
        check(!plan.Attested && plan.App==Guid.Empty,"Selecting a flow clears app and customer acknowledgement");
    }
}
