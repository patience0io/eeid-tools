using System.IO;
using System.Text.Json;

namespace Eeid;

// How emails leave. IDs, addresses and a server name only. Never a password or a token.
internal sealed record MailSettings(string Way="",string Tenant="",string Client="",string SendAs="",string Server="",int Port=587,string User="",string From="",string FromName="",string Name="",string Account="")
{
    // Named setups are the ones someone saved.
    internal string Sender=>Way==MainWindow.ByServer?From:SendAs!=""?SendAs:Account;
    internal string Summary=>Way==MainWindow.ByServer?$"{From}  ·  {Server}":Sender!=""?$"{Sender}  ·  Microsoft 365":$"{Tenant}  ·  Microsoft 365";
}

// Saved email templates, each tenant's look, and how to send. In one file on this computer.
internal sealed class EmailStore
{
    sealed class Saved
    {
        public List<EmailTemplate> Templates {get;set;}=[];
        public Dictionary<Guid,EmailLook> Looks {get;set;}=[];
        // The one used last, saved or not.
        public MailSettings Mail {get;set;}=new();
        public List<MailSettings> Setups {get;set;}=[];
    }

    readonly string path;
    Saved saved;
    // The file is there but can't be read. Saving would lose what is in it.
    internal string? Issue {get;}

    internal EmailStore(string path)
    {
        this.path=path;
        saved=new();
        if(!File.Exists(path))return;
        try
        {
            saved=JsonSerializer.Deserialize<Saved>(File.ReadAllText(path))??new();
            saved.Templates=[..(saved.Templates??[]).Where(t=>t is {Name:{Length:>0},Subject:not null,Title:not null,Message:not null,Button:not null,NoteTitle:not null,Note:not null}).Select(t=>t with{Link=t.Link??""})];
            saved.Looks=(saved.Looks??[]).Where(l=>l.Value!=null).ToDictionary(l=>l.Key,l=>Clean(l.Value));
            saved.Mail??=new();
            saved.Setups=[..(saved.Setups??[]).Where(s=>s is {Name:{Length:>0},Way:MainWindow.ByMailbox or MainWindow.ByServer})];
        }
        catch(Exception ex) when(ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            saved=new();
            Issue="Your saved emails couldn’t be read, so nothing new is saved. Check the file "+path;
        }
    }

    static EmailLook Clean(EmailLook look)=>look with{Company=look.Company??"",App=look.App??"",Address=look.Address??"",Support=look.Support??"",
        Color=IsColor(look.Color)?look.Color:EmailLook.Fluent,Logo=look is {LogoWidth:>0,LogoHeight:>0} && look.Logo!=null?look.Logo:""};
    internal static bool IsColor(string? text)=>text!=null && System.Text.RegularExpressions.Regex.IsMatch(text,"^#[0-9A-Fa-f]{6}$");

    internal IReadOnlyList<EmailTemplate> Templates=>saved.Templates;
    internal MailSettings Mail=>saved.Mail;
    internal EmailLook? Look(Guid tenant)=>saved.Looks.GetValueOrDefault(tenant);

    // One with the same name is replaced.
    internal bool Keep(EmailTemplate template)
    {
        saved.Templates.RemoveAll(t=>t.Name.Equals(template.Name,StringComparison.OrdinalIgnoreCase));
        saved.Templates.Add(template);
        saved.Templates.Sort((a,b)=>string.Compare(a.Name,b.Name,StringComparison.CurrentCultureIgnoreCase));
        return Write();
    }
    internal bool Remove(string name)=>saved.Templates.RemoveAll(t=>t.Name.Equals(name,StringComparison.OrdinalIgnoreCase))>0 && Write();
    internal bool Keep(Guid tenant,EmailLook look){saved.Looks[tenant]=look;return Write();}
    internal bool Keep(MailSettings mail){saved.Mail=mail;return Write();}

    internal IReadOnlyList<MailSettings> Setups=>saved.Setups;
    internal MailSettings? Setup(string name)=>saved.Setups.FirstOrDefault(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase));
    internal bool KeepSetup(MailSettings setup)
    {
        saved.Setups.RemoveAll(s=>s.Name.Equals(setup.Name,StringComparison.OrdinalIgnoreCase));
        saved.Setups.Add(setup);
        saved.Setups.Sort((a,b)=>string.Compare(a.Name,b.Name,StringComparison.CurrentCultureIgnoreCase));
        saved.Mail=setup;
        return Write();
    }
    internal bool RemoveSetup(string name)=>saved.Setups.RemoveAll(s=>s.Name.Equals(name,StringComparison.OrdinalIgnoreCase))>0 && Write();

    internal IReadOnlyDictionary<Guid,EmailLook> Looks=>saved.Looks;

    // Without the file, everything stays as it was.
    internal bool Clear(bool templates=false,bool setups=false,bool looks=false)
    {
        var before=saved;
        saved=new(){Templates=templates?[]:before.Templates,Looks=looks?[]:before.Looks,Mail=setups?new():before.Mail,Setups=setups?[]:before.Setups};
        if(Write())return true;
        saved=before;
        return false;
    }

    bool Write()
    {
        if(Issue!=null)return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string next=path+".new";
            File.WriteAllText(next,JsonSerializer.Serialize(saved,new JsonSerializerOptions{WriteIndented=true}));
            File.Move(next,path,true);
            return true;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return false;}
    }
}
