using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Eeid;

// PowerShell at the bottom of the window. Every tab belongs to one tenant and stays signed in to it, also when the pages show another one.
public partial class MainWindow
{
    const int MostShells=8;
    readonly List<ShellTab> shells=[];
    readonly Dictionary<(Guid Tenant,Guid Client),Graph> connections=[];
    readonly Dictionary<ShellTab,ShellHead> heads=[];
    readonly TerminalPane terminal=new();
    ShellTab? shownShell;
    bool shellOpen,settingShell;
    long menuClosed;
    // Pressed Stop, and the script is still going a few seconds later.
    ShellTab? stubborn;
    static readonly Color[] TenantColors=[Tint("#38BDAE"),Tint("#F2B94B"),Tint("#F0788C"),Tint("#8C9EFF"),Tint("#7CC95E"),Tint("#D58BEA")];

    internal string ShellRecords {get;set;}=ShellRecord.Folder(ScriptStore.LocalRoot);
    internal Func<ShellSpec,Task<ShellTab>>? StartShell {get;set;}
    internal Func<Guid,Guid,CancellationToken,Task<Graph>> Connecting {get;set;}=Graph.Connect;
    internal IReadOnlyList<ShellTab> Shells=>shells;
    internal TerminalView TerminalView=>terminal.View;
    // Windows is shutting down, or the app has to close after an error. No questions then.
    internal static bool Leaving {get;set;}

    sealed record ShellHead(ListBoxItem Item,Ellipse Dot,Rectangle Stripe,TextBlock Name,TextBlock Detail);
    // A tenant that a new tab can use.
    sealed record ShellPlace(string Name,string Detail,Guid Tenant,Guid Client,bool HelpDesk,bool SignedIn);

    static Color Tint(string text)=>(Color)ColorConverter.ConvertFromString(text);

    void SetupShells()
    {
        ShellArea.Child=terminal;
        terminal.View.MayPaste=count=>Ask($"Paste {count} lines?","PowerShell runs each line right away.",$"Paste {count} lines");
        terminal.View.Left+=()=>ShellToggle.Focus();
        ShellHeadBar.SizeChanged+=(_,_)=>FitShellTabs();
        ShellMenu.Closed+=(_,_)=>menuClosed=System.Windows.Input.Mouse.LeftButton==MouseButtonState.Pressed?Environment.TickCount64:0;
        ShellGrip.DragDelta+=(_,e)=>SizeShell(ShellArea.Height-e.VerticalChange);
        ShellGrip.DragCompleted+=(_,_)=>{display.ShellHeight=ShellArea.Height;display.Save();};
        // Also after a change of the page size.
        Shell.SizeChanged+=(_,_)=>{if(shellOpen)SizeShell(display.ShellHeight);};
        PreviewKeyDown+=(_,e)=>{
            if(e.Key!=Key.Oem3 || System.Windows.Input.Keyboard.Modifiers!=ModifierKeys.Control)return;
            e.Handled=true;
            ToggleShell(this,e);
        };
        // What was offered belongs to the last message.
        System.ComponentModel.DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty,typeof(TextBlock)).AddValueChanged(Status,(_,_)=>OfferScript(null));
        foreach(var popup in ScriptPopups)
        {
            CompactView.SetPlaced(popup,true);
            System.ComponentModel.DependencyPropertyDescriptor.FromProperty(VisibilityProperty,typeof(Grid)).AddValueChanged(popup,(_,_)=>PlacePopups());
        }
        DrawShells();
    }

    // These start scripts, so they stay above the panel and leave it usable. All others cover it.
    Grid[] ScriptPopups=>[Login,DesignPanel];

    void PlacePopups()
    {
        bool apart=shells.Count>0 && ScriptPopups.Any(p=>p.Visibility==Visibility.Visible);
        if(ShellPanel.Apart!=apart)
        {
            ShellPanel.Apart=apart;
            if(shellOpen)SizeShell(display.ShellHeight);
            DrawShells();
        }
        double below=apart?Foot.ActualHeight+(UpdateAsk.Visibility==Visibility.Visible?UpdateAsk.ActualHeight:0)+ShellPanel.ActualHeight:0;
        foreach(var popup in ScriptPopups)popup.Margin=new Thickness(0,0,0,below);
    }

    void SizeShell(double height)
    {
        // The page above always keeps enough room to work in: its header, menu, footer and at least one row of cards.
        double all=Shell.ActualHeight>0?Shell.ActualHeight:SmallestHeight;
        // A pop-up above the panel needs a little more.
        ShellArea.Height=Math.Clamp(height,120,Math.Clamp(all-(ShellPanel.Apart?520:420),120,all*.6));
    }

    // ---- Which tenants ----

    void Remember(Graph directory)
    {
        connections[(directory.Tenant.Id,directory.ConnectedClient)]=directory;
        ForgetConnections();
    }

    // A sign-in is kept as long as the pages or a tab use it.
    void ForgetConnections()
    {
        foreach(var key in connections.Keys.ToArray())
            if(connections[key]!=graph && !shells.Any(s=>s.Live && (s.Spec.Tenant,s.Spec.Client)==key))connections.Remove(key);
    }

    ConnectionProfile[] SavedProfiles()
    {
        try{return ProfileStorage.Read();}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException){return [];}
    }

    ShellPlace[] ShellPlaces()
    {
        var saved=SavedProfiles();
        List<ShellPlace> places=[];
        void Add(Graph directory)
        {
            var key=(directory.Tenant.Id,directory.ConnectedClient);
            if(places.Any(p=>(p.Tenant,p.Client)==key))return;
            var profile=saved.FirstOrDefault(p=>(p.TenantId,p.ClientId)==key);
            places.Add(new(profile?.Name??directory.Tenant.Name,directory.Tenant.Issuer,key.Id,key.ConnectedClient,profile?.HelpDesk??(directory==graph && helpConnection),true));
        }
        if(graph!=null)Add(graph);
        foreach(var directory in connections.Values.OrderBy(g=>g.Tenant.Name))Add(directory);
        foreach(var profile in saved)
            if(!places.Any(p=>(p.Tenant,p.Client)==(profile.TenantId,profile.ClientId)))
                places.Add(new(profile.Name,profile.HelpDesk?Product.Help:Product.Full,profile.TenantId,profile.ClientId,profile.HelpDesk,false));
        return places.ToArray();
    }

    // The same tenant keeps its color, so dev, test and production can be told apart at a glance.
    Color TenantColor(Guid tenant)
    {
        int at=display.Tenants.IndexOf(tenant);
        if(at<0)
        {
            at=display.Tenants.Count;
            display.Tenants.Add(tenant);
            display.Save();
        }
        return TenantColors[at%TenantColors.Length];
    }

    // ---- Opening ----

    async void AddShell(object sender,RoutedEventArgs e)
    {
        // Pressing the button again already closed the menu. It must not open once more.
        if(Environment.TickCount64-menuClosed<250)return;
        var places=ShellPlaces();
        // One tenant and already signed in: nothing to choose.
        if(places is [{SignedIn:true} only]){await OpenShell(only);return;}
        ShellChoices.Children.Clear();
        foreach(var place in places)ShellChoices.Children.Add(PlaceButton(place));
        if(places.Length>0)ShellChoices.Children.Add(new Border{Height=1,Background=Frozen("#E1EAF0"),Margin=new Thickness(6,6,6,6)});
        var add=new Button{Style=(Style)Resources["LinkButton"],Content="Connect another tenant…",HorizontalAlignment=HorizontalAlignment.Stretch,Margin=new Thickness(4,0,4,2)};
        add.Click+=(_,_)=>{ShellMenu.IsOpen=false;ShowConnection(0);};
        ShellChoices.Children.Add(add);
        ShellMenu.IsOpen=true;
        _=Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>ShellChoices.Children.OfType<Button>().First().Focus());
    }

    Button PlaceButton(ShellPlace place,bool large=false)
    {
        var text=new StackPanel();
        text.Children.Add(new TextBlock{Text=place.Name,FontWeight=FontWeights.SemiBold,Foreground=Ink,TextTrimming=TextTrimming.CharacterEllipsis});
        text.Children.Add(new TextBlock{Text=place.SignedIn?place.Detail:"Signs in through your browser",FontSize=12.5,FontWeight=FontWeights.Normal,Foreground=Muted,TextTrimming=TextTrimming.CharacterEllipsis});
        var line=new DockPanel{Width=large?212:286};
        var mark=new Rectangle{Width=4,RadiusX=2,RadiusY=2,Fill=new SolidColorBrush(TenantColor(place.Tenant)),Margin=new Thickness(0,2,11,2)};
        line.Children.Add(mark);
        if(place.SignedIn && !large)
        {
            var chip=Chips.Make("Signed in",Tone.Good);
            chip.Margin=new Thickness(10,0,0,0);
            DockPanel.SetDock(chip,Dock.Right);
            line.Children.Add(chip);
        }
        line.Children.Add(text);
        var button=new Button{Style=(Style)Resources["Quiet"],Background=large?Brushes.White:Brushes.Transparent,Content=line,Padding=new Thickness(10,8,10,8),HorizontalContentAlignment=HorizontalAlignment.Left,
            Margin=large?new Thickness(0,0,10,10):new Thickness(0,0,0,2)};
        AutomationProperties.SetName(button,$"{place.Name}. {(place.SignedIn?"Signed in":"Signs in through your browser")}");
        if(running!=null && !place.SignedIn){button.IsEnabled=false;button.ToolTip="Wait until the app has finished what it is doing.";ToolTipService.SetShowOnDisabled(button,true);}
        button.Click+=async(_,_)=>{ShellMenu.IsOpen=false;await OpenShell(place);};
        return button;
    }

    async Task OpenShell(ShellPlace place)
    {
        if(TooManyShells())return;
        if(await SignInFor(place) is {} directory)await OpenShell(directory,place.Name);
    }

    async Task<Graph?> SignInFor(ShellPlace place)
    {
        if(connections.TryGetValue((place.Tenant,place.Client),out var directory))return directory;
        if(running!=null){Status.Text="Wait until the app has finished what it is doing.";return null;}
        bool good=await Busy(log:"Signing in for PowerShell",message:$"Signing in to {place.Name}…",action:async ct=>{
            BrowseToSignIn(place.Name);
            directory=await Connecting(place.Tenant,place.Client,ct);
            Status.Text=$"Signed in to {place.Name}.";
        },stopped:"Sign-in canceled. Nothing was changed.");
        if(!good)ShowProblem($"Couldn’t sign in to {place.Name}",Status.Text,()=>_=OpenShell(place));
        if(directory==null)return null;
        // Without a connection yet, the pages use this one too.
        if(graph==null)UseDirectory(directory,place.HelpDesk);
        else connections[(place.Tenant,place.Client)]=directory;
        return directory;
    }

    // A tab from before the app was closed runs on the access it still has, until its tenant is signed in again.
    async Task Reconnect(ShellTab tab)
    {
        var saved=SavedProfiles().FirstOrDefault(p=>p.TenantId==tab.Spec.Tenant && p.ClientId==tab.Spec.Client);
        if(await SignInFor(new(tab.Spec.Name,tab.Spec.Domain,tab.Spec.Tenant,tab.Spec.Client,saved?.HelpDesk==true,false)) is not {} directory)return;
        if(tab.Spec.Account!="" && directory.Person.Id!=tab.Spec.Account)Status.Text=$"This tab was opened by {tab.Spec.User}. Open a new one to go on as {directory.Person.Name}.";
        DrawShells();
    }

    bool TooManyShells()
    {
        if(shells.Count<MostShells)return false;
        Status.Text=$"{MostShells} PowerShell tabs are open. Close one first.";
        return true;
    }

    // The label of a connection: the name it was saved under, such as Dev or Production.
    string PlaceName(Graph directory)=>
        SavedProfiles().FirstOrDefault(p=>p.TenantId==directory.Tenant.Id && p.ClientId==directory.ConnectedClient)?.Name??directory.Tenant.Name;

    bool CanOpenShell()
    {
        if(TooManyShells())return false;
        if(StartShell!=null || PowerShellHost.Available().Any())return true;
        Status.Text=PowerShellHost.Help;
        return false;
    }

    internal async Task<ShellTab?> OpenShell(Graph directory,string? name=null,ShellJob? job=null)
    {
        if(!CanOpenShell())return null;
        connections[(directory.Tenant.Id,directory.ConnectedClient)]=directory;
        return await OpenShell(new ShellSpec(name??PlaceName(directory),directory.Tenant.Id,directory.Tenant.Name,directory.Tenant.Issuer,directory.ConnectedClient,directory.Person.Id??"",directory.Person.Name??"",
            Scripts.Ensure(directory.Tenant)){Job=job});
    }

    // A setup signs in by itself, with an account that may do more than the app. It gets a tab of its own, and uses it again when it is free.
    async Task<ShellTab?> OpenSetupTab(string name,Guid tenant,ShellJob? job=null)
    {
        if(shells.LastOrDefault(s=>s.Free && s.Spec.Own && s.Spec.Tenant==tenant && s.Spec.Name==name) is {} free)
        {
            if(job!=null)_=free.Run(job);
            ShowShell(free,true);
            return free;
        }
        if(!CanOpenShell())return null;
        var known=graph?.Tenant.Id==tenant?graph.Tenant:null;
        return await OpenShell(new ShellSpec(name,tenant,known?.Name??name,known?.Issuer??"",Guid.Empty,"","",Scripts.Ensure(null)){Own=true,Job=job});
    }

    async Task<ShellTab?> OpenShell(ShellSpec spec)
    {
        shellOpen=true;
        SizeShell(display.ShellHeight);
        DrawShells();
        UpdateLayout();
        var (columns,rows)=terminal.View.Fits;
        spec=spec with{Columns=columns,Rows=rows};
        ShellAdd.IsEnabled=false;
        try
        {
            var tab=await (StartShell??(s=>ShellTab.Open(s,ShellRecords)))(spec);
            Take(tab);
            ShowShell(tab,true);
            return tab;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Status.Text="PowerShell couldn’t be opened. Save the script and run it yourself.";
            DrawShells();
            return null;
        }
        finally{ShellAdd.IsEnabled=true;}
    }

    void Take(ShellTab tab)
    {
        tab.Access=GiveAccess;
        tab.Changed+=()=>ShellChanged(tab);
        // What a script did, but not what it showed or who it was for.
        var before=tab.State;
        Log.Info("PowerShell",$"Tab opened, {before}");
        tab.Changed+=()=>{
            if(tab.State==before)return;
            before=tab.State;
            if(before==ShellState.Failed)Log.Warn("PowerShell","Failed");else Log.Info("PowerShell",before.ToString());
        };
        shells.Add(tab);
    }

    // Tabs that went on while the app was closed.
    internal async Task ReturnShells()
    {
        foreach(var record in ShellRecord.Find(ShellRecords))
        {
            if(shells.Any(s=>s.Id==record.Id) || await ShellTab.Return(record) is not {} tab)continue;
            Take(tab);
            shownShell??=tab;
        }
        if(shells.Count==0)return;
        shellOpen=true;
        SizeShell(display.ShellHeight);
        ShowShell(shells.FirstOrDefault(s=>s.State==ShellState.Waiting)??shells[0],false);
        Status.Text=shells.Count==1?$"{ShellTitle(shells[0])} went on while the app was closed.":$"{shells.Count} PowerShell tabs went on while the app was closed.";
    }

    // A tab asks for access when a script needs it. It gets a token that ends by itself, never the sign-in.
    async Task<ShellAnswer> GiveAccess(ShellTab tab,string[] scopes,bool browser,CancellationToken ct)
    {
        if(!connections.TryGetValue((tab.Spec.Tenant,tab.Spec.Client),out var directory) || directory.Share==null)return new(0,Error:$"Connect the app to {tab.Spec.Name} first.");
        if(tab.Spec.Account!="" && directory.Person.Id!=tab.Spec.Account)return new(0,Error:"The app is signed in as someone else now. Close this tab and open a new one.");
        bool more=browser && directory.Missing(scopes).Length>0;
        if(more)Status.Text=$"{tab.Spec.Name} needs more access. Finish that in your browser.";
        var answer=await directory.Share(scopes,browser,ct);
        if(more)Status.Text=answer.Token==null?answer.Error!:"Access granted. The script goes on.";
        return answer;
    }

    // ---- Tasks ----

    static string HowMany(int count)=>count==1?"1 person":$"{count:N0} people";

    // An open tab of the same tenant and person that waits at its prompt. The one on screen comes first.
    ShellTab? FreeShell(Graph directory)=>
        shells.Where(s=>s.Free && s.Spec.Tenant==directory.Tenant.Id && s.Spec.Client==directory.ConnectedClient && s.Spec.Account==(directory.Person.Id??"")).OrderByDescending(s=>s==shownShell).FirstOrDefault();

    // Starts a script in the tab that is already open, or in a new one while that is busy. The inner task ends with the script.
    async Task<Task<ShellState>?> StartJob(Graph directory,ShellJob job)
    {
        if(FreeShell(directory) is {} free)
        {
            // The tab asks this connection for access, even when the pages connected again since.
            connections[(directory.Tenant.Id,directory.ConnectedClient)]=directory;
            var over=free.Run(job);
            ShowShell(free,true);
            return over;
        }
        return (await OpenShell(directory,job:job))?.Over;
    }

    // Runs a script the app wrote. Returns when it has ended.
    internal async Task<ShellState?> RunInTab(Graph directory,string title,string script,Dictionary<string,string?> parameters,string[] people)
    {
        if(await StartJob(directory,new(title){Script=script,Parameters=parameters,People=people,Conversion=true}) is not {} over)return null;
        Status.Text="Continue in PowerShell below. It shows the plan and asks before it changes anything.";
        return await over;
    }

    // A script that was saved first. When the app's own access isn't enough, Microsoft's sign-in opens from the tab.
    // Null when it didn't start. The inner task ends with the script.
    internal async Task<Task<ShellState>?> RunSaved(string path,string title)=>
        graph is {} directory?await StartJob(directory,new(title){File=path,Parameters=new(){["Apply"]=null}}):null;

    // The setup of an app registration, in a tab of its own. It sends the IDs back by itself.
    async Task<SetupRun> RunSetup(string name,Guid tenant,string title,string path,string pipe)
    {
        var tab=await OpenSetupTab(name,tenant,new(title){File=path,Parameters=new(){["TenantId"]=tenant.ToString(),["Guided"]=null,["ResultPipe"]=pipe}})??throw new InvalidDataException(Status.Text);
        return new(()=>tab.Process,tab.Over);
    }

    // ---- A script that was just saved ----

    (Guid Tenant,string Command)? savedScript;

    void OfferScript((Guid Tenant,string Command)? script)
    {
        savedScript=script;
        ScriptHere.Visibility=script==null?Visibility.Collapsed:Visibility.Visible;
    }

    // Offers to go on in the app. Called last, because every new message takes the offer away.
    internal void ScriptSaved(string path,params (string Name,string? Value)[] files)
    {
        if(graph!=null)OfferScript((graph.Tenant.Id,"& "+PowerShellHost.Quote(path)+string.Concat(files.Where(f=>f.Value!=null).Select(f=>$" -{f.Name} {PowerShellHost.Quote(f.Value!)}"))));
    }

    // Only puts the command at the prompt. Whoever saved it wanted to read it first.
    async void OpenSavedScript(object sender,RoutedEventArgs e)
    {
        if(graph is not {} directory || savedScript is not {} script || script.Tenant!=directory.Tenant.Id)return;
        OfferScript(null);
        var tab=FreeShell(directory);
        if(tab!=null)ShowShell(tab,true);
        else tab=await OpenShell(directory);
        if(tab==null)return;
        Status.Text=await tab.Command(script.Command,false)?"Press Enter in PowerShell below to run it. A script that makes changes only shows a preview, unless you add -Apply.":"PowerShell didn’t get ready. Try again.";
    }

    // Two changes to the same person at once can undo each other.
    string? BeingConverted(Graph directory,IEnumerable<string?> who)
    {
        var busy=shells.Where(s=>s.Spec.Tenant==directory.Tenant.Id).SelectMany(s=>s.Job is {Conversion:true} job?job.People:[]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if(busy.Count==0)return null;
        int count=who.Count(w=>w!=null && busy.Contains(w));
        return count==0?null:"A conversion in PowerShell is still working on "+(count==1?"one of these people":$"{count:N0} of these people")+". Finish it first.";
    }

    internal bool Overlaps(Graph directory,IEnumerable<string?> who)
    {
        if(BeingConverted(directory,who) is not {} reason)return false;
        Status.Text=reason;
        if(Answering==null)ShowNotice("Someone is being converted",reason);
        return true;
    }

    // ---- The bar ----

    static string ShellTitle(ShellTab tab)=>tab.Job is {} job?$"{tab.Spec.Name}: {job.Title}":tab.Spec.Name;

    // Until the next command, a tab shows how its last script ended.
    static ShellState Face(ShellTab tab)=>tab is {State:ShellState.Ready,Job:null,Last:{} last}?last:tab.State;

    (string Text,Tone Tone) Said(ShellTab tab)=>Face(tab) switch
    {
        ShellState.Starting=>("Starting",Tone.Plain),ShellState.Ready=>("Ready",Tone.Plain),ShellState.Running=>("Running",Tone.Good),ShellState.Waiting=>("Waiting for you",Tone.Warn),
        ShellState.Finished=>("Finished",Tone.Good),ShellState.Failed=>("Failed",Tone.Bad),_=>("Stopped",Tone.Plain)
    };

    static readonly Dictionary<ShellState,Brush> Dots=new(){
        [ShellState.Starting]=Frozen("#8FA6AF"),[ShellState.Ready]=Frozen("#8FA6AF"),[ShellState.Running]=Frozen("#5FD3C4"),[ShellState.Waiting]=Frozen("#FFC24D"),
        [ShellState.Finished]=Frozen("#7BE0B0"),[ShellState.Failed]=Frozen("#FF8A7A"),[ShellState.Stopped]=Frozen("#8FA6AF")};

    void ShellChanged(ShellTab tab)
    {
        if(!shells.Contains(tab))return;
        if(!tab.Working && stubborn==tab)stubborn=null;
        // Typing exit closes the tab, as in any terminal.
        if(tab.State==ShellState.Finished){_=RemoveShell(tab);return;}
        if(!tab.Live)ForgetConnections();
        DrawShells();
        if(Face(tab) is not (ShellState.Waiting or ShellState.Finished or ShellState.Failed or ShellState.Stopped))return;
        // Heard by a screen reader, also when the panel is closed.
        AutomationProperties.SetName(ShellNews,$"{ShellTitle(tab)}. {Said(tab).Text}. {(tab.State==ShellState.Waiting?tab.Screen.LastLine():tab.Note)}");
        (UIElementAutomationPeer.FromElement(ShellNews)??UIElementAutomationPeer.CreatePeerForElement(ShellNews))?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    ShellHead HeadOf(ShellTab tab)
    {
        if(heads.TryGetValue(tab,out var known))return known;
        var dot=new Ellipse{Width=8,Height=8,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,1,8,0)};
        var name=new TextBlock{FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis};
        var detail=new TextBlock{Margin=new Thickness(7,0,0,0),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,Opacity=.82};
        var close=new Button{Style=(Style)Resources["ShellClose"],Content="\uE8BB",Focusable=false,ToolTip="Close this tab"};
        AutomationProperties.SetName(close,"Close tab");
        close.Click+=async(_,_)=>await CloseShell(tab);
        DockPanel.SetDock(close,Dock.Right);
        DockPanel.SetDock(dot,Dock.Left);
        DockPanel.SetDock(name,Dock.Left);
        var stripe=new Rectangle{Height=3,VerticalAlignment=VerticalAlignment.Top,Fill=new SolidColorBrush(TenantColor(tab.Spec.Tenant))};
        var row=new DockPanel{Margin=new Thickness(12,4,6,0)};
        foreach(var part in new UIElement[]{close,dot,name,detail})row.Children.Add(part);
        var face=new Grid();
        face.Children.Add(row);
        face.Children.Add(stripe);
        var item=new ListBoxItem{Content=face,Tag=tab,Style=(Style)Resources["ShellTab"]};
        item.PreviewMouseDown+=async(_,e)=>{if(e.ChangedButton==MouseButton.Middle){e.Handled=true;await CloseShell(tab);}};
        return heads[tab]=new(item,dot,stripe,name,detail);
    }

    void DrawShells()
    {
        settingShell=true;
        foreach(var gone in heads.Keys.Except(shells).ToArray()){ShellTabs.Items.Remove(heads[gone].Item);heads.Remove(gone);}
        Dictionary<string,int> numbers=[];
        foreach(var tab in shells)
        {
            var head=HeadOf(tab);
            if(!ShellTabs.Items.Contains(head.Item))ShellTabs.Items.Add(head.Item);
            string label=tab.Spec.Name;
            // Two tenants can have the same name. Then the domain tells them apart.
            if(shells.Any(s=>s.Spec.Name==label && s.Spec.Tenant!=tab.Spec.Tenant && tab.Spec.Domain!=""))label+=$" ({tab.Spec.Domain.Split('.')[0]})";
            int n=numbers[label]=numbers.GetValueOrDefault(label)+1;
            if(n>1)label+=" "+n;
            head.Name.Text=label;
            head.Detail.Text=tab.Job?.Title??"";
            head.Dot.Fill=Dots[Face(tab)];
            head.Item.ToolTip=string.Join('\n',new[]{tab.Spec.TenantName,tab.Spec.Domain,tab.Spec.Tenant.ToString(),tab.Spec.Own?"Scripts here sign in by themselves":tab.Spec.User==""?"":"Signed in as "+tab.Spec.User}.Where(t=>t!=""));
            AutomationProperties.SetName(head.Item,$"{label} {head.Detail.Text}. {Said(tab).Text}");
        }
        if(shownShell==null || !shells.Contains(shownShell))shownShell=shells.LastOrDefault();
        ShellTabs.SelectedItem=shownShell==null?null:heads[shownShell].Item;
        settingShell=false;
        terminal.View.Tab=shownShell;
        AutomationProperties.SetName(terminal.View,shownShell==null?"PowerShell":"PowerShell, "+ShellTitle(shownShell));
        AutomationProperties.SetHelpText(terminal.View,"Press F6 to leave.");

        bool any=shells.Count>0;
        ShellArea.Visibility=ShellGrip.Visibility=shellOpen?Visibility.Visible:Visibility.Collapsed;
        ShellTabs.Visibility=any?Visibility.Visible:Visibility.Collapsed;
        // A pop-up is about one task, so it doesn't open other tenants.
        ShellAdd.Visibility=any && !ShellPanel.Apart?Visibility.Visible:Visibility.Collapsed;
        // Nothing open yet: a button in the footer is enough, and the page keeps its room.
        ShellPanel.Visibility=any || shellOpen?Visibility.Visible:Visibility.Collapsed;
        ShellOpen.Visibility=any || shellOpen || helpDesk?Visibility.Collapsed:Visibility.Visible;
        ShellToggle.Content=shellOpen?"Hide   ↓":"Show   ↑";
        AutomationProperties.SetName(ShellToggle,shellOpen?"Hide PowerShell":"Show PowerShell");

        ShellChips.Children.Clear();
        if(shownShell is {} shown)
        {
            if(graph!=null && graph.Tenant.Id!=shown.Spec.Tenant)
            {
                var other=Chips.Make("Not the tenant above",Tone.Plain,$"This tab works in {shown.Spec.Name}. The page above shows {PlaceName(graph)}.");
                other.Margin=new Thickness(0,0,8,0);
                ShellChips.Children.Add(other);
            }
            if(shown.Live && !shown.Spec.Own && !connections.ContainsKey((shown.Spec.Tenant,shown.Spec.Client)))
            {
                var again=new Button{Style=(Style)Resources["ShellButton"],Content="Sign in",Margin=new Thickness(0,0,8,0),ToolTip=$"The app isn’t connected to {shown.Spec.Name} now. This tab loses its access within an hour of the last sign-in."};
                AutomationProperties.SetName(again,"Sign in to "+shown.Spec.Name);
                again.Click+=async(_,_)=>await Reconnect(shown);
                ShellChips.Children.Add(again);
            }
            var (text,tone)=Said(shown);
            ShellChips.Children.Add(Chips.Make(text,tone,shown.Note==""?null:shown.Note));
        }
        ShellStop.Visibility=shownShell?.Working==true?Visibility.Visible:Visibility.Collapsed;
        ShellStop.Content=stubborn==shownShell && stubborn!=null?"Force stop…":"Stop";
        DrawEmptyShell();
        FitShellTabs();
        PlacePopups();
    }

    // What an open panel shows before the first tab: one choice per tenant.
    void DrawEmptyShell()
    {
        if(shells.Count>0 || !shellOpen){if(ShellArea.Child!=terminal)ShellArea.Child=terminal;return;}
        var body=new StackPanel{Margin=new Thickness(30,20,26,16)};
        body.Children.Add(new TextBlock{Text="Open PowerShell, already signed in",Foreground=Brushes.White,FontSize=19,FontWeight=FontWeights.SemiBold});
        body.Children.Add(new TextBlock{Text="Every tenant gets its own tab, so you can work in several side by side.",Foreground=Frozen("#B9D3DA"),Margin=new Thickness(0,4,0,16),TextWrapping=TextWrapping.Wrap});
        var choices=new WrapPanel();
        foreach(var place in ShellPlaces())choices.Children.Add(PlaceButton(place,true));
        var add=new Button{Style=(Style)Resources["ShellButton"],Content=choices.Children.Count==0?"Connect a tenant…":"Another tenant…",Padding=new Thickness(16,10,16,11),Margin=new Thickness(0,0,10,10),VerticalAlignment=VerticalAlignment.Top};
        add.Click+=(_,_)=>ShowConnection(0);
        choices.Children.Add(add);
        body.Children.Add(choices);
        ShellArea.Child=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=body,Background=new SolidColorBrush(TerminalView.Ground),Focusable=false};
    }

    void FitShellTabs()
    {
        if(shells.Count==0)return;
        // A narrow window leaves the room to the tabs. The icon still says what this is.
        ShellWord.Visibility=ShellHeadBar.ActualWidth<1000?Visibility.Collapsed:Visibility.Visible;
        ShellRight.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        ShellLeft.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        double room=ShellHeadBar.ActualWidth-ShellRight.DesiredSize.Width-ShellLeft.DesiredSize.Width-54;
        // Every tab gets what it needs. When that is too much, they all get the same share.
        double Needs(ShellTab tab)
        {
            var head=heads[tab];
            head.Name.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            head.Detail.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            return Math.Clamp(head.Name.DesiredSize.Width+(tab.Job!=null?head.Detail.DesiredSize.Width:0)+70,96,260);
        }
        var needs=shells.ToDictionary(t=>t,Needs);
        double share=room/shells.Count,over=needs.Values.Sum()-room;
        if(over>0)
        {
            // Small tabs keep their size, and the large ones share the rest.
            var large=shells.Where(t=>needs[t]>share).ToArray();
            double rest=(room-shells.Except(large).Sum(t=>needs[t]))/Math.Max(1,large.Length);
            foreach(var tab in large)needs[tab]=Math.Max(64,rest);
        }
        foreach(var tab in shells)heads[tab].Item.Width=needs[tab];
        ShellTabs.MaxWidth=Math.Max(64,room);
    }

    void PickShell(object sender,SelectionChangedEventArgs e)
    {
        if(settingShell || ShellTabs.SelectedItem is not ListBoxItem{Tag:ShellTab tab})return;
        ShowShell(tab,false);
    }

    void ShellTabKeys(object sender,KeyEventArgs e)
    {
        if(shownShell is not {} tab)return;
        if(e.Key==Key.Delete){e.Handled=true;_=CloseShell(tab);}
        else if(e.Key is Key.Enter or Key.Space){e.Handled=true;ShowShell(tab,true);}
    }

    // Clicking a tab opens the panel, too.
    void ShellTabClicked(object sender,MouseButtonEventArgs e)
    {
        if(shownShell is {} tab && ItemsControl.ContainerFromElement(ShellTabs,(DependencyObject)e.OriginalSource)!=null)ShowShell(tab,true);
    }

    void ShowShell(ShellTab tab,bool focus)
    {
        shownShell=tab;
        if(!shellOpen){shellOpen=true;SizeShell(display.ShellHeight);}
        DrawShells();
        heads[tab].Item.BringIntoView();
        if(focus)_=Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>terminal.View.Focus());
    }

    internal void ToggleShell(object sender,RoutedEventArgs e)
    {
        if(!ShellPanel.IsEnabled)return;
        shellOpen=!shellOpen;
        if(shellOpen)SizeShell(display.ShellHeight);
        DrawShells();
        if(shellOpen && shownShell!=null)_=Dispatcher.BeginInvoke(DispatcherPriority.Input,()=>terminal.View.Focus());
    }

    // ---- Ending ----

    async void StopShell(object sender,RoutedEventArgs e)
    {
        if(shownShell is not {Working:true} tab)return;
        if(stubborn==tab)
        {
            if(!Ask($"Force {ShellTitle(tab)} to stop?","It didn’t react to Stop. Forcing it can leave a change half done"+(tab.Job?.Conversion==true?". The journal shows how far it got.":"."),"Force stop"))return;
            await RemoveShell(tab);
            return;
        }
        tab.Stop();
        await Task.WhenAny(tab.Job==null?tab.Ended:tab.Over,Task.Delay(4000));
        if(!shells.Contains(tab) || !tab.Working)return;
        stubborn=tab;
        DrawShells();
    }

    internal async Task CloseShell(ShellTab tab)
    {
        if(tab.Working && !Ask($"Stop {ShellTitle(tab)}?",tab.State==ShellState.Waiting?"It is waiting for your answer. Closing the tab ends the script.":
            "The script is still running. Closing the tab ends it"+(tab.Job?.Conversion==true?", and someone can be left halfway. The journal shows how far it got.":"."),"Stop and close"))return;
        await RemoveShell(tab);
    }

    async Task RemoveShell(ShellTab tab)
    {
        if(!shells.Remove(tab))return;
        if(stubborn==tab)stubborn=null;
        if(shells.Count==0)shellOpen=false;
        ForgetConnections();
        DrawShells();
        await tab.End();
    }

    // Disconnecting signs out everything of that tenant, so its tabs close with it.
    internal async Task<bool> LeaveTenant(Graph directory)
    {
        // Setups of this tenant, too. They can still be signed in.
        var tabs=shells.Where(s=>s.Spec.Tenant==directory.Tenant.Id && (s.Spec.Own || s.Spec.Client==directory.ConnectedClient)).ToArray();
        var busy=tabs.Where(t=>t.Working).ToArray();
        if(busy.Length>0 && !Ask($"Disconnect from {PlaceName(directory)}?",$"{(busy.Length==1?"This script is":"These scripts are")} still running and will be stopped:\n\n{string.Join('\n',busy.Select(b=>b.Job?.Title??"PowerShell"))}","Stop and disconnect"))return false;
        foreach(var tab in tabs)await RemoveShell(tab);
        connections.Remove((directory.Tenant.Id,directory.ConnectedClient));
        return true;
    }

    // True when the app may close.
    internal bool LeaveShells()
    {
        var busy=shells.Where(s=>s.Working).ToArray();
        bool keep=true;
        if(busy.Length>0 && !Leaving)
        {
            if(LeavingChoice(busy) is not {} chosen)return false;
            keep=chosen;
        }
        var ending=shells.Where(s=>!keep || !s.Working).ToArray();
        foreach(var tab in shells.Except(ending))tab.Dispose();
        // Away from this thread, because it waits here for the goodbye to be sent.
        Task.WaitAll(ending.Select(t=>Task.Run(t.End)).ToArray(),TimeSpan.FromSeconds(3));
        shells.Clear();
        return true;
    }

    internal Func<ShellTab[],bool?>? ChooseToLeave {get;set;}
    bool? LeavingChoice(ShellTab[] busy)
    {
        if(ChooseToLeave!=null)return ChooseToLeave(busy);
        var (dialog,result)=LeavingDialog(busy);
        dialog.Owner=this;
        FitDialog(dialog);
        dialog.ShowDialog();
        return result();
    }

    // True keeps the scripts going, false stops them, null stays in the app.
    internal (Window Dialog,Func<bool?> Result) LeavingDialog(ShellTab[] busy)
    {
        bool? result=null;
        var body=new StackPanel{Margin=new Thickness(24,20,24,22)};
        var dialog=new Window{Title="PowerShell is still running",ShowInTaskbar=false,Width=560,WindowStartupLocation=WindowStartupLocation.CenterOwner,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,FontFamily=FontFamily,FontSize=14,Foreground=Foreground,Background=Brushes.White,Content=body};
        bool one=busy.Length==1;
        body.Children.Add(new TextBlock{Text="BEFORE YOU CLOSE THE APP",Style=(Style)Resources["Label"]});
        body.Children.Add(new TextBlock{Text=one?"A script is still running":$"{busy.Length} scripts are still running",Style=(Style)Resources["Title"],TextWrapping=TextWrapping.Wrap});
        var list=new StackPanel();
        foreach(var tab in busy)
        {
            var (text,tone)=Said(tab);
            var chip=Chips.Make(text,tone);
            chip.Margin=new Thickness(12,0,0,0);
            DockPanel.SetDock(chip,Dock.Right);
            var words=new StackPanel();
            words.Children.Add(new TextBlock{Text=tab.Job?.Title??"PowerShell",FontWeight=FontWeights.SemiBold,TextTrimming=TextTrimming.CharacterEllipsis});
            words.Children.Add(new TextBlock{Text=$"{tab.Spec.Name}  ·  {(tab.Spec.Domain==""?tab.Spec.Tenant:tab.Spec.Domain)}",FontSize=13,Foreground=Muted,TextTrimming=TextTrimming.CharacterEllipsis});
            var line=new DockPanel();
            line.Children.Add(new Rectangle{Width=4,RadiusX=2,RadiusY=2,Fill=new SolidColorBrush(TenantColor(tab.Spec.Tenant)),Margin=new Thickness(0,2,12,2)});
            line.Children.Add(chip);
            line.Children.Add(words);
            list.Children.Add(new Border{Padding=new Thickness(12,9,12,10),BorderBrush=Frozen("#E6EEF3"),BorderThickness=new Thickness(0,0,0,tab==busy[^1]?0:1),Child=line});
        }
        body.Children.Add(new Border{BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Margin=new Thickness(0,14,0,0),Child=new ScrollViewer{MaxHeight=230,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list,Focusable=false}});
        void Say(string text)=>body.Children.Add(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,LineHeight=21,Margin=new Thickness(0,12,0,0)});
        bool waiting=busy.All(b=>b.State==ShellState.Waiting);
        Say(waiting?$"{(one?"It waits":"They wait")} for your answer. You can close the app and answer when you open it again.":
            $"{(one?"It can":"They can")} go on without the app. Open the app again to see how {(one?"it":"they")} did.");
        if(!waiting && busy.Any(b=>!b.Spec.Own))Say($"The app renews the sign-in, so without it a script stops after about an hour.{(busy.Any(b=>b.Job?.Conversion==true)?" The journal of a conversion shows how far it got.":"")}");
        var buttons=new DockPanel{Margin=new Thickness(0,20,0,0),LastChildFill=false};
        Button Add(string text,object style,Dock side,Action run)
        {
            var button=new Button{Content=text,Style=(Style)Resources[style],Margin=side==Dock.Right?new Thickness(10,0,0,0):new Thickness()};
            DockPanel.SetDock(button,side);
            button.Click+=(_,_)=>run();
            buttons.Children.Add(button);
            return button;
        }
        Add("Keep running and close",typeof(Button),Dock.Right,()=>{result=true;dialog.Close();});
        Add(one?"Stop it and close":"Stop them and close","Quiet",Dock.Right,()=>{result=false;dialog.Close();});
        var stay=Add("Cancel","Quiet",Dock.Left,dialog.Close);
        stay.IsCancel=true;
        body.Children.Add(buttons);
        dialog.Loaded+=(_,_)=>stay.Focus();
        return (dialog,()=>result);
    }
}
