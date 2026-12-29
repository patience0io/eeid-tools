using System.IO;
using System.Text.Json;
using Eeid;

// What an app gets as the ID of a customer, compared with the decision for the tenant.
static class AppIdentityChecks
{
    const string Store="0123456789abcdef0123456789abcdef";

    static AppClaims Saml(string? attribute,string extra="")=>new([],attribute==null?null:JsonDocument.Parse($$"""
        {"includeBasicClaimSet":true,"claims":[{"@odata.type":"#microsoft.graph.samlNameIdClaim","nameIdFormat":"persistent","configurations":[{"condition":null,"attribute":{{attribute}}{{extra}}}]}]}
        """).RootElement,true);
    static string User(string id)=>$$"""{"@odata.type":"#microsoft.graph.sourcedAttribute","source":"user","id":"{{id}}"}""";

    public static async Task Run(Action<bool,string> check)
    {
        string own=$"extension_{Store}_PersonId";
        string Line(PersonKey? key,bool saml,AppClaims? claims){var v=AppIdentity.Judge(key,"PersonId",saml,claims);return $"{v.Chip}/{v.Tone}";}
        check(Line(PersonKey.OwnId,true,Saml(User(own)))=="PersonId/Good" && Line(PersonKey.OwnId,true,Saml(User(own.ToLowerInvariant())))=="PersonId/Good" &&
            Line(PersonKey.Email,true,Saml(User("mail")))=="Email address/Good" && Line(PersonKey.ObjectId,true,Saml(User(" objectId ")))=="Object ID/Good","A NameID that follows the decision is confirmed");
        check(Line(PersonKey.OwnId,true,Saml(null))=="Username (UPN)/Warn" && Line(PersonKey.OwnId,true,Saml(User("mail")))=="Email address/Warn" && Line(PersonKey.Email,true,Saml(User($"extension_{Store}_LoyaltyNumber")))=="LoyaltyNumber/Warn" &&
            Line(PersonKey.OwnId,true,Saml(User($"extension_{Store}_OtherPersonId")))=="OtherPersonId/Warn","Another NameID is named, and no setting means the username");
        check(Line(PersonKey.Email,true,Saml(User("mail"),""","transformations":[{"@odata.type":"#microsoft.graph.toUppercaseTransformation"}]"""))=="Custom value/Warn" &&
            Line(PersonKey.OwnId,true,Saml("""{"@odata.type":"#microsoft.graph.valueBasedAttribute","value":"fixed"}"""))=="Custom value/Warn" &&
            Line(PersonKey.Email,true,Saml(User("mail"),"},{\"attribute\":"+User("userPrincipalName")))=="Depends on the person/Warn","A changed, fixed or varying value isn’t taken for the attribute itself");
        check(Line(null,true,Saml(User("mail")))=="Email address/Plain" && Line(PersonKey.Unsure,true,null)=="Not decided/Plain" && Line(PersonKey.OwnId,true,null)=="PersonId/Plain" && Line(PersonKey.OwnId,true,new([],null,false))=="PersonId/Plain",
            "Without a decision or without access, nothing is called right or wrong");
        var claim=new AppClaims([],JsonDocument.Parse($$"""{"claims":[{"@odata.type":"#microsoft.graph.customClaim","name":"pid","configurations":[{"attribute":{{User(own)}}}]}]}""").RootElement,true);
        check(Line(PersonKey.OwnId,false,new([own],null,false))=="PersonId/Good" && Line(PersonKey.OwnId,false,claim)=="PersonId/Good" && Line(PersonKey.OwnId,false,new([],null,true))=="Not sent/Warn" &&
            Line(PersonKey.OwnId,false,new([],null,false))=="PersonId/Plain" && Line(PersonKey.ObjectId,false,null)=="Object ID/Plain" && Line(PersonKey.Email,false,null)=="Email address/Plain","OpenID Connect apps get an ID of your own only from a claim");
        check(Line(PersonKey.OwnId,true,new([],JsonDocument.Parse("""{"claims":null}""").RootElement,true))=="Username (UPN)/Warn" && Line(PersonKey.OwnId,true,new([],JsonDocument.Parse("""{"claims":[{"@odata.type":"#microsoft.graph.samlNameIdClaim"}]}""").RootElement,true))=="Custom value/Warn","An incomplete policy doesn’t break the page");
        check(AppIdentity.ValidName("PersonId") && !AppIdentity.ValidName("") && !AppIdentity.ValidName("1Person") && !AppIdentity.ValidName("Person ID") && !AppIdentity.ValidName(new string('a',65)),"Attribute names follow the rules of Entra");

        InventoryItem App(string name,string kind,string purpose="")=>new(Graph.Apps,Guid.NewGuid().ToString(),name,kind,purpose==""?new():new(){["Tool purpose"]=purpose});
        check(App("EEID Tools - SSO Test App (SAML 2.0)","SAML") is {ToolApp:true} tester && AppIdentity.Shown(tester) && AppIdentity.Shown(App("EEID Tools - SSO Test App (OIDC)","OIDC","SSO Test App · OIDC")) && AppIdentity.Shown(App("Portal","SAML")) &&
            !AppIdentity.Shown(App("EEID Tools - Full administration","OIDC","Operator desktop client")) && !AppIdentity.Shown(App("EEID Tools - Pages","OIDC","Sign-in page preview")) && !AppIdentity.Shown(App("API",AppKind.None)),
            "The SSO test apps show their NameID too, and apps that never read it don’t");

        // Reads: the registration's claims, and the policy only when that is allowed.
        var t=SetupChecks.Development();
        var graph=t.Connect();
        await graph.VerifyTenant(default);
        Guid Id(string list,string name)=>Guid.Parse(t.One(list,name)["id"]!.ToString());
        var site=await graph.ReadClaims(Id(SimTenant.Apps,"Partner site"),Id(SimTenant.Services,"Partner site"),true,default);
        var portal=await graph.ReadClaims(Id(SimTenant.Apps,"Customer portal"),Id(SimTenant.Services,"Customer portal"),true,default);
        var less=await graph.ReadClaims(Id(SimTenant.Apps,"Customer portal"),Id(SimTenant.Services,"Customer portal"),false,default);
        check(AppIdentity.Judge(PersonKey.OwnId,"HumanId",true,site).Tone==Tone.Good && portal is {PolicyRead:true,Policy:null} && AppIdentity.Judge(PersonKey.OwnId,"HumanId",false,portal).Tone==Tone.Good && less is {PolicyRead:false,Optional.Length:1} && t.Writes.Count==0,
            "Claims are read without changing anything, and an app without a policy is an answer");
        t.Refuse=(@"GET .*claimsPolicy",403);
        check(await graph.ReadClaims(Id(SimTenant.Apps,"Partner site"),Id(SimTenant.Services,"Partner site"),true,default) is {PolicyRead:false},"A refused read isn’t taken for a missing setting");

        // The saved decision.
        string file=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")+".json");
        try
        {
            var store=LearningStore.Open(file);
            var plan=store.For(Guid.NewGuid());
            (plan.Key,plan.KeyName)=(PersonKey.OwnId,"PersonId");
            store.Save();
            check(LearningStore.Open(file) is {Unavailable:false} back && back.Plans.Values.Single() is {Key:PersonKey.OwnId,KeyName:"PersonId",Identity:true,Begun:false},"The decision is saved, and doesn’t start the wizard by itself");
            string text=File.ReadAllText(file);
            File.WriteAllText(file,text.Replace("\"Key\": 2","\"Key\": 9"));
            check(text.Contains("\"Key\": 2") && LearningStore.Open(file).Unavailable,"An unknown decision isn’t used");
            File.WriteAllText(file,"{\"Plans\":{\"11111111-1111-1111-1111-111111111111\":{\"Step\":8,\"Managed\":true,\"Password\":true}}}");
            check(LearningStore.Open(file) is {Unavailable:false} older && older.Plans.Values.Single() is {Key:null,KeyName:"",Identity:false,Experience:true},"Progress from an earlier version still opens");
        }
        finally{File.Delete(file);}
        var review=LearningReview.Assess(new(),Guid.Empty,null,null);
        string Found(PersonKey? key,string name="")=>string.Join("|",review.Findings(new(){Key=key,KeyName=name},Guid.Empty).Where(f=>f.Detail.Contains("recognize") || f.Detail.Contains("NameID") || f.Detail.Contains("Customer ID") || f.Detail.Contains("attribute")).Select(f=>f.Status+" "+f.Detail));
        check(Found(null)=="Open Answer the question in Customer ID." && Found(PersonKey.Unsure).StartsWith("Open Decide what") && Found(PersonKey.OwnId,"PersonId")=="Manual Your apps recognize a customer by PersonId|Open Create the attribute PersonId, give everyone an ID, and send it to each app." &&
            Found(PersonKey.Email).Contains("Open In SAML apps, choose the email address as the NameID."),"Results keep the decision and what is left to do");
    }
}
