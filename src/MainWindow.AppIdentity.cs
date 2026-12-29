using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Eeid;

// What apps recognize a customer by. The wizard asks it for a new tenant, and Apps shows it for each app.
public partial class MainWindow
{
    const string ClaimSteps=Learn+"external-id/customers/how-to-add-attributes-to-token",NameIdSteps=Learn+"identity-platform/saml-claims-customization";
    const string IdentityQuestion="How will your apps know who someone is?",
        IdentityHint="Every sign-in gives your app an ID for the customer. In SAML that’s the NameID, in OpenID Connect it’s a claim. Your app looks up the customer’s profile by it.";

    LearningPlan? Decision=>graph==null?null:learning.Plans.GetValueOrDefault(graph.Tenant.Id);

    void DrawIdentity(StackPanel body,LearningPlan plan)
    {
        // A new tenant starts with the simplest choice. Apps that exist already read something, so there it stays open.
        bool wizard=guide is {Rail:true};
        var chosen=plan.Key??(wizard?PersonKey.Email:null);
        var ways=CardGrid(body,2);
        void Way(PersonKey key,string title,string detail)
        {
            var card=Card(new RadioButton{Style=(Style)FindResource("BrandChoice"),GroupName=Guid.NewGuid().ToString("N"),IsChecked=chosen==key,Padding=new Thickness(14,10,12,11)},"",title,detail,"",false,()=>{
                plan.Key=key;
                if(key==PersonKey.OwnId && plan.KeyName=="")plan.KeyName=AppIdentity.Suggested;
                SaveLearning();
            },wizard && key==PersonKey.Email?[Chips.Make("Default")]:null);
            Place(ways,card);
        }
        Way(PersonKey.Email,"Email address","The simplest start. It’s there from the first sign-in, but people can change it.");
        Way(PersonKey.OwnId,"An ID of your own","A “PersonId” that you give each person. It survives almost any change, but you have to fill it in.");
        Way(PersonKey.ObjectId,"Object ID from Entra","Always there and never changes. But it belongs to the account, not to the person.");
        Way(PersonKey.Unsure,"Not decided yet",wizard?"Continue for now. Results will remind you.":"Decide later. Do it before customers use your apps.");

        DrawOutcomes(body,chosen);
        if(chosen==PersonKey.OwnId)DrawOwnId(body,plan);
        if(chosen==PersonKey.ObjectId)Points(body,"Before you rely on it",
            "**Avoid new accounts.** If someone needs one, your apps see a new person."+(plan.Password==false?" With email codes, that can include people who switch to a password later.":" You have to move their profile in each app yourself."),
            "**Set it in SAML apps.** They get the username (UPN) unless you choose the object ID. The username also belongs to the account, and an administrator can change it.",
            "**Use oid, not sub.** In OpenID Connect, sub is different for every app.");
        if(chosen==PersonKey.Email)Points(body,"Before you rely on it",
            "**Change it in your apps first.** When someone gets a new address, update their profile in each app before they sign in again.",
            "**Think about old addresses.** If a company or provider gives one to somebody else, that person could open the old profile. Microsoft [advises against](https://learn.microsoft.com/en-us/entra/identity-platform/id-token-claims-reference) using an address to decide who may see what.",
            "**Keep Email filled in.** If it’s empty in someone’s profile, SAML apps get the username (UPN).",
            "**Many people with two addresses?** Then an ID of your own is worth the work.");
        if(AppIdentity.Decided(chosen))
        {
            body.Children.Add(new Border{Height=10});
            Fold(body,"identity.steps","Where to set it in Entra","",inside=>{
                Heading(inside,"SAML apps",0);
                Numbered(inside,null,NameIdHelp(plan));
                Heading(inside,"OpenID Connect apps",10);
                Numbered(inside,null,ClaimHelp(plan));
            });
        }
    }

    void Points(StackPanel body,string title,params string[] lines)
    {
        Heading(body,title);
        Numbered(body,null,lines);
    }

    static string[] NameIdHelp(LearningPlan plan)=>[
        $"In [Entra]({Portal}), open **Enterprise apps**, choose the app, then **Single sign-on → Attributes & Claims**.",
        "Open **Unique User Identifier (Name ID)**.",
        plan.Key switch{
            PersonKey.OwnId=>$"Choose **Directory schema extension** as the source, then **b2c-extensions-app** and **{plan.KeyName}**. See [Microsoft’s steps]({NameIdSteps}).",
            PersonKey.ObjectId=>$"Choose **user.objectid** as the source attribute. See [Microsoft’s steps]({NameIdSteps}).",
            _=>$"Choose **user.mail** as the source attribute. See [Microsoft’s steps]({NameIdSteps})."}];

    static string[] ClaimHelp(LearningPlan plan)=>plan.Key switch{
        PersonKey.OwnId=>[$"In [Entra]({Portal}), open **App registrations**, choose the app, then the link under **Managed application in local directory**.",
            $"Open **Single sign-on → Attributes & Claims → Add new claim**. Choose **Directory schema extension**, then **b2c-extensions-app** and **{plan.KeyName}**.",
            $"Allow mapped claims in the app’s manifest. See [Microsoft’s steps]({ClaimSteps})."],
        PersonKey.ObjectId=>["There is nothing to set. The app reads the **oid** claim, and has to ask for the **profile** scope."],
        _=>["The app asks for the **email** scope and reads the **email** claim."]};

    enum Outlook { Good, Bad, Work }

    // The same few events for each choice, because that is where they differ.
    void DrawOutcomes(StackPanel body,PersonKey? chosen)
    {
        Heading(body,"How they compare");
        PersonKey[] keys=[PersonKey.Email,PersonKey.OwnId,PersonKey.ObjectId];
        var grid=new Grid();
        grid.ColumnDefinitions.Add(new(){Width=new GridLength(1.45,GridUnitType.Star)});
        foreach(var _ in keys)grid.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        int row=0;
        void Put(FrameworkElement item,int column,bool first=false,bool last=false)
        {
            bool on=column>0 && keys[column-1]==chosen;
            var cell=new Border{Child=item,Padding=new Thickness(column==0?0:10,8,8,8),BorderBrush=Edge,BorderThickness=new Thickness(0,first?0:1,0,0),Background=on?Pale:Brushes.Transparent,
                CornerRadius=on?new CornerRadius(first?8:0,first?8:0,last?8:0,last?8:0):default};
            Grid.SetRow(cell,row);
            Grid.SetColumn(cell,column);
            grid.Children.Add(cell);
        }
        grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
        Put(new TextBlock(),0,true);
        string[] heads=["Email address","Your own ID","Object ID"];
        for(int i=0;i<3;i++)Put(new TextBlock{Text=heads[i],FontWeight=FontWeights.SemiBold,FontSize=14,Foreground=keys[i]==chosen?Teal:Ink},i+1,true);

        void Add(string title,string detail,bool last,params (Outlook Turn,string Text)[] cells)
        {
            row++;
            grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var label=new StackPanel();
            label.Children.Add(new TextBlock{Text=title,FontSize=14,FontWeight=FontWeights.SemiBold});
            if(detail!="")label.Children.Add(new TextBlock{Text=detail,FontSize=13,Foreground=Muted});
            Put(label,0);
            for(int i=0;i<3;i++)
            {
                var (turn,text)=cells[i];
                var line=new DockPanel();
                line.Children.Add(new TextBlock{Text=turn switch{Outlook.Good=>"\uE73E",Outlook.Bad=>"\uE711",_=>"\uE70F"},FontFamily=Icons,FontSize=12,Width=20,Margin=new Thickness(0,4,0,0),
                    Foreground=turn switch{Outlook.Good=>Teal,Outlook.Bad=>Frozen("#97231B"),_=>Amber}});
                line.Children.Add(new TextBlock{Text=text,FontSize=14});
                AutomationProperties.SetName(line,$"{title}. {heads[i]}: {text}");
                Put(line,i+1,last:last);
            }
        }
        Add("Someone changes their email address","",false,(Outlook.Bad,"New profile"),(Outlook.Good,"Same profile"),(Outlook.Good,"Same profile"));
        Add("Someone needs a new account","For example, to sign in another way",false,(Outlook.Good,"Same profile"),(Outlook.Good,"Same profile"),(Outlook.Bad,"New profile"));
        Add("Someone has two accounts","For example, as employee and customer",false,(Outlook.Bad,"Two profiles"),(Outlook.Good,"One profile"),(Outlook.Bad,"Two profiles"));
        Add("You move to another tenant","",false,(Outlook.Good,"Same profile"),(Outlook.Good,"Same profile"),(Outlook.Bad,"New profile"));
        Add("What it asks of you","",true,(Outlook.Work,"Keep Email filled in"),(Outlook.Work,"Give everyone an ID"),(Outlook.Good,"Nothing"));
        body.Children.Add(grid);
    }

    void DrawOwnId(StackPanel body,LearningPlan plan)
    {
        var known=OwnAttribute(plan.KeyName);
        Heading(body,"What will you call it?");
        Row(body,"Custom attribute",known!=null?"It exists in this tenant":"Letters and numbers. It can’t be renamed later",Input("Name of the custom attribute",plan.KeyName,text=>plan.KeyName=text),known!=null?true:null);
        if(graph!=null && !helpDesk && known==null && !(guide is {Rail:true} && Offered))
        {
            var row=Actions(body,0);
            Action(row,"Create it in this tenant…",()=>_=CreateOwnId(plan));
        }
        Points(body,"Before you rely on it",
            "**Fill it in before the first sign-in.** If it’s empty, SAML apps get the username (UPN) instead and may make a second profile. "+(plan.Managed==true?"Add it as a column in **Create users**.":
                "**Update users** fills it in from a file. For sign-up, let a [custom extension](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-custom-extensions) on your server set it."),
            "**Never give two people the same ID.** Entra doesn’t check. They would open each other’s profile.",
            "**Don’t let customers type it.** Someone could enter another person’s ID. Leave it out of sign-up, or hide it there.",
            "**Copy it to a new or second account** only after you know that both belong to the same person.");
        if(known!=null && SignUpFlows(known.Name) is {Length:>0} flows)
            Tip(body,$"Customers can fill in {plan.KeyName} themselves in {string.Join(", ",flows)}. Hide it there first.",true);
    }

    // The attribute as this tenant spells it.
    UpdateField? OwnAttribute(string name)=>graph==null?null:customFields.Values.FirstOrDefault(f=>Label(f).Equals(name,StringComparison.OrdinalIgnoreCase));

    async Task CreateOwnId(LearningPlan plan)
    {
        if(graph is not {} directory || running!=null)return;
        string name=plan.KeyName;
        if(!AppIdentity.ValidName(name)){Status.Text="Use up to 64 letters and numbers, starting with a letter.";return;}
        if(customFields.Count==0)await Busy("Looking for custom attributes…",ct=>ReadAttributes(ct,true));
        if(graph!=directory)return;
        if(OwnAttribute(name) is {} found){plan.KeyName=Label(found);SaveLearning();Status.Text=$"{plan.KeyName} already exists in this tenant.";DrawScreen();return;}
        await CreateSmartAttribute(name,"The ID your apps recognize a person by",false);
    }

    // ---- In Apps ----

    AppIdentity.Verdict IdentityOf(InventoryItem app)=>AppIdentity.Judge(Decision?.Key,Decision?.KeyName??"",app.Kind=="SAML",appReads.Claims.GetValueOrDefault(app.Id));

    void UpdateIdentityStrip(InventoryItem? row)
    {
        bool show=!helpDesk && currentPage==NavApplications && LiveApp(row) && AppIdentity.Shown(row);
        IdentityStrip.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        var found=IdentityOf(row!);
        IdentityChip.Content=Chips.Make(found.Chip,found.Tone);
        IdentityDetail.Text=found.Detail;
        ShowIdentity.Content=AppIdentity.Decided(Decision?.Key)?"Show details":"Decide";
        if(!appReads.Claims.ContainsKey(row!.Id))_=ReadIdentity(row,true);
    }

    async Task ReadIdentity(InventoryItem app,bool wait,bool asked=false)
    {
        var reads=appReads;
        bool saml=app.Kind=="SAML",policy=asked || graph?.Known(AppIdentity.Permission)==true;
        if(graph is not {} directory || !AppIdentity.NeedsRead(Decision?.Key,saml,policy) || !reads.Loading.Add("claims "+app.Id))return;
        try
        {
            // Moving through the list quickly doesn't start a request for every row.
            if(wait)await Task.Delay(200,reads.Stop.Token);
            if(wait && !ReferenceEquals(InventoryList.SelectedItem,app))return;
            Guid.TryParse(app.Fields.GetValueOrDefault("Application object"),out var registration);
            reads.Claims[app.Id]=await directory.ReadClaims(registration,Enterprise(app),policy,reads.Stop.Token);
        }
        catch(OperationCanceledException){return;}
        catch(Exception){reads.Claims[app.Id]=null;}
        finally{reads.Loading.Remove("claims "+app.Id);}
        if(reads!=appReads)return;
        if(drawnApp==app){UpdateIdentityStrip(app);FrameSummary();}
        if(guide is {Title:IdentityTitle})DrawScreen();
    }

    const string IdentityTitle="How apps know a customer";

    void OpenIdentity(object sender,RoutedEventArgs e)
    {
        if(running!=null || graph is not {} directory || drawnApp is not {} app || !AppIdentity.Shown(app))return;
        var plan=learning.For(directory.Tenant.Id);
        var decide=new GuideScreen("Decision",IdentityQuestion,IdentityHint,body=>DrawIdentity(body,plan)){Needs=()=>IdentityNeeds(plan)};
        var check=new GuideScreen("This app","","Your decision is for the whole tenant. Each app has its own setting in Entra.",body=>DrawAppIdentity(body,plan,app)){Title=()=>app.Name,Next="Finish",
            Included=()=>plan.Key!=PersonKey.Unsure};
        var steps=new GuidePlan("Apps",IdentityTitle,[decide,check]){Closed=()=>{
            SaveLearning();
            // What has to be read depends on the decision.
            foreach(var other in appReads.Claims.Where(c=>c.Value is not {PolicyRead:true}).Select(c=>c.Key).ToArray())appReads.Claims.Remove(other);
            UpdateIdentityStrip(drawnApp);
            FrameSummary();
        }};
        if(AppIdentity.Decided(plan.Key))steps.Current=check;
        OpenGuide(steps);
        if(customFields.Count==0 && plan.Key==PersonKey.OwnId && directory.Missing(["Application.Read.All"]).Length==0)_=LoadIdentityFields();
    }

    async Task LoadIdentityFields()
    {
        await Busy("Reading custom attributes…",async ct=>{await ReadAttributes(ct,true);Status.Text="";});
        if(guide is {Title:IdentityTitle})DrawScreen();
    }

    // Continue accepts the default. Only looking at the page decides nothing.
    Task<bool> KeepDefaultIdentity()
    {
        if(Plan.Key==null)Answered(()=>Plan.Key=PersonKey.Email);
        return Task.FromResult(true);
    }

    static string? IdentityNeeds(LearningPlan plan)=>plan.Identity?null:plan.Key==PersonKey.OwnId?"Use letters and numbers, starting with a letter":"Choose an option";

    void DrawAppIdentity(StackPanel body,LearningPlan plan,InventoryItem app)
    {
        bool saml=app.Kind=="SAML",open=!saml && plan.Key!=PersonKey.OwnId;
        if(!appReads.Claims.ContainsKey(app.Id))_=ReadIdentity(app,false);
        var found=IdentityOf(app);
        string spoken=AppIdentity.Named(plan.Key,plan.KeyName);
        Row(body,"You decided on","For every app in this tenant",Chips.Make(spoken));
        if(open)
        {
            string claim=plan.Key==PersonKey.ObjectId?"oid":"email";
            Row(body,"This app finds it in","OpenID Connect always offers it",Chips.Make($"The {claim} claim"));
            Rich(body,plan.Key==PersonKey.ObjectId?"There is nothing to set in Entra. The app asks for the **profile** scope and reads **oid**. Make sure it doesn’t use **sub**, which is different for every app.":
                "There is nothing to set in Entra. The app asks for the **email** scope and reads **email**.",top:8);
            Action(Actions(body,6),"Open in Entra",()=>OpenInEntra(this,new()));
            return;
        }
        bool known=appReads.Claims.GetValueOrDefault(app.Id)?.PolicyRead==true || found.Tone==Tone.Good;
        Row(body,"This app gets",known?"Read from Entra":"Not checked",known?Chips.Make(found.Chip,found.Tone):Chips.Make("Look in Entra"),known?found.Tone==Tone.Good:null);
        if(found.Tone==Tone.Warn)Tip(body,"Changing this for an app that people already use can give them a new, empty profile. Update the profiles in the app first.",true);
        if(found.Tone!=Tone.Good)Points(body,"Set it in Entra",saml?NameIdHelp(plan):ClaimHelp(plan));
        else Words(body,"Nothing to change. Sign in once to see that the app finds the right profile.",top:8);
        var row=Actions(body,10);
        Action(row,"Open in Entra",()=>OpenInEntra(this,new()));
        if(known)Action(row,"Check again",()=>_=CheckIdentity(app));
        else
        {
            Action(row,"Let the app check it…",()=>_=CheckIdentity(app));
            Words(body,$"To read this setting, Microsoft asks for {AppIdentity.Permission}. That permission can also change it, because there is none that only reads. This page never changes it.",top:8);
        }
    }

    async Task CheckIdentity(InventoryItem app)
    {
        if(running!=null || !await AskAccess(new("Claims and NameID",[AppIdentity.Permission],[])))return;
        appReads.Claims.Remove(app.Id);
        await Busy(log:"Reading what an app receives",message:$"Checking {app.Name}…",action:async _=>{
            await ReadIdentity(app,false,true);
            Status.Text=appReads.Claims.GetValueOrDefault(app.Id)?.PolicyRead==true?"Checked. Nothing was changed.":"This setting couldn’t be read. You need the Application Administrator role.";
        });
        DrawScreen();
    }
}
