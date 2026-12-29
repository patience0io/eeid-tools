using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Eeid;

// What apps look at to know who someone is.
internal enum PersonKey { None, Email, OwnId, ObjectId, Unsure }

internal sealed record NamedItem(string Id,string Name);
internal sealed record SavedField(string Name,string Type);
// The roles of an app by ID, with the value that means the same in every tenant.
internal sealed record SavedApp(string Client,string Name,Dictionary<string,string> Roles);
internal sealed record SavedIdentity(string Type,string Issuer,string Value);
internal sealed record SavedRole(string App,string Role);
internal sealed record SavedPerson(string Id,bool Enabled,string Created,Dictionary<string,JsonElement> Profile,Dictionary<string,JsonElement> Custom,
    SavedIdentity[] Identities,string[] Groups,SavedRole[] Roles,string[] Mfa)
{
    internal string Name=>Profile.TryGetValue("displayName",out var name)?name.ToString():Email;
    // The address someone signs in with, or their contact address.
    internal string Email=>Identities.FirstOrDefault(i=>i.Type=="emailAddress")?.Value??Identities.FirstOrDefault(i=>i.Type=="federated" && i.Issuer.Equals("mail",StringComparison.OrdinalIgnoreCase))?.Value??
        (Profile.TryGetValue("mail",out var mail)?mail.ToString():"");
    internal string Username=>Identities.FirstOrDefault(i=>i.Type=="userName")?.Value??"";
    internal string Account=>Email!=""?Email:Username!=""?Username:Id;
    internal string Key(PersonKey key,string field)=>key switch{PersonKey.OwnId=>Custom.TryGetValue(field,out var own)?own.ToString().Trim():"",PersonKey.ObjectId=>Id,_=>Email.Trim()};
    // A password is part of the account only with a local sign-in. It is never in the file.
    internal bool Password=>Identities.Any(i=>i.Type is "emailAddress" or "userName");
}

// Customers with how they sign in and what they belong to. It only exists encrypted on disk.
internal sealed record PeopleFile(Guid TenantId,string TenantName,string Domain,DateTimeOffset Captured,PersonKey Key,string KeyField,SavedField[] Fields,NamedItem[] Groups,SavedApp[] Apps,SavedPerson[] People)
{
    internal const string Extension=".eeidpeople";
    internal const int Shortest=12;
    const int Rounds=600_000,Salt=16,Nonce=12,Tag=16;
    static readonly byte[] Mark="EEIDPPL1"u8.ToArray();
    static int Header=>Mark.Length+4+Salt+Nonce;

    // Only the groups, apps and attributes that these people use.
    internal PeopleFile Trim()
    {
        var groups=People.SelectMany(p=>p.Groups).ToHashSet();
        var apps=People.SelectMany(p=>p.Roles).Select(r=>r.App).ToHashSet();
        var fields=People.SelectMany(p=>p.Custom.Keys).ToHashSet();
        return this with{Groups=[..Groups.Where(g=>groups.Contains(g.Id))],Apps=[..Apps.Where(a=>apps.Contains(a.Client))],Fields=[..Fields.Where(f=>fields.Contains(f.Name))]};
    }

    // Who has no value, or shares it, by the value that apps look at.
    internal (SavedPerson[] Blank,SavedPerson[] Double) Check()
    {
        var blank=People.Where(p=>p.Key(Key,KeyField)=="").ToArray();
        return (blank,[..People.Except(blank).GroupBy(p=>p.Key(Key,KeyField),StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1).SelectMany(g=>g)]);
    }

    static byte[] Secret(string passphrase,byte[] salt,int rounds)
    {
        var text=Encoding.UTF8.GetBytes(passphrase.Normalize(NormalizationForm.FormC));
        try{return Rfc2898DeriveBytes.Pbkdf2(text,salt,rounds,HashAlgorithmName.SHA256,32);}
        finally{CryptographicOperations.ZeroMemory(text);}
    }

    // AES-256-GCM. A changed byte anywhere means it doesn't open.
    internal byte[] Seal(string passphrase)
    {
        if(passphrase.Length<Shortest)throw new InvalidDataException($"Use a passphrase of at least {Shortest} characters.");
        using var packed=new MemoryStream();
        using(var zip=new GZipStream(packed,CompressionLevel.Optimal,true))JsonSerializer.Serialize(zip,this);
        byte[] plain=packed.ToArray(),head=new byte[Header],result=new byte[Header+Tag+plain.Length];
        Mark.CopyTo(head,0);
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(Mark.Length),Rounds);
        RandomNumberGenerator.Fill(head.AsSpan(Mark.Length+4));
        var key=Secret(passphrase,head[(Mark.Length+4)..(Mark.Length+4+Salt)],Rounds);
        try
        {
            using var cipher=new AesGcm(key,Tag);
            cipher.Encrypt(head.AsSpan(^Nonce),plain,result.AsSpan(Header+Tag),result.AsSpan(Header,Tag),head);
        }
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(plain);CryptographicOperations.ZeroMemory(packed.GetBuffer());}
        head.CopyTo(result,0);
        return result;
    }

    internal static bool Is(string path)
    {
        try
        {
            using var file=File.OpenRead(path);
            var start=new byte[Mark.Length];
            return file.ReadAtLeast(start,start.Length,false)==start.Length && start.SequenceEqual(Mark);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }

    internal static PeopleFile Open(byte[] data,string passphrase)
    {
        if(data.Length<=Header+Tag || !data.AsSpan(0,Mark.Length).SequenceEqual(Mark))throw new InvalidDataException("This isn’t a file with customers from this app.");
        int rounds=BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(Mark.Length));
        if(rounds is <100_000 or >10_000_000)throw new InvalidDataException("This file was changed or damaged.");
        var key=Secret(passphrase,data[(Mark.Length+4)..(Mark.Length+4+Salt)],rounds);
        var plain=new byte[data.Length-Header-Tag];
        try
        {
            using var cipher=new AesGcm(key,Tag);
            try{cipher.Decrypt(data.AsSpan(Header-Nonce,Nonce),data.AsSpan(Header+Tag),data.AsSpan(Header,Tag),plain,data.AsSpan(0,Header));}
            catch(AuthenticationTagMismatchException){throw new InvalidDataException("The passphrase isn’t right, or the file was changed.");}
            using var zip=new GZipStream(new MemoryStream(plain),CompressionMode.Decompress);
            var file=JsonSerializer.Deserialize<PeopleFile>(zip);
            if(file==null || file.TenantId==Guid.Empty || file.People==null || file.Groups==null || file.Apps==null || file.Fields==null || file.People.Any(p=>p?.Identities==null || p.Profile==null || p.Custom==null || p.Groups==null || p.Roles==null || !Guid.TryParse(p.Id,out _)))
                throw new InvalidDataException("This file isn’t complete.");
            return file;
        }
        catch(JsonException){throw new InvalidDataException("This file isn’t complete.");}
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(plain);}
    }
}

internal enum PersonState { Same, Update, BringBack, Create, Check, Done, Failed, Unsure }
[Flags]
internal enum PeopleParts { None=0, Profile=1, Groups=2, Roles=4, SignIn=8, All=15 }

// What an import will do for one person.
internal sealed record PersonRow(SavedPerson Saved,PersonState State,string Note,Guid Id=default)
{
    public string Person=>Saved.Name;
    public string Account=>Saved.Account;
    public string Outcome=>Note;
    public string Tone=>State switch{PersonState.Done or PersonState.Create or PersonState.BringBack or PersonState.Update=>"Good",PersonState.Check or PersonState.Failed or PersonState.Unsure=>"Warn",_=>"Plain"};
    internal Dictionary<string,object> Changes {get;init;}=[];
    internal string[] AddGroups {get;init;}=[];
    // The enterprise app and the role in the connected tenant.
    internal (string Service,string Role)[] AddRoles {get;init;}=[];
    internal bool Writable=>State is PersonState.Update or PersonState.BringBack or PersonState.Create;
}

internal sealed record PeopleChoice(PeopleParts Parts=PeopleParts.All,string Group="",bool Off=false,bool Create=true);

// The connected tenant next to a file. Services has the enterprise app of each client ID. SetAside has deleted accounts that a conversion replaced.
internal sealed record PeopleNow(PeopleFile File,Dictionary<string,Guid> Taken,Dictionary<string,string> Services,HashSet<string> Deleted,string Store="",HashSet<string>? SetAside=null);

internal sealed record PeoplePlan(PersonRow[] Rows,string[] Missing)
{
    // Changing a phone number later needs a privileged role, so those only go to new accounts.
    static bool Updatable(string field)=>UpdateField.Standard.ContainsKey(field);

    internal static PeoplePlan Build(PeopleFile file,PeopleNow now,PeopleChoice choice)
    {
        bool same=file.TenantId==now.File.TenantId;
        var missing=new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        // Everything else in the file is found by name, because IDs differ per tenant.
        var groups=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var usedGroups=file.People.SelectMany(p=>p.Groups).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var usedApps=file.People.SelectMany(p=>p.Roles).Select(x=>x.App).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var group in file.Groups.Where(g=>usedGroups.Contains(g.Id)))
        {
            var hits=same && now.File.Groups.Any(g=>g.Id==group.Id)?[now.File.Groups.First(g=>g.Id==group.Id)]:now.File.Groups.Where(g=>g.Name.Equals(group.Name,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(hits.Length==1)groups[group.Id]=hits[0].Id;
            else if(choice.Parts.HasFlag(PeopleParts.Groups))missing.Add(hits.Length==0?"Group "+group.Name:$"Group {group.Name}, because {hits.Length} have this name");
        }
        var apps=new Dictionary<string,SavedApp>(StringComparer.OrdinalIgnoreCase);
        foreach(var app in file.Apps.Where(a=>usedApps.Contains(a.Client)))
        {
            var hits=now.File.Apps.Where(a=>same && a.Client==app.Client).ToArray();
            if(hits.Length==0)hits=now.File.Apps.Where(a=>a.Name.Equals(app.Name,StringComparison.OrdinalIgnoreCase)).ToArray();
            if(hits.Length==1 && now.Services.ContainsKey(hits[0].Client))apps[app.Client]=hits[0];
            else if(choice.Parts.HasFlag(PeopleParts.Roles))missing.Add("App "+app.Name);
        }
        var fields=now.File.Fields.ToDictionary(f=>f.Name,f=>f,StringComparer.OrdinalIgnoreCase);
        foreach(var field in file.Fields)
            if((!fields.TryGetValue(field.Name,out var there) || !there.Type.Equals(field.Type,StringComparison.OrdinalIgnoreCase)) && choice.Parts.HasFlag(PeopleParts.Profile) && file.People.Any(p=>p.Custom.ContainsKey(field.Name))){missing.Add("Custom attribute "+field.Name);fields.Remove(field.Name);}

        var key=file.Key;
        // An object ID says nothing in another tenant.
        if(!same && key==PersonKey.ObjectId)key=PersonKey.Unsure;
        var byId=now.File.People.ToDictionary(p=>p.Id,StringComparer.OrdinalIgnoreCase);
        var byKey=now.File.People.Where(p=>p.Key(key,file.KeyField)!="").ToLookup(p=>p.Key(key,file.KeyField),StringComparer.OrdinalIgnoreCase);
        var doubles=file.Check().Double.Select(p=>p.Id).ToHashSet();
        var contacts=file.People.Select(p=>p.Profile.GetValueOrDefault("mail").ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<PersonRow> rows=[];
        foreach(var person in file.People)
        {
            if(choice.Group!="" && !person.Groups.Contains(choice.Group))continue;
            string value=person.Key(key,file.KeyField);
            PersonRow Check(string why)=>new(person,PersonState.Check,why);
            string[] joins=choice.Parts.HasFlag(PeopleParts.Groups)?[..person.Groups.Where(groups.ContainsKey).Select(g=>groups[g]).Distinct()]:[];
            List<(string Service,string Role)> roles=[];
            if(choice.Parts.HasFlag(PeopleParts.Roles))
                foreach(var role in person.Roles)
                {
                    if(!apps.TryGetValue(role.App,out var app))continue;
                    string meaning=file.Apps.First(a=>a.Client==role.App).Roles.GetValueOrDefault(role.Role,"");
                    string there=Guid.TryParse(role.Role,out var none) && none==Guid.Empty?role.Role:app.Roles.ContainsKey(role.Role)?role.Role:app.Roles.FirstOrDefault(r=>meaning!="" && r.Value==meaning).Key??"";
                    if(there=="")missing.Add($"Role {(meaning==""?role.Role:meaning)} of {app.Name}");
                    else roles.Add((now.Services[app.Client],there));
                }

            SavedPerson? found=null;
            if(same && byId.TryGetValue(person.Id,out var known))found=known;
            // A deleted account is brought back first. Matching on the address would hide it.
            else if(value!="" && !(same && now.Deleted.Contains(person.Id)))
            {
                if(doubles.Contains(person.Id)){rows.Add(Check($"More than one person in the file has {value}"));continue;}
                var hits=byKey[value].ToArray();
                if(hits.Length>1){rows.Add(Check($"More than one person here has {value}"));continue;}
                found=hits.FirstOrDefault();
            }
            if(found!=null)
            {
                var changes=new Dictionary<string,object>();
                int left=0;
                if(choice.Parts.HasFlag(PeopleParts.Profile))
                {
                    foreach(var (name,wanted) in person.Profile)
                    {
                        if(found.Profile.TryGetValue(name,out var current) && current.ToString()==wanted.ToString())continue;
                        if(Updatable(name))changes[name]=wanted;else if(name!="mail")left++;
                    }
                    foreach(var (name,wanted) in person.Custom)
                        if(fields.TryGetValue(name,out var field) && !(found.Custom.TryGetValue(name,out var current) && current.ToString()==wanted.ToString()))changes["custom:"+field.Name]=wanted;
                }
                if(choice.Parts.HasFlag(PeopleParts.SignIn) && found.Enabled!=person.Enabled)changes["accountEnabled"]=person.Enabled;
                string[] add=[..joins.Except(found.Groups,StringComparer.OrdinalIgnoreCase)];
                (string,string)[] give=[..roles.Where(r=>!found.Roles.Any(f=>now.Services.GetValueOrDefault(f.App)==r.Service && f.Role.Equals(r.Role,StringComparison.OrdinalIgnoreCase)))];
                string[] said=[changes.Count(c=>c.Key!="accountEnabled") is >0 and var some?(some==1?"1 detail":some+" details"):"",add.Length>0?(add.Length==1?"1 group":add.Length+" groups"):"",give.Length>0?(give.Length==1?"1 app role":give.Length+" app roles"):"",
                    changes.ContainsKey("accountEnabled")?"sign-in "+(person.Enabled?"on":"off"):""];
                string what=string.Join(", ",said.Where(s=>s!=""));
                string phone=left>0?"Phone or language differs. Change it on the person’s page":"";
                rows.Add(what==""?new(person,PersonState.Same,phone==""?"Already the same":phone,Guid.Parse(found.Id)):
                    new(person,PersonState.Update,"Will be updated: "+what,Guid.Parse(found.Id)){Changes=changes,AddGroups=add,AddRoles=give});
                continue;
            }
            // Account Portal may be about to restore it, so an import stays away from it.
            if(same && now.SetAside?.Contains(person.Id)==true){rows.Add(Check("Was replaced and then deleted. A conversion may be under way. See Restore deleted users"));continue;}
            // The same address can belong to someone who isn't in this list, such as an administrator.
            var addresses=person.Identities.Select(i=>i.Value).Append(person.Email).Where(v=>v!="").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var other=addresses.FirstOrDefault(now.Taken.ContainsKey);
            if(same && now.Deleted.Contains(person.Id))
            {
                rows.Add(other!=null?Check($"Was deleted, but {other} is used by another account now"):new(person,PersonState.BringBack,"Will be brought back with the same object ID",Guid.Parse(person.Id)));
                continue;
            }
            if(other!=null){rows.Add(Check($"{other} is used by another account here"));continue;}
            if(!choice.Create){rows.Add(new(person,PersonState.Same,"Isn’t here, and is left out"));continue;}
            if(value==""){rows.Add(Check("Has no "+(key==PersonKey.OwnId?file.KeyField:"email address")+", so nobody can tell who this is"));continue;}
            var details=new Dictionary<string,object>();
            foreach(var (name,wanted) in person.Profile)details[name]=wanted;
            // A password customer can lack a contact email in the file. Someone else in it can have the address, and two accounts can't.
            if(!details.ContainsKey("mail") && person.Email!="" && !contacts.Contains(person.Email) && !Graph.IsReplaced(Guid.Parse(person.Id),person.Identities.Select(i=>(i.Type,i.Value))))details["mail"]=person.Email;
            foreach(var (name,wanted) in person.Custom)if(fields.TryGetValue(name,out var field))details["custom:"+field.Name]=wanted;
            if(!person.Identities.Any(i=>i.Type is "emailAddress" or "userName" or "federated")){rows.Add(Check("Has no way to sign in"));continue;}
            rows.Add(new(person,PersonState.Create,"Will be created"+(person.Password?", sets a new password":""))
                {Changes=details,AddGroups=joins,AddRoles=[..roles]});
        }
        return new([..rows],[..missing]);
    }

    // The permissions for exactly these people.
    internal static string[] Scopes(IEnumerable<PersonRow> rows)
    {
        List<string> scopes=[];
        foreach(var row in rows)
        {
            if(row.State==PersonState.BringBack)scopes.Add("User.DeleteRestore.All");
            if(row.State==PersonState.Create)scopes.Add("User.Create");
            if(row.State==PersonState.Update && row.Changes.Keys.Any(k=>k!="accountEnabled"))scopes.Add("User.ReadUpdate.All");
            if(row.State==PersonState.Update && row.Changes.ContainsKey("accountEnabled"))scopes.Add(SignInSwitch.Permission);
            if(row.AddGroups.Length>0)scopes.Add("GroupMember.ReadWrite.All");
            if(row.AddRoles.Length>0)scopes.Add("AppRoleAssignment.ReadWrite.All");
        }
        return [..scopes.Distinct()];
    }
}

// Which accounts an import made, so they can be found again, listed for apps, or taken away. It holds object IDs and nothing else.
internal sealed class PeopleJournal
{
    internal sealed record Entry(string Tenant,string Old,string New,string State);
    readonly object gate=new();
    internal string Path {get;}
    internal PeopleJournal(string path)
    {
        Path=path;
        using var _=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
    }
    internal void Add(Guid tenant,string old,Guid now,string state)
    {
        lock(gate)
        {
            using var file=new FileStream(Path,FileMode.Append,FileAccess.Write,FileShare.Read);
            file.Write(JsonSerializer.SerializeToUtf8Bytes(new Entry(tenant.ToString(),old,now.ToString(),state)));
            file.Write("\n"u8);
            file.Flush(true);
        }
    }
    internal static Entry[] Read(string path)
    {
        const string Other="This isn’t a journal from an import of customers.";
        if(new FileInfo(path).Length>64_000_000)throw new InvalidDataException(Other);
        List<Entry> entries=[];
        foreach(var line in File.ReadLines(path))
        {
            // A crash can cut off the last line.
            try{if(JsonSerializer.Deserialize<Entry>(line) is {Tenant:not null,New:not null,Old:not null,State:not null} entry && Guid.TryParse(entry.Tenant,out _) && Guid.TryParse(entry.New,out _))entries.Add(entry);}
            catch(JsonException){}
        }
        return entries.Count>0 && entries.Select(e=>e.Tenant).Distinct().Count()==1?[..entries]:throw new InvalidDataException(Other);
    }
}
