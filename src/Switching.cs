using System.Net.Http;
using System.Text.Json;

namespace Eeid;

// Moves people between a password and an email code in the account they already have. The ID, groups and apps stay.
// Entra allows the way to a password only for accounts that were made with one. Its answer always wins over what the app expected.
internal sealed class Switcher(Graph graph,Goal goal)
{
    internal const string Keeps="Same ID",Fresh="New account",Done="Converted";
    internal const string OneWay="Going back later may need a new account";
    // With both sign-ins, Entra asks for the password. Tried in a real tenant on 28 December 2026.
    internal const string Asked="Entra already asks for a password";
    internal const string HadBoth="Only the email code was removed";
    internal const string Replaced="Replaced by another account";
    internal const string Filled="contact email added",Unfilled="contact email still empty, add it in Entra";
    internal const string Refused="Entra needs a new account for this person";
    internal Action<Result>? Saved {get;init;}

    // What the check says about one person, before anything changes.
    internal static (string Tag,string Detail) Outlook(JsonElement user,Goal goal)=>!Graph.KeepsId(user,goal)?(Fresh,"New ID • original disabled • groups after MFA"):
        goal==Goal.ToPassword?(Keeps,Graph.HasBoth(user)?Asked+" • removes the code":"Sets a new password with Forgot password"):
        !Graph.MadeLocal(user)?(Keeps,OneWay):(Keeps,Graph.HasBoth(user)?Asked+" • can switch back":"Can switch back later with the same ID");

    // Back is for people who were just converted here, so Entra is asked even if the account doesn't look like it.
    internal Task<Outcome> Run(Result[] rows,Action<int,int> progress,CancellationToken ct,int most=int.MaxValue,bool back=false)=>
        Crowd.Run(graph,rows,r=>r.Status==(back?Done:Keeps),r=>Process(r,back,ct),progress,ct,r=>r.Status is "Failed" or "Deferred" or "Unknown",null,Saved,most);

    async Task<(Result,TimeSpan?)> Process(Result row,bool back,CancellationToken ct)
    {
        var p=row.Person;
        Guid id=p.SourceObjectId!.Value;
        bool sending=false,preparing=false,left=false;
        try
        {
            var user=await graph.Profile(id,Graph.SourceFields,ct);
            string? issue=Graph.SourceIssue(user,p,goal,graph.Tenant.Issuer,back);
            // Entra can show the old sign-in for a few seconds after a change.
            for(int wait=1;back && issue!=null && wait<=4;wait*=2)
            {
                await graph.Pause(TimeSpan.FromSeconds(wait),ct);
                user=await graph.Profile(id,Graph.SourceFields,ct);
                issue=Graph.SourceIssue(user,p,goal,graph.Tenant.Issuer,back);
            }
            if(issue!=null)return(new(p,"Blocked",issue,id),null);
            if(!back && !Graph.KeepsId(user,goal))return(new(p,Fresh,"New ID • original disabled • groups after MFA",id),null);
            ct.ThrowIfCancellationRequested();
            if(goal==Goal.ToOtp)
            {
                sending=true;
                await graph.UseCode(id,p.Email,ct);
                return(new(p,Done,"Signs in with an email code"+await Contact(user,id,p.Email,back),id),null);
            }
            // First, because the person needs it to choose a password. If it fails, the sign-in hasn't changed.
            preparing=true;
            var reset=await graph.PrepareReset(id,p.Email,ct);
            preparing=false;
            sending=true;
            try{await graph.UsePassword(id,p.Email,ct);}
            catch(Exception e) when(reset==ResetEmail.Added && (e is NotSentException || e is GraphError{Status:>=400 and <500 and not 408}))
            {
                left=!await graph.RemoveReset(id);
                throw;
            }
            string note=!await graph.SignOut(id)?"Sign this person out in Entra":Graph.HasBoth(user)?HadBoth:"Sets a password with Forgot password";
            return(new(p,Done,note+await Contact(user,id,p.Email,back)+(reset==ResetEmail.Other?" • keeps another reset email":""),id),null);
        }
        catch(NotSentException){return(row,null);}
        // Entra says this account can't have a password sign-in. It stays as it was.
        catch(GraphError e) when(sending && goal==Goal.ToPassword && e.Status==400){return(new(p,Fresh,Refused+(left?" • check the reset email":""),id),null);}
        catch(GraphError e) when(preparing && e.Status is >=400 and <500 and not (408 or 429))
            {return(new(p,"Failed",$"HTTP {e.Status} - "+(e.Status is 401 or 403?"Check permissions and your role":"The reset email was refused, nothing was changed"),id),null);}
        catch(GraphError e) when(e.Status==404 && !sending){return(new(p,"Blocked","Nobody has this ID",id),null);}
        catch(GraphError e) when(e.Status==429 || !sending && e.Status is 408 or >=500){return(new(p,"Deferred",$"HTTP {e.Status} - check again",id),e.Wait??TimeSpan.Zero);}
        catch(GraphError e) when(e.Status is >=400 and <500 and not 408){return(new(p,"Failed",$"HTTP {e.Status} - "+(e.Status is 401 or 403?"Check permissions and your role":"Entra refused the change"),id),null);}
        catch(Exception e)
        {
            if(sending)return(new(p,"Unknown","Entra didn’t answer. Check again",id),null);
            if(ct.IsCancellationRequested)return(row,null);
            return e is HttpRequestException or OperationCanceledException?(new(p,"Deferred","Network error - check again",id),TimeSpan.Zero):(new(p,"Failed","This account couldn’t be read",id),null);
        }
    }

    // Last, because the new sign-in counts even if Entra refuses this. Another address than the sign-in never gets this far.
    async Task<string> Contact(JsonElement user,Guid id,string email,bool back)=>back || !Graph.NoContact(user)?"":await graph.FillContact(id,email)?" • "+Filled:" • "+Unfilled;
}

// Other is an address the person already had. It may be their own choice, so it stays.
internal enum ResetEmail {Same,Added,Other}

public sealed partial class Graph
{
    internal static bool MadeLocal(JsonElement user)=>Property(user,"creationType")=="LocalAccount";
    static bool IsCode(JsonElement way)=>Property(way,"signInType")=="federated" && SameText(Property(way,"issuer"),"mail");
    static bool IsEmail(JsonElement way)=>Property(way,"signInType")=="emailAddress";
    internal static bool HasBoth(JsonElement user)=>user.GetProperty("identities").EnumerateArray().ToArray() is var ways && ways.Any(IsCode) && ways.Any(IsEmail);

    internal static bool NoContact(JsonElement user)=>string.IsNullOrEmpty(Property(user,"mail"));

    // A conversion moved the sign-in of this account to an address with its own ID, which can't receive mail.
    // This app, its script and Account Portal all use the same one.
    internal static string SetAsideAddress(Guid id)=>id+"@archived.invalid";
    internal static bool IsReplaced(JsonElement user)=>IsReplaced(user.GetProperty("id").GetGuid(),user.GetProperty("identities").EnumerateArray().Select(i=>(Property(i,"signInType")??"",Property(i,"issuerAssignedId")??"")));
    // Someone who has another way to sign in can still use the account. The principal name isn't one for customers.
    internal static bool IsReplaced(Guid id,IEnumerable<(string Type,string Value)> ways)=>
        ways.Where(w=>!SameText(w.Type,"userPrincipalName")).ToArray() is {Length:>0} others && others.All(w=>SameText(w.Value,SetAsideAddress(id)));
    internal async Task<bool> IsReplaced(Guid id,CancellationToken ct)
    {
        try{return IsReplaced(await Profile(id,["identities"],ct));}
        catch(GraphError e) when(e.Status==404){return false;}
    }

    // The account that signs in with the address this one still holds. Null when that isn't exactly one other account.
    internal async Task<Guid?> ReplacedBy(Guid id,string address,CancellationToken ct)
    {
        try{return await FindEmail(address,ct) is {} other && other!=id?other:null;}
        catch(GraphError){return null;}
    }

    // The access to sign-ins doesn't cover the contact email. It is asked for only when someone needs one.
    internal async Task SwitchingAccess(Goal goal,bool contact,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All","User.ManageIdentities.All",..contact && !Known("User.ReadWrite.All")?new[]{"User.ReadUpdate.All"}:[],..goal==Goal.ToPassword?new[]{"User.RevokeSessions.All","UserAuthenticationMethod.ReadWrite.All"}:[]],ct);
        await VerifyTenant(ct);
    }

    // Replaces the password sign-in with a code to the same address. Entra remembers that the account was made with a password.
    internal Task UseCode(Guid id,string email,CancellationToken ct)=>SetWays(id,ways=>ways.Any(IsCode) && !ways.Any(IsEmail)?null:
        [..ways.Where(w=>!IsEmail(w) && !IsCode(w)).Cast<object>(),new{signInType="federated",issuer="mail",issuerAssignedId=email}],ct);

    internal Task UsePassword(Guid id,string email,CancellationToken ct)=>SetWays(id,ways=>ways.Any(IsEmail) && !ways.Any(IsCode)?null:
        [..ways.Where(w=>!IsCode(w) && !IsEmail(w)).Cast<object>(),new{signInType="emailAddress",issuer=Tenant.Issuer,issuerAssignedId=email}],ct);

    // Forgot password sends its code to this address.
    internal async Task<ResetEmail> PrepareReset(Guid id,string email,CancellationToken ct)
    {
        string path=$"users/{id}/authentication/emailMethods";
        bool added=false;
        string[] now=[];
        await Steady(async()=>{
            now=[..(await Send(path,ct)).GetProperty("value").EnumerateArray().Select(m=>Property(m,"emailAddress")??"")];
            if(now.Length>0)return;
            // Remembered before it is sent, because the answer can get lost.
            added=true;
            await Send(path,ct,new{emailAddress=email});
        },ct);
        return now.Length>0 && !SameText(now[0],email)?ResetEmail.Other:added?ResetEmail.Added:ResetEmail.Same;
    }

    // Only for one that was just added, when the sign-in didn't change after all.
    internal async Task<bool> RemoveReset(Guid id)
    {
        try{await Send($"users/{id}/authentication/emailMethods/{ResetMethod}",CancellationToken.None,method:HttpMethod.Delete);return true;}
        catch(GraphError e) when(e.Status==404){return true;}
        catch(Exception e) when(e is GraphError or HttpRequestException or OperationCanceledException or JsonException){return false;}
    }

    // The sign-in has changed by now, so stopping would leave the person half done.
    internal async Task<bool> SignOut(Guid id)
    {
        try{await Steady(()=>Send($"users/{id}/revokeSignInSessions",CancellationToken.None,new{},HttpMethod.Post),CancellationToken.None);return true;}
        catch(Exception e) when(e is GraphError or HttpRequestException or OperationCanceledException or JsonException){return false;}
    }
    // The sign-in has changed by now, so stopping doesn't end this either. Entra refuses an address that another account still holds.
    internal async Task<bool> FillContact(Guid id,string email)
    {
        try{await Steady(()=>Patch(id,new(){["mail"]=email},CancellationToken.None),CancellationToken.None);return true;}
        catch(Exception e) when(e is GraphError or NotSentException or HttpRequestException or OperationCanceledException or JsonException){return false;}
    }
    // The same for every account in every tenant.
    const string ResetMethod="3ddfcfc8-9383-446f-83cc-3ab9be4be18f";

    // Reads the sign-ins, changes them and looks again when the answer gets lost. The same change twice gives the same result.
    async Task SetWays(Guid id,Func<JsonElement[],object[]?> change,CancellationToken ct)
    {
        bool unclear=false;
        try
        {
            await Steady(async()=>{
                var user=await Profile(id,["identities"],ct);
                if(change(user.GetProperty("identities").EnumerateArray().ToArray()) is not {} ways)return;
                try{await Patch(id,new(){["identities"]=ways},ct);}
                catch(NotSentException){throw;}
                // Entra wouldn't refuse a change that it already made.
                catch(GraphError e) when(e.Status==400){unclear=false;throw;}
                catch(Exception e) when(e is not GraphError{Status:>=400 and <500 and not 408}){unclear=true;throw;}
            },ct);
        }
        // A later refusal, such as a sign-in that ended, says nothing about a change that was sent before it.
        catch(Exception e) when(unclear && e is NotSentException or GraphError){throw new HttpRequestException("The answer to a change was lost.",e);}
    }

    // An account that was just made isn't known to every Entra server yet.
    async Task Steady(Func<Task> step,CancellationToken ct)
    {
        for(int wait=1;;wait*=2)
        {
            try{await step();return;}
            catch(NotSentException){throw;}
            catch(GraphError e) when(wait<=16 && e.Status==429){if(e.Wait is {TotalSeconds:>0} asked)await Pause(asked,ct);}
            catch(GraphError e) when(wait<=16 && e.Status is 404 or 408 or 409 or >=500){}
            catch(Exception e) when(wait<=16 && !ct.IsCancellationRequested && e is HttpRequestException or OperationCanceledException or JsonException){}
            await Pause(TimeSpan.FromSeconds(wait),ct);
        }
    }
}
