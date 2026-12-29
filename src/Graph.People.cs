using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Eeid;

// Which customers go into a file, and what about them.
internal sealed record PeopleAsk(PersonKey Key,string KeyField="",Guid? Group=null,HashSet<string>? Only=null,bool Mfa=false);

// Reads customers for a backup, and puts them back.
public sealed partial class Graph
{
    static readonly string[] PeopleProfile=[..UpdateField.Standard.Keys,"mail","mobilePhone","preferredLanguage","usageLocation","businessPhones","otherMails","ageGroup","consentProvidedForMinor"];
    internal static string[] PeopleScopes(bool mfa)=>["User.Read.All","GroupMember.Read.All","Application.Read.All",..mfa?new[]{MfaScope}:[]];

    internal async Task<PeopleNow> ReadPeople(PeopleAsk ask,bool deleted,Action<string,int,int> progress,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All",..PeopleScopes(ask.Mfa)],ct);
        await VerifyTenant(ct);
        progress("Reading apps and groups",0,0);
        var fields=await FindAttributes(ct,false);
        List<NamedItem> groups=[];
        await foreach(var group in Pages("groups?$select=id,displayName,securityEnabled,mailEnabled,isAssignableToRole&$top=999",ct))
            // Groups with an admin role, and mail groups, are never filled from a file.
            if(group.GetProperty("securityEnabled").ValueKind==JsonValueKind.True && group.GetProperty("mailEnabled").ValueKind!=JsonValueKind.True && !(group.TryGetProperty("isAssignableToRole",out var admin) && admin.ValueKind==JsonValueKind.True))
                groups.Add(new(group.GetProperty("id").GetString()!,Property(group,"displayName")??""));
        List<SavedApp> apps=[];
        var services=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var roles=new Dictionary<string,List<SavedRole>>(StringComparer.OrdinalIgnoreCase);
        List<(string Service,SavedApp App)> own=[];
        await foreach(var service in Pages("servicePrincipals?$select=id,appId,displayName,appOwnerOrganizationId,appRoles,servicePrincipalType&$top=999",ct))
        {
            if(Property(service,"servicePrincipalType") is {} type && type!="Application" || !SameText(Property(service,"appOwnerOrganizationId"),expected.ToString()))continue;
            var named=service.TryGetProperty("appRoles",out var list) && list.ValueKind==JsonValueKind.Array?list.EnumerateArray().ToDictionary(r=>r.GetProperty("id").ToString(),r=>Property(r,"value")??""):[];
            own.Add((service.GetProperty("id").GetString()!,new(service.GetProperty("appId").GetString()!,Property(service,"displayName")??"",named)));
        }
        foreach(var (service,app) in own)
        {
            services[app.Client]=service;
            apps.Add(app);
            await foreach(var given in Pages($"servicePrincipals/{service}/appRoleAssignedTo?$select=principalId,principalType,appRoleId&$top=999",ct))
                if(Property(given,"principalType")=="User")
                {
                    string person=given.GetProperty("principalId").GetString()!;
                    if(!roles.TryGetValue(person,out var some))roles[person]=some=[];
                    some.Add(new(app.Client,given.GetProperty("appRoleId").ToString()));
                }
        }

        HashSet<string>? members=null;
        if(ask.Group is {} chosen)
        {
            members=new(StringComparer.OrdinalIgnoreCase);
            await foreach(var member in Pages($"groups/{chosen}/transitiveMembers/microsoft.graph.user?$select=id&$top=999",ct))members.Add(member.GetProperty("id").GetString()!);
        }
        List<SavedPerson> people=[];
        var taken=new Dictionary<string,Guid>(StringComparer.OrdinalIgnoreCase);
        int read=0;
        // Full attribute names are long, so the rest is read separately when there are many.
        var parts=fields.Select(f=>f.Name).Chunk(40).ToArray();
        await foreach(var user in Pages("users?$select=id,accountEnabled,userType,createdDateTime,identities,onPremisesSyncEnabled,"+string.Join(',',PeopleProfile.Concat(parts.FirstOrDefault()??[]))+"&$top=500",ct))
        {
            if(++read%500==0)progress("Reading customers",read,0);
            string id=user.GetProperty("id").GetString()!;
            var identities=user.TryGetProperty("identities",out var list) && list.ValueKind==JsonValueKind.Array?list.EnumerateArray().Select(i=>new SavedIdentity(Property(i,"signInType")??"",Property(i,"issuer")??"",Property(i,"issuerAssignedId")??"")).ToArray():[];
            foreach(var address in identities.Where(i=>i.Type!="userPrincipalName").Select(i=>i.Value).Append(Property(user,"mail")??"").Where(v=>v!=""))taken.TryAdd(address,Guid.Parse(id));
            if(Property(user,"userType")!="Member" || !identities.Any() || !Groups.HasCustomerSignIn(user) || user.TryGetProperty("onPremisesSyncEnabled",out var sync) && sync.ValueKind==JsonValueKind.True)continue;
            if(members?.Contains(id)==false)continue;
            var profile=new Dictionary<string,JsonElement>();
            foreach(var name in PeopleProfile)if(Filled(user,name) is {} value)profile[name]=value;
            var custom=new Dictionary<string,JsonElement>();
            foreach(var field in parts.FirstOrDefault()??[])if(Filled(user,field) is {} value)custom[Archive.Setup.AttributeName(field)]=value;
            var person=new SavedPerson(id,user.GetProperty("accountEnabled").ValueKind==JsonValueKind.True,Property(user,"createdDateTime")??"",profile,custom,[..identities.Where(i=>i.Type!="userPrincipalName")],[],[..roles.GetValueOrDefault(id)??[]],[]);
            if(ask.Only is {} only && !only.Contains(id) && !only.Contains(person.Email) && !only.Contains(person.Username) && !(ask.KeyField!="" && only.Contains(person.Key(PersonKey.OwnId,ask.KeyField))))continue;
            people.Add(person);
        }

        // Groups and administrator roles come from one question per person, 20 at a time.
        var known=groups.Select(g=>g.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var admins=new HashSet<string>();
        var joined=new Dictionary<string,string[]>();
        var paths=people.Select(p=>(p.Id,$"/users/{p.Id}/memberOf?$select=id,isAssignableToRole&$top=999")).Concat(parts.Skip(1).SelectMany((part,at)=>people.Select(p=>($"{p.Id}|{at}",$"/users/{p.Id}?$select={string.Join(',',part)}")))).ToArray();
        var byId=people.ToDictionary(p=>p.Id);
        await Many(paths,(key,body)=>
        {
            var split=key.Split('|');
            if(split.Length>1)
            {
                foreach(var field in parts[int.Parse(split[1])+1])if(Filled(body,field) is {} value)byId[split[0]].Custom[Archive.Setup.AttributeName(field)]=value;
                return;
            }
            if(body.TryGetProperty("@odata.nextLink",out _))throw new InvalidDataException("Someone is in more than 999 groups, which can’t be saved.");
            List<string> found=[];
            foreach(var item in body.GetProperty("value").EnumerateArray())
            {
                if(Property(item,"@odata.type")=="#microsoft.graph.directoryRole" || item.TryGetProperty("isAssignableToRole",out var role) && role.ValueKind==JsonValueKind.True)admins.Add(key);
                else if(item.GetProperty("id").GetString() is {} id && known.Contains(id))found.Add(id);
            }
            joined[key]=[..found.Order()];
        },(done,all)=>progress("Reading groups of customers",done,all),ct);
        people.RemoveAll(p=>admins.Contains(p.Id));

        var kinds=new Dictionary<Guid,Dictionary<string,bool?>?>();
        if(ask.Mfa && people.Count>0)kinds=await ReadMfa([..people.Select(p=>Guid.Parse(p.Id))],(done,all)=>progress("Reading MFA methods",done,all),ct);
        // Only its owner's name is kept for the groups and apps that these people use.
        var saved=people.Select(p=>p with{Groups=joined[p.Id],Mfa=[..(kinds.GetValueOrDefault(Guid.Parse(p.Id))??[]).Where(k=>k.Value==true && k.Key!=MfaFacts.SetUp).Select(k=>k.Key)]}).ToArray();

        HashSet<string> gone=new(StringComparer.OrdinalIgnoreCase),aside=new(StringComparer.OrdinalIgnoreCase);
        if(deleted)await foreach(var item in Pages(Bin+"microsoft.graph.user?$select=id,identities&$top=999",ct))
        {
            string id=item.GetProperty("id").GetString()!;
            gone.Add(id);
            if(WasSetAside(item))aside.Add(id);
        }
        ct.ThrowIfCancellationRequested();
        return new(new(expected,Tenant.Name,Tenant.Issuer,DateTimeOffset.UtcNow,ask.Key,ask.KeyField,[..fields.Select(f=>new SavedField(Archive.Setup.AttributeName(f.Name),f.Type))],[..groups],[..apps],saved),taken,services,gone,fields.Length==0?"":fields[0].AppId.ToString("N"),aside);
    }

    static JsonElement? Filled(JsonElement item,string name)=>item.TryGetProperty(name,out var value) && value.ValueKind!=JsonValueKind.Null && !(value.ValueKind==JsonValueKind.String && value.GetString()=="") && !(value.ValueKind==JsonValueKind.Array && value.GetArrayLength()==0)?value.Clone():null;

    // Many small reads, 20 per request. An answer that stays away stops it, because a gap would look like an empty answer.
    async Task Many((string Key,string Url)[] asks,Action<string,JsonElement> take,Action<int,int> progress,CancellationToken ct)
    {
        var waiting=new Queue<(string Key,string Url)>(asks);
        int done=0,width=3;
        for(int stuck=0;waiting.Count>0;)
        {
            ct.ThrowIfCancellationRequested();
            var parts=Enumerable.Range(0,width).Select(_=>Enumerable.Range(0,Math.Min(20,waiting.Count)).Select(_=>waiting.Dequeue()).ToArray()).Where(p=>p.Length>0).ToArray();
            var pause=TimeSpan.Zero;
            int before=done;
            var answers=await Task.WhenAll(parts.Select(async part=>
            {
                try{return (part,Body:await Send("$batch",ct,new{requests=part.Select((p,i)=>new{id=i.ToString(),method="GET",url=p.Url})}),Wait:TimeSpan.Zero);}
                catch(GraphError e) when(e.Status is 408 or 429 or >=500){return (part,Body:default(JsonElement),Wait:e.Wait??TimeSpan.FromSeconds(1));}
                catch(NotSentException){throw new OperationCanceledException(ct);}
            }));
            foreach(var (part,body,wait) in answers)
            {
                if(wait>pause)pause=wait;
                var got=body.ValueKind==JsonValueKind.Undefined?[]:body.GetProperty("responses").EnumerateArray().ToDictionary(r=>r.GetProperty("id").GetString()!);
                for(int i=0;i<part.Length;i++)
                {
                    int status=got.TryGetValue(i.ToString(),out var answer)?answer.GetProperty("status").GetInt32():429;
                    if(status==200){take(part[i].Key,answer.GetProperty("body"));done++;}
                    else if(status is 408 or 429 or >=500)
                    {
                        waiting.Enqueue(part[i]);
                        var later=answer.ValueKind==JsonValueKind.Object && answer.TryGetProperty("headers",out var headers) && headers.ValueKind==JsonValueKind.Object && headers.TryGetProperty("Retry-After",out var after) && int.TryParse(after.ToString(),out int seconds)?TimeSpan.FromSeconds(Math.Clamp(seconds,1,300)):TimeSpan.FromSeconds(1);
                        if(later>pause)pause=later;
                    }
                    else throw status==404?new InvalidDataException("Someone was deleted while the customers were read. Start again."):new GraphError(status);
                }
            }
            progress(done,asks.Length);
            if(pause==TimeSpan.Zero)continue;
            width=1;
            stuck=done>before?0:stuck+1;
            if(stuck==6)throw new InvalidDataException("Microsoft didn’t answer for everyone. Try again later.");
            await Pause(pause,ct);
        }
    }

    internal async Task PeopleAccess(IEnumerable<PersonRow> rows,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All",..PeopleScopes(false),..PeoplePlan.Scopes(rows)],ct);
        await VerifyTenant(ct);
    }

    // Entra needs a password. This one is random and never stored: customers set their own with Forgot password.
    static string RandomPassword()
    {
        string password;
        do { password=RandomNumberGenerator.GetString("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!_%",24); }
        while(!password.Any(char.IsUpper) || !password.Any(char.IsLower) || !password.Any(char.IsDigit) || !password.Any(c=>"!_%".Contains(c)));
        return password;
    }

    // One person: the account first, then groups and app roles. The journal knows a new account before anything else happens to it.
    internal async Task<(PersonRow,TimeSpan?)> ImportPerson(PersonRow row,PeopleChoice choice,string store,PeopleJournal journal,CancellationToken ct)
    {
        bool sending=false;
        var id=row.Id;
        try
        {
            ct.ThrowIfCancellationRequested();
            var body=row.Changes.Where(c=>c.Key!="accountEnabled").ToDictionary(c=>c.Key.StartsWith("custom:")?$"extension_{store}_{c.Key[7..]}":c.Key,c=>(object?)c.Value);
            if(row.State==PersonState.BringBack)
            {
                sending=true;
                await Restore(id.ToString());
                journal.Add(expected,row.Saved.Id,id,"restored");
                return (row with{State=PersonState.Done,Note="Back with the same object ID"},null);
            }
            if(row.State==PersonState.Create)
            {
                // A lost answer can have made the account. Look before trying again.
                foreach(var identity in row.Saved.Identities)
                    if(await Lookup(identity.Value,identity.Type=="federated"?identity.Issuer:Tenant.Issuer,ct)!=null)return (row with{State=PersonState.Check,Note=$"{identity.Value} is in use here now. Check again"},null);
                body["accountEnabled"]=!choice.Off && row.Saved.Enabled;
                body["identities"]=row.Saved.Identities.Select(i=>new{signInType=i.Type,issuer=i.Type=="federated"?i.Issuer:Tenant.Issuer,issuerAssignedId=i.Value}).ToArray();
                if(!body.ContainsKey("displayName"))body["displayName"]=row.Saved.Account;
                if(row.Saved.Password)
                {
                    body["passwordPolicies"]="DisablePasswordExpiration";
                    body["passwordProfile"]=new{forceChangePasswordNextSignIn=false,password=RandomPassword()};
                }
                sending=true;
                id=(await Send("users",ct,body)).GetProperty("id").GetGuid();
                journal.Add(expected,row.Saved.Id,id,"created");
            }
            else
            {
                sending=true;
                if(body.Count>0)await Send("users/"+id,ct,body,HttpMethod.Patch);
                if(row.Changes.TryGetValue("accountEnabled",out var on))await Send("users/"+id,ct,new{accountEnabled=on},HttpMethod.Patch);
                journal.Add(expected,row.Saved.Id,id,"updated");
            }
        }
        catch(OperationCanceledException) when(!sending){return (row,null);}
        catch(NotSentException){return (row,null);}
        catch(GraphError e) when(e.Status==429 || !sending && e.Status is 408 or >=500){return (row,e.Wait??TimeSpan.Zero);}
        catch(GraphError e) when(e.Status is >=400 and <500 and not 408){return (row with{State=PersonState.Failed,Note=e.Status==403?"Your role can’t change this person":$"Not accepted{e.Reason} ({e.Status})"},null);}
        catch(IOException){return (row with{State=PersonState.Unsure,Id=id,Note="The journal can’t be written. Check the folder"},null);}
        catch(Exception e) when(e is GraphError or HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            if(!sending)return (row,TimeSpan.Zero);
            // Nobody had this sign-in a moment ago. An account that has it now is the one from this import.
            if(row.State!=PersonState.Create || await Made(row.Saved,ct) is not {} made)return (row with{State=PersonState.Unsure,Note="The answer was lost. Check again"},null);
            id=made;
            try{journal.Add(expected,row.Saved.Id,id,"created");}
            catch(IOException){return (row with{State=PersonState.Unsure,Id=id,Note="The journal can’t be written. Check the folder"},null);}
        }
        // From here the account exists. What fails is named, and a new check offers only that.
        List<string> open=[];
        foreach(var group in row.AddGroups)
            if(!await Attach($"groups/{group}/members/$ref",new Dictionary<string,object>{["@odata.id"]=$"https://graph.microsoft.com/v1.0/directoryObjects/{id}"},ct))open.Add("a group");
        foreach(var (service,role) in row.AddRoles)
            if(!await Attach($"servicePrincipals/{service}/appRoleAssignedTo",new Dictionary<string,object>{["principalId"]=id,["resourceId"]=service,["appRoleId"]=role},ct))open.Add("an app role");
        string done=row.State==PersonState.Create?"Created":"Updated";
        return (open.Count==0?row with{State=PersonState.Done,Id=id,Note=done}:row with{State=PersonState.Failed,Id=id,Note=$"{done}, but {string.Join(" and ",open.Distinct())} couldn’t be added. Check again"},null);
    }

    async Task<Guid?> Made(SavedPerson person,CancellationToken ct)
    {
        if(person.Identities.FirstOrDefault() is not {} way)return null;
        for(int attempt=1;attempt<=4;attempt++)
            try
            {
                await Pause(ChangeWait*attempt,ct);
                if(await Lookup(way.Value,way.Type=="federated"?way.Issuer:Tenant.Issuer,ct) is {} id)return id;
            }
            catch(Exception e) when(e is GraphError or HttpRequestException or OperationCanceledException or JsonException or InvalidDataException){if(ct.IsCancellationRequested)return null;}
        return null;
    }

    // A new account can take a moment to show on every Graph server.
    async Task<bool> Attach(string path,object body,CancellationToken ct)
    {
        for(int attempt=0;;attempt++)
        {
            try{await Send(path,ct,body,HttpMethod.Post);return true;}
            catch(GraphError e) when(e.Status==400 && e.Reason.Contains("already exist",StringComparison.OrdinalIgnoreCase)){return true;}
            catch(GraphError e) when(attempt<4 && (e.Status is 400 or 404 or 408 or 429 or >=500))
            {
                try{await Pause(e.Wait is {} wait && wait>TimeSpan.Zero?wait:ChangeWait*(attempt+1),ct);}catch(OperationCanceledException){return false;}
            }
            catch(Exception e) when(e is GraphError or HttpRequestException or OperationCanceledException or JsonException){return false;}
        }
    }

    // Deletes only accounts that an import made, and Entra keeps them for 30 days.
    internal async Task<(int Deleted,int Kept)> UndoPeople(PeopleJournal.Entry[] entries,Action<int,int> progress,CancellationToken ct)
    {
        if(entries.Any(e=>!SameText(e.Tenant,expected.ToString())))throw new InvalidDataException("This journal belongs to another tenant. Connect to that one.");
        if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All","GroupMember.Read.All","User.DeleteRestore.All"],ct);
        await VerifyTenant(ct);
        var made=entries.Where(e=>e.State=="created").Select(e=>Guid.Parse(e.New)).Distinct().ToArray();
        // Null is still to do, true is gone, false stayed.
        int deleted=0;
        var rows=made.Select(id=>(Id:id,Gone:(bool?)null)).ToArray();
        await Crowd.Run(this,rows,r=>r.Gone==null,async row=>{
            try
            {
                var user=await Profile(row.Id,SignInSwitch.Fields,ct);
                List<JsonElement> memberships=[];
                await foreach(var item in Pages($"users/{row.Id}/transitiveMemberOf?$select=id,isAssignableToRole",ct))memberships.Add(item);
                if(SignInSwitch.Refusal(user,memberships)!=null)return ((row.Id,false),null);
                ct.ThrowIfCancellationRequested();
                await Send("users/"+row.Id,ct,method:HttpMethod.Delete);
                Interlocked.Increment(ref deleted);
                return ((row.Id,true),null);
            }
            catch(NotSentException){return (row,null);}
            catch(GraphError e) when(e.Status==404){return ((row.Id,true),null);}
            catch(GraphError e) when(e.Status is 408 or 429 or >=500){return (row,e.Wait??TimeSpan.Zero);}
            catch(GraphError e) when(e.Status is 400 or 403){return ((row.Id,false),null);}
            catch(Exception e) when(e is HttpRequestException or OperationCanceledException){return (row,ct.IsCancellationRequested?null:TimeSpan.Zero);}
        },progress,ct,r=>r.Gone!=true);
        ct.ThrowIfCancellationRequested();
        return (deleted,rows.Count(r=>r.Gone!=true));
    }
}
