using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Eeid;

public partial class MainWindow
{
    // ---- Find users: inspect one person, or pull a report ----

    // A search for one person, on any page that needs it.
    class PersonSearch
    {
        internal string Text="",Note="";
        internal PersonMatch[]? Found;
        internal PersonMatch? Chosen;
    }

    sealed class FindPlan:PersonSearch
    {
        internal bool? One;
        internal Goal? Report;
        internal PersonProfile? Person;
        // The account that took over from a replaced one.
        internal Guid? Other;
        internal readonly Dictionary<string,string> Edits=[];
        internal readonly HashSet<Guid> Leave=[];
        internal readonly List<DirectoryChoice> Join=[];
        internal PersonFacts? Facts;
        internal SavedPart[]? Saved;
        internal void Forget(){Edits.Clear();Leave.Clear();Join.Clear();Facts=null;Saved=null;}
    }

    FindPlan find=new();
    // Lets checks answer a question that is normally shown in a dialog.
    internal Func<string,string,string,bool>? Answering {get;set;}
    bool Ask(string title,string message,string action)=>Answering?.Invoke(title,message,action)??ShowNotice(title,message,action);

    void FindTenantUsers(object sender,RoutedEventArgs e)=>StartFind();

    void StartFind(PersonMatch? person=null)
    {
        LearnUsernames();
        find=new(){One=person==null?null:true,Chosen=person,Found=person==null?null:[person]};
        var plan=new GuidePlan("Users","Find users",[
            new("Start","What do you want to do?","",body=>{
                Choice(body,"\uE77B","Inspect one user","See everything about one person, including custom attributes and groups. Change what you need to.",find.One==true,()=>{find.One=true;UpdateAccess();});
                Choice(body,"\uE9F9","Pull a report","List many users at once, and export the list as a CSV"+(helpDesk?".":" or a PowerShell script."),find.One==false,()=>{find.One=false;if(helpDesk)find.Report=Goal.TenantUsers;UpdateAccess();});
                if(graph==null)Tip(body,"You need a connected tenant to inspect a user or run a report."+(helpDesk?"":" Without one, you can still save a report as a PowerShell script."));
            }){Needs=()=>find.One==null?"Choose an option":find.One==false && helpDesk && graph==null?"Connect a tenant to continue":find.One==true && graph==null?"Connect a tenant to continue":null},
            ..PersonScreens(()=>find.One==true),
            ..ReportScreens()
        ]){Need=FindNeed,Closed=()=>find=new(),TenantChanged=ForgetFound};
        if(person!=null)plan.Current=plan.Included[1];
        OpenGuide(plan);
    }

    // Find, change and save one person. Update users uses the same steps.
    GuideScreen[] PersonScreens(Func<bool> included)=>[
        new("Find","Who are you looking for?","",body=>DrawPersonSearch(body,find)){Included=included,Leave=OpenPerson,Needs=()=>find.Chosen==null?find.Found is {Length:>0}?"Choose a person":"Search for a person":null},
        new("Details","","",DrawPerson){Included=included,Title=()=>find.Person?.Name??"This user couldn’t be opened",Needs=()=>PersonEdits().Issue,Move=PersonMove},
        new("Review","Save these changes?","Nothing has changed yet.",DrawPersonReview){Included=included,Move=()=>new("Save changes",()=>_=SavePersonChanges())}];

    // What was found belongs to the tenant it came from.
    void ForgetFound(bool cleared)
    {
        if(!cleared)return;
        find=new(){One=find.One,Report=find.Report};
        guide!.Current=guide.Included[0];
    }

    GuideScreen[] ReportScreens()=>[
        new("Report","Which report do you need?","Reports only read the tenant.",DrawReportChoice){Included=()=>find.One==false && !helpDesk,Needs=()=>find.Report==null?"Choose a report":null},
        new("Results","","Run the report to see the results here."){Included=()=>find.One==false,Page=ReportPage,Enter=ShowReportStep,Next="Finish"}];

    void StartReports(object sender,RoutedEventArgs e)=>OpenReportGuide(null);

    // From an app, the report starts with that app filled in.
    internal void OpenReportGuide(Guid? app)
    {
        find=new(){One=false,Report=app==null?null:Goal.AppSignIns};
        var plan=new GuidePlan(app==null?"Configuration":"Apps","Reports",ReportScreens()){Need=FindNeed,Closed=()=>find=new(),TenantChanged=ForgetFound};
        if(app!=null)plan.Current=plan.Included[1];
        OpenGuide(plan);
        if(app is {} id)ReportId.Text=id.ToString();
    }

    AccessNeed? FindNeed()
    {
        if(find.One==null)return null;
        if(find.One==false)return guide?.Current.Page==null?null:ReportNeed();
        // Access to change things is asked for when there is something to save.
        var (edits,groups,_)=guide?.Current.Name=="Review"?PersonEdits():([],[],null);
        return new("Inspect a user",["User.Read.All","GroupMember.Read.All","Application.Read.All"],Graph.SaveScopes(edits,groups.Length>0));
    }

    // ---- Report ----

    void DrawReportChoice(StackPanel body)
    {
        Choice(body,"\uE716","Everyone in the tenant","All accounts, including guests and disabled ones. You can include usernames.",find.Report==Goal.TenantUsers,()=>find.Report=Goal.TenantUsers);
        Choice(body,"\uE72E","People who signed in to an app","Successful sign-ins to one app, for up to 30 days.",find.Report==Goal.AppSignIns,()=>find.Report=Goal.AppSignIns);
    }

    void ShowReportStep()
    {
        var tool=ScriptExport.For(find.Report!.Value);
        if(!Equals(ReportKind.SelectedItem,tool))ReportKind.SelectedItem=tool;
        else if(report==null)ResetReport();
        Status.Text="Read-only reports   •   Treat exported directory data as private.";
    }

    // A row in any user report opens that person.
    async void InspectReportRow(object sender,RoutedEventArgs e)
    {
        if(graph==null || running!=null || ReportTable.SelectedItem is not ReportRow {Type:"user"} row)return;
        CloseGuide();
        ReportPage.Visibility=Visibility.Collapsed;
        StartFind(new(row.Id,row.DisplayName==""?row.Id.ToString():row.DisplayName,row.Mail==""?row.Principal:row.Mail,"",true));
        if(await OpenPerson() && guide!=null)ShowScreen(guide.Included.Single(s=>s.Name=="Details"));
    }

    // ---- Find ----

    void DrawPersonSearch(StackPanel body,PersonSearch search)
    {
        var row=new DockPanel();
        var go=new Button{Content="Search",Margin=new Thickness(10,0,0,0),IsDefault=false};
        go.Click+=(_,_)=>_=SearchPerson(search);
        DockPanel.SetDock(go,Dock.Right);
        row.Children.Add(go);
        var box=Input("Name, email, username or object ID",search.Text,text=>search.Text=text);
        box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;_=SearchPerson(search);}};
        row.Children.Add(box);
        Words(body,"Name, email, username or object ID",muted:false).FontWeight=FontWeights.SemiBold;
        body.Children.Add(row);
        Words(body,"For an email address, enter all of it. Part of a name is enough.",top:8);
        if(search.Note!="")Tip(body,search.Note,search.Found is not {Length:>0});
        if(search.Found is not {Length:>0} people)return;
        Heading(body,people.Length==1?"1 person":$"{people.Length} people");
        var grid=CardGrid(body,2);
        foreach(var person in people)
            Choice(grid,"\uE77B",person.Name,person.Replaced && person.SignIn==Graph.SetAsideAddress(person.Id)?"Nobody can sign in":person.SignIn,search.Chosen?.Id==person.Id,()=>search.Chosen=person,person.Replaced?"Replaced":person.Enabled?person.Kind:"Sign-in is off",person.Replaced || !person.Enabled);
    }

    async Task SearchPerson(PersonSearch plan)
    {
        if(graph is not {} directory || running!=null)return;
        var opened=guide;
        plan.Found=null;plan.Chosen=null;plan.Note="";
        if(plan.Text.Length<2){plan.Note="Enter at least two characters.";DrawScreen();return;}
        await Busy("Searching users…",async ct=>{
            var (found,more)=await directory.SearchPeople(plan.Text,ct);
            plan.Found=found;
            plan.Chosen=found.Length==1?found[0]:null;
            plan.Note=found.Length==0?"Nobody was found. A new account can take a minute to appear. For a password customer, enter the full sign-in email.":more?"More people match. Enter more of the name to narrow it down.":"";
            Status.Text="";
        });
        if(plan.Found==null && plan.Note=="")plan.Note=Status.Text;
        if(guide!=null && guide==opened)DrawScreen();
    }

    async Task<bool> OpenPerson()
    {
        if(find.Chosen is not {} chosen)return false;
        if(find.Person?.Id==chosen.Id)return true;
        await LoadPerson(chosen.Id);
        return find.Person!=null;
    }

    async Task LoadPerson(Guid id)
    {
        if(graph is not {} directory || running!=null)return;
        var plan=find;
        plan.Person=null;
        plan.Other=null;
        plan.Forget();
        await Busy("Reading this user…",async ct=>{
            if(customFields.Count==0)await ReadAttributes(ct,true);
            string note=customFields.Count==0?Status.Text:"";
            var person=await directory.ReadPerson(id,[..customFields.Values],ct);
            var other=person is {Replaced:true,Contact:{Length:>0} address}?await directory.ReplacedBy(id,address,ct):null;
            if(find!=plan || graph!=directory)return;
            (plan.Person,plan.Other)=(person,other);
            Status.Text=person==null?"This user no longer exists.":note;
        });
    }

    // ---- Details ----

    // The typed changes, ready to save. Text that matches the saved value is not a change.
    (PersonEdit[] Edits,GroupEdit[] Groups,string? Issue) PersonEdits()
    {
        if(find.Person is not {} person)return([],[],null);
        List<PersonEdit> edits=[];
        string? issue=null;
        foreach(var (name,text) in find.Edits)
        {
            var field=person.Custom.FirstOrDefault(f=>f.Name==name)??new UpdateField(-1,name);
            var (value,problem)=PersonProfile.Parse(field,Label(field),text);
            issue??=problem;
            if(problem==null && !Equals(value,person.Value(name)))edits.Add(new(field,person.Value(name),value));
        }
        return([..edits],[..person.Groups.Where(g=>find.Leave.Contains(g.Id)).Select(g=>new GroupEdit(g.Id,g.Name,false)),..find.Join.Select(g=>new GroupEdit(g.Id,g.Name,true))],issue);
    }

    static string Label(UpdateField field)=>field.Extension?field.Name[43..]:Friendly(field.Name);

    GuideMove PersonMove()
    {
        if(find.Person==null)return new("Back to search",()=>ShowScreen(guide!.Included[1]));
        var (edits,groups,_)=PersonEdits();
        int count=edits.Length+groups.Length;
        return count==0?new("Find someone else",()=>{find.Chosen=null;find.Found=null;find.Text="";ShowScreen(guide!.Included[1]);}):
            new(Counted("Save",count,"change")+"   →",null,"Discard changes",()=>{find.Edits.Clear();find.Leave.Clear();find.Join.Clear();DrawScreen();});
    }

    void SetEdit(string name,string text)
    {
        if(text==find.Person!.Text(name).Trim())find.Edits.Remove(name);
        else find.Edits[name]=text;
        foreach(var say in personNotes)say();
        CheckScreen();
    }

    // Keeps the words beside each section title current while someone types.
    readonly List<Action> personNotes=[];

    void PersonFold(Panel body,string key,string title,Func<object?> note,Action<StackPanel> draw,bool open=true,bool problem=false,bool inner=false)
    {
        var fold=Fold(body,"person."+key,title,note(),draw,open,problem,inner);
        personNotes.Add(()=>SayInside(fold,note()));
    }

    UpdateField FieldNamed(string name)=>find.Person!.Custom.FirstOrDefault(f=>f.Name==name)??new UpdateField(-1,name);
    bool Wrong(string name)=>find.Edits.TryGetValue(name,out var text) && PersonProfile.Parse(FieldNamed(name),"",text).Issue!=null;

    // What a closed section would hide: a wrong value, unsaved changes, or how much is filled in.
    object FieldsNote(string[] names)
    {
        if(names.Any(Wrong))return Chips.Make("Needs attention",Tone.Bad);
        int changed=names.Count(find.Edits.ContainsKey),filled=names.Count(n=>find.Person!.Text(n)!="");
        return changed>0?Unsaved(changed):filled==0?$"{names.Length} blank":filled==1?"1 value":$"{filled} values";
    }
    static Border Unsaved(int count)=>Chips.Make(count==1?"1 unsaved change":$"{count} unsaved changes",Tone.Warn);

    void FieldCell(Panel grid,UpdateField field,string note,bool locked)=>
        ValueCell(grid,field,Label(field),note,find.Edits.GetValueOrDefault(field.Name)??find.Person!.Text(field.Name),text=>SetEdit(field.Name,text),locked);

    static string FieldType(UpdateField field)=>field.Type switch{"Integer"=>"Whole number","Boolean"=>"True or false",_=>""};
    static string FieldHint(string name)=>name switch{"mobilePhone"=>"Contact only, not for codes","preferredLanguage"=>"Such as en-US","usageLocation"=>"Such as US",
        "employeeHireDate"=>"Such as 2026-01-31","otherMails"=>"Comma between addresses",_=>""};

    // A label above its box, two to a line.
    static void LabeledCell(Panel grid,string label,string note,FrameworkElement control,string? tip=null)
    {
        var cell=new StackPanel{Margin=new Thickness(6,4,6,8)};
        var top=new DockPanel{Margin=new Thickness(1,0,0,4)};
        if(note!="")
        {
            var hint=new TextBlock{Text=note,FontSize=12,Foreground=Muted,VerticalAlignment=VerticalAlignment.Bottom};
            DockPanel.SetDock(hint,Dock.Right);
            top.Children.Add(hint);
        }
        top.Children.Add(new TextBlock{Text=label,FontSize=13,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,ToolTip=tip});
        cell.Children.Add(top);
        cell.Children.Add(control);
        grid.Children.Add(cell);
    }

    void ValueCell(Panel grid,UpdateField field,string label,string note,string current,Action<string> set,bool locked=false)
    {
        FrameworkElement control;
        if(field.Type=="Boolean")
        {
            var box=Pick(label,["Not set","true","false"],current==""?"Not set":current,text=>set(text=="Not set"?"":text));
            box.IsEnabled=!locked;
            control=box;
        }
        else if(UpdateField.Choices.TryGetValue(field.Name,out var choices))
        {
            // A value this app doesn't know yet is shown as it is.
            var known=choices.Any(c=>c.Value==current) || current==""?choices:[..choices,(current,current)];
            var box=Pick(label,known.Select(c=>c.Text).Prepend("Not set"),current==""?"Not set":known.First(c=>c.Value==current).Text,
                text=>set(text=="Not set"?"":known.First(c=>c.Text==text).Value));
            box.IsEnabled=!locked;
            control=box;
        }
        else
        {
            var box=Input(label,current,set);
            box.IsReadOnly=locked;
            if(locked)box.Background=Frozen("#F1F6F9");
            control=box;
        }
        LabeledCell(grid,label,note,control,field.Extension?field.Name:null);
    }

    void DrawPerson(StackPanel body)
    {
        if(find.Person is not {} person){Tip(body,Status.Text==""?"Go back and search again.":Status.Text,true);return;}
        bool locked=person.Locked!=null;
        DrawPersonHeader(body,person);
        if(person.Replaced)DrawReplaced(body,person);
        if(find.Saved is {} saved)
        {
            var failed=saved.Where(s=>s.Problem!=null).ToArray();
            Tip(body,failed.Length==0?"Saved to Entra. This page shows the new values.":string.Join("\n",saved.Select(s=>$"{s.Name}: {s.Problem??"saved"}")),failed.Length>0);
        }
        if(person.Locked is {} why)Tip(body,why,true);

        personNotes.Clear();
        var page=new StackPanel{Margin=new Thickness(0,10,0,0)};
        body.Children.Add(page);
        var custom=person.Custom.Select(f=>f.Name).ToArray();
        PersonFold(page,"custom","Custom attributes",()=>custom.Length==0?"None found":FieldsNote(custom),inside=>{
            if(person.Custom.Length>0)
            {
                var grid=CardGrid(inside,2);
                foreach(var field in person.Custom)FieldCell(grid,field,FieldType(field),locked);
                return;
            }
            Words(inside,"None were found in this tenant’s b2c-extensions-app. Reading them needs Application.Read.All.");
            Action(Actions(inside,0),"Look again",async()=>{await LoadPerson(person.Id);DrawScreen();});
        },problem:custom.Any(Wrong));

        PersonFold(page,"common","Common attributes",()=>FieldsNote(PersonProfile.Editable),inside=>{
            foreach(var (title,names) in UpdateField.Groups)
                PersonFold(inside,"common."+title,title,()=>FieldsNote(names),group=>{
                    var grid=CardGrid(group,2);
                    foreach(var name in names)
                    {
                        bool fax=name=="faxNumber" && UpdateField.FaxRefused;
                        FieldCell(grid,new(-1,name),fax?"Entra only lets you read this":FieldHint(name),locked || fax);
                    }
                },open:names.Any(n=>person.Text(n)!="" || find.Edits.ContainsKey(n)),problem:names.Any(Wrong),inner:true);
        },problem:PersonProfile.Editable.Any(Wrong));

        PersonFold(page,"signin","Sign-in",()=>find.Edits.ContainsKey(PersonProfile.Username)?FieldsNote([PersonProfile.Username]):person.Kind,inside=>DrawPersonSignIn(inside,person,locked),problem:Wrong(PersonProfile.Username));
        PersonFold(page,"groups","Groups",()=>find.Leave.Count+find.Join.Count is >0 and var moves?Unsaved(moves):person.GroupIssue!=null?Chips.Make("Couldn’t be read",Tone.Warn):person.Groups.Length==0?"None":person.Groups.Length.ToString(),
            inside=>DrawPersonGroups(inside,person,locked));
        PersonFold(page,"more","Everything else",()=>"Object ID, dates and more",inside=>DrawPersonRecord(inside,person),open:false);
        FoldAll(page);
    }

    void DrawReplaced(StackPanel body,PersonProfile person)
    {
        var inside=new StackPanel();
        string text="**Another account replaced this one** when the person’s way to sign in changed. Nobody can sign in to this account.";
        // Only an account that kept the real address leads to the other one. Names aren't proof, so without it the page points to the logs.
        // Our own script and the portal's support script turn the account off. The portal itself can't.
        if(find.Other!=null)text+=" It still holds the contact email, so the other account may have none."+(person.Enabled?" Account Portal probably made the change.":"")+" [Open the other account](other)";
        else text+=" This page can’t tell which account that is. "+(person.Enabled?"Account Portal probably made the change. The **password_converted** event in its log has both object IDs.":
            "If Account Portal made the change, the **password_converted** event in its log has both object IDs. The conversion script of this app keeps them in its journal.");
        Rich(inside,text,links:new(){["other"]=()=>_=OpenOther()}).Margin=new Thickness(0);
        body.Children.Add(new Border{Background=AmberFill,CornerRadius=new CornerRadius(8),Padding=new Thickness(14,10,14,10),Margin=new Thickness(0,14,0,0),Child=inside});
    }

    async Task OpenOther()
    {
        if(find is not {Other:{} other,Person:{} from} || running!=null)return;
        var (edits,groups,issue)=PersonEdits();
        if(edits.Length+groups.Length>0 || issue!=null){Status.Text="Save or discard your changes first.";return;}
        find.Chosen=new(other,from.Name,from.Contact,"",true);
        await LoadPerson(other);
        if(guide!=null)DrawScreen();
    }

    void DrawPersonHeader(StackPanel body,PersonProfile person)
    {
        var tags=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
        if(person.Replaced)tags.Children.Add(Pill("Replaced",0,AmberFill,Amber,AmberFill));
        if(person.Administrator)tags.Children.Add(Pill("Administrator",0,AmberFill,Amber,AmberFill));
        // A replaced account still has a sign-in, but to an address that nobody can open.
        if(!person.Replaced)tags.Children.Add(Pill(person.Kind,0,Brushes.White,Muted,Frozen("#C3D0DA")));
        tags.Children.Add(person.Enabled?Pill("Sign-in on",0,Frozen("#DBF0EC"),Frozen("#0E5654"),Frozen("#DBF0EC")):Pill("Sign-in off",0,Frozen("#FCE8E6"),Frozen("#8C2318"),Frozen("#FCE8E6")));
        var card=FileSummary(person.SignIn==""?person.Name:person.SignIn,"Object ID   "+person.Id,"\uE77B");
        DockPanel.SetDock(tags,Dock.Right);
        ((DockPanel)card.Child).Children.Insert(0,tags);
        body.Children.Add(card);
    }

    void DrawPersonSignIn(StackPanel body,PersonProfile person,bool locked)
    {
        // Customers have an internal principal name too, but can't sign in with it.
        foreach(var identity in person.Identities.Where(i=>!i.Type.Equals("userName",StringComparison.OrdinalIgnoreCase) && (person.Kind=="Work account" || !i.Type.Equals("userPrincipalName",StringComparison.OrdinalIgnoreCase))))
            Row(body,PersonProfile.Method(identity.Type,identity.Issuer),identity.Type=="federated" && identity.Issuer!="mail"?identity.Issuer:"",Selectable(identity.Id));
        if(person.UsernameIssue is {} reason)Row(body,"Username",reason,new TextBlock{Text="Not available",Foreground=Muted});
        else if(Usernames==false && person.Alias==null && !find.Edits.ContainsKey(PersonProfile.Username))
        {
            Row(body,"Username","Turned off in this tenant",new TextBlock{Text="Not available",Foreground=Muted});
            if(!locked)UsernameNote(body);
        }
        else
        {
            var box=Input("Username",find.Edits.GetValueOrDefault(PersonProfile.Username)??person.Alias??"",text=>{
                if(text==(person.Alias??""))find.Edits.Remove(PersonProfile.Username);else find.Edits[PersonProfile.Username]=text;
                foreach(var say in personNotes)say();
                CheckScreen();
            });
            box.IsReadOnly=locked;
            Row(body,"Username",person.Alias==null?"A second way to sign in, such as alex123":Usernames==false?"Turned off in this tenant, so it doesn’t work for sign-in":"The customer signs in with this or their email",box);
        }
        if(find.Facts is {} facts)
        {
            Row(body,"Registered sign-in methods",facts.FactorIssue??"What this person can use to prove who they are",new TextBlock{Text=facts.FactorIssue!=null?"Unknown":facts.Factors.Length==0?"None registered":string.Join("\n",facts.Factors)});
            Row(body,"Last sign-in",facts.SignInIssue??"",new TextBlock{Text=facts.SignInIssue!=null?"Unknown":Local(facts.LastSignIn)??"No sign-in recorded"});
        }
        var actions=Actions(body,2);
        if(find.Facts==null)Action(actions,"Show second factors and last sign-in",()=>_=LoadFacts());
        if(person.Locked!=null || person.Kind=="Work account" || !CanSwitch)return;
        Action(actions,person.Enabled?"Turn off sign-in…":"Turn on sign-in…",()=>_=SwitchPerson(person));
    }

    // The help desk only sees this when its registration has the permission.
    bool CanSwitch=>!helpDesk || graph?.Missing([SignInSwitch.Permission]).Length==0;

    async Task LoadFacts()
    {
        if(graph is not {} directory || running!=null || find.Person is not {} person)return;
        var plan=find;
        await Busy("Reading sign-in methods and activity…",async ct=>{
            var facts=await directory.ReadFacts(person.Id,ct);
            if(find==plan)plan.Facts=facts;
            Status.Text="";
        });
        if(find==plan && guide!=null)DrawScreen();
    }

    void DrawPersonGroups(StackPanel body,PersonProfile person,bool locked)
    {
        if(person.GroupIssue is {} issue){Words(body,issue);return;}
        if(person.Groups.Length+find.Join.Count==0)Words(body,"Not in any group.");
        foreach(var group in person.Groups)
        {
            bool leaving=find.Leave.Contains(group.Id);
            ListLine(body,group.Name,group.Fixed??(leaving?"Will be removed":""),group.Role || locked?"":leaving?"Keep":"Remove",()=>{if(!find.Leave.Remove(group.Id))find.Leave.Add(group.Id);},leaving,group.Fixed==null);
        }
        foreach(var group in find.Join.ToArray())ListLine(body,group.Name,"Will be added","Undo",()=>find.Join.Remove(group));
        if(locked)return;
        body.Children.Add(new Border{Height=6});
        GroupPicker(body,id=>person.Groups.Any(g=>g.Id==id) || find.Join.Any(g=>g.Id==id),find.Join.Add);
    }

    // The rest of the account, for reading only. Blank properties are left out.
    void DrawPersonRecord(StackPanel body,PersonProfile person)
    {
        (string Name,string Value,string Meaning)[] facts=[
            ("Object ID",person.Id.ToString(),"Identifies this account in files and scripts"),
            ("Principal name",person.Text("userPrincipalName"),"Internal name. Customers don’t sign in with it"),
            ("Contact email",person.Text("mail"),"Can differ from the sign-in email"),
            ("Created",Local(person.Text("createdDateTime"))??"","Your local time"),
            ("Created by",person.Text("creationType") switch{"LocalAccount"=>"Local account","SelfServiceSignUp"=>"Self-service sign-up","Invitation"=>"Invitation","EmailVerified"=>"Email verification",var other=>other},"How the account was made"),
            ("Password last set",Local(person.Text("lastPasswordChangeDateTime"))??"","Email code accounts can show this too"),
            ("User type",person.Text("userType"),"Customers are members"),
            ("Invitation",person.Text("externalUserState"),"For invited guests"),
            ("Synced",person.Text("onPremisesSyncEnabled")=="true"?"Yes":"","From an on-premises directory")];
        ColumnPreview(body,facts.Where(f=>f.Value!=""),"Property","Value","What it means");
        Action(Actions(body,10),"Copy object ID",()=>CopyText(person.Id.ToString(),"Object ID copied."));
    }

    static TextBox Selectable(string text)=>new(){Text=text,IsReadOnly=true,BorderThickness=new Thickness(0),Background=Brushes.Transparent,Padding=new Thickness(0),TextWrapping=TextWrapping.Wrap};
    static string? Local(string? stamp)=>DateTimeOffset.TryParse(stamp,CultureInfo.InvariantCulture,out var at)?at.ToLocalTime().ToString("d MMM yyyy, HH:mm"):null;

    // ---- Review and save ----

    void DrawPersonReview(StackPanel body)
    {
        if(find.Person is not {} person || graph==null)return;
        var (edits,groups,_)=PersonEdits();
        body.Children.Add(FileSummary(person.Name,$"{person.SignIn}   ·   {graph.Tenant.Name}","\uE77B"));
        body.Children.Add(new Border{Height=16});
        static string Say(UpdateField field,object? value)=>PersonProfile.Shown(value) is {Length:>0} text?UpdateField.Choices.GetValueOrDefault(field.Name)?.FirstOrDefault(c=>c.Value==text).Text??text:"Blank";
        ColumnPreview(body,edits.Select(e=>(Label(e.Field),Say(e.Field,e.Before),Say(e.Field,e.After))).Concat(groups.Select(g=>(g.Name,g.Join?"Not a member":"Member",g.Join?"Member":"Not a member"))),"What changes","Now","After saving");
        if(edits.Any(e=>e.Field.Name==PersonProfile.Username))Tip(body,"The new username works for sign-in straight away. The sign-in email stays the same.");
        if(groups.Any(g=>!g.Join))Tip(body,"If a smart group’s rule still matches this person, its next run adds them back.");
        if(find.Saved is {} saved && saved.Any(s=>s.Problem!=null))Tip(body,string.Join("\n",saved.Select(s=>$"{s.Name}: {s.Problem??"saved"}")),true);
    }

    internal async Task SavePersonChanges()
    {
        if(graph is not {} directory || running!=null || find.Person is not {} person)return;
        var plan=find;
        var (edits,groups,issue)=PersonEdits();
        if(issue!=null || edits.Length+groups.Length==0){ShowScreen(guide!.Included.Single(s=>s.Name=="Details"));return;}
        if(Overlaps(directory,[person.Id.ToString(),person.SignIn]))return;
        SavedPart[]? saved=null;
        await Busy("Saving…",async ct=>{
            try{saved=await directory.SavePerson(person,edits,groups,ct);KeepFax();Status.Text=saved.All(s=>s.Problem==null)?"Saved.":"Some changes weren’t saved.";}
            catch(InvalidDataException ex){Status.Text=ex.Message;saved=[new("Nothing was saved",ex.Message)];}
        });
        if(find!=plan || guide==null)return;
        if(saved==null){plan.Saved=[new("Nothing was saved",Status.Text)];DrawScreen();return;}
        // Nothing was saved, so keep what was typed.
        if(saved.All(s=>s.Problem!=null)){plan.Saved=saved;DrawScreen();return;}
        await LoadPerson(person.Id);
        if(find!=plan || guide==null)return;
        plan.Saved=saved;
        ShowScreen(guide.Included.Single(s=>s.Name=="Details"));
    }

    void KeepFax()
    {
        if(display.FaxRefused==UpdateField.FaxRefused)return;
        display.FaxRefused=UpdateField.FaxRefused;
        display.Save();
    }

    // ---- Set a custom attribute from a smart group ----

    string[] RuleAttributes()=>smart.Lines.Select(l=>l.Field).Where(f=>FieldOf(f) is {Extension:true}).Distinct().ToArray();

    // The value the rule looks for is the likely one to set.
    string SuggestedValue(string name)
    {
        var line=smart.Lines.First(l=>l.Field==name);
        return smart.PerGroup && line==smart.Lines[0]?smart.Groups.FirstOrDefault()?.Value??"":line.Operator=="Equals"?line.Value:"";
    }

    void DrawGiveValue(StackPanel body)
    {
        var fields=RuleAttributes();
        if(fields.Length==0)return;
        var fresh=fields.Select(Friendly).Where(smart.Fresh.Contains).ToArray();
        Option(body,"\uE70F","Give someone a value first",fresh.Length>0?$"{string.Join(", ",fresh)} {(fresh.Length==1?"is":"are")} new, so nobody has a value yet. Set it on an existing user here, through Microsoft Graph.":
            "Set the rule’s custom attributes on an existing user, through Microsoft Graph.",smart.Fill,on=>{
                smart.Fill=on;
                smart.FillNote="";
                smart.Test=null;
                smart.TestNote="";
                if(on)foreach(var name in fields)smart.Given.TryAdd(name,SuggestedValue(name));
                UpdateAccess();
                // The boxes to fill in are below the option.
                if(on)Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,GuideScroll.ScrollToBottom);
            });
    }

    void DrawValueForm(StackPanel body)
    {
        if(smart.FillNote!="" && !smart.Fill)Tip(body,smart.FillNote);
        if(!smart.Fill)return;
        foreach(var name in RuleAttributes())
        {
            string value=smart.Given.GetValueOrDefault(name)??SuggestedValue(name),type=FieldOf(name)!.Type;
            smart.Given[name]=value;
            bool date=smart.Lines.Any(l=>l.Field==name && l.Operator is "Today or later" or "Before today");
            Row(body,Friendly(name),type=="Boolean"?"True or false":type=="Integer"?"A whole number":date?"A date, such as 2026-12-31":"Leave blank to keep the current value",
                type=="Boolean"?Pick("Value for "+Friendly(name),["Keep current","true","false"],value==""?"Keep current":value,text=>smart.Given[name]=text=="Keep current"?"":text):
                    Input("Value for "+Friendly(name),value,text=>smart.Given[name]=text));
        }
        if(smart.FillNote!="")Tip(body,smart.FillNote,true);
        Action(Actions(body,smart.FillNote==""?0:12),"Save to this user…",()=>_=SaveRuleValues(),quiet:false);
    }

    internal async Task SaveRuleValues()
    {
        if(graph is not {} directory || running!=null)return;
        var plan=smart;
        void Stop(string note){plan.FillNote=note;if(smart==plan)DrawScreen();}
        plan.FillNote="";
        if(plan.TestKey==""){Stop("Enter an email address or object ID first.");return;}
        List<(UpdateField Field,object Value)> wanted=[];
        foreach(var name in RuleAttributes())
        {
            string text=plan.Given.GetValueOrDefault(name)??"";
            if(text=="")continue;
            var field=FieldOf(name)! with{Column=-1};
            var (value,issue)=PersonProfile.Parse(field,Friendly(name),text);
            if(issue!=null){Stop(issue);return;}
            wanted.Add((field,value!));
        }
        if(wanted.Count==0){Stop("Enter at least one value.");return;}
        PersonProfile? person=null;
        string problem="No unique person was found with that email or ID.";
        await Busy("Reading one profile…",async ct=>{
            try
            {
                await directory.VerifyTenant(ct);
                if(await directory.OnePerson(plan.TestKey,ct) is {} id)person=await directory.ReadPerson(id,[..wanted.Select(w=>w.Field)],ct);
                Status.Text="";
            }
            catch(InvalidDataException ex){problem=ex.Message;}
        });
        if(person==null){Stop(Status.Text==""?problem:Status.Text);return;}
        if(person.Locked is {} locked){Stop(locked);return;}
        var edits=wanted.Select(w=>new PersonEdit(w.Field,person.Value(w.Field.Name),w.Value)).Where(e=>!Equals(e.Before,e.After)).ToArray();
        if(edits.Length>0)
        {
            string lines=string.Join("\n",edits.Select(e=>$"{Label(e.Field)}:   {(PersonProfile.Shown(e.Before) is {Length:>0} old?old:"blank")}   →   {PersonProfile.Shown(e.After)}"));
            if(!Ask($"Save to {person.Name}?",$"{person.SignIn}\n{directory.Tenant.Name}\n\n{lines}\n\nThis changes the person’s profile. Group membership changes only when you run the rule.","Save"))return;
            SavedPart[]? saved=null;
            await Busy("Saving…",async ct=>{
                try{saved=await directory.SavePerson(person,edits,[],ct);Status.Text="";}
                catch(InvalidDataException ex){Status.Text=ex.Message;}
            });
            if(saved?.FirstOrDefault(s=>s.Problem!=null) is {} failed){Stop(failed.Problem!);return;}
            if(saved==null){Stop(Status.Text);return;}
        }
        if(smart!=plan)return;
        plan.Fill=false;
        plan.FillNote=edits.Length==0?$"{person.Name} already has these values.":$"Saved to {person.Name}. The check below uses the new {(edits.Length==1?"value":"values")}.";
        foreach(var field in wanted)plan.Fresh.Remove(Label(field.Field));
        groupPlan=null;
        await TestSmartRule();
    }
}
