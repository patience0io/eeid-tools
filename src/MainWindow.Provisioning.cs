using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

internal static class ProvisionTemplate
{
    internal static string Build(bool password,bool otp,bool workforce,bool blank,string? domain=null,bool given=true,bool surname=true,bool username=true,(string Header,UpdateField Field)[]? more=null)
    {
        if(!password && !otp && !workforce)throw new InvalidDataException("Choose account types first.");
        var columns=Columns(password,otp,workforce,domain,given,surname,username,more);
        using var csv=new StringWriter();
        csv.WriteLine(string.Join(',',columns.Select(c=>c.Name)));
        if(blank)return csv.ToString();
        if(password)csv.WriteLine(string.Join(',',columns.Select(c=>c.Password)));
        if(otp)csv.WriteLine(string.Join(',',columns.Select(c=>c.Otp)));
        if(workforce)csv.WriteLine(string.Join(',',columns.Select(c=>c.Workforce)));
        return csv.ToString();
    }

    // The template and the on-screen column list come from the same rows.
    internal static (string Name,string Password,string Otp,string Workforce,string Meaning)[] Columns(bool password,bool otp,bool workforce,string? domain,bool given,bool surname,bool username,(string Header,UpdateField Field)[]? more=null)
    {
        List<(string,string,string,string,string)> all=[
            ("AccountType","Password","EmailOTP","Federated","How this customer signs in: "+string.Join(" or ",new[]{password?"Password":"",otp?"EmailOTP":"",workforce?"Federated":""}.Where(t=>t!=""))),
            ("Email","alex@example.org","sam@example.org","lee@example.org","The address the customer signs in with"),
            ("DisplayName","Alex Rivera","Sam Patel","Lee Chen","Full name shown in apps and in Entra")];
        if(given)all.Add(("GivenName","Alex","Sam","Lee","First name. Can be left blank"));
        if(surname)all.Add(("Surname","Rivera","Patel","Chen","Last name. Can be left blank"));
        if(password && username)all.Add(("Username","alex123","","","Extra sign-in name for password customers. Can be left blank"));
        if(workforce)
        {
            all.Add(("SourceDomain","","",domain??"workforce.onmicrosoft.com","The employee’s home tenant"));
            all.Add(("SourceObjectId","","","11111111-1111-1111-1111-111111111111","The employee’s object ID in their home tenant"));
        }
        foreach(var (header,field) in more??[])
        {
            string example=MainWindow.UpdateExample(field);
            all.Add((header,example,example,example,MainWindow.FieldMeaning(field)));
        }
        return all.ToArray();
    }
}

public partial class MainWindow
{
    SignInCatalog? methods;

    void ClearDiscovery(object? sender=null,RoutedEventArgs? e=null)
    {
        methods=null;
        ResetTargets();
        ResetPreview();
    }

    async Task<bool> LoadMethods(bool preview)
    {
        if(graph is not {} directory)return false;
        methods=null;
        await Busy("Checking identity providers and user flows…",async ct=>{
            try
            {
                var found=await directory.DiscoverSignIn(ct,preview);
                ct.ThrowIfCancellationRequested();
                if(directory==graph)methods=found;
                Status.Text=$"Checked {found.Providers.Length} providers and {found.Flows.Length} flows.";
            }
            catch(Exception) when(!ct.IsCancellationRequested)
            {
                Status.Text="Unable to verify. Check IdentityProvider.Read.All, EventListener.Read.All and your directory role.";
            }
        });
        return methods!=null;
    }

    // ---- Create users: choose, prepare or load a file, then check it ----

    sealed class CreatePlan
    {
        internal bool? Own;
        internal bool Password,Otp,Workforce,Given=true,Surname=true,Username;
        // People with an email code can switch to a password later and keep their ID.
        internal bool Later=true;
        internal string? Saved;
        // One customer from a form. The other answers belong to a file.
        internal bool One,NameTyped,Told;
        internal string Email="",Name="",First="",Last="",Alias="",Home="",Source="",Issue="";
        internal readonly Dictionary<string,string> Values=[];
        internal Result? Row;
        // Other details in the template, by the name shown in the list.
        internal readonly List<string> Fields=[];
        internal bool Chosen=>Password || Otp || Workforce;
        internal string? Domain;
    }

    CreatePlan create=new();
    // What the last check found about password reset in this tenant.
    string recovery="";
    bool HasPasswords=>file!=null && (file.Column("AccountType") is int type && type<0 ||
        file.Records.Any(r=>r[file.Column("AccountType")].Trim().Equals("Password",StringComparison.OrdinalIgnoreCase)));
    bool HasCodes=>file!=null && file.Column("AccountType") is >=0 and var kind && file.Records.Any(r=>r[kind].Trim().Equals("EmailOTP",StringComparison.OrdinalIgnoreCase));
    bool ColumnsUnclear=>file!=null && (Email.SelectedIndex<=0 || Display.SelectedIndex<=0 || file.Column("AccountType")<0 || OtherColumns().Any(i=>!extras.ContainsKey(i)));

    GuideScreen LaterScreen(Func<bool> included)=>new("Later","Could they need a password later?","For customers who sign in with an email code. Passkeys also need a password sign-in first.",body=>{
        Choice(body,"\uE777","Keep that possible","The account is made with a password that nobody sees, then changed to an email code. It can switch later and keeps its ID.",create.Later,()=>create.Later=true,"Recommended · Two changes for each person");
        Choice(body,"\uE715","Email code only","One change for each person. Switching later means a new account with a new ID.",!create.Later,()=>create.Later=false);
    }){Included=included};

    void StartCreate()
    {
        Operation.SelectedIndex=-1;
        Operation.Visibility=Visibility.Collapsed;
        PrepareImport();
        create=new();
        LearnUsernames();
        OpenGuide(new("Users","Create users",[
            new("Start","Who do you want to create?","Nothing is created until you approve it.",body=>{
                Choice(body,"\uE77B","One customer","Fill in a short form. You don’t need a file.",create.One,()=>{create.One=true;create.Own=null;});
                Heading(body,"Several customers, from a CSV",10);
                Choice(body,"\uE9D5","Help me prepare a CSV","Choose how customers will sign in and what to store. You get a template with the right columns.",create.Own==false,()=>{create.One=false;create.Own=false;});
                Choice(body,"\uE8E5","I already have a CSV","A CSV is a spreadsheet saved as text, with one row for each customer. The app finds the columns and asks about anything unclear.",create.Own==true,()=>{create.One=false;create.Own=true;});
                DrawWaysIn(body);
            }){Leave=UsernamesKnown,Needs=()=>create.One?graph==null?"Connect a tenant to continue":null:create.Own==null?"Choose an option":null},
            ..NewCustomerScreens(),
            new("Sign-in","How will these customers sign in?","Choose more than one if different customers use different methods. Each row in the file says which one applies.",DrawMethods)
                {Included=()=>create.Own==false,Needs=()=>create.Chosen?null:"Choose at least one"},
            new("Details","What else do you want to store?","Email and display name are always included. Every column here can be left blank for individual customers.",DrawCreateDetails)
                {Included=()=>create.Own==false},
            new("Template","Save the template and fill it in","One row for each customer. Leave passwords out of the file.",DrawTemplate)
                {Included=()=>create.Own==false,Needs=()=>file==null?"Choose the filled-in file":null},
            new("File","Choose your CSV","It needs a header row, an email column and a display name column. Leave passwords out of the file.",body=>DrawFilePicker(body,"Choose CSV…"))
                {Included=()=>create.Own==true,Needs=()=>file==null?"Choose a file":null},
            new("Columns","Check the columns","Match your columns to the details Entra needs. Anything marked with a warning needs your choice.",DrawColumns)
                {Included=()=>!create.One && file!=null && (create.Own==true || ColumnsUnclear || NamesBlocked),
                 Needs=()=>NamesBlocked?"Usernames are turned off in this tenant":Email.SelectedIndex<=0?"Choose the email column":Display.SelectedIndex<=0?"Choose the display name column":
                     new[]{Email,Display,Given,Surname}.Where(b=>b.SelectedIndex>0).GroupBy(b=>b.SelectedIndex).Any(g=>g.Count()>1)?"Use each column once":
                     Extras().GroupBy(f=>f.Name,StringComparer.OrdinalIgnoreCase).FirstOrDefault(g=>g.Count()>1) is {} twice?$"{Friendly(twice.Key)} is matched twice":null},
            LaterScreen(()=>!create.One && HasCodes),
            new("Passwords","Customers set their own password","Entra needs a password for each of these accounts, so the app creates a strong random one. It isn’t shown, saved or sent to anyone.",body=>{
                Heading(body,"What a customer does the first time");
                Numbered(body,null,"Opens your app and enters their email address.","Selects **Forgot password** and types the code sent to them.","Chooses a password and signs in with it from then on.");
                Tip(body,"Try this with one test customer before you create everyone. If Forgot password doesn’t work in this user flow, nobody can sign in.",true);
            }){Included=()=>!create.One && HasPasswords},
            new("Check and create","","Only customers marked Ready are created. Everyone else is skipped.")
                {Included=()=>!create.One,Page=Workflow,Enter=()=>{
                    GuideHosted.Text=CreateHint();
                    // Coming back from the last step keeps the results on screen.
                    if(create.Told && Made.Length>0){create.Told=false;return;}
                    Check(this,new());
                }},
            new("Tell them","Tell your customers","Entra doesn’t send them anything, so they only know about their account when you tell them.",DrawTellCustomers)
                {Included=()=>!create.One && Made.Length>0,Next="Finish"}
        ]){Need=CreateNeed,Closed=()=>create=new(),TenantChanged=_=>{
            create.Fields.RemoveAll(f=>!OtherDetails().Contains(f));
            foreach(var gone in create.Values.Keys.Where(f=>!OtherDetails().Contains(f)).ToArray())create.Values.Remove(gone);
            create.Row=null;
            // A check belongs to the tenant it was made in.
            if(create.One && guide!.Current.Name is "Check" or "Done")guide!.Current=guide.Included.Single(s=>s.Name=="Details");
        }});
    }

    // ---- Details beyond the name: standard ones, and the tenant's custom attributes ----

    // How each remaining column is used. A column without an entry is left out.
    readonly Dictionary<int,UpdateField> extras=[];
    // Columns the person set themselves. New attributes from the tenant don't change these.
    readonly HashSet<int> decided=[];
    string? fileIssue;
    const string OpenElsewhere="This file is open in another program, such as Excel. Changes you haven’t saved there aren’t included. Save them, then choose the file again.";
    static readonly string[] NameFields=["displayName","givenName","surname"];
    static readonly Dictionary<string,string> CreateAliases=new(StringComparer.OrdinalIgnoreCase)
    {
        ["alias"]="Username",["username"]="Username",["mobile"]="mobilePhone",["mobilenumber"]="mobilePhone",["phone"]="mobilePhone",["language"]="preferredLanguage"
    };

    static IEnumerable<string> StandardDetails=>UpdateField.ForFiles.Except(NameFields).Concat(UpdateField.CreateOnly.Keys);
    IEnumerable<string> OtherDetails()=>StandardDetails.Concat(customFields.Keys);
    (string Header,UpdateField Field)[] CreateColumns()=>create.Fields.Select(name=>(customFields.ContainsKey(name)?FileHeader(name):char.ToUpperInvariant(name[0])+name[1..],customFields.GetValueOrDefault(name)??new UpdateField(-1,name))).ToArray();

    int[] OtherColumns()
    {
        if(file==null)return [];
        var fixedColumns=Indexes.Concat(new[]{"AccountType","SourceDomain","SourceObjectId","ObjectId"}.Select(file.Column)).ToHashSet();
        return Enumerable.Range(0,file.Headers.Length).Where(i=>!fixedColumns.Contains(i)).ToArray();
    }

    internal UpdateField[] Extras()=>OtherColumns().Where(extras.ContainsKey).Select(i=>extras[i] with{Column=i}).ToArray();

    UpdateField? Recognize(string header)
    {
        string key=header.Replace(" ","");
        string? standard=StandardDetails.FirstOrDefault(n=>n.Equals(key,StringComparison.OrdinalIgnoreCase))??CreateAliases.GetValueOrDefault(key)??FieldAliases.GetValueOrDefault(key);
        if(standard!=null && !NameFields.Contains(standard))return new(-1,standard);
        return customFields.Values.FirstOrDefault(f=>f.Name==header.Trim() || f.Name[43..].Equals(key,StringComparison.OrdinalIgnoreCase));
    }

    void MatchExtras(bool reset=false)
    {
        var before=extras.ToArray();
        if(reset){extras.Clear();decided.Clear();}
        for(int i=0;i<(file?.Headers.Length??0);i++)
        {
            if(decided.Contains(i))continue;
            if(Recognize(file!.Headers[i]) is {} found)extras[i]=found;
            else extras.Remove(i);
        }
        if(rows.Length>0 && !Assess && !before.OrderBy(e=>e.Key).SequenceEqual(extras.OrderBy(e=>e.Key)))ResetPreview();
    }

    AccessNeed CreateNeed()
    {
        var need=AccessNeed.For(Goal.Provision);
        return Extras().Any(f=>f.Extension) || create.Fields.Any(customFields.ContainsKey) || create.Values.Any(v=>v.Value!="" && customFields.ContainsKey(v.Key))?need with{Read=[..need.Read,"Application.Read.All"]}:need;
    }

    string DetailName(UpdateField field)=>!field.Extension?Friendly(field.Name):
        customFields.FirstOrDefault(f=>f.Value.Name==field.Name).Key is {} key?Friendly(key):field.Name[43..];

    string CreateHint()=>(guide?.Current.Hint??"")+(Extras() is {Length:>0} more?"\nAlso stored: "+string.Join(", ",more.Select(DetailName))+".":"");

    void DrawCreateDetails(StackPanel body)
    {
        Heading(body,"Name and sign-in",0);
        bool offered=Usernames!=false;
        if(!offered)create.Username=false;
        var grid=CardGrid(body,offered?3:2);
        Option(grid,"\uE77B","First name","Used to greet customers in apps.",create.Given,on=>create.Given=on);
        Option(grid,"\uE8D2","Last name","Used with the first name in apps and tokens.",create.Surname,on=>create.Surname=on);
        if(offered)Option(grid,"\uE910","Username or alias","A second way to sign in, such as alex123.",create.Username && create.Password,on=>create.Username=on,!create.Password?"Needs email and password":Usernames==true?"":"Needs a tenant setting",true,create.Password);
        if(offered && !create.Password)
            Rich(body,"A username only works for customers who sign in with a password. [Change how they sign in](signin)",true,4,new(){["signin"]=()=>ShowScreen(guide!.Included[1])}).FontSize=13;
        else if(create.Password && (create.Username || !offered))UsernameNote(body);
        body.Children.Add(new Border{Height=16});
        StandardBoxes(body,StandardDetails,create.Fields);
        CustomBoxes(body,create.Fields);
        Words(body,"For an attribute from another app, add a column to the template with its full name: extension_, the app ID without dashes, then _ and the attribute name.",top:8).FontSize=13;
    }

    void DrawOtherColumns(StackPanel body)
    {
        var others=OtherColumns();
        if(others.Length>0)
        {
            Heading(body,"Other columns in your file",12);
            string Label(UpdateField field)=>field.Name=="Username"?"Username (sign-in)":DetailName(field)+(field.Extension?" (custom)":"");
            foreach(int i in others)
            {
                string header=file!.Headers[i].Trim();
                List<UpdateField> choices=[new(-1,"Username"),..StandardDetails.Select(n=>new UpdateField(-1,n)),..customFields.Values];
                var names=choices.Select(Label).ToList();
                // The tenant can't be asked while offline, and other apps have attributes too.
                bool unknown=new UpdateField(-1,header).Supported && header.StartsWith("extension_",StringComparison.Ordinal) && customFields.Values.All(f=>f.Name!=header);
                if(unknown)foreach(var (type,text) in new[]{("String","text"),("Integer","whole number"),("Boolean","true or false")})
                {
                    choices.Add(new(-1,header,type));
                    names.Add($"{header[43..]} (custom, {text})");
                }
                // Another tenant might not have the attribute that was chosen.
                if(extras.TryGetValue(i,out var field) && !choices.Contains(field))extras.Remove(i);
                var chosen=extras.GetValueOrDefault(i);
                string sample=file.Records.Select(r=>r[i].Trim()).FirstOrDefault(v=>v!="") is {} value?"For example "+(value.Length>40?value[..40]+"…":value):"Every cell is blank";
                Row(body,header,unknown && chosen==null?"Not a known attribute of this tenant. Choose its type to use it":chosen==null?"Left out":sample,
                    Pick(header,names.Prepend("Leave out"),chosen==null?"Leave out":names[choices.IndexOf(chosen)],name=>{
                        decided.Add(i);
                        int at=names.IndexOf(name);
                        if(at<0)extras.Remove(i);else extras[i]=choices[at];
                        ResetPreview();
                    }),chosen!=null?true:unknown?false:null);
            }
        }
        if(graph!=null && customFields.Count==0)Action(Actions(body,4),"Find custom attributes in this tenant",FindCustom);
        else if(graph==null && others.Length>0)Words(body,"Connect a tenant to choose from its custom attributes and check that they exist.",top:4);
    }

    void PrepareImport()
    {
        UsePreview.IsChecked=false;
        fileIssue=null;
        FlowId.Clear();
        ClearDiscovery();
    }

    // Uses what the app already read about the tenant. Nothing is requested here.
    (string Text,bool Warn) MethodNote(SignInKind kind,string provider)
    {
        if(methods!=null && methods.TenantId==graph?.Tenant.Id)
        {
            var state=methods.Status(kind);
            return (state is "Available" or "Review required"?"Ready in this tenant":state=="Not configured"?"Not set up in this tenant":state=="No matching flow"?"No user flow offers this yet":state,
                state is not ("Available" or "Review required"));
        }
        if(inventory==null || provider=="" || inventory.Issues.ContainsKey(Graph.Flows))return ("",false);
        int flows=inventory.In(Graph.Flows).Count(f=>f.ProviderKeys.Contains(provider));
        return flows==0?("No user flow offers this yet",true):($"Ready in this tenant · {flows} user flow{(flows==1?"":"s")}",false);
    }

    void DrawMethods(StackPanel body)
    {
        void Method(string icon,string title,string detail,bool chosen,Action<bool> pick,SignInKind kind,string provider)
        {
            var (text,warn)=MethodNote(kind,provider);
            if(create.One){Choice(body,icon,title,detail,chosen,()=>{create.Password=create.Otp=create.Workforce=false;pick(true);},text,warn);return;}
            Option(body,icon,title,detail,chosen,pick,text,warn);
        }
        Method("\uE72E","Email and password","Customers sign in with their email address and a password.",create.Password,on=>create.Password=on,SignInKind.Password,FlowSpec.Password);
        Method("\uE715","Email code","Customers get a one-time code by email each time they sign in. There is no password.",create.Otp,on=>create.Otp=on,SignInKind.EmailOtp,FlowSpec.Otp);
        Method("\uE821","Work account from another organization","Employees use their existing Microsoft Entra account. You need each person’s object ID.",create.Workforce,on=>create.Workforce=on,SignInKind.Workforce,"");
        DrawFlowsFor(body);
        if(create.Otp)Tip(body,"Customers who sign in with an email code can’t use passkeys yet. If you may want passkeys, choose Email and password.",true);
        if(create.Workforce)Tip(body,"Work accounts are for a pilot only. Check that one employee can sign in before you add more.",true);
        if(graph==null || methods!=null || inventory!=null && !create.Workforce)return;
        Action(Actions(body,14),"Check what this tenant offers",async()=>{if(await LoadMethods(false))DrawScreen();});
    }

    void DrawTemplate(StackPanel body)
    {
        create.Domain=methods?.Choices(SignInKind.Workforce) is [{WorkforceDomain:string domain}]?domain:null;
        var columns=ProvisionTemplate.Columns(create.Password,create.Otp,create.Workforce,create.Domain,create.Given,create.Surname,create.Username,CreateColumns());
        ColumnPreview(body,columns.Select(c=>(c.Name,create.Password?c.Password==""?c.Workforce:c.Password:create.Otp?c.Otp==""?c.Workforce:c.Otp:c.Workforce,c.Meaning)));
        var actions=Actions(body,14);
        Action(actions,"Save template with examples…",()=>SaveCreateTemplate(false),create.Saved!=null);
        Action(actions,"Save column names only…",()=>SaveCreateTemplate(true));
        if(create.Saved!=null)Tip(body,"Saved "+create.Saved+". Replace the example rows with your customers, then save the file. If Excel asks, keep the CSV UTF-8 format.");
        Heading(body,"When the file is ready");
        DrawFilePicker(body,"Choose the filled-in file…");
    }

    void SaveCreateTemplate(bool blank)
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{FileName="new-customers.csv",Filter="CSV|*.csv"};
        if(dialog.ShowDialog(this)!=true)return;
        try
        {
            File.WriteAllText(dialog.FileName,ProvisionTemplate.Build(create.Password,create.Otp,create.Workforce,blank,create.Domain,create.Given,create.Surname,create.Username,CreateColumns()),Import.Spreadsheet);
            create.Saved=dialog.SafeFileName;
            Status.Text="Template saved. Fill it in, then choose it here.";
            DrawScreen();
        }
        catch(Exception){Status.Text="Cannot save the template. Check folder permissions.";}
    }

    void DrawFilePicker(StackPanel body,string label)
    {
        if(file!=null)body.Children.Add(FileSummary(FileName.Text,$"{file.Records.Count:N0} row{(file.Records.Count==1?"":"s")} · {file.Headers.Length} columns"));
        if(file==null && fileIssue!=null)Tip(body,fileIssue,true);
        if(file?.Busy==true)Tip(body,OpenElsewhere);
        Action(Actions(body,file==null?0:12),file==null?label:"Choose another file…",()=>Choose(this,new()));
    }

    int NameColumn=>file?.UsernameColumn(Extras())??-1;
    int FileUsernames=>NameColumn is >=0 and int column?file!.Records.Count(r=>r[column].Trim()!=""):0;
    // These accounts would be created, but their usernames wouldn't work.
    bool NamesBlocked=>Usernames==false && FileUsernames>0;

    void LeaveOutUsernames()
    {
        int column=NameColumn;
        if(column<0)return;
        decided.Add(column);
        extras.Remove(column);
        ResetPreview();
        DrawScreen();
    }

    void DrawColumns(StackPanel body)
    {
        UsernameGate(body,FileUsernames,"Create them without usernames",LeaveOutUsernames);
        int type=file!.Column("AccountType");
        Row(body,"Email","Required. Used to sign in",Mirror(Email),Email.SelectedIndex>0);
        Row(body,"Display name","Required",Mirror(Display),Display.SelectedIndex>0);
        Row(body,"First name","Optional",Mirror(Given),Given.SelectedIndex>0?true:null);
        Row(body,"Last name","Optional",Mirror(Surname),Surname.SelectedIndex>0?true:null);
        if(type>=0)
        {
            var kinds=file.Records.GroupBy(r=>r[type].Trim().ToLowerInvariant() switch {"password"=>"Password","emailotp"=>"Email code","federated"=>"Work account",_=>"Not recognized"}).ToArray();
            Row(body,"How they sign in","From the AccountType column",new TextBlock{Text=string.Join("   ·   ",kinds.Select(k=>$"{k.Key}  {k.Count():N0}"))},kinds.All(k=>k.Key!="Not recognized"));
            DrawOtherColumns(body);
            return;
        }
        DrawOtherColumns(body);
        Heading(body,"Your file doesn’t say how customers sign in");
        var ways=CardGrid(body,2);
        Choice(ways,"\uE72E","Everyone uses email and password","Your file is used as it is.",true,()=>{});
        Choice(ways,"\uE715","Everyone uses an email code","Saves a copy of your file with an AccountType column. Your original stays unchanged.",false,()=>AddAccountType("EmailOTP"),FlowTemplate.CodeShort,true);
        Words(body,"If customers use different methods, add an AccountType column with Password or EmailOTP on each row.",top:10);
    }

    void AddAccountType(string type)
    {
        var dialog=new Microsoft.Win32.SaveFileDialog{FileName=Path.GetFileNameWithoutExtension(FileName.Text)+"-email-code.csv",Filter="CSV|*.csv"};
        if(dialog.ShowDialog(this)!=true)return;
        if(string.Equals(dialog.FileName,importPath,StringComparison.OrdinalIgnoreCase)){Status.Text="Choose a new name. Your original file stays unchanged.";return;}
        try{File.WriteAllText(dialog.FileName,file!.WithColumn("AccountType",type),Import.Spreadsheet);}
        catch(Exception){Status.Text="Cannot save the copy. Check folder permissions.";return;}
        LoadUsers(dialog.FileName);
    }

    void EnterProvisioning(bool password)
    {
        StartCreate();
        create.Own=false;
        create.Password=password;
        create.Otp=!password;
        ShowScreen(guide!.Included[1]);
    }
}
