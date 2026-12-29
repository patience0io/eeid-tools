using System.IO;
using System.Text;
using Eeid;

// Large files against a made-up tenant that keeps Microsoft's limits.
static class BulkChecks
{
    static Import File(string header,IEnumerable<string> lines)
    {
        var path=Path.Combine(AppContext.BaseDirectory,$"bulk-{Guid.NewGuid():N}.csv");
        try{System.IO.File.WriteAllText(path,header+"\n"+string.Join("\n",lines)+"\n");return Import.Read(path);}
        finally{System.IO.File.Delete(path);}
    }
    static string Said<T>(IEnumerable<T> rows,Func<T,string> status)=>string.Join(", ",rows.GroupBy(status).OrderByDescending(g=>g.Count()).Select(g=>$"{g.Count()} {g.Key}"));
    static int Num(IEnumerable<Result> rows,string status)=>rows.Count(r=>r.Status==status);
    static readonly Action<int,int> Quiet=(_,_)=>{};
    static UpdateMap City(bool byId)=>new(0,byId,[new(1,"city")]);

    // A whole file of 100,000 with a crash halfway. Entra is slow, busy and loses answers along the way.
    public static async Task Proof(Action<bool,string> check)
    {
        const int all=100_000;
        var wall=System.Diagnostics.Stopwatch.StartNew();
        var tenant=new BigTenant{Speed=150,Lose=400,Busy=5000};
        string folder=Path.Combine(AppContext.BaseDirectory,"proof-"+Guid.NewGuid().ToString("N"));
        var file=File("AccountType,Email,DisplayName",Enumerable.Range(0,all).Select(i=>$"{(i%5==0?"EmailOTP":"Password")},n{i}@example.com,Person {i}"));
        Result[] Load()=>[..file.Map(1,2).Select(r=>r.Person.AccountType=="EmailOTP"?r with{Person=r.Person with{Later=true}}:r)];
        async Task<(Result[],Outcome)> Go(int crashAt)
        {
            var graph=tenant.Connect();
            await graph.VerifyTenant(default);
            var rows=Load();
            foreach(var (record,done) in RunFile.Earlier(folder,"create",file.Digest,"m",BigTenant.Tenant))
                rows[record-1]=done.State==Runner.Half?new(rows[record-1].Person,"Ready",Runner.HalfNote,done.Id):new(rows[record-1].Person,"Created","",done.Id);
            await new Runner(graph).Run(rows,false,Quiet,default);
            using var stop=new CancellationTokenSource();
            using var record2=new RunFile(folder,"create",file.Digest,"m",BigTenant.Tenant);
            int made=0;
            bool crashed=false;
            var outcome=await new Runner(graph){Saved=r=>{
                if(Volatile.Read(ref crashed))return;
                // As the app does it. Someone unclear is not done, so the next start looks again.
                if(r.Status is "Created" or Runner.Half)record2.Add(r.Person.Record,r.Status,r.Id);
                if(r.Status=="Created" && Interlocked.Increment(ref made)==crashAt){Volatile.Write(ref crashed,true);stop.Cancel();}
            }}.Run(rows,true,Quiet,stop.Token,int.MaxValue);
            return (rows,outcome);
        }
        try
        {
            var (first,_)=await Go(all/2);
            int then=tenant.Count;
            check(then>=all/2 && then<all/2+2000,$"The app ended halfway: {then:N0} accounts");
            var (rows,outcome)=await Go(-1);
            int existing=Num(rows,"Existing"),unknown=Num(rows,"Unknown"),open=Num(rows,"Ready");
            check(!outcome.Halted && open==0 && Num(rows,"Created")+existing+unknown==all && existing<600 && unknown<=tenant.Lost*20,$"The next start goes on where it stopped: {Said(rows,r=>r.Status)}");
            var people=tenant.People;
            check(people.Length>=all-unknown && people.Length<=all && people.Select(p=>p.Mail).Distinct(StringComparer.OrdinalIgnoreCase).Count()==people.Length,$"Nobody is made twice: {people.Length:N0} accounts, {tenant.Lost} lost answers");
            check(rows.Where(r=>r.Status=="Created").All(r=>tenant.Get(r.Id!.Value).Mail==r.Person.Email),"Every row has the ID of its own person");
            check(rows.Where(r=>r.Status=="Created" && r.Person.Later).All(r=>tenant.Get(r.Id!.Value) is {Local:true} p && p.Ways.Any(w=>w.Issuer=="mail")),"Email code customers sign in with a code and can switch later");
            // About two hours on a quiet computer. The clock runs 150 times faster, so the work of a busy one counts for much more.
            // This only catches a run that crawls. The exact pace is checked in Run.
            double hours=tenant.Seconds/3600;
            check(hours<6 && tenant.Throttled<tenant.Writes/100,$"{all:N0} people took {hours:0.0} hours of Entra's time ({tenant.Writes:N0} changes, {tenant.Throttled} refused as too fast) and {wall.Elapsed.TotalSeconds:0} seconds here");
        }
        finally{if(Directory.Exists(folder))Directory.Delete(folder,true);}
    }

    public static async Task Run(Action<bool,string> check)
    {
        // ---- Creating ----
        var tenant=new BigTenant{Lose=12,Busy=60};
        for(int i=0;i<5;i++)tenant.Add($"p{i}@example.com",true);
        var graph=tenant.Connect();
        await graph.VerifyTenant(default);
        var file=File("Email,DisplayName",Enumerable.Range(0,600).Select(i=>$"p{i}@example.com,Person {i}"));
        var rows=file.Map(0,1);
        List<(int,int)> steps=[];
        int thread=Environment.CurrentManagedThreadId;
        await new Runner(graph).Run(rows,false,(d,t)=>steps.Add((d,t)),default);
        check(Num(rows,"Ready")==595 && Num(rows,"Existing")==5 && tenant.Writes==0,$"A large file is checked without a change: {Said(rows,r=>r.Status)}");
        check(tenant.Largest==20 && tenant.Batches<150 && tenant.Singles==0,$"Lookups travel 20 at a time ({tenant.Batches} requests for {tenant.Reads} lookups)");
        check(steps[^1]==(600,600) && steps.SequenceEqual(steps.OrderBy(s=>s.Item1)),"Progress only goes up and ends at everyone");
        List<Result> kept=[];
        var made=await new Runner(graph){Saved=r=>{lock(kept)kept.Add(r);}}.Run(rows,true,Quiet,default,int.MaxValue);
        check(!made.Halted && Num(rows,"Created")==tenant.Count-5 && Num(rows,"Created")+Num(rows,"Unknown")==595 && tenant.Lost>0 && Num(rows,"Unknown")<=tenant.Lost*20,$"After a lost answer, each account that was made is found ({tenant.Lost} lost): {Said(rows,r=>r.Status+" "+r.Detail)}; {tenant.Count} accounts");
        tenant.Lose=0;
        for(int i=0;i<rows.Length;i++)if(rows[i].Status=="Unknown")rows[i]=Result.Pending(rows[i].Person);
        await new Runner(graph).Run(rows,false,Quiet,default);
        await new Runner(graph){Saved=r=>{lock(kept)kept.Add(r);}}.Run(rows,true,Quiet,default,int.MaxValue);
        check(Num(rows,"Created")==595 && tenant.Count==600,$"The others are checked again and made once: {Said(rows,r=>r.Status)}; {tenant.Count} accounts");
        check(rows.Where(r=>r.Status=="Created").All(r=>tenant.Get(r.Id!.Value).Mail==r.Person.Email) && kept.Count(r=>r.Status=="Created")==595,"Every account has the ID of its own person, and each was reported as it was made");

        // ---- The pace ----
        // Time runs faster here, and so does every delay of the computer. A busy one needs a clock that is not too fast.
        tenant=new BigTenant{Speed=30};
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        rows=File("Email,DisplayName",Enumerable.Range(0,4000).Select(i=>$"q{i}@example.com,Q {i}")).Map(0,1);
        await new Runner(graph).Run(rows,false,Quiet,default);
        double from=tenant.Seconds;
        await new Runner(graph).Run(rows,true,Quiet,default);
        double took=tenant.Seconds-from;
        check(tenant.Throttled==0 && Num(rows,"Created")==4000 && took is >190 and <320,$"4,000 creations stay under Microsoft’s limit ({took:0} seconds, {4000/took:0.0} a second, {tenant.Throttled} refused)");
        tenant=new BigTenant{Limit=600,Speed=200};
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        rows=File("Email,DisplayName",Enumerable.Range(0,1500).Select(i=>$"q{i}@example.com,Q {i}")).Map(0,1);
        await new Runner(graph).Run(rows,false,Quiet,default);
        await new Runner(graph).Run(rows,true,Quiet,default);
        check(tenant.Throttled>0 && Num(rows,"Created")==1500 && tenant.Count==1500,$"When Entra says slow down, the job waits and finishes ({tenant.Throttled} refused): {Said(rows,r=>r.Status+" "+r.Detail)}");

        // ---- Stopping by itself ----
        tenant=new BigTenant{Room=300};
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        rows=File("Email,DisplayName",Enumerable.Range(0,1500).Select(i=>$"q{i}@example.com,Q {i}")).Map(0,1);
        await new Runner(graph).Run(rows,false,Quiet,default);
        made=await new Runner(graph).Run(rows,true,Quiet,default,int.MaxValue);
        check(made.Why.StartsWith("The tenant is full") && Num(rows,"Created")==300 && Num(rows,"Ready")>900,$"A full tenant ends the job at once: {Said(rows,r=>r.Status)}");
        check(await graph.Room(default) is (300,300),"The room in the tenant can be read");
        tenant=new BigTenant();
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        rows=File("Email,DisplayName",Enumerable.Range(0,1500).Select(i=>$"q{i}@example.com,Q {i}")).Map(0,1);
        await new Runner(graph).Run(rows,false,Quiet,default);
        tenant.Refuse=what=>what=="POST users"?403:null;
        made=await new Runner(graph).Run(rows,true,Quiet,default,int.MaxValue);
        check(made.Why==Crowd.Halted && Num(rows,"Failed")<400 && Num(rows,"Ready")>1000,$"Too many refusals stop the job: {Said(rows,r=>r.Status)}");
        tenant.Refuse=_=>null;
        for(int i=0;i<rows.Length;i++)if(rows[i].Status=="Failed")rows[i]=Result.Pending(rows[i].Person);
        await new Runner(graph).Run(rows,false,Quiet,default);
        made=await new Runner(graph).Run(rows,true,Quiet,default,20);
        check(Num(rows,"Created")==20 && tenant.Count==20,"The first 20 can be done alone");
        var ending=new Runner(graph){Saved=_=>{if(tenant.Count>100)tenant.SignedOut=true;}};
        made=await ending.Run(rows,true,Quiet,default,int.MaxValue);
        check(made.Why.StartsWith("Your sign-in ended") && Num(rows,"Created")==tenant.Count && Num(rows,"Ready")+Num(rows,"Created")+Num(rows,"Failed")==1500 && Num(rows,"Failed")<400,
            $"A sign-in that ends stops the job and nothing stays unclear: {Said(rows,r=>r.Status)}; {tenant.Count} accounts");

        // ---- Stopping by hand, and the record on disk ----
        tenant=new BigTenant();
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        file=File("Email,DisplayName",Enumerable.Range(0,1200).Select(i=>$"r{i}@example.com,R {i}"));
        rows=file.Map(0,1);
        await new Runner(graph).Run(rows,false,Quiet,default);
        string folder=Path.Combine(AppContext.BaseDirectory,"RunsFixture-"+Guid.NewGuid().ToString("N"));
        try
        {
            using(var stop=new CancellationTokenSource())
            using(var record=new RunFile(folder,"create",file.Digest,"0,1",BigTenant.Tenant))
            {
                int n=0;
                var part=new Runner(graph){Saved=r=>{if(r.Status=="Created")record.Add(r.Person.Record,r.Status,r.Id);if(Interlocked.Increment(ref n)==400)stop.Cancel();}};
                await part.Run(rows,true,Quiet,stop.Token,int.MaxValue);
            }
            int so=Num(rows,"Created");
            check(so is >=400 and <1000 && tenant.Count==so && Num(rows,"Unknown")==0 && Num(rows,"Created")+Num(rows,"Ready")==1200,$"Stop waits for what was sent and keeps the rest ready: {Said(rows,r=>r.Status)}");
            string text=System.IO.File.ReadAllText(Directory.GetFiles(folder).Single());
            check(!text.Contains('@') && !text.Contains("R 1"),"The record on disk has no addresses or names");
            System.IO.File.AppendAllText(Directory.GetFiles(folder).Single(),"{\"R\":77");
            var done=RunFile.Earlier(folder,"create",file.Digest,"0,1",BigTenant.Tenant);
            check(done.Count==so && done.All(d=>rows[d.Key-1].Id==d.Value.Id),$"After a crash, the record says who is done ({done.Count})");
            check(RunFile.Earlier(folder,"create",file.Digest,"0,2",BigTenant.Tenant).Count==0 && RunFile.Earlier(folder,"create",file.Digest,"0,1",Guid.NewGuid()).Count==0 && RunFile.Earlier(folder,"update",file.Digest,"0,1",BigTenant.Tenant).Count==0,"Another tenant, mapping or job doesn’t use it");
            using(var record=new RunFile(folder,"create",file.Digest,"0,1",BigTenant.Tenant)){record.Add(1200,"Created",Guid.NewGuid());check(RunFile.Earlier(folder,"create",file.Digest,"0,1",BigTenant.Tenant).Count>=so,"Going on keeps the earlier people");record.Finish();}
            check(RunFile.Earlier(folder,"create",file.Digest,"0,1",BigTenant.Tenant).Count==0,"A finished job starts fresh");
        }
        finally{Directory.Delete(folder,true);}

        // ---- Updating ----
        foreach(bool byId in new[]{true,false})
        {
            tenant=new BigTenant{Lose=12,Busy=60};
            var people=Enumerable.Range(0,900).Select(i=>tenant.Add($"u{i}@example.com",i%2==0,code:i%2==1)).ToArray();
            graph=tenant.Connect();
            await graph.VerifyTenant(default);
            var map=City(byId);
            var changes=map.Prepare(File("Who,City",people.Select((p,i)=>$"{(byId?p.Id.ToString():p.Mail)},{(i<10?"":"Oslo")}").Append((byId?Guid.NewGuid().ToString():"nobody@example.com")+",Oslo")));
            await new Updates(graph,map).Run(changes,false,Quiet,default);
            check(changes.Count(r=>r.Status=="Ready")==890 && changes.Count(r=>r.Status=="Not found")==1 && tenant.Writes==0,$"A large file of updates is checked {(byId?"by ID":"by email")}: {Said(changes,r=>r.Status)}");
            people[20].More["city"]="Bergen";
            int reads=tenant.Reads;
            await new Updates(graph,map).Run(changes,true,Quiet,default);
            check(changes.Count(r=>r.Status=="Updated")==889 && changes[20].Status=="Conflict" && tenant.People.Count(p=>p.More.GetValueOrDefault("city")?.ToString()=="Oslo")==889,
                $"Updates {(byId?"by ID":"by email")} settle lost answers and skip a change by someone else ({tenant.Lost} lost): {Said(changes,r=>r.Status)}");
            check(tenant.Reads-reads<890*2,$"Changes need one read for each person ({tenant.Reads-reads})");
        }

        // ---- A password or an email code ----
        tenant=new BigTenant{Lose=10,Busy=60};
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        rows=[..File("AccountType,Email,DisplayName",Enumerable.Range(0,300).Select(i=>$"EmailOTP,c{i}@example.com,C {i}")).Map(1,2).Select(r=>r with{Person=r.Person with{Later=true}})];
        await new Runner(graph).Run(rows,false,Quiet,default);
        int halves=0;
        await new Runner(graph){Saved=r=>{if(r.Status==Runner.Half)Interlocked.Increment(ref halves);}}.Run(rows,true,Quiet,default);
        tenant.Lose=0;
        static string[] How(BigTenant.User u)=>[..u.Ways.Where(w=>w.Type!="userPrincipalName").Select(w=>w.Issuer=="mail"?"code":w.Type)];
        check(tenant.People.All(p=>p.Local && How(p) is ["code"]) && halves>0 && Num(rows,"Created")==tenant.Count,$"Email code customers are made so that they can switch later: {Said(rows,r=>r.Status+" "+r.Detail)}; {Said(tenant.People,p=>string.Join('+',How(p)))}");
        string who="ObjectId,Email";
        // Some were made with only a code, some have a password, some have both.
        for(int i=0;i<60;i++)tenant.Add($"only{i}@example.com",false,code:true);
        for(int i=0;i<40;i++)tenant.Add($"both{i}@example.com",true).Ways.Add(("federated","mail",$"both{i}@example.com"));
        var everyone=tenant.People;
        var flow=new FlowCheck(Guid.NewGuid(),Goal.ToPassword,false,true);
        var list=File(who,everyone.Select(p=>$"{p.Id},{p.Mail}"));
        rows=list.Map(1,-1,assess:true);
        await new Runner(graph,flow).Run(rows,false,Quiet,default);
        check(Num(rows,Switcher.Keeps)==everyone.Length-60 && Num(rows,Switcher.Fresh)==60 && rows.Where(r=>r.Status==Switcher.Fresh).All(r=>r.Person.Email.StartsWith("only")),$"The check says who keeps the ID: {Said(rows,r=>r.Status)}");
        check(rows.Count(r=>r.Detail.StartsWith(Switcher.Asked,StringComparison.Ordinal))==40 && rows.Where(r=>r.Person.Email.StartsWith("both")).All(r=>r.Detail.StartsWith(Switcher.Asked,StringComparison.Ordinal)),"The check says that Entra already asks people with both sign-ins for a password");
        tenant.Lose=12;
        var switching=await new Switcher(graph,Goal.ToPassword).Run(rows,Quiet,default);
        tenant.Lose=0;
        var changed=everyone.Where(p=>p.Local).ToArray();
        check(Num(rows,Switcher.Done)==changed.Length && Num(rows,Switcher.Fresh)==60 && changed.All(p=>How(p) is ["emailAddress"] && p.More["reset"]!.ToString()==p.Mail && !p.Signed) && everyone.Count(p=>How(p) is ["code"])==60,
            $"Everyone who can keep the ID gets a password sign-in and a reset email, and is signed out: {Said(rows,r=>r.Status+" "+r.Detail)}");
        check(rows.Where(r=>r.Person.Email.StartsWith("both") && r.Status==Switcher.Done).All(r=>r.Detail.StartsWith(Switcher.HadBoth,StringComparison.Ordinal)) && rows.Count(r=>r.Detail.StartsWith(Switcher.HadBoth,StringComparison.Ordinal))<=40,"People who had both sign-ins are remembered, so Undo can say what changes for them");
        await new Switcher(graph,Goal.ToOtp).Run(rows,Quiet,default,back:true);
        check(changed.All(p=>How(p) is ["code"]),"Undo gives the same accounts an email code again");
        var stubborn=tenant.Add("stubborn@example.com",false,code:true);
        rows=[new(new Person(1,"stubborn@example.com","",null,null,"Existing",SourceObjectId:stubborn.Id),Switcher.Done,"",stubborn.Id)];
        await new Switcher(graph,Goal.ToPassword).Run(rows,Quiet,default,back:true);
        check(rows[0].Status==Switcher.Fresh && How(stubborn) is ["code"] && stubborn.Signed,"When Entra refuses, the account stays as it was: "+rows[0]);
        var named=tenant.Add("alias@example.com",true,"alias_1");
        rows=[new(new Person(1,"alias@example.com","",null,null,"Existing",SourceObjectId:named.Id),Switcher.Keeps,"",named.Id),new(new Person(2,"wrong@example.com","",null,null,"Existing",SourceObjectId:changed[0].Id),Switcher.Keeps,"",changed[0].Id)];
        await new Switcher(graph,Goal.ToOtp).Run(rows,Quiet,default);
        check(rows.All(r=>r.Status=="Blocked") && How(named).Length==2,"A username or another address stops that person only");
        await SwitchOne(check);
        // A crash between the two changes of a new account
        rows=[..File("AccountType,Email,DisplayName",Enumerable.Range(0,50).Select(i=>$"EmailOTP,h{i}@example.com,H {i}")).Map(1,2).Select(r=>r with{Person=r.Person with{Later=true}})];
        await new Runner(graph).Run(rows,false,Quiet,default);
        tenant.Refuse=what=>what.StartsWith("PATCH")?403:null;
        await new Runner(graph).Run(rows,true,Quiet,default);
        check(rows.All(r=>r is {Status:"Ready",Id:not null,Detail:Runner.HalfNote}),$"An account that isn’t finished says so: {Said(rows,r=>r.Status+" "+r.Detail)}");
        tenant.Refuse=_=>null;
        int accounts=tenant.Count;
        await new Runner(graph).Run(rows,true,Quiet,default);
        check(Num(rows,"Created")==50 && tenant.Count==accounts && rows.All(r=>How(tenant.Get(r.Id!.Value)) is ["code"]),"The next run finishes it without a second account");

        // ---- Sign-in on or off, beyond the 5,000 of before ----
        tenant=new BigTenant{Lose=25,Busy=200};
        for(int i=0;i<6000;i++)tenant.Add($"w{i}@example.com",true);
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        var switches=SignInSwitch.Rows(File("Email",Enumerable.Range(0,6000).Select(i=>$"w{i}@example.com")),0);
        await Crowd.Run(graph,switches,r=>r.State==SwitchState.Unchecked,r=>graph.Switch(r,false,false,default),Quiet,default,r=>r.State==SwitchState.Failed);
        check(switches.All(r=>r.State==SwitchState.Ready) && tenant.Writes==0,$"6,000 people are checked: {Said(switches,r=>r.State+" "+r.Note)}");
        // The first 1,500 are enough to see the pace and the lost answers.
        await Crowd.Run(graph,switches,r=>r.State==SwitchState.Ready,r=>graph.Switch(r,false,true,default),Quiet,default,r=>r.State is SwitchState.Failed or SwitchState.Unsure,most:1500);
        int off=tenant.People.Count(p=>!p.Enabled),unsure=switches.Count(r=>r.State==SwitchState.Unsure);
        check(switches.Count(r=>r.State==SwitchState.Done)+unsure==1500 && unsure==tenant.Missed && off>=1500-unsure && off<=1500,$"Sign-in is turned off, and a lost answer is never called done ({tenant.Lost} lost): {Said(switches,r=>r.State+"")}");

        // ---- Customers from an encrypted file ----
        tenant=new BigTenant{Lose=12,Busy=100};
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        var saved=Enumerable.Range(0,1000).Select(i=>new SavedPerson(Guid.NewGuid().ToString(),i%10>0,"",[],[],
            [i%4==0?new("federated","mail",$"f{i}@example.com"):new("emailAddress","old.example.org",$"f{i}@example.com")],[],[],[])).ToArray();
        var crowd=saved.Select(p=>new PersonRow(p,PersonState.Create,"")).ToArray();
        string log=Path.Combine(AppContext.BaseDirectory,$"import-{Guid.NewGuid():N}.jsonl");
        try
        {
            var journal=new PeopleJournal(log);
            await Crowd.Run(graph,crowd,r=>r.Writable,r=>graph.ImportPerson(r,new(),"",journal,default),Quiet,default,r=>r.State is PersonState.Failed or PersonState.Unsure);
            var entries=PeopleJournal.Read(log);
            // An answer can get lost before Entra did anything. Then nobody was made, and the row says to look again.
            int landed=crowd.Count(r=>r.State==PersonState.Done),unclear=crowd.Count(r=>r.State==PersonState.Unsure);
            check(landed+unclear==1000 && unclear<=tenant.Lost*20 && tenant.Count==landed && tenant.Lost>0 && entries.Length==landed && entries.Select(e=>Guid.Parse(e.New)).ToHashSet().SetEquals(tenant.People.Select(p=>p.Id)) && tenant.People.Count(p=>!p.Enabled) is >50 and <=100,
                $"1,000 customers are imported once, and the journal has everyone ({tenant.Lost} lost): {Said(crowd,r=>r.State+" "+r.Note)}; {tenant.Count} accounts, {entries.Length} entries");
            tenant.Lose=0;
            var gone=await graph.UndoPeople(entries,Quiet,default);
            check(gone==(landed,0) && tenant.Count==0,$"Undo deletes them again: {gone}");
        }
        finally{System.IO.File.Delete(log);}

        // ---- Reading everyone once ----
        tenant=new BigTenant();
        for(int i=0;i<6000;i++)tenant.Add($"s{i}@example.com",i%3>0,i%5==0?"name"+i:null,i%3==0);
        graph=tenant.Connect();
        await graph.VerifyTenant(default);
        var names=new UpdateMap(0,false,[new(1,"city"),new(2,"displayName")]);
        var wide=names.Prepare(File("Email,City,Name",Enumerable.Range(3000,3500).Select(i=>$"S{i}@example.com,Oslo,New {i}")));
        List<string> read=[];
        await new Updates(graph,names){Reading=(d,t)=>read.Add($"{d}/{t}")}.Run(wide,false,Quiet,default);
        check(tenant.Pages==7 && tenant.Reads<20 && wide.Count(r=>r.Status=="Ready")==3000 && wide.Count(r=>r.Status=="Not found")==500 && read.Count>0,
            $"For a large file, everyone is read once instead ({tenant.Reads} reads, {tenant.Pages} pages): {Said(wide,r=>r.Status)}");
        check(wide.Where(r=>r.Id!=null).All(r=>tenant.Get(r.Id!.Value).Mail!.Equals(r.Key,StringComparison.OrdinalIgnoreCase)),"and each address finds its own person");
        rows=File("Email,DisplayName",Enumerable.Range(5000,3000).Select(i=>$"s{i}@example.com,S {i}")).Map(0,1);
        await new Runner(graph).Run(rows,false,Quiet,default);
        check(Num(rows,"Existing")==1000 && Num(rows,"Ready")==2000 && tenant.Pages==14,$"New customers are compared the same way: {Said(rows,r=>r.Status)}");
        tenant.Add("s7000@example.com",true);
        await new Runner(graph).Run(rows,true,Quiet,default);
        check(Num(rows,"Existing")==1001 && Num(rows,"Created")==1999,$"Creating still looks at each person again: {Said(rows,r=>r.Status)}");
    }

    // One account at a time, to see the order of the steps and what is left after a refusal.
    static async Task SwitchOne(Action<bool,string> check)
    {
        var tenant=new BigTenant();
        var graph=tenant.Connect();
        await graph.VerifyTenant(default);
        List<string> sent=[];
        Func<string,int?> no=_=>null;
        tenant.Refuse=what=>{if(!what.StartsWith("GET"))lock(sent)sent.Add(string.Join(' ',what.Split(' ')[0],what.Split('/').Length>2?what.Split('/',3)[2]:"user"));return no(what);};
        static string[] How(BigTenant.User u)=>[..u.Ways.Where(w=>w.Type!="userPrincipalName").Select(w=>w.Issuer=="mail"?"code":w.Type).Order()];
        static string? Reset(BigTenant.User u)=>u.More.GetValueOrDefault("reset")?.ToString();
        async Task<Result> Go(BigTenant.User u,Goal goal,bool back=false,string detail="")
        {
            sent.Clear();
            Result[] one=[new(new Person(1,u.Mail??u.Ways[^1].Value,"",null,null,"Existing",SourceObjectId:u.Id),back?Switcher.Done:Switcher.Keeps,detail,u.Id)];
            await new Switcher(graph,goal).Run(one,Quiet,default,back:back);
            return one[0];
        }

        var kim=tenant.Add("kim@example.com",true,code:true);
        var row=await Go(kim,Goal.ToPassword);
        check(row.Status==Switcher.Done && sent.SequenceEqual(["POST authentication/emailMethods","PATCH user","POST revokeSignInSessions"]) && Reset(kim)==kim.Mail,$"The reset email comes first, then the sign-in: {row.Status} {string.Join(", ",sent)}");

        foreach(int status in new[]{400,403})
        {
            var lee=tenant.Add($"lee{status}@example.com",true,code:true);
            no=what=>what.StartsWith("POST") && what.EndsWith("emailMethods")?status:null;
            row=await Go(lee,Goal.ToPassword);
            check(row.Status=="Failed" && How(lee) is ["code"] && lee.Signed && Reset(lee)==null && sent.Count==1,$"A refused reset email ({status}) changes nothing, and isn't taken for a new account: {row.Status} {row.Detail}");
            no=_=>null;
        }

        var own=tenant.Add("own@example.com",true,code:true);
        own.More["reset"]="private@example.net";
        row=await Go(own,Goal.ToPassword);
        check(row.Status==Switcher.Done && row.Detail.EndsWith("keeps another reset email") && Reset(own)=="private@example.net" && How(own) is ["emailAddress"],$"A reset email that someone chose stays, and the result says so: {row.Detail}");

        var stuck=tenant.Add("stuck@example.com",true,code:true);
        stuck.Stubborn=true;
        row=await Go(stuck,Goal.ToPassword);
        check(row.Status==Switcher.Fresh && row.Detail==Switcher.Refused && How(stuck) is ["code"] && stuck.Signed && Reset(stuck)==null,$"Entra's refusal wins over how the account was made, and nothing stays behind: {row.Status} {row.Detail}, {string.Join(", ",sent)}");
        check(MainWindow.RefusedRecords([new(row.Person,Switcher.Fresh,"New ID"),row,row])=="2,3" && MainWindow.RefusedRecords([new(row.Person,Switcher.Fresh,"New ID")])=="","The script hears who was refused");
        stuck.More["reset"]="private@example.net";
        row=await Go(stuck,Goal.ToPassword);
        check(row.Status==Switcher.Fresh && Reset(stuck)=="private@example.net","A refusal never removes a reset email that was there before");
        stuck.More.Remove("reset");
        no=what=>what.StartsWith("DELETE")?403:null;
        row=await Go(stuck,Goal.ToPassword);
        check(row.Status==Switcher.Fresh && row.Detail.EndsWith("check the reset email"),$"A reset email that can't be removed again is reported: {row.Detail}");
        no=_=>null;

        var lost=tenant.Add("lost@example.com",true,code:true);
        bool ended=false;
        no=what=>{if(what.StartsWith("PATCH")){ended=true;return 503;}return ended?401:null;};
        row=await Go(lost,Goal.ToPassword);
        no=_=>null;
        check(row.Status=="Unknown" && Reset(lost)==lost.Mail,$"When the answer about the sign-in is lost, the reset email stays and nothing is called refused: {row.Status} {row.Detail}");

        var pat=tenant.Add("pat@example.com",true,"pat_1",code:true);
        row=await Go(pat,Goal.ToPassword);
        bool there=How(pat) is ["emailAddress","userName"];
        row=await Go(pat,Goal.ToOtp,true);
        check(there && row.Status==Switcher.Done && How(pat) is ["code","userName"],$"Undo gives someone with a username the email code back: {row.Status} {row.Detail}");

        var both=tenant.Add("two@example.com",true);
        both.Ways.Add(("federated","mail","two@example.com"));
        row=await Go(both,Goal.ToPassword);
        there=row.Detail.StartsWith(Switcher.HadBoth,StringComparison.Ordinal) && How(both) is ["emailAddress"];
        row=await Go(both,Goal.ToOtp,true);
        both.Ways.Add(("emailAddress",BigTenant.Domain,"two@example.com"));
        var seen=await graph.Profile(both.Id,Graph.SourceFields,default);
        check(Switcher.Outlook(seen,Goal.ToOtp)==(Switcher.Keeps,Switcher.Asked+" • can switch back") && Switcher.Outlook(seen,Goal.ToPassword)==(Switcher.Keeps,Switcher.Asked+" • removes the code"),"Both directions name the sign-in that Entra asks for");
        both.Ways.RemoveAt(both.Ways.Count-1);
        check(there && How(both) is ["code"],"Undo never leaves an email sign-in next to the code it promises");

        // An account without a contact email gets the address it signs in with, after the sign-in changed.
        foreach(var goal in new[]{Goal.ToOtp,Goal.ToPassword})
        {
            var bare=tenant.Add($"bare{goal}@example.com",true,code:goal==Goal.ToPassword);
            string address=bare.Mail!;
            bare.Mail=null;
            var asks=new Person(1,address,"",null,null,"Existing",SourceObjectId:bare.Id);
            check((await graph.CheckSource(asks,goal,default)) is {Issue:null,NoContact:true} && bare.Mail==null,"The check sees that there is no contact email, and changes nothing");
            row=await Go(bare,goal);
            check(row.Status==Switcher.Done && row.Detail.EndsWith(Switcher.Filled) && bare.Mail==address && sent.Count(s=>s=="PATCH user")==2 && sent[^1]=="PATCH user" && !(await graph.CheckSource(asks,goal==Goal.ToOtp?Goal.ToPassword:Goal.ToOtp,default)).NoContact,
                $"A missing contact email is filled in last: {row.Detail}, {string.Join(", ",sent)}");
            row=await Go(bare,goal==Goal.ToOtp?Goal.ToPassword:Goal.ToOtp,true);
            check(row.Status==Switcher.Done && bare.Mail==address && sent.Count(s=>s=="PATCH user")==1 && !row.Detail.Contains("contact email"),"Undo leaves it there, and nobody else's contact email is written");
        }
        var taken=tenant.Add("taken@example.com",true);
        taken.Mail=null;
        tenant.Reserved.Add("taken@example.com");
        row=await Go(taken,Goal.ToOtp);
        check(row.Status==Switcher.Done && row.Detail.EndsWith(Switcher.Unfilled) && taken.Mail==null && How(taken) is ["code"],$"When Entra refuses the contact email, the person is converted and the result says so: {row.Detail}");
        var other=tenant.Add("other@example.com",true);
        other.Mail="else@example.com";
        check((await graph.CheckSource(new Person(1,"other@example.com","",null,null,"Existing",SourceObjectId:other.Id),Goal.ToOtp,default)).Issue=="Contact email differs from sign-in email","Another contact email still blocks the person");
        List<string[]> scopes=[];
        var asking=tenant.Connect();
        asking.authorize=(asked,_)=>{scopes.Add(asked);return Task.CompletedTask;};
        await asking.SwitchingAccess(Goal.ToOtp,false,default);
        await asking.SwitchingAccess(Goal.ToOtp,true,default);
        check(!scopes[0].Contains("User.ReadUpdate.All") && scopes[1].Except(scopes[0]).SequenceEqual(["User.ReadUpdate.All"]),"The access to contact emails is asked for only when someone needs one");

        // An account that a conversion replaced, found by its old address or by the one it has now
        var old=tenant.Add("moved@example.com",false,code:true);
        old.Ways[1]=("federated","mail",old.Id+"@archived.invalid");
        tenant.Forget("mail|moved@example.com");
        tenant.Forget("mail|"+old.Id+"@archived.invalid",old.Id);
        var next=tenant.Add("moved@example.com",true);
        Result Row(int n,string email,Guid id)=>new(new Person(n,email,"",null,null,"Existing",SourceObjectId:id),"Unchecked","",null);
        Result[] rows=[Row(1,"moved@example.com",old.Id),Row(2,old.Id+"@archived.invalid",old.Id),Row(3,"moved@example.com",kim.Id)];
        sent.Clear();
        await new Runner(graph,new FlowCheck(Guid.NewGuid(),Goal.ToPassword,false,true)).Run(rows,false,Quiet,default);
        check(rows.Take(2).All(r=>r.Status=="Blocked" && r.Detail==Switcher.Replaced) && rows[2].Detail.StartsWith("ObjectId does not match") && sent.Count==0,$"The check names a replaced account: {string.Join(" / ",rows.Select(r=>r.Detail))}");
        check(Graph.IsReplaced(old.Id,[("userPrincipalName","moved@contoso.example"),("federated",old.Id+"@archived.invalid")]) &&
            !Graph.IsReplaced(old.Id,[("userPrincipalName","moved@contoso.example"),("federated",old.Id+"@archived.invalid"),("userName","moved")]) &&
            !Graph.IsReplaced(old.Id,[("federated",kim.Id+"@archived.invalid")]) && !Graph.IsReplaced(old.Id,[("userPrincipalName","moved@contoso.example")]),"An account that someone can still use isn't called replaced");
        check(await graph.ReplacedBy(old.Id,"moved@example.com",default)==next.Id && await graph.ReplacedBy(old.Id,"nobody@example.com",default)==null,"The other account is found by the address that the old one still holds");

        // The contact email of a new account
        tenant.Reserved.Add("held@example.com");
        Result[] fresh=[new(new Person(1,"fresh@example.com","Fresh",null,null),"Ready","",null),new(new Person(2,"held@example.com","Held",null,null),"Ready","",null)];
        await new Runner(graph).Run(fresh,true,Quiet,default);
        check(fresh[0].Status=="Created" && tenant.Get(fresh[0].Id!.Value).Mail=="fresh@example.com","A password account gets its contact email");
        check(fresh[1] is {Status:"Failed",Detail:"HTTP 400 - Another account still holds this address"},$"An address that is still reserved is named as the reason: {fresh[1].Status} {fresh[1].Detail}");

        var slow=tenant.Add("slow@example.com",true,code:true);
        slow.Lag=3;
        row=await Go(slow,Goal.ToPassword);
        slow.Behind=2;
        row=await Go(slow,Goal.ToOtp,true);
        check(row.Status==Switcher.Done && How(slow) is ["code"],$"Undo waits when Entra still shows the old sign-in: {row.Status} {row.Detail}");
    }
}
