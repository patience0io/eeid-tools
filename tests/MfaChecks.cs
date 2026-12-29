using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Eeid;

// A tenant that follows Entra's rule: security defaults and a policy that is on can't exist together.
sealed class MfaChecks:HttpMessageHandler
{
    internal enum Fault { None, Refused, Broken, LostBefore, LostAfter }
    internal static readonly Guid Tenant=Guid.Parse("11111111-1111-1111-1111-111111111111"),Portal=new(1,0,0,new byte[8]),Shop=new(2,0,0,new byte[8]),Codes=new(3,0,0,new byte[8]),Rescue=new(8,0,0,new byte[8]),Rescue2=new(9,0,0,new byte[8]);
    internal bool Defaults=true;
    internal readonly Dictionary<string,JsonObject> Policies=[];
    internal readonly List<string> Writes=[];
    // Which write goes wrong and how. Later writes fail the same way when Lasting is set.
    internal int FaultAt=-1;
    internal Fault Kind;
    internal bool Lasting,Sms=true,ReadsFail,ReadsFailAfterWrite;
    int count;

    internal string State(string name)=>Policies.Values.Single(p=>(string)p["displayName"]! == name)["state"]!.GetValue<string>();
    internal bool AnyOn=>Policies.Values.Any(p=>p["state"]!.GetValue<string>()=="enabled");
    // Somebody is asked for MFA: security defaults, or a policy this app made.
    internal bool Protected=>Defaults || AnyOn;
    internal string Snapshot=>Defaults+string.Join("|",Policies.Values.Select(p=>p.ToJsonString()));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        static HttpResponseMessage Json(object item,HttpStatusCode status=HttpStatusCode.OK)=>new(status){Content=JsonContent.Create(item)};
        static HttpResponseMessage Error(HttpStatusCode status,string message)=>Json(new{error=new{code="BadRequest",message}},status);
        string path=request.RequestUri!.AbsolutePath[6..];
        const string policies="identity/conditionalAccess/policies",defaults="policies/identitySecurityDefaultsEnforcementPolicy";
        if(request.Method==HttpMethod.Get)
        {
            if(ReadsFail)throw new HttpRequestException("offline");
            if(path=="organization")return Json(new{value=new[]{new{id=Tenant,tenantType="CIAM",displayName="Contoso External",verifiedDomains=new[]{new{isDefault=true,name="example.org"}}}}});
            if(path==policies)return Json(new{value=Policies.Values});
            if(path.StartsWith(policies+"/"))return Policies.TryGetValue(path.Split('/')[^1],out var one)?Json(one):new(HttpStatusCode.NotFound);
            if(path==defaults)return Json(new{isEnabled=Defaults});
            if(path.Contains("/authenticationMethodConfigurations/"))return Json(new{state=path.EndsWith("/email") || path.EndsWith("/sms") && Sms?"enabled":"disabled",includeTargets=new[]{new{id="all_users"}},excludeTargets=Array.Empty<object>()});
            if(path=="users" || path.StartsWith("users/"))
            {
                object Person(Guid id,string name,string type)=>new{id,displayName=name,userPrincipalName=name.ToLowerInvariant().Replace(' ','.')+"@example.onmicrosoft.com",accountEnabled=true,
                    identities=new[]{new{signInType=type,issuer="example.org",issuerAssignedId=name.Replace(" ",".")+"@example.org"}}};
                if(path!="users")return Json(Person(Guid.Parse(path[6..]),"Rescue One","userPrincipalName"));
                return Json(new{value=new[]{Person(Rescue,"Rescue One","userPrincipalName"),Person(Rescue2,"Rescued Customer","emailAddress")}});
            }
            throw new Exception("Unexpected read "+path);
        }
        var body=JsonNode.Parse(await request.Content!.ReadAsStringAsync(ct))!.AsObject();
        int at=count++;
        ReadsFail|=ReadsFailAfterWrite;
        Writes.Add(request.Method+" "+(path==defaults?"defaults "+body["isEnabled"]:path==policies?"create":(string)Policies[path.Split('/')[^1]]["displayName"]!+" "+body["state"]));
        var fault=at==FaultAt || Lasting && FaultAt>=0 && at>FaultAt?Kind:Fault.None;
        if(fault==Fault.Refused)return Error(HttpStatusCode.Forbidden,"no");
        if(fault==Fault.Broken)return Error(HttpStatusCode.InternalServerError,"broken");
        if(fault==Fault.LostBefore)throw new HttpRequestException("lost");
        HttpResponseMessage answer=new(HttpStatusCode.NoContent);
        if(path==defaults)
        {
            bool on=(bool)body["isEnabled"]!;
            if(on && AnyOn)answer=Error(HttpStatusCode.BadRequest,"A policy is on");
            else Defaults=on;
        }
        else
        {
            var policy=path==policies?new JsonObject{["id"]=Guid.NewGuid().ToString()}:Policies[path.Split('/')[^1]];
            if((string?)policy["displayName"] is {} name && !name.StartsWith("EEID Tools - "))throw new Exception("Somebody else’s policy was changed");
            if((string?)body["state"]=="enabled" && Defaults)answer=Error(HttpStatusCode.BadRequest,"Security defaults are on");
            else
            {
                foreach(var (key,value) in body)
                    if(key=="conditions" && policy[key] is JsonObject before)foreach(var (part,inner) in value!.AsObject())before[part]=inner!.DeepClone();
                    else policy[key]=value?.DeepClone();
                Policies[(string)policy["id"]!]=policy;
                if(path==policies)answer=Json(policy,HttpStatusCode.Created);
            }
        }
        return fault==Fault.LostAfter?throw new HttpRequestException("lost"):answer;
    }

    internal void Restart(){Writes.Clear();count=0;FaultAt=-1;Lasting=false;Kind=Fault.None;}

    internal static async Task<(Graph Graph,MfaChecks Fake)> Connect()
    {
        var fake=new MfaChecks();
        var graph=new Graph(new HttpClient(new Graph.Watch(fake)),_=>Task.FromResult("fake"),Tenant){Pause=(_,_)=>Task.CompletedTask};
        await graph.VerifyTenant(default);
        return(graph,fake);
    }

    MfaSetup Now=>MfaSetup.Read([..Policies.Values.Select(p=>JsonSerializer.SerializeToElement(p))],Defaults);

    internal static async Task Run(Action<bool,string> check)
    {
        async Task Reject(Func<Task> work,string words,string name)
        {
            try{await work();check(false,name+" (nothing was refused)");}
            catch(InvalidDataException ex){check(ex.Message.Contains(words),name+": "+ex.Message);}
        }
        var (graph,fake)=await Connect();
        check(fake.Now is {Active:MfaApproach.Defaults,Ready:null},"A new tenant uses security defaults");
        await graph.SaveMfa(fake.Now,MfaApproach.UnlessExcluded,[Codes],[Rescue,Rescue2],default);
        var made=fake.Policies.Values.Single();
        check(fake.Defaults && fake.Writes.SequenceEqual(["POST create"]) && (string)made["state"]! =="enabledForReportingButNotEnforced" && made["conditions"]!["applications"]!.ToJsonString()==$$"""{"includeApplications":["All"],"excludeApplications":["{{Codes}}"]}""" &&
            made["conditions"]!["users"]!.ToJsonString()==$$"""{"includeUsers":["All"],"excludeUsers":["{{Rescue}}","{{Rescue2}}"]}""" && made["grantControls"]!.ToJsonString()=="""{"operator":"OR","builtInControls":["mfa"]}""","The policy starts in report-only mode and security defaults stay on");
        var ready=fake.Now;
        check(ready is {Active:MfaApproach.Defaults,Ready:MfaApproach.UnlessExcluded} && ready.Ours.Single() is {State:"Report only"} own && own.Apps.SequenceEqual([Codes]) && own.Accounts.Length==2,"The app recognizes its own policy");
        await graph.SaveMfa(ready,MfaApproach.UnlessExcluded,[],[Rescue],default);
        check(fake.Policies.Count==1 && fake.Now.Ours.Single() is {Apps.Length:0,Accounts.Length:1},"Changing the answers updates the waiting policy instead of adding another");

        // Any setting this app wouldn't choose means somebody else owns the policy now.
        JsonElement With(Action<JsonObject> change){var copy=fake.Policies.Values.Single().DeepClone().AsObject();change(copy);return JsonSerializer.SerializeToElement(copy);}
        Action<JsonObject>[] edits=[
            p=>p["conditions"]!["users"]!["includeUsers"]=new JsonArray(Guid.NewGuid().ToString()),p=>p["conditions"]!["users"]!["excludeGroups"]=new JsonArray(Guid.NewGuid().ToString()),
            p=>p["conditions"]!["users"]!["excludeRoles"]=new JsonArray(Guid.NewGuid().ToString()),p=>p["conditions"]!["clientAppTypes"]=new JsonArray("browser"),
            p=>p["conditions"]!["applications"]!["includeApplications"]=new JsonArray(Shop.ToString()),p=>p["conditions"]!["applications"]!["excludeApplications"]=new JsonArray("Office365"),
            p=>p["conditions"]!["locations"]=new JsonObject{["includeLocations"]=new JsonArray("All"),["excludeLocations"]=new JsonArray("AllTrusted")},
            p=>p["grantControls"]!["builtInControls"]=new JsonArray("mfa","compliantDevice"),p=>p["grantControls"]!["builtInControls"]=new JsonArray("block"),p=>p["conditions"]!["signInRiskLevels"]=new JsonArray("high")];
        check(edits.All(e=>MfaSetup.Read([With(e)],true) is {Ours.Length:0,Reworked.Length:1}) && MfaSetup.Read([With(_=>{}),With(p=>p["id"]="other")],true) is {Ours.Length:0,Reworked.Length:1} && MfaSetup.Read([With(_=>{})],true).Ours.Length==1,
            "A policy that was reworked in Entra, or exists twice, is never edited");

        // The normal switch.
        fake.Restart();
        var result=await graph.SwitchMfa(fake.Now,MfaApproach.UnlessExcluded,default);
        check(result is {Done:true,Alarm:false} && !fake.Defaults && fake.State(MfaSetup.Everywhere)=="enabled" && fake.Writes.SequenceEqual(["PATCH defaults false",$"PATCH {MfaSetup.Everywhere} enabled"]) && fake.Now.Active==MfaApproach.UnlessExcluded,"The switch turns security defaults off, then the policy on");
        fake.Restart();
        var stale=fake.Now;
        await graph.SetAppMfa(fake.Now,Shop,false,default);
        check(fake.Now.Ours.Single() is {On:true} left && left.Apps.SequenceEqual([Shop]) && left.Accounts.SequenceEqual([Rescue]) && fake.Writes.Count==1,"Excluding an app changes nothing else about the policy");
        await Reject(()=>graph.SetAppMfa(stale,Portal,false,default),"changed in Entra","An exclusion based on old settings is refused");
        await graph.SetAppMfa(fake.Now,Shop,true,default);
        check(fake.Now.Ours.Single().Apps.Length==0,"An excluded app can need MFA again");
        fake.Restart();
        result=await graph.SwitchMfa(fake.Now,MfaApproach.Defaults,default);
        check(result.Done && fake.Defaults && !fake.AnyOn && fake.Writes.SequenceEqual([$"PATCH {MfaSetup.Everywhere} enabledForReportingButNotEnforced","PATCH defaults true"]),"Going back pauses the policy, then turns security defaults on");

        // Only chosen apps, with a second policy for the admin portals.
        fake.Restart();
        await graph.SaveMfa(fake.Now,MfaApproach.IfIncluded,[Shop],[Rescue],default);
        check(fake.Policies.Count==3 && fake.Now.Policy(MfaSetup.Admins)!=null && fake.Policies.Values.Single(p=>(string)p["displayName"]! ==MfaSetup.Admins)["conditions"]!["applications"]!["includeApplications"]!.ToJsonString()=="""["MicrosoftAdminPortals"]""","MFA if included also covers the admin portals");
        fake.Restart();
        result=await graph.SwitchMfa(fake.Now,MfaApproach.IfIncluded,default);
        check(result.Done && fake.Writes.SequenceEqual(["PATCH defaults false",$"PATCH {MfaSetup.Admins} enabled",$"PATCH {MfaSetup.Chosen} enabled"]) && fake.Now.Active==MfaApproach.IfIncluded,"Admins are covered before the chosen apps");
        await graph.SetAppMfa(fake.Now,Portal,true,default);
        await graph.SetAppMfa(fake.Now,Shop,false,default);
        check(fake.Now.Policy(MfaSetup.Chosen)!.Apps.SequenceEqual([Portal]),"Single apps are added and removed");
        await graph.SetAppMfa(fake.Now,Portal,false,default);
        check(fake.Now.Policy(MfaSetup.Chosen) is {On:true,Apps.Length:0},"Removing the last app leaves a policy for no apps, not for all of them");
        fake.Restart();
        result=await graph.SwitchMfa(fake.Now,MfaApproach.UnlessExcluded,default);
        check(result.Done && fake.State(MfaSetup.Everywhere)=="enabled" && fake.State(MfaSetup.Chosen)=="disabled" && fake.Writes[0]==$"PATCH {MfaSetup.Everywhere} enabled","Between two policies, the new one is on before the old one goes off");

        var (both,two)=await Connect();
        await both.SaveMfa(two.Now,MfaApproach.UnlessExcluded,[],[Rescue],default);
        await both.SaveMfa(two.Now,MfaApproach.IfIncluded,[Shop],[Rescue],default);
        check(two.Now is {Ready:null} pair && pair.Waiting(MfaApproach.UnlessExcluded) && pair.Waiting(MfaApproach.IfIncluded),"With two approaches waiting, the app doesn't guess which one to switch to");
        await both.SwitchMfa(two.Now,MfaApproach.UnlessExcluded,default);
        check(two.Now is {Active:MfaApproach.UnlessExcluded,Ready:null},"A policy that is on isn't replaced by one that still waits");

        // Everything that can go wrong partway.
        List<string> wrong=[];
        int tried=0,alarms=0;
        foreach(var target in new[]{MfaApproach.UnlessExcluded,MfaApproach.IfIncluded,MfaApproach.Defaults})
        foreach(var kind in new[]{Fault.Refused,Fault.Broken,Fault.LostBefore,Fault.LostAfter})
        foreach(bool lasting in new[]{false,true})
        for(int at=0;at<5;at++)
        {
            var (g,f)=await Connect();
            await g.SaveMfa(f.Now,MfaApproach.UnlessExcluded,[],[Rescue],default);
            await g.SaveMfa(f.Now,MfaApproach.IfIncluded,[Shop],[Rescue],default);
            if(target==MfaApproach.Defaults)await g.SwitchMfa(f.Now,MfaApproach.UnlessExcluded,default);
            string before=f.Snapshot;
            f.Restart();
            (f.FaultAt,f.Kind,f.Lasting)=(at,kind,lasting);
            var end=await g.SwitchMfa(f.Now,target,default);
            tried++;
            if(end.Alarm)alarms++;
            string where=$"{target} {kind} {(lasting?"from":"at")} {at}: ";
            bool there=f.Now.Active==target;
            if(end.Done!=there)wrong.Add(where+$"said {(end.Done?"done":"not done")}, but the tenant uses {f.Now.Active}");
            if(!f.Protected && !end.Alarm)wrong.Add(where+"nothing asks for MFA, and nobody was told");
            if(!end.Done && !end.Alarm && f.Snapshot!=before)wrong.Add(where+"was not undone");
            if(end.Alarm && f.Protected && kind!=Fault.LostAfter && f.Snapshot==before)wrong.Add(where+"raised an alarm for nothing");
        }
        check(wrong.Count==0,$"{tried} switches that fail partway end protected, undone or with a clear warning ({alarms} warnings)"+(wrong.Count==0?"":": "+string.Join("; ",wrong.Take(4))));

        // Settings the app must not touch.
        var (other,theirs)=await Connect();
        theirs.Defaults=false;
        theirs.Policies["x"]=JsonNode.Parse(PeopleChecks.Policy("House rules").GetRawText())!.AsObject();
        theirs.Policies["x"]["id"]="x";
        check(theirs.Now is {Active:MfaApproach.Own,Others:["House rules"],Enabled:["House rules"]},"Policies from someone else are shown as their own approach");
        await Reject(()=>other.SwitchMfa(theirs.Now,MfaApproach.Defaults,default),"“House rules”","Security defaults wait until other policies are off");
        await Reject(()=>other.SwitchMfa(theirs.Now,MfaApproach.UnlessExcluded,default),"Create the policy first","A switch needs a policy");
        await Reject(()=>other.SaveMfa(theirs.Now,MfaApproach.IfIncluded,[],[],default),"at least one app","MFA if included needs an app");
        var seen=theirs.Now;
        theirs.Defaults=true;
        await Reject(()=>other.SaveMfa(seen,MfaApproach.UnlessExcluded,[],[],default),"changed in Entra","Nothing is created from old settings");
        check(theirs.Writes.Count==0,"Refused changes send nothing");
        using(var stop=new CancellationTokenSource())
        {
            stop.Cancel();
            try{await graph.SwitchMfa(fake.Now,MfaApproach.Defaults,stop.Token);check(false,"Stop before the switch");}
            catch(OperationCanceledException){check(fake.Now.Active==MfaApproach.UnlessExcluded,"Stop before the switch changes nothing");}
        }
        var (slow,lost)=await Connect();
        (lost.FaultAt,lost.Kind)=(0,Fault.LostAfter);
        await slow.SaveMfa(lost.Now,MfaApproach.UnlessExcluded,[],[Rescue],default);
        check(lost.Policies.Count==1 && lost.Writes.Count==1,"A policy whose answer was lost isn't created twice");
        lost.Restart();
        (lost.FaultAt,lost.Kind)=(0,Fault.LostBefore);
        await Reject(()=>slow.SaveMfa(lost.Now,MfaApproach.IfIncluded,[Shop],[Rescue],default),"connection was lost","A lost save says what to check");

        lost.Restart();
        lost.ReadsFailAfterWrite=true;
        await Reject(()=>slow.SaveMfa(lost.Now,MfaApproach.UnlessExcluded,[Shop],[Rescue],default),"can’t see it in Entra yet","A save that can't be read back isn't called done");
        lost.ReadsFail=lost.ReadsFailAfterWrite=false;
        await slow.SwitchMfa(lost.Now,MfaApproach.UnlessExcluded,default);
        lost.ReadsFailAfterWrite=true;
        await Reject(()=>slow.SetAppMfa(lost.Now,Portal,false,default),"can’t see it in Entra yet","An exclusion that can't be read back isn't called done");
        lost.ReadsFail=lost.ReadsFailAfterWrite=false;

        InventoryItem App(string redirect,params (Guid Api,string Id)[] asked)=>new(Graph.Apps,Shop.ToString(),"Shop","OIDC",new(){[redirect]="https://shop.example"}){Parts=AppParts.Empty with{Permissions=[..asked.Select(a=>new AppPermission(a.Api,Guid.Parse(a.Id),false))]}};
        var api=Guid.Parse("00000003-0000-0000-c000-000000000000");
        const string openid="37f7f235-527c-4136-accd-4a02d197296e",me="e1fe6dd8-ba31-4d61-89e7-88639da4683d";
        check(MfaSetup.ExclusionLimit(App("SPA redirects",(api,openid),(api,me)))!.Contains("may have no effect") && MfaSetup.ExclusionLimit(App("Public client redirects"))!=null && MfaSetup.ExclusionLimit(App("SPA redirects",(api,openid),(Guid.NewGuid(),me)))==null &&
            MfaSetup.ExclusionLimit(App("Web redirects",(api,me)))!.Contains("directory data") && MfaSetup.ExclusionLimit(App("Web redirects",(api,openid)))==null,"Leaving an app out warns when Microsoft would still ask");
    }
}
