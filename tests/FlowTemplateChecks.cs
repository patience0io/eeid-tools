using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Eeid;
using Eeid.Archive;

internal sealed class FlowTemplateChecks:HttpMessageHandler
{
    readonly Guid tenant=Guid.NewGuid(),id=Guid.NewGuid();
    bool conflict;
    readonly List<JsonObject> writes=[];
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        HttpResponseMessage Json(object obj)=>new(){Content=JsonContent.Create(obj)};
        var uri=request.RequestUri!;
        if(uri.AbsolutePath=="/v1.0/organization" && request.Method==HttpMethod.Get)
            return Json(new{value=new[]{new{id=tenant,tenantType="CIAM",displayName="Lab",verifiedDomains=new[]{new{isDefault=true,name="pilot.example"}}}}});
        if(uri.AbsolutePath!="/v1.0/"+Snapshot.Flows)throw new Exception("Unexpected flow endpoint");
        if(request.Method==HttpMethod.Get)
        {
            if(uri.Query=="")return Json(new Dictionary<string,object>{{"value",Array.Empty<object>()},{"@odata.nextLink",uri+"?page=2"}});
            return Json(new{value=new[]{new{displayName=conflict?"test flow":"Other"}}});
        }
        if(request.Method!=HttpMethod.Post)throw new Exception("Unexpected flow write");
        var payload=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
        writes.Add(payload);
        var response=payload.DeepClone();
        response["id"]=id;
        return Json(response);
    }

    internal static async Task Run(Action<bool,string> check)
    {
        using var handler=new FlowTemplateChecks();
        using var http=new HttpClient(handler);
        var graph=new Graph(http,_=>Task.FromResult("mock"),handler.tenant);
        await graph.VerifyTenant(default);
        var draft=new FlowDraft(handler.tenant,FlowTemplate.All[0],"Test Flow",true);
        foreach(var option in FlowTemplate.All)
        {
            var body=(draft with{Template=option,Names=option.SignUp}).Body();
            check(body["onInteractiveAuthFlowStart"]!["isSignUpAllowed"]!.GetValue<bool>()==option.SignUp &&
                body["onAuthenticationMethodLoadStart"]!["identityProviders"]![0]!["id"]!.ToString()==option.Provider &&
                !body.ContainsKey("conditions") && !body.ToString().Contains("\"displayName\": \"Display Name\"") &&
                (body["onAttributeCollection"]!=null)==option.SignUp,"Unbound flow template "+option.Name);
        }
        string[] Fields(FlowDraft f)=>f.Body()["onAttributeCollection"]!["attributeCollectionPage"]!["views"]![0]!["inputs"]!.AsArray()
            .Select(x=>x!["attribute"]!.ToString()).ToArray();
        check(Fields(draft).SequenceEqual(["email","givenName","surname"]) && Fields(draft with{Names=false}).SequenceEqual(["email"]),
            "Sign-up only collects requested fields");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"NewFlow.ps1"),draft.Script());
        check(await graph.CreateFromTemplate(draft,false,default)==null && !handler.writes.Any(),"Preview never writes");
        handler.conflict=true;
        try{await graph.CreateFromTemplate(draft,true,default);throw new Exception("Duplicate allowed");}
        catch(InvalidDataException){check(handler.writes.Count==0,"Duplicate created after review detected on second page");}
        handler.conflict=false;
        try{await graph.CreateFromTemplate(draft with{TenantId=Guid.NewGuid()},true,default);throw new Exception("Wrong tenant accepted");}
        catch(InvalidDataException){check(handler.writes.Count==0,"Flow template rejects tenant switch");}
        check(await graph.CreateFromTemplate(draft,true,default)==handler.id && JsonNode.DeepEquals(handler.writes.Single(),draft.Body()),
            "Only one reviewed flow created");
    }
}
