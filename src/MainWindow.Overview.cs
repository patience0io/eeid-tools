using System.Windows;
using System.Windows.Controls;

namespace Eeid;

public partial class MainWindow
{
    public sealed record AttentionItem(string Title,string Detail,string Action)
    {
        internal Action Open {get;init;}=()=>{};
    }

    internal sealed record Metric(string Label,string Count,string Tip,Button Page,string Filter)
    {
        public string Spoken=>Label+": "+Count;
    }

    void DrawOverview()
    {
        int domains=graph?.Domains.Length??0;
        DirectoryIssuer.Text=graph==null?"":graph.Tenant.Issuer+(domains>1?$"   ·   {domains} verified domains":"");
        DirectoryIssuer.ToolTip=domains>1?string.Join("\n",graph!.Domains):null;
        MoreCoverage.IsEnabled=inventory!=null && !refreshNeeded;
        SearchBox.IsEnabled=graph!=null;
        SearchHint.Text=graph==null?"Connect a tenant to search it":helpDesk?"Search people, groups and apps":"Search people, groups, apps and user flows";
        AskMore.Visibility=helpDesk && graph!=null?Visibility.Visible:Visibility.Collapsed;
        if(searched!="")DrawSearch();
        if(inventory is not {} data)
        {
            Attention.ItemsSource=null;
            Metrics.ItemsSource=helpDesk?new Metric[]{new("Users","—","Choose Refresh to count them",NavUsers,""),new("Groups","—","Choose Refresh to count them",NavGroups,""),new("Apps","—","Choose Refresh to count them",NavApplications,"")}:null;
            AllClear.Visibility=Visibility.Visible;
            AllClearIcon.Visibility=Visibility.Collapsed;
            Findings.Text="Choose Refresh to check this tenant. Checking only reads settings.";
            return;
        }
        var found=NeedsAttention(data);
        Attention.ItemsSource=found;
        AllClear.Visibility=found.Length==0?Visibility.Visible:Visibility.Collapsed;
        AllClearIcon.Visibility=Visibility.Visible;
        Findings.Text="Nothing needs attention. App credentials, user flows and branding were checked.";
        var apps=data.In(Graph.Apps).Where(i=>!i.SystemApp && (!helpDesk || !i.ToolApp && !i.DesktopClient)).ToArray();
        Metric Tile(string label,string area,Button page,string filter="",int? value=null)
        {
            string total=area is "Users" or "Groups"?data.In(area).FirstOrDefault()?.Fields.GetValueOrDefault("Total")??"—":
                (value??data.In(area).Count()).ToString("N0");
            var issue=data.Issues.GetValueOrDefault(area);
            if(helpDesk && NavOff(page))total="—";
            return new(label,issue==null?total:"—",issue??"Open "+label.ToLowerInvariant(),page,filter);
        }
        Metric[] tiles=[
            Tile("Users","Users",NavUsers),
            Tile("Groups","Groups",NavGroups),
            Tile("Apps",Graph.Apps,NavApplications,value:apps.Length),
            Tile("User flows",Graph.Flows,NavAuthentication,Graph.Flows),
            Tile("Identity providers",Graph.Providers,NavAuthentication,Graph.Providers),
            Tile("Branding",Graph.Branding,NavBranding,Graph.Branding)];
        Metrics.ItemsSource=helpDesk?tiles[..3]:tiles;
    }

    static bool NavOff(Button page)=>page.Visibility!=Visibility.Visible;

    internal AttentionItem[] NeedsAttention(Inventory data)
    {
        List<AttentionItem> found=[];
        void Add(string title,string detail,string action,Action open)=>found.Add(new(title,detail,action){Open=open});
        static string Few(string[] names)=>names.Length<=2?string.Join(" and ",names):$"{names[0]}, {names[1]} and {names.Length-2} more";
        var review=data.In(Graph.Apps).Where(i=>!i.SystemApp && i.Fields.ContainsKey("Credential review")).Select(i=>i.Name).ToArray();
        if(review.Length>0)Add(review.Length==1?"An app credential has expired or expires within 30 days":$"{review.Length} apps have credentials that expired or expire within 30 days",
            Few(review)+(review.Length==1?" stops":" stop")+" signing in when a credential expires.","Review apps",()=>ShowApps((AppFilters.Keys,AppFilters.Expired),(AppFilters.Keys,AppFilters.Expiring)));
        if(!data.Issues.ContainsKey(Graph.Flows))
        {
            if(!data.In(Graph.Flows).Any())Add("There is no user flow yet","Customers need one before they can sign up or sign in.","Create a user flow",
                ()=>{ShowPage(NavAuthentication,Graph.Flows);OpenFlowGallery(FlowGallery,new());});
            var unlinked=data.In(Graph.Flows).Where(i=>i.Fields.GetValueOrDefault("Applications")=="None listed").Select(i=>i.Name).ToArray();
            if(unlinked.Length>0)Add(unlinked.Length==1?"A user flow isn’t linked to an app":$"{unlinked.Length} user flows aren’t linked to an app",
                Few(unlinked)+(unlinked.Length==1?" has":" have")+" no app, so customers can’t reach "+(unlinked.Length==1?"it.":"them."),"Open user flows",()=>ShowPage(NavAuthentication,Graph.Flows));
        }
        if(data.In(Graph.EmailPolicy).FirstOrDefault() is {Kind:"disabled"})Add("Email one-time passcodes are turned off",
            "Customers can’t reset a forgotten password by email until this is on.","Open sign-in",()=>ShowPage(NavAuthentication,Graph.EmailPolicy));
        if(!data.Issues.ContainsKey(Graph.Branding) && !data.In(Graph.Branding).Any())Add("The sign-in page has no branding",
            "Customers see the default Microsoft page.","Open branding",()=>ShowPage(NavBranding));
        if(data.Issues.Count>0)Add("Some settings couldn’t be read",Few(data.Issues.Keys.ToArray())+". This usually means a permission is missing.","See details",ShowCoverage);
        return found.ToArray();
    }

    void OpenAttention(object sender,RoutedEventArgs e)
    {
        if(((Button)sender).DataContext is AttentionItem item)item.Open();
    }

    void OpenMetric(object sender,RoutedEventArgs e)
    {
        if(((Button)sender).DataContext is not Metric tile)return;
        if(NavOff(tile.Page))return;
        if(tile.Page==NavApplications)ShowApps();else ShowPage(tile.Page,tile.Filter);
    }

    void OpenQuickTask(object sender,RoutedEventArgs e)
    {
        if(sender==TaskFind){ShowPage(NavUsers);StartFind();find.One=true;ShowScreen(guide!.Included[1]);return;}
        if(sender==TaskAdd || sender==TaskRemove){ShowPage(NavGroups);StartMembers(sender==TaskAdd?Goal.AddMembers:Goal.RemoveMembers);return;}
        if(sender==TaskGroups){ShowPage(NavGroups);return;}
        if(sender==TaskBrand){ShowPage(NavBranding);OpenTemplates(TemplateGallery,e);return;}
        if(sender==TaskTest && helpDesk){TrySignIn();return;}
        if(sender==TaskTest)
        {
            ShowPage(NavAuthentication,Graph.Flows);
            Status.Text="Select a user flow, then choose Test user sign-in.";
            return;
        }
        ShowPage(NavUsers);
        if(sender==TaskCreate)Start(CreateUsers,e);
        else if(sender==TaskUpdate)StartUpdates(UpdateProfiles,e);
        else Start(OpenConversion,e);
    }

    void OpenMore(object sender,RoutedEventArgs e)
    {
        MoreActions.ContextMenu.PlacementTarget=MoreActions;
        MoreActions.ContextMenu.IsOpen=true;
    }

    void MoreChosen(object sender,RoutedEventArgs e)
    {
        if(sender==MoreSnapshots)Snapshots(sender,e);
        else if(sender==MoreDeleted)RestoreApps(sender,e);
        else if(sender==MoreScript)SaveScript(new Button{Tag=ScriptExport.For(Goal.TenantDetails)},e);
        else if(sender==MoreTenant)Details(sender,e);
        else if(sender==MoreModern)ShowModern(sender,e);
        else if(sender==MoreCompany)OpenEntra(OpenCompanyBrand,e);
        else if(sender==MoreCompanyHelp)LearnExperience(CompanyHelp,e);
        else ShowCoverage();
    }

    internal static string CoverageNote(Inventory data)=>data.Issues.Count==0?"Every section could be read.":
        "These sections could not be read. Counts show — for them.\n\n"+string.Join("\n\n",data.Issues.Select(i=>i.Key+"\n"+i.Value));

    void ShowCoverage()
    {
        if(inventory!=null)ShowNotice("What could be read",CoverageNote(inventory));
    }
}
