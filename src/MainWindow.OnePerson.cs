using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

// Create one customer from a short form, with the same checks as a file.
public partial class MainWindow
{
    GuideScreen[] NewCustomerScreens()=>[
        new("Sign-in","How will this customer sign in?","They use the same way every time.",DrawMethods){Included=()=>create.One,Needs=()=>create.Chosen?null:"Choose an option"},
        LaterScreen(()=>create.One && create.Otp),
        new("Details","Who is it?","",DrawNewCustomer){Included=()=>create.One,Needs=NewCustomerIssue},
        new("Check","","",DrawNewCheck){Included=()=>create.One,Title=NewCustomerQuestion,Enter=()=>_=CheckNewCustomer(),
            Needs=()=>create.Row==null?"Check this customer first":create.Row.Status=="Ready"?null:"This customer can’t be created yet",Move=()=>new("Create customer",()=>_=CreateNewCustomer())},
        new("Done","","",DrawNewDone){Included=()=>create.One,Title=()=>create.Row?.Status=="Created"?$"{create.Name} was created":$"{create.Name} may not have been created",Next="Finish"}];

    // One row, read by the same rules as a file.
    (Result Row,UpdateField[] More) NewCustomer()
    {
        var plan=create;
        List<string> headers=["AccountType","Email","DisplayName","GivenName","Surname"],
            values=[plan.Password?"Password":plan.Otp?"EmailOTP":"Federated",plan.Email,plan.Name,plan.First,plan.Last];
        List<UpdateField> more=[];
        void Add(string header,string value){headers.Add(header);values.Add(value);}
        if(plan.Workforce){Add("SourceDomain",plan.Home);Add("SourceObjectId",plan.Source);}
        void Store(UpdateField field,string value){more.Add(field with{Column=values.Count});Add(field.Name,value);}
        if(plan.Password && plan.Alias!="" && Usernames!=false)Store(new(-1,"Username"),plan.Alias);
        foreach(var (name,text) in plan.Values)if(text!="")Store(customFields.GetValueOrDefault(name)??new(-1,name),text);
        var row=new Import([..headers],[[..values]],"").Map(1,2,3,4,more:[..more])[0];
        return (plan.Otp && plan.Later?row with{Person=row.Person with{Later=true}}:row,[..more]);
    }

    string? NewCustomerIssue()
    {
        if(create.Email=="")return "Enter an email address";
        if(create.Name=="")return "Enter a display name";
        if(create.Workforce && (create.Home=="" || !Guid.TryParse(create.Source,out _)))return "Enter the home tenant and object ID";
        foreach(var (name,text) in create.Values)
        {
            var field=customFields.GetValueOrDefault(name)??new UpdateField(-1,name);
            if(text!="" && field.Parse(text)==null)return $"{DetailName(field)}: {field.Rule}";
        }
        try{if(NewCustomer().Row is {Status:"Invalid"} wrong)return wrong.Detail;}
        catch(InvalidDataException ex){return ex.Message;}
        return graph==null?"Connect a tenant to continue":null;
    }

    void DrawNewCustomer(StackPanel body)
    {
        TextBox? display=null;
        bool filling=false;
        // The display name follows the first and last name until someone types their own.
        void Suggest()
        {
            if(create.NameTyped || display==null)return;
            filling=true;
            display.Text=$"{create.First} {create.Last}".Trim();
            filling=false;
        }
        TextBox Cell(Panel grid,string label,string note,string value,Action<string> set)
        {
            var box=Input(label,value,set);
            LabeledCell(grid,label,note,box);
            return box;
        }
        var who=CardGrid(body,2);
        Cell(who,"Email","Required. They sign in with this",create.Email,text=>create.Email=text);
        // Without the tenant setting a username can't be used, so it isn't offered.
        bool named=create.Password && Usernames!=false;
        if(!named)create.Alias="";
        if(named)Cell(who,"Username","Optional, such as alex123",create.Alias,text=>create.Alias=text);
        else display=Cell(who,"Display name","Required",create.Name,text=>{create.Name=text;create.NameTyped|=!filling && text!="";});
        Cell(who,"First name","",create.First,text=>{create.First=text;Suggest();});
        Cell(who,"Last name","",create.Last,text=>{create.Last=text;Suggest();});
        if(named)display=Cell(who,"Display name","Required",create.Name,text=>{create.Name=text;create.NameTyped|=!filling && text!="";});
        if(create.Password)UsernameNote(body);
        if(create.Workforce)
        {
            Heading(body,"Their work account");
            var work=CardGrid(body,2);
            Cell(work,"Home tenant","Such as fabrikam.onmicrosoft.com",create.Home,text=>create.Home=text);
            Cell(work,"Object ID there","From the employee’s own tenant",create.Source,text=>create.Source=text);
        }
        var page=new StackPanel{Margin=new Thickness(0,14,0,0)};
        body.Children.Add(page);
        object Note(string[] names)=>names.Count(n=>create.Values.GetValueOrDefault(n)is {Length:>0}) is >0 and var filled?Chips.Make(filled==1?"1 value":$"{filled} values",Tone.Good):"Optional";
        void Group(string key,string title,string[] names)
        {
            if(names.Length==0)return;
            Expander fold=null!;
            fold=Fold(page,"new."+key,title,Note(names),inside=>{
                var grid=CardGrid(inside,2);
                foreach(var name in names)
                {
                    var field=customFields.GetValueOrDefault(name)??new UpdateField(-1,name);
                    ValueCell(grid,field,DetailName(field),field.Extension?FieldType(field):FieldHint(name),create.Values.GetValueOrDefault(name)??"",text=>{
                        create.Values[name]=text;
                        if(fold!=null)SayInside(fold,Note(names));
                        CheckScreen();
                    });
                }
            },open:names.Any(n=>create.Values.GetValueOrDefault(n) is {Length:>0}));
        }
        Group("custom","Custom attributes",[..customFields.Keys]);
        foreach(var (title,names) in UpdateField.Groups)Group(title,title,[..names.Intersect(StandardDetails)]);
        if(graph!=null && customFields.Count==0)Action(Actions(page,6),"Find custom attributes in this tenant",FindCustom);
    }

    string NewCustomerQuestion()=>create.Row?.Status switch{"Ready"=>$"Create {create.Name}?","Existing"=>"Someone already signs in with this email",_=>"Checking this customer"};

    internal async Task CheckNewCustomer()
    {
        if(graph is not {} directory || running!=null || NewCustomerIssue()!=null)return;
        var plan=create;
        plan.Row=null;
        plan.Issue="";
        await Busy("Checking this customer…",async ct=>{
            var (row,more)=NewCustomer();
            Result[] one=[row];
            try{await directory.ProvisioningAccess(Goal.Provision,false,ct,more);}
            catch(InvalidDataException ex){Status.Text=ex.Message;return;}
            if(plan.Password)recovery=await directory.RecoveryReview(ct);
            await new Runner(directory).Run(one,false,(_,_)=>{},ct);
            if(one[0].Status=="Unchecked")throw new OperationCanceledException();
            plan.Row=one[0];
            Status.Text=one[0].Status is "Ready" or "Existing"?"Check complete. Nothing was changed.":one[0].Detail;
        });
        if(create!=plan || guide==null)return;
        if(plan.Row?.Status is not ("Ready" or "Existing"))plan.Issue=Status.Text;
        DrawScreen();
    }

    void DrawNewCheck(StackPanel body)
    {
        if(create.Issue!=""){Tip(body,create.Issue,true);Action(Actions(body,12),"Check again",()=>_=CheckNewCustomer());return;}
        if(create.Row is not {} row || graph==null){Words(body,"This looks for the email address in your tenant. Nothing is created yet.");return;}
        // The account that was found has its own name, not the one typed here.
        bool taken=row.Status=="Existing";
        body.Children.Add(FileSummary(taken?create.Email:create.Name,taken?graph.Tenant.Name:$"{create.Email}   ·   {graph.Tenant.Name}","\uE77B"));
        if(taken)
        {
            Tip(body,"Entra allows one account for each sign-in email. You can open that person instead and change their details.");
            if(row.Id is {} id)Action(Actions(body,12),"Open this person",()=>_=OpenCreated(id));
            return;
        }
        body.Children.Add(new Border{Height=16});
        List<(string,string,string)> facts=[("Signs in with",create.Password?"Email and password":create.Otp?"Email code":"Work account",create.Password && create.Alias!=""?"Or with the username "+create.Alias:create.Otp?create.Later?"Can switch to a password later":FlowTemplate.CodeShort:"")];
        void Fact(string name,string value){if(value!="")facts.Add((name,value,""));}
        Fact("First name",create.First);
        Fact("Last name",create.Last);
        Fact("Home tenant",create.Workforce?create.Home:"");
        foreach(var (name,text) in create.Values)Fact(DetailName(customFields.GetValueOrDefault(name)??new(-1,name)),text);
        ColumnPreview(body,facts,"Detail","Value","");
        if(!create.Password)return;
        Tip(body,"Entra needs a password for this account, so the app creates a strong random one that nobody sees. The customer chooses Forgot password the first time and sets their own.");
        if(recovery.Contains("No enabled") || recovery.Contains("unverified"))Tip(body,recovery,true);
    }

    internal async Task CreateNewCustomer()
    {
        if(graph is not {} directory || running!=null || create.Row?.Status!="Ready")return;
        var plan=create;
        plan.Issue="";
        await Busy("Creating the customer…",async ct=>{
            var (_,more)=NewCustomer();
            Result[] one=[plan.Row!];
            try{await directory.ProvisioningAccess(Goal.Provision,true,ct,more,plan.Otp && plan.Later);}
            catch(InvalidDataException ex){Status.Text=ex.Message;return;}
            refreshNeeded=true;
            await new Runner(directory).Run(one,true,(_,_)=>{},ct);
            plan.Row=one[0];
            Status.Text=one[0].Status=="Created"?"Created.":one[0].Detail==Runner.HalfNote?"The account was made, but its sign-in couldn’t be changed to a code. Choose Create customer again to finish.":one[0].Detail;
        });
        if(create!=plan || guide==null)return;
        // An answer that never arrived is neither a success nor a failure.
        if(plan.Row?.Status is "Created" or "Unknown"){ShowScreen(guide.Included.Single(s=>s.Name=="Done"));return;}
        if(plan.Row?.Status!="Existing")plan.Issue=Status.Text;
        DrawScreen();
    }

    void DrawNewDone(StackPanel body)
    {
        if(create.Row is not {} row || graph==null)return;
        body.Children.Add(FileSummary(create.Name,$"{create.Email}   ·   {graph.Tenant.Name}","\uE77B"));
        if(row.Status!="Created"){Tip(body,"Entra didn’t answer in time. Search for this email address in Find users before you try again.",true);return;}
        if(row.Detail.StartsWith("Username not"))Tip(body,"The account is ready, but the username isn’t confirmed yet. Open this person in a minute to check it.",true);
        Heading(body,"Tell them");
        Words(body,"Entra doesn’t send them anything, so they only know about their account when you tell them.");
        DrawEmailOffer(body,[new(create.Email,create.Name,create.Password?"Password":create.Otp?"EmailOTP":"Federated")]);
        var actions=Actions(body,12);
        if(row.Id is {} id)Action(actions,"Open this person",()=>_=OpenCreated(id));
        Action(actions,"Create another customer",()=>{
            create=new(){One=true,Password=create.Password,Otp=create.Otp,Workforce=create.Workforce,Home=create.Home};
            ShowScreen(guide!.Included.Single(s=>s.Name=="Details"));
        });
    }

    // Groups and every other detail are on the person's own page.
    async Task OpenCreated(Guid id)
    {
        if(graph==null || running!=null)return;
        var person=new PersonMatch(id,create.Row?.Status=="Existing"?create.Email:create.Name,create.Email,"",true);
        CloseGuide();
        StartFind(person);
        if(await OpenPerson() && guide!=null)ShowScreen(guide.Included.Single(s=>s.Name=="Details"));
        else if(guide!=null)Status.Text="Entra can need a minute to show a new account. Choose Continue to try again.";
    }
}
