using System.IO;
using System.Text.Json;

namespace Eeid;

internal enum ResetGoal { None, Everything, Setup, Customers }

// In the order they are deleted: links go before the things they point to.
internal enum ResetPart { Themes, Extensions, Flows, Providers, Branding, Customers, Policies, Groups, Apps, Attributes, Locations, Preview }

// Files are the images that go first when Entra doesn't take the step without that.
internal sealed record ResetStep(string Path,object? Body=null,bool Beta=false,string[]? Files=null);

// One thing in the tenant. It goes, it stays, or somebody has to say so.
internal sealed class ResetItem(ResetPart part,string id,string name,string detail="")
{
    internal ResetPart Part=>part;
    internal string Id=>id;
    internal string Name=>name;
    internal string Detail=>detail;
    internal string Key=>Of(part,id);
    internal static string Of(ResetPart part,string id)=>part+":"+id.ToLowerInvariant();
    // Why it is never deleted, whatever is ticked.
    internal string Stays {get;init;}="";
    // Why it only goes when somebody ticks it.
    internal string Unsure {get=>Stays==""?field:"";init;}="";
    internal ResetStep[] Steps {get;init;}=[];
    // It stays for as long as one of these stays.
    internal string[] UsedBy {get;init;}=[];
    internal bool Chosen {get;set;}
    // Gone, Failed or Unknown. Empty when it wasn't tried.
    internal string Result {get;set;}="";
    internal string Problem {get;set;}="";
}

internal sealed class ResetScan(ResetGoal goal)
{
    internal ResetGoal Goal=>goal;
    internal List<ResetItem> Items {get;}=[];
    // Parts that couldn't be read. Nothing in them is touched.
    internal Dictionary<ResetPart,string> Unread {get;}=[];
    internal int MicrosoftApps {get;set;}
    // Graph doesn't say whether the modernized UX preview is on.
    internal bool PreviewHidden {get;set;}

    internal static readonly (ResetPart Part,string Icon,string Title,string One,string Many,string[] Read,string[] Write)[] Parts=[
        (ResetPart.Customers,"\uE716","Customers","customer","customers",["User.Read.All","GroupMember.Read.All"],["User.DeleteRestore.All"]),
        (ResetPart.Apps,"\uE74C","Apps","app","apps",["Application.Read.All","IdentityUserFlow.Read.All"],["Application.ReadWrite.All"]),
        (ResetPart.Flows,"\uE8AB","User flows","user flow","user flows",["EventListener.Read.All"],["EventListener.ReadWrite.All"]),
        (ResetPart.Groups,"\uE902","Groups","group","groups",["GroupMember.Read.All"],["Group.ReadWrite.All"]),
        (ResetPart.Themes,"\uE790","Themes","theme","themes",["OrganizationalBranding.Read.All","EventListener.Read.All"],["OrganizationalBranding.ReadWrite.All","EventListener.ReadWrite.All"]),
        (ResetPart.Branding,"\uE91B","Company branding","branding design","branding designs",["Organization.Read.All"],["OrganizationalBranding.ReadWrite.All"]),
        (ResetPart.Providers,"\uE77B","Identity providers","provider","providers",["IdentityProvider.Read.All"],["IdentityProvider.ReadWrite.All"]),
        (ResetPart.Attributes,"\uE8EC","Custom attributes","attribute","attributes",["IdentityUserFlow.Read.All"],["IdentityUserFlow.ReadWrite.All"]),
        (ResetPart.Extensions,"\uE968","Custom extensions","extension","extensions",["CustomAuthenticationExtension.Read.All","EventListener.Read.All"],["CustomAuthenticationExtension.ReadWrite.All","EventListener.ReadWrite.All"]),
        (ResetPart.Policies,"\uE72E","MFA policies","policy","policies",["Policy.Read.All"],["Policy.ReadWrite.ConditionalAccess","Policy.ReadWrite.SecurityDefaults"]),
        (ResetPart.Locations,"\uE707","Named locations","location","locations",["Policy.Read.All"],["Policy.ReadWrite.ConditionalAccess"]),
        (ResetPart.Preview,"\uE8A1","Modernized UX preview","setting","settings",["Organization.Read.All"],Graph.ModernWrites)];
    internal static ResetPart[] In(ResetGoal goal)=>[..Parts.Select(p=>p.Part).Where(p=>goal==ResetGoal.Everything || goal==ResetGoal.Setup && p!=ResetPart.Customers || goal==ResetGoal.Customers && p==ResetPart.Customers)];
    // Security defaults come on by themselves when the MFA policies go, so that administrators still need MFA.
    internal const string Defaults="defaults";

    internal IEnumerable<ResetItem> Of(ResetPart part)=>Items.Where(i=>i.Part==part);
    // Everything somebody can decide about.
    internal IEnumerable<ResetItem> Open=>Items.Where(i=>i.Stays=="");
    internal ResetItem[] Going=>[..Items.Where(Goes).OrderBy(i=>i.Part)];
    internal bool Goes(ResetItem item)=>item is {Stays:"",Chosen:true} && Keeper(item)=="";

    // What keeps it here: something that stays and uses it. Deleting a provider would break a flow that stays.
    internal string Keeper(ResetItem item)
    {
        if(item.Part is ResetPart.Providers or ResetPart.Attributes && Unread.ContainsKey(ResetPart.Flows))return "the user flows, which couldn’t be read";
        if(item.Part is ResetPart.Groups or ResetPart.Locations && Unread.ContainsKey(ResetPart.Policies))return "the MFA policies, which couldn’t be read";
        return item.UsedBy.Select(key=>Items.FirstOrDefault(i=>i.Key==key)).FirstOrDefault(user=>user!=null && !Goes(user))?.Name??"";
    }

    internal string[] ReadScopes=>[..In(goal).SelectMany(p=>Parts.Single(x=>x.Part==p).Read).Distinct()];
    internal static string[] ReadsOf(ResetGoal goal)=>new ResetScan(goal).ReadScopes;
    internal static string[] WritesOf(ResetGoal goal)=>[..In(goal).SelectMany(p=>Parts.Single(x=>x.Part==p).Write).Distinct()];
    internal string[] WriteScopes=>[..Going.Select(i=>i.Part).Distinct().SelectMany(p=>Parts.Single(x=>x.Part==p).Write).Distinct()];

    // Takes over the ticks from an earlier look. Says what is different, because that was never agreed to.
    internal string[] Take(ResetScan before)
    {
        var old=before.Items.ToDictionary(i=>i.Key);
        List<string> news=[];
        foreach(var item in Items)
        {
            if(!old.TryGetValue(item.Key,out var was))
            {
                if(item.Stays=="" && item.Unsure=="")news.Add(item.Name);
                continue;
            }
            if(item.Stays=="" && was.Stays=="")
            {
                // Without the permission Graph doesn't say that the preview is off now, so it would come back as something to do.
                item.Chosen=was.Chosen && !(item is {Part:ResetPart.Preview,Unsure:not ""} && was.Result=="Gone");
                // The tick for the preview brings the permission that shows it. That isn't a change in the tenant.
                if(was.Chosen && item.Part!=ResetPart.Preview && (item.Unsure!=was.Unsure || item.Name!=was.Name))news.Add(item.Name);
            }
            else if(item.Stays!=was.Stays)news.Add(item.Name);
        }
        // Something kept it here before, and nothing does now. It was shown as staying.
        news.AddRange(Items.Where(i=>Goes(i) && old.TryGetValue(i.Key,out var was) && !before.Goes(was)).Select(i=>i.Name));
        news.AddRange(Unread.Keys.Except(before.Unread.Keys).Concat(before.Unread.Keys.Except(Unread.Keys)).Select(p=>Parts.Single(x=>x.Part==p).Title));
        return [..news.Distinct()];
    }
}

// Which objects were deleted, by ID. No names, so it can be kept.
internal sealed class ResetJournal(string path)
{
    internal string Path=>path;
    internal void Add(Guid tenant,IEnumerable<ResetItem> items)
    {
        var text=string.Concat(items.Select(i=>JsonSerializer.Serialize(new{time=DateTimeOffset.UtcNow,tenant,part=i.Part.ToString(),id=i.Id,result=i.Result})+"\n"));
        if(text=="")return;
        using var file=new FileStream(path,FileMode.Append,FileAccess.Write,FileShare.Read);
        file.Write(System.Text.Encoding.UTF8.GetBytes(text));
        file.Flush(true);
    }
}
