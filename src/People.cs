using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Identity.Client;

namespace Eeid;

internal sealed record PersonMatch(Guid Id,string Name,string SignIn,string Kind,bool Enabled,bool Replaced=false);
// Fixed says why the membership can't be changed here.
internal sealed record PersonGroup(Guid Id,string Name,bool Role,string? Fixed);
// Null After clears the value.
internal sealed record PersonEdit(UpdateField Field,object? Before,object? After);
internal sealed record GroupEdit(Guid Id,string Name,bool Join);
internal sealed record PersonFacts(string[] Factors,string? FactorIssue,string? LastSignIn,string? SignInIssue);
// A part without a problem was saved.
internal sealed record SavedPart(string Name,string? Problem);

internal sealed record PersonProfile(Guid Id,Dictionary<string,JsonElement> Values,UpdateField[] Custom,PersonGroup[] Groups,string? GroupIssue,string Domain)
{
    internal const string Username="Username";
    internal static readonly string[] Editable=[..UpdateField.Groups.SelectMany(g=>g.Names)];
    static readonly string[] ReadOnly=["accountEnabled","userType","identities","userPrincipalName","mail","createdDateTime","creationType",
        "lastPasswordChangeDateTime","onPremisesSyncEnabled","externalUserState"];
    internal static readonly string[] Fields=[..Editable,..ReadOnly];

    JsonElement Raw(string name)=>Values.GetValueOrDefault(name);
    internal object? Value(string name)=>name==Username?Alias:name=="employeeHireDate"?Day(Raw(name)):Raw(name).ValueKind switch{
        JsonValueKind.Array=>string.Join(", ",Raw(name).EnumerateArray().Where(v=>v.ValueKind==JsonValueKind.String).Select(v=>v.GetString())) is {Length:>0} list?list:null,
        JsonValueKind.String=>Raw(name).GetString(),JsonValueKind.True=>true,JsonValueKind.False=>false,
        JsonValueKind.Number when Raw(name).TryGetInt32(out int number)=>number,_=>null};
    static string? Day(JsonElement stamp)=>stamp.ValueKind==JsonValueKind.String && DateTimeOffset.TryParse(stamp.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var at)?
        at.UtcDateTime.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):null;
    // The way Graph wants a value that is typed as text.
    internal static object? Sent(string name,object? value)=>name switch{
        "businessPhones"=>value is string phone?new[]{phone}:Array.Empty<string>(),"otherMails"=>value is string mails?mails.Split(", "):Array.Empty<string>(),
        "employeeHireDate"=>value is string day?day+"T00:00:00Z":null,_=>value};
    // The way a value is typed.
    internal static string Shown(object? value)=>value switch{null=>"",bool flag=>flag?"true":"false",_=>Convert.ToString(value,CultureInfo.InvariantCulture)??""};
    internal string Text(string name)=>Shown(Value(name));

    // A conversion gave this person another account. Contact is the real address, if this one still holds it. Conversions now move it.
    internal bool Replaced=>Graph.IsReplaced(Id,Identities.Select(i=>(i.Type,i.Id)));
    internal string Contact=>Text("mail") is {Length:>0} mail && !mail.Equals(Graph.SetAsideAddress(Id),StringComparison.OrdinalIgnoreCase)?mail:"";
    internal string Name=>Text("displayName") is {Length:>0} name?name:Id.ToString();
    internal bool Enabled=>Value("accountEnabled") is true;
    internal (string Type,string Issuer,string Id)[] Identities=>Raw("identities").ValueKind!=JsonValueKind.Array?[]:Raw("identities").EnumerateArray().Select(i=>{
        string Part(string key)=>i.TryGetProperty(key,out var part) && part.ValueKind==JsonValueKind.String?part.GetString()!:"";
        return (Part("signInType"),Part("issuer"),Part("issuerAssignedId"));}).ToArray();
    internal string? Alias=>Identities.FirstOrDefault(i=>i.Type.Equals("userName",StringComparison.OrdinalIgnoreCase)).Id;
    internal string SignIn=>Identities.OrderBy(i=>i.Type=="emailAddress"?0:i is {Type:"federated",Issuer:"mail"}?1:i.Type.Equals("userName",StringComparison.OrdinalIgnoreCase)?2:9)
        .Where(i=>i.Type=="emailAddress" || i.Issuer=="mail" || i.Type.Equals("userName",StringComparison.OrdinalIgnoreCase)).Select(i=>i.Id).FirstOrDefault(i=>i!="")??
        (Text("mail") is {Length:>0} mail?mail:Text("userPrincipalName"));

    internal static string Method(string type,string issuer)=>type.ToLowerInvariant() switch{
        "emailaddress"=>"Email and password","username"=>"Username and password","userprincipalname"=>"Work account name",
        "federated"=>issuer switch{"mail"=>"Email code","google.com"=>"Google","facebook.com"=>"Facebook","apple.com" or "www.apple.com" or "appleid.apple.com"=>"Apple","ExternalAzureAD"=>"Another Microsoft Entra tenant",
            "MicrosoftAccount"=>"Microsoft account",_=>"Federated"},_=>type};
    // Someone with both an email code and a password sign-in is asked for the password.
    internal string Kind=>Identities.OrderBy(i=>i.Type.Equals("emailAddress",StringComparison.OrdinalIgnoreCase)?0:1).Where(i=>!i.Type.Equals("userPrincipalName",StringComparison.OrdinalIgnoreCase) && !i.Type.Equals("userName",StringComparison.OrdinalIgnoreCase))
        .Select(i=>Method(i.Type,i.Issuer)).FirstOrDefault()??(Alias!=null?"Username and password":"Work account");

    internal bool Administrator=>Groups.Any(g=>g.Role);
    // Changing these here could lock out an administrator or be overwritten by a sync.
    internal string? Locked=>Administrator?"This person has an administrator role, so this page is read-only. Change the account in Entra.":
        Value("onPremisesSyncEnabled") is true?"This account is synced from an on-premises directory. Change it there.":null;

    internal string? UsernameIssue
    {
        get
        {
            try{using var data=JsonDocument.Parse(JsonSerializer.Serialize(new{identities=Raw("identities")}));Eeid.Username.Prepare(data.RootElement,Domain,"a");return null;}
            catch(Exception ex) when(ex is InvalidDataException or InvalidOperationException or KeyNotFoundException){return "Only customers who sign in with an email and password can have a username.";}
        }
    }

    // What the text means for one field. The issue explains why it can't be saved.
    internal static (object? Value,string? Issue) Parse(UpdateField field,string label,string text)
    {
        if(field.Name==Username)return Eeid.Username.Valid(text)?(text,null):(null,text==""?"A username can’t be removed here":"Check Username • letters, numbers, - and _ only");
        if(text=="")return field.Name is "displayName" or "usageLocation"?(null,label+" can’t be blank"):(null,null);
        if(field.Name=="otherMails")text=string.Join(", ",text.Split([',',';',' '],StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.OrdinalIgnoreCase));
        return field.Parse(text) is {} value?(value,null):(null,$"Check {label} • {field.Rule}");
    }
}

public sealed partial class Graph
{
    static string Quoted(string value)=>value.Replace("'","''");

    static PersonMatch Summary(JsonElement user,string domain)
    {
        var values=user.EnumerateObject().ToDictionary(p=>p.Name,p=>p.Value);
        var person=new PersonProfile(user.GetProperty("id").GetGuid(),values,[],[],null,domain);
        return new(person.Id,person.Name,person.Replaced && person.Contact!=""?person.Contact:person.SignIn,person.Kind,person.Enabled,person.Replaced);
    }

    // An object ID, an email address, a username or the start of a name. Password customers are found by their full sign-in email.
    internal async Task<(PersonMatch[] Found,bool More)> SearchPeople(string text,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All"],ct);
        await VerifyTenant(ct);
        return await LookForPeople(text,ct);
    }

    async Task<(PersonMatch[] Found,bool More)> LookForPeople(string text,CancellationToken ct)
    {
        const string select="$select=id,displayName,mail,userPrincipalName,accountEnabled,identities";
        const int most=24;
        if(Guid.TryParse(text,out var id))
        {
            try{return id==Guid.Empty?([],false):([Summary(await Send($"users/{id}?{select}",ct),Tenant.Issuer)],false);}
            catch(GraphError e) when(e.Status==404){return([],false);}
        }
        string q=Quoted(text);
        List<string> queries=[..new[]{Tenant.Issuer,"mail"}.Select(issuer=>"$filter="+Uri.EscapeDataString($"identities/any(i:i/issuerAssignedId eq '{q}' and i/issuer eq '{Quoted(issuer)}')")),
            "$filter="+Uri.EscapeDataString(string.Join(" or ",new[]{"displayName","givenName","surname","mail","userPrincipalName"}.Select(f=>$"startswith({f},'{q}')")))+$"&$top={most+1}"];
        // Also finds a word in the middle of a name.
        string word=string.Concat(text.Where(c=>c is not ('"' or '\\')));
        if(!text.Contains('@') && word!="")queries.Add("$search="+Uri.EscapeDataString($"\"displayName:{word}\"")+$"&$count=true&$top={most+1}");
        Dictionary<Guid,PersonMatch> found=[];
        bool more=false;
        foreach(var query in queries)
        {
            JsonElement page;
            try{page=await Send($"users?{select}&{query}",ct);}
            catch(GraphError e) when(e.Status==400 && query.StartsWith("$search")){continue;}
            more|=page.TryGetProperty("@odata.nextLink",out _);
            foreach(var user in page.GetProperty("value").EnumerateArray())found.TryAdd(user.GetProperty("id").GetGuid(),Summary(user,Tenant.Issuer));
        }
        return(found.Values.Take(most).ToArray(),more || found.Count>most);
    }

    // The one person with this object ID, sign-in email, username or contact email.
    internal async Task<Guid?> OnePerson(string key,CancellationToken ct)
    {
        if(Guid.TryParse(key,out var id))return id==Guid.Empty?null:id;
        HashSet<Guid> found=[];
        try
        {
            foreach(var issuer in new[]{Tenant.Issuer,"mail"})
                if(await Lookup(key,issuer,ct) is {} hit)found.Add(hit);
            if(found.Count==0 && key.Contains('@') && await OneUser($"mail eq '{Quoted(key)}'",ct) is {} contact)found.Add(contact);
        }
        catch(GraphError e) when(e.Status==409){found=[Guid.Empty,Guid.NewGuid()];}
        return found.Count switch{0=>null,1=>found.Single(),_=>throw new InvalidDataException("More than one account uses this address. Enter the object ID instead.")};
    }

    internal async Task<PersonProfile?> ReadPerson(Guid id,UpdateField[] custom,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All","GroupMember.Read.All"],ct);
        await VerifyTenant(ct);
        Dictionary<string,JsonElement> values=[];
        // Full attribute names are long, so read them in parts that fit in a web address.
        foreach(var part in new[]{PersonProfile.Fields}.Concat(custom.Select(f=>f.Name).Chunk(15)))
        {
            JsonElement user;
            try{user=await Profile(id,part,ct);}
            catch(GraphError e) when(e.Status==404){return null;}
            if(user.GetProperty("id").GetGuid()!=id)throw new InvalidDataException("Entra returned a different user. Search again.");
            foreach(var field in user.EnumerateObject())values[field.Name]=field.Value;
        }
        List<PersonGroup> groups=[];
        string? issue=null;
        try
        {
            await foreach(var item in Pages($"users/{id}/memberOf?$select={Groups.TargetFields}",ct))
            {
                string type=item.TryGetProperty("@odata.type",out var kind)?kind.GetString()??"":"";
                if(type is "#microsoft.graph.group" or "#microsoft.graph.directoryRole")
                    groups.Add(new(item.GetProperty("id").GetGuid(),Property(item,"displayName")??item.GetProperty("id").ToString(),type.EndsWith("directoryRole"),WhyFixed(item,type)));
            }
        }
        catch(GraphError e){groups.Clear();issue=$"Groups and roles couldn’t be read (HTTP {e.Status}). Check GroupMember.Read.All and your Entra role. This page can’t tell if the person is an administrator.";}
        return new(id,values,custom,[..groups.OrderBy(g=>!g.Role).ThenBy(g=>g.Name,StringComparer.CurrentCultureIgnoreCase)],issue,Tenant.Issuer);
    }

    static string? WhyFixed(JsonElement group,string type)
    {
        bool On(string name)=>group.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.True;
        return type.EndsWith("directoryRole")?"Administrator role":Groups.Manageable(group)?null:On("mailEnabled")?"Email group, change it in Entra":On("onPremisesSyncEnabled")?"Synced from on-premises":
            On("isAssignableToRole")?"Gives administrator roles, change it in Entra":"Change it in Entra";
    }

    // Needs more access than the rest of the page, so it is read only when asked for.
    internal async Task<PersonFacts> ReadFacts(Guid id,CancellationToken ct)
    {
        async Task<string?> Try(string scope,string role,Func<Task> read)
        {
            try
            {
                if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All",scope],ct);
                await VerifyTenant(ct);
                await read();
                return null;
            }
            catch(GraphError e){return $"Not available (HTTP {e.Status}). Needs {scope} and {role}.";}
            catch(MsalException){return $"Access wasn’t granted. Needs {scope}.";}
        }
        List<string> factors=[];
        string? last=null;
        string? factorIssue=await Try("UserAuthenticationMethod.Read.All","a role such as Authentication Administrator",async()=>{
            await foreach(var method in Pages($"users/{id}/authentication/methods",ct))
            {
                string kind=(Property(method,"@odata.type")??"").Replace("#microsoft.graph.",""),label=Property(method,"displayName") is {Length:>0} name?": "+name:"";
                string number=Property(method,"phoneNumber")??"";
                factors.Add(kind switch{"passwordAuthenticationMethod"=>"Password","emailAuthenticationMethod"=>"Email code",
                    "phoneAuthenticationMethod"=>"Phone"+(number.Length>4?", ends in "+number[^2..]:""),"softwareOathAuthenticationMethod"=>"Authenticator app",
                    "microsoftAuthenticatorAuthenticationMethod"=>"Microsoft Authenticator"+label,"fido2AuthenticationMethod"=>"Passkey"+label,
                    "temporaryAccessPassAuthenticationMethod"=>"Temporary Access Pass",_=>kind.Replace("AuthenticationMethod","")});
            }
        });
        string? signInIssue=await Try("AuditLog.Read.All","a Microsoft Entra ID P1 or P2 license",async()=>{
            var user=await Profile(id,["signInActivity"],ct);
            if(!user.TryGetProperty("signInActivity",out var activity) || activity.ValueKind!=JsonValueKind.Object)return;
            last=new[]{"lastSuccessfulSignInDateTime","lastSignInDateTime","lastNonInteractiveSignInDateTime"}.Select(n=>Property(activity,n)).Where(t=>t!=null).Max(StringComparer.Ordinal);
        });
        return new(factors.ToArray(),factorIssue,last,signInIssue);
    }

    internal static string[] SaveScopes(IEnumerable<PersonEdit> edits,bool groups)
    {
        List<string> scopes=[];
        foreach(var edit in edits)scopes.Add(edit.Field.Name switch{PersonProfile.Username=>"User.ManageIdentities.All","mobilePhone" or "businessPhones"=>"User-Phone.ReadWrite.All","otherMails"=>"User-Mail.ReadWrite.All",_=>"User.ReadUpdate.All"});
        if(groups)scopes.Add("GroupMember.ReadWrite.All");
        return scopes.Distinct().ToArray();
    }

    // Saves one person's changes. Stops before writing if anything changed since the page was opened, and after the first part that fails.
    internal async Task<SavedPart[]> SavePerson(PersonProfile shown,PersonEdit[] edits,GroupEdit[] groups,CancellationToken ct)
    {
        if(shown.Locked is {} locked)throw new InvalidDataException(locked);
        if(edits.Length+groups.Length==0 || edits.Select(e=>e.Field.Name).Concat(groups.Select(g=>g.Id.ToString())).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=edits.Length+groups.Length ||
            edits.Any(e=>!e.Field.Personal && e.Field.Name!=PersonProfile.Username || PersonProfile.Parse(e.Field,"",PersonProfile.Shown(e.After)) is var (value,issue) && (issue!=null || !Equals(value,e.After))))
            throw new InvalidDataException("Check the values before you save.");
        List<string> scopes=["Organization.Read.All","User.Read.All",..SaveScopes(edits,groups.Length>0)];
        bool custom=edits.Any(e=>e.Field.Extension);
        if(custom)scopes.Add("Application.Read.All");
        if(groups.Length>0)scopes.Add("GroupMember.Read.All");
        if(authorize!=null)await authorize([..scopes],ct);
        await VerifyTenant(ct);
        try{if(custom)await VerifyFields(edits.Select(e=>e.Field).ToArray(),ct);}
        catch(InvalidDataException){throw new InvalidDataException("A custom attribute no longer matches this tenant. Nothing was saved. Refresh the tenant, then open the user again.");}
        var alias=edits.SingleOrDefault(e=>e.Field.Name==PersonProfile.Username);
        JsonElement now=default;
        if(edits.Length>0)
        {
            Dictionary<string,JsonElement> values=[];
            foreach(var part in edits.Where(e=>e!=alias).Select(e=>e.Field.Name).Append("identities").Chunk(15))
            {
                now=await Profile(shown.Id,part,ct);
                if(now.GetProperty("id").GetGuid()!=shown.Id)throw new InvalidDataException("Entra returned a different user. Nothing was saved.");
                foreach(var field in now.EnumerateObject())values[field.Name]=field.Value;
            }
            var fresh=shown with{Values=values};
            foreach(var edit in edits)
                if(!Equals(fresh.Value(edit.Field.Name),edit.Before))
                    throw new InvalidDataException($"{(edit.Field.Extension?edit.Field.Name[43..]:MainWindow.Friendly(edit.Field.Name))} changed in Entra after you opened this page. Nothing was saved. Open the user again.");
        }
        List<(string Name,Func<Task> Save)> parts=[];
        Task Write(IEnumerable<PersonEdit> some)=>Send($"users/{shown.Id}",ct,some.ToDictionary(e=>e.Field.Name,e=>PersonProfile.Sent(e.Field.Name,e.After)),HttpMethod.Patch);
        PersonEdit[] Named(params string[] names)=>edits.Where(e=>names.Contains(e.Field.Name)).ToArray();
        var phones=Named("mobilePhone","businessPhones");
        var mails=Named("otherMails");
        var fax=Named("faxNumber");
        var details=edits.Except([..phones,..mails,..fax,..Named(PersonProfile.Username)]).ToArray();
        if(details.Length>0)parts.Add(("Details",()=>Write(details)));
        if(phones.Length>0)parts.Add((phones.Length==1?MainWindow.Friendly(phones[0].Field.Name):"Phone numbers",()=>Write(phones)));
        if(mails.Length>0)parts.Add(("Other emails",()=>Write(mails)));
        if(alias!=null)parts.Add(("Username",async()=>{
            string name=(string)alias.After!;
            if(await UsernameOwner(name,ct) is {} owner && owner!=shown.Id)throw new InvalidDataException("Someone else already uses this username.");
            var identities=await Profile(shown.Id,["identities"],ct);
            if(!Equals((shown with{Values=new(){["identities"]=identities.GetProperty("identities")}}).Alias,alias.Before))throw new InvalidDataException("The username changed in Entra. Open the user again.");
            await Patch(shown.Id,new(){["identities"]=Username.Prepare(identities,Tenant.Issuer,name).Identities},ct);
            if(!await HasUsername(shown.Id,name,ct,StringComparison.Ordinal))throw new InvalidDataException("It was sent, but isn’t visible yet. Open the user again in a minute.");
        }));
        foreach(var group in groups)parts.Add(((group.Join?"Add to ":"Remove from ")+group.Name,async()=>{
            var target=await GroupRead($"groups/{group.Id}?$select={Groups.TargetFields}",ct);
            if(target.GetProperty("id").GetGuid()!=group.Id || !Groups.Manageable(target))
                throw new InvalidDataException("Only cloud security groups with assigned members can be changed here.");
            await ChangeMember(group.Id,shown.Id,!group.Join,ct);
        }));
        // Microsoft doesn't list the fax number as something that can be changed, so a refusal must not hold up the rest.
        if(fax.Length>0)parts.Add(("Fax number",async()=>{
            try{await Write(fax);}
            catch(GraphError e) when(e.Status==400){UpdateField.FaxRefused=true;throw new InvalidDataException("Entra doesn’t allow this. The fax number is read-only from now on.");}
        }));
        List<SavedPart> done=[];
        foreach(var (name,save) in parts)
        {
            if(done.Any(d=>d.Problem!=null)){done.Add(new(name,"Not tried"));continue;}
            try{await save();done.Add(new(name,null));}
            catch(InvalidDataException e){done.Add(new(name,e.Message));}
            catch(NotSentException){done.Add(new(name,"Stopped before it was sent"));}
            catch(GraphError e){done.Add(new(name,$"Not saved (HTTP {e.Status}{e.Reason})"));}
            catch(Exception e) when(e is HttpRequestException or OperationCanceledException or JsonException){done.Add(new(name,"The answer was lost. Open the user again to see if it was saved."));}
        }
        return [..done];
    }
}
