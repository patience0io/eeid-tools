using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Eeid;

// The words of an email. Parts in { } are filled in for each customer.
internal sealed record EmailTemplate(string Name,string Subject,string Title,string Message,bool Steps=true,string Button="Open {app}",string NoteTitle="",string Note="",string Link="")
{
    [JsonIgnore] internal string About {get;init;}="";
    [JsonIgnore] internal string Icon {get;init;}="\uE715";
    [JsonIgnore] internal bool Example=>Examples.Any(e=>e.Name.Equals(Name,StringComparison.OrdinalIgnoreCase));

    bool Has(string name)=>string.Join("\n",Subject,Title,Message,Button,NoteTitle,Note).Contains("{"+name+"}");
    // What the email mentions, and so what has to be known about the app. A button without a link of its own opens the app.
    [JsonIgnore] internal bool NeedsApp=>Steps || Has("app");
    [JsonIgnore] internal bool NeedsAddress=>Steps || Has("address") || Button!="" && Link=="";

    // Nothing but a greeting. Everything else is up to the writer.
    internal static readonly EmailTemplate Blank=new("Your own email","","","Hello {name},\n\n",Steps:false,Button:"");

    internal static readonly EmailTemplate[] Examples=[
        new("Welcome","Your {app} account is ready","Welcome to {app}","Hello {name},\n\n{company} created an account for you. The first sign-in takes about a minute.",
            NoteTitle:"Didn’t expect this email?",Note:"You can ignore it. Nothing happens until you sign in."){About="A friendly first email with the steps to sign in.",Icon="\uE76E"},
        new("New way to sign in","The way you sign in to {app} has changed","A new way to sign in","Hello {name},\n\nWe changed how you sign in to {app}. Your account and everything in it stay the same. This is what you do from now on:",
            NoteTitle:"Not sure this is real?",Note:"Don’t use the button. Go to {app} the way you always do, or ask us."){About="What to do after you change how people sign in.",Icon="\uE8AB"},
        new("Announcement","News from {company}","Here’s what’s new","Hello {name},\n\n[Say what is new in a sentence or two.]\n\nQuestions? Just reply to this email.",Steps:false,Button:"")
            {About="Something new or different in your service.",Icon="\uE789"},
        new("Planned maintenance","{app} won’t be available for a short time","Planned maintenance","Hello {name},\n\nWe’re doing planned work on {app}. You can’t sign in on [day, time and time zone].\n\nYou don’t have to do anything. Your account stays as it is.",Steps:false,Button:"")
            {About="When your app is down, and for how long.",Icon="\uE90F"}];
}

// How emails from one tenant look, and what they are about.
internal sealed record EmailLook(string Company="",string App="",string Address="",string Support="",string Color=EmailLook.Fluent,string Logo="",int LogoWidth=0,int LogoHeight=0)
{
    internal const string Fluent="#0F6CBD";
    [JsonIgnore] internal string Host=>Short(Address);
    internal static string Short(string address)=>Uri.TryCreate(address,UriKind.Absolute,out var uri)?(uri.Host+(uri.IsDefaultPort?"":":"+uri.Port)+uri.AbsolutePath.TrimEnd('/')):address;

    // Microsoft's own blue has exact companions. Any other color gets readable ones made from it.
    internal Dictionary<string,string> Colors()=>Color.Equals(Fluent,StringComparison.OrdinalIgnoreCase)?new()
        {["accent"]="#0F6CBD",["accentLight"]="#479EF5",["link"]="#115EA3",["tint"]="#EBF3FC",["tintBorder"]="#B4D6FA",["darkLink"]="#62ABF5",["darkTint"]="#0A2E4A",["darkTintBorder"]="#0F548C"}:new()
        {["accent"]=Color,["accentLight"]=Shade.Mix(Color,"#FFFFFF",.35),["link"]=Shade.AtMost(Color,.12),["tint"]=Shade.Mix(Color,"#FFFFFF",.92),["tintBorder"]=Shade.Mix(Color,"#FFFFFF",.7),
         ["darkLink"]=Shade.At(Color,.38,.85),["darkTint"]=Shade.At(Color,.025,.6),["darkTintBorder"]=Shade.At(Color,.085,.7)};

    internal static string? AddressIssue(string text)=>text==""?"Enter the address of your app":IsWeb(text)?null:"The app’s address starts with https://";
    internal static bool IsWeb(string text)=>Uri.TryCreate(text,UriKind.Absolute,out var uri) && uri.Scheme=="https" && uri.UserInfo=="" && uri.Host.Contains('.') && !text.Any(char.IsWhiteSpace);
}

// One person who gets an email.
internal sealed record EmailReader(string Email,string Name,string Type)
{
    // Directories often hold an address or "unknown" where a name should be.
    internal string Greeting=>Name.Contains('@') || Name.Trim().Equals("unknown",StringComparison.OrdinalIgnoreCase)?"":Name.Trim();
    internal static readonly EmailReader Sample=new("alex@example.org","Alex Rivera","Password");
}

// What an email is made of. The email and the preview in the app are both drawn from these.
internal abstract record EmailPart
{
    internal sealed record Text(string Words):EmailPart;
    internal sealed record Steps(string[] Lines):EmailPart;
    internal sealed record Button(string Label,string Link):EmailPart;
    internal sealed record Notice(string Title,string Words):EmailPart;
}

internal sealed record CustomerEmail(string Subject,string Title,EmailPart[] Parts,EmailLook Look)
{
    static readonly string Source=ReadSource();
    static readonly Dictionary<string,string> Blocks=Regex.Matches(Source,@"<!-- block: (\w+) -->\s*([\s\S]*?)\s*<!-- end -->").ToDictionary(m=>m.Groups[1].Value,m=>m.Groups[2].Value);
    static readonly string Page=Source[..Source.IndexOf("<!-- block:",StringComparison.Ordinal)].TrimEnd();
    internal const string LogoId="logo";

    static string ReadSource()
    {
        using var file=typeof(CustomerEmail).Assembly.GetManifestResourceStream("Mail.Customer.html")!;
        return new StreamReader(file).ReadToEnd().Replace("\r\n","\n");
    }

    // ---- Filling in ----

    internal static readonly string[] Names=["name","email","app","address","company","support"];

    static string Fill(string text,EmailLook look,EmailReader reader)
    {
        // "Hello {name}," reads "Hello," for someone without a name.
        if(reader.Greeting=="")text=Regex.Replace(text,@"\s?\{name\}","");
        return Regex.Replace(text,@"\{(\w+)\}",m=>m.Groups[1].Value switch{
            "name"=>reader.Greeting,"email"=>reader.Email==""?"this email address":reader.Email,"app"=>look.App,"address"=>look.Host,"company"=>look.Company,"support"=>look.Support,_=>m.Value}).Trim();
    }

    // Why this email can't be sent yet. Nobody should get a message with a gap in it.
    internal static string? Issue(EmailTemplate t,EmailLook look)
    {
        string all=string.Join("\n",t.Subject,t.Title,t.Message,t.Button,t.NoteTitle,t.Note);
        if(t.Subject.Trim()=="")return "Enter a subject";
        if(t.Subject.Contains('\n') || t.Subject.Length>200)return "Make the subject shorter";
        if(Regex.Matches(all,@"\{([^{}\n]*)\}").Select(m=>m.Groups[1].Value).FirstOrDefault(n=>!Names.Contains(n)) is {} odd)return $"The app can’t fill in {{{odd}}}";
        if(Regex.Match(all,@"\[[^\[\]\n]{2,60}\]") is {Success:true} gap)return $"Fill in {gap.Value}";
        // A greeting alone isn't a message.
        if(!t.Steps && Regex.Replace(t.Message,@"\A[^\n]*\{name\}[^\n]{0,3}(?=\n|\z)","").Trim()=="")return "Write your message";
        if(look.App=="" && t.NeedsApp)return "Enter the name of your app";
        if(t.NeedsAddress && EmailLook.AddressIssue(look.Address) is {} wrong)return wrong;
        if(t.Button!="" && t.Button.Trim()=="")return "Enter the text of the button";
        if(t.Button!="" && t.Link!="" && !EmailLook.IsWeb(t.Link))return "The button’s link starts with https://";
        if(look.Company=="")return "Enter your organization’s name";
        if(look.Support=="" && all.Contains("{support}"))return "Enter who can help";
        if((t.NoteTitle=="")!=(t.Note==""))return "Give the note a title and a text, or leave both empty";
        return null;
    }

    // The first sign-in for each kind of account.
    internal static string[] FirstSteps(EmailLook look,EmailReader reader)
    {
        string who=reader.Email==""?"Enter the email address that this message was sent to.":$"Enter your email address: {reader.Email}";
        string open=look.App==""?"Open the app.":$"Open {look.App}.";
        return reader.Type.ToLowerInvariant() switch{
            "emailotp"=>[open,who,"Type the code that you get by email. You get a new code each time, so there is no password to remember."],
            "federated"=>[open,reader.Email==""?"Enter your work email address.":$"Enter your work email address: {reader.Email}","Sign in with the account you already use at work."],
            "other"=>[open,"Choose the account you signed up with, such as Google.","Sign in with it as you always do."],
            _=>[open,who,"Choose “Forgot password” and type the code that you get by email.","Choose a password. From then on, you sign in with it."]};
    }

    internal static CustomerEmail Compose(EmailTemplate t,EmailLook look,EmailReader reader)
    {
        string Said(string text)=>Fill(text.Replace("\r\n","\n"),look,reader);
        List<EmailPart> parts=[..Regex.Split(Said(t.Message),@"\n\s*\n").Where(p=>p.Trim()!="").Select(p=>new EmailPart.Text(p.Trim()))];
        if(t.Steps)parts.Add(new EmailPart.Steps(FirstSteps(look,reader)));
        if(t.Button!="")parts.Add(new EmailPart.Button(Said(t.Button),t.Link==""?look.Address:t.Link.Trim()));
        if(t.NoteTitle!="")parts.Add(new EmailPart.Notice(Said(t.NoteTitle),Said(t.Note)));
        return new(Said(t.Subject),Said(t.Title),[..parts],look);
    }

    internal string Footer=>$"This email is from {Look.Company}."+(Look.Support==""?"":" Need help? "+Look.Support);

    // ---- Writing ----

    // A web address in the text becomes a link. The punctuation after it doesn't belong to it.
    internal static IEnumerable<(string Text,bool Link)> Pieces(string words)
    {
        int at=0;
        foreach(Match found in Regex.Matches(words,@"https://[^\s<>""]*[^\s<>"".,;:!?)’”]"))
        {
            if(!EmailLook.IsWeb(found.Value))continue;
            if(found.Index>at)yield return (words[at..found.Index],false);
            yield return (found.Value,true);
            at=found.Index+found.Length;
        }
        if(at<words.Length)yield return (words[at..],false);
    }

    internal string Text()
    {
        var text=new StringBuilder(Title);
        if(Title!="")text.Append("\n\n");
        foreach(var part in Parts)text.Append(part switch{
            EmailPart.Text p=>p.Words,
            EmailPart.Steps p=>string.Join("\n",p.Lines.Select((l,i)=>$"{i+1}. {l}")),
            EmailPart.Button p=>$"{p.Label}: {p.Link}",
            EmailPart.Notice p=>$"{p.Title}\n{p.Words}",_=>""}).Append("\n\n");
        return text.Append("--\n").Append(Footer).ToString();
    }

    // Everything is escaped here. "finished" holds HTML that was made by this method itself.
    static string Put(string html,Dictionary<string,string> values,Dictionary<string,string>? finished=null)=>
        Regex.Replace(html,@"\{\{(\w+)\}\}",m=>finished?.GetValueOrDefault(m.Groups[1].Value)??Escape(values[m.Groups[1].Value]));
    static string Escape(string text)=>WebUtility.HtmlEncode(text).Replace("\n","<br>");

    // logo is where the picture is: cid: in a sent email, data: in a preview. Empty shows the name instead.
    internal string Html(string logo)
    {
        var colors=Look.Colors();
        string Block(string name,Dictionary<string,string> values,Dictionary<string,string>? finished=null)
        {
            foreach(var (key,value) in colors)values.TryAdd(key,value);
            return Put(Blocks[name],values,finished);
        }
        string Contact(string text)=>
            Regex.IsMatch(text,@"^[^\s@:?<>""]+@[^\s@:?<>""]+$")?Block("link",new(){["href"]="mailto:"+text,["label"]=text}):
            Uri.TryCreate(text,UriKind.Absolute,out var uri) && uri.Scheme=="https"?Block("link",new(){["href"]=text,["label"]=text["https://".Length..].TrimEnd('/')}):Escape(text);
        string content=string.Join("\n",Parts.Select(part=>part switch{
            EmailPart.Text p=>Block("text",[],new(){["text"]=string.Concat(Pieces(p.Words).Select(piece=>piece.Link?Block("link",new(){["href"]=piece.Text,["label"]=piece.Text}):Escape(piece.Text)))}),
            EmailPart.Steps p=>Block("steps",[],new(){["rows"]=string.Join("\n",p.Lines.Select((l,i)=>Block("step",new(){["number"]=(i+1).ToString(),["text"]=l})))}),
            EmailPart.Button p=>Block("button",new(){["href"]=p.Link,["label"]=p.Label,["address"]=EmailLook.Short(p.Link)}),
            EmailPart.Notice p=>Block("notice",new(){["heading"]=p.Title,["text"]=p.Words}),_=>""}));
        string brand=logo==""?Block("name",new(){["company"]=Look.Company}):
            Block("logo",new(){["src"]=logo,["width"]=Look.LogoWidth.ToString(),["height"]=Look.LogoHeight.ToString(),["company"]=Look.Company})+Block("name",new(){["company"]=Look.Company});
        string footer=Escape($"This email is from {Look.Company}.")+(Look.Support==""?"":"<br>Need help? "+Contact(Look.Support));
        var values=new Dictionary<string,string>(colors){["subject"]=Subject,["preview"]=Parts.OfType<EmailPart.Text>().Select(p=>p.Words).ElementAtOrDefault(1)??(Title==""?Subject:Title)};
        return Put(Page,values,new(){["brand"]=brand,["title"]=Title==""?"":Block("title",new(){["text"]=Title}),["content"]=content,["footer"]=footer});
    }

    internal string PageHtml()=>Html(Look.Logo==""?"":"data:image/png;base64,"+Look.Logo);

    // The format other programs expect for a formatted paste. Positions count UTF-8 bytes.
    internal static string ForClipboard(string html)
    {
        const string start="<!--StartFragment-->",end="<!--EndFragment-->";
        const string head="Version:0.9\r\nStartHTML:{0:0000000000}\r\nEndHTML:{1:0000000000}\r\nStartFragment:{2:0000000000}\r\nEndFragment:{3:0000000000}\r\n";
        int body=html.IndexOf('>',html.IndexOf("<body",StringComparison.Ordinal))+1,close=html.LastIndexOf("</body>",StringComparison.Ordinal);
        string page=html[..body]+start+html[body..close]+end+html[close..];
        int first=string.Format(head,0,0,0,0).Length;
        int At(int index)=>first+Encoding.UTF8.GetByteCount(page.AsSpan(0,index));
        return string.Format(head,first,At(page.Length),At(page.IndexOf(start,StringComparison.Ordinal)+start.Length),At(page.IndexOf(end,StringComparison.Ordinal)))+page;
    }
}
