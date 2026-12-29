using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Eeid;

// One search box for people, groups, apps and user flows. What someone types isn't saved or logged.
public partial class MainWindow
{
    const int FirstFew=5;
    enum FindKind { Person, Group, App, Flow }
    sealed record FindAction(string Text,string Icon,Action Run);
    sealed record FindRow(FindKind Kind,string Id,string Name,string Detail,FindAction[] Actions,string? Why=null);
    sealed record FindPart(FindKind Kind,FindRow[] Rows,bool More=false,string? Problem=null);

    readonly DispatcherTimer searchPause=new(){Interval=TimeSpan.FromMilliseconds(350)};
    readonly HashSet<FindKind> searchAll=[];
    CancellationTokenSource? searchStop;
    (PersonMatch[] Found,bool More)? foundPeople;
    (GroupMatch[] Found,bool More)? foundGroups;
    string? peopleProblem,groupProblem;
    string searched="";
    // Something may have changed since these results were read.
    bool searchOld;
    internal bool Searching=>searchStop!=null;

    void SetupSearch()
    {
        searchPause.Tick+=(_,_)=>{searchPause.Stop();_=RunSearch();};
        SearchBox.TextChanged+=(_,_)=>{
            SearchHint.Visibility=SearchBox.Text==""?Visibility.Visible:Visibility.Collapsed;
            SearchClear.Visibility=SearchBox.Text==""?Visibility.Collapsed:Visibility.Visible;
            searchPause.Stop();
            searchStop?.Cancel();
            if(SearchBox.Text.Trim().Length<2)ForgetSearch();
            else searchPause.Start();
        };
        SearchBox.PreviewKeyDown+=(_,e)=>{
            if(e.Key==Key.Enter){e.Handled=true;searchPause.Stop();_=RunSearch();}
            else if(e.Key==Key.Escape && SearchBox.Text!=""){e.Handled=true;SearchBox.Clear();}
            else if(e.Key==Key.Down && SearchResults.Visibility==Visibility.Visible){e.Handled=true;SearchResults.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));}
        };
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.K || System.Windows.Input.Keyboard.Modifiers!=ModifierKeys.Control || !Shell.IsEnabled)return;
            e.Handled=true;
            OpenSearch();
        };
        Home.IsVisibleChanged+=(_,_)=>{if(Home.IsVisible)SearchAgain();};
    }

    internal void OpenSearch()
    {
        if(graph==null || running!=null)return;
        // A guide can hold answers that aren't saved.
        if(Home.Visibility!=Visibility.Visible){Status.Text="Close this page first. Then press Ctrl+K to search.";return;}
        ShowPage(NavOverview);
        Dashboard.ScrollToTop();
        SearchBox.Focus();
        SearchBox.SelectAll();
    }

    void ClearSearchBox(object sender,RoutedEventArgs e){SearchBox.Clear();SearchBox.Focus();}

    void ForgetSearch()
    {
        searchStop?.Cancel();
        searchStop=null;
        foundPeople=null;foundGroups=null;
        peopleProblem=groupProblem=null;
        searched="";
        searchOld=false;
        searchAll.Clear();
        DrawSearch();
    }

    void SearchAgain()
    {
        if(searchOld && searched!="" && running==null)_=RunSearch();
    }

    internal async Task RunSearch()
    {
        string text=SearchBox.Text.Trim();
        if(graph is not {} directory || text.Length<2)return;
        searchStop?.Cancel();
        var stop=searchStop=new CancellationTokenSource();
        if(text!=searched)searchAll.Clear();
        searched=text;
        searchOld=false;
        foundPeople=null;foundGroups=null;
        peopleProblem=groupProblem=null;
        DrawSearch();
        async Task Read(string scope,Func<Task> read,Action<string> problem)
        {
            string words="";
            try
            {
                if(directory.Missing([scope]).Length>0)words=$"This app registration doesn’t have the permission {scope}.";
                else await read();
            }
            catch(OperationCanceledException){return;}
            catch(GraphError e) when(e.Status is 401 or 403){words=$"Check {scope} and your directory role.";}
            catch(Microsoft.Identity.Client.MsalException){words=$"Check consent for {scope}.";}
            catch(Exception){words="Couldn’t be read. Try again.";}
            if(searchStop!=stop || graph!=directory)return;
            if(words!="")problem(words);
            DrawSearch();
        }
        await Task.WhenAll(
            Read("User.Read.All",async()=>{var found=await directory.QuickPeople(text,stop.Token);if(searchStop==stop)foundPeople=found;},words=>peopleProblem=words),
            Read("GroupMember.Read.All",async()=>{var found=await directory.QuickGroups(text,stop.Token);if(searchStop==stop)foundGroups=found;},words=>groupProblem=words));
        if(searchStop!=stop)return;
        searchStop=null;
        DrawSearch();
    }

    // ---- What each result can do ----

    void DrawSearch()
    {
        bool open=searched!="";
        SearchResults.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        OverviewRest.Visibility=open?Visibility.Collapsed:Visibility.Visible;
        SearchResults.Children.Clear();
        if(!open || graph==null)return;
        FindPart[] parts=[
            new(FindKind.Person,[..(foundPeople?.Found??[]).Select(PersonFound)],foundPeople?.More==true,peopleProblem),
            new(FindKind.Group,[..(foundGroups?.Found??[]).Select(GroupFound)],foundGroups?.More==true,groupProblem),
            ..LocalParts()];
        foreach(var part in parts.Where(p=>p.Rows.Length>0))DrawFound(part);
        if(Searching)SearchResults.Children.Add(new TextBlock{Text="Searching…",Foreground=Muted,Margin=new Thickness(4,4,0,10)});
        else if(parts.All(p=>p.Rows.Length==0))
        {
            Words(SearchResults,"Nothing found",muted:false).FontWeight=FontWeights.SemiBold;
            Words(SearchResults,"For a person who signs in with a password, enter the complete email address. A new account can take a minute to appear.",top:4);
        }
        foreach(var part in parts.Where(p=>p.Problem!=null))Tip(SearchResults,$"{KindLook(part.Kind).Plural} aren’t in these results. {part.Problem}",true);
    }

    // Apps and user flows were read with the inventory.
    FindPart[] LocalParts()
    {
        if(inventory is not {} data)return[new(FindKind.App,[],Problem:"Choose Refresh to read them.")];
        bool Match(InventoryItem item)=>item.Name.Contains(searched,StringComparison.OrdinalIgnoreCase) || item.Id.Equals(searched,StringComparison.OrdinalIgnoreCase);
        FindPart Part(FindKind kind,string area,IEnumerable<InventoryItem> items,Func<InventoryItem,FindRow> row)=>
            new(kind,[..items.Where(Match).OrderBy(i=>i.Name,StringComparer.CurrentCultureIgnoreCase).Select(row)],Problem:data.Issues.GetValueOrDefault(area));
        var apps=Part(FindKind.App,Graph.Apps,data.In(Graph.Apps).Where(i=>!i.SystemApp && (!helpDesk || !i.ToolApp && !i.DesktopClient)),AppFound);
        return helpDesk?[apps]:[apps,Part(FindKind.Flow,Graph.Flows,data.In(Graph.Flows),FlowFound)];
    }

    bool CanUse(Button tool)=>!Gone(tool) && !Unusable(tool);

    FindRow PersonFound(PersonMatch person)
    {
        List<FindAction> actions=[new("Open","\uE77B",()=>_=OpenFound(person))];
        if(!person.Replaced && CanUse(OpenMembership))actions.Add(new("Add to a group","\uE8FA",()=>AddFound(person)));
        if(!person.Replaced && person.Kind!="Work account" && graph!.Missing([SignInSwitch.Permission]).Length==0)
            actions.Add(new(person.Enabled?"Turn sign-in off…":"Turn sign-in on…","\uE7E8",()=>_=SwitchFound(person)));
        if(!person.Replaced && person.Kind!="Work account" && CanUse(OpenConversion))actions.Add(new("Change how they sign in","\uE8AB",()=>ConvertFound(person)));
        return new(FindKind.Person,person.Id.ToString(),person.Name,string.Join("   ·   ",new[]{person.SignIn,person.Kind,person.Replaced?"Replaced":person.Enabled?"":"Sign-in off"}.Where(t=>t!="")),[..actions]);
    }

    FindRow GroupFound(GroupMatch group)
    {
        // The help desk doesn't decide who may use this app.
        string? why=group.Fixed??(helpDesk && Graph.OperatorGroup(group.Name)?"Decides who can use this app":null);
        List<FindAction> actions=[];
        var chosen=new DirectoryChoice(group.Id,group.Name);
        if(why==null && CanUse(OpenMembership))actions.Add(new("Add members","\uE8FA",()=>StartMembers(Goal.AddMembers,chosen)));
        if(why==null && CanUse(OpenRemoval))actions.Add(new("Remove members","\uE738",()=>StartMembers(Goal.RemoveMembers,chosen)));
        actions.Add(new("Copy ID","\uE8C8",()=>CopyText(group.Id.ToString(),"Group ID copied.")));
        return new(FindKind.Group,group.Id.ToString(),group.Name,group.About,[..actions],why);
    }

    FindRow AppFound(InventoryItem app)
    {
        List<FindAction> actions=[new("Open","\uE8A7",()=>OpenRecord(app))];
        if(!app.DesktopClient && (helpDesk?TryChoices.Contains(app):CanTest(app)))actions.Add(new("Test sign-in","\uE768",()=>TestFound(app)));
        if(!app.DesktopClient && Guid.TryParse(app.Fields.GetValueOrDefault("Enterprise object"),out _))actions.Add(new("Who has access","\uE716",()=>AccessFound(app)));
        return new(FindKind.App,app.Id,app.Name,app.Line,[..actions]);
    }

    FindRow FlowFound(InventoryItem flow)=>new(FindKind.Flow,flow.Id,flow.Name,flow.Fields.GetValueOrDefault("Applications") is {} apps && apps!="None listed"?"Used by "+apps.Replace("\n",", "):"Not linked to an app",
        [new("Open","\uE8A7",()=>OpenRecord(flow))]);

    async Task<bool> OpenFound(PersonMatch person)
    {
        StartFind(person);
        if(!await OpenPerson() || guide==null)return false;
        ShowStep("Details");
        return true;
    }

    async Task SwitchFound(PersonMatch person)
    {
        if(await OpenFound(person) && find.Person is {Locked:null} opened)await SwitchPerson(opened);
    }

    void AddFound(PersonMatch person)
    {
        StartMembers(Goal.AddMembers);
        (work.One,work.Chosen,work.Found,work.Text)=(true,person,[person],person.Name);
        CheckScreen();
    }

    void ConvertFound(PersonMatch person)
    {
        StartConversion();
        (convert.One,convert.Chosen,convert.Found,convert.Text)=(true,person,[person],person.Name);
        ShowStep("Change");
    }

    void TestFound(InventoryItem app)
    {
        if(helpDesk){TrySignIn(app);return;}
        OpenRecord(app);
        ShowSignIn(TestSignIn,new());
    }

    void AccessFound(InventoryItem app)
    {
        OpenRecord(app);
        if(helpDesk)ReadAssignments(FindAssignments,new());
        else _=LoadAccess();
    }

    // ---- Drawing ----

    static (string Tag,string Plural,Brush Back,Brush Ink,Brush Edge) KindLook(FindKind kind)=>kind switch{
        FindKind.Person=>("PERSON","People",Frozen("#E2F3EF"),Frozen("#0F5E5B"),Frozen("#B5DCD5")),
        FindKind.Group=>("GROUP","Groups",Frozen("#EFE9FB"),Frozen("#54349B"),Frozen("#D3C5F0")),
        FindKind.App=>("APP","Apps",Frozen("#E3EDF9"),Frozen("#1D4E89"),Frozen("#BFD5EE")),
        _=>("USER FLOW","User flows",Frozen("#FFF3D9"),Frozen("#6B4305"),Frozen("#EFD6A0"))};

    void DrawFound(FindPart part)
    {
        bool all=searchAll.Contains(part.Kind);
        foreach(var row in all?part.Rows:part.Rows.Take(FirstFew))SearchResults.Children.Add(FoundRow(row));
        if(!all && part.Rows.Length>FirstFew)
        {
            string plural=KindLook(part.Kind).Plural.ToLowerInvariant();
            var more=Action(Actions(SearchResults,0),$"Show {part.Rows.Length-FirstFew} more {plural}",()=>{searchAll.Add(part.Kind);DrawSearch();});
            more.Style=(Style)FindResource("LinkButton");
        }
        else if(part.More)Words(SearchResults,$"More {KindLook(part.Kind).Plural.ToLowerInvariant()} match. Enter more of the name.").Margin=new Thickness(4,2,0,8);
    }

    Border FoundRow(FindRow row)
    {
        var (tag,_,back,ink,edge)=KindLook(row.Kind);
        var line=new DockPanel();
        var label=Pill(tag,92,back,ink,edge);
        label.Margin=new Thickness(0,0,12,0);
        label.VerticalAlignment=VerticalAlignment.Center;
        line.Children.Add(label);
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,0,0)};
        DockPanel.SetDock(buttons,Dock.Right);
        line.Children.Add(buttons);
        void Run(FindAction action)
        {
            if(running!=null)return;
            searchOld=true;
            action.Run();
        }
        var first=new Button{Content=row.Actions[0].Text,Style=(Style)FindResource("Quiet"),Padding=new Thickness(13,6,13,6)};
        AutomationProperties.SetName(first,$"{row.Actions[0].Text}: {row.Name}");
        first.Click+=(_,_)=>Run(row.Actions[0]);
        buttons.Children.Add(first);
        if(row.Actions.Length>1)
        {
            var menu=new ContextMenu{Placement=PlacementMode.Bottom};
            foreach(var action in row.Actions[1..])
            {
                var item=new MenuItem{Header=action.Text,Icon=action.Icon};
                item.Click+=(_,_)=>Run(action);
                menu.Items.Add(item);
            }
            var more=new Button{Content="Actions   ▾",Style=(Style)FindResource("Quiet"),Padding=new Thickness(13,6,13,6),Margin=new Thickness(8,0,0,0),ContextMenu=menu};
            AutomationProperties.SetName(more,"Actions for "+row.Name);
            more.Click+=(_,_)=>{menu.PlacementTarget=more;menu.IsOpen=true;};
            buttons.Children.Add(more);
        }
        string detail=string.Join("   ·   ",new[]{row.Detail,row.Why??""}.Where(t=>t!=""));
        var words=new TextBlock{VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=row.Name+(detail==""?"":"\n"+detail)};
        words.Inlines.Add(new System.Windows.Documents.Run(row.Name){FontWeight=FontWeights.SemiBold,Foreground=Ink});
        if(detail!="")words.Inlines.Add(new System.Windows.Documents.Run("     "+detail){Foreground=Muted,FontSize=13});
        line.Children.Add(words);
        return new(){Background=Brushes.White,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(9),Padding=new Thickness(12,7,10,7),Margin=new Thickness(0,0,0,6),Child=line,Tag=row.Kind.ToString()};
    }
}
