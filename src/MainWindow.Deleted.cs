using System.Windows;
using System.Windows.Controls;

namespace Eeid;

// Bring back people, groups and apps that Entra still keeps. The same pages work alone and inside Backup & restore.
public partial class MainWindow
{
    sealed class DeletedPlan
    {
        internal DeletedKind Kind;
        internal List<DeletedItem>? Items;
        internal string Text="",Issue="";
        internal bool Done;
        internal DeletedItem[] Chosen=>[..(Items??[]).Where(i=>i.Chosen)];
        internal void Forget(){Items=null;Done=false;Text=Issue="";}
    }

    DeletedPlan gone=new();

    void RestoreUsers(object sender,RoutedEventArgs e)=>StartDeleted(DeletedKind.Users);
    void RestoreGroups(object sender,RoutedEventArgs e)=>StartDeleted(DeletedKind.Groups);
    void RestoreApps(object sender,RoutedEventArgs e)=>StartDeleted(DeletedKind.Apps);

    internal void StartDeleted(DeletedKind kind)
    {
        gone=new(){Kind=kind};
        OpenGuide(new(kind==DeletedKind.Users?"Users":kind==DeletedKind.Groups?"Groups":"Apps","Recently deleted",DeletedScreens(()=>true,false)){Need=DeletedNeed,Closed=()=>gone=new(),
            TenantChanged=_=>{gone.Forget();guide!.Current=guide.Included[0];}});
    }

    GuideScreen[] DeletedScreens(Func<bool> included,bool ask=true)=>[
        new("What","What was deleted?","",body=>{
            void Pick(DeletedKind kind){if(gone.Kind==kind)return;gone.Kind=kind;gone.Forget();UpdateAccess();}
            Choice(body,"\uE77B","People","They come back with the same sign-in, groups and app roles.",gone.Kind==DeletedKind.Users,()=>Pick(DeletedKind.Users));
            Choice(body,"\uE902","Groups","Security groups come back with their members and app assignments.",gone.Kind==DeletedKind.Groups,()=>Pick(DeletedKind.Groups));
            Choice(body,"\uE74C","Apps","An app comes back with the same client ID, secrets and certificates.",gone.Kind==DeletedKind.Apps,()=>Pick(DeletedKind.Apps));
            Rich(body,"Deleted MFA policies and named locations are kept too, but Microsoft doesn’t let apps bring them back. [Open Entra](https://entra.microsoft.com/#view/Microsoft_AAD_ConditionalAccess/ConditionalAccessBlade/~/DeletedPolicies)",true,12);
        }){Included=()=>ask && included(),Needs=()=>gone.Kind==DeletedKind.None?"Choose an option":null},
        new("Choose","Which ones do you want back?","Entra removes them for good 30 days after they were deleted.",DrawDeleted)
            {Included=included,Enter=()=>{if(gone.Items==null)_=ReadDeletedItems();},Needs=()=>graph==null?"Connect a tenant to continue":gone.Items==null?"":gone.Chosen.Length==0?"Choose at least one":null,
             Move=()=>gone.Chosen is {Length:>0} chosen?new(Counted("Bring back",chosen.Length,DeletedWord,DeletedWords),()=>_=RestoreChosen()):new("Bring back")},
        new("Result","","",DrawRestored){Included=included,Title=()=>gone.Chosen.All(i=>i.Result=="Back")?Counted("",gone.Chosen.Length,DeletedWord,DeletedWords).Trim()+(gone.Chosen.Length==1?" is back":" are back"):"Not everything came back",Next="Finish",Needs=()=>gone.Done?null:"Bring something back first"}];

    string DeletedWord=>gone.Kind switch{DeletedKind.Users=>"person",DeletedKind.Groups=>"group",_=>"app"};
    string DeletedWords=>gone.Kind switch{DeletedKind.Users=>"people",DeletedKind.Groups=>"groups",_=>"apps"};

    AccessNeed? DeletedNeed()
    {
        if(gone.Kind==DeletedKind.None)return null;
        var (read,write)=Graph.DeletedScopes(gone.Kind);
        return new("Bring back "+DeletedWords,read,write);
    }

    internal async Task ReadDeletedItems()
    {
        if(graph is not {} directory || running!=null || gone.Kind==DeletedKind.None)return;
        var plan=gone;
        plan.Forget();
        await Busy(log:"Looking for deleted items",message:$"Looking for deleted {DeletedWords}…",action:async ct=>{
            var found=await directory.ReadDeleted(plan.Kind,ct,n=>Status.Text=$"Found {n:N0} so far…");
            ct.ThrowIfCancellationRequested();
            plan.Items=found;
            Status.Text="";
        });
        if(gone!=plan || guide==null)return;
        if(plan.Items==null)plan.Issue=Status.Text==""?"The list couldn’t be read.":Status.Text;
        DrawScreen();
    }

    // Public names, so the table can show them.
    sealed class DeletedLine(DeletedItem item)
    {
        internal DeletedItem Item=>item;
        public string Name=>item.Name;
        public string Detail=>item.Detail;
        public bool Chosen=>item.Chosen;
        public bool Shown=>true;
        public string Left=>item.DaysLeft(DateTimeOffset.UtcNow) switch{0=>"Last day",1=>"1 day left",var days=>days+" days left"};
        public string Tone=>item.DaysLeft(DateTimeOffset.UtcNow)<=5?"Warn":"Plain";
    }

    void DrawDeleted(StackPanel body)
    {
        if(gone.Issue!=""){Tip(body,gone.Issue,true);Action(Actions(body,12),"Try again",()=>_=ReadDeletedItems());return;}
        if(gone.Items is not {} items)return;
        if(items.Count==0)
        {
            Tip(body,$"No {DeletedWords} were deleted in the last 30 days.");
            if(gone.Kind==DeletedKind.Users)Words(body,"Someone who was removed for good can only be made again. Import a file with customers if you have one.",top:12);
            return;
        }
        var table=GuideTable("Deleted "+DeletedWords,Lines(),("Name",nameof(DeletedLine.Name),1.2),(gone.Kind==DeletedKind.Users?"Signs in with":"About",nameof(DeletedLine.Detail),1.6),("Kept for",nameof(DeletedLine.Left),.7));
        DeletedLine[] Lines()=>[..items.Where(i=>i.Matches(gone.Text)).Select(i=>new DeletedLine(i))];
        void Tick(DeletedItem item,bool on){item.Chosen=on;CheckScreen();}
        table.Columns.Insert(0,PickColumn("Choose",nameof(DeletedLine.Chosen),nameof(DeletedLine.Shown),nameof(DeletedLine.Name),(line,on)=>Tick(((DeletedLine)line).Item,on)));
        table.MaxHeight=420;
        var search=Input("Search deleted "+DeletedWords,gone.Text,text=>{gone.Text=text;table.ItemsSource=Lines();});
        if(items.Count>8)
        {
            Words(body,"Search",muted:false).FontWeight=FontWeights.SemiBold;
            body.Children.Add(search);
        }
        if(items.Where(i=>i.SetAside).ToArray() is {Length:>0} aside)
        {
            bool one=aside.Length==1;
            Tip(body,$"A conversion may be under way for {(one?aside[0].Name:$"the {aside.Length:N0} accounts marked Replaced")}. Account Portal deletes an old account for a moment, and normally restores it by itself. "+
                $"Don’t delete {(one?"it":"them")} permanently. Wait at least 30 minutes after {(one?"it was":"they were")} deleted before you bring {(one?"it":"them")} back here.",true);
            table.Margin=new Thickness(0,12,0,0);
        }
        body.Children.Add(table);
        if(items.Count>=Graph.DeletedLimit)Words(body,$"The first {Graph.DeletedLimit:N0} are listed. Look for others in Entra.",top:8);
        if(gone.Kind==DeletedKind.Users)Words(body,"Someone can’t come back while another account uses the same email address or username.",top:10);
    }

    internal void TickDeleted(string name){gone.Items!.First(i=>i.Name==name).Chosen=true;DrawScreen();}

    internal async Task RestoreChosen()
    {
        if(graph is not {} directory || running!=null || gone.Chosen is not {Length:>0} chosen)return;
        var plan=gone;
        // One by hand is a clear choice. A longer list needs the tenant's name.
        if(chosen.Length>1 && !Confirm(directory.Tenant,Counted("Bring back",chosen.Length,DeletedWord,DeletedWords)+"?","Bring back",string.Join("\n",chosen.Take(12).Select(c=>c.Name))+(chosen.Length>12?$"\nand {chosen.Length-12:N0} more":"")))return;
        await Busy("Bringing them back…",async ct=>{
            refreshNeeded=true;
            await directory.RestoreDeleted(chosen,ct,(done,all)=>Count("Bringing them back",done,all));
        },KeepOpen);
        if(gone!=plan || guide==null)return;
        // What a stop left out isn't part of the result.
        foreach(var item in chosen.Where(i=>i.Result==""))item.Chosen=false;
        if(plan.Chosen.Length==0)return;
        plan.Done=true;
        Status.Text=plan.Chosen.All(i=>i.Result=="Back")?"Done.":"Not everything came back.";
        ShowScreen(guide.Included.Last(s=>s.Name=="Result"));
    }

    void DrawRestored(StackPanel body)
    {
        if(!gone.Done)return;
        var chosen=gone.Chosen;
        string Says(DeletedItem item)=>item.Problem!=""?item.Problem:item.Follow!=""?item.Follow:"Back";
        body.Children.Add(GuideTable("Result",chosen.OrderBy(i=>i.Result=="Back").Select(i=>new GroupLine(i.Name,i.Detail,Says(i),i.Result=="Back" && !i.Follow.StartsWith("Not ")?"Good":"Warn")).ToArray(),
            ("Name",nameof(GroupLine.Person),1),("About",nameof(GroupLine.Group),1.2),("Result",nameof(GroupLine.Outcome),1.6)));
        if(chosen.Any(i=>i.Result=="Back" && !i.SetAside))
            Tip(body,gone.Kind switch{DeletedKind.Users=>"It can take a few minutes before someone can sign in again.",DeletedKind.Groups=>"It can take a few minutes before apps see the members again.",_=>"Sign in once to check. The same client ID and secrets work again."});
        if(chosen.Any(i=>i.Result=="Back" && i.SetAside))
            Tip(body,"A replaced account has no working sign-in. If Account Portal was still converting this person, it does the rest by itself.");
        var actions=Actions(body,12);
        Action(actions,"Look for more",()=>{gone.Forget();ShowScreen(guide!.Included.Single(s=>s.Name=="Choose"));});
    }
}
