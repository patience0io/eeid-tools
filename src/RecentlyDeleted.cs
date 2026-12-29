using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

internal enum DeletedKind { None, Users, Groups, Apps }

// Something Entra still keeps. An app and its enterprise app are one line.
internal sealed class DeletedItem(DeletedKind kind,string id,string name,string detail,DateTimeOffset when)
{
    internal const int Kept=30;
    internal DeletedKind Kind=>kind;
    internal string Id=>id;
    internal string Name=>name;
    internal string Detail=>detail;
    internal DateTimeOffset When=>when;
    // For an app: its client ID, and the enterprise app that was deleted with it.
    internal string Client {get;init;}="";
    internal string Service {get;set;}="";
    // The app itself is still there. Only its enterprise app was deleted.
    internal bool OnlyService {get;init;}
    // A conversion replaced this account. Account Portal deletes it for a moment, to free the address.
    internal bool SetAside {get;init;}
    internal bool Chosen {get;set;}
    internal string Result {get;set;}="";
    internal string Problem {get;set;}="";
    // Things to look at afterwards.
    internal string Follow {get;set;}="";
    internal int DaysLeft(DateTimeOffset now)=>Math.Max(0,(int)Math.Ceiling((when.AddDays(Kept)-now).TotalDays));
    internal bool Matches(string text)=>text=="" || $"{name} {detail} {id} {Client}".Contains(text,StringComparison.OrdinalIgnoreCase);
}

public sealed partial class Graph
{
    const string Bin="directory/deletedItems/";

    internal static (string[] Read,string[] Write) DeletedScopes(DeletedKind kind)=>kind switch
    {
        DeletedKind.Users=>(["User.Read.All"],["User.DeleteRestore.All"]),
        DeletedKind.Groups=>(["Group.Read.All"],["Group.ReadWrite.All"]),
        DeletedKind.Apps=>(["Application.Read.All","EventListener.Read.All"],["Application.ReadWrite.All"]),
        _=>([],[])
    };

    // More than this is easier to search in Entra.
    internal const int DeletedLimit=5000;

    internal async Task<List<DeletedItem>> ReadDeleted(DeletedKind kind,CancellationToken ct,Action<int>? progress=null)
    {
        static string Text(JsonElement item,string name)=>item.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.String?value.GetString()!:"";
        static DateTimeOffset When(JsonElement item)=>item.TryGetProperty("deletedDateTime",out var at) && at.ValueKind==JsonValueKind.String && at.TryGetDateTimeOffset(out var time)?time:DateTimeOffset.UtcNow;
        List<DeletedItem> found=[];
        async Task Read(string type,string fields,Action<JsonElement> add)
        {
            int count=0;
            await foreach(var item in Pages($"{Bin}microsoft.graph.{type}?$select=id,displayName,deletedDateTime,{fields}&$top=999",ct))
            {
                add(item);
                if(++count%500==0)progress?.Invoke(count);
                if(count>=DeletedLimit)break;
            }
        }
        if(kind==DeletedKind.Users)await Read("user","mail,userPrincipalName,identities",item=>
        {
            if(WasSetAside(item))
            {
                string own=Text(item,"id");
                found.Add(new(kind,own,Text(item,"displayName") is {Length:>0} called?called:own,$"Replaced  ·  deleted {When(item).ToLocalTime():g}",When(item)){SetAside=true});
                return;
            }
            // The address people sign in with says more than the long sign-in name.
            string email=item.TryGetProperty("identities",out var ids) && ids.ValueKind==JsonValueKind.Array?
                ids.EnumerateArray().Where(i=>Text(i,"signInType") is "emailAddress" or "federated").Select(i=>Text(i,"issuerAssignedId")).FirstOrDefault(v=>v.Contains('@'))??"":"";
            string shown=email!=""?email:Text(item,"mail") is {Length:>0} mail?mail:Text(item,"userPrincipalName");
            found.Add(new(kind,Text(item,"id"),Text(item,"displayName") is {Length:>0} name?name:shown,shown,When(item)));
        });
        if(kind==DeletedKind.Groups)await Read("group","description,groupTypes",item=>
            found.Add(new(kind,Text(item,"id"),Text(item,"displayName"),SmartNote(Text(item,"description")),When(item))));
        if(kind==DeletedKind.Apps)
        {
            await Read("application","appId",item=>found.Add(new(kind,Text(item,"id"),Text(item,"displayName"),"Client ID "+Text(item,"appId"),When(item)){Client=Text(item,"appId")}));
            var byClient=found.GroupBy(f=>f.Client).ToDictionary(g=>g.Key,g=>g.First());
            await Read("servicePrincipal","appId,servicePrincipalType",item=>
            {
                string client=Text(item,"appId");
                if(byClient.TryGetValue(client,out var app)){if(app.Service=="")app.Service=Text(item,"id");}
                else if(Text(item,"servicePrincipalType") is "" or "Application")
                    found.Add(new(kind,Text(item,"id"),Text(item,"displayName"),"Only the enterprise app  ·  Client ID "+client,When(item)){Client=client,OnlyService=true});
            });
        }
        return [..found.OrderByDescending(f=>f.When)];
    }

    // Its only way to sign in is the address with its own ID. Entra changes the principal name of a deleted account, so that doesn't count.
    static bool WasSetAside(JsonElement user)=>user.TryGetProperty("identities",out var ways) && ways.ValueKind==JsonValueKind.Array && IsReplaced(user);

    // A rule in the description means the group belongs to a smart group job.
    static string SmartNote(string description)=>description.TrimStart().StartsWith('{')?"Smart group":description;

    // One after another, so Stop never leaves an app without its enterprise app.
    internal async Task RestoreDeleted(DeletedItem[] items,CancellationToken ct,Action<int,int>? progress=null)
    {
        var kind=items[0].Kind;
        if(items.Any(i=>i.Kind!=kind))throw new InvalidDataException("Bring back one kind at a time.");
        var (read,write)=DeletedScopes(kind);
        if(authorize!=null)await authorize(["Organization.Read.All",..read,..write],ct);
        await VerifyTenant(ct);
        for(int at=0;at<items.Length;at++)
        {
            if(ct.IsCancellationRequested)break;
            progress?.Invoke(at+1,items.Length);
            var item=items[at];
            item.Problem=item.Follow="";
            try
            {
                await Restore(item.Id,item.SetAside);
                item.Result="Back";
                if(item.SetAside)item.Follow="Back, but nobody can sign in to it";
            }
            catch(GraphError e)
            {
                item.Result="Not restored";
                item.Problem=item.SetAside && e.Status==404?"It may be back already. Look in Find users":
                    item.SetAside && e.Status is 400 or 409?"Entra didn’t accept it. Wait a few minutes and try again. "+e.Reason.TrimStart(' ','·')+$" ({e.Status})":
                    e.Status==404?"Entra doesn’t keep it any more.":kind==DeletedKind.Users && e.Status is 400 or 409?"Another account may use the same email address or username now. "+e.Reason.TrimStart(' ','·')+$" ({e.Status})":
                    e.Status==403?"Your role can’t bring this back. Groups and people with an admin role need a higher role.":e.Reason.TrimStart(' ','·')+$" ({e.Status})";
                if(e.Status==401)break;
                continue;
            }
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException){item.Result="Unknown";item.Problem="Entra didn’t answer. Check it in Entra before you try again.";break;}
            if(item.Service!="")
                try{await Restore(item.Service);}
                // Entra may have brought it back together with the app.
                catch(GraphError e) when(e.Status is 400 or 404 or 409){}
                catch(Exception e) when(e is GraphError or HttpRequestException or TaskCanceledException){item.Result="Partly";item.Problem="The app is back, but not its enterprise app. Try again, or restore it in Entra.";}
        }
        if(kind==DeletedKind.Apps)await CheckRestoredApps([..items.Where(i=>i.Result is "Back" or "Partly")]);
    }

    // The real address can still be in proxyAddresses of an account that was set aside, while the new account uses it. Then Entra
    // may drop it from the one that comes back. Nobody else loses an address that way.
    Task<JsonElement> Restore(string id,bool setAside=false)=>Send(Bin+Uri.EscapeDataString(id)+"/restore",CancellationToken.None,setAside?new(){["autoReconcileProxyConflict"]=true}:new Dictionary<string,object>());

    // Without a flow nobody can sign in, so that is said right away.
    async Task CheckRestoredApps(DeletedItem[] apps)
    {
        if(apps.Length==0)return;
        try
        {
            var linked=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach(var flow in await CustomerFlows(CancellationToken.None))
                await foreach(var app in Pages(LinksOf(flow.Id),CancellationToken.None))linked[app.GetProperty("appId").GetString()??""]=flow.Name;
            foreach(var app in apps)app.Follow=linked.TryGetValue(app.Client,out var name)?"In the user flow "+name:"Not in a user flow, so customers can’t sign in. Add one on the app’s page, or import a backup.";
        }
        catch(Exception e) when(e is GraphError or HttpRequestException or TaskCanceledException or InvalidDataException or JsonException or KeyNotFoundException)
        {
            foreach(var app in apps)app.Follow="Check that the app is in a user flow.";
        }
    }

    // What an undo would make again although Entra still has it.
    internal async Task<List<DeletedItem>> StillKept(ConfigPlan plan,CancellationToken ct)
    {
        List<DeletedItem> kept=[];
        if(plan.Source.TenantId!=plan.Target.TenantId)return kept;
        foreach(var (kind,part) in new[]{(DeletedKind.Groups,"groups:"),(DeletedKind.Apps,"applications:")})
        {
            var wanted=plan.Rows.Where(r=>r.Operation?.Key?.StartsWith(part)==true).Select(r=>r.Operation!.Key![part.Length..]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // A flow or theme can need an app that the backup only names.
            if(kind==DeletedKind.Apps)wanted.UnionWith(plan.Rows.Select(r=>r.Operation?.Missing).OfType<string>());
            if(wanted.Count==0)continue;
            try{kept.AddRange((await ReadDeleted(kind,ct)).Where(d=>wanted.Contains(kind==DeletedKind.Apps?d.Client:d.Id) && !d.OnlyService));}
            // Without this answer the import can still make them again.
            catch(Exception e) when(e is GraphError or HttpRequestException or InvalidDataException){}
        }
        return kept;
    }
}
