using System.Text.Json;
namespace Eeid;

public sealed partial class Graph
{
    internal async Task<string> PolicyState(string method,CancellationToken ct)
    {
        try
        {
            var reader=inventoryToken==null?this:new Graph(http,cancel=>inventoryToken("Policy.Read.AuthenticationMethod",cancel),expected);
            var result=await reader.Send("policies/authenticationMethodsPolicy/authenticationMethodConfigurations/"+method,ct);
            return MethodState(result);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){return "unverified";}
    }
    internal static string MethodState(JsonElement config)
    {
        if(!config.TryGetProperty("state",out var state))return "unverified";
        if(state.GetString()=="disabled")return "disabled";
        if(state.GetString()!="enabled")return "unverified";
        // Customers type a code, which Microsoft Authenticator allows only with this setting.
        if(config.TryGetProperty("isSoftwareOathEnabled",out var typed) && typed.ValueKind==JsonValueKind.False)return "codes not allowed";
        return config.TryGetProperty("includeTargets",out var list) && list.ValueKind==JsonValueKind.Array &&
            list.EnumerateArray().Any(t=>t.TryGetProperty("id",out var id) && id.GetString()=="all_users") &&
            config.TryGetProperty("excludeTargets",out var exclusions) && exclusions.ValueKind==JsonValueKind.Array && exclusions.GetArrayLength()==0
            ?"enabled for all":"enabled · check targeting";
    }
    internal async Task<string> RecoveryReview(CancellationToken ct)
    {
        var email=await PolicyState("email",ct);
        var sms=await PolicyState("sms",ct);
        return $"Password reset   ·   Email OTP {email}   ·   SMS {sms}\n"+
            (email=="disabled" && sms=="disabled"?"No enabled recovery method detected. Stop and verify tenant policy. ":
             email=="unverified"?"Check Policy.Read.AuthenticationMethod and your role. ":"")+
            "Test Forgot password with a new customer in the intended flow. SMS requires an enrolled number. Policy alone cannot confirm recovery.";
    }
}
