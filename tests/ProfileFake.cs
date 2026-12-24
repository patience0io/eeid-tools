using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;

sealed class ProfileFake : HttpMessageHandler
{
    public const string Id = "22222222-2222-2222-2222-222222222222";
    public const string Prefix = "extension_33333333333333333333333333333333_";
    public string Label = "Original";
    public int Patches;
    public bool Minimal;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        HttpResponseMessage Json(object item) => new() { Content = JsonContent.Create(item) };
        var path = request.RequestUri!.AbsolutePath;
        if (path.EndsWith("organization"))
            return Json(new { value = new[] { new { id="11111111-1111-1111-1111-111111111111", displayName="Test", tenantType="CIAM",
                verifiedDomains=new[] { new { isDefault=true,name="example.org" } } } } });
        if (path.EndsWith("/extensionProperties"))
            return Json(new { value=new[] {
                new { name=Prefix+"Level",dataType="Integer",targetObjects=new[]{"User"} },
                new { name=Prefix+"Preferred",dataType="Boolean",targetObjects=new[]{"User"} }
            } });
        if (!path.EndsWith("/users/"+Id)) throw new Exception("Wrong user");
        if (request.Method == HttpMethod.Get)
            return Json(new Dictionary<string,object> { ["id"]=Id, ["displayName"]=Label, ["city"]="Boston",
                ["employeeId"]=Patches==0 ? "0001" : "0007", [Prefix+"Level"]=Patches==0 ? 1 : 0, [Prefix+"Preferred"]=Patches==0 });
        if (request.Method != HttpMethod.Patch) throw new Exception("Unexpected method");
        Patches++;
        var data = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
        Label = data.GetProperty("displayName").GetString()!;
        Minimal = data.EnumerateObject().Count()==4 && data.GetProperty("employeeId").GetString()=="0007"
            && data.GetProperty(Prefix+"Level").GetInt32()==0 && !data.GetProperty(Prefix+"Preferred").GetBoolean();
        return new HttpResponseMessage(System.Net.HttpStatusCode.NoContent);
    }
}
