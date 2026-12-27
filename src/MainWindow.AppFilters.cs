using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Eeid;

public partial class MainWindow
{
    readonly Dictionary<string,HashSet<string>> appPicks=[];
    bool OnApps=>currentPage==NavApplications && !helpDesk;

    void SetupFilters()
    {
        AppSort.ItemsSource=new[]{"Sort by name","Needs attention first"};
        AppSort.SelectedIndex=0;
        AppSort.SelectionChanged+=(_,_)=>{if(OnApps)FilterInventory();};
        // Choosing an app shows its details again.
        InventoryList.PreviewMouseLeftButtonUp+=(_,e)=>{if(FilterPane.Visibility==Visibility.Visible && ItemsControl.ContainerFromElement(InventoryList,(DependencyObject)e.OriginalSource)!=null)ShowFilters(false);};
        FilterPane.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape){e.Handled=true;ShowFilters(false);OpenFilters.Focus();}};
    }

    MfaAnswer? AnswerFor(InventoryItem app)=>Guid.TryParse(app.Id,out var id)?MfaFor(id)?.Answer:null;
    int AppPicks=>appPicks.Values.Sum(p=>p.Count);

    // Opens Apps with these filters on and nothing else.
    internal void ShowApps(params (string Name,string Choice)[] picks)
    {
        appPicks.Clear();
        foreach(var (name,choice) in picks)Picked(name).Add(choice);
        ShowPage(NavApplications);
    }

    HashSet<string> Picked(string name)
    {
        if(!appPicks.TryGetValue(name,out var picks))appPicks[name]=picks=[];
        return picks;
    }

    void ToggleFilters(object sender,RoutedEventArgs e)=>ShowFilters(FilterPane.Visibility!=Visibility.Visible);

    void ShowFilters(bool open)
    {
        FilterPane.Visibility=open?Visibility.Visible:Visibility.Collapsed;
        if(!open)return;
        DrawFilters();
        FilterScroll.ScrollToTop();
        CloseFilters.Focus();
    }

    void ClearFilters(object sender,RoutedEventArgs e)
    {
        appPicks.Clear();
        InventorySearch.Clear();
        FilterInventory();
    }

    void Pick(string name,string choice,bool on)
    {
        if(on)Picked(name).Add(choice);else Picked(name).Remove(choice);
        FilterInventory();
    }

    InventoryItem[] AppsMatching()
    {
        string query=InventorySearch.Text.Trim();
        bool Has(string value)=>value.Contains(query,StringComparison.OrdinalIgnoreCase);
        return [..explorerRows.Where(a=>AppFilters.Match(a,appPicks,AnswerFor) && (query=="" || Has(a.Name) || Has(a.Id) || Has(a.Kind) || Has(a.Detail)))
            .OrderBy(a=>AppSort.SelectedIndex==1?AppFilters.Urgency(a):0).ThenBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase)];
    }

    void FilterApps()
    {
        var before=InventoryList.SelectedItem;
        var shown=AppsMatching();
        InventoryList.ItemsSource=shown;
        InventoryList.SelectedIndex=shown.Length==0?-1:Math.Max(0,Array.IndexOf(shown,before));
        InventoryList.ScrollIntoView(InventoryList.SelectedItem);
        int total=explorerRows.Count(a=>!a.SystemApp || Picked(AppFilters.Owner).Contains(AppFilters.Microsoft));
        bool gap=inventory?.Issues.ContainsKey(Graph.Apps)==true;
        ExplorerNote.Text=(shown.Length==total?total==1?"1 app":$"{total} apps":$"{shown.Length} of {total} apps")+"   •   "+explorerInfo;
        OpenFilters.Content=AppPicks==0?"Filters":$"Filters  ·  {AppPicks}";
        DrawActiveFilters();
        MicrosoftOnly.Visibility=Visibility.Collapsed;
        if(explorerRows.Length>0 && explorerRows.All(a=>a.SystemApp) && AppPicks==0 && !gap)
        {
            MicrosoftOnly.Visibility=Visibility.Visible;
            ExplorerNote.Text=explorerRows.Any(a=>a.ExtensionStore)?"Microsoft applications and tenant extension stores are hidden.":$"All {explorerRows.Length} visible applications are Microsoft first-party.";
        }
        if(FilterPane.Visibility==Visibility.Visible)DrawFilters();
        InspectRecord();
    }

    // Removable chips above the list, so it is always clear why an app is missing.
    void DrawActiveFilters()
    {
        ActiveFilters.Children.Clear();
        foreach(var (name,choice) in AppFilters.Names.Where(appPicks.ContainsKey).SelectMany(n=>appPicks[n].Order().Select(c=>(n,c))).ToArray())
        {
            var words=new TextBlock{TextWrapping=TextWrapping.NoWrap};
            words.Inlines.Add(new System.Windows.Documents.Run(name+": "){Foreground=Muted});
            words.Inlines.Add(new System.Windows.Documents.Run(choice){FontWeight=FontWeights.SemiBold,Foreground=Ink});
            words.Inlines.Add(new System.Windows.Documents.Run("   ✕"){Foreground=Teal,FontSize=11});
            var chip=new Button{Style=(Style)FindResource("FilterChip"),Content=words,ToolTip="Remove this filter"};
            AutomationProperties.SetName(chip,$"Remove filter {name}: {choice}");
            chip.Click+=(_,_)=>Pick(name,choice,false);
            ActiveFilters.Children.Add(chip);
        }
        ActiveFilters.Visibility=ActiveFilters.Children.Count==0?Visibility.Collapsed:Visibility.Visible;
        if(ActiveFilters.Children.Count==0)return;
        var clear=new Button{Style=(Style)FindResource("LinkButton"),Content="Clear all"};
        clear.Click+=ClearFilters;
        ActiveFilters.Children.Add(clear);
    }

    void DrawFilters()
    {
        string focused=System.Windows.Input.Keyboard.FocusedElement is FrameworkElement held && FilterBody.IsAncestorOf(held)?AutomationProperties.GetName(held):"";
        FilterBody.Children.Clear();
        bool read=KnownPolicies?.Raw!=null;
        var flows=inventory?.In(Graph.Flows).Select(f=>f.Name).Order(StringComparer.CurrentCultureIgnoreCase).ToArray()??[];
        var themes=ThemeIssue!=null?null:inventory?.In(Graph.Themes).Select(t=>t.Name).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        foreach(var name in AppFilters.Names)
        {
            Heading(FilterBody,name,FilterBody.Children.Count==0?0:14).FontSize=14;
            var row=new WrapPanel();
            foreach(var (choice,count) in AppFilters.Choices(name,explorerRows,appPicks,AnswerFor,name==AppFilters.Flow?flows:name==AppFilters.Theme?themes:null))
            {
                bool known=name!=AppFilters.Mfa || read;
                var words=new TextBlock{TextWrapping=TextWrapping.NoWrap};
                words.Inlines.Add(choice);
                if(known)words.Inlines.Add(new System.Windows.Documents.Run("   "+count){FontWeight=FontWeights.Normal});
                bool on=appPicks.TryGetValue(name,out var picks) && picks.Contains(choice);
                // A choice nothing matches stays visible, but there is no reason to pick it.
                var chip=new CheckBox{Style=(Style)FindResource("AuthChip"),Content=words,IsChecked=on,IsEnabled=on || known && count>0,Opacity=on || known && count>0?1:.5,ToolTip=known?null:"Check MFA first"};
                AutomationProperties.SetName(chip,$"{name}: {choice}{(known?$", {count}":"")}");
                chip.Click+=(_,_)=>Pick(name,choice,chip.IsChecked==true);
                row.Children.Add(chip);
            }
            FilterBody.Children.Add(row);
            if(name!=AppFilters.Mfa || read)continue;
            var check=new DockPanel{Margin=new Thickness(0,6,0,0)};
            var button=new Button{Style=(Style)FindResource("Quiet"),Content=KnownPolicies==null?"Check MFA for all apps":"Try again",Padding=new Thickness(12,7,12,7),Margin=new Thickness(0,0,12,0)};
            button.Click+=async (_,_)=>{await ReadPolicies();if(OnApps)FilterInventory();};
            DockPanel.SetDock(button,Dock.Left);
            check.Children.Add(button);
            check.Children.Add(new TextBlock{Text=KnownPolicies==null?"One read of your policies answers for every app.":"The policies couldn’t be read. This needs Policy.Read.All.",FontSize=13,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center});
            FilterBody.Children.Add(check);
        }
        int left=InventoryList.Items.Count;
        FilterDone.Content=left==1?"Show 1 app":$"Show {left} apps";
        if(focused=="")return;
        FilterBody.UpdateLayout();
        // The count in a name changes with every pick.
        FindStart(FilterBody,focused.Split(", ")[0])?.Focus();
    }

    static UIElement? FindStart(DependencyObject parent,string name)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if(child is Control control && AutomationProperties.GetName(control).StartsWith(name))return control;
            if(FindStart(child,name) is {} found)return found;
        }
        return null;
    }
}
