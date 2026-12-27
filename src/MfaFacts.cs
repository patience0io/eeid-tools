using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

// What a smart group can ask about someone's MFA. It isn't part of a profile, so it is read from their sign-in methods
// and then looks like four more attributes that are true or false. SmartRule.ps1.template has the same lists.
internal static class MfaFacts
{
    internal const string SetUp="mfaSetUp",Passkey="mfaPasskey",Authenticator="mfaAuthenticator",Phone="mfaPhone";
    internal static readonly (string Name,string Key,string Text)[] All=
    [
        (SetUp,"MFA · Any method","MFA"),(Passkey,"MFA · Passkey","A passkey"),(Authenticator,"MFA · Authenticator app","An authenticator app"),(Phone,"MFA · Phone number","A phone number for codes")
    ];
    static readonly string[] Counted=["fido2","softwareOath","microsoftAuthenticator","phone","windowsHelloForBusiness","platformCredential","hardwareOath","external"],
        // Everyone with an email address can get a code, so nobody sets that up. The others are not a second factor.
        Ignored=["password","email","temporaryAccessPass","qrCodePin"];

    internal static bool Is(string name)=>All.Any(f=>f.Name==name);
    internal static UpdateField? Field(string key)=>All.FirstOrDefault(f=>f.Key==key).Name is {} name?new(-1,name,"Boolean"):null;
    internal static string? Label(string name)=>All.FirstOrDefault(f=>f.Name==name || f.Key==name).Text;
    internal static string Say(string name,string value)=>Label(name)+value.ToLowerInvariant() switch{"true"=>" is set up","false"=>" is not set up",_=>" couldn’t be checked"};

    // Null when a method is unknown and could be the one that is asked for.
    internal static Dictionary<string,bool?> Read(JsonElement methods)
    {
        var kinds=methods.EnumerateArray().Select(m=>(m.TryGetProperty("@odata.type",out var type)?type.GetString()??"":"").Replace("#microsoft.graph.","").Replace("AuthenticationMethod","")).ToHashSet();
        bool strange=kinds.Any(k=>!Counted.Contains(k) && !Ignored.Contains(k));
        bool? Has(params string[] any)=>any.Any(kinds.Contains)?true:strange?null:false;
        return new(){[SetUp]=Has(Counted),[Passkey]=Has("fido2"),[Authenticator]=Has("softwareOath","microsoftAuthenticator"),[Phone]=Has("phone")};
    }

    internal static JsonElement Add(JsonElement user,Dictionary<string,bool?>? facts)
    {
        var all=user.EnumerateObject().ToDictionary(p=>p.Name,p=>(object?)p.Value);
        foreach(var (name,value) in facts??[])all[name]=value;
        return JsonSerializer.SerializeToElement(all);
    }
}

public sealed partial class Graph
{
    internal const string MfaScope="UserAuthenticationMethod.Read.All";

    // Asks for 20 people at a time, the most Graph takes. A person who can't be read has no answer, and any other gap stops it.
    internal async Task<Dictionary<Guid,Dictionary<string,bool?>?>> ReadMfa(Guid[] people,Action<int,int> progress,CancellationToken ct)
    {
        var found=new Dictionary<Guid,Dictionary<string,bool?>?>();
        bool refused=false;
        int width=3;
        var waiting=new Queue<Guid>(people);
        for(int stuck=0;waiting.Count>0;)
        {
            ct.ThrowIfCancellationRequested();
            var parts=Enumerable.Range(0,width).Select(_=>Enumerable.Range(0,Math.Min(20,waiting.Count)).Select(_=>waiting.Dequeue()).ToArray()).Where(p=>p.Length>0).ToArray();
            int before=found.Count;
            var pause=TimeSpan.Zero;
            bool slow=false;
            foreach(var (part,answers,wait) in await Task.WhenAll(parts.Select(Ask)))
                foreach(var id in part)
                {
                    var (status,methods,later)=answers.GetValueOrDefault(id,(429,default,wait));
                    if(status==200)found[id]=methods.TryGetProperty("@odata.nextLink",out _)?null:MfaFacts.Read(methods.GetProperty("value"));
                    else if(status is 401 or 403 or 404){found[id]=null;refused|=status!=404;}
                    else if(status is 408 or 429 or >=500){waiting.Enqueue(id);slow=true;if(later>pause)pause=later;}
                    else throw new GraphError(status);
                }
            if(refused && found.Values.All(f=>f==null))
                throw new InvalidDataException("The MFA methods of your customers can’t be read. This needs UserAuthenticationMethod.Read.All and a role such as Authentication Administrator or Global Reader.");
            progress(found.Count,people.Length);
            if(!slow)continue;
            // Slower from here on. Without any answer several times in a row, it gives up.
            width=1;
            stuck=found.Count>before?0:stuck+1;
            if(stuck==6)throw new InvalidDataException("Microsoft didn’t answer for everyone’s MFA methods. Nothing was decided. Try again later.");
            await Pause(pause>TimeSpan.Zero?pause:TimeSpan.FromSeconds(1<<stuck),ct);
        }
        return found;

        async Task<(Guid[] Part,Dictionary<Guid,(int Status,JsonElement Body,TimeSpan Later)> Answers,TimeSpan Wait)> Ask(Guid[] part)
        {
            var requests=part.Select(id=>new{id=id.ToString(),method="GET",url=$"/users/{id}/authentication/methods"});
            try
            {
                var answer=await Send("$batch",ct,new{requests});
                return(part,answer.GetProperty("responses").EnumerateArray().ToDictionary(r=>r.GetProperty("id").GetGuid(),r=>(r.GetProperty("status").GetInt32(),r.TryGetProperty("body",out var body)?body:default,
                    r.TryGetProperty("headers",out var headers) && headers.ValueKind==JsonValueKind.Object && headers.TryGetProperty("Retry-After",out var after) && int.TryParse(after.ToString(),out int seconds)?TimeSpan.FromSeconds(Math.Clamp(seconds,0,300)):TimeSpan.Zero)),TimeSpan.Zero);
            }
            // Only the request that carries the others failed. It reads, so it can be sent again.
            catch(GraphError e) when(e.Status is 408 or 429 or >=500){return(part,[],e.Wait??TimeSpan.Zero);}
            catch(NotSentException){throw new OperationCanceledException(ct);}
        }
    }
}
