using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Eeid;

// Customer emails: what they say, where they are kept and how they leave. Nothing here reaches a real mail server.
sealed class EmailChecks:HttpMessageHandler
{
    static readonly EmailLook Look=new("Contoso <b>& Co","Shop","https://shop.example.org/start","help@example.org");
    static readonly EmailTemplate Welcome=EmailTemplate.Examples[0];
    const string Pixel="iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    readonly Queue<Func<HttpResponseMessage>> answers=[];
    readonly List<(string Url,string? Token,JsonDocument Body)> sent=[];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        sent.Add((request.RequestUri!.AbsoluteUri,request.Headers.Authorization?.Parameter,JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct))));
        return answers.Count>0?answers.Dequeue()():new(HttpStatusCode.Accepted);
    }

    static double Contrast(string a,string b){double x=Shade.Lum(a),y=Shade.Lum(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}

    internal static async Task Run(Action<bool,string> check)
    {
        // What it says
        check(EmailTemplate.Examples.Select(e=>e.Name).SequenceEqual(["Welcome","New way to sign in","Announcement","Planned maintenance"]) && EmailTemplate.Examples.Where(e=>e.Steps).Select(e=>e.Name).SequenceEqual(["Welcome","New way to sign in"]),"Only the emails about signing in have the steps");
        foreach(var example in EmailTemplate.Examples)
            foreach(var type in new[]{"Password","EmailOTP","Federated","Other"})
            {
                var email=CustomerEmail.Compose(example,Look,new EmailReader("alex@example.org","Alex Rivera",type));
                string html=email.Html(""),text=email.Text();
                var issue=CustomerEmail.Issue(example,Look);
                check((example.Steps?issue==null:issue!.StartsWith("Fill in [")) && !Regex.IsMatch(html+text,@"\{\{|\{(name|app|email|company|support|address)\}") && html.Contains("Alex Rivera") &&
                    text.Contains("https://shop.example.org/start")==example.Steps && html.Contains("href=\"https://shop.example.org/start\"")==example.Steps,
                    $"The example {example.Name} is complete for {type}, apart from what only the writer knows");
            }
        // An email of your own needs nothing but words
        var bare=new EmailLook("Contoso");
        var own=EmailTemplate.Blank with{Subject="Hi",Message="Hello {name},\n\nWe moved."};
        check(CustomerEmail.Issue(EmailTemplate.Blank with{Subject="Hi"},bare)=="Write your message" && CustomerEmail.Issue(EmailTemplate.Blank,bare)=="Enter a subject" && CustomerEmail.Issue(own,bare)==null && !own.NeedsApp && !own.NeedsAddress,"An email of your own needs a subject, a message and nothing about an app");
        var written=CustomerEmail.Compose(own,bare,EmailReader.Sample);
        check(written.Parts.All(p=>p is EmailPart.Text) && !written.Html("").Contains("<h1") && !written.Html("").Contains("{{") && written.Text().StartsWith("Hello Alex Rivera,"),"Without a title, the email starts with its first line");
        foreach(var (change,need) in new[]{(own with{Message="Try {app}"},"Enter the name of your app"),(own with{Steps=true},"Enter the name of your app"),(own with{Button="Read more"},"Enter the address of your app"),(own with{Button="Read more",Link="http://example.org"},"The button’s link starts with https://"),
            (own with{Button="Read more",Link=" "},"The button’s link starts with https://"),(own with{Button=" ",Link="https://example.org/"},"Enter the text of the button")})
            check(CustomerEmail.Issue(change,bare)==need,"Only what an email uses is asked for: "+need);
        var linked=CustomerEmail.Compose(own with{Button="Read more",Link="https://example.org/news",Message="See https://example.org/a?b=1&c=2. Or (https://example.org/d)."},bare,EmailReader.Sample);
        check(CustomerEmail.Issue(own with{Button="Read more",Link="https://example.org/news"},bare)==null && linked.Html("").Contains("href=\"https://example.org/news\"") && linked.Text().Contains("Read more: https://example.org/news") &&
            linked.Html("").Contains("href=\"https://example.org/a?b=1&amp;c=2\"") && linked.Html("").Contains("href=\"https://example.org/d\""),"A button can open any page, and web addresses in the text are links");
        var plain=CustomerEmail.Compose(Welcome,Look,new("sam@example.org","","EmailOTP"));
        check(plain.Parts[0] is EmailPart.Text{Words:"Hello,"} && CustomerEmail.Compose(Welcome,Look,new("sam@example.org","unknown","EmailOTP")).Parts[0] is EmailPart.Text{Words:"Hello,"},"Someone without a name isn’t greeted as unknown");
        check(plain.Html("").Contains("Contoso &lt;b&gt;&amp; Co") && !plain.Html("").Contains("Contoso <b>"),"Every value in the HTML is escaped");
        var bad=CustomerEmail.Compose(Welcome with{Message="<script>alert(1)</script> {name}"},Look,new("x@example.org","<img src=x>","Password")).PageHtml();
        check(!bad.Contains("<script") && !bad.Contains("<img") && !bad.Contains("http://") ,"A name or message can’t add HTML, and nothing is loaded from the web");
        check(plain.Parts.OfType<EmailPart.Steps>().Single().Lines[^1].Contains("no password") && CustomerEmail.FirstSteps(Look,new("","","Password"))[1].Contains("that this message was sent to"),"The steps follow the kind of account");
        foreach(var (change,look,need) in new[]{
            (Welcome with{Message="Open [your app’s address]"},Look,"Fill in [your app’s address]"),(Welcome with{Title="{nmae}"},Look,"The app can’t fill in {nmae}"),
            (Welcome,Look with{Address="http://shop.example.org"},"The app’s address starts with https://"),(Welcome,Look with{Address=""},"Enter the address of your app"),(Welcome with{Message="Ask {support}"},Look with{Support=""},"Enter who can help"),
            (Welcome with{Note=""},Look,"Give the note a title and a text, or leave both empty"),(Welcome with{Subject=" "},Look,"Enter a subject")})
            check(CustomerEmail.Issue(change,look)==need,"An email with a gap can’t be sent: "+need);

        // How it looks
        foreach(var color in new[]{EmailLook.Fluent,"#126C69","#FFD400","#101010","#FFFFFF","#BC4B09","#5C2E91","#00FF88"})
        {
            var c=(Look with{Color=color}).Colors();
            check(Contrast(c["link"],"#FFFFFF")>=4.5 && Contrast(c["link"],c["tint"])>=4.5 && Contrast("#242424",c["tint"])>=4.5 && Contrast(c["darkLink"],"#292929")>=4.5 && Contrast(c["darkLink"],c["darkTint"])>=4.5 && Contrast("#FFFFFF",c["darkTint"])>=4.5,
                "Text stays readable in light and dark with "+color);
        }
        var pictured=CustomerEmail.Compose(Welcome,Look with{Logo=Pixel,LogoWidth=40,LogoHeight=20},EmailReader.Sample);
        check(pictured.Html("cid:logo").Contains("src=\"cid:logo\" width=\"40\"") && pictured.PageHtml().Contains("data:image/png;base64,"+Pixel) && !plain.PageHtml().Contains("<img"),"A logo travels inside the email");

        // Open this file to see the real HTML in a browser.
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"Email.html"),CustomerEmail.Compose(Welcome,Look with{Company="Contoso",Color="#126C69"},EmailReader.Sample).PageHtml());
        var group=CustomerEmail.Compose(Welcome,Look,new("","","Password"));
        check(group.Text().Contains("that this message was sent to") && group.Text().Contains("Hello,\n"),"One email for many people has no gaps");

        // Copying it
        string clip=CustomerEmail.ForClipboard(plain.Html(""));
        byte[] bytes=Encoding.UTF8.GetBytes(clip);
        int At(string name)=>int.Parse(Regex.Match(clip,name+@":(\d+)").Groups[1].Value);
        check(Encoding.UTF8.GetString(bytes[At("StartHTML")..At("EndHTML")]).StartsWith("<!doctype html>") && At("EndHTML")==bytes.Length && Encoding.UTF8.GetString(bytes[At("StartFragment")..At("EndFragment")]) is {} part &&
            part.TrimStart().StartsWith("<div") && part.TrimEnd().EndsWith("</table>") && clip.Contains("Didn’t"),"A formatted copy says exactly where the email starts and ends");
        var one=MainWindow.MailLink(["a+b@example.org"],"Your “Shop” account & more",out bool all);
        check(all && one.AbsoluteUri.StartsWith("mailto:a%2Bb@example.org?subject=") && !one.Query.Contains('&') && MainWindow.MailLink(["a@example.org","b@example.org"],"Hi",out _).AbsoluteUri=="mailto:?bcc=a@example.org,b@example.org&subject=Hi" &&
            MainWindow.MailLink([..Enumerable.Range(0,200).Select(i=>$"person{i}@example.org")],"Hi",out all).AbsoluteUri=="mailto:?subject=Hi" && !all,"A mail app gets the people in Bcc, and a long list is left out whole");
        var people=MainWindow.ReadPeople("a@example.org\r\n\r\nBo Lee <bo@example.org>;\n\"Chen, Lee\" <lee@example.org>\nd@example.org, Dana R\nA@example.org\nx@example.org; y@example.org","EmailOTP");
        check(string.Join("|",people.Select(p=>p.Email+"="+p.Name))=="a@example.org=|bo@example.org=Bo Lee|lee@example.org=Chen, Lee|d@example.org=Dana R|x@example.org=|y@example.org=" && people.All(p=>p.Type=="EmailOTP"),"Typed people keep their names, and nobody is listed twice");

        // What is kept
        var folder=Directory.CreateTempSubdirectory("eeid-mail-");
        string path=Path.Combine(folder.FullName,"emails.json");
        var tenant=Guid.NewGuid();
        var store=new EmailStore(path);
        check(store.Keep(Welcome with{Name="Ours"}) && store.Keep((Welcome with{Name="ours",Subject="Second"})) && store.Keep(tenant,Look) && store.Keep(new MailSettings(MainWindow.ByServer,Server:"smtp.example.org",User:"me")),"Emails are saved");
        var again=new EmailStore(path);
        check(JsonSerializer.Deserialize<EmailTemplate>("{\"Name\":\"Old\",\"Subject\":\"S\",\"Title\":\"T\",\"Message\":\"M\",\"Steps\":true,\"Button\":\"Open\",\"NoteTitle\":\"\",\"Note\":\"\"}") is {Link:"",Steps:true},"A template saved before links existed still opens the app");
        check(again.Templates.Single() is {Name:"ours",Subject:"Second",Example:false} && again.Look(tenant)==Look && again.Look(Guid.NewGuid())==null && again.Mail.Server=="smtp.example.org" && !File.ReadAllText(path).Contains("assword\":"),"Templates, each tenant’s look and the server come back, without a password");
        MailSettings support=new(MainWindow.ByMailbox,"contoso.com",tenant.ToString(),"team@example.com",Name:"Support",Account:"me@example.com"),relay=new(MainWindow.ByServer,Server:"smtp.example.org",Port:587,User:"me",From:"me@example.org",Name:"Relay");
        check(again.KeepSetup(support) && again.KeepSetup(relay) && again.KeepSetup(support with{Name="SUPPORT",SendAs=""}) && new EmailStore(path) is {Mail.Name:"SUPPORT"} kept && kept.Setups.Select(s=>s.Name).SequenceEqual(["Relay","SUPPORT"]) && kept.Setup("relay")==relay && kept.Setup("support")!.Sender=="me@example.com","Named setups come back, and a name is used once");
        check(again.RemoveSetup("Relay") && !again.RemoveSetup("Relay") && new EmailStore(path).Setups.Single().Name=="SUPPORT" && !File.ReadAllText(path).Contains("assword\":"),"A removed setup is gone, and no password is stored");
        File.WriteAllText(path,"{broken");
        var broken=new EmailStore(path);
        check(broken.Issue!=null && !broken.Keep(Welcome) && File.ReadAllText(path)=="{broken","A damaged file is never overwritten");
        folder.Delete(true);

        await CheckGroup(check);
        await CheckGraph(check,pictured,plain);
        await CheckRun(check);
        await CheckServer(check,pictured);
    }

    static async Task CheckGroup(Action<bool,string> check)
    {
        static object Id(string type,string issuer,string value)=>new{signInType=type,issuer,issuerAssignedId=value};
        static (EmailReader? Reader,string Why) Read(object[] ids,string? mail=null,bool on=true,string name="Kim")=>MailGroup.Read(JsonSerializer.SerializeToElement(new{displayName=name,mail,accountEnabled=on,identities=ids}));
        check(Read([Id("emailAddress","example.org","kim@example.org")]).Reader==new EmailReader("kim@example.org","Kim","Password") && Read([Id("federated","mail","kim@example.org")]).Reader is {Type:"EmailOTP",Email:"kim@example.org"} &&
            Read([Id("userName","example.org","kim")],"kim@example.org").Reader is {Type:"Password"} && Read([Id("federated","https://login.microsoftonline.com/fabrikam/v2.0","x")],"kim@example.org").Reader is {Type:"Federated"} &&
            Read([Id("federated","ExternalAzureAD","x")],"kim@example.org").Reader is {Type:"Federated"} && Read([Id("federated","google.com","1")],"kim@example.org").Reader is {Type:"Other"},"Each kind of account gives its address and the way it signs in");
        check(Read([Id("userName","example.org","kim")]) is (null,"No email address") && Read([Id("emailAddress","example.org","kim@example.org")],on:false) is (null,"Sign-in is turned off") &&
            Read([Id("userPrincipalName","example.org","kim@example.org")],"kim@example.org") is (null,"Not a customer account") && MailGroup.Read(JsonSerializer.SerializeToElement(new{id=Guid.NewGuid()})) is (null,"Couldn’t be read") &&
            Read([Id("emailAddress","example.org","kim@example.org")],name:"unknown").Reader is {Name:""},"Whoever is left out has a reason");
        foreach(bool full in new[]{true,false})
        {
            var (graph,fake)=await PeopleChecks.Connect();
            fake.FullMembers=full;
            foreach(var person in new[]{PeopleChecks.Ben,PeopleChecks.Cleo,PeopleChecks.Root})fake.Join(PeopleChecks.Beta,person);
            fake.Join(PeopleChecks.Beta,PeopleChecks.Portal);
            var group=await graph.ReadMailGroup(PeopleChecks.Beta,_=>{},default);
            check(group is {Name:"Beta testers",People:[{Email:"cleo@example.org",Name:"Cleo Park",Type:"Password"}]} && fake.Writes.Count==0 &&
                group.Left.Select(l=>l.Why).Order(StringComparer.Ordinal).SequenceEqual(["A group inside this group. Choose it separately","Not a customer account","Sign-in is turned off"]),
                full?"A group gives its people, and says who is left out":"People are read by themselves when the member list says too little");
        }
    }

    static async Task<MailError?> Fails(Task task){try{await task;return null;}catch(MailError error){return error;}}
    static HttpResponseMessage Refuse(HttpStatusCode status,string code)=>new(status){Content=new StringContent(JsonSerializer.Serialize(new{error=new{code,message="x"}}))};

    static async Task CheckGraph(Action<bool,string> check,CustomerEmail pictured,CustomerEmail plain)
    {
        var handler=new EmailChecks();
        var mailer=new GraphMailer(new HttpClient(handler),_=>Task.FromResult("secret-token"),"me@example.com","team@example.com");
        await mailer.Send("alex@example.org","Alex",pictured,default);
        var message=handler.sent[0].Body.RootElement.GetProperty("message");
        check(handler.sent[0].Url=="https://graph.microsoft.com/v1.0/me/sendMail" && handler.sent[0].Token=="secret-token" && message.GetProperty("from").GetProperty("emailAddress").GetProperty("address").GetString()=="team@example.com" &&
            message.GetProperty("toRecipients").GetArrayLength()==1 && message.GetProperty("body").GetProperty("content").GetString()!.Contains("cid:logo") && message.GetProperty("attachments")[0].GetProperty("contentId").GetString()=="logo" &&
            message.GetProperty("attachments")[0].GetProperty("isInline").GetBoolean() && mailer.Sender=="team@example.com","A mailbox sends one email to one person, with the logo inside");
        handler.answers.Enqueue(()=>{var wait=Refuse(HttpStatusCode.TooManyRequests,"x");wait.Headers.RetryAfter=new(TimeSpan.Zero);return wait;});
        await mailer.Send("alex@example.org","",plain,default);
        check(handler.sent.Count==3 && !handler.sent[2].Body.RootElement.GetProperty("message").TryGetProperty("attachments",out _),"Only a refused request is repeated");
        foreach(var (status,code,unsure,stop,says) in new[]{(HttpStatusCode.Forbidden,"ErrorSendAsDenied",false,true,"isn’t allowed to send as team@example.com"),(HttpStatusCode.BadRequest,"ErrorInvalidRecipients",false,false,"didn’t accept this address"),
            (HttpStatusCode.NotFound,"MailboxNotEnabledForRESTAPI",false,true,"no Microsoft 365 mailbox"),(HttpStatusCode.BadGateway,"",true,false,"Look in Sent items"),(HttpStatusCode.Forbidden,"ErrorAccessDenied",false,true,"Mail.Send")})
        {
            int before=handler.sent.Count;
            handler.answers.Enqueue(()=>Refuse(status,code));
            var error=await Fails(mailer.Send("alex@example.org","",plain,default));
            check(error is {} e && e.Unsure==unsure && e.Stop==stop && e.Message.Contains(says) && handler.sent.Count==before+1,$"A mailbox error is explained and never repeated: {(int)status} {code}");
        }
        handler.answers.Enqueue(()=>throw new HttpRequestException("lost"));
        check(await Fails(mailer.Send("alex@example.org","",plain,default)) is {Unsure:true},"A lost answer is unsure, not failed");
    }

    sealed class Fake(Func<string,int,Exception?> answer):IMailer
    {
        internal readonly List<string> To=[];
        public string Sender=>"me@example.com";
        public Task Send(string to,string name,CustomerEmail email,CancellationToken ct){To.Add(to);return answer(to,To.Count) is {} error?Task.FromException(error):Task.CompletedTask;}
        public void Dispose(){}
    }

    static async Task CheckRun(Action<bool,string> check)
    {
        MailRow[] rows=[..Enumerable.Range(1,5).Select(i=>new MailRow(new($"p{i}@example.org","","Password")))];
        CustomerEmail Write(EmailReader reader)=>CustomerEmail.Compose(Welcome,Look,reader);
        var fake=new Fake((to,_)=>to.StartsWith("p2")?new MailError("bad address"):to.StartsWith("p3")?new MailError("lost",true):to.StartsWith("p4")?new MailError("limit",stop:true):null);
        int told=0;
        var error=await Fails(MailRun.Run(fake,rows,Write,(_,_)=>told++,default,TimeSpan.Zero));
        check(error is {Stop:true} && told==4 && string.Join(",",rows.Select(r=>r.Status))=="Sent,Failed,Unknown,Failed,Not sent","One bad address doesn’t stop the rest, and a limit does");
        var next=new Fake((_,_)=>null);
        await MailRun.Run(next,rows,Write,(_,_)=>{},default,TimeSpan.Zero);
        check(string.Join(",",next.To)=="p2@example.org,p4@example.org,p5@example.org" && rows[2].Status==MailRow.Unknown,"Trying again leaves out everyone who got the email or may have");
        using var stop=new CancellationTokenSource();
        MailRow[] two=[new(new("a@example.org","","Password")),new(new("b@example.org","","Password"))];
        bool stopped=false;
        try{await MailRun.Run(new Fake((_,_)=>null),two,Write,(_,_)=>stop.Cancel(),stop.Token,TimeSpan.FromSeconds(30));}catch(OperationCanceledException){stopped=true;}
        check(stopped && two[0].Status==MailRow.Sent && two[1].Status==MailRow.Waiting,"Stopping keeps what was sent and leaves the rest");
        check(MainWindow.MailResults([rows[0],new(new("=cmd@example.org","","Password")){Status=MailRow.Failed,Detail="a, b"}]) is {} csv && csv.StartsWith("Email,Status,Detail\r\n\"p1@example.org\",Sent,") && !csv.Contains("\n=cmd") && csv.Contains("\"a, b\""),"Saved results are safe to open in Excel");
    }

    // A tiny mail server on this computer. It only records what it hears.
    static async Task CheckServer(Action<bool,string> check,CustomerEmail email)
    {
        check(SmtpMailer.Issue(new MailSettings(Server:"smtp.example.org",From:"me@example.org"))==null && SmtpMailer.Issue(new MailSettings(Server:"smtp.example.org",Port:465,From:"me@example.org"))!.Contains("587") && SmtpMailer.Issue(new MailSettings(Server:"",From:"me@example.org"))=="Enter the mail server" &&
            SmtpMailer.Issue(new MailSettings(Server:"smtp.example.org",From:"me"))=="Enter the address to send from" && !SmtpMailer.IsAddress("Me <me@example.org>") && !SmtpMailer.IsAddress("a@b\r\nBcc:x@y.z"),"Mail server settings are checked first");
        var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var heard=new StringBuilder();
        var serving=Task.Run(async ()=>{
            using var client=await listener.AcceptTcpClientAsync();
            using var stream=client.GetStream();
            using var reader=new StreamReader(stream,Encoding.ASCII);
            using var writer=new StreamWriter(stream,Encoding.ASCII){NewLine="\r\n",AutoFlush=true};
            await writer.WriteLineAsync("220 test");
            bool data=false;
            while(await reader.ReadLineAsync() is {} line)
            {
                heard.AppendLine(line);
                if(data){if(line=="."){data=false;await writer.WriteLineAsync("250 ok");}continue;}
                if(line.StartsWith("EHLO"))await writer.WriteAsync("250-test\r\n250 AUTH LOGIN\r\n");
                else if(line.StartsWith("AUTH"))await writer.WriteLineAsync(line.Split(' ').Length>2?"334 UGFzc3dvcmQ6":"334 VXNlcm5hbWU6");
                else if(line.StartsWith("RCPT TO:<bad"))await writer.WriteLineAsync("550 5.1.1 unknown");
                else if(line=="DATA"){data=true;await writer.WriteLineAsync("354 go");}
                else if(line=="QUIT"){await writer.WriteLineAsync("221 bye");break;}
                else await writer.WriteLineAsync(Regex.IsMatch(line,"^(MAIL|RCPT|RSET)")?"250 ok":"235 ok");
            }
        });
        var password=new SecureString();
        foreach(char c in "pw")password.AppendChar(c);
        var settings=new MailSettings(MainWindow.ByServer,Server:"127.0.0.1",Port:port,User:"me",From:"me@example.org");
        using(var secure=new SmtpMailer(settings with{Port=1},password))
            check(await Fails(secure.Send("a@example.org","",email,default)) is {Stop:true,Unsure:false},"A mail server that can’t be reached sent nothing");
        using(var mailer=new SmtpMailer(settings,password,encrypted:false))
        {
            await mailer.Send("alex@example.org","Alex Rivera",email,default);
            check(await Fails(mailer.Send("bad@example.org","",email,default)) is {Stop:false,Unsure:false},"A refused address doesn’t stop the run");
        }
        await serving.WaitAsync(TimeSpan.FromSeconds(10));
        listener.Stop();
        string all=heard.ToString();
        check(all.Contains("RCPT TO:<alex@example.org>") && all.Contains("multipart/alternative") && all.Contains("text/plain") && all.Contains("text/html") && all.Contains("Content-ID: <logo>") && Regex.Matches(all,"\nDATA").Count==1 && !all.Contains("Bcc"),"A mail server gets plain text, HTML and the logo in one email");
    }
}
