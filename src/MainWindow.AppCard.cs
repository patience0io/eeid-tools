using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace Eeid;

public partial class MainWindow
{
    // Details read in the background for the apps that were opened. A new inventory starts over.
    sealed class AppReads
    {
        internal readonly Dictionary<Guid,ApiNames?> Apis=[],Objects=[];
        internal readonly Dictionary<string,AccessCount?> Access=[];
        internal readonly Dictionary<string,AppClaims?> Claims=[];
        internal readonly Dictionary<string,RoleGrant[]> Grants=[];
        internal readonly Dictionary<string,DelegatedGrant[]> Delegated=[];
        internal readonly Dictionary<string,string> Problems=[];
        internal readonly HashSet<string> Loading=[];
        internal readonly CancellationTokenSource Stop=new();
    }

    AppReads appReads=new();
    InventoryItem? drawnApp;

    void ResetAppReads()
    {
        appReads.Stop.Cancel();
        appReads=new();
    }

    static Guid Enterprise(InventoryItem row)=>Guid.TryParse(row.Fields.GetValueOrDefault("Enterprise object"),out var id)?id:default;
    static bool Registered(InventoryItem row)=>Guid.TryParse(row.Fields.GetValueOrDefault("Application object"),out _);

    // Who owns an app, in the words the page and its filter use.
    internal static string OwnerOf(InventoryItem row)=>row.SystemApp?"Microsoft":row.ToolApp?"EEID Tools":row.Fields.GetValueOrDefault("Ownership") switch{
        AppOwnership.Local=>"This tenant",AppOwnership.External=>"Another publisher",_=>"Owner unknown"};

    void DrawApp(InventoryItem? row)
    {
        if(drawnApp!=row)AppScroll.ScrollToTop();
        drawnApp=row;
        AppChips.Children.Clear();
        AppSections.Children.Clear();
        AppName.Text=row?.Name??(explorerRows.Length>0 && explorerRows.All(i=>i.SystemApp)?"Microsoft applications hidden":explorerRows.Length>0?"No app matches":"No apps to show");
        AppMore.Visibility=row!=null && !helpDesk?Visibility.Visible:Visibility.Collapsed;
        ExpireStrip.Visibility=Visibility.Collapsed;
        DrawPower(row);
        UpdateFlowStrip(row);
        UpdateThemeStrip(row);
        UpdateMfaStrip(row);
        UpdateIdentityStrip(row);
        TestSignIn.Visibility=row is {SystemApp:false,DesktopClient:false} && (!helpDesk || !row.ToolApp)?Visibility.Visible:Visibility.Collapsed;
        TestSignIn.IsEnabled=LiveApp(row) && (helpDesk?TryChoices.Contains(row):CanTest(row!));
        TestSignIn.ToolTip=TestSignIn.IsEnabled?helpDesk?"Open the app the way a customer does.":"Choose what to test and open it in your browser.":
            refreshNeeded?"Refresh the inventory before testing.":row?.Fields.GetValueOrDefault("Enabled")=="false"?
            "Sign-in to this app is off.":"Link a user flow or add a web address first.";
        AppReport.Visibility=row!=null && !helpDesk && !row.ExtensionStore?Visibility.Visible:Visibility.Collapsed;
        AppMfa.Visibility=MfaStrip.Visibility;
        if(row==null){FrameSummary();return;}
        DrawAppChips(row);
        DrawExpiring(row);
        FrameSummary();
        DrawSections(row);
    }

    void DrawAppChips(InventoryItem row)
    {
        void Add(string text,Tone tone=Tone.Plain,string? hint=null)
        {
            var chip=Chips.Make(text,tone,hint);
            chip.Margin=new Thickness(0,0,6,6);
            AppChips.Children.Add(chip);
        }
        if(row.Deactivated)Add("Deactivated",Tone.Warn,"The app registration is deactivated, so the app is off in every tenant that uses it.");
        else if(row.Fields.GetValueOrDefault("Enabled") is {} enabled && enabled!="")
            Add(enabled=="true"?"Enabled":"Disabled",enabled=="true"?Tone.Good:Tone.Warn,enabled=="true"?"Sign-in to this app is turned on.":"Nobody can sign in to this app until it is turned on.");
        Add(row.Kind,Tone.Plain,row.Parts.Why==""?null:row.Parts.Why);
        string owner=OwnerOf(row);
        Add(owner,Tone.Plain,owner switch{"This tenant"=>"The app is registered in this tenant.","Another publisher"=>"The app is registered in another tenant. Its settings are managed there.",
            "Microsoft"=>"You can view this app here, but not change it.","EEID Tools"=>row.Fields.GetValueOrDefault("Tool purpose")??"Created for this app.",_=>"Entra doesn’t say which tenant registered this app."});
        if(NativeOn(row))Add("Native sign-in APIs",Tone.Plain,"The app is allowed to show its own sign-in screens. Check what it really uses.");
    }

    // Entra has two switches: sign-in for this tenant, and the registration itself. Only the first one is changed here.
    void DrawPower(InventoryItem? row)
    {
        bool own=!helpDesk && row is {SystemApp:false,DesktopClient:false} && Enterprise(row)!=default,off=row?.Fields.GetValueOrDefault("Enabled")=="false";
        AppPower.Visibility=own?Visibility.Visible:Visibility.Collapsed;
        AppPower.Header=off?"Turn on sign-in…":"Turn off sign-in…";
        AppPower.IsEnabled=own && LiveApp(row);
        AppExport.Visibility=!helpDesk && row is {SystemApp:false}?Visibility.Visible:Visibility.Collapsed;
        AppExport.IsEnabled=CanExport(row);
        PowerStrip.Visibility=own && (off || row!.Deactivated)?Visibility.Visible:Visibility.Collapsed;
        if(PowerStrip.Visibility!=Visibility.Visible)return;
        PowerChip.Content=Chips.Make(row!.Deactivated?"Deactivated":"Off",Tone.Warn);
        PowerSummary.Text=row.Deactivated?"Nobody can sign in. The app registration is deactivated. Reactivate it in Entra."+(off?" Sign-in for this tenant is off too.":""):
            "Nobody can sign in to this app. Its settings and assignments are kept.";
        TurnOn.Content=off?"Turn on sign-in":"Open in Entra";
        TurnOn.IsEnabled=!off || LiveApp(row);
    }

    void TurnOnApp(object sender,RoutedEventArgs e)
    {
        if(drawnApp?.Fields.GetValueOrDefault("Enabled")=="false")ChangePower(sender,e);else OpenInEntra(sender,e);
    }

    static bool NativeOn(InventoryItem app)=>app.Fields.GetValueOrDefault("Native authentication APIs") is {Length:>0} native && native is not ("none" or "Not returned");

    // Lines between the visible rows, without one above the first.
    void FrameSummary()
    {
        var rows=new[]{PowerStrip,AccessStrip,FlowStrip,ThemeStrip,MfaStrip,IdentityStrip,ExpireStrip}.Where(r=>r.Visibility==Visibility.Visible).ToArray();
        for(int i=0;i<rows.Length;i++)rows[i].BorderThickness=new Thickness(0,i==0?0:1,0,0);
        AppSummary.Visibility=rows.Length==0?Visibility.Collapsed:Visibility.Visible;
    }

    void DrawExpiring(InventoryItem row)
    {
        var due=row.Parts.Credentials.Where(c=>c.Expired || c.Soon).ToArray();
        if(due.Length==0 || helpDesk)return;
        ExpireStrip.Visibility=Visibility.Visible;
        int expired=due.Count(c=>c.Expired);
        ExpireChip.Content=expired>0?Chips.Make(expired==due.Length || expired>1?$"{expired} expired":"1 expired",Tone.Bad):Chips.Make(due.Length==1?"Expires soon":$"{due.Length} expire soon",Tone.Warn);
        ExpireSummary.Text=string.Join("\n",due.Take(3).Select(c=>$"{Named(c)} {(c.Expired?"expired":"expires")} {Day(c.Ends)}"))+(due.Length>3?$"\nand {due.Length-3} more":"");
    }

    static string Named(AppCredential item)=>item.Name==""?item.Kind:$"{item.Kind} “{item.Name}”";
    static string Day(DateTimeOffset? at)=>at?.ToLocalTime().ToString("d MMM yyyy")??"";

    void ShowExpiring(object sender,RoutedEventArgs e)
    {
        if(AppSections.Children.OfType<Expander>().FirstOrDefault(s=>Equals(s.Header,CredentialsTitle)) is not {} section)return;
        section.IsExpanded=true;
        AppScroll.UpdateLayout();
        section.BringIntoView();
    }

    const string CredentialsTitle="Certificates and secrets";

    void DrawSections(InventoryItem row)
    {
        string Value(string key)=>row.Fields.GetValueOrDefault(key)??"";
        string[] Lines(string key)=>Value(key).Split('\n',StringSplitOptions.RemoveEmptyEntries).Where(v=>v is not ("None listed" or "None explicitly listed")).ToArray();
        static string Count(int count,string one)=>count==1?"1 "+one:$"{count} {one}s";
        if(Value("Purpose") is {Length:>0} purpose)
        {
            Tip(AppSections,purpose+(Value("Detection")==""?"":" "+Value("Detection")));
            AppSections.Children.OfType<Border>().Last().Margin=new Thickness(0,0,0,12);
        }
        if(helpDesk){Fold(AppSections,"app.ids","IDs","",body=>Fact(body,"Client ID",row.Id,copy:true),open:true);return;}

        var parts=row.Parts;
        int roles=parts.Permissions.Count(p=>p.Application),scopes=parts.Permissions.Length-roles;
        if(!row.ExtensionStore && !row.FirstParty)
        {
            StackPanel? list=null;
            Expander? fold=null;
            fold=Fold(AppSections,"app.permissions","API permissions",roles+scopes==0?"None":string.Join(", ",new[]{roles==0?"":$"{roles} application",scopes==0?"":$"{scopes} delegated"}.Where(t=>t!="")),body=>{list=body;DrawPermissions(body,row);});
            fold.Expanded+=(_,e)=>{if(e.OriginalSource==fold)_=ReadPermissions(row,list!);};
            if(fold.IsExpanded)_=ReadPermissions(row,list!);

            bool saml=row.Kind=="SAML";
            var addresses=saml?Lines("Reply URLs"):[..Lines("Web redirects"),..Lines("SPA redirects"),..Lines("Public client redirects")];
            Fold(AppSections,"app.authentication","Authentication",addresses.Length==0?"None":Count(addresses.Length,saml?"reply URL":"redirect URL"),body=>{
                if(saml)
                {
                    Fact(body,"Entity ID",string.Join("\n",Lines("Identifier URIs").Concat(Lines("Service principal names").Where(n=>!Guid.TryParse(n,out _))).Distinct()));
                    Fact(body,"Reply URLs",Value("Reply URLs"));
                    Fact(body,"Sign-on URL",Value("Login URL"));
                    Fact(body,"Relay state",Value("SAML relay state"));
                    Fact(body,"Signing certificate",Value("Signing thumbprint"));
                }
                else
                {
                    Fact(body,"Web",Value("Web redirects"));
                    Fact(body,"Single-page app",Value("SPA redirects"));
                    Fact(body,"Mobile and desktop",Value("Public client redirects"));
                    if(addresses.Length==0)Fact(body,"Reply URLs",Value("Reply URLs"));
                    Fact(body,"Sign-in URL",Value("Login URL"));
                    Fact(body,"ID tokens",Turned(Value("ID token implicit grant"),"Can be returned straight to the browser"));
                    Fact(body,"Access tokens",Turned(Value("Access token implicit grant"),"Can be returned straight to the browser"));
                    Fact(body,"Public client flows",Turned(Value("Public client fallback"),"Allowed"));
                    Fact(body,"Native sign-in APIs",Value("Native authentication APIs") switch{"none"=>"Off","Not returned"=>"","all"=>"On",var other=>other});
                }
                Fact(body,"Sign-out URL",Value("Logout URL"));
                Fact(body,"Group claims",Value("Group claims"));
                Fact(body,"Accounts",OneAppReport.Accounts(Value("Audience")));
                if(body.Children.Count==0)Words(body,"Entra didn’t return any sign-in settings for this app.");
            });

            var due=parts.Credentials.Count(c=>c.Expired);
            var soon=parts.Credentials.Count(c=>c.Soon);
            object keys=due>0?Chips.Make($"{due} expired",Tone.Bad):soon>0?Chips.Make($"{soon} expiring",Tone.Warn):parts.Credentials.Length==0?"None":
                parts.Credentials.FirstOrDefault(c=>c.Ends!=null) is {} next?$"{parts.Credentials.Length}, next expires {Day(next.Ends)}":parts.Credentials.Length.ToString();
            Fold(AppSections,"app.credentials",CredentialsTitle,keys,body=>{
                foreach(var item in parts.Credentials)
                    Line(body,item.Name==""?item.Kind:item.Name,(item.Name==""?"":item.Kind+". ")+(item.Ends==null?"No end date":(item.Expired?"Expired ":"Expires ")+Day(item.Ends)),
                        item.Expired?Chips.Make("Expired",Tone.Bad):item.Soon?Chips.Make("Expires soon",Tone.Warn):Chips.Make("OK",Tone.Good));
                if(parts.Credentials.Length==0)Words(body,"This app has no certificates or client secrets.");
            });

            Fold(AppSections,"app.roles","App roles and exposed API",parts.Roles.Length+parts.Scopes.Length==0?"None":
                string.Join(", ",new[]{parts.Roles.Length==0?"":Count(parts.Roles.Length,"role"),parts.Scopes.Length==0?"":Count(parts.Scopes.Length,"scope")}.Where(t=>t!="")),body=>{
                foreach(var item in parts.Roles)Line(body,item.Name==""?item.Value:item.Name,item.Value,Chips.Make(item.On?"App role":"App role, off"));
                foreach(var item in parts.Scopes)Line(body,item.Value,item.Name,Chips.Make(item.On?"Scope":"Scope, off"));
                if(parts.Roles.Length+parts.Scopes.Length==0)Words(body,"This app defines no roles, and other apps can’t request access to it.");
            });

            var events=row.Related.Where(r=>r.Area is Graph.Listeners or Graph.ExtensionsArea).Distinct().ToArray();
            string? gap=inventory?.Issues.GetValueOrDefault(Graph.Listeners);
            Fold(AppSections,"app.events","Events and extensions",gap!=null?"Couldn’t be read":events.Length==0?"None":Count(events.Length,"item"),body=>{
                if(gap!=null)Words(body,gap);
                else if(events.Length==0)Words(body,"No event listener names this app. Listeners that apply to every app are under Sign-in.");
                foreach(var item in events)
                {
                    var link=Action(body,item.Name+"   →",()=>OpenRecord(item));
                    link.ToolTip=item.Area;
                }
            });
        }
        else if(row.ExtensionStore)Fold(AppSections,"app.attributes","Custom attributes",Lines("Custom attributes").Length is >0 and var number?number.ToString():"None",body=>Words(body,Value("Custom attributes") is {Length:>0} text?text:"None"),open:true);

        Fold(AppSections,"app.ids","IDs and ownership",OwnerOf(row),body=>{
            Fact(body,"Client ID",row.Id,copy:true);
            Fact(body,"App registration",Value("Application object"),copy:true);
            Fact(body,"Enterprise app",Value("Enterprise object"),copy:true);
            Fact(body,"Owner tenant",Value("Owner tenant"));
            Fact(body,"Registration name",Value("Registration name")==row.Name?"":Value("Registration name"));
            Fact(body,"Enterprise app name",Value("Enterprise name")==row.Name?"":Value("Enterprise name"));
            if(row.Kind!="SAML")Fact(body,"Application ID URIs",Value("Identifier URIs"));
            Fact(body,"App template",Value("Application template"));
        },open:row.SystemApp);
        if(!row.SystemApp)FoldAll(AppSections);
    }

    static string Turned(string value,string on)=>value.Equals("true",StringComparison.OrdinalIgnoreCase)?on:value.Equals("false",StringComparison.OrdinalIgnoreCase)?"Off":"";

    // A label and a value that can be selected. Blank values are left out.
    void Fact(Panel body,string label,string value,bool copy=false)
    {
        if(value=="" || value is "None listed" or "Unavailable")return;
        var row=new DockPanel{Margin=new Thickness(0,0,0,7)};
        var name=new TextBlock{Text=label,Foreground=Muted,FontSize=13,Width=148,Margin=new Thickness(0,1,8,0)};
        DockPanel.SetDock(name,Dock.Left);
        row.Children.Add(name);
        if(copy)
        {
            var button=new Button{Style=(Style)FindResource("Quiet"),Content=new TextBlock{Text="\uE8C8",FontFamily=Icons,FontSize=12},Padding=new Thickness(7,4,7,4),Margin=new Thickness(6,-2,0,0),ToolTip="Copy",VerticalAlignment=VerticalAlignment.Top};
            AutomationProperties.SetName(button,"Copy "+label);
            button.Click+=(_,_)=>CopyText(value,label+" copied.");
            DockPanel.SetDock(button,Dock.Right);
            row.Children.Add(button);
        }
        var text=new TextBox{Text=value,IsReadOnly=true,BorderThickness=new Thickness(0),Padding=new Thickness(0),Margin=new Thickness(-2,0,0,0),Background=Brushes.Transparent,TextWrapping=TextWrapping.Wrap};
        AutomationProperties.SetName(text,label);
        row.Children.Add(text);
        body.Children.Add(row);
    }

    // A name with a short description, and chips on the right.
    static void Line(Panel body,string title,string detail,params Border[] chips)
    {
        var row=new DockPanel{Margin=new Thickness(0,0,0,9)};
        var side=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Top};
        foreach(var chip in chips){chip.Margin=new Thickness(6,0,0,0);side.Children.Add(chip);}
        DockPanel.SetDock(side,Dock.Right);
        row.Children.Add(side);
        var text=new StackPanel{Margin=new Thickness(0,0,8,0)};
        text.Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.SemiBold});
        if(detail!="")text.Children.Add(new TextBlock{Text=detail,FontSize=13,Foreground=Muted,Margin=new Thickness(0,1,0,0)});
        row.Children.Add(text);
        AutomationProperties.SetName(row,string.Join(", ",new[]{title,detail}.Concat(chips.Select(c=>((TextBlock)c.Child).Text)).Where(t=>t!="")));
        body.Children.Add(row);
    }

    // Says the result in the status line, or in the pop-up that asked for it.
    void CopyText(string text,string done,TextBlock? said=null)
    {
        said??=Status;
        try{Clipboard.SetText(text.ReplaceLineEndings());said.Text=done;}
        catch(System.Runtime.InteropServices.ExternalException){said.Text="Clipboard unavailable. Try copying again.";}
    }

    // ---- Who can sign in ----

    void DrawAccessRow(InventoryItem? app)
    {
        bool shown=currentPage==NavApplications && !helpDesk && app is {SystemApp:false,DesktopClient:false};
        AccessStrip.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        ManageAccess.IsEnabled=shown && LiveApp(app) && Enterprise(app!)!=default;
        if(!shown)return;
        string required=app!.Fields.GetValueOrDefault("Assignment required")??"";
        AccessCount? count=null;
        bool known=required=="true" && appReads.Access.TryGetValue(app.Id,out count);
        bool nobody=count is {Groups:0,People:0};
        AccessChip.Content=required is "true" or "false"?Chips.Make("Assignment required: "+(required=="true"?"Yes":"No"),nobody?Tone.Warn:Tone.Plain):Chips.Make("Not reported");
        AccessSummary.Text=Enterprise(app)==default?"This app has no enterprise app in the tenant, so nobody can be assigned.":!ManageAccess.IsEnabled?"Refresh to see who can sign in.":
            required=="false"?"Anyone in the directory can sign in":required!="true"?"Entra didn’t say who can sign in. Open Manage access to read it.":
            !known?"Only people and groups you assign can sign in":count==null?"Only assigned people and groups can sign in. The list couldn’t be read.":count.Text;
        if(required=="true" && !known && ManageAccess.IsEnabled)_=ReadAccess(app);
    }

    async Task ReadAccess(InventoryItem app)
    {
        var reads=appReads;
        if(graph is not {} directory || !reads.Loading.Add("access "+app.Id))return;
        try
        {
            // Moving through the list quickly doesn't start a request for every row.
            await Task.Delay(200,reads.Stop.Token);
            if(!ReferenceEquals(InventoryList.SelectedItem,app))return;
            reads.Access[app.Id]=await directory.CountAccess(Enterprise(app),reads.Stop.Token);
        }
        catch(OperationCanceledException){return;}
        catch(Exception){reads.Access[app.Id]=null;}
        finally{reads.Loading.Remove("access "+app.Id);}
        if(reads==appReads && drawnApp==app){DrawAccessRow(app);FrameSummary();}
    }

    // ---- API permissions ----

    void DrawPermissions(StackPanel body,InventoryItem row)
    {
        body.Children.Clear();
        var reads=appReads;
        bool read=reads.Grants.TryGetValue(row.Id,out var granted);
        string? problem=reads.Problems.GetValueOrDefault(row.Id);
        if(row.Parts.Permissions.Length==0 && (!read || granted!.Length==0))
        {
            Words(body,Registered(row)?"This app doesn’t request access to any API.":"The app’s own registration lists what it requests, and that isn’t in this tenant.");
            if(!read && problem==null)return;
        }
        if(!read && problem==null){Words(body,"Reading permission names…");return;}
        var groups=PermissionGroup.Build(row.Parts.Permissions,id=>reads.Apis.GetValueOrDefault(id),granted,reads.Delegated.GetValueOrDefault(row.Id),id=>reads.Objects.GetValueOrDefault(id));
        foreach(var group in groups)
        {
            var title=new TextBlock{FontWeight=FontWeights.SemiBold,Foreground=Teal,Margin=new Thickness(0,body.Children.Count==0?0:8,0,8)};
            title.Inlines.Add(new Run(group.Api));
            if(group.Note!="")title.Inlines.Add(new Run("   "+group.Note){Foreground=Amber,FontWeight=FontWeights.Normal,FontSize=13});
            body.Children.Add(title);
            foreach(var item in group.Rows)Line(body,item.Name,item.Title,Chips.Make(item.Application?"Application":"Delegated",Tone.Plain,item.Application?"Works without a signed-in user.":"Acts for the signed-in user."),Chips.Make(item.Consent,item.Tone));
        }
        if(problem!=null)
        {
            Tip(body,problem,warn:true);
            Action(Actions(body,10),"Try again",()=>{reads.Problems.Remove(row.Id);_=ReadPermissions(row,body);});
        }
        else if(row.Parts.Permissions.Any(p=>!p.Application) && !reads.Delegated.ContainsKey(row.Id))
        {
            var button=Action(Actions(body,4),"Check consent",()=>_=CheckConsent(row,body));
            button.ToolTip="Delegated consent needs Directory.Read.All. The app asks for it only here.";
        }
    }

    async Task ReadPermissions(InventoryItem row,StackPanel body)
    {
        var reads=appReads;
        if(graph is not {} directory || Enterprise(row)==default && row.Parts.Permissions.Length==0 || reads.Grants.ContainsKey(row.Id) || reads.Problems.ContainsKey(row.Id) || !reads.Loading.Add("permissions "+row.Id))return;
        DrawPermissions(body,row);
        try
        {
            await Task.Delay(120,reads.Stop.Token);
            if(!ReferenceEquals(InventoryList.SelectedItem,row))return;
            foreach(var api in row.Parts.Permissions.Select(p=>p.Api).Distinct())
                if(!reads.Apis.ContainsKey(api))
                {
                    var names=await directory.ReadApi(api,client:true,reads.Stop.Token);
                    reads.Apis[api]=names;
                    if(names!=null)reads.Objects[names.Object]=names;
                }
            var grants=Enterprise(row)==default?[]:await directory.AppGrants(Enterprise(row),reads.Stop.Token);
            foreach(var resource in grants.Select(g=>g.Resource).Distinct())
                if(!reads.Objects.ContainsKey(resource))reads.Objects[resource]=await directory.ReadApi(resource,client:false,reads.Stop.Token);
            reads.Grants[row.Id]=grants;
        }
        catch(OperationCanceledException){return;}
        catch(Exception){reads.Problems[row.Id]="Permission names couldn’t be read. Check Application.Read.All and your connection.";}
        finally{reads.Loading.Remove("permissions "+row.Id);}
        if(reads==appReads && drawnApp==row)DrawPermissions(body,row);
    }

    async Task CheckConsent(InventoryItem row,StackPanel body)
    {
        if(graph is not {} directory || running!=null || Enterprise(row)==default)return;
        var reads=appReads;
        await Busy("Reading delegated consent…",async ct=>{
            try{reads.Delegated[row.Id]=await directory.DelegatedGrants(Enterprise(row),ct);Status.Text="Consent read. Nothing was changed.";}
            catch(OperationCanceledException){throw;}
            catch(Exception){Status.Text="Consent couldn’t be read. Check Directory.Read.All and your Entra role.";}
        });
        if(reads==appReads && drawnApp==row)DrawPermissions(body,row);
    }

    // ---- Menu ----

    void OpenAppMenu(object sender,RoutedEventArgs e)
    {
        AppMore.ContextMenu.PlacementTarget=AppMore;
        AppMore.ContextMenu.IsOpen=true;
    }

    void CopyClient(object sender,RoutedEventArgs e){if(drawnApp is {} row)CopyText(row.Id,"Client ID copied.");}

    internal static string EntraPage(InventoryItem row)=>"https://entra.microsoft.com/#view/"+(Registered(row)?"Microsoft_AAD_RegisteredApps/ApplicationMenuBlade/~/Overview/appId/"+row.Id:
        $"Microsoft_AAD_IAM/ManagedAppMenuBlade/~/Overview/objectId/{Enterprise(row)}/appId/{row.Id}");

    void OpenInEntra(object sender,RoutedEventArgs e)
    {
        if(drawnApp is not {} row)return;
        Status.Text=$"Opening Entra. If it shows another tenant, switch to {graph?.Tenant.Name} there first.";
        OpenWeb(EntraPage(row));
    }
}
