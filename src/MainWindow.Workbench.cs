using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace Eeid;

public partial class MainWindow
{
    Inventory? inventory;
    bool refreshNeeded;
    Button currentPage=null!;
    InventoryItem[] explorerRows=[];
    string explorerInfo="";

    void SetupWorkbench()
    {
        SetupExperience();
        SetupFilters();
        InventorySearch.TextChanged+=(_,_)=>FilterInventory();
        AreaFilter.SelectionChanged+=(_,_)=>FilterInventory();
        InventoryList.SelectionChanged+=(_,_)=>InspectRecord();
        ShowPage(NavGuides);
    }

    void ClearInventory(bool disconnect,bool clearMappings=true)
    {
        if(AccessDialog.Visibility==Visibility.Visible)HideAccess();
        returnToClient=null;
        createdGroup=null;
        GroupBack.Content="←  Back";
        if(SignInDialog.Visibility==Visibility.Visible) HideSignIn();
        inventory=null;
        ResetAppReads();
        SetAttributes([],reset:clearMappings);
        AuthChips.Children.Clear();
        refreshNeeded=false;
        appPicks.Clear();
        Metrics.ItemsSource=null;
        Attention.ItemsSource=null;
        DirectoryIssuer.Text=Findings.Text="";
        if(graph==null && currentPage!=NavGuides)browsingGuides=false;
        ExplorerNote.Text="";
        explorerRows=[];
        InventoryList.ItemsSource=null;
        InventorySearch.Clear();
        InspectRecord();
        ShowPage(graph==null?OnWorkbench(currentPage) && currentPage!=NavBranding?NavGuides:currentPage:
            currentPage==NavGuides?NavOverview:currentPage);
    }

    async Task ReadInventory(CancellationToken ct)
    {
        if(graph==null) return;
        string[] parts=helpDesk?["Apps and custom attributes","User flows"]:["Users and groups","Apps and custom attributes","User flows and sign-in","Branding"];
        ReadSteps("Reading "+PlaceName(graph),parts);
        var data=await graph.Discover(area=>{
            Status.Text="Reading "+area.ToLowerInvariant()+"…";
            int step=area is "Registrations" or "Enterprise apps" or Graph.Attributes?1:area is Graph.Flows or Graph.Listeners or Graph.Providers or Graph.ExtensionsArea or Graph.EmailPolicy?2:area is Graph.Branding or Graph.Themes or Graph.ThemeLinks?3:0;
            // A long count of people says how far it is.
            ReadStep(Math.Max(0,step-(helpDesk?1:0)),area.Split(" · ") is [_,var counted]?counted:"");
        },ct,helpDesk);
        ct.ThrowIfCancellationRequested();
        PresentInventory(data);
    }

    internal void PresentInventory(Inventory data)
    {
        if(graph==null || data.Tenant.Id!=graph.Tenant.Id) return;
        inventory=data;
        mfaReview=null;
        ResetAppReads();
        evidence=null;
        labMessage=null;
        SetAttributes(data.In(Graph.Attributes).Select(i=>new UpdateField(-1,i.Id,i.Kind)));
        refreshNeeded=false;
        // The policies are read again on request, and a flow may be gone.
        appPicks.Remove(AppFilters.Mfa);
        if(appPicks.TryGetValue(AppFilters.Flow,out var flows))flows.RemoveWhere(f=>f!=AppFilters.NoFlow && data.In(Graph.Flows).All(i=>i.Name!=f));
        if(appPicks.TryGetValue(AppFilters.Theme,out var themed))themed.RemoveWhere(t=>t!=AppFilters.NoTheme && data.In(Graph.Themes).All(i=>i.Name!=t));
        ShowPage(currentPage,helpDesk?null:AreaFilter.SelectedItem as string);
        Status.Text="Inventory refreshed  •  "+data.Issues.Count+" access or availability issues";
    }

    async void RefreshInventory(object sender,RoutedEventArgs e)
    {
        if(graph==null){ShowConnection(0);return;}
        await Busy("Refreshing tenant inventory…",ReadInventory);
    }

    // Pages that show tenant inventory. The other menu items open a list of tasks.
    bool OnWorkbench(Button page)=>page==NavOverview || page==NavApplications || page==NavAuthentication || page==NavBranding;

    void ShowTasks(StackPanel section)
    {
        foreach(var panel in new[]{ConfigCatalog,UserCatalog,GroupCatalog})
            panel.Visibility=section==panel?Visibility.Visible:Visibility.Collapsed;
        StartPage.Visibility=section==StartPage?Visibility.Visible:Visibility.Collapsed;
        TaskPages.Visibility=section==StartPage?Visibility.Collapsed:Visibility.Visible;
        HomeScroll.ScrollToTop();
    }

    void Navigate(object sender,RoutedEventArgs e)
    {
        var page=(Button)sender;
        if(page==NavOverview || page==NavGuides)browsingGuides=page==NavGuides;
        if(graph==null && page==NavOverview)page=NavGuides;
        if(graph==null && (page==NavApplications || page==NavAuthentication)){requestedPage=page;ShowConnection(0);return;}
        if(page==NavUsers)ShowTasks(UserCatalog);
        if(page==NavGuides)HomeScroll.ScrollToTop();
        ShowPage(page);
        if(graph!=null && (inventory==null || helpDesk && refreshNeeded) && OnWorkbench(currentPage)) RefreshInventory(sender,e);
    }

    HashSet<string> SelectedAreas()=>AuthChips.Children.OfType<CheckBox>().Where(c=>c.IsChecked==true)
        .Select(c=>(string)c.Tag).ToHashSet();

    void ShowAuthFilters(string[] areas,string? filter,bool entering)
    {
        var selected=SelectedAreas();
        if(filter!=null && areas.Contains(filter)) selected=[filter];
        else if(entering || selected.Count==0) selected=[Graph.Flows];
        AuthChips.Children.Clear();
        foreach(var area in areas)
        {
            string title=area switch{Graph.Providers=>"Providers",Graph.Listeners=>"Listeners",
                Graph.ExtensionsArea=>"Extensions",Graph.Attributes=>"Attributes",_=>area};
            var issue=inventory?.Issues.GetValueOrDefault(area);
            var count=inventory==null || issue!=null?"—":inventory.In(area).Count().ToString();
            var chip=new CheckBox{Style=(Style)FindResource("AuthChip"),Tag=area,Content=$"{title}  {count}",
                ToolTip=issue??(area==Graph.ExtensionsArea?"Custom authentication extensions":area),IsChecked=selected.Contains(area)};
            chip.Checked+=(_,_)=>FilterInventory();
            chip.Unchecked+=(_,_)=>{
                if(SelectedAreas().Count==0) chip.IsChecked=true;
                else FilterInventory();
            };
            AuthChips.Children.Add(chip);
        }
    }

    void ShowPage(Button page,string? filter=null)
    {
        if(helpDesk && (page==NavOverview || page==NavBranding || page==NavConfig))page=NavUsers;
        if(page==NavGuides){DrawStart();ShowTasks(StartPage);}
        else if(page==NavGroups)ShowTasks(GroupCatalog);
        else if(page==NavConfig)ShowTasks(ConfigCatalog);
        else ShowTasks(UserCatalog);
        bool auth=page==NavAuthentication,entering=currentPage!=page;
        currentPage=page;
        UpdateAccess();
        AreaFilter.Visibility=auth || helpDesk || page==NavApplications?Visibility.Collapsed:Visibility.Visible;
        AppSort.Visibility=OpenFilters.Visibility=page==NavApplications && !helpDesk?Visibility.Visible:Visibility.Collapsed;
        ActiveFilters.Visibility=FilterPane.Visibility=Visibility.Collapsed;
        AuthChips.Visibility=auth && !helpDesk?Visibility.Visible:Visibility.Collapsed;
        InventorySearch.Width=auth?155:235;
        if(graph==null && page!=NavGuides)TenantName.Text="No tenant connected";
        var menu=page==NavGuides && graph==null && !browsingGuides?NavOverview:page;
        UpdatesBack.Content=ProvisionBack.Content="←  "+(menu==NavGuides?"Back":menu.Content);
        foreach(Button button in WorkbenchNav.Children)
        {
            button.Background=button==menu ? new SolidColorBrush(Color.FromRgb(18,60,73)):Brushes.Transparent;
            button.Foreground=button==menu ? Brushes.White:new SolidColorBrush(Color.FromRgb(33,70,93));
        }
        NavGuides.Background=menu==NavGuides?new SolidColorBrush(Color.FromRgb(18,60,73)):new SolidColorBrush(Color.FromRgb(230,239,244));
        NavGuides.Foreground=menu==NavGuides?Brushes.White:new SolidColorBrush(Color.FromRgb(33,70,93));
        bool tools=!OnWorkbench(page),overview=page==NavOverview,brand=page==NavBranding,apps=page==NavApplications;
        PageHelp.Topic=apps && helpDesk?HelpTopic.AppAccess:apps?HelpTopic.Apps:brand?HelpTopic.Branding:
            page==NavAuthentication?HelpTopic.Flows:HelpTopic.Overview;
        AuthPolicyTools.Visibility=auth && !helpDesk?Visibility.Visible:Visibility.Collapsed;
        TestApps.Visibility=apps && !helpDesk?Visibility.Visible:Visibility.Collapsed;
        HomeScroll.Visibility=tools?Visibility.Visible:Visibility.Collapsed;
        Workbench.Visibility=tools?Visibility.Collapsed:Visibility.Visible;
        if(tools) return;
        Dashboard.Visibility=overview?Visibility.Visible:Visibility.Collapsed;
        Explorer.Visibility=overview?Visibility.Collapsed:Visibility.Visible;
        if(brand){DrawModernBanner();DrawCompanyBrand();}
        WorkbenchHint.Text=inventory==null?"READ ONLY   /   NO INVENTORY":$"READ ONLY   /   {inventory.ReadAt.ToLocalTime():dd MMM yyyy   HH:mm:ss}";
        if(apps && inventory!=null)WorkbenchHint.Text=$"INVENTORY   /   {inventory.ReadAt.ToLocalTime():dd MMM yyyy   HH:mm:ss}";
        if(refreshNeeded && inventory!=null) WorkbenchHint.Text="CHANGES ATTEMPTED   /   REFRESH INVENTORY";
        WorkbenchTitle.Text=overview?"Overview":apps?"Apps":brand?"Branding & experience":"Sign-in & user flows";
        if(helpDesk)WorkbenchTitle.Text=apps?"App access":"Test user sign-in";
        PlaceNotices();
        OpenSnapshots.Visibility=overview || helpDesk?Visibility.Collapsed:Visibility.Visible;
        OpenSnapshots.Content=apps?"Compare   →":"Snapshots   →";
        ReloadInventory.Content=graph==null?"Connect tenant":"Refresh";
        if(overview)
        {
            if(inventory!=null)WorkbenchHint.Text=refreshNeeded?"CHANGED SINCE THE LAST CHECK":$"CHECKED   /   {inventory.ReadAt.ToLocalTime():dd MMM yyyy   HH:mm}";
            else WorkbenchHint.Text="NOT CHECKED YET";
            DrawOverview();
            return;
        }
        // Apps carry more details, so their card gets more of the page.
        InventoryList.ItemTemplate=(DataTemplate)InventoryList.Resources[apps?"AppRow":"RecordRow"];
        ListColumn.Width=new GridLength(apps?1:1.2,GridUnitType.Star);
        CardColumn.Width=new GridLength(apps?1.45:1,GridUnitType.Star);
        InventorySearch.Clear();
        string[] areas=apps?[Graph.Apps]:brand?[Graph.Branding,Graph.Themes]:
            [Graph.Flows,Graph.Providers,Graph.Listeners,Graph.ExtensionsArea,Graph.Attributes,Graph.EmailPolicy];
        if(helpDesk && auth)areas=[Graph.Flows];
        if(auth && !helpDesk) ShowAuthFilters(areas,filter,entering);
        explorerRows=inventory?.Items.Where(i=>areas.Contains(i.Area)).OrderBy(i=>Array.IndexOf(areas,i.Area)).ThenBy(i=>i.Area==Graph.Listeners?i.Kind:"").ThenBy(i=>i.Name).ToArray()??[];
        explorerInfo=apps?"Select an app to see who can sign in, how, and what it can reach.":brand?
            "Use snapshots to inspect and recover localized images, CSS and sign-in text.":"Select a flow to see its apps, providers and related listeners.";
        if(helpDesk)explorerInfo=apps?"Select an app to find groups that grant access.":"Choose a flow to test with a linked application.";
        if((!auth || helpDesk) && inventory!=null)
        {
            var gaps=areas.Where(inventory.Issues.ContainsKey).Select(k=>k+" · "+inventory.Issues[k]).ToArray();
            if(gaps.Length>0) explorerInfo=string.Join("   /   ",gaps);
        }
        string[] options=["All categories",..areas];
        AreaFilter.ItemsSource=options;
        AreaFilter.SelectedIndex=filter!=null && options.Contains(filter)?Array.IndexOf(options,filter):0;
        FilterInventory();
    }

    void RevealApps(object sender,RoutedEventArgs e)
    {
        Picked(AppFilters.Owner).Add(AppFilters.Microsoft);
        InventorySearch.Clear();
        FilterInventory();
    }

    void FilterInventory()
    {
        if(OnApps){FilterApps();return;}
        var filter=AreaFilter.SelectedItem as string;
        var categories=currentPage==NavAuthentication && !helpDesk?SelectedAreas():null;
        if(categories!=null)
        {
            var gaps=inventory?.Issues.Where(i=>categories.Contains(i.Key)).Select(i=>i.Key+" · "+i.Value).ToArray()??[];
            explorerInfo=gaps.Length>0?string.Join("   /   ",gaps):
                categories.Contains(Graph.Listeners)?"Listeners are grouped by handler. Select one to see how it was identified.":
                categories.Contains(Graph.Attributes)?"Supported user attributes from b2c-extensions-app. Use them in bulk updates or group rules.":
                "Select one or more categories. Open a record to explore its connections.";
        }
        string query=InventorySearch.Text.Trim();
        bool Has(string value)=>value.Contains(query,StringComparison.OrdinalIgnoreCase);
        var shown=explorerRows.Where(i=>(currentPage!=NavApplications || !i.SystemApp) &&
            (categories!=null ? categories.Contains(i.Area) : AreaFilter.SelectedIndex<=0 || i.Area==filter) && (query=="" || Has(i.Name) || Has(i.Id) || Has(i.Kind) || Has(i.Area) || Has(i.UxTag) || Has(i.Detail))).ToArray();
        InventoryList.ItemsSource=shown;
        InventoryList.SelectedIndex=shown.Length==0?-1:0;
        ExplorerNote.Text=$"{shown.Length} result{(shown.Length==1?"":"s")}   •   "+explorerInfo;
        MicrosoftOnly.Visibility=Visibility.Collapsed;
        InspectRecord();
    }

    void InspectRecord()
    {
        var row=InventoryList.SelectedItem as InventoryItem;
        RecordArea.Text=row==null?"DETAILS":row.Area.ToUpperInvariant()+"   /   "+row.Kind+(row.UxTag==""?"":"   /   "+row.UxTag);
        RecordName.Text=row?.Name??"No selection";
        ResetAssignments(row);
        UpdateFlowTest(row);
        UpdateThemeAssign(row);
        bool app=currentPage==NavApplications;
        AppCard.Visibility=app?Visibility.Visible:Visibility.Collapsed;
        RecordPanel.Visibility=app?Visibility.Collapsed:Visibility.Visible;
        if(app){DrawApp(row);MarkTools();return;}
        DrawRecord(row);
        RecordScroll.ScrollToTop();
    }

    static readonly string[] LinkFields=["User flows","Applications","Identity providers","Event listeners","Extension","Flow extensions","Listeners sharing an app","Extensions via shared apps"],
        SignUpFields=["Attributes","Sign-up inputs"],IdFields=["Client ID","Store client ID","Application object","Enterprise object","Owner tenant"],
        FirstFields=["Purpose","Detection","Handler","Listener type","Fluent readiness","Sign-up allowed","Provider type"];

    // Details of a user flow, listener, provider or other record, in sections that close.
    void DrawRecord(InventoryItem? row)
    {
        RecordSections.Children.Clear();
        if(row==null)return;
        var fields=row.Fields.Where(p=>!string.IsNullOrWhiteSpace(p.Value) && (!helpDesk || p.Key is "Enabled" or "Assignment required" or "User flows" or "Applications" or "Sign-up allowed" or "Identity providers"))
            .OrderBy(p=>Array.IndexOf(FirstFields,p.Key) is >=0 and var place?place:99).ToArray();
        void Facts(StackPanel body,IEnumerable<KeyValuePair<string,string>> some)
        {
            foreach(var (key,value) in some)
            {
                body.Children.Add(new TextBlock{Text=key,FontWeight=FontWeights.SemiBold,Foreground=Muted,FontSize=13,Margin=new Thickness(0,2,0,2)});
                var text=Selectable(value);
                text.Margin=new Thickness(-2,0,8,10);
                System.Windows.Automation.AutomationProperties.SetName(text,key);
                body.Children.Add(text);
            }
        }
        var linked=fields.Where(f=>LinkFields.Contains(f.Key)).ToArray();
        var signUp=fields.Where(f=>SignUpFields.Contains(f.Key)).ToArray();
        var ids=fields.Where(f=>IdFields.Contains(f.Key)).ToArray();
        var rest=fields.Except([..linked,..signUp,..ids]).ToArray();
        var records=helpDesk?[]:row.Related.Distinct().ToArray();
        if(rest.Length>0 && row.Area!=Graph.Themes)Fold(RecordSections,"record.settings","Settings","",body=>Facts(body,rest),open:true);
        if(linked.Length+records.Length>0)Fold(RecordSections,"record.links",row.Area==Graph.Themes?"Apps using this theme":"Connected to",records.Length==0?linked.All(f=>f.Value.StartsWith("None"))?"None":"":records.Length.ToString(),body=>{
            if(records.Length>0)
            {
                var links=new WrapPanel{Margin=new Thickness(0,0,0,8)};
                foreach(var item in records)
                {
                    var link=new Button{Style=(Style)FindResource("Quiet"),Content=new TextBlock{Text=item.Name,TextTrimming=TextTrimming.CharacterEllipsis,TextWrapping=TextWrapping.NoWrap},ToolTip=item.Area,FontSize=13,Margin=new Thickness(0,0,5,5),Padding=new Thickness(10,5,10,5),MaxWidth=285};
                    System.Windows.Automation.AutomationProperties.SetName(link,"Open "+item.Name);
                    link.Click+=(_,_)=>OpenRecord(item);
                    links.Children.Add(link);
                }
                body.Children.Add(links);
            }
            if(row.Area!=Graph.Themes)Facts(body,linked);
            else if(records.Length==0)Words(body,ThemeIssue!=null?"Which apps use it couldn’t be read. Check it in Entra under Custom branding.":row.IsDefaultTheme?"No app was given this theme by name. It is the look for every app without its own theme.":"No app uses this theme yet.");
        },open:true);
        // What a theme is used for matters more than its settings.
        if(rest.Length>0 && row.Area==Graph.Themes)Fold(RecordSections,"record.settings","Settings","",body=>Facts(body,rest),open:true);
        if(signUp.Length>0)Fold(RecordSections,"record.signup","Sign-up fields",signUp.FirstOrDefault(f=>f.Key=="Attributes").Value is {} asked && asked!="None listed"?asked.Split('\n',StringSplitOptions.RemoveEmptyEntries).Length.ToString():"",body=>Facts(body,signUp));
        Fold(RecordSections,"record.ids","IDs","",body=>Facts(body,ids.Prepend(new("Identifier",row.Id))));
    }

    void OpenRecord(InventoryItem row)
    {
        if(inventory==null)return;
        // Filters could hide the app that was asked for.
        if(row.Area==Graph.Apps && !AppFilters.Match(row,appPicks,AnswerFor))
        {
            appPicks.Clear();
            if(row.SystemApp)Picked(AppFilters.Owner).Add(AppFilters.Microsoft);
        }
        ShowPage(row.Area==Graph.Apps?NavApplications:NavAuthentication,row.Area);
        InventoryList.SelectedItem=row;
        InventoryList.ScrollIntoView(row);
    }

    void OpenAppReport(object sender,RoutedEventArgs e)
    {
        if(InventoryList.SelectedItem is not InventoryItem row || currentPage!=NavApplications)return;
        OpenReportGuide(Guid.TryParse(row.Id,out var app)?app:null);
    }

    void LearnExperience(object sender,RoutedEventArgs e)
    {
        if(((Button)sender).Tag is not string page || page is not ("modern-authentication-experience" or "customization-overview" or "styling" or "custom-html-javascript" or "customers/concept-bring-your-own-ux" or "customers/concept-choose-authentication-approach" or "customers/how-to-test-user-flows" or "customers/how-to-customize-branding-customers"))return;
        try{System.Diagnostics.Process.Start(new ProcessStartInfo("https://learn.microsoft.com/en-us/entra/external-id/"+page){UseShellExecute=true});}
        catch(Exception){Status.Text="Cannot open Microsoft Learn in your browser.";}
    }
}
