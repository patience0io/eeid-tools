using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

// Finds out what a tenant holds and what has to stay, and deletes the rest.
public sealed partial class Graph
{
    const string ExtensionRoot="identity/customAuthenticationExtensions",AttributeRoot="identity/userFlowAttributes",LocationRoot="identity/conditionalAccess/namedLocations";

    // Changes nothing. With permissions to write, it is the last look before a reset.
    internal async Task<ResetScan> ReadReset(ResetGoal goal,string[] writes,Action<string,int,int> progress,CancellationToken ct)
    {
        if(ConnectedClient==Guid.Empty)throw new InvalidDataException("The app can’t tell which registration it signs in with, so it can’t protect it. Connect again.");
        var scan=new ResetScan(goal);
        if(authorize!=null)await authorize([.."Organization.Read.All".Split(' ').Concat(scan.ReadScopes).Concat(writes).Distinct()],ct);
        await VerifyTenant(ct);
        foreach(var (part,_,title,_,_,_,_) in ResetScan.Parts.Where(p=>ResetScan.In(goal).Contains(p.Part)))
        {
            progress("Reading "+title.ToLowerInvariant().Replace("mfa","MFA").Replace(" ux"," UX"),0,0);
            List<ResetItem> found=[];
            try
            {
                await (part switch
                {
                    ResetPart.Customers=>ResetPeople(found,progress,ct),
                    ResetPart.Apps=>ResetApps(scan,found,ct),
                    ResetPart.Flows=>ResetFlows(found,ct),
                    ResetPart.Groups=>ResetGroups(found,ct),
                    ResetPart.Themes=>ResetThemes(found,ct),
                    ResetPart.Branding=>ResetBranding(found,ct),
                    ResetPart.Providers=>ResetProviders(found,ct),
                    ResetPart.Attributes=>ResetAttributes(found,ct),
                    ResetPart.Extensions=>ResetExtensions(found,ct),
                    ResetPart.Policies=>ResetPolicies(found,ct),
                    ResetPart.Locations=>ResetLocations(found,ct),
                    _=>ResetPreview(scan,found,ct)
                });
            }
            // Half a list would look like a whole one, so nothing of it is used.
            catch(GraphError e) when(e.Status!=401){scan.Unread[part]=e.Status==403?"Check your permissions and your Entra role.":$"Entra didn’t answer as expected ({e.Status}).";continue;}
            scan.Items.AddRange(found);
        }
        ct.ThrowIfCancellationRequested();
        if(scan.Unread.ContainsKey(ResetPart.Apps))
            scan.Unread.TryAdd(ResetPart.Attributes,"The apps couldn’t be read.");
        var uses=await ResetUses(scan,ct);
        for(int i=0;i<scan.Items.Count;i++)
        {
            var item=scan.Items[i];
            if(uses.TryGetValue(item.Key,out var by))
                scan.Items[i]=item=new(item.Part,item.Id,item.Name,item.Detail){Stays=item.Stays,Unsure=item.Unsure,Steps=item.Steps,UsedBy=[..by.Concat(item.UsedBy).Distinct()]};
            item.Chosen=item.Stays=="" && item.Unsure=="";
        }
        return scan;
    }

    async Task ResetPeople(List<ResetItem> found,Action<string,int,int> progress,CancellationToken ct)
    {
        string me=(await GroupRead("me?$select=id",ct)).GetProperty("id").GetString()??throw new InvalidDataException("The app can’t tell who is signed in. Connect again.");
        List<JsonElement> people=[];
        await foreach(var user in Pages("users?$select=id,"+string.Join(',',SignInSwitch.Fields)+"&$top=500",ct))
        {
            people.Add(user);
            if(people.Count%500==0)progress("Reading customers",people.Count,0);
        }
        // Anyone whose roles aren't known for sure stays.
        var admins=new HashSet<string>();
        var known=new HashSet<string>();
        await Many([..people.Select(p=>p.GetProperty("id").GetString()!).Select(id=>(id,$"/users/{id}/transitiveMemberOf?$select=id,isAssignableToRole&$top=999"))],(id,body)=>
        {
            if(!body.TryGetProperty("@odata.nextLink",out _))known.Add(id);
            if(body.GetProperty("value").EnumerateArray().Any(m=>Property(m,"@odata.type")=="#microsoft.graph.directoryRole" || m.TryGetProperty("isAssignableToRole",out var role) && role.ValueKind==JsonValueKind.True))admins.Add(id);
        },(done,all)=>progress("Looking for administrators",done,all),ct);
        foreach(var user in people)
        {
            string id=user.GetProperty("id").GetString()!;
            bool signIn=user.TryGetProperty("identities",out var ids) && ids.ValueKind==JsonValueKind.Array;
            string account=(signIn?ids.EnumerateArray().Where(i=>Property(i,"signInType") is "emailAddress" or "userName" or "federated").Select(i=>Property(i,"issuerAssignedId")).FirstOrDefault(v=>v is {Length:>0}):null)
                ??Property(user,"mail")??Property(user,"userPrincipalName")??id;
            bool customer=Property(user,"userType")=="Member" && signIn && Groups.HasCustomerSignIn(user);
            found.Add(new(ResetPart.Customers,id,Property(user,"displayName") is {Length:>0} name?name:account,account)
            {
                Stays=SameText(id,me)?"You’re signed in with this account":admins.Contains(id)?"Administrator":!known.Contains(id)?"Its roles couldn’t be checked":
                    user.TryGetProperty("onPremisesSyncEnabled",out var sync) && sync.ValueKind==JsonValueKind.True?"Synced from on-premises":"",
                Unsure=customer?"":Property(user,"userType")=="Guest"?"Guest":"Not a customer account",
                Steps=[new("users/"+id)]
            });
        }
    }

    async Task ResetGroups(List<ResetItem> found,CancellationToken ct)
    {
        await foreach(var group in Pages("groups?$select=id,displayName,description,isAssignableToRole,onPremisesSyncEnabled&$top=999",ct))
        {
            bool Is(string name)=>group.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.True;
            string id=group.GetProperty("id").GetString()!;
            found.Add(new(ResetPart.Groups,id,Property(group,"displayName")??id,SmartNote(Property(group,"description")??""))
                {Stays=Is("isAssignableToRole")?"Can hold administrator roles":Is("onPremisesSyncEnabled")?"Synced from on-premises":"",Steps=[new("groups/"+id)]});
        }
    }

    async Task ResetApps(ResetScan scan,List<ResetItem> found,CancellationToken ct)
    {
        // The registration that custom attributes belong to has their name, even when somebody renamed it.
        // Without that list no app is touched.
        var stores=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await foreach(var field in Pages(AttributeRoot,ct))if(System.Text.RegularExpressions.Regex.Match(Property(field,"id")??"",@"\Aextension_([0-9a-fA-F]{32})_") is {Success:true} store)stores.Add(store.Groups[1].Value);
        List<JsonElement> services=[];
        await foreach(var service in Pages("servicePrincipals?$select=id,appId,displayName,servicePrincipalType,appOwnerOrganizationId,preferredSingleSignOnMode&$top=999",ct))services.Add(service);
        var registered=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await foreach(var app in Pages("applications?$select=id,appId,displayName&$top=999",ct))
        {
            string client=app.GetProperty("appId").GetString()!,name=Property(app,"displayName")??client;
            registered.Add(client);
            var service=services.FirstOrDefault(s=>SameText(Property(s,"appId"),client));
            string kind=service.ValueKind==JsonValueKind.Object && SameText(Property(service,"preferredSingleSignOnMode"),"saml")?"SAML":"OIDC";
            found.Add(new(ResetPart.Apps,client,name,$"{(Companion.IsTestApp(name)?"Test app":kind)}  ·  {client}")
            {
                Stays=SameText(client,ConnectedClient.ToString())?"This app signs in with it":
                    Archive.Setup.Store(name) || name.StartsWith("aad-extensions-app",StringComparison.OrdinalIgnoreCase) || stores.Contains(client.Replace("-",""))?"Holds the custom attributes":"",
                // Test apps go like any other app. A new one is made in a minute.
                Unsure=Archive.Setup.OwnTool(name) && !Companion.IsTestApp(name)?"May still be used, such as for email or a job in Azure":"",
                Steps=[new("applications/"+app.GetProperty("id").GetString())]
            });
        }
        if(!registered.Contains(ConnectedClient.ToString()) && services.All(s=>!SameText(Property(s,"appId"),ConnectedClient.ToString())))
            throw new InvalidDataException("The app’s own registration isn’t in the list of apps, so it can’t be protected. Try again in a few minutes.");
        // Entra deletes an app's own enterprise app along with it. These have no registration here.
        foreach(var service in services)
        {
            string client=Property(service,"appId")??"",id=service.GetProperty("id").GetString()!,owner=Property(service,"appOwnerOrganizationId")??"",type=Property(service,"servicePrincipalType")??"";
            if(registered.Contains(client))continue;
            string whose=AppOwnership.Classify(client,owner,expected,false);
            if(whose==AppOwnership.Microsoft){scan.MicrosoftApps++;continue;}
            found.Add(new(ResetPart.Apps,id,Property(service,"displayName")??client,"Enterprise app  ·  "+client)
            {
                Stays=SameText(client,ConnectedClient.ToString())?"This app signs in with it":type=="ManagedIdentity"?"Belongs to a resource in Azure":type!="Application"?"Managed by Entra":whose==AppOwnership.Unknown?"Its owner isn’t known":"",
                Unsure=whose==AppOwnership.External?"Belongs to another organization":"Has no app registration",
                Steps=[new("servicePrincipals/"+id)]
            });
        }
    }

    async Task ResetFlows(List<ResetItem> found,CancellationToken ct)
    {
        await foreach(var flow in Pages(FlowRoot,ct))
        {
            string id=flow.GetProperty("id").GetString()!;
            found.Add(new(ResetPart.Flows,id,Property(flow,"displayName")??id)
                {Unsure=(Property(flow,"@odata.type")??"").EndsWith("externalUsersSelfServiceSignUpEventsFlow",StringComparison.OrdinalIgnoreCase)?"":"Not a customer flow",Steps=[new($"{FlowRoot}/{id}")]});
        }
    }

    async Task ResetThemes(List<ResetItem> found,CancellationToken ct)
    {
        var themes=await ListThemes(ct);
        if(themes.Count==0)return;
        List<(string Id,string Theme)> links=[];
        await foreach(var entry in Pages($"{ListenerRoot}?$filter={Uri.EscapeDataString($"isOf('microsoft.graph.{ThemeEvent}')")}",ct,true))
            if(entry.TryGetProperty("handler",out var handler) && handler.ValueKind==JsonValueKind.Object && handler.TryGetProperty("brandingTheme",out var theme) && theme.ValueKind==JsonValueKind.Object)
                links.Add((entry.GetProperty("id").GetString()!,Property(theme,"id")??""));
        foreach(var theme in themes)
        {
            string id=theme.GetProperty("id").GetString()!;
            bool main=theme.TryGetProperty("isDefaultTheme",out var flag) && flag.ValueKind==JsonValueKind.True;
            // Entra refuses to delete a theme that still has a language. The design itself is one too, with the name 0.
            List<ResetStep> languages=[];
            try
            {
                await foreach(var place in Pages($"{BrandPath}/themes/{id}/localizations",ct,true))
                {
                    if((Property(place,"locale") is {Length:>0} own?own:Property(place,"id")) is not {Length:>0} locale)continue;
                    string root=$"{BrandPath}/themes/{id}/localizations/{Uri.EscapeDataString(locale)}";
                    languages.Add(new(root,Beta:true,Files:[..Images(place).Select(f=>$"{root}/{f}")]));
                }
            }
            catch(GraphError e) when(e.Status==404){}
            found.Add(new(ResetPart.Themes,id,Property(theme,"name")??id,main?"Default theme":"")
                {Unsure=main?"The default for apps without a theme of their own":"",Steps=[..links.Where(l=>SameText(l.Theme,id)).Select(l=>new ResetStep($"{ListenerRoot}/{l.Id}",Beta:true)),..languages,new($"{BrandPath}/themes/{id}",Beta:true)]});
        }
    }

    async Task ResetExtensions(List<ResetItem> found,CancellationToken ct)
    {
        List<(string Id,string Extension,string Type)> listeners=[];
        await foreach(var entry in Pages(ListenerRoot,ct))
        {
            string type=Property(entry,"@odata.type")??"";
            // A theme's own link goes with the theme, and a flow's own events go with the flow.
            if(type.EndsWith(ThemeEvent,StringComparison.OrdinalIgnoreCase) || Property(entry,"authenticationEventsFlowId") is {Length:>0})continue;
            string extension=entry.TryGetProperty("handler",out var handler) && handler.ValueKind==JsonValueKind.Object && handler.TryGetProperty("customExtension",out var own) && own.ValueKind==JsonValueKind.Object?Property(own,"id")??"":"";
            listeners.Add((entry.GetProperty("id").GetString()!,extension,type[(type.LastIndexOf('.')+1)..]));
        }
        await foreach(var extension in Pages(ExtensionRoot,ct))
        {
            string id=extension.GetProperty("id").GetString()!;
            var own=listeners.Where(l=>SameText(l.Extension,id)).ToArray();
            listeners.RemoveAll(own.Contains);
            found.Add(new(ResetPart.Extensions,id,Property(extension,"displayName") is {Length:>0} name?name:id){Steps=[..own.Select(l=>new ResetStep($"{ListenerRoot}/{l.Id}")),new($"{ExtensionRoot}/{id}")]});
        }
        foreach(var (id,_,type) in listeners)found.Add(new(ResetPart.Extensions,id,"Event listener",type){Unsure="Not linked to a custom extension",Steps=[new($"{ListenerRoot}/{id}")]});
    }

    static IEnumerable<string> Images(JsonElement place)=>place.EnumerateObject().Where(p=>p.Name.EndsWith("RelativeUrl",StringComparison.Ordinal) && p.Value.ValueKind==JsonValueKind.String && p.Value.GetString()!="").Select(p=>p.Name[..^"RelativeUrl".Length]);

    async Task ResetBranding(List<ResetItem> found,CancellationToken ct)
    {
        List<JsonElement> places=[];
        try{places.Add(await GroupRead(BrandPath,ct));}
        catch(GraphError e) when(e.Status==404){return;}
        await foreach(var place in Pages(BrandPath+"/localizations",ct))places.Add(place);
        // Entra wants the images gone before the design. Languages go before the default.
        foreach(var place in places.Skip(1).Where(p=>(Property(p,"id")??"0")!="0").Append(places[0]))
        {
            bool main=place.Equals(places[0]);
            string id=main?"0":Property(place,"id")!,root=$"{BrandPath}/localizations/{id}";
            found.Add(new(ResetPart.Branding,id,main?"Default design":"Language "+id,main?"Back to Microsoft’s own look":""){Steps=[..Images(place).Select(f=>new ResetStep($"{root}/{f}")),new(main?BrandPath:root)]});
        }
    }

    async Task ResetProviders(List<ResetItem> found,CancellationToken ct)
    {
        await foreach(var provider in Pages(ProviderRoot,ct))
        {
            string id=provider.GetProperty("id").GetString()!;
            if(Archive.Setup.Local(id) || (Property(provider,"@odata.type")??"").EndsWith("builtInIdentityProvider",StringComparison.OrdinalIgnoreCase))continue;
            found.Add(new(ResetPart.Providers,id,Property(provider,"displayName") is {Length:>0} name?name:id,id){Steps=[new($"{ProviderRoot}/{Uri.EscapeDataString(id)}")]});
        }
    }

    async Task ResetAttributes(List<ResetItem> found,CancellationToken ct)
    {
        await foreach(var field in Pages(AttributeRoot,ct))
        {
            if(Property(field,"userFlowAttributeType")!="custom")continue;
            string id=field.GetProperty("id").GetString()!;
            found.Add(new(ResetPart.Attributes,id,Property(field,"displayName") is {Length:>0} name?name:Archive.Setup.AttributeName(id),Property(field,"description")??""){Steps=[new($"{AttributeRoot}/{Uri.EscapeDataString(id)}")]});
        }
    }

    async Task ResetPolicies(List<ResetItem> found,CancellationToken ct)
    {
        List<string> on=[];
        await foreach(var policy in Pages(CaPolicies,ct))
        {
            string id=policy.GetProperty("id").GetString()!,name=Property(policy,"displayName")??id,state=Property(policy,"state")??"";
            var item=new ResetItem(ResetPart.Policies,id,name,state switch{"enabled"=>"On","disabled"=>"Off",_=>"Report-only"})
                {Stays=name.StartsWith("Microsoft-managed",StringComparison.OrdinalIgnoreCase)?"Managed by Microsoft":"",Steps=[new($"{CaPolicies}/{id}")]};
            found.Add(item);
            if(state=="enabled")on.Add(item.Key);
        }
        if(!(await GroupRead(DefaultsPath,ct)).GetProperty("isEnabled").GetBoolean())
            found.Add(new(ResetPart.Policies,ResetScan.Defaults,"Turn on security defaults","So administrators still need MFA"){UsedBy=[..on],Steps=[new(DefaultsPath,new{isEnabled=true})]});
    }

    async Task ResetLocations(List<ResetItem> found,CancellationToken ct)
    {
        await foreach(var place in Pages(LocationRoot,ct))
        {
            string id=place.GetProperty("id").GetString()!,path=$"{LocationRoot}/{id}";
            // Entra doesn't delete a location while it is marked as trusted.
            bool trusted=place.TryGetProperty("isTrusted",out var flag) && flag.ValueKind==JsonValueKind.True;
            found.Add(new(ResetPart.Locations,id,Property(place,"displayName")??id)
                {Steps=[..trusted?[new ResetStep(path,new Dictionary<string,object>{["@odata.type"]=Property(place,"@odata.type")??"#microsoft.graph.ipNamedLocation",["isTrusted"]=false})]:Array.Empty<ResetStep>(),new(path)]});
        }
    }

    async Task ResetPreview(ResetScan scan,List<ResetItem> found,CancellationToken ct)
    {
        var on=await ReadModernUx(ct);
        scan.PreviewHidden=on==null;
        // Without an answer it only goes when somebody ticks it. Turning it off twice does no harm.
        if(on!=false)found.Add(new(ResetPart.Preview,"modern","Modernized UX preview","Turned off"){Unsure=on==null?"Graph only shows it with a very broad permission. Tick it to allow that and turn it off":"",Steps=[new($"organization/{expected}",new{isFluentBrandingEnabled=false},true)]});
    }

    // Which flow uses which provider and attribute, and which policy uses which group and location.
    async Task<Dictionary<string,List<string>>> ResetUses(ResetScan scan,CancellationToken ct)
    {
        var uses=new Dictionary<string,List<string>>();
        void Use(ResetPart part,string? id,string by)
        {
            if(string.IsNullOrEmpty(id))return;
            if(!uses.TryGetValue(ResetItem.Of(part,id),out var list))uses[ResetItem.Of(part,id)]=list=[];
            list.Add(by);
        }
        try
        {
            foreach(var flow in scan.Of(ResetPart.Flows).Where(f=>f.Unsure==""))
            {
                string root=$"{FlowRoot}/{flow.Id}/microsoft.graph.externalUsersSelfServiceSignUpEventsFlow/";
                await foreach(var item in Pages(root+"onAuthenticationMethodLoadStart/microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp/identityProviders",ct))Use(ResetPart.Providers,Property(item,"id"),flow.Key);
                await foreach(var item in Pages(root+"onAttributeCollection/microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp/attributes",ct))Use(ResetPart.Attributes,Property(item,"id"),flow.Key);
            }
        }
        catch(GraphError e) when(e.Status!=401){scan.Unread[ResetPart.Flows]=$"Its details couldn’t be read ({e.Status}).";scan.Items.RemoveAll(i=>i.Part==ResetPart.Flows);}
        if(scan.Of(ResetPart.Policies).Any())
            await foreach(var policy in Pages(CaPolicies,ct))
            {
                if(!policy.TryGetProperty("conditions",out var conditions) || conditions.ValueKind!=JsonValueKind.Object)continue;
                string by=ResetItem.Of(ResetPart.Policies,policy.GetProperty("id").GetString()!);
                void All(ResetPart part,string area,params string[] lists)
                {
                    if(conditions.TryGetProperty(area,out var where) && where.ValueKind==JsonValueKind.Object)
                        foreach(var list in lists)if(where.TryGetProperty(list,out var ids) && ids.ValueKind==JsonValueKind.Array)foreach(var id in ids.EnumerateArray())Use(part,id.GetString(),by);
                }
                // Without its group, a policy that stays could lock out the people it leaves out.
                All(ResetPart.Groups,"users","includeGroups","excludeGroups");
                All(ResetPart.Customers,"users","excludeUsers");
                All(ResetPart.Locations,"locations","includeLocations","excludeLocations");
            }
        return uses;
    }

    // ---- Deleting ----

    // Only what the scan says is going. Stop is checked between items, so nothing is left half done.
    internal async Task RunReset(ResetScan scan,ResetJournal? journal,Action<string,int,int> progress,CancellationToken ct)
    {
        var going=scan.Going;
        // The rules are checked once more here, whatever the page did.
        if(going.Length==0 || going.Any(i=>i.Stays!="" || i.Steps.Length==0 || i.Result!="") || going.Any(i=>i.Part==ResetPart.Apps && SameText(i.Id,ConnectedClient.ToString())))throw new InvalidDataException("Check the tenant again first.");
        await VerifyTenant(ct);
        journal?.Add(expected,[]);
        int done=0;
        foreach(var part in going.GroupBy(i=>i.Part))
        {
            string title=ResetScan.Parts.Single(p=>p.Part==part.Key).Title;
            if(part.Key==ResetPart.Customers)
            {
                if(!await ResetMany([..part],items=>{journal?.Add(expected,items);done+=items.Length;progress(title,done,going.Length);},ct))return;
                continue;
            }
            foreach(var item in part)
            {
                if(ct.IsCancellationRequested)return;
                progress(title,done,going.Length);
                foreach(var step in item.Steps)
                {
                    (item.Result,item.Problem)=await ResetOne(step);
                    if(item.Result=="Failed" && item.Problem!=SignedOut && step.Files is {Length:>0} files)
                    {
                        foreach(var file in files)await ResetOne(new(file,Beta:step.Beta));
                        (item.Result,item.Problem)=await ResetOne(step);
                    }
                    if(item.Result!="Gone")break;
                }
                if(item.Part==ResetPart.Preview && item.Result!="Gone")item.Problem+=" Turn it off in Entra, under Custom branding, then Branding themes.";
                done++;
                journal?.Add(expected,[item]);
                if(item.Problem==SignedOut)return;
            }
        }
        progress("Finishing",done,going.Length);
    }

    const string SignedOut="Your sign-in ended. Connect again, then continue.";
    static string WhyKept(int status,string reason)=>(status==403?"Entra didn’t allow this. ":"")+reason.TrimStart(' ','·')+$" ({status}).";

    // Deleting twice does no harm, so a lost answer is simply asked again.
    async Task<(string Result,string Problem)> ResetOne(ResetStep step)
    {
        for(int attempt=0;;attempt++)
        {
            try
            {
                await Send(step.Path,CancellationToken.None,step.Body,step.Body==null?HttpMethod.Delete:HttpMethod.Patch,step.Beta);
                return ("Gone","");
            }
            catch(GraphError e) when(e.Status==404 && step.Body==null){return ("Gone","");}
            catch(GraphError e) when(e.Status==401){return ("Failed",SignedOut);}
            catch(GraphError e) when(e.Status is 408 or 429 or >=500 && attempt<8 || e.Status is 400 or 409 && attempt<3)
            {
                // What used it was deleted a moment ago, and not every Graph server knows that yet.
                await Task.Delay(e.Wait is {} wait && wait>TimeSpan.Zero?wait:ChangeWait*(attempt+1));
            }
            catch(GraphError e){return ("Failed",WhyKept(e.Status,e.Reason));}
            catch(Exception e) when(e is Microsoft.Identity.Client.MsalException){return ("Failed",SignedOut);}
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException)
            {
                if(attempt>=3)return ("Unknown","Entra didn’t answer. Check what’s left.");
                await Task.Delay(ChangeWait*(attempt+1));
            }
        }
    }

    // People go 20 at a time. False when it stopped early.
    async Task<bool> ResetMany(ResetItem[] people,Action<ResetItem[]> report,CancellationToken ct)
    {
        var waiting=new Queue<ResetItem>(people);
        for(int stuck=0;waiting.Count>0;)
        {
            if(ct.IsCancellationRequested)return false;
            var part=Enumerable.Range(0,Math.Min(20,waiting.Count)).Select(_=>waiting.Dequeue()).ToArray();
            JsonElement body=default;
            var pause=TimeSpan.Zero;
            try{body=await Send("$batch",CancellationToken.None,new{requests=part.Select((p,i)=>new{id=i.ToString(),method="DELETE",url="/"+p.Steps.Single().Path})});}
            catch(GraphError e) when(e.Status is 408 or 429 or >=500){pause=e.Wait??ChangeWait;}
            catch(Exception e) when(e is GraphError{Status:401} or Microsoft.Identity.Client.MsalException){foreach(var item in part)(item.Result,item.Problem)=("Failed",SignedOut);report(part);return false;}
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException or JsonException){pause=ChangeWait;}
            var answers=body.ValueKind==JsonValueKind.Undefined?[]:body.GetProperty("responses").EnumerateArray().ToDictionary(r=>r.GetProperty("id").GetString()!);
            List<ResetItem> finished=[],again=[];
            for(int i=0;i<part.Length;i++)
            {
                var item=part[i];
                int status=answers.TryGetValue(i.ToString(),out var answer)?answer.GetProperty("status").GetInt32():0;
                if(status is >=200 and <300 or 404)(item.Result,item.Problem)=("Gone","");
                else if(status is 0 or 408 or 429 or >=500)
                {
                    again.Add(item);
                    var later=answer.ValueKind==JsonValueKind.Object && answer.TryGetProperty("headers",out var headers) && headers.ValueKind==JsonValueKind.Object && headers.TryGetProperty("Retry-After",out var after) && int.TryParse(after.ToString(),out int seconds)?TimeSpan.FromSeconds(Math.Clamp(seconds,1,300)):ChangeWait;
                    if(later>pause)pause=later;
                    continue;
                }
                else
                {
                    string said=answer.TryGetProperty("body",out var why) && why.ValueKind==JsonValueKind.Object && why.TryGetProperty("error",out var error)?Property(error,"message")??"":"";
                    (item.Result,item.Problem)=("Failed",status==401?SignedOut:WhyKept(status,said));
                }
                finished.Add(item);
            }
            stuck=finished.Count>0?0:stuck+1;
            if(stuck==6)
            {
                foreach(var item in again)(item.Result,item.Problem)=("Unknown","Entra didn’t answer. Check what’s left.");
                report([..again]);
                return false;
            }
            foreach(var item in again)waiting.Enqueue(item);
            if(finished.Count>0)report([..finished]);
            if(finished.Any(i=>i.Problem==SignedOut))return false;
            if(again.Count==0)continue;
            try{await Task.Delay(pause,ct);}catch(OperationCanceledException){return false;}
        }
        return true;
    }
}
