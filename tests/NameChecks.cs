using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using Eeid;

// The unknown display name job: the count in the app, the CSV and the setup folder.
internal sealed class NameChecks:HttpMessageHandler
{
    internal static readonly Guid Tenant=Guid.Parse("33333333-3333-3333-3333-333333333333");
    UnknownPerson[] people=People;
    int writes;
    string asked="";
    internal static readonly UnknownPerson[] People=[new(new(1,0,0,new byte[8]),"Mia","Berg"),new(new(2,0,0,new byte[8]),"Noor",""),new(new(3,0,0,new byte[8]),"",""),new(new(4,0,0,new byte[8]),"=SUM(A1)","Test")];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        HttpResponseMessage Json(object value)=>new(){Content=JsonContent.Create(value)};
        if(request.Method!=HttpMethod.Get){writes++;return Task.FromResult(Json(new{}));}
        var url=Uri.UnescapeDataString(request.RequestUri!.ToString());
        if(url.Contains("/organization"))return Task.FromResult(Json(new{value=new[]{new{id=Tenant,displayName="Pilot",tenantType="CIAM",verifiedDomains=new[]{new{isDefault=true,name="pilot.example"}}}}}));
        asked=url;
        object Row(UnknownPerson p,string name)=>new{id=p.Id,displayName=name,givenName=p.First+" ",surname=p.Last==""?null:p.Last};
        if(url.Contains("page=2"))return Task.FromResult(Json(new{value=people.Skip(2).Select(p=>Row(p,"Unknown")).Append(Row(new(Guid.NewGuid(),"Already","Named"),"Already Named"))}));
        return Task.FromResult(Json(new Dictionary<string,object>{["value"]=people.Take(2).Select(p=>Row(p,"unknown")),["@odata.nextLink"]="https://graph.microsoft.com/v1.0/users?page=2"}));
    }

    // A connected tenant for the guided setup.
    internal static Graph Directory(params UnknownPerson[] people)
    {
        var graph=new Graph(new HttpClient(new NameChecks{people=people}),_=>Task.FromResult("mock"),Tenant);
        Task.Run(()=>graph.VerifyTenant(default)).GetAwaiter().GetResult();
        return graph;
    }

    internal static async Task Run(Action<bool,string> check)
    {
        using var fake=new NameChecks();
        using var http=new HttpClient(fake);
        var found=await new Graph(http,_=>Task.FromResult("mock"),Tenant).UnknownPeople(_=>{},default);
        check(found.SequenceEqual(People) && fake.writes==0 && fake.asked!="","Unknown people are read across pages without writes, and anyone already named is left out");
        var person=People[0];
        check(person.Name(false,false)=="Mia Berg" && person.Name(true,false)=="Berg, Mia" && People[1].Name(false,false)==null && People[1].Name(true,true)=="Noor" && People[2].Name(false,true)==null &&
            new UnknownPerson(default,"Unknown","").Name(false,true)==null && new UnknownPerson(default,new string('a',200),new string('b',100)).Name(false,false)==null,"Names follow the chosen style and are never invented");
        var (text,count)=Graph.NameFile(People,true,true);
        check(count==3 && text.Split(Environment.NewLine)[1]==person.Id+",\"Berg, Mia\"","The CSV quotes names with commas");
        check(Graph.NameFile(People,false,true) is {Count:2} plain && !plain.Text.Contains("SUM"),"The CSV leaves out a name a spreadsheet would run");

        var hand=new NameHandoff(Tenant,"Contoso External",false,false,true,null);
        var files=hand.Files();
        check(files.Keys.Order().SequenceEqual(["Deploy.ps1","DisplayNames.ps1","PERMISSIONS.md","ROLLBACK.md","START-HERE.md","TEST-PLAN.md"]) && files.Values.All(f=>!f.Contains("__") && !f.Contains("# SHARED") && !f.Contains("# SETTINGS")),"The setup folder is complete");
        check(files["START-HERE.md"].Contains("every hour") && files["START-HERE.md"].Contains("Ada Lovelace") && files["START-HERE.md"].Contains("-HostTenant <Azure tenant ID>") && files["START-HERE.md"].Contains(Tenant.ToString()) &&
            files["Deploy.ps1"].Contains("[guid]$HostTenant") && files["Deploy.ps1"].Contains("'DisplayNames.ps1'") && files["Deploy.ps1"].Contains("$Book='EEID-DisplayNames'"),"A cloud team is asked for its own Azure details");
        check(files["PERMISSIONS.md"].Contains("`User.Read.All`") && files["PERMISSIONS.md"].Contains("`User.ReadUpdate.All`") && !files["PERMISSIONS.md"].Contains("Group"),"The job asks for two permissions, one to preview and one to write");
        string folder=AppContext.BaseDirectory;
        var azure=new Deployment(Tenant,Guid.NewGuid(),Guid.NewGuid(),"lab","eeid-lab","eastus",Deployment.DefaultRuntime,NameHandoff.Book);
        NameHandoff[] jobs=[hand,hand with{LastFirst=true},hand with{Partial=true,Hourly=false,Azure=azure}];
        for(int i=0;i<jobs.Length;i++)File.WriteAllText(Path.Combine(folder,$"DisplayName{i}.ps1"),jobs[i].Runbook());
        var own=jobs[2].Files();
        check(own["START-HERE.md"].Contains("once a day") && own["START-HERE.md"].Contains("uses that one") && own["Deploy.ps1"].Contains($"$subscription='{azure.Subscription}'") && !own["Deploy.ps1"].Contains("$HostTenant,"),"Known Azure details are built into the deployment");
        File.WriteAllText(Path.Combine(folder,"DisplayNames.ps1"),own["DisplayNames.ps1"]);
        File.WriteAllText(Path.Combine(folder,"NameDeploy.ps1"),own["Deploy.ps1"]);
        var temp=System.IO.Directory.CreateTempSubdirectory("eeid-names-");
        try
        {
            string first=SetupFolder.Save(temp.FullName,"Display names",files),second=SetupFolder.Save(temp.FullName,"Display names",files);
            check(Path.GetFileName(first)=="EEID-Display-names" && Path.GetFileName(second)=="EEID-Display-names-2" && System.IO.Directory.GetFiles(second).Length==6,"Saving again makes a new folder");
        }
        finally{temp.Delete(true);}
        try{Deployment.ForFolder(Tenant,azure with{Host=Tenant},"DisplayNames.ps1",NameHandoff.Book);throw new Exception("Same tenant accepted");}
        catch(InvalidDataException){check(true,"The Azure tenant can't be the external tenant");}
    }
}
