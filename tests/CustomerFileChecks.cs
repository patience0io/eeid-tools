using System.Net.Http;
using System.Net.Http.Json;
using Eeid;

// A small tenant with customers, an administrator and values that are risky in a spreadsheet.
sealed class CustomerFileChecks : HttpMessageHandler
{
    static readonly Guid Tenant=Guid.Parse("11111111-1111-1111-1111-111111111111");
    public int Writes;
    // One more person, whose account was replaced.
    public bool Replaced;
    static object User(int n,string upn,object[] identities,object? extra=null,bool enabled=true,string type="Member",string? city=null,object? level=null,string? creation="LocalAccount")=>new Dictionary<string,object?>{
        ["id"]=new Guid(n,0,0,new byte[8]),["userType"]=type,["accountEnabled"]=enabled,["creationType"]=creation,["userPrincipalName"]=upn,["mail"]=null,["onPremisesSyncEnabled"]=null,
        ["identities"]=identities.Append(new{signInType="userPrincipalName",issuer="contoso.example",issuerAssignedId=upn}).ToArray(),["city"]=city,[ProfileFake.Prefix+"Level"]=level};
    static object Local(string email)=>new{signInType="emailAddress",issuer="contoso.example",issuerAssignedId=email};
    static object Code(string email)=>new{signInType="federated",issuer="mail",issuerAssignedId=email};

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if(request.Method!=HttpMethod.Get)Writes++;
        static HttpResponseMessage Json(object item)=>new(){Content=JsonContent.Create(item)};
        var url=request.RequestUri!;
        string path=url.AbsolutePath[6..];
        if(path=="organization")return Task.FromResult(Json(new{value=new[]{new{id=Tenant,displayName="Test",tenantType="CIAM",verifiedDomains=new[]{new{isDefault=true,name="contoso.example"}}}}}));
        if(path!="users")throw new Exception("Unexpected "+path);
        if(url.Query=="?page=2")return Task.FromResult(Json(new{value=new[]{
            User(4,"d@contoso.example",[Code("dee@example.org")],city:"Paris"),
            User(5,"e@contoso.example",[Local("eve@example.org")],enabled:false,city:"-2+3"),
            User(6,"admin@contoso.example",[],creation:null)}.Concat(Replaced?new[]{User(7,"f@contoso.example",[Code(new Guid(7,0,0,new byte[8])+"@archived.invalid")],creation:null)}:Array.Empty<object>())}));
        return Task.FromResult(Json(new Dictionary<string,object>{["value"]=new[]{
            User(1,"a@contoso.example",[Local("ana@example.org")],city:"Oslo, Norway",level:-3),
            User(2,"b@contoso.example",[Local("bo@example.org"),new{signInType="userName",issuer="contoso.example",issuerAssignedId="bo1"}],city:"=HYPERLINK(\"x\")"),
            User(3,"g@contoso.example",[Local("guest@example.org")],type:"Guest")},
            ["@odata.nextLink"]="https://graph.microsoft.com/v1.0/users?page=2"}));
    }


    public static async Task Run(Action<bool,string> check)
    {
        var fake=new CustomerFileChecks();
        using var http=new HttpClient(fake);
        var graph=new Graph(http,_=>Task.FromResult("fake"),Tenant);
        await graph.VerifyTenant(default);
        var level=new UpdateField(-1,ProfileFake.Prefix+"Level","Integer");
        var byEmail=await graph.CurrentValues([("city",new(-1,"city")),("Level",level)],false,_=>{},default);
        var lines=byEmail.Text.Trim().Split(Environment.NewLine);
        check(lines[0]=="Email,city,Level" && lines[1]=="ana@example.org,\"Oslo, Norway\",-3" && byEmail.Included==3,"Current values keep commas and negative numbers");
        check(lines[2]=="bo@example.org,," && lines[3]=="eve@example.org,," && byEmail.Blanked==2,"Spreadsheet formulas are left blank and counted");
        check(byEmail.LeftOut==3 && !byEmail.Text.Contains("guest") && !byEmail.Text.Contains("admin"),"Guests, administrators and people without a local email are left out");
        var byId=await graph.CurrentValues([("Username",new(-1,"Username"))],true,_=>{},default);
        check(byId.Included==4 && byId.Text.Contains(new Guid(2,0,0,new byte[8])+",bo1"),"Matching by ID includes email code customers and usernames");
        var toCode=await graph.EligibleCustomers(Goal.ToOtp,_=>{},default);
        check(toCode.Included==1 && toCode.Text.Contains("ana@example.org") && toCode.LeftOut.Sum(r=>r.Count)==5 && toCode.LeftOut.Any(r=>r.Reason.StartsWith("Has a username")),
            "Eligible list follows the conversion rules and explains the rest");
        var toPassword=await graph.EligibleCustomers(Goal.ToPassword,_=>{},default);
        check(toPassword.Included==1 && toPassword.Text.Contains(new Guid(4,0,0,new byte[8])+",dee@example.org"),"Email code customers are found for passwords");
        fake.Replaced=true;
        foreach(var goal in new[]{Goal.ToPassword,Goal.ToOtp})
        {
            var found=await graph.EligibleCustomers(goal,_=>{},default);
            check(found.Included==1 && found.LeftOut.Contains((Switcher.Replaced,1)) && !found.Text.Contains("archived"),$"A replaced account is left out by name ({goal})");
        }
        check(fake.Writes==0,"Preparing files never writes to the tenant");
    }
}
