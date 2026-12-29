using System.IO;
using System.Text.Json.Nodes;
using Eeid;

// A full tenant goes back to how a new one looks, and what has to stay is still there.
static class ResetChecks
{
    internal const string Client="55555555-5555-5555-5555-555555555555";
    static string Id(JsonObject item)=>item["id"]!.ToString();

    // A development tenant with everything the reset can meet.
    internal static SimTenant Full()
    {
        var t=SetupChecks.Development();
        void Service(string name,string client,string owner,string type="Application")
        {
            var service=t.Add(SimTenant.Services,new(){["appId"]=client,["displayName"]=name,["appOwnerOrganizationId"]=owner});
            service["servicePrincipalType"]=type;
        }
        foreach(var (name,client) in new[]{("EEID Tools - Contoso Development",Client),("EEID Tools - Customer emails",Guid.NewGuid().ToString())})
        {
            t.Add(SimTenant.Apps,new(){["displayName"]=name,["appId"]=client});
            t.Add(SimTenant.Services,new(){["appId"]=client});
        }
        Service("Microsoft Graph","00000003-0000-0000-c000-000000000000","f8cdef31-a31e-4b4a-93e4-5f571e91255a");
        Service("Partner tool",Guid.NewGuid().ToString(),"66666666-6666-6666-6666-666666666666");
        Service("Nightly job",Guid.NewGuid().ToString(),t.Id.ToString(),"ManagedIdentity");
        t.Me=Id(t.Person("Owner","owner@example.org","federated",u=>u["identities"]![0]!["issuer"]="ExternalAzureAD",admin:true));
        t.Person("Help desk","desk@example.org",admin:true);
        t.Person("Guest","guest@example.org","federated",u=>u["userType"]="Guest");
        for(int i=1;i<=45;i++)t.Person($"Customer {i}",$"customer{i}@example.org");
        t.Members(Id(t.One(SimTenant.Groups,"Gold members"))).Add(Id(t.One(SimTenant.Users,"Customer 1")));
        t.Add(SimTenant.Groups,new(){["displayName"]="Tenant admins",["securityEnabled"]=true,["mailEnabled"]=false,["groupTypes"]=new JsonArray(),["isAssignableToRole"]=true});
        t.Brand!["bannerLogoRelativeUrl"]="x/bannerLogo";
        t.File("branding","0","bannerLogo","image/png",SetupChecks.Pixel);
        t.Modern=true;
        return t;
    }
    internal static Graph Connected(SimTenant t){var graph=t.Connect(Client);Task.Run(()=>graph.VerifyTenant(default)).GetAwaiter().GetResult();return graph;}
    static Task<ResetScan> Look(SimTenant t,ResetGoal goal=ResetGoal.Everything)=>Connected(t).ReadReset(goal,[],(_,_,_)=>{},default);
    static ResetItem Item(ResetScan scan,string name)=>scan.Items.Single(i=>i.Name==name);
    static string List(ResetScan scan)=>string.Join("\n",scan.Items.Select(i=>$"  {i.Part} | {i.Name} | {i.Stays}{i.Unsure} | {scan.Goes(i)} {scan.Keeper(i)} | {i.Result} {i.Problem}"))+"\n"+string.Join(", ",scan.Unread);
    static string[] Names(SimTenant t,string key)=>[..t[key].Select(i=>(i!["displayName"]??i["name"])!.ToString()).Order(StringComparer.Ordinal)];
    static async Task<bool> Refuses(Func<Task> run){try{await run();return false;}catch(InvalidDataException){return true;}}

    public static async Task Run(Action<bool,string> pass)
    {
        void check(bool ok,string message,Func<string>? more=null)=>pass(ok,ok || more==null?message:message+"\n"+more());

        // What goes and what stays.
        var t=Full();
        var scan=await Look(t);
        check(t.Writes.All(w=>w.EndsWith("$batch")) && scan.Unread.Count==0,"Looking at a tenant changes nothing",()=>List(scan));
        check(Item(scan,"Owner").Stays!="" && Item(scan,"Help desk").Stays=="Administrator" && Item(scan,"Tenant admins").Stays!="" && Item(scan,"EEID Tools - Contoso Development").Stays!="" && Item(scan,"Nightly job").Stays!="" &&
            scan.Items.Single(i=>i.Name.StartsWith("b2c-extensions-app")).Stays!="" && scan.MicrosoftApps==1,"Administrators, this app, Microsoft’s apps and the attribute store always stay",()=>List(scan));
        check(scan.Items.Where(i=>i.Unsure!="").Select(i=>i.Name).Order(StringComparer.Ordinal).SequenceEqual(["EEID Tools - Customer emails","Guest","Partner tool"]) && scan.Items.Where(i=>i.Unsure!="").All(i=>!i.Chosen),"What isn’t clear stays unless it is ticked",()=>List(scan));
        check(scan.Of(ResetPart.Customers).Count(scan.Goes)==45 && scan.Of(ResetPart.Apps).Count(scan.Goes)==3 && scan.Of(ResetPart.Providers).Single().Name=="Google","Customers, apps and added providers go",()=>List(scan));
        foreach(string name in new[]{"SSO Test App (SAML 2.0)","SSO Test App (OIDC Spa)","User Flow Validation - Customers","User Sign-In (Preview) - Customers","User Sign-In (Wizard) - Customers"})
        {
            string full="EEID Tools - "+name;
            t.Add(SimTenant.Apps,new(){["displayName"]=full,["appId"]=Guid.NewGuid().ToString()});
        }
        scan=await Look(t);
        check(scan.Items.Count(i=>i.Detail.StartsWith("Test app") && scan.Goes(i))==5 && !scan.Goes(Item(scan,"EEID Tools - Customer emails")) && !scan.Goes(Item(scan,"EEID Tools - Contoso Development")),"Test apps go, and apps that may still be used stay",()=>List(scan));
        t=Full();
        scan=await Look(t);
        foreach(var item in scan.Items)item.Chosen=true;
        check(scan.Going.All(i=>i.Stays==""),"A tick never overrules what has to stay");

        // Everything, down to the same setup as a new tenant.
        scan=await Look(t);
        string log=Path.Combine(Path.GetTempPath(),$"eeid-check-{Guid.NewGuid():N}.jsonl");
        int going=scan.Going.Length;
        await Connected(t).RunReset(scan,new(log),(_,_,_)=>{},default);
        check(scan.Going.All(i=>i.Result=="Gone"),"Everything that was chosen is gone",()=>List(scan));
        check(Names(t,SimTenant.Users).SequenceEqual(["Guest","Help desk","Owner"]) && Names(t,SimTenant.Groups).SequenceEqual(["Tenant admins"]) && Names(t,SimTenant.Apps).Length==3 && t[SimTenant.Flows].Count==0 && t[SimTenant.Themes].Count==0 && t[SimTenant.Listeners].Count==0,"Only what has to stay is left",()=>string.Join(", ",Names(t,SimTenant.Apps)));
        check(t.Security["isEnabled"]!.GetValue<bool>() && !t.Modern && t.Brand==null,"Security defaults are on, and the preview and the branding are off");
        var blank=new SimTenant(t.Id.ToString(),t.Name,t.Domain);
        blank.Security["isEnabled"]=true;
        var same=ConfigPlan.Compare(await blank.Connect().Capture(Areas.Everything,default),await t.Connect(Client).Capture(Areas.Everything,default),Areas.Everything,null,true);
        check(same.Rows.All(r=>r.Action is "Same" or "Preserve"),"The setup is the same as in a new tenant",()=>string.Join("\n",same.Rows.Where(r=>r.Action!="Same").Select(r=>$"  {r.Action} | {r.Setting} | {r.Before} -> {r.After}")));
        string text=File.ReadAllText(log);
        check(text.Split('\n',StringSplitOptions.RemoveEmptyEntries).Length==going && !text.Contains("example.org") && !text.Contains("Customer 1"),"The journal has a line for each one, and no names");
        check((await Look(t)).Going.Length==0,"A second look finds nothing left");
        check(await Refuses(()=>Connected(t).RunReset(scan,null,(_,_,_)=>{},default)),"A finished list can’t run again");

        // Without the broad permission, Graph answers 404 for the preview and refuses to change it.
        t=Full();
        t.HideModern=true;
        scan=await Look(t);
        check(scan.PreviewHidden && scan.Unread.Count==0 && !scan.Goes(Item(scan,"Modernized UX preview")) && !scan.WriteScopes.Contains(Graph.AsUser) && !t.Allowed.Contains(Graph.AsUser),"A preview that can’t be read stays, and isn’t an error",()=>List(scan));
        Item(scan,"Modernized UX preview").Chosen=true;
        await Connected(t).RunReset(scan,null,(_,_,_)=>{},default);
        check(t.Modern && Item(scan,"Modernized UX preview") is {Result:"Failed"} stuck && stuck.Problem.Contains("Custom branding"),"A refusal says where to turn it off",()=>List(scan));
        var after=await Look(t);
        after.Take(scan);
        check(after.Going.Select(i=>i.Name).SequenceEqual(["Modernized UX preview"]),"The tick stays while it isn’t done",()=>List(after));
        var shown=await Connected(t).ReadReset(ResetGoal.Everything,after.WriteScopes,(_,_,_)=>{},default);
        check(after.WriteScopes.Contains(Graph.AsUser) && shown.Take(after).Length==0 && !shown.PreviewHidden && shown.Goes(Item(shown,"Modernized UX preview")),"The tick asks for the permission, and the reset goes on",()=>List(shown));
        await Connected(t).RunReset(shown,null,(_,_,_)=>{},default);
        check(!t.Modern && t.Writes[^1]==$"PATCH organization/{t.Id}","A tick turns the preview off",()=>string.Join(", ",t.Writes.TakeLast(3)));
        var last=await Look(t);
        check(last.Take(shown).Length==0 && last.Going.Length==0,"It isn’t listed again afterwards",()=>List(last));
        t.Allowed.Clear();
        last=await Look(t);
        check(last.PreviewHidden && last.Take(shown).Length==0 && last.Going.Length==0,"Also not when Graph hides it again",()=>List(last));
        t.Modern=true;
        await Connected(t).AllowModernUx(default);
        check(await Connected(t).ReadModernUx(default)==true && !ResetScan.WritesOf(ResetGoal.Customers).Contains(Graph.AsUser),"The switch can read it after asking");
        await Connected(t).SetModernUx(false,default);
        check(!t.Modern,"The switch can change it too");

        // A theme has at least one language, and Entra wants that gone first. It isn't documented if the images have to go before it.
        foreach(bool images in new[]{false,true})
        {
            t=Full();
            t.ImagesFirst=images;
            var theme=t[SimTenant.Themes][0]!.AsObject();
            theme["languages"]=new JsonArray(new JsonObject{["id"]="0",["locale"]="0",["bannerLogoRelativeUrl"]="x/bannerLogo"},new JsonObject{["id"]="fr-FR",["locale"]="fr-FR"});
            scan=await Look(t);
            foreach(var item in scan.Of(ResetPart.Themes))item.Chosen=true;
            t.Writes.Clear();
            await Connected(t).RunReset(scan,null,(_,_,_)=>{},default);
            string root=$"DELETE organization/{t.Id}/branding/themes/{theme["id"]}";
            var order=t.Writes.Where(w=>w.StartsWith(root)).Select(w=>w[root.Length..]).ToArray();
            check(t[SimTenant.Themes].Count==0 && order[^1]=="" && order[^2]=="/localizations/fr-FR" && order.Contains("/localizations/0/bannerLogo")==images,images?"The images of a theme go first when Entra wants that":"The languages of a theme go before the theme",()=>string.Join(", ",order)+"\n"+List(scan));
        }

        // One half only.
        t=Full();
        scan=await Look(t,ResetGoal.Customers);
        t.Writes.Clear();
        await Connected(t).RunReset(scan,null,(_,_,_)=>{},default);
        check(t[SimTenant.Users].Count==3 && t.Writes.All(w=>w.EndsWith("$batch") || w.StartsWith("DELETE users/")) && t.Writes.Count(w=>w.EndsWith("$batch"))==3,"Customers only leaves the setup alone",()=>string.Join(", ",t.Writes));
        t=Full();
        scan=await Look(t,ResetGoal.Setup);
        t.Writes.Clear();
        await Connected(t).RunReset(scan,null,(_,_,_)=>{},default);
        check(t[SimTenant.Users].Count==48 && !t.Writes.Any(w=>w.Contains("users")) && t[SimTenant.Flows].Count==0 && scan.Going.All(i=>i.Result=="Gone"),"Setup only leaves the customers alone",()=>List(scan));

        // Something that stays keeps what it needs.
        t=Full();
        scan=await Look(t);
        Item(scan,"Customers").Chosen=false;
        Item(scan,"Require MFA").Chosen=false;
        check(scan.Keeper(Item(scan,"Google"))=="Customers" && scan.Keeper(Item(scan,"Loyalty Number"))=="Customers" && scan.Keeper(Item(scan,"HumanId"))=="" && scan.Keeper(Item(scan,"Portal testers"))=="Require MFA" && scan.Keeper(Item(scan,"Office"))=="Require MFA" && scan.Keeper(Item(scan,"Turn on security defaults"))=="Require MFA","What a kept flow or policy uses stays too",()=>List(scan));
        await Connected(t).RunReset(scan,null,(_,_,_)=>{},default);
        check(Names(t,SimTenant.Flows).SequenceEqual(["Customers"]) && t[SimTenant.Policies].Count==1 && !t.Security["isEnabled"]!.GetValue<bool>() && t[SimTenant.Providers].Count==3 && Names(t,SimTenant.Groups).SequenceEqual(["Portal testers","Tenant admins"]) && scan.Going.All(i=>i.Result=="Gone"),"A kept flow and a kept policy still work",()=>List(scan));

        // Lists that can't be read.
        t=Full();
        t.Refuse=("transitiveMemberOf$",403);
        scan=await Look(t);
        check(scan.Unread.ContainsKey(ResetPart.Customers) && !scan.Of(ResetPart.Customers).Any() && scan.Going.Length>0,"Nobody is listed when the administrators can’t be told apart",()=>List(scan));
        t.Refuse=("^GET me$",403);
        check((await Look(t)).Unread.ContainsKey(ResetPart.Customers),"Nobody is listed when it isn’t clear who is signed in");
        t.Refuse=("^GET identity/userFlowAttributes$",403);
        scan=await Look(t);
        check(scan.Unread.ContainsKey(ResetPart.Apps) && !scan.Of(ResetPart.Apps).Any(),"No app goes when the attribute store can’t be found for sure",()=>List(scan));
        t.Refuse=("^GET identity/authenticationEventsFlows$",403);
        scan=await Look(t);
        check(scan.Of(ResetPart.Providers).Concat(scan.Of(ResetPart.Attributes)).All(i=>!scan.Goes(i)),"Without the flows, providers and attributes stay",()=>List(scan));
        t.Refuse=("^GET identity/conditionalAccess/policies$",403);
        scan=await Look(t);
        check(scan.Of(ResetPart.Groups).Concat(scan.Of(ResetPart.Locations)).All(i=>!scan.Goes(i)),"Without the MFA policies, groups and locations stay",()=>List(scan));
        t.Refuse=null;
        check(await Refuses(async()=>await t.Connect().ReadReset(ResetGoal.Everything,[],(_,_,_)=>{},default)) && await Refuses(async()=>{t.Remove(SimTenant.Apps,"EEID Tools - Contoso Development");t.Remove(SimTenant.Services,"EEID Tools - Contoso Development");await Look(t);}),"Nothing starts unless the app can find its own registration");

        // A tenant that changes between the look and the reset.
        t=Full();
        scan=await Look(t);
        Item(scan,"Guest").Chosen=true;
        Item(scan,"Orders API").Chosen=false;
        var again=await Look(t);
        check(again.Take(scan).Length==0 && again.Going.Select(i=>i.Key).SequenceEqual(scan.Going.Select(i=>i.Key)),"The ticks are kept when nothing changed");
        Item(scan,"Customers").Chosen=false;
        t.One(SimTenant.Flows,"Customers")["onAuthenticationMethodLoadStart"]!["identityProviders"]=new JsonArray();
        again=await Look(t);
        check(again.Take(scan).SequenceEqual(["Google"]),"Something that was kept and isn’t needed any more is named",()=>string.Join(", ",again.Take(scan)));
        t=Full();
        scan=await Look(t);
        t.Person("Late arrival","late@example.org");
        t.Promote(Id(t.One(SimTenant.Users,"Customer 7")));
        again=await Look(t);
        check(again.Take(scan).Order(StringComparer.Ordinal).SequenceEqual(["Customer 7","Late arrival"]) && !again.Goes(Item(again,"Customer 7")),"New people and new administrators are named before anything happens",()=>string.Join(", ",again.Take(scan)));

        // Stop, trouble and going on.
        t=Full();
        scan=await Look(t);
        using(var stop=new CancellationTokenSource())
            await Connected(t).RunReset(scan,null,(_,done,_)=>{if(done>=25)stop.Cancel();},stop.Token);
        check(t[SimTenant.Users].Count is >3 and <48 && scan.Going.Any(i=>i.Result=="") && t[SimTenant.Policies].Count==1,"Stop ends it between two steps",()=>List(scan));
        scan=await Look(t);
        t.Lose="^DELETE applications/";
        t.Refuse=("^DELETE groups/",403);
        await Connected(t).RunReset(scan,null,(_,_,_)=>{},default);
        check(scan.Going.Where(i=>i.Part==ResetPart.Groups).All(i=>i.Result=="Failed" && i.Problem.StartsWith("Entra didn’t allow this.") && i.Problem.Contains("Refused for a check.")) && scan.Going.Where(i=>i.Part!=ResetPart.Groups).All(i=>i.Result=="Gone"),"A lost answer is asked again, and a refusal is named",()=>List(scan));
        t.Refuse=("^DELETE users/",429);
        t.Person("One more","more@example.org");
        scan=await Look(t,ResetGoal.Customers);
        await Connected(t).RunReset(scan,null,(_,_,_)=>{},default);
        check(scan.Going.Single().Result=="Unknown" && t[SimTenant.Users].Count==4,"It gives up when Entra keeps refusing",()=>List(scan));
        File.Delete(log);
    }
}
