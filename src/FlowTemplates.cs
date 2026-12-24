using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using Eeid.Archive;

namespace Eeid;

internal sealed record FlowTemplate(string Title,string Name,string Provider,bool SignUp,string Detail)
{
    internal static readonly FlowTemplate[] All=[
        new("Email one-time passcode","SignInSignUp-EmailOTP",FlowSpec.Otp,true,"Customers register or return with an emailed code. No passkeys yet."),
        new("Email and password","SignInSignUp-Password",FlowSpec.Password,true,"Customers register and set a password."),
        new("Email one-time passcode","SignInOnly-EmailOTP",FlowSpec.Otp,false,"Existing customers use an emailed code. No passkeys yet."),
        new("Email and password","SignInOnly-Password",FlowSpec.Password,false,"Existing customers use their password.")
    ];
    // Shown wherever someone chooses email codes, because the choice is hard to take back.
    internal const string CodeShort="No passkeys yet · Hard to change to a password later",
        CodeRisk="Customers who sign in with an email code can’t use passkeys yet. Changing them to a password later means a new account with a new ID for most people. If you may want passkeys, choose Email and password.";
    public string Audience=>SignUp?"SIGN UP AND SIGN IN":"SIGN IN ONLY";
}

internal sealed record FlowDraft(Guid TenantId,FlowTemplate Template,string Name,bool Names)
{
    public JsonObject Body()
    {
        if(TenantId==Guid.Empty || !FlowTemplate.All.Contains(Template) || (Names && !Template.SignUp))
            throw new InvalidDataException("Choose a template in the connected tenant.");
        if(string.IsNullOrWhiteSpace(Name) || Name.Length>100 || Name!=Name.Trim() ||
            System.Text.RegularExpressions.Regex.IsMatch(Name,@"[\p{Cc}\p{Cf}\p{Zl}\p{Zp}]"))
            throw new InvalidDataException("Enter a flow name of 1–100 characters on one line.");
        var body=new JsonObject {
            ["@odata.type"]=Snapshot.FlowType,["displayName"]=Name,
            ["onAuthenticationMethodLoadStart"]=new JsonObject{
                ["@odata.type"]="#microsoft.graph.onAuthenticationMethodLoadStartExternalUsersSelfServiceSignUp",
                ["identityProviders"]=new JsonArray(new JsonObject{["id"]=Template.Provider})},
            ["onInteractiveAuthFlowStart"]=new JsonObject{
                ["@odata.type"]="#microsoft.graph.onInteractiveAuthFlowStartExternalUsersSelfServiceSignUp",
                ["isSignUpAllowed"]=Template.SignUp}
        };
        if(!Template.SignUp)return body;

        var fields=new JsonArray();
        var inputs=new JsonArray();
        void Field(string id,string label,bool hidden=false)
        {
            fields.Add(new JsonObject{["id"]=id,["displayName"]=label,["userFlowAttributeType"]="builtIn",["dataType"]="string"});
            inputs.Add(new JsonObject{["attribute"]=id,["label"]=label,["inputType"]="text",
                ["hidden"]=hidden,["editable"]=!hidden,["writeToDirectory"]=true,["required"]=true});
        }
        Field("email","Email address",true);
        if(Names){Field("givenName","First name");Field("surname","Last name");}
        body["onAttributeCollection"]=new JsonObject{
            ["@odata.type"]="#microsoft.graph.onAttributeCollectionExternalUsersSelfServiceSignUp",
            ["attributes"]=fields,["attributeCollectionPage"]=new JsonObject{
                ["views"]=new JsonArray(new JsonObject{["inputs"]=inputs})}};
        return body;
    }

    internal string Script()
    {
        using var reader=new StreamReader(typeof(FlowDraft).Assembly.GetManifestResourceStream("CreateFlow.ps1.template")!);
        return reader.ReadToEnd().Replace("__TENANT__",TenantId.ToString())
            .Replace("__BODY__",Convert.ToBase64String(Encoding.UTF8.GetBytes(Body().ToJsonString())));
    }

    internal string Summary=>$"{Name}\n{Template.Title}   ·   {(Template.SignUp?"Sign up and sign in":"Sign in only")}\n"+
        (Names?"Email from sign-in   ·   First and last name required":Template.SignUp?"Email only   ·   No extra questions":"No registration or profile questions");
}

public sealed partial class Graph
{
    internal async Task<Guid?> CreateFromTemplate(FlowDraft draft,bool apply,CancellationToken ct)
    {
        if(draft.TenantId!=expected || draft.TenantId!=Tenant.Id)throw new InvalidDataException("Tenant changed. Open the template again.");
        var body=draft.Body();
        if(authorize!=null)await authorize(["Organization.Read.All",apply?"EventListener.ReadWrite.All":"EventListener.Read.All"],ct);
        await VerifyTenant(ct);
        await foreach(var row in Pages(FlowPath,ct))
        {
            string? name=row.GetProperty("displayName").GetString();
            if(string.IsNullOrWhiteSpace(name))throw new InvalidDataException("Could not verify all flow names. Check your access in Entra.");
            if(string.Equals(name.Trim(),draft.Name,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A flow already uses this name. Choose a new name. Existing flows are never replaced.");
        }
        if(!apply)return null;
        var result=await Send(FlowPath,ct,body,HttpMethod.Post);
        if(!result.TryGetProperty("id",out var key) || !key.TryGetGuid(out var id) || id==Guid.Empty ||
            result.GetProperty("displayName").GetString()!=draft.Name || result.GetProperty("@odata.type").GetString()!=FlowType)
            throw new InvalidDataException("Could not verify the created flow. Inspect User flows in Entra before retrying.");
        return id;
    }
}
