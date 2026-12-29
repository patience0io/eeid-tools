using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

// What an app is set up to receive. Without a policy that was read, only the registration's own claims are known.
internal sealed record AppClaims(string[] Optional,JsonElement? Policy,bool PolicyRead);

// How apps recognize a customer: what was decided for the tenant, and what one app really gets.
internal static class AppIdentity
{
    internal const string Suggested="PersonId",Username="Username (UPN)";
    // Microsoft offers no permission that only reads this setting.
    internal const string Permission="Policy.ReadWrite.ApplicationConfiguration";
    internal sealed record Verdict(string Chip,Tone Tone,string Detail);

    internal static bool ValidName(string name)=>Regex.IsMatch(name,@"\A[A-Za-z][A-Za-z0-9]{0,63}\z");
    internal static bool Decided(PersonKey? key)=>key is PersonKey.Email or PersonKey.OwnId or PersonKey.ObjectId;
    internal static string Named(PersonKey? key,string field)=>key switch{PersonKey.OwnId=>field,PersonKey.ObjectId=>"Object ID",PersonKey.Email=>"Email address",_=>"Not decided"};
    // In the middle of a sentence.
    internal static string Spoken(PersonKey? key,string field)=>key switch{PersonKey.OwnId=>field,PersonKey.ObjectId=>"the object ID",PersonKey.Email=>"the email address",_=>"nothing yet"};

    // The SSO test apps count too, because that's where a NameID is tried out. The page preview never gets a token.
    internal static bool Shown(InventoryItem? app)=>app is {SystemApp:false,DesktopClient:false,ExtensionStore:false,Kind:"SAML" or "OIDC"} &&
        app.Fields.GetValueOrDefault("Tool purpose")!="Sign-in page preview";

    // OpenID Connect apps always get the object ID and the email address in claims of their own.
    internal static bool NeedsRead(PersonKey? key,bool saml,bool policy)=>saml?policy:key==PersonKey.OwnId;

    internal static Verdict Judge(PersonKey? key,string field,bool saml,AppClaims? claims)
    {
        bool decided=Decided(key);
        string wanted=Named(key,field),spoken=Spoken(key,field);
        if(saml)
        {
            if(claims is not {PolicyRead:true})
                return decided?new(wanted,Tone.Plain,$"Your decision for this tenant. Check that this app gets {spoken} as the NameID."):
                    new("Not decided",Tone.Plain,"Decide what your apps recognize a customer by. For this app, that’s the NameID.");
            var (sent,sends,named)=NameId(claims.Policy,field);
            if(!decided)return new(sent,Tone.Plain,$"This app gets {named} as the NameID. You haven’t decided yet what your apps should use.");
            return sends==key?new(wanted,Tone.Good,$"This app gets {spoken} as the NameID, as you decided."):
                new(sent,Tone.Warn,$"This app gets {named} as the NameID. You decided on {spoken}.");
        }
        switch(key)
        {
            case PersonKey.ObjectId:
                return new(wanted,Tone.Plain,"Your decision for this tenant. This app finds it in the oid claim.");
            case PersonKey.Email:
                return new(wanted,Tone.Plain,"Your decision for this tenant. This app finds it in the email claim.");
            case PersonKey.OwnId:
                if(Carries(claims,field))return new(wanted,Tone.Good,$"This app gets {field} in a claim, as you decided.");
                return claims is {PolicyRead:true}?new("Not sent",Tone.Warn,$"You decided on {field}, but this app doesn’t get it. Add it as a claim."):
                    new(wanted,Tone.Plain,$"Your decision for this tenant. Check that this app gets {field} in a claim.");
            default:
                return new("Not decided",Tone.Plain,"Decide what your apps recognize a customer by. For this app, that’s a claim.");
        }
    }

    static bool Is(string id,string field)=>field!="" && (id.Equals(field,StringComparison.OrdinalIgnoreCase) || id.EndsWith("_"+field,StringComparison.OrdinalIgnoreCase));

    static bool Carries(AppClaims? claims,string field)=>claims!=null &&
        (claims.Optional.Any(name=>Is(name,field)) || All(claims.Policy).Where(c=>!IsNameId(c)).SelectMany(Sources).Any(s=>!s.Changed && Is(s.Id,field)));

    static bool IsNameId(JsonElement claim)=>Text(claim,"@odata.type").EndsWith("samlNameIdClaim",StringComparison.OrdinalIgnoreCase);
    static string Text(JsonElement item,string name)=>item.ValueKind==JsonValueKind.Object && item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()!.Trim():"";
    static IEnumerable<JsonElement> List(JsonElement item,string name)=>item.ValueKind==JsonValueKind.Object && item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.Array?value.EnumerateArray():[];
    static IEnumerable<JsonElement> All(JsonElement? policy)=>policy is {} found?List(found,"claims"):[];
    // A value that is put together or shortened first isn't the attribute itself.
    static IEnumerable<(string Id,bool Changed)> Sources(JsonElement claim)=>List(claim,"configurations").Select(c=>{
        var attribute=c.TryGetProperty("attribute",out var from)?from:default;
        string source=Text(attribute,"source"),id=Text(attribute,"id");
        return (id,id=="" || source!="" && !source.Equals("user",StringComparison.OrdinalIgnoreCase) || List(c,"transformations").Any());});

    static (string Chip,PersonKey? Key,string Spoken) NameId(JsonElement? policy,string field)
    {
        var claim=All(policy).FirstOrDefault(IsNameId);
        // Without a setting, Entra sends the username.
        if(claim.ValueKind!=JsonValueKind.Object)return (Username,null,"the username (UPN)");
        var sources=Sources(claim).Distinct().ToArray();
        if(sources.Length>1)return ("Depends on the person",null,"a different ID for some people");
        if(sources.Length==0 || sources[0].Changed)return ("Custom value",null,"a custom value");
        string id=sources[0].Id;
        if(Is(id,field))return (field,PersonKey.OwnId,field);
        string name=id.StartsWith("extension_",StringComparison.OrdinalIgnoreCase) && id.Length>43?id[43..]:id;
        return id.ToLowerInvariant() switch{
            "mail" or "email"=>("Email address",PersonKey.Email,"the email address"),
            "objectid" or "id"=>("Object ID",PersonKey.ObjectId,"the object ID"),
            "userprincipalname"=>(Username,null,"the username (UPN)"),
            _=>(name,null,name)};
    }
}

public sealed partial class Graph
{
    // Reads only. The policy is left out unless the connection already has the permission for it.
    internal async Task<AppClaims> ReadClaims(Guid app,Guid service,bool policy,CancellationToken ct)
    {
        string[] optional=[];
        if(app!=default)
        {
            var body=await Send($"applications/{app}?$select=optionalClaims",ct);
            if(body.TryGetProperty("optionalClaims",out var claims) && claims.ValueKind==JsonValueKind.Object)
                optional=[..new[]{"idToken","accessToken"}.SelectMany(kind=>claims.TryGetProperty(kind,out var list) && list.ValueKind==JsonValueKind.Array?list.EnumerateArray():[])
                    .Select(c=>Property(c,"name")??"").Where(n=>n!="").Distinct()];
        }
        if(!policy || service==default)return new(optional,null,false);
        try
        {
            var found=await Send($"servicePrincipals/{service}/claimsPolicy",ct,beta:true);
            if(found.TryGetProperty("value",out var inner))found=inner.ValueKind==JsonValueKind.Array?inner.EnumerateArray().FirstOrDefault():inner;
            return new(optional,found.ValueKind==JsonValueKind.Object?found.Clone():null,true);
        }
        // No policy of its own is an answer too.
        catch(GraphError ex) when(ex.Status==404){return new(optional,null,true);}
        catch(GraphError ex) when(ex.Status is 401 or 403){return new(optional,null,false);}
    }
}
