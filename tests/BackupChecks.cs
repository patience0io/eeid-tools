using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Eeid;

// Deleted things that come back, and customers in an encrypted file.
static class BackupChecks
{
    const string Phrase="correct horse battery";
    static string Id(JsonObject item)=>item["id"]!.ToString();

    internal static SimTenant Shop(string id,string name,string domain)
    {
        var t=new SimTenant(id,name,domain);
        t.Custom.Add(("HumanId","String"));
        t.Custom.Add(("Points","Integer"));
        foreach(var group in new[]{"Gold","Testers"})t.Add(SimTenant.Groups,new(){["displayName"]=group,["securityEnabled"]=true,["mailEnabled"]=false,["groupTypes"]=new JsonArray()});
        var app=t.Add(SimTenant.Apps,new(){["displayName"]="Portal",["appRoles"]=new JsonArray(new JsonObject{["id"]=Guid.NewGuid().ToString(),["value"]="Reader"})});
        t.Add(SimTenant.Services,new(){["appId"]=app["appId"]!.ToString()});
        return t;
    }

    internal static SimTenant Filled()
    {
        var t=Shop("11111111-1111-1111-1111-111111111111","Contoso Development","contosodev.onmicrosoft.com");
        var ada=t.Person("Ada Example","ada@example.org",more:u=>{u["city"]="Utrecht";u["mobilePhone"]="+31 6 0000";u[t.Attribute("HumanId")]="H-1";u[t.Attribute("Points")]=12;});
        var ben=t.Person("Ben Example","ben@example.org","federated",u=>u[t.Attribute("HumanId")]="H-2");
        t.Person("Cas Example","cas@example.org",more:u=>{u["accountEnabled"]=false;u["identities"]!.AsArray().Insert(1,new JsonObject{["signInType"]="userName",["issuer"]=t.Domain,["issuerAssignedId"]="cas"});});
        t.Person("Admin","admin@example.org",admin:true);
        t.Person("Guest","guest@example.org","federated",u=>u["userType"]="Guest");
        string gold=Id(t.One(SimTenant.Groups,"Gold")),service=Id(t.One(SimTenant.Services,"Portal"));
        t.Members(gold).Add(Id(ada));
        t.Members(gold).Add(Id(ben));
        t.Assign(service,Id(ada),t.One(SimTenant.Apps,"Portal")["appRoles"]![0]!["id"]!.ToString());
        return t;
    }

    // What Account Portal does to an account before the new one gets its address.
    internal static void SetAside(SimTenant t,JsonObject person)
    {
        string real=person["mail"]!.ToString(),archived=Id(person)+"@archived.invalid";
        person["identities"]=new JsonArray(new JsonObject{["signInType"]="federated",["issuer"]="mail",["issuerAssignedId"]=archived},
            new JsonObject{["signInType"]="userPrincipalName",["issuer"]=t.Domain,["issuerAssignedId"]=Guid.Parse(Id(person)).ToString("N")+"person@"+t.Domain});
        person["mail"]=archived;
        person["proxyAddresses"]=new JsonArray(archived,real);
        t.Delete(SimTenant.Users,person);
    }

    static readonly PeopleAsk Ask=new(PersonKey.Email);
    static async Task<PeopleNow> Read(SimTenant t,PeopleAsk? ask=null)=>await t.Connect().ReadPeople(ask??Ask,true,(_,_,_)=>{},default);
    static async Task<PersonRow[]> Import(SimTenant t,PeopleFile file,PeopleChoice? choice=null,PeopleJournal? journal=null)
    {
        choice??=new();
        var now=await Read(t,new(file.Key,file.KeyField));
        var plan=PeoplePlan.Build(file,now,choice);
        journal??=new(Path.Combine(Path.GetTempPath(),$"eeid-check-{Guid.NewGuid():N}.jsonl"));
        var graph=t.Connect();
        await graph.PeopleAccess(plan.Rows.Where(r=>r.Writable),default);
        List<PersonRow> done=[];
        foreach(var row in plan.Rows)done.Add(row.Writable?(await graph.ImportPerson(row,choice,t.Store,journal,default)).Item1:row);
        t.Settle();
        return [..done];
    }
    static string List(IEnumerable<PersonRow> rows)=>string.Join("\n",rows.Select(r=>$"  {r.Person} | {r.State} | {r.Note}"));

    public static async Task Run(Action<bool,string> pass)
    {
        void check(bool ok,string message,Func<string>? more=null)=>pass(ok,ok || more==null?message:message+"\n"+more());
        await Deleted(check);
        var dev=Filled();
        var saved=(await Read(dev)).File;
        check(saved.People.Select(p=>p.Name).Order().SequenceEqual(["Ada Example","Ben Example","Cas Example"]),"Administrators and guests stay out of the file",()=>string.Join(", ",saved.People.Select(p=>p.Name)));
        var ada=saved.People.Single(p=>p.Name=="Ada Example");
        check(ada.Custom["HumanId"].ToString()=="H-1" && ada.Custom["Points"].ToString()=="12" && ada.Groups.Length==1 && ada.Roles.Length==1 && ada.Identities.Single().Type=="emailAddress","A person is saved with attributes, groups, app roles and sign-in");
        check((await Read(dev,new(PersonKey.Email,Group:Guid.Parse(Id(dev.One(SimTenant.Groups,"Gold")))))).File.People.Length==2 && (await Read(dev,new(PersonKey.Email,Only:new(["cas"],StringComparer.OrdinalIgnoreCase)))).File.People.Single().Name=="Cas Example","A group or a list can be saved on its own");

        saved=saved.Trim();
        check(saved.Groups.Single().Name=="Gold" && saved.Apps.Length==1 && saved.Fields.Length==2,"The file names only the groups, apps and attributes that people use");

        // The file.
        var sealed1=saved.Seal(Phrase);
        check(!Encoding.UTF8.GetString(sealed1).Contains("example.org") && !sealed1.AsSpan(64).SequenceEqual(saved.Seal(Phrase).AsSpan(64)),"Nothing in the file is readable, and no two files are the same");
        check(PeopleFile.Open(sealed1,Phrase).People.Single(p=>p.Name=="Ada Example").Email=="ada@example.org","The passphrase opens the file");
        bool Refused(byte[] data,string phrase){try{PeopleFile.Open(data,phrase);return false;}catch(InvalidDataException){return true;}}
        check(Refused(sealed1,"another passphrase"),"Another passphrase doesn’t open it");
        check(new[]{3,9,20,30,45,sealed1.Length-1}.All(at=>{var bad=sealed1.ToArray();bad[at]^=1;return Refused(bad,Phrase);}) && Refused(sealed1[..40],Phrase),"A changed or cut file doesn’t open");
        bool weak=false;
        try{saved.Seal("short");}catch(InvalidDataException){weak=true;}
        check(weak,"A short passphrase isn’t accepted");

        // The same tenant.
        dev.Writes.Clear();
        var idle=await Import(dev,saved);
        check(idle.All(r=>r.State==PersonState.Same) && dev.Writes.All(w=>w.EndsWith("$batch")),"Nothing changed means nothing to import",()=>List(idle)+string.Join(", ",dev.Writes));
        dev.One(SimTenant.Users,"Ada Example")["city"]="Changed";
        dev.Members(ada.Groups[0]).Remove(ada.Id);
        dev.Delete(SimTenant.Users,dev.One(SimTenant.Users,"Ben Example"));
        var repaired=await Import(dev,saved);
        check(repaired.Count(r=>r.State==PersonState.Done)==2 && dev.One(SimTenant.Users,"Ada Example")["city"]!.ToString()=="Utrecht" && dev.Members(ada.Groups[0]).Contains(ada.Id) && Id(dev.One(SimTenant.Users,"Ben Example"))==saved.People.Single(p=>p.Name=="Ben Example").Id,"A deleted person comes back with the same ID, and changes are undone",()=>List(repaired));
        check((await Import(dev,saved)).All(r=>r.State==PersonState.Same),"A second import finds nothing left");
        dev.Delete(SimTenant.Users,dev.One(SimTenant.Users,"Ben Example"));
        dev.Person("Someone new","ben@example.org");
        var taken=await Import(dev,saved);
        check(taken.Single(r=>r.Person=="Ben Example").State==PersonState.Check && dev[SimTenant.Users].Count==5,"An address that is taken never makes a second account",()=>List(taken));

        // Someone whose conversion is under way.
        var moving=Filled();
        var before=(await Read(moving)).File;
        SetAside(moving,moving.One(SimTenant.Users,"Ben Example"));
        var waiting=await Import(moving,before);
        check(waiting.Single(r=>r.Person=="Ben Example") is {State:PersonState.Check} held && held.Note.Contains("A conversion may be under way") && moving.Restores.Count==0,"An import stays away from an account that a conversion deleted",()=>List(waiting));

        // A password customer without a contact email in the file.
        SavedPerson Without(SavedPerson p)=>p with{Profile=p.Profile.Where(f=>f.Key!="mail").ToDictionary()};
        SavedPerson cas=saved.People.Single(p=>p.Name=="Cas Example"),plain=ada with{Id=Guid.NewGuid().ToString(),Identities=[new("userName","contosodev.onmicrosoft.com","ada_only")],Profile=ada.Profile.Where(f=>f.Key!="mail").ToDictionary()};
        var gaps=saved with{Key=PersonKey.OwnId,KeyField="HumanId",People=[Without(ada),plain with{Custom=new(){["HumanId"]=System.Text.Json.JsonSerializer.SerializeToElement("H-9")}}]};
        var filled=Shop("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com");
        var added=await Import(filled,gaps);
        check(added.All(r=>r.State==PersonState.Done) && filled[SimTenant.Users].Select(u=>u!["mail"]?.ToString()).SequenceEqual(["ada@example.org",null]),"A restored password customer gets a contact email, and one with only a username doesn’t",()=>List(added)+string.Join(", ",filled[SimTenant.Users].Select(u=>u!["mail"]?.ToString()??"none")));
        var twice=Shop("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com");
        var holder=cas with{Profile=new(cas.Profile){["mail"]=ada.Profile["mail"]}};
        added=await Import(twice,saved with{People=[Without(ada),holder]});
        check(added.All(r=>r.State==PersonState.Done) && twice.One(SimTenant.Users,"Ada Example")["mail"]==null,"An address that someone else in the file has as contact email is left with them",()=>List(added));

        // Another tenant.
        var other=Shop("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com");
        other.Slow=true;
        other.Foreign.AddRange([dev.Store,"contosodev",..saved.People.Select(p=>p.Id),..saved.Groups.Select(g=>g.Id),..saved.Apps.Select(a=>a.Client)]);
        string log=Path.Combine(Path.GetTempPath(),$"eeid-check-{Guid.NewGuid():N}.jsonl");
        var journal=new PeopleJournal(log);
        var made=await Import(other,saved,journal:journal);
        check(made.All(r=>r.State==PersonState.Done),"Customers are made in another tenant",()=>List(made));
        var copy=other.One(SimTenant.Users,"Ada Example");
        check(copy[other.Attribute("HumanId")]!.ToString()=="H-1" && other.Members(Id(other.One(SimTenant.Groups,"Gold"))).Count==2 && other.Assigned(Id(other.One(SimTenant.Services,"Portal"))).Single()!["appRoleId"]!.ToString()==other.One(SimTenant.Apps,"Portal")["appRoles"]![0]!["id"]!.ToString(),"Attributes, groups and app roles use the other tenant’s own IDs");
        check(!other.One(SimTenant.Users,"Cas Example")["accountEnabled"]!.GetValue<bool>() && other.One(SimTenant.Users,"Cas Example")["identities"]!.AsArray().Count==2,"A blocked person stays blocked and keeps the username");
        var entries=PeopleJournal.Read(log);
        check(entries.Count(e=>e.State=="created")==3 && !File.ReadAllText(log).Contains("example.org"),"The journal has the old and new IDs and nothing else");
        int sent=other.Writes.Count;
        check((await Import(other,saved)).All(r=>r.State==PersonState.Same) && other.Writes.Skip(sent).All(w=>w.EndsWith("$batch")),"Importing again finds the people it made");
        other.One(SimTenant.Users,"Ada Example")["surname"]="Kept";
        check((await Import(other,saved)).All(r=>r.State==PersonState.Same),"An empty value in the file never clears one");
        var undone=await other.Connect().UndoPeople(entries,(_,_)=>{},default);
        check(undone==(3,0) && other[SimTenant.Users].Count==0 && other.Bin.Count==3,"An undo deletes only the accounts that were made, and Entra keeps them",()=>undone.ToString());
        bool foreign=false;
        try{await dev.Connect().UndoPeople(entries,(_,_)=>{},default);}catch(InvalidDataException){foreign=true;}
        check(foreign,"An undo only works in its own tenant");

        // Options and refusals.
        var quiet=Shop("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com");
        await Import(quiet,saved,new(Off:true));
        check(quiet[SimTenant.Users].All(u=>!u!["accountEnabled"]!.GetValue<bool>()),"New accounts can start with sign-in turned off");
        var strict=Shop("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com");
        strict.Refuse=("members/\\$ref$",403);
        var partly=await Import(strict,saved);
        check(partly.Count(r=>r.State==PersonState.Failed && r.Note.Contains("a group"))==2 && strict[SimTenant.Users].Count==3,"A refused group is named, and the account stays",()=>List(partly));
        strict.Refuse=null;
        check((await Import(strict,saved)).Count(r=>r.State==PersonState.Done)==2 && strict[SimTenant.Users].Count==3,"The next import adds only what was missing");
        var bare=new SimTenant("22222222-2222-2222-2222-222222222222","Contoso","contoso.onmicrosoft.com");
        var missing=PeoplePlan.Build(saved,await Read(bare),new());
        check(missing.Missing.Length==4 && missing.Rows.All(r=>r.State==PersonState.Create && r.AddGroups.Length==0),"Groups, apps and attributes that aren’t here are named first",()=>string.Join(", ",missing.Missing));
        check(!PeoplePlan.Scopes(missing.Rows).Contains("GroupMember.ReadWrite.All") && PeoplePlan.Scopes(missing.Rows).Contains("User.Create"),"Only the needed permissions are asked for");
        var own=(await Read(dev,new(PersonKey.OwnId,"HumanId"))).File;
        check(own.Check().Blank.Length==2 && own.Check().Double.Length==0,"People without the ID that apps use are counted",()=>own.Check().Blank.Length.ToString());
        var unclear=saved with{People=[..saved.People,saved.People[0] with{Id=Guid.NewGuid().ToString()}]};
        check(PeoplePlan.Build(unclear,await Read(bare),new()).Rows.Count(r=>r.State==PersonState.Check)==2,"Two people with one address are never guessed");
        foreach(var file in new[]{log})File.Delete(file);
        foreach(var file in Directory.GetFiles(Path.GetTempPath(),"eeid-check-*.jsonl"))File.Delete(file);
    }

    static async Task Deleted(Action<bool,string,Func<string>?> check)
    {
        var t=SetupChecks.Development();
        var ada=t.Person("Ada Example","ada@example.org");
        t.Delete(SimTenant.Users,ada);
        t.Delete(SimTenant.Groups,t.One(SimTenant.Groups,"Gold members"));
        t.Delete(SimTenant.Apps,t.One(SimTenant.Apps,"Customer portal"));
        var loose=t.Add(SimTenant.Apps,new(){["displayName"]="Loose"});
        t.Add(SimTenant.Services,new(){["appId"]=loose["appId"]!.ToString()});
        t.Delete(SimTenant.Apps,loose);
        var graph=t.Connect();
        var people=await graph.ReadDeleted(DeletedKind.Users,default);
        check(people.Single() is {Name:"Ada Example",Detail:"ada@example.org"} person && person.DaysLeft(DateTimeOffset.UtcNow)==28,"Deleted people show their address and the days that are left",null);
        check((await graph.ReadDeleted(DeletedKind.Groups,default)).Single().Detail=="Smart group","A deleted smart group is recognized",null);
        var apps=await graph.ReadDeleted(DeletedKind.Apps,default);
        check(apps.Count==2 && apps.All(a=>a.Service!=""),"An app and its enterprise app are one line",()=>apps.Count.ToString());
        await graph.RestoreDeleted([..apps],default);
        check(apps.All(a=>a.Result=="Back") && t[SimTenant.Services].Count(s=>s!["displayName"]!.ToString() is "Customer portal" or "Loose")==2,"An app comes back with its enterprise app",()=>string.Join(", ",apps.Select(a=>a.Result+a.Problem)));
        check(apps.Single(a=>a.Name=="Customer portal").Follow=="In the user flow Customers" && apps.Single(a=>a.Name=="Loose").Follow.StartsWith("Not in a user flow"),"A restored app says whether customers can sign in",()=>string.Join(", ",apps.Select(a=>a.Follow)));
        t.Person("Somebody else","ada@example.org");
        await graph.RestoreDeleted([..people],default);
        check(people.Single() is {Result:"Not restored"} refused && refused.Problem.StartsWith("Another account may use"),"A taken address is explained",()=>people[0].Problem);

        // Account Portal deletes an account for a moment while it converts someone.
        var s=Filled();
        var conversion=s.Connect();
        var old=s.One(SimTenant.Users,"Ada Example");
        SetAside(s,old);
        s.Person("Ada Example","ada@example.org");
        var ben=s.One(SimTenant.Users,"Ben Example");
        ben["proxyAddresses"]=new JsonArray("ben@example.org","shared@example.org");
        s.Delete(SimTenant.Users,ben);
        s.One(SimTenant.Users,"Cas Example")["proxyAddresses"]=new JsonArray("shared@example.org");
        // Someone who can still sign in another way wasn't replaced.
        var kim=s.Person("Kim Example","kim@example.org");
        kim["identities"]!.AsArray().Add(new JsonObject{["signInType"]="federated",["issuer"]="mail",["issuerAssignedId"]=Id(kim)+"@archived.invalid"});
        s.Delete(SimTenant.Users,kim);
        people=await conversion.ReadDeleted(DeletedKind.Users,default);
        var aside=people.Single(p=>p.SetAside);
        check(people.Count==3 && aside.Id==Id(old) && aside.Name=="Ada Example" && aside.Detail.StartsWith("Replaced  ·  deleted ") && people.Single(p=>p.Name=="Kim Example").Detail=="kim@example.org","Only an account that a conversion set aside is marked",()=>string.Join(", ",people.Select(p=>p.Name+" "+p.Detail)));
        await conversion.RestoreDeleted([..people],default);
        check(aside.Result=="Back" && aside.Follow=="Back, but nobody can sign in to it" && s.Restores.Count(r=>r=="{\"autoReconcileProxyConflict\":true}")==1 && s.Restores.Count(r=>r=="{}")==2,"Only that account may lose an address to come back",()=>aside.Result+aside.Problem+string.Join(", ",s.Restores));
        check(people.Single(p=>p.Name=="Ben Example") is {Result:"Not restored"} left && left.Problem.StartsWith("Another account may use"),"Everyone else keeps their addresses, and the reason is the same as before",()=>people.Single(p=>p.Name=="Ben Example").Problem);
        await conversion.RestoreDeleted([aside],default);
        check(aside is {Result:"Not restored",Follow:""} && aside.Problem=="It may be back already. Look in Find users","When the portal was first, the result says so",()=>aside.Problem);
    }
}
