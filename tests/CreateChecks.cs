using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Eeid;

// Files the way Excel leaves them, and new accounts with details beyond the name.
sealed class CreateChecks : HttpMessageHandler
{
    static readonly Guid Tenant=Guid.Parse("11111111-1111-1111-1111-111111111111");
    readonly List<JsonElement> made=[];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        static HttpResponseMessage Json(object data)=>new(){Content=JsonContent.Create(data)};
        var path=request.RequestUri!.AbsolutePath;
        if(path.EndsWith("organization"))return Json(new{value=new[]{new{id=Tenant,displayName="Test",tenantType="CIAM",verifiedDomains=new[]{new{isDefault=true,name="example.org"}}}}});
        if(path.EndsWith("/extensionProperties"))return Json(new{value=new[]{new{name=ProfileFake.Prefix+"Level",dataType="Integer",targetObjects=new[]{"User"}}}});
        if(request.Method!=HttpMethod.Post)return Json(new{value=Array.Empty<object>()});
        made.Add(await request.Content!.ReadFromJsonAsync<JsonElement>(ct));
        return Json(new{id=Guid.NewGuid()});
    }

    static string Why(string path)
    {
        try{Import.Read(path);return "";}
        catch(Exception ex){return Import.Explain(ex);}
    }

    public static async Task Run(Action<bool,string> check)
    {
        string folder=AppContext.BaseDirectory, path=Path.Combine(folder,"excel.csv");
        File.WriteAllText(path,"AccountType,Email,DisplayName\r\nEmailOTP,test+1@example.org,Zoë\r\n",Import.Spreadsheet);
        check(File.ReadAllBytes(path)[0]==0xEF && Import.Read(path) is {Busy:false,Headers:["AccountType",..]} closed && closed.Records[0][2]=="Zoë","A CSV UTF-8 file from Excel is read, accents included");
        string digest=Import.Read(path).Digest;
        using(new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.Read))
            check(Import.Read(path) is {Busy:true,Records.Count:1} open && open.Digest==digest,"A file that is still open in Excel is read");
        using(new FileStream(path,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            check(Why(path).Contains("locked this file"),"A fully locked file says so");
        foreach(var (text,encoding,part) in new (string,Encoding,string)[]{
            ("Email;DisplayName\na@example.org;A\n",Encoding.UTF8,"semicolons"),("Email,DisplayName,\na@example.org,A,\n",Encoding.UTF8,"Column 3 has no name"),
            ("Email,Email\na@example.org,A\n",Encoding.UTF8,"Two columns are named Email"),("Email,DisplayName\na@example.org,A\nb@example.org\n",Encoding.UTF8,"Row 3 has 1 columns"),
            ("Email,DisplayName\n",Encoding.UTF8,"no rows"),("",new UTF8Encoding(false),"empty"),("Email,DisplayName\na@example.org,Zoë\n",Encoding.Latin1,"CSV UTF-8")})
        {
            File.WriteAllText(path,text,encoding);
            check(Why(path).Contains(part),"An unreadable file says what to fix: "+part);
        }
        check(Why(Path.Combine(folder,"missing.csv")).Contains("moved"),"A missing file says so");

        string level=ProfileFake.Prefix+"Level";
        File.WriteAllText(path,"AccountType,Email,DisplayName,Alias,Department,Level,Country code,Mobile\r\nPassword,ana@example.org,Ana,ana_1,Sales,4,US,+1 555 0100\r\nEmailOTP,ben@example.org,Ben,,,7,,\r\n"+
            "EmailOTP,cat@example.org,Cat,,Sales,high,,\r\nEmailOTP,dan@example.org,Dan,,Sales,1,usa,\r\nEmailOTP,eve@example.org,Eve,eve_1,,,,\r\n",Import.Spreadsheet);
        var file=Import.Read(path);
        UpdateField[] more=[new(3,"Username"),new(4,"department"),new(5,level,"Integer"),new(6,"usageLocation"),new(7,"mobilePhone")];
        var rows=file.Map(1,2,more:more);
        check(rows.Select(r=>r.Status).SequenceEqual(["Unchecked","Unchecked","Invalid","Invalid","Invalid"]) && rows[0].Person is {Username:"ana_1",More.Count:4} && rows[1].Person.More!.Count==1,
            "Other details are read by type, and blank cells are left out");
        check(rows[2].Detail=="Check Level • whole number" && rows[3].Detail.Contains("Country code • two capital letters") && rows[4].Detail.Contains("requires a password account"),"A wrong value names its column and the rule");
        check(file.Map(1,2,more:[])[4] is {Status:"Unchecked",Person:{Username:null,More:null}},"Columns that are left out have no effect");
        foreach(var bad in new[]{"passwordProfile","identities","accountEnabled","givenName2"})
        {
            bool blocked=false;
            try{file.Map(1,2,more:[new(4,bad)]);}catch(InvalidDataException){blocked=true;}
            check(blocked,"A new account can’t set "+bad);
        }
        check(!new UpdateField(0,"mobilePhone").Supported,"Phone numbers are set only when an account is created");

        var fake=new CreateChecks();
        using var http=new HttpClient(fake);
        var graph=new Graph(http,_=>Task.FromResult("fake"),Tenant){Pause=(_,_)=>Task.CompletedTask};
        await graph.ProvisioningAccess(Goal.Provision,true,default,more);
        var runner=new Runner(graph);
        await runner.Run(rows,false,(_,_)=>{},default);
        await runner.Run(rows,true,(_,_)=>{},default);
        var first=fake.made.Single(b=>b.GetProperty("displayName").GetString()=="Ana");
        var second=fake.made.Single(b=>b.GetProperty("displayName").GetString()=="Ben");
        check(fake.made.Count==2 && first.GetProperty("department").GetString()=="Sales" && first.GetProperty(level).GetInt32()==4 && first.GetProperty("usageLocation").GetString()=="US" &&
            first.GetProperty("mobilePhone").GetString()=="+1 555 0100" && first.GetProperty("identities").GetArrayLength()==2 && first.TryGetProperty("passwordProfile",out _),"A password account is created with its details and username");
        check(second.GetProperty(level).GetInt32()==7 && !second.TryGetProperty("department",out _) && second.GetProperty("mail").GetString()=="ben@example.org" && !second.TryGetProperty("passwordProfile",out _),
            "An email code account is created with only the details it has");
        bool refused=false;
        try{await graph.ProvisioningAccess(Goal.Provision,false,default,[new(5,level,"String")]);}catch(InvalidDataException){refused=true;}
        check(refused,"A custom attribute with the wrong type stops before anything is created");

        // The PowerShell suite runs this one against its own simulated tenant.
        path=Path.Combine(folder,"details.csv");
        File.WriteAllText(path,"Email,DisplayName,Department,Level,Preferred\r\nkai@example.org,\"Lee, Kai\",Sales,4,\r\n",Import.Spreadsheet);
        file=Import.Read(path);
        string script=ScriptExport.Build(Goal.Provision,Tenant,file,[0,1,-1,-1],more:[new(2,"department"),new(3,level,"Integer"),new(4,ProfileFake.Prefix+"Preferred","Boolean")]);
        File.WriteAllText(Path.Combine(folder,"Details.ps1"),script);
        check(script.Contains("'Application.Read.All'") && !script.Contains("Sales") && !script.Contains("Lee, Kai") &&
            !ScriptExport.Build(Goal.Provision,Tenant,file,[0,1,-1,-1],more:[new(2,"department")]).Contains("'Application.Read.All'"),"Scripts ask to read attributes only for custom ones, and hold no values");
    }
}
