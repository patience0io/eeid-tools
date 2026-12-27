using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;

namespace Eeid;

// Emails to customers: choose a template, make it yours, then copy it or send it. Opens from Users, and after creating customers.
public partial class MainWindow
{
    internal const string ByCopy="copy",ByApp="app",ByMailbox="m365",ByServer="smtp";
    internal EmailStore Emails {get;set;}=new(Path.Combine(ScriptStore.LocalRoot,"emails.json"));

    sealed class EmailPlan
    {
        // Opened from the Users page: the people are chosen here, and the button on the last page closes it.
        internal bool Typed;
        internal string People="",Type="Password",Name="",Shown="",Test="",Group="";
        internal bool Dark;
        internal EmailReader[] Readers=[];
        // Where the people come from: a group, or a list the user supplies.
        internal bool? ByGroup;
        internal Guid GroupId;
        internal string GroupName="";
        internal MailGroup? Members;
        internal EmailTemplate Template=EmailTemplate.Examples[0];
        // From the Users page nothing is chosen at first. New customers get the welcome email.
        internal bool Chosen;
        internal EmailLook Look=new();
        internal MailSettings Mail=new();
        internal MailRow[] Rows=[];
        internal string Copied="";
        // The setup that comes back afterwards.
        internal GuidePlan? Back;
    }

    EmailPlan mail=new();
    // Both stay in memory until the app closes or another tenant is connected.
    IMailer? mailbox;
    System.Security.SecureString? mailPassword;

    // Test hooks. A test never opens a browser, a mail app or a connection.
    internal Func<MailSettings,CancellationToken,Task<IMailer>>? OpenMailer {get;set;}
    internal Func<Uri,bool> OpenMailApp {get;set;}=Graph.OpenPage;
    internal TimeSpan? MailPause {get;set;}

    void StartEmails(object sender,RoutedEventArgs e)=>OpenEmails([],null);

    void OpenEmails(EmailReader[] people,GuidePlan? back)
    {
        var id=graph?.Tenant.Id??Guid.Empty;
        mail=new(){Typed=back==null,Chosen=back!=null,Readers=people,Back=back,Mail=Emails.Mail,Look=Emails.Look(id)??FirstLook()};
        if(mail.Mail.Way=="")mail.Mail=mail.Mail with{Way=ByCopy};
        if(mail.Mail.Name!="")mail.Mail=Emails.Setup(mail.Mail.Name)??mail.Mail with{Name=""};
        OpenGuide(new("Users","Email your customers",[
            new("Email","What do you want to send?","You can change every word next.",DrawMailTemplates){Needs=()=>mail.Chosen?null:"Choose one, or create your own"},
            new("People","Who gets this email?","Each person gets their own email. Nobody sees the other addresses.",DrawMailPeople)
                {Included=()=>mail.Typed,Needs=PeopleNeed},
            new("Look","Who is it from?","The app fills these in. They’re remembered for this tenant, on this computer.",DrawMailLook)
                {Needs=LookIssue,Leave=()=>{Emails.Keep(id,mail.Look);return Task.FromResult(true);}},
            new("Message","Make it yours","The preview shows what a customer gets.",DrawMailMessage){Needs=()=>CustomerEmail.Issue(mail.Template,mail.Look),Enter=FindGap,
                Leave=()=>{Emails.Keep(id,mail.Look);return Task.FromResult(true);}},
            new("Send","How do you want to send it?","",DrawMailSend){Title=()=>Readers1?$"How do you want to send it to {(mail.Readers[0].Greeting is {Length:>0} name?name:mail.Readers[0].Email)}?":$"How do you want to send it to {mail.Readers.Length:N0} customers?",
                Needs=MailNeeds,Move=()=>Sends?new($"Send {Count(mail.Readers.Length)}…",()=>_=SendEmails()):new("Finish",()=>Back(this,new()))},
            new("Sent","","",DrawMailSent){Included=()=>mail.Rows.Any(r=>r.Status!=MailRow.Waiting),Title=()=>Tally(MailRow.Sent)==mail.Rows.Length?"Your emails are sent":"Some emails still need a look",Next="Finish"}
        ]){Need=()=>mail.ByGroup==true && guide?.Current.Name=="People"?new("Email a group",MailGroup.Permissions,[]):null,Closed=()=>mail=new(),TenantChanged=cleared=>{
            // The people belong to the tenant they were created in.
            mail.Back?.TenantChanged(cleared);
            if(!cleared)return;
            mail.Back=null;
            if(mail.ByGroup!=true)return;
            ForgetMailGroup();
            var steps=guide!.Included;
            int people=Array.FindIndex(steps,s=>s.Name=="People");
            if(Array.IndexOf(steps,guide.Current)>people)guide.Current=steps[people];
        }});
        if(back!=null)GuideExit.Content="Back to "+back.Title.ToLowerInvariant();
    }

    // Leaves the emails and shows the setup they were opened from, with its results still on the page.
    bool ReturnFromEmails()
    {
        if(guide==null || mail.Back is not {} back)return false;
        mail=new();
        OpenGuide(back);
        return true;
    }

    void ForgetMailbox()
    {
        mailbox?.Dispose();
        mailbox=null;
        mailPassword=null;
    }

    static string Count(int emails)=>emails==1?"1 email":$"{emails:N0} emails";
    int Tally(string status)=>mail.Rows.Count(r=>r.Status==status);
    bool Readers1=>mail.Readers.Length==1;
    bool Sends=>mail.Mail.Way is ByMailbox or ByServer;
    // Only the steps to sign in differ between people. Without them, one email fits everyone.
    IEnumerable<IGrouping<string,EmailReader>> Groups()=>mail.Readers.GroupBy(r=>mail.Template.Steps?r.Type:"",StringComparer.OrdinalIgnoreCase).OrderByDescending(g=>g.Count());
    string ShownKind=>Groups().Select(g=>g.Key).ToArray() is {Length:>0} kinds?kinds.FirstOrDefault(k=>k.Equals(mail.Group,StringComparison.OrdinalIgnoreCase))??kinds[0]:"";
    static string KindName(string type)=>type.ToLowerInvariant() switch{""=>"Everyone","emailotp"=>"With an email code","federated"=>"With a work account","other"=>"With another account",_=>"With a password"};

    // ---- People ----

    // One person on each line: an address, "Name <address>" or "address, name".
    internal static EmailReader[] ReadPeople(string text,string type)
    {
        List<EmailReader> people=[];
        foreach(var raw in text.Split('\n').SelectMany(l=>l.Contains('<')?l.Split(';'):Regex.IsMatch(l,@"@.*[;,].*@")?l.Split(';',','):[l]).Select(l=>l.Trim().TrimEnd(',',';')).Where(l=>l!=""))
        {
            var known=Regex.Match(raw,@"^""?(?<name>[^""<]*?)""?\s*<(?<email>[^<>]+)>$");
            string[] parts=known.Success?[known.Groups["email"].Value,known.Groups["name"].Value]:raw.Split([',',';','\t'],2);
            string email=parts[0].Trim();
            if(!people.Any(p=>p.Email.Equals(email,StringComparison.OrdinalIgnoreCase)))people.Add(new(email,parts.Length>1?parts[1].Trim():"",type));
        }
        return [..people];
    }

    string? PeopleIssue()=>mail.Readers.FirstOrDefault(r=>!SmtpMailer.IsAddress(r.Email)) is {} odd?$"Check “{(odd.Email.Length>40?odd.Email[..40]+"…":odd.Email)}”":null;

    string? PeopleNeed()=>mail.ByGroup switch{
        null=>"Choose an option",
        true=>graph==null?"Connect a tenant to continue":mail.Members==null?"Choose a group":mail.Readers.Length==0?"Nobody in this group can get an email":null,
        _=>mail.Readers.Length==0?"Enter at least one email address":PeopleIssue()};

    void DrawMailPeople(StackPanel body)
    {
        var ways=CardGrid(body,2);
        void From(bool group){mail.ByGroup=group;mail.Readers=group?mail.Members?.People??[]:ReadPeople(mail.People,mail.Type);mail.Rows=[];}
        Choice(ways,"\uE70F","I’ll supply the list","Type or paste the email addresses.",mail.ByGroup==false,()=>From(false));
        Choice(ways,"\uE902","Select a group","Everyone in a group of this tenant, such as a smart group.",mail.ByGroup==true,()=>From(true));
        if(mail.ByGroup==true)DrawMailGroup(body);
        else if(mail.ByGroup==false)DrawMailList(body);
    }

    void ForgetMailGroup()
    {
        mail.GroupId=default;
        mail.GroupName="";
        mail.Members=null;
        mail.Readers=[];
        mail.Rows=[];
    }

    void DrawMailGroup(StackPanel body)
    {
        Heading(body,"Which group?");
        var found=new StackPanel();
        var picker=new DirectoryPicker();
        picker.Configure(graph?.Tenant.Id,LookupKind.SecurityGroups);
        if(mail.GroupId!=default)picker.SetCreated(new(mail.GroupId,mail.GroupName));
        picker.Requested+=FindTargets;
        picker.TextChanged+=(_,_)=>{
            Guid.TryParse(picker.Text,out var id);
            if(id==mail.GroupId)return;
            ForgetMailGroup();
            found.Children.Clear();
            (mail.GroupId,mail.GroupName)=(id,picker.Entry.Text);
            CheckScreen();
            if(id!=default)Dispatcher.BeginInvoke(()=>_=LoadMailGroup());
        };
        body.Children.Add(picker);
        body.Children.Add(found);
        if(mail.Members is not {} members)
        {
            if(mail.GroupId!=default)Action(Actions(found,12),"Read the group again",()=>_=LoadMailGroup());
            else Words(found,"You see who gets the email before anything is sent.",top:10);
            return;
        }
        found.Margin=new Thickness(0,14,0,0);
        found.Children.Add(FileSummary(members.Name,members.People.Length==0?"Nobody here can get an email":members.People.Length==1?"1 person gets this email":$"{members.People.Length:N0} people get this email","\uE902"));
        found.Children.Add(new Border{Height=10});
        void List(StackPanel into,IEnumerable<(string Title,string Detail)> rows,int total)
        {
            foreach(var (title,detail) in rows.Take(100))Line(into,title,detail);
            if(total>100)Words(into,$"and {total-100:N0} more.",top:4).FontSize=13;
        }
        if(members.People.Length>0)Fold(found,"mail.members","Who gets it",$"{members.People.Length:N0}",inside=>List(inside,members.People.Select(p=>p.Name==""?(p.Email,""):(p.Name,p.Email)),members.People.Length));
        if(members.Left.Length>0)Fold(found,"mail.left","Left out",$"{members.Left.Length:N0}",inside=>List(inside,members.Left,members.Left.Length));
    }

    internal async Task LoadMailGroup()
    {
        if(running!=null || graph is not {} directory || mail.GroupId==default)return;
        var plan=mail;
        var id=plan.GroupId;
        MailGroup? read=null;
        await Busy("Reading the group…",async ct=>{
            try{read=await directory.ReadMailGroup(id,n=>Status.Text=$"Read {n:N0} members…",ct);Status.Text="";}
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(GraphError ex) when(ex.Status==404){Status.Text="This group doesn’t exist in this tenant.";}
        });
        if(mail!=plan || plan.GroupId!=id || graph!=directory)return;
        plan.Members=read;
        if(read!=null)plan.GroupName=read.Name;
        if(plan.ByGroup==true)(plan.Readers,plan.Rows)=(read?.People??[],[]);
        DrawScreen();
    }

    void DrawMailList(StackPanel body)
    {
        Heading(body,"Email addresses");
        var count=new TextBlock{Foreground=Muted,FontSize=13,Margin=new Thickness(0,6,0,0)};
        void Tell()=>count.Text=mail.Readers.Length==0?"One person on each line. You can add a name: Alex Rivera <alex@example.org>":mail.Readers.Length==1?"1 person":$"{mail.Readers.Length:N0} people";
        void Read(){mail.Readers=ReadPeople(mail.People,mail.Type);mail.Rows=[];}
        var box=new TextBox{Text=mail.People,AcceptsReturn=true,TextWrapping=TextWrapping.NoWrap,MinHeight=120,MaxHeight=260,VerticalContentAlignment=VerticalAlignment.Top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(12,9,12,9)};
        AutomationProperties.SetName(box,"Email addresses");
        box.TextChanged+=(_,_)=>{mail.People=box.Text;Read();Tell();CheckScreen();};
        body.Children.Add(box);
        Tell();
        body.Children.Add(count);
        if(mail.Template.Steps)
        {
            Heading(body,"How do they sign in?");
            Words(body,"This email has the steps to sign in, and they follow your answer.");
            var grid=CardGrid(body,3);
            void Kind(string type,string title,string detail)=>Answer(grid,title,detail,mail.Type==type,()=>SignsIn(type));
            Kind("Password","With a password","They choose one with Forgot password.");
            Kind("EmailOTP","With an email code","They get a new code each time.");
            Kind("Federated","With a work account","They use their employer’s sign-in.");
        }
        Words(body,"To try it out, enter only your own address.",top:mail.Template.Steps?10:2).FontSize=13;
    }

    void SignsIn(string type)
    {
        mail.Type=type;
        mail.Readers=[..mail.Readers.Select(r=>r with{Type=type})];
        mail.Rows=[];
    }

    // ---- What to send ----

    void DrawMailTemplates(StackPanel body)
    {
        void Use(EmailTemplate template,string name=""){mail.Template=template;mail.Name=name;mail.Chosen=true;}
        if(Emails.Issue is {} issue)Tip(body,issue,true);
        bool blank=mail.Chosen && mail.Name=="" && mail.Template.Name==EmailTemplate.Blank.Name;
        DrawOwnEmail(body,blank,()=>{if(!blank)Use(EmailTemplate.Blank);GuideForward(this,new());});
        if(Emails.Templates.Count>0)
        {
            Heading(body,"Your templates");
            var own=CardGrid(body,2);
            foreach(var template in Emails.Templates)Choice(own,"\uE70F",template.Name,template.Subject,mail.Chosen && mail.Name==template.Name,()=>Use(template,template.Name));
            if(mail.Name!="")Action(Actions(body,2),$"Delete “{mail.Name}”",()=>{
                if(!Ask("Delete this template?",$"“{mail.Name}” is removed from this computer. The examples stay.","Delete"))return;
                Emails.Remove(mail.Name);
                Use(EmailTemplate.Examples[0]);
                mail.Chosen=!mail.Typed;
                DrawScreen();
            });
        }
        Heading(body,"Or start from an example");
        var grid=CardGrid(body,2);
        foreach(var example in EmailTemplate.Examples)Choice(grid,example.Icon,example.Name,example.About,mail.Chosen && mail.Name=="" && Origin()==example.Name,()=>Use(example));
    }

    void DrawOwnEmail(StackPanel body,bool chosen,Action write)
    {
        var text=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,16,0)};
        text.Children.Add(new TextBlock{Text="Create your own email",FontSize=16,FontWeight=FontWeights.SemiBold,Foreground=Ink});
        text.Children.Add(new TextBlock{Text="Start with a blank page in your colors. Save it as a template to use it again.",Foreground=Muted,LineHeight=20,Margin=new Thickness(0,3,0,0)});
        var start=new Button{Style=(Style)FindResource(typeof(Button)),Content=chosen?"Continue writing   →":"Create your own   →",VerticalAlignment=VerticalAlignment.Center};
        start.Click+=(_,_)=>write();
        var row=new DockPanel();
        DockPanel.SetDock(start,Dock.Right);
        row.Children.Add(start);
        row.Children.Add(IconTile("\uE70F"));
        row.Children.Add(text);
        body.Children.Add(new Border{Background=Frozen("#F4F9FA"),BorderBrush=chosen?Teal:Edge,BorderThickness=new Thickness(chosen?2:1),CornerRadius=new CornerRadius(10),Padding=new Thickness(16,14,16,14),Margin=new Thickness(0,Emails.Issue==null?0:14,0,0),Child=row});
    }

    // The example a message started from, also after its words changed.
    string Origin()=>EmailTemplate.Examples.FirstOrDefault(e=>e.Name==mail.Template.Name)?.Name??"";

    // ---- The app and the look ----

    EmailLook FirstLook()
    {
        var look=new EmailLook(Company:graph?.Tenant.Name??"");
        return MailApps() is [var only]?look with{App=only.Name,Address=AppAddress(only)}:look;
    }

    InventoryItem[] MailApps()=>inventory==null || helpDesk?[]:inventory.In(Graph.Apps).Where(a=>!a.SystemApp && !a.ToolApp && !a.DesktopClient && a.Fields.GetValueOrDefault("Enabled")!="false").OrderBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase).ToArray();

    // The home page when Entra knows one, or else the site that sign-ins return to.
    internal static string AppAddress(InventoryItem app)
    {
        if(app.SignIns.FirstOrDefault(r=>r.Way==SignInWay.Start)?.CreateUrl() is {} start && EmailLook.AddressIssue(start)==null)return start;
        foreach(var route in app.SignIns.Where(r=>r.Redirect!=null))
            if(Uri.TryCreate(route.Redirect,UriKind.Absolute,out var uri) && EmailLook.AddressIssue(uri.GetLeftPart(UriPartial.Authority)+"/")==null)return uri.GetLeftPart(UriPartial.Authority)+"/";
        return "";
    }

    static readonly (string Name,string Color)[] MailColors=[("Blue",EmailLook.Fluent),("Teal","#126C69"),("Green","#0E700E"),("Purple","#5C2E91"),("Pink","#BF0077"),("Red","#B10E1C"),("Orange","#BC4B09"),("Gray","#455560")];

    void DrawMailLook(StackPanel body)
    {
        void Set(Func<EmailLook,EmailLook> change)=>mail.Look=change(mail.Look);
        bool uses=mail.Template.NeedsApp || mail.Template.NeedsAddress;
        if(uses)
        {
            Heading(body,"Your app",0);
            DrawMailApp(body);
        }
        Heading(body,"From",uses?18:0);
        Row(body,"Organization","Shown at the top and bottom of the email",Input("Organization",mail.Look.Company,text=>Set(l=>l with{Company=text})));
        Row(body,"Who can help","An email address, web page or phone number. Can be left blank",Input("Who can help",mail.Look.Support,text=>Set(l=>l with{Support=text})));
        Heading(body,"Look");
        var colors=new WrapPanel();
        foreach(var (name,color) in MailColors)
        {
            bool chosen=color.Equals(mail.Look.Color,StringComparison.OrdinalIgnoreCase);
            var dot=new Button{Style=(Style)FindResource("GuideStepButton"),Margin=new Thickness(0,0,7,0),ToolTip=name,Content=new Border{Width=30,Height=30,CornerRadius=new CornerRadius(15),Background=Frozen(color),
                BorderBrush=Brushes.White,BorderThickness=new Thickness(chosen?2:0),Child=chosen?new TextBlock{Text="\uE73E",FontFamily=Icons,FontSize=13,Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}:null}};
            AutomationProperties.SetName(dot,name+(chosen?", chosen":""));
            dot.Click+=(_,_)=>{Set(l=>l with{Color=color});DrawScreen();};
            colors.Children.Add(dot);
        }
        var code=Input("Color code",mail.Look.Color,text=>Set(l=>l with{Color=text}));
        code.Width=96;
        code.Margin=new Thickness(4,0,0,0);
        colors.Children.Add(code);
        Row(body,"Color","For the top edge, steps and links. Light and dark versions are made from it",colors);
        var logo=new StackPanel{Orientation=Orientation.Horizontal};
        Action(logo,mail.Look.Logo==""?"Choose a logo…":"Change logo…",()=>{
            var picker=new OpenFileDialog{Filter="Pictures|*.png;*.jpg;*.jpeg"};
            if(picker.ShowDialog(this)==true)UseLogo(picker.FileName);
        }).Margin=new Thickness(0,0,8,0);
        if(mail.Look.Logo!="")Action(logo,"Remove",()=>{Set(l=>l with{Logo="",LogoWidth=0,LogoHeight=0});DrawScreen();}).Margin=new Thickness(0);
        Row(body,"Logo",mail.Look.Logo==""?"PNG or JPG. Without one, the email starts with your organization’s name":"Added. It shows next to your organization’s name",logo);
        if(!uses)Fold(body,"mail.app","Your app",mail.Look.App==""?"Not needed for this email":mail.Look.App,DrawMailApp);
    }

    void DrawMailApp(StackPanel body)
    {
        void Set(Func<EmailLook,EmailLook> change)=>mail.Look=change(mail.Look);
        var apps=MailApps();
        if(apps.Length>0)
            Row(body,"Fill in from an app","Its name and address, as far as Entra knows them",Pick("Fill in from an app",apps.Select(a=>a.Name).Distinct(),apps.Any(a=>a.Name==mail.Look.App)?mail.Look.App:null,name=>{
                var app=apps.First(a=>a.Name==name);
                Set(l=>l with{App=app.Name,Address=AppAddress(app)});
            }));
        Row(body,"Name of the app","As your customers know it",Input("Name of the app",mail.Look.App,text=>Set(l=>l with{App=text})));
        Row(body,"Address","Where customers open the app",Input("Address",mail.Look.Address,text=>Set(l=>l with{Address=text}),"Starts with https://"));
    }

    string? LookIssue()=>mail.Template.NeedsApp && mail.Look.App==""?"Enter the name of your app":mail.Template.NeedsAddress && EmailLook.AddressIssue(mail.Look.Address) is {} wrong?wrong:
        mail.Look.Company==""?"Enter your organization’s name":EmailStore.IsColor(mail.Look.Color)?null:"Enter a color such as #0F6CBD";

    internal void UseLogo(string path)
    {
        try
        {
            using var file=File.OpenRead(path);
            if(file.Length>8_000_000)throw new InvalidDataException("This picture is too large. Choose one under 8 MB.");
            var (png,width,height)=EmailPreview.ReadLogo(file);
            mail.Look=mail.Look with{Logo=png,LogoWidth=width,LogoHeight=height};
            Status.Text="Logo added.";
        }
        catch(InvalidDataException ex){Status.Text=ex.Message;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException or ArgumentException or OverflowException){Status.Text="This picture couldn’t be read. Choose a PNG or JPG.";}
        DrawScreen();
    }

    // ---- The message ----

    EmailReader Example(string type)=>mail.Readers.FirstOrDefault(r=>type=="" || r.Type.Equals(type,StringComparison.OrdinalIgnoreCase))??EmailReader.Sample with{Type=type==""?mail.Type:type};

    void DrawMailMessage(StackPanel body)
    {
        var halves=new Grid();
        halves.ColumnDefinitions.Add(new());
        halves.ColumnDefinitions.Add(new(){Width=new GridLength(22)});
        halves.ColumnDefinitions.Add(new(){Width=new GridLength(1.12,GridUnitType.Star)});
        var words=new StackPanel();
        var shown=new StackPanel();
        Grid.SetColumn(shown,2);
        halves.Children.Add(words);
        halves.Children.Add(shown);
        body.Children.Add(halves);

        var view=new Border();
        var subject=new TextBlock{FontWeight=FontWeights.SemiBold,Margin=new Thickness(0,0,0,10)};
        void Show()
        {
            var email=CustomerEmail.Compose(mail.Template,mail.Look,Example(ShownKind));
            subject.Text="Subject: "+email.Subject;
            view.Child=EmailPreview.Draw(email,mail.Dark);
        }

        TextBox? last=null;
        TextBox Field(string name,string value,Action<string> set,bool tall=false)
        {
            words.Children.Add(new TextBlock{Text=name,FontWeight=FontWeights.SemiBold,FontSize=13,Margin=new Thickness(0,words.Children.Count==0?0:10,0,4)});
            var box=new TextBox{Text=value,AcceptsReturn=tall,TextWrapping=tall?TextWrapping.Wrap:TextWrapping.NoWrap,MinHeight=tall?118:0};
            if(tall)box.VerticalContentAlignment=VerticalAlignment.Top;
            AutomationProperties.SetName(box,name);
            box.TextChanged+=(_,_)=>{set(box.Text.Replace("\r\n","\n"));Show();CheckScreen();};
            box.GotKeyboardFocus+=(_,_)=>last=box;
            words.Children.Add(box);
            return box;
        }
        void Change(Func<EmailTemplate,EmailTemplate> change)=>mail.Template=change(mail.Template);
        Field("Subject",mail.Template.Subject,text=>Change(t=>t with{Subject=text}));
        Field("Title (can be left blank)",mail.Template.Title,text=>Change(t=>t with{Title=text}));
        last=Field("Message",mail.Template.Message,text=>Change(t=>t with{Message=text}),true);
        var fill=new WrapPanel{Margin=new Thickness(0,6,0,0)};
        fill.Children.Add(new TextBlock{Text="Fill in for each person:",FontSize=13,Foreground=Muted,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,8,4)});
        foreach(var (label,code) in new[]{("Name","{name}"),("Email","{email}"),("App","{app}"),("Organization","{company}")})
        {
            var add=new Button{Style=(Style)FindResource("FilterChip"),Content=label,Focusable=false,ToolTip="Adds "+code+" where the cursor is",Margin=new Thickness(0,0,5,4)};
            AutomationProperties.SetName(add,"Add "+label.ToLowerInvariant());
            add.Click+=(_,_)=>{if(last is {} box){int at=box.SelectionStart;box.SelectedText=code;box.SelectionLength=0;box.SelectionStart=at+code.Length;box.Focus();}if(code=="{app}" && mail.Look.App=="")DrawScreen();};
            fill.Children.Add(add);
        }
        words.Children.Add(fill);

        void Part(string name,bool on,Action<bool> set)
        {
            var box=new CheckBox{Content=name,IsChecked=on,Margin=new Thickness(0,10,0,0)};
            box.Click+=(_,_)=>{set(box.IsChecked==true);DrawScreen();};
            words.Children.Add(box);
        }
        // Each part asks for what it needs right below it.
        Part("Show a button",mail.Template.Button!="",on=>Change(t=>t with{Button=on?mail.Look.App==""?"Read more":"Open {app}":"",Link=""}));
        if(mail.Template.Button!="")
        {
            Field("Text of the button",mail.Template.Button,text=>Change(t=>t with{Button=text==""?" ":text}));
            Field("Link of the button",mail.Template.Link==""?mail.Look.Address:mail.Template.Link,text=>Change(t=>t with{Link=text.Trim()==mail.Look.Address?"":text.Trim()==""?" ":text.Trim()}));
        }
        Part("Show the steps to sign in",mail.Template.Steps,on=>Change(t=>t with{Steps=on}));
        if(mail.Template.Steps && mail.ByGroup==false)
        {
            string[] types=["Password","EmailOTP","Federated"];
            var kind=Pick("How they sign in",types.Select(KindName),KindName(mail.Type),text=>SignsIn(types.First(t=>KindName(t)==text)));
            kind.Margin=new Thickness(0,6,0,0);
            words.Children.Add(kind);
        }
        if(mail.Template.NeedsApp && mail.Look.App=="")Field("Name of the app","",text=>mail.Look=mail.Look with{App=text.Trim()});
        if((mail.Template.Steps || mail.Template.Message.Contains("{address}")) && EmailLook.AddressIssue(mail.Look.Address)!=null)Field("Address of the app",mail.Look.Address,text=>mail.Look=mail.Look with{Address=text.Trim()});
        Part("End with a note",mail.Template.NoteTitle+mail.Template.Note!="",on=>Change(t=>on?t with{NoteTitle="Good to know",Note="[Your note]"}:t with{NoteTitle="",Note=""}));
        if(mail.Template.NoteTitle+mail.Template.Note!="")
        {
            Field("Title of the note",mail.Template.NoteTitle,text=>Change(t=>t with{NoteTitle=text}));
            Field("Note",mail.Template.Note,text=>Change(t=>t with{Note=text}));
        }
        DrawSaveTemplate(words);

        var tools=new DockPanel{Margin=new Thickness(0,0,0,8)};
        var browser=Action(tools,"See in browser   ↗",PreviewEmail);
        browser.Margin=new Thickness(8,0,0,0);
        DockPanel.SetDock(browser,Dock.Right);
        var look=Pick("Light or dark",["Light","Dark"],mail.Dark?"Dark":"Light",text=>mail.Dark=text=="Dark");
        look.Width=96;
        DockPanel.SetDock(look,Dock.Right);
        tools.Children.Add(look);
        var kinds=Groups().Select(g=>g.Key).ToArray();
        if(kinds.Length>1){var kind=Pick("Kind of account",kinds.Select(KindName),KindName(ShownKind),text=>mail.Group=kinds.First(k=>KindName(k)==text));kind.Margin=new Thickness(0,0,8,0);tools.Children.Add(kind);}
        else tools.Children.Add(new TextBlock{Text="Preview",FontSize=16,FontWeight=FontWeights.SemiBold,VerticalAlignment=VerticalAlignment.Center});
        shown.Children.Add(tools);
        shown.Children.Add(subject);
        shown.Children.Add(view);
        Show();
    }

    // Starts where something is still missing.
    void FindGap()
    {
        GuideBody.UpdateLayout();
        TextBox? At(string name)=>FindNamed(GuideBody,name) as TextBox;
        if(mail.Template.Subject==""){At("Subject")?.Focus();return;}
        if(At("Message") is not {} box || Regex.Match(box.Text,@"\[[^\[\]\n]{2,60}\]") is not {Success:true} gap)return;
        box.Focus();
        box.Select(gap.Index,gap.Length);
    }

    void DrawSaveTemplate(StackPanel body)
    {
        Heading(body,"Use it again later?",18).FontSize=15;
        var row=new DockPanel();
        var save=new Button{Style=(Style)FindResource("Quiet"),Content="Save template",Margin=new Thickness(8,0,0,0)};
        DockPanel.SetDock(save,Dock.Right);
        var name=new TextBox{Text=mail.Name,MaxLength=60,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(name,"Name of your template");
        void Check()=>save.IsEnabled=name.Text.Trim()!="" && Emails.Issue==null;
        name.TextChanged+=(_,_)=>Check();
        save.Click+=(_,_)=>SaveTemplate(name.Text.Trim());
        row.Children.Add(save);
        row.Children.Add(name);
        body.Children.Add(row);
        Check();
        Words(body,Emails.Issue??"Give it a name. It is saved on this computer, without anyone’s address.",top:5).FontSize=13;
    }

    internal void SaveTemplate(string name)
    {
        if(EmailTemplate.Examples.Append(EmailTemplate.Blank).Any(e=>e.Name.Equals(name,StringComparison.OrdinalIgnoreCase))){Status.Text=$"“{name}” is already used by the app. Choose another name.";return;}
        if(!mail.Name.Equals(name,StringComparison.OrdinalIgnoreCase) && Emails.Templates.Any(t=>t.Name.Equals(name,StringComparison.OrdinalIgnoreCase)) && !Ask("Replace this template?",$"You already have a template named “{name}”.","Replace"))return;
        mail.Template=mail.Template with{Name=name};
        if(!Emails.Keep(mail.Template)){Status.Text="The template couldn’t be saved. Check the space and permissions on this computer.";return;}
        mail.Name=name;
        Status.Text=$"“{name}” saved.";
        DrawScreen();
    }

    // The exact HTML, with made-up details. The file is replaced each time.
    void PreviewEmail()
    {
        try
        {
            string file=Path.Combine(Path.GetTempPath(),"eeid-email-preview.html");
            File.WriteAllText(file,CustomerEmail.Compose(mail.Template,mail.Look,EmailReader.Sample with{Type=ShownKind==""?mail.Type:ShownKind}).PageHtml(),new UTF8Encoding(false));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file){UseShellExecute=true})?.Dispose();
            Status.Text="Opened with a made-up customer. Your browser shows it in the light or dark mode of Windows.";
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception){Status.Text="The preview couldn’t be opened in a browser.";}
    }

    // ---- Sending ----

    string? MailNeeds()=>mail.Mail.Way switch{
        ByMailbox=>mailbox is GraphMailer || OpenMailer!=null && mailbox!=null?null:"Sign in to the mailbox first",
        ByServer=>SmtpMailer.Issue(mail.Mail)??(mail.Mail.User!="" && mailPassword is not {Length:>0}?"Enter the password":null),
        _=>null};

    void DrawMailSend(StackPanel body)
    {
        void Use(MailSettings next)
        {
            if(next.Way!=mail.Mail.Way || next.Name!=mail.Mail.Name){ForgetMailbox();mail.Test="";}
            mail.Mail=next;
            Emails.Keep(next);
        }
        // A new setup starts empty. The app registration of the organization is the same one.
        void Way(string way)=>Use(mail.Mail.Name==""?mail.Mail with{Way=way}:new(way,mail.Mail.Tenant,mail.Mail.Client));
        bool Chosen(string way)=>mail.Mail.Name=="" && mail.Mail.Way==way;
        if(Emails.Setups.Count>0)
        {
            Heading(body,"Your saved setups",0);
            var own=CardGrid(body,2);
            foreach(var setup in Emails.Setups)Choice(own,setup.Way==ByServer?"\uE774":"\uE715",setup.Name,setup.Summary,mail.Mail.Name==setup.Name,()=>Use(setup));
            Heading(body,"Other ways",14);
        }
        var grid=CardGrid(body,2);
        Choice(grid,"\uE8C8","Copy it","Paste the designed email into any mail program.",Chosen(ByCopy),()=>Way(ByCopy));
        Choice(grid,"\uE8A7","Open your mail app","Starts a new email in the mail app of this computer.",Chosen(ByApp),()=>Way(ByApp));
        Choice(grid,"\uE715","Microsoft 365 mailbox","Sends one personal email to each customer.",Chosen(ByMailbox),()=>Way(ByMailbox));
        Choice(grid,"\uE774","Another mail server","The same, with a user name and password (SMTP).",Chosen(ByServer),()=>Way(ByServer));
        if(mail.Mail.Way is ByCopy or ByApp)DrawByHand(body,mail.Mail.Way==ByApp);
        else if(mail.Mail.Way==ByMailbox)DrawMailbox(body);
        else DrawServer(body);
        if(!Sends)return;
        DrawSaveSetup(body);
        if(MailNeeds()==null)
        {
            Heading(body,"Try it first");
            var test=new DockPanel();
            var send=Action(test,"Send a test",()=>_=SendTest());
            send.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(send,Dock.Right);
            if(mail.Test=="")mail.Test=mailbox is GraphMailer box?box.Account:mail.Mail.From;
            test.Children.Add(Input("Address for the test",mail.Test,text=>mail.Test=text));
            body.Children.Add(test);
            Words(body,"The test says what your first customer gets. Look at it on a phone too.",top:5).FontSize=13;
        }
        if(mail.Readers.Length>1)
        {
            int minutes=(int)Math.Ceiling(mail.Readers.Length*MailRun.Pause.TotalMinutes);
            Tip(body,$"This takes about {(minutes==1?"a minute":$"{minutes:N0} minutes")}. The app waits between emails, because mail servers block senders who are too fast. Keep the app open.");
        }
    }

    void DrawSaveSetup(StackPanel body)
    {
        var saved=Emails.Setup(mail.Mail.Name);
        Heading(body,saved==null?"Use this setup again later?":"This setup");
        var row=new DockPanel();
        if(saved!=null)
        {
            var remove=Action(row,"Delete…",()=>{
                if(!Ask("Delete this setup?",$"“{saved.Name}” is removed from this computer. Nothing changes in your mailbox or tenant.","Delete"))return;
                Emails.RemoveSetup(saved.Name);
                mail.Mail=mail.Mail with{Name=""};
                Emails.Keep(mail.Mail);
                DrawScreen();
            });
            remove.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(remove,Dock.Right);
        }
        var name=new TextBox{Text=saved?.Name??mail.Mail.Sender,MaxLength=60,VerticalAlignment=VerticalAlignment.Center};
        AutomationProperties.SetName(name,"Name of this setup");
        var save=Action(row,saved==null?"Save setup":"Save changes",()=>SaveSetup(name.Text.Trim()));
        save.Margin=new Thickness(8,0,0,0);
        DockPanel.SetDock(save,Dock.Right);
        row.Children.Add(name);
        body.Children.Add(row);
        Words(body,Emails.Issue??(saved==null?"Give it a name, such as Support mailbox. It is saved on this computer, without your password or sign-in.":"Saved on this computer, without your password or sign-in. Change the name or the settings, then save."),top:5).FontSize=13;
    }

    // Why these settings can't be saved yet.
    static string? SetupIssue(MailSettings m)=>m.Way==ByServer?SmtpMailer.Issue(m):!IsTenant(m.Tenant)?"Enter your organization’s domain, such as contoso.com, or its tenant ID":
        !Guid.TryParse(m.Client,out var client) || client==Guid.Empty?"Enter the application (client) ID, or create the app registration first":m.SendAs!="" && !SmtpMailer.IsAddress(m.SendAs)?"Check the address to send as":null;

    internal void SaveSetup(string name)
    {
        if(name==""){Status.Text="Give this setup a name first.";return;}
        if(SetupIssue(mail.Mail) is {} issue){Status.Text=issue+".";return;}
        bool same=mail.Mail.Name.Equals(name,StringComparison.OrdinalIgnoreCase);
        if(!same && Emails.Setup(name)!=null && !Ask("Replace this setup?",$"You already have a setup named “{name}”.","Replace"))return;
        // A new name on a saved setup renames it.
        string before=mail.Mail.Name;
        var next=mail.Mail with{Name=name};
        if(!Emails.KeepSetup(next)){Status.Text="The setup couldn’t be saved. Check the space and permissions on this computer.";return;}
        if(before!="" && !same)Emails.RemoveSetup(before);
        mail.Mail=next;
        Status.Text=$"“{name}” saved.";
        DrawScreen();
    }

    // One email for a whole group can't have names in it.
    EmailReader Everyone(string type)=>Groups().First(g=>g.Key.Equals(type,StringComparison.OrdinalIgnoreCase)).ToArray() is [var only]?only:new("","",type);

    void DrawByHand(StackPanel body,bool app)
    {
        var kinds=Groups().ToArray();
        foreach(var kind in kinds)
        {
            string[] addresses=kind.Select(r=>r.Email).ToArray();
            Heading(body,kinds.Length>1?$"{KindName(kind.Key)}   ·   {addresses.Length:N0}":app?"Your mail app":"Copy",kind==kinds[0]?14:12);
            var actions=Actions(body,0);
            if(app)
            {
                var open=Action(actions,"Copy and open mail app",()=>OpenInApp(kind.Key,addresses),false);
                AutomationProperties.SetName(open,"Copy and open mail app: "+KindName(kind.Key));
            }
            else
            {
                AutomationProperties.SetName(Action(actions,"Copy email",()=>CopyEmail(kind.Key),false),"Copy email: "+KindName(kind.Key));
                AutomationProperties.SetName(Action(actions,"Copy subject",()=>CopyText(Written(kind.Key).Subject,"Subject copied.")),"Copy subject: "+KindName(kind.Key));
            }
            AutomationProperties.SetName(Action(actions,addresses.Length==1?"Copy address":$"Copy {addresses.Length:N0} addresses",()=>CopyText(string.Join("; ",addresses),addresses.Length==1?"Address copied.":"Addresses copied. Paste them into Bcc, so nobody sees the others.")),"Copy addresses: "+KindName(kind.Key));
        }
        body.Children.Add(new Border{Height=10});
        if(app)Numbered(body,null,"A new email opens with the address and subject filled in.","Click in the message and press **Ctrl+V**. The designed email appears.","Read it once more, then send it.");
        else Words(body,"It pastes with its colors into Outlook, Gmail and most other mail programs. A plain text editor gets plain text.");
        if(kinds.Any(k=>k.Count()>1))Tip(body,(kinds.Length>1?"One email goes to everyone in a group":"One email goes to everyone")+", so it starts with “Hello,” without a name. Put the addresses in Bcc. To greet each person by name, send from a mailbox.");
        if(mail.Look.Logo!="")Tip(body,"A pasted email shows your organization’s name without the logo. Emails sent from a mailbox include the logo.");
    }

    CustomerEmail Written(string type)=>CustomerEmail.Compose(mail.Template,mail.Look,Everyone(type));

    void CopyEmail(string type,string done="Email copied. Paste it into a new message.")
    {
        var email=Written(type);
        var data=new DataObject();
        data.SetData(DataFormats.Html,CustomerEmail.ForClipboard(email.Html("")));
        data.SetData(DataFormats.UnicodeText,email.Text());
        try{Clipboard.SetDataObject(data,true);mail.Copied=type;Status.Text=done;}
        catch(System.Runtime.InteropServices.ExternalException){Status.Text="Clipboard unavailable. Try copying again.";}
    }

    // Windows cuts off long links, so a long list of people has to be pasted.
    internal static Uri MailLink(string[] addresses,string subject,out bool all)
    {
        string about="subject="+Uri.EscapeDataString(subject);
        string link=addresses.Length==1?$"mailto:{Uri.EscapeDataString(addresses[0]).Replace("%40","@")}?{about}":$"mailto:?bcc={string.Join(",",addresses.Select(a=>Uri.EscapeDataString(a).Replace("%40","@")))}&{about}";
        all=link.Length<=1900;
        return new(all?link:"mailto:?"+about);
    }

    void OpenInApp(string type,string[] addresses)
    {
        CopyEmail(type,"");
        if(mail.Copied!=type)return;
        var link=MailLink(addresses,Written(type).Subject,out bool all);
        Status.Text=!OpenMailApp(link)?"No mail app opened. Choose one in Windows under Default apps, or use Copy it.":
            all?"Press Ctrl+V in the new email.":"Press Ctrl+V in the new email. There are too many people for a link, so copy the addresses into Bcc.";
    }

    // ---- Microsoft 365 ----

    internal const string MailAppName="EEID Tools - Customer emails";

    void DrawMailbox(StackPanel body)
    {
        void Set(Func<MailSettings,MailSettings> change)=>mail.Mail=change(mail.Mail);
        Heading(body,"Your mailbox",14);
        if(mailbox is {} open)
        {
            var box=FileSummary("Sends from "+open.Sender,open is GraphMailer {} own && own.Account!=open.Sender?"Signed in as "+own.Account:"Signed in until you close the app","\uE715");
            body.Children.Add(box);
            Action(Actions(body,8),"Use another mailbox",()=>{ForgetMailbox();mail.Test="";mail.Mail=mail.Mail with{Account=""};DrawScreen();});
            return;
        }
        var saved=Emails.Setup(mail.Mail.Name);
        void Fields(StackPanel body){
        Row(body,"Organization’s domain or tenant ID","Such as contoso.com",Input("Organization’s domain or tenant ID",mail.Mail.Tenant,text=>Set(m=>m with{Tenant=text})));
        Row(body,"Application (client) ID","From that app registration",Input("Application (client) ID",mail.Mail.Client,text=>Set(m=>m with{Client=text})));
        Row(body,"Send as another address","Can be left blank. You need Send As or Send on behalf rights for it",Input("Send as another address",mail.Mail.SendAs,text=>Set(m=>m with{SendAs=text})));
        }
        if(saved!=null)
        {
            // Everything is known, so only the sign-in is left.
            Words(body,saved.Account==""?"Sign in to send from this mailbox.":$"Sign in as {saved.Account} to send from this mailbox.");
            Action(Actions(body,4),"Sign in to the mailbox",()=>_=SignInToMailbox(),false);
            Fold(body,"mail.change","Settings",saved.Tenant,Fields);
            return;
        }
        Words(body,"This is a mailbox of your own organization, not of the customer tenant. Your organization’s tenant needs a small app registration for it, once.");
        Fields(body);
        var actions=Actions(body,4);
        Action(actions,"Sign in to the mailbox",()=>_=SignInToMailbox(),false);
        Fold(body,"mail.setup","No app registration yet? Create it once","",inside=>{
            Words(inside,"Someone who can create app registrations in your organization does this. The script shows every change first and asks you to confirm.");
            Numbered(inside,null,$"Creates **{MailAppName}**, for your organization only and without a secret.","Lets it ask for **Mail.Send** and **Mail.Send.Shared**. It can only send as the person who signs in, or for a mailbox that person may send from.","Gives the IDs back to this page.");
            Action(Actions(inside,2),"Create it with PowerShell",()=>_=CreateMailApp());
            Words(inside,"By hand: register an app for this directory only, add http://localhost under Mobile and desktop applications, and add the two delegated Microsoft Graph permissions.",top:6).FontSize=13;
        });
    }

    static bool IsTenant(string text)=>Guid.TryParse(text,out var id)?id!=Guid.Empty:Uri.CheckHostName(text)==UriHostNameType.Dns && text.Contains('.');

    internal async Task SignInToMailbox()
    {
        if(running!=null)return;
        var settings=mail.Mail;
        if(SetupIssue(settings) is {} issue){Status.Text=issue+".";return;}
        var client=Guid.Parse(settings.Client);
        Emails.Keep(settings);
        await Busy("Waiting for the mailbox sign-in…",async ct=>{
            ForgetMailbox();
            Browse("Sign in to your mailbox","Use an account of your own organization. The first time, Microsoft asks to approve sending mail.");
            try
            {
                mailbox=OpenMailer!=null?await OpenMailer(settings,ct):await GraphMailer.Connect(settings.Tenant,client,settings.SendAs,ct,settings.Account);
                // Next time the browser goes straight to this account.
                if(mailbox is GraphMailer own)settings=settings with{Account=own.Account};
                mail.Mail=settings;
                if(Emails.Setup(settings.Name) is {} saved)Emails.KeepSetup(saved with{Account=settings.Account});else Emails.Keep(settings);
                Status.Text="Ready to send from "+mailbox.Sender+".";
            }
            catch(Microsoft.Identity.Client.MsalException error)
            {
                Status.Text=error.ErrorCode=="authentication_canceled"?"The sign-in was closed.":error.Message.Contains("AADSTS65001") || error.Message.Contains("AADSTS90094")?"An administrator of your organization must approve Mail.Send for this app first.":
                    "The mailbox sign-in didn’t work. Check the organization, the client ID and the http://localhost address of the app.";
            }
        },"Finish it in your browser. Use an account of your own organization.",stopped:"The mailbox sign-in was stopped.");
        DrawScreen();
    }

    // The public sign-in page of a tenant says which ID a domain belongs to.
    static async Task<Guid?> TenantOf(string text,CancellationToken ct)
    {
        if(Guid.TryParse(text,out var id))return id;
        using var http=new HttpClient{Timeout=TimeSpan.FromSeconds(20)};
        using var answer=await http.GetAsync($"https://login.microsoftonline.com/{text}/v2.0/.well-known/openid-configuration",ct);
        if(!answer.IsSuccessStatusCode)return null;
        string issuer=JsonDocument.Parse(await answer.Content.ReadAsStringAsync(ct)).RootElement.GetProperty("issuer").GetString()??"";
        return Regex.Match(issuer,"[0-9a-f-]{36}") is {Success:true} found && Guid.TryParse(found.Value,out id)?id:null;
    }

    async Task CreateMailApp()
    {
        if(running!=null)return;
        if(!IsTenant(mail.Mail.Tenant)){Status.Text="Enter your organization’s domain or tenant ID first.";return;}
        await Busy("Setting up in PowerShell…",async ct=>{
            try
            {
                if(await TenantOf(mail.Mail.Tenant,ct) is not {} tenant){Status.Text="No Microsoft 365 organization uses this domain. Check it, or enter the tenant ID.";return;}
                string file=Path.Combine(Scripts.Ensure(null),$"EEID-MailApp-{Guid.NewGuid().ToString("N")[..8]}.ps1");
                await File.WriteAllTextAsync(file,MailAppScript(),new UTF8Encoding(false),ct);
                var made=await RegistrationResult.Run(tenant,pipe=>PowerShellHost.Start(file,"-TenantId",tenant.ToString(),"-Guided","-ResultPipe",pipe),ct);
                if(made==null){Status.Text="PowerShell closed before the app was ready. You can run it again.";return;}
                mail.Mail=mail.Mail with{Tenant=tenant.ToString(),Client=made.Client.ToString()};
                Emails.Keep(mail.Mail);
                Status.Text="The app registration is ready. Sign in to the mailbox next.";
            }
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(System.ComponentModel.Win32Exception){Status.Text=PowerShellHost.Help;}
            catch(Exception ex) when(ex is HttpRequestException or JsonException or KeyNotFoundException){Status.Text="Microsoft couldn’t be reached to look up this domain. Enter the tenant ID instead.";}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="The script couldn’t be saved. Check the folder permissions.";}
        },"Finish the steps in the PowerShell window. The IDs come back here by themselves.",stopped:"Stopped waiting. If PowerShell created the app, enter its client ID here.");
        DrawScreen();
    }

    internal static string MailAppScript()
    {
        using var source=typeof(MainWindow).Assembly.GetManifestResourceStream("MailApp.ps1.template")!;
        return new StreamReader(source).ReadToEnd().Replace("__APP_NAME__",MailAppName);
    }

    // ---- Another mail server ----

    void DrawServer(StackPanel body)
    {
        void Set(Func<MailSettings,MailSettings> change){mail.Mail=change(mail.Mail);Emails.Keep(mail.Mail);}
        // The test needs every answer, so it shows as soon as they are complete.
        void Ready(FrameworkElement box){bool before=MailNeeds()==null;box.LostKeyboardFocus+=(_,_)=>{if(guide?.Current.Name=="Send" && before!=(MailNeeds()==null))DrawScreen();};}
        void Ask(Panel into,string name,string detail,string value,Func<MailSettings,string,MailSettings> set){var box=Input(name,value,text=>Set(m=>set(m,text)));Ready(box);Row(into,name,detail,box);}
        void Fields(StackPanel into)
        {
            Ask(into,"Server","Such as smtp.example.com",mail.Mail.Server,(m,text)=>m with{Server=text});
            Ask(into,"Port","Usually 587. The connection is always encrypted",mail.Mail.Port==0?"":mail.Mail.Port.ToString(),(m,text)=>m with{Port=int.TryParse(text,out int port)?port:0});
            Ask(into,"User name","Often your full email address",mail.Mail.User,(m,text)=>m with{User=text});
            Ask(into,"Send from","The address your customers see",mail.Mail.From,(m,text)=>m with{From=text});
            Ask(into,"Shown name","Can be left blank. Then it is your organization’s name",mail.Mail.FromName,(m,text)=>m with{FromName=text});
        }
        Heading(body,"Your mail server",14);
        var saved=Emails.Setup(mail.Mail.Name);
        if(saved==null)Fields(body);
        var secret=new PasswordBox{Padding=new Thickness(9,6,9,6),BorderBrush=Frozen("#B6C9D6"),Foreground=Ink};
        if(mailPassword is {Length:>0})secret.ToolTip="A password is already filled in. Type to replace it.";
        AutomationProperties.SetName(secret,"Password");
        secret.PasswordChanged+=(_,_)=>{mailPassword=secret.SecurePassword;mailPassword.MakeReadOnly();CheckScreen();};
        Ready(secret);
        Row(body,"Password",mailPassword is {Length:>0}?"Filled in. Kept until you close the app, never saved":"Kept until you close the app, never saved",secret);
        if(saved!=null)Fold(body,"mail.change","Settings",saved.Server,Fields);
        Tip(body,"Many providers need an app password here. For Microsoft 365, use the mailbox option, because Microsoft is turning off passwords for this.",mail.Mail.Server.EndsWith("office365.com",StringComparison.OrdinalIgnoreCase));
    }

    async Task<IMailer> Mailer(CancellationToken ct)=>mail.Mail.Way==ByMailbox?mailbox!:mailbox=OpenMailer!=null?await OpenMailer(mail.Mail,ct):Replace(new SmtpMailer(mail.Mail,mailPassword));
    IMailer Replace(IMailer next){mailbox?.Dispose();return next;}

    internal async Task SendTest()
    {
        if(running!=null || MailNeeds()!=null)return;
        string to=mail.Test;
        if(!SmtpMailer.IsAddress(to)){Status.Text="Check the address for the test.";return;}
        await Busy("Sending a test…",async ct=>{
            try
            {
                var mailer=await Mailer(ct);
                var email=CustomerEmail.Compose(mail.Template,mail.Look,Example(ShownKind));
                await mailer.Send(to,"",email with{Subject="Test: "+email.Subject},ct);
                Status.Text=$"The test is on its way to {to}.";
            }
            catch(MailError error){Status.Text=error.Message;if(error.Stop && mail.Mail.Way==ByMailbox && error.Message.Contains("Sign in again"))ForgetMailbox();}
        });
        DrawScreen();
    }

    internal async Task SendEmails(bool again=false)
    {
        if(running!=null || MailNeeds()!=null || CustomerEmail.Issue(mail.Template,mail.Look)!=null)return;
        var plan=mail;
        if(!again)
        {
            // Someone who got this email already stays marked as sent.
            var before=plan.Rows.ToDictionary(r=>r.Reader.Email,StringComparer.OrdinalIgnoreCase);
            plan.Rows=[..plan.Readers.Select(r=>before.GetValueOrDefault(r.Email)??new MailRow(r))];
        }
        var open=plan.Rows.Where(r=>r.Status is MailRow.Waiting or MailRow.Failed).ToArray();
        if(open.Length==0){Status.Text="Everyone already got an email, or may have. See the list.";ShowScreen(guide!.Included.Single(s=>s.Name=="Sent"));return;}
        string from=plan.Mail.Way==ByMailbox?mailbox!.Sender:plan.Mail.From;
        if(!Ask($"Send {Count(open.Length)}?",$"From: {from}\nTo: {(open.Length==1?open[0].Reader.Email:$"{open.Length:N0} customers{(plan.ByGroup==true?$" from “{plan.GroupName}”":"")}, each with their own email")}\nSubject: {CustomerEmail.Compose(plan.Template,plan.Look,open[0].Reader).Subject}\n\nAn email can’t be taken back once it is sent.",$"Send {Count(open.Length)}"))return;
        string outcome="";
        await Busy("Sending emails…",async ct=>{
            try
            {
                var mailer=await Mailer(ct);
                await MailRun.Run(mailer,plan.Rows,reader=>CustomerEmail.Compose(plan.Template,plan.Look,reader),
                    (_,done)=>Count("Sending emails",done,open.Length),ct,MailPause);
            }
            catch(MailError error){outcome=error.Message;}
        },"You can stop at any time. Emails that were already sent stay sent.",stopped:"Stopped. The rest wasn’t sent.");
        if(mail!=plan || guide==null)return;
        if(outcome!="")Status.Text=outcome;
        else if(!Status.Text.StartsWith("Stopped"))Status.Text=$"{Count(Tally(MailRow.Sent))} sent.";
        ShowScreen(guide.Included.FirstOrDefault(s=>s.Name=="Sent")??guide.Current);
    }

    void DrawMailSent(StackPanel body)
    {
        int sent=Tally(MailRow.Sent),failed=Tally(MailRow.Failed),unsure=Tally(MailRow.Unknown),left=Tally(MailRow.Waiting);
        var chips=new WrapPanel{Margin=new Thickness(0,0,0,12)};
        void Chip(int count,string text,Tone tone){if(count==0)return;var chip=Chips.Make($"{count:N0} {text}",tone);chip.Margin=new Thickness(0,0,8,0);chips.Children.Add(chip);}
        Chip(sent,"sent",Tone.Good);Chip(failed,"failed",Tone.Bad);Chip(unsure,"unsure",Tone.Warn);Chip(left,"not sent",Tone.Plain);
        body.Children.Add(chips);
        if(sent==mail.Rows.Length)Words(body,"The mail server took every email. A wrong address comes back to your mailbox as a message that it couldn’t be delivered.");
        foreach(var row in mail.Rows.Where(r=>r.Status is MailRow.Failed or MailRow.Unknown).OrderBy(r=>r.Status).Take(40))
            Line(body,row.Reader.Email,row.Detail,Chips.Make(row.Status==MailRow.Failed?"Failed":"Unsure",row.Status==MailRow.Failed?Tone.Bad:Tone.Warn));
        if(failed+unsure>40)Words(body,$"and {failed+unsure-40:N0} more. Save the results to see them all.",top:6).FontSize=13;
        if(unsure>0)Tip(body,"The app never repeats an email that may have arrived. Look in Sent items, then write to these people yourself if it isn’t there.",true);
        var actions=Actions(body,12);
        if(failed+left>0)Action(actions,failed+left==1?"Send the missing one…":$"Send the missing {failed+left:N0}…",()=>_=SendEmails(true),false);
        Action(actions,"Save results…",()=>{
            var picker=new SaveFileDialog{Filter="CSV|*.csv",FileName=$"emails-{DateTime.Now:yyyyMMdd-HHmm}.csv"};
            if(picker.ShowDialog(this)!=true)return;
            try{File.WriteAllText(picker.FileName,MailResults(mail.Rows),new UTF8Encoding(true));Status.Text="Results saved.";}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Status.Text="Cannot write the file. Check the folder permissions.";}
        });
    }

    internal static string MailResults(IEnumerable<MailRow> rows)=>"Email,Status,Detail\r\n"+string.Concat(rows.Select(r=>$"{DirectoryReport.Cell(r.Reader.Email)},{r.Status},{DirectoryReport.Cell(r.Detail)}\r\n"));
}
