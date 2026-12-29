using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

public partial class MainWindow
{
    // ---- Update users ----

    sealed class ChangePlan
    {
        internal bool? Own;
        // One person uses the page from Find users.
        internal bool One;
        internal bool ById;
        internal readonly List<string> Fields=[];
        internal string? Saved;
    }

    ChangePlan change=new();
    static readonly Dictionary<string,string> FieldAliases=new(StringComparer.OrdinalIgnoreCase)
    {
        ["firstname"]="givenName",["lastname"]="surname",["familyname"]="surname",["fullname"]="displayName",["company"]="companyName",
        ["zip"]="postalCode",["zipcode"]="postalCode",["postcode"]="postalCode",["street"]="streetAddress",["address"]="streetAddress",
        ["title"]="jobTitle",["office"]="officeLocation",["staffid"]="employeeId",["employeenumber"]="employeeId",["fax"]="faxNumber",["facsimile"]="faxNumber",["workertype"]="employeeType"
    };

    internal static string Friendly(string name)=>MfaFacts.All.FirstOrDefault(f=>f.Name==name).Key is {} mfa?mfa:name switch{"employeeId"=>"Employee ID","employeeHireDate"=>"Hire date","businessPhones"=>"Business phone","otherMails"=>"Other emails","consentProvidedForMinor"=>"Consent for minors",_=>""} is {Length:>0} known?known:name.StartsWith("Custom · ")?name[9..]:
        char.ToUpperInvariant(name[0])+string.Concat(name.Skip(1).Select(c=>char.IsUpper(c)?" "+char.ToLowerInvariant(c):c.ToString()));

    void StartUpdates(object sender,RoutedEventArgs e)
    {
        ClearUpdateFile();
        change=new();
        find=new();
        LearnUsernames();
        void From(bool one,bool? own){change.One=one;change.Own=own;find=new(){One=one?true:null};UpdateAccess();}
        OpenGuide(new("Users","Update users",[
            new("Start","Who do you want to change?","Nothing changes until you approve it.",body=>{
                Choice(body,"\uE77B","One person","Search for them, see their details and change what you need. You can change their groups too.",change.One,()=>{if(!change.One)From(true,null);});
                Heading(body,"Several people, from a CSV",10);
                Choice(body,"\uE9D5","Help me prepare a CSV","Choose what to change. You get a template, or a file already filled with the current values.",change.Own==false,()=>From(false,false));
                Choice(body,"\uE8E5","I already have a CSV","Choose your file. The app suggests a match for each column and checks that the details exist in your tenant.",change.Own==true,()=>From(false,true));
            }){Leave=UsernamesKnown,Needs=()=>change.One?graph==null?"Connect a tenant to continue":null:change.Own==null?"Choose an option":null},
            ..PersonScreens(()=>change.One),
            new("Match","How do you identify each person?","Every row must match exactly one person. This never creates accounts.",body=>{
                Choice(body,"\uE715","Sign-in email","Best when you have a customer list. Works for people who sign in with an email and password.",!change.ById,()=>change.ById=false);
                Choice(body,"\uE8EC","User object ID","Works for everyone, including people who use email codes or a work account. Find it in Entra or in the user report.",change.ById,()=>change.ById=true,"Most reliable");
            }){Included=()=>change.Own==false},
            new("Details","What do you want to change?","Choose the details your file will hold. Blank cells keep the current value.",DrawUpdateFields)
                {Included=()=>change.Own==false,Needs=()=>change.Fields.Count==0?"Choose at least one":null},
            new("Template","Get your file and fill it in","Each row is one person. Change only the values you want to update.",DrawUpdateTemplate)
                {Included=()=>change.Own==false,Needs=()=>updateFile==null?"Choose the filled-in file":null},
            new("File","Choose your CSV","It needs a header row, a column that identifies each person and the new values.",body=>DrawUpdatePicker(body,"Choose CSV…"))
                {Included=()=>change.Own==true,Needs=()=>updateFile==null?"Choose a file":null},
            new("Columns","Match your columns","These are suggestions based on your column names. Columns set to Ignore are left out.",DrawUpdateColumns)
                {Included=()=>!change.One && updateFile!=null && (change.Own==true || MappingIssue()!=null || UnknownColumns().Any()),Needs=MappingIssue},
            new("Check and update","","Compare the current and new values. Only people marked Ready are updated.")
                {Included=()=>!change.One,Page=UpdatePage,Enter=()=>PreviewChanges(this,new())}
        ]){Need=()=>change.One?FindNeed():UpdateNeed(),Closed=()=>{change=new();find=new();},
            TenantChanged=cleared=>{change.Fields.RemoveAll(f=>!UpdateTargets().Contains(f));if(change.One)ForgetFound(cleared);}});
    }

    // Tick boxes for a set of details. Create users and Update users share these.
    void FieldBoxes(StackPanel body,string title,IEnumerable<string> names,List<string> chosen,Func<string,bool>? blocked=null)
    {
        var all=names.ToArray();
        int picked=all.Count(chosen.Contains);
        Fold(body,"columns."+title,title,picked==0?"None chosen":Chips.Make($"{picked} chosen",Tone.Good),inside=>{
        var grid=CardGrid(inside,3);
        foreach(var name in all)
        {
            var box=new CheckBox{Content=Friendly(name),IsChecked=chosen.Contains(name),IsEnabled=blocked?.Invoke(name)!=true,Margin=new Thickness(6,5,6,5),
                ToolTip=customFields.GetValueOrDefault(name) is {} custom?custom.Type+" · "+custom.Name:name=="mobilePhone"?"A contact number. It isn’t used for sign-in codes.":
                    name=="faxNumber"?"Microsoft doesn’t confirm that a fax number can be changed. Try one person first, in Find users.":null};
            System.Windows.Automation.AutomationProperties.SetName(box,Friendly(name));
            box.Click+=(_,_)=>{
                if(box.IsChecked!=true)chosen.Remove(name);
                else{if(name=="Username")chosen.Clear();chosen.Add(name);}
                DrawScreen();
            };
            grid.Children.Add(box);
        }
        },open:true);
    }

    // The columns a file can hold, grouped like the page for one person.
    void StandardBoxes(StackPanel body,IEnumerable<string> names,List<string> chosen,Func<string,bool>? blocked=null)
    {
        var offered=names.ToArray();
        foreach(var (title,group) in UpdateField.Groups)
            if(group.Where(offered.Contains).ToArray() is {Length:>0} inside)FieldBoxes(body,title,inside,chosen,blocked);
    }

    void CustomBoxes(StackPanel body,List<string> chosen,Func<string,bool>? blocked=null)
    {
        if(customFields.Count>0){FieldBoxes(body,"Custom attributes in this tenant",customFields.Keys,chosen,blocked);return;}
        Fold(body,"columns.Custom attributes in this tenant","Custom attributes in this tenant","None loaded",inside=>{
            Words(inside,graph==null?"Connect a tenant to see its custom attributes here.":"None loaded yet. The app can look for the ones in this tenant.");
            if(graph!=null)Action(Actions(inside,0),"Find custom attributes",FindCustom);
        },open:true);
    }

    void DrawUpdateFields(StackPanel body)
    {
        bool Blocked(string name)=>change.Fields.Contains("Username") && name!="Username";
        StandardBoxes(body,UpdateField.ForFiles,change.Fields,Blocked);
        CustomBoxes(body,change.Fields,Blocked);
        if(Usernames==false){change.Fields.Remove("Username");UsernameNote(body);return;}
        FieldBoxes(body,"Sign-in",["Username"],change.Fields);
        Words(body,"Username changes how someone signs in, so it is updated on its own.",top:2);
        if(change.Fields.Contains("Username"))UsernameNote(body);
    }

    (string Header,UpdateField Field)[] UpdateColumns()=>change.Fields.Select(name=>{
        return (FileHeader(name),customFields.GetValueOrDefault(name)??new UpdateField(-1,name));
    }).ToArray();

    // Built when asked for. Its parts live in other files, which may load later.
    static HashSet<string> KnownHeaders=>new([..UpdateField.Standard.Keys,..UpdateField.CreateOnly.Keys,..FieldAliases.Keys,..CreateAliases.Keys,"email","mail","emailaddress","signinemail",
        "id","objectid","userid","accounttype","sourcedomain","sourceobjectid"],StringComparer.OrdinalIgnoreCase);

    // A custom attribute uses its short name, unless the app would read that name as something else.
    string FileHeader(string name)=>!customFields.TryGetValue(name,out var custom)?name:KnownHeaders.Contains(Friendly(name))?custom.Name:Friendly(name);

    internal static string UpdateExample(UpdateField field)=>field.Type switch {"Integer"=>"3","Boolean"=>"true",_=>field.Name switch {
        "displayName"=>"Alex Rivera","givenName"=>"Alex","surname"=>"Rivera","employeeId"=>"0012","companyName"=>"Contoso","department"=>"Support","jobTitle"=>"Buyer",
        "officeLocation"=>"Building 4","city"=>"Oslo","country"=>"Norway","state"=>"Oslo","postalCode"=>"0150","streetAddress"=>"Main Street 1","Username"=>"alex123",
        "mobilePhone" or "faxNumber"=>"+1 555 0100","employeeType"=>"Contractor","preferredLanguage"=>"en-US","usageLocation"=>"US",_=>"Gold"}};

    internal static string FieldMeaning(UpdateField field)=>(field.Name switch {
        "employeeId" or "postalCode"=>Friendly(field.Name)+". Format the column as text in Excel to keep leading zeros",
        "mobilePhone"=>"A contact number. It isn’t used for sign-in codes",
        "preferredLanguage"=>"A language code, such as en-US","usageLocation"=>"Two capital letters for the country, such as US",
        _ when field.Extension=>$"Custom attribute ({field.Type switch{"Integer"=>"whole number","Boolean"=>"true or false",_=>"text"}})",
        _=>Friendly(field.Name)})+". Can be left blank";

    void DrawUpdateTemplate(StackPanel body)
    {
        var columns=UpdateColumns();
        ColumnPreview(body,columns.Select(c=>(c.Header,UpdateExample(c.Field),"New value for "+Friendly(c.Header).ToLowerInvariant()+(c.Field.Type=="Integer"?" (whole number)":c.Field.Type=="Boolean"?" (true or false)":"")))
            .Prepend(change.ById?("ObjectId","22222222-2222-2222-2222-222222222222","The person’s object ID"):("Email","alex@example.org","The address the person signs in with")));
        var actions=Actions(body,14);
        if(graph!=null)Action(actions,"Save a file with current values…",SaveCurrentValues,change.Saved!=null);
        Action(actions,"Save an empty template…",()=>SaveUpdateTemplate(columns),graph!=null || change.Saved!=null);
        if(change.Saved!=null)Tip(body,change.Saved);
        Heading(body,"When the file is ready");
        DrawUpdatePicker(body,"Choose the filled-in file…");
    }

    void SaveUpdateTemplate((string Header,UpdateField Field)[] columns)
    {
        var dialog=new SaveFileDialog{FileName="profile-changes.csv",Filter="CSV|*.csv"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            File.WriteAllText(dialog.FileName,string.Join(',',columns.Select(c=>c.Header).Prepend(change.ById?"ObjectId":"Email"))+Environment.NewLine,Import.Spreadsheet);
            change.Saved=$"Saved {dialog.SafeFileName}. Add one row for each person.";
            DrawScreen();
        }
        catch(Exception){Status.Text="Cannot save the template. Check folder permissions.";}
    }

    async void SaveCurrentValues()
    {
        if(graph is not {} directory)return;
        var dialog=new SaveFileDialog{FileName="current-values.csv",Filter="CSV|*.csv"};
        if(dialog.ShowDialog(this)!=true)return;
        await Busy("Reading current values…",async ct=>{
            var found=await directory.CurrentValues(UpdateColumns(),change.ById,n=>Status.Text=$"Read {n:N0} people…",ct);
            if(graph!=directory)return;
            await File.WriteAllTextAsync(dialog.FileName,found.Text,new System.Text.UTF8Encoding(true),ct);
            change.Saved=$"Saved {found.Included:N0} people to {dialog.SafeFileName}. Delete the rows you don’t want to change. Spreadsheets can drop leading zeros, so check the preview."+
                (found.LeftOut>0?$"\n{found.LeftOut:N0} accounts were left out because they can’t be matched this way or aren’t customers.":"")+
                (found.Blanked>0?$"\n{found.Blanked:N0} values starting with =, +, - or @ were left blank so a spreadsheet can’t run them. Blank cells keep the current value.":"");
            Status.Text="File saved. It holds personal details, so keep it private.";
        });
        DrawScreen();
    }

    void DrawUpdatePicker(StackPanel body,string label)
    {
        if(updateFile!=null)body.Children.Add(FileSummary(updateName,$"{updateFile.Records.Count:N0} row{(updateFile.Records.Count==1?"":"s")} · {updateFile.Headers.Length} columns"));
        if(updateFile==null && updateIssue!=null)Tip(body,updateIssue,true);
        if(updateFile?.Busy==true)Tip(body,OpenElsewhere);
        Action(Actions(body,updateFile==null?0:12),updateFile==null?label:"Choose another file…",()=>ChooseUpdates(this,new()));
    }

    // Extension columns the tenant doesn't have. Only known after its attributes were read.
    IEnumerable<int> UnknownColumns()
    {
        if(updateFile==null || graph==null || customFields.Count==0)yield break;
        for(int i=0;i<bindings.Count;i++)
            if(bindings[i].Field.SelectedItem as string=="Directory extension" && bindings[i].Name.Text.Trim() is {Length:>43} name && name.StartsWith("extension_",StringComparison.Ordinal) &&
                customFields.Values.Any(f=>f.Name[..43].Equals(name[..43],StringComparison.OrdinalIgnoreCase)) && customFields.Values.All(f=>f.Name!=name))yield return i;
    }

    string? MappingIssue()
    {
        if(updateFile==null)return "Choose a file";
        if(Usernames==false && UpdateUsernames>0)return "Usernames are turned off in this tenant";
        if(MatchColumn.SelectedIndex<0)return "Choose the column that identifies each person";
        if(bindings.All(b=>b.Field.SelectedIndex<=0))return "Match at least one column";
        if(UnknownColumns().FirstOrDefault(-1) is >=0 and var missing)return $"{updateFile.Headers[missing]} is not in this tenant";
        try{CurrentMap().Prepare(updateFile);return null;}
        catch(InvalidDataException ex){return ex.Message;}
    }

    int UpdateNameColumn=>bindings.FindIndex(b=>b.Field.SelectedItem as string=="Username");
    int UpdateUsernames=>UpdateNameColumn is >=0 and int column?updateFile!.Records.Count(r=>r[column].Trim()!=""):0;

    void DrawUpdateColumns(StackPanel body)
    {
        UsernameGate(body,UpdateUsernames,"Leave out the usernames",()=>{bindings[UpdateNameColumn].Field.SelectedIndex=0;DrawScreen();});
        var data=updateFile!;
        string Sample(int column)=>data.Records.Select(r=>r[column].Trim()).FirstOrDefault(v=>v!="") is {} value?"For example "+(value.Length>40?value[..40]+"…":value):"Every cell is blank";
        Heading(body,"Find each person by",0);
        Row(body,"Match on","",Mirror(MatchKind),MatchKind.SelectedIndex>=0);
        Row(body,"Column in your file",MatchColumn.SelectedIndex<0?"Required":Sample(MatchColumn.SelectedIndex),Mirror(MatchColumn),MatchColumn.SelectedIndex>=0);
        Heading(body,"Update these details",12);
        var unknown=UnknownColumns().ToHashSet();
        for(int i=0;i<bindings.Count;i++)
        {
            if(i==MatchColumn.SelectedIndex)continue;
            var (field,name,type)=bindings[i];
            Row(body,data.Headers[i],unknown.Contains(i)?"Not found in this tenant. Create the attribute first or choose Ignore":Sample(i),Mirror(field),unknown.Contains(i)?false:field.SelectedIndex>0?true:null);
            if(field.SelectedItem as string!="Directory extension")continue;
            var manual=new DockPanel{Margin=new Thickness(26,0,0,12)};
            body.Children.Add(manual);
            Borrow(type,manual);
            foreach(var part in ((Panel)name.Parent).Children.OfType<Button>().ToArray())Borrow(part,manual);
            Borrow(name,manual);
        }
        if(graph!=null && customFields.Count==0)Action(Actions(body,8),"Find custom attributes in this tenant",FindCustom);
        else if(graph==null)Words(body,"Connect a tenant to choose from its custom attributes and check that they exist.",top:8);
    }

    // ---- Convert users ----

    sealed class ConvertPlan:PersonSearch
    {
        internal bool? Own;
        internal bool One;
        // The ID another provider sends for one person.
        internal string Subject="";
        internal EligibleFile? Eligible;
        internal string? Saved;
        internal bool ResetReady;
        // Picking up an earlier conversion.
        internal bool Resume;
        internal ConversionJournal? Journal;
        internal (string Path,Import File)? List;
        internal bool? Undo;
        internal readonly HashSet<int> Who=[];
    }

    ConvertPlan convert=new();

    void StartConversion()
    {
        Operation.SelectedIndex=-1;
        Operation.Visibility=Visibility.Collapsed;
        PrepareImport();
        file=null;
        convert=new();
        void From(bool one,bool? own)
        {
            // A list made for one person is never mistaken for a file.
            if(one || file?.Bytes!=null){file=null;importPath=null;ResetPreview();}
            convert.One=one;
            convert.Own=own;
            convert.Resume=false;
        }
        OpenGuide(new("Users","Change how people sign in",[
            new("Start","Who do you want to convert?","Start with one test customer. The app checks everyone before anything changes.",body=>{
                Choice(body,"\uE77B","One person","Search for them. You don’t need a file.",convert.One,()=>From(true,null));
                Heading(body,"Several people, from a CSV",10);
                Choice(body,"\uE9D5","Help me prepare a CSV","Choose the change you want. The app finds the people it can convert and fills in their IDs.",convert.Own==false,()=>From(false,false));
                Choice(body,"\uE8E5","I already have a CSV","Choose your file. The app checks whether each person can be converted.",convert.Own==true,()=>From(false,true));
                // Both run in PowerShell.
                if(helpDesk)return;
                Heading(body,"Already started",10);
                Choice(body,"\uE777","Finish or undo a conversion","For people you moved from an email code to a password. Give them their groups, or go back.",convert.Resume,()=>{From(false,null);convert.Resume=true;});
            }){Needs=()=>convert.Resume?graph==null?"Connect a tenant to continue":null:convert.One?graph==null?"Connect a tenant to continue":null:convert.Own==null?"Choose an option":null},
            new("Journal","Which conversion?","",DrawJournal){Included=()=>convert.Resume,Needs=JournalNeed},
            new("Finish or undo","What do you want to do?","",DrawFollowUp){Included=()=>convert.Resume,Next="Start   →",Leave=RunFollowUp,
                Needs=()=>JournalNeed()??(convert.Undo==null?"Choose an option":convert.Undo==true && convert.Who.Count==0?"Choose who should go back":null)},
            new("Change","What should change?","Try one test customer before you convert a group.",body=>{
                void Pick(int index,string icon,string title,string detail,string note,bool warn)=>
                    Choice(body,icon,title,detail,Operation.SelectedIndex==index,()=>{if(Operation.SelectedIndex==index)return;Operation.SelectedIndex=index;convert.Eligible=null;convert.Saved=null;},note,warn);
                Pick(1,"\uE715","From password to email code","The account and its ID stay the same. The person gets a code by email instead.","No passkeys",true);
                Pick(0,"\uE72E","From email code to password","Needed for passkeys. People who had a password before keep their account. Others need a new one.","Some people may get a new ID",true);
                if(helpDesk)return;
                Pick(2,"\uE821","To a work account","For employees with an account in another Entra tenant.","Check only",false);
                Pick(3,"\uE774","To another identity provider","For a provider connected with OpenID Connect.","Check only",false);
            }){Included=()=>!convert.Resume,Needs=()=>SignInPreset==null?"Choose a change":null},
            new("What to expect","What will change for them?","",DrawConsequences){Included=()=>!convert.Resume && SignInPreset is {Migration:not null},Needs=ConsequencesNeed},
            new("User flow","Which user flow will they use?","The flow must already offer the new sign-in method. Check providers finds the ones that match.",body=>{
                Borrow(FlowPanel,body);
                if(graph==null)Tip(body,"You are not connected. Enter the user flow’s object ID"+(helpDesk?".":", or leave it blank and add it to the script later."));
            }){Included=()=>!convert.Resume,Needs=()=>graph==null?null:Federating && TargetFlow.SelectedItem==null?"Check providers and choose a flow":!Guid.TryParse(FlowId.Text,out var flow) || flow==Guid.Empty?"Choose a user flow":null},
            new("Person","Who should be converted?","",DrawConvertPerson){Included=()=>convert.One,Leave=UseConvertPerson,
                Needs=()=>graph==null?"Connect a tenant to continue":convert.Chosen==null?convert.Found is {Length:>0}?"Choose a person":"Search for a person":SignInPreset?.Subject!=null && convert.Subject==""?"Enter their other ID":null},
            new("People","Who should be converted?","",DrawEligible){Included=()=>!convert.Resume && convert.Own==false,Needs=()=>file==null?"Choose the file":null},
            new("File","Choose your CSV","Use an ObjectId column and an Email column. With email only, the app can check people but not convert them.",body=>DrawFilePicker(body,"Choose CSV…"))
                {Included=()=>!convert.Resume && convert.Own==true,Needs=()=>file==null?"Choose a file":null},
            new("Columns","Check the columns","The email must be the one each person signs in with today.",body=>{
                Row(body,"Email","Required",Mirror(Email),Email.SelectedIndex>0);
                bool ids=file!.Column("ObjectId")>=0;
                Row(body,"ObjectId",ids?"Found":"Not in this file",new TextBlock{Text=ids?"Each person can be checked and converted.":"People can be checked but not converted.",Foreground=Muted},ids);
            }){Included=()=>!convert.Resume && !convert.One && file!=null && (Email.SelectedIndex<=0 || file.Column("ObjectId")<0),Needs=()=>Email.SelectedIndex<=0?"Choose the email column":null},
            new("Check and convert","","Nothing changes until you approve it. People who can’t be converted are left out.")
                {Included=()=>!convert.Resume,Page=Workflow,Enter=()=>Check(this,new())}
        ]){Need=()=>AccessNeed.For(Goal.ToOtp),Closed=()=>convert=new(),TenantChanged=_=>{convert.Eligible=null;convert.Saved=null;convert.Found=null;convert.Chosen=null;convert.Note="";}});
    }

    void DrawConvertPerson(StackPanel body)
    {
        DrawPersonSearch(body,convert);
        if(convert.Chosen==null || SignInPreset?.Subject is not {} subject)return;
        Heading(body,subject=="WorkforceObjectId"?"Their object ID in the other tenant":"The ID their provider sends");
        body.Children.Add(Input(subject=="WorkforceObjectId"?"Object ID in the other tenant":"ID from the provider",convert.Subject,text=>convert.Subject=text));
        Words(body,"Never guess it from the email address.",top:6);
    }

    // The person becomes a list of one, so the checks and the script are the same as for a file.
    Task<bool> UseConvertPerson()
    {
        var chosen=convert.Chosen!;
        UseUsers(SignInPreset?.Subject is {} subject?Import.Make(["ObjectId","Email",subject],[chosen.Id.ToString(),chosen.SignIn,convert.Subject]):
            Import.Make(["ObjectId","Email"],[chosen.Id.ToString(),chosen.SignIn]),null);
        FileName.Text=chosen.Name;
        return Task.FromResult(true);
    }

    void DrawEligible(StackPanel body)
    {
        if(SignInPreset?.Migration is {} goal && graph!=null)
        {
            Words(body,goal==Goal.ToOtp?"The app looks for enabled customers who sign in with an email and password.":"The app looks for enabled customers who sign in with an email code.");
            Action(Actions(body,2),convert.Eligible==null?"Find eligible people":"Look again",()=>FindEligible(goal),convert.Eligible!=null);
            if(convert.Eligible is {} found)
            {
                Tip(body,$"{found.Included:N0} people can be converted."+(goal==Goal.ToPassword && found.Included>0?$"\n   {found.Keeping:N0}   keep their ID\n   {found.Included-found.Keeping:N0}   need a new account":"")+(found.LeftOut.Length==0?"":"\nLeft out:\n"+string.Join("\n",found.LeftOut.Take(6).Select(r=>$"   {r.Count:N0}   {r.Reason}"))));
                if(found.Included>0)
                {
                    var save=Actions(body,12);
                    bool some=found.Keeping>0 && found.Keeping<found.Included;
                    if(some)Action(save,"Save only those who keep their ID…",()=>SaveEligible(true),convert.Saved!=null);
                    Action(save,some?"Save everyone…":"Save the list…",()=>SaveEligible(false),some || convert.Saved!=null);
                }
            }
        }
        else
        {
            var columns=new List<(string,string,string)>{("ObjectId","22222222-2222-2222-2222-222222222222","The person’s object ID in this tenant"),("Email","alex@example.org","The address they sign in with today")};
            if(SignInPreset?.Subject is {} subject)columns.Add((subject,subject=="WorkforceObjectId"?"11111111-1111-1111-1111-111111111111":"verified-subject","The ID their provider sends. Never guess it from the email"));
            ColumnPreview(body,columns);
            Action(Actions(body,14),"Save template…",()=>SaveUserTemplate(this,new()));
            if(graph==null && SignInPreset?.Migration!=null)Words(body,"Connect a tenant to fill in this list for you.",top:6);
        }
        if(convert.Saved!=null)Tip(body,convert.Saved);
        Heading(body,"When the list is ready");
        DrawFilePicker(body,"Choose the file…");
    }

    async void FindEligible(Goal goal)
    {
        if(graph is not {} directory)return;
        await Busy("Looking for eligible people…",async ct=>{
            var found=await directory.EligibleCustomers(goal,n=>Status.Text=$"Checked {n:N0} accounts…",ct);
            if(graph!=directory)return;
            convert.Eligible=found;
            convert.Saved=null;
            Status.Text=$"{found.Included:N0} people can be converted.";
        });
        DrawScreen();
    }

    void SaveEligible(bool same)
    {
        var dialog=new SaveFileDialog{FileName="people-to-convert.csv",Filter="CSV|*.csv"};
        if(convert.Eligible==null || dialog.ShowDialog(this)!=true)return;
        try{File.WriteAllText(dialog.FileName,same?convert.Eligible.Same:convert.Eligible.Text);}
        catch(Exception){Status.Text="Cannot save the list. Check folder permissions.";return;}
        convert.Saved=$"Saved {dialog.SafeFileName} and loaded it below. To convert only some people, delete the other rows and choose the file again.";
        LoadUsers(dialog.FileName);
    }
}
