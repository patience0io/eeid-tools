using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows.Threading;
using Eeid;

// PowerShell tabs. Screen checks need nothing else. Run starts the real helper and real PowerShell, with a stand-in for the Graph module.
static class ShellChecks
{
    static readonly Guid Dev=Guid.Parse("11111111-1111-1111-1111-111111111111"),Client=Guid.Parse("22222222-2222-2222-2222-222222222222");

    internal static void Screens(Action<bool,string> check)
    {
        static TerminalScreen Of(string text,int columns=20,int rows=5){var s=new TerminalScreen(columns,rows);s.Write(text);return s;}
        check(Of("one\r\ntwo").Text()=="one\ntwo" && Of("abc\rX").Text()=="Xbc" && Of("ab\bX").Text()=="aX","Terminal writes lines, returns and backspaces");
        var wrapped=Of(new string('a',20)+"bc");
        check(wrapped.Text()==new string('a',20)+"\nbc" && wrapped.Line(0).Wraps && Of(new string('a',20)+"\r\nb").Text()==new string('a',20)+"\nb","A full line wraps only when more text follows");
        check(Of("abcdef\x1b[1;3HX\x1b[K").Text()=="abX" && Of("abc\x1b[2J\x1b[Hz").Text()=="z" && Of("abcdef\x1b[1;2H\x1b[2P").Text()=="adef" && Of("abc\x1b[1;2H\x1b[2@").Text()=="a  bc","Cursor moves, erasing, deleting and inserting");
        var painted=Of("\x1b[31mred\x1b[0m \x1b[38;2;1;2;3mx\x1b[38;5;200my\x1b[1;7mz");
        check(painted.Line(0).Cells[0].Fore==1 && painted.Line(0).Cells[3].Fore==-1 && painted.Line(0).Cells[4].Fore==(Cell.Rgb|0x010203) && painted.Line(0).Cells[5].Fore==200 &&
            painted.Line(0).Cells[6].Style==(Ink.Bold|Ink.Inverse),"Colors and styles");
        var titled=Of("a\x1b]0;evil title\ab\x1b]52;c;Y2xpcA==\x1b\\c\x1bP1$q\x1b\\d\x1b[?9001h\x1b[2 qe\x1b(Bf");
        check(titled.Text()=="abcdef","Titles, clipboard requests and unknown codes are never shown or obeyed");
        var scrolled=Of("1\r\n2\r\n3\r\n4\r\n5\r\n6\r\n7");
        check(scrolled.History.Count==2 && scrolled.Text()=="1\n2\n3\n4\n5\n6\n7" && scrolled.LastLine()=="7","Lines that scroll away are kept");
        var region=Of("1\r\n2\r\n3\r\n4\r\n5\x1b[2;4r\x1b[4;1H\nX");
        check(region.Text()=="1\n3\n4\nX\n5" && region.History.Count==0,"A scrolling region leaves the rest alone");
        var wide=Of("日本語 é e\u0301 \U0001F600!");
        check(wide.Text()=="日本語 é é \U0001F600!" && wide.Line(0).Cells[0].Width==2 && wide.Line(0).Cells[1].Width==0 && Of("日本\x1b[1;2HX").Text()==" X本","Wide characters, accents and emoji");
        check(Of(new string('a',19)+"日").Text()==new string('a',19)+"\n日","A wide character never splits over two lines");
        List<string> answers=[];
        var asked=new TerminalScreen(20,5){Answer=answers.Add};
        asked.Write("ab\x1b[6n\x1b[c");
        check(answers.SequenceEqual(["\x1b[1;3R","\x1b[?1;2c"]),"Questions to the terminal are answered once");
        var other=Of("main\x1b[?1049hfull screen\x1b[?1049l!");
        check(other.Text()=="main!","A full-screen program gives the screen back");
        var smaller=Of("1\r\n2\r\n3\r\n4\r\n5");
        smaller.Resize(30,3);
        check(smaller.Text()=="1\n2\n3\n4\n5" && smaller.History.Count==2 && smaller.Y==2,"A smaller window keeps the last lines in view");
        var room=Of("1\r\n2",20,5);
        room.Resize(20,3);
        check(room.Text()=="1\n2" && room.History.Count==0,"Empty lines go first when the window gets smaller");

        // Whatever arrives, the screen stays valid, and its picture draws the same screen again.
        var random=new Random(4711);
        string[] parts=["a","word ","日","é","e\u0301","\U0001F600","\r\n","\r","\n","\b","\t","\x1b[31m","\x1b[42m","\x1b[1;4m","\x1b[7m","\x1b[0m","\x1b[38;5;99m","\x1b[48;2;9;8;7m","\x1b[K","\x1b[1K","\x1b[J","\x1b[2J","\x1b[H",
            "\x1b[3;7H","\x1b[99;99H","\x1b[5C","\x1b[2A","\x1b[3X","\x1b[2P","\x1b[2@","\x1b[L","\x1b[M","\x1b[2S","\x1b[T","\x1b[2;4r","\x1b[r","\u001b7","\u001b8","\x1bM","\x1b[?1049h","\x1b[?1049l","\x1b[?25l","\x1b[?25h","\x1b[3b","\x1b[","\x1b","\ud83d","\x1b]0;t","\a"];
        int broken=0,different=0;
        string first="";
        for(int run=0;run<1500;run++)
        {
            var screen=new TerminalScreen(random.Next(2,24),random.Next(1,8));
            var sent=new StringBuilder($"{screen.Columns}x{screen.Rows} ");
            for(int n=0;n<60;n++)
            {
                if(random.Next(25)==0){screen.Resize(random.Next(2,24),random.Next(1,8));sent.Append($"[{screen.Columns}x{screen.Rows}]");}
                string part=parts[random.Next(parts.Length)];
                sent.Append(part);
                screen.Write(part);
            }
            // Ends a code that is still open.
            screen.Write("\a\x1b[m\x1b[0m");
            for(int i=0;i<screen.Count;i++)
            {
                var cells=screen.Line(i).Cells;
                for(int x=0;x<cells.Length;x++)if(cells[x].Rune==0 || cells[x].Width==2 && (x+1>=cells.Length || cells[x+1].Width!=0) || cells[x].Width==0 && (x==0 || cells[x-1].Width!=2))broken++;
            }
            if(screen.X<0 || screen.X>=screen.Columns || screen.Y<0 || screen.Y>=screen.Rows)broken++;
            var copy=new TerminalScreen(screen.Columns,screen.Rows);
            copy.Write(screen.Snapshot());
            string Shown(TerminalScreen s)=>string.Join('\n',Enumerable.Range(s.History.Count,s.Rows).Select(i=>s.Line(i)).Select(l=>string.Concat(l.Cells.Take(l.Length).Select(c=>$"{c.Rune},{c.Width},{c.Fore},{c.Back},{c.Style};"))));
            if(Shown(copy)!=Shown(screen) || (copy.X,copy.Y,copy.CursorShown)!=(screen.X,screen.Y,screen.CursorShown))
            {
                if(different++==0)first=$": {sent}\n{Shown(screen)}\n--- {screen.X},{screen.Y}\n{Shown(copy)}\n--- {copy.X},{copy.Y}".Replace("\x1b","ESC");
            }
        }
        check(broken==0,"Random input never breaks the screen");
        check(different==0,"The picture of a screen draws the same screen again"+(different==0?"":$" ({different} of 1500){first}"));
        var long_=new TerminalScreen(80,24);
        for(int i=0;i<TerminalScreen.Keep+500;i++)long_.Write($"line {i}\r\n");
        check(long_.History.Count==TerminalScreen.Keep && long_.Dropped==500-23 && long_.Line(0).Text()=="line 477","Only the last lines are kept");
        var line=new StringBuilder();
        foreach(var part in new[]{@"C:\Program Files\pwsh.exe","plain","","a \"b\" c",@"ends with \",@"a\\b c\"})PseudoConsole.Quote(line,part);
        check(line.ToString()=="\"C:\\Program Files\\pwsh.exe\" plain \"\" \"a \\\"b\\\" c\" \"ends with \\\\\" \"a\\\\b c\\\\\"","Program arguments keep their spaces, quotes and slashes");
    }

    internal static void Keys(Action<bool,string> check)
    {
        const System.Windows.Input.ModifierKeys No=System.Windows.Input.ModifierKeys.None,Ctrl=System.Windows.Input.ModifierKeys.Control,Alt=System.Windows.Input.ModifierKeys.Alt,Shift=System.Windows.Input.ModifierKeys.Shift;
        static string? Code(System.Windows.Input.Key key,System.Windows.Input.ModifierKeys held,bool app=false)=>TerminalView.Code(key,held,app);
        check(Code(System.Windows.Input.Key.Enter,No)=="\r" && Code(System.Windows.Input.Key.Back,No)=="\x7f" && Code(System.Windows.Input.Key.Tab,No)=="\t" && Code(System.Windows.Input.Key.Tab,Shift)=="\x1b[Z" &&
            Code(System.Windows.Input.Key.Up,No)=="\x1b[A" && Code(System.Windows.Input.Key.Up,No,true)=="\x1bOA" && Code(System.Windows.Input.Key.Left,Ctrl)=="\x1b[1;5D" && Code(System.Windows.Input.Key.Delete,No)=="\x1b[3~" &&
            Code(System.Windows.Input.Key.C,Ctrl)=="\x03" && Code(System.Windows.Input.Key.D,Alt)=="\u001bd" && Code(System.Windows.Input.Key.F2,No)=="\x1bOQ","Keys reach PowerShell the way a terminal sends them");
        check(Code(System.Windows.Input.Key.Q,Ctrl|Alt)==null && Code(System.Windows.Input.Key.A,No)==null && Code(System.Windows.Input.Key.F4,Alt)==null && Code(System.Windows.Input.Key.E,System.Windows.Input.ModifierKeys.Windows)==null,"AltGr, letters and Windows shortcuts keep their own meaning");
        check(TerminalView.Clean("one\r\ntwo\n")=="one\rtwo" && TerminalView.Clean("a\x1b[31mb\0c\a")=="a[31mbc" && TerminalView.Clean("dir\r\n")=="dir","Pasted text loses hidden codes, and one copied line waits for Enter");
        var hard=new List<string>();
        for(int fore=-1;fore<256;fore++)foreach(int back in new[]{-1,0,1,4,7,15,21,124,231,250})foreach(var style in new[]{Ink.None,Ink.Dim,Ink.Inverse})
        {
            var (text,behind)=TerminalView.Colors(new Cell{Rune='x',Width=1,Fore=fore,Back=back,Style=style});
            if(TerminalView.Contrast(text,behind??TerminalView.Ground)<4.5)hard.Add($"{fore}/{back}/{style}");
        }
        check(hard.Count==0,"Every color a script can pick stays readable"+(hard.Count==0?"":": "+string.Join(", ",hard.Take(6))));
    }

    // ---- Real tabs ----

    internal static void Pump(Func<bool> done,double seconds,string what)
    {
        var until=DateTime.UtcNow.AddSeconds(seconds);
        while(!done())
        {
            if(DateTime.UtcNow>until)throw new Exception("Timed out: "+what);
            var frame=new DispatcherFrame();
            var timer=new DispatcherTimer(TimeSpan.FromMilliseconds(15),DispatcherPriority.Background,(_,_)=>frame.Continue=false,Dispatcher.CurrentDispatcher);
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }
    }

    static T Wait<T>(Task<T> task,double seconds,string what){Pump(()=>task.IsCompleted,seconds,what);return task.GetAwaiter().GetResult();}
    static void Wait(Task task,double seconds,string what){Pump(()=>task.IsCompleted,seconds,what);task.GetAwaiter().GetResult();}

    // Compiled, because only then do the tab's own commands go first, as with the real module.
    internal static string StandIn(string folder)
    {
        var module=Path.Combine(folder,"Modules","Microsoft.Graph.Authentication");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module,"Fake.cs"),"""
            using System; using System.Collections; using System.Management.Automation; using System.Net; using System.Net.Http; using System.Net.Http.Headers; using System.Security;
            public static class State { public static PSObject Context; public static int Retry=3; public static string Token=""; public static int Connected; }
            [Cmdlet("Connect","MgGraph")] public class ConnectIt:PSCmdlet {
              [Parameter] public string ClientId {get;set;} [Parameter] public string TenantId {get;set;} [Parameter] public string[] Scopes {get;set;} [Parameter] public string ContextScope {get;set;}
              [Parameter] public string Environment {get;set;} [Parameter] public SwitchParameter NoWelcome {get;set;} [Parameter] public SecureString AccessToken {get;set;}
              protected override void ProcessRecord() {
                var c=new PSObject(); State.Retry=3; State.Connected++;
                if(AccessToken!=null) { State.Token=new NetworkCredential("",AccessToken).Password; var p=State.Token.Split('|');
                  c.Properties.Add(new PSNoteProperty("AuthType","UserProvidedAccessToken")); c.Properties.Add(new PSNoteProperty("TenantId",p[0])); c.Properties.Add(new PSNoteProperty("ClientId",p[1])); }
                else { State.Token="own"; c.Properties.Add(new PSNoteProperty("AuthType","Delegated")); c.Properties.Add(new PSNoteProperty("TenantId",TenantId)); c.Properties.Add(new PSNoteProperty("ClientId",ClientId??"microsoft")); }
                State.Context=c; } }
            [Cmdlet("Get","MgContext")] public class ContextIt:PSCmdlet { protected override void ProcessRecord() { if(State.Context!=null)WriteObject(State.Context); } }
            [Cmdlet("Disconnect","MgGraph")] public class LeaveIt:PSCmdlet { protected override void ProcessRecord() { State.Context=null; State.Token=""; } }
            [Cmdlet("Get","MgRequestContext")] public class RetryIt:PSCmdlet { protected override void ProcessRecord() { var c=new PSObject(); c.Properties.Add(new PSNoteProperty("MaxRetry",State.Retry)); WriteObject(c); } }
            [Cmdlet("Set","MgRequestContext")] public class SetRetryIt:PSCmdlet { [Parameter] public int MaxRetry {get;set;} protected override void ProcessRecord() { State.Retry=MaxRetry; WriteObject("set"); } }
            [Cmdlet("Invoke","MgGraphRequest")] public class CallIt:PSCmdlet {
              [Parameter] public string Method {get;set;} [Parameter] public string Uri {get;set;} [Parameter] public string OutputType {get;set;} [Parameter] public SwitchParameter SkipHttpErrorCheck {get;set;}
              [Parameter] public IDictionary Headers {get;set;} [Parameter(ValueFromPipeline=true)] public object Body {get;set;} [Parameter] public string ContentType {get;set;}
              protected override void ProcessRecord() {
                if(State.Context==null)ThrowTerminatingError(new ErrorRecord(new InvalidOperationException("Authentication needed."),"x",ErrorCategory.AuthenticationError,null));
                if(Uri.EndsWith("/echo")) { WriteObject("token="+State.Token+" retry="+State.Retry+" body="+Body+" headers="+(Headers==null?0:Headers.Count)); return; }
                if(Uri.EndsWith("/bad")) { WriteError(new ErrorRecord(new InvalidOperationException("Refused."),"x",ErrorCategory.PermissionDenied,null)); return; }
                var json="{\"value\":[{\"id\":\""+((PSObject)State.Context).Properties["TenantId"].Value+"\",\"displayName\":\"Contoso Dev\",\"tenantType\":\"CIAM\",\"verifiedDomains\":[{\"name\":\"dev.example.org\",\"isDefault\":true}]}]}";
                WriteObject(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)}); } }
            """);
        File.WriteAllText(Path.Combine(module,"Microsoft.Graph.Authentication.psd1"),"@{ModuleVersion='2.42.0';RootModule='Fake.dll';GUID='0e2d9b0a-5a0a-4f5e-9f42-6f0a0c0b7a11';CmdletsToExport='*'}");
        var build=new ProcessStartInfo(PowerShellHost.Available().First().Executable){UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true,
            ArgumentList={"-NoProfile","-Command",$"Add-Type -Path '{Path.Combine(module,"Fake.cs")}' -OutputAssembly '{Path.Combine(module,"Fake.dll")}' -OutputType Library"}};
        using var process=Process.Start(build)!;
        string said=process.StandardError.ReadToEnd();
        process.WaitForExit();
        if(!File.Exists(Path.Combine(module,"Fake.dll")))throw new Exception("The stand-in module wasn't built. "+said);
        return Path.Combine(folder,"Modules");
    }

    static void Prepare(string folder)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        // PowerShell puts the person's own modules first, unless they are already on the list.
        Environment.SetEnvironmentVariable("PSModulePath",string.Join(Path.PathSeparator,StandIn(folder),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"PowerShell","Modules"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"PowerShell","Modules"),Environment.GetEnvironmentVariable("PSModulePath")));
    }

    static void CleanUp(string folder,string records)
    {
        foreach(var record in ShellRecord.Find(records))try{Process.GetProcessById(record.Process).Kill();}catch(Exception){}
        for(int i=0;i<20;i++)try{Directory.Delete(folder,true);break;}catch(Exception e) when(e is IOException or UnauthorizedAccessException){Thread.Sleep(100);}
    }

    // The whole app in a real window, with real PowerShell: type, close the app in the middle, open it again and answer.
    internal static void Reopen(Action<bool,string> check)
    {
        var folder=Directory.CreateTempSubdirectory("eeid-window-").FullName;
        string records=Path.Combine(folder,"tabs");
        Prepare(folder);
        Graph Tenant()
        {
            var tenant=FakeShell.Tenant(Dev,Client,"Contoso Dev","dev.example.org");
            tenant.Share=(_,_,_)=>Task.FromResult(new ShellAnswer(0,$"{Dev}|{Client}|1",DateTimeOffset.UtcNow.AddHours(1)));
            return tenant;
        }
        MainWindow Start()
        {
            // Beside the screen, so it never gets in the way.
            var window=new MainWindow(new LearningStore()){ShellRecords=records,Scripts=new ScriptStore(Path.Combine(folder,"scripts")),ProfileStorage=new(Path.Combine(folder,"connections.json")),
                WindowState=System.Windows.WindowState.Normal,WindowStartupLocation=System.Windows.WindowStartupLocation.Manual,Left=-6000,Top=0,Width=1200,Height=800,ShowActivated=false,ShowInTaskbar=false};
            window.Show();
            window.UseDirectory(Tenant());
            return window;
        }
        void Write(MainWindow window,string text)
        {
            var view=window.TerminalView;
            view.RaiseEvent(new System.Windows.Input.TextCompositionEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current,view,text)){RoutedEvent=System.Windows.UIElement.TextInputEvent});
            view.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,System.Windows.PresentationSource.FromVisual(view)!,0,System.Windows.Input.Key.Enter){RoutedEvent=System.Windows.Input.Keyboard.KeyDownEvent});
        }
        string Shown(MainWindow window)=>window.TerminalView.Tab?.Screen.Text()??"";
        try
        {
            var app=Start();
            var shell=Wait(app.OpenShell(Tenant()),25,"a tab")!;
            try{Pump(()=>shell.State==ShellState.Ready && shell.Screen.LastLine().EndsWith(">"),15,"the prompt");}
            catch(Exception){throw new Exception($"No prompt. {shell.State} {shell.Note} {app.Status.Text}\n{shell.Screen.Text()}");}
            check(app.TerminalView.IsVisible && shell.Screen.Columns>100 && shell.Screen.Rows>8,$"The panel gives PowerShell its real size ({shell.Screen.Columns}x{shell.Screen.Rows})");
            Write(app,"\"sum $(40+2)\"");
            Pump(()=>Shown(app).Contains("\nsum 42"),10,"what was typed");
            check(true,"Keys typed into the panel reach PowerShell, and its answer is shown");
            var hold=new TaskCompletionSource();
            var busy=app.Busy("Refreshing tenant inventory…",async _=>{app.ReadSteps("Reading Contoso Dev","Users","Apps");await hold.Task;});
            check(!app.WaitPanel.IsVisible,"A pop-up only comes when a task takes a moment");
            Pump(()=>app.WaitPanel.IsVisible && app.WaitPanel.Opacity==1,3,"the loading pop-up");
            double turned=app.WaitTurn.Angle;
            if(System.Windows.SystemParameters.ClientAreaAnimation)Pump(()=>app.WaitTurn.Angle!=turned,3,"the ring to turn");
            Write(app,"\"still $(2+1)\"");
            Pump(()=>Shown(app).Contains("\nstill 3"),10,"typing while the app waits");
            check(true,"The loading pop-up shows and moves, and PowerShell takes keys meanwhile");
            hold.SetResult();
            Pump(()=>busy.IsCompleted,3,"the end of the task");
            check(!app.WaitPanel.IsVisible && app.Body.IsEnabled,"It closes with the task");
            int before=shell.Screen.Rows;
            app.Height=600;
            Pump(()=>shell.Screen.Rows<before,5,"a smaller panel");
            check(true,"A smaller window makes the panel and PowerShell smaller");
            app.Height=800;

            Write(app,"while($true){Start-Sleep -Milliseconds 100}");
            Pump(()=>shell.State==ShellState.Running,5,"a command in the first tab");
            var run=app.RunInTab(Tenant(),"Convert 2 people","$a=Read-Host 'Type yes'\n\"heard $a\"\n1..60|%{\"person $_\";Start-Sleep -Milliseconds 50}\n$b=Read-Host 'Go on'\n\"then $b\"",new(),["ana@example.org"]);
            Pump(()=>app.Shells.Count==2 && app.Shells[1].State==ShellState.Waiting,25,"the question");
            Write(app,"yes");
            Pump(()=>Shown(app).Contains("person 5"),10,"the script to go on");
            check(app.Shells[0].State==ShellState.Running && !run.IsCompleted,"While the first tab is busy, a script gets a second one, and both work side by side");
            app.Shells[0].Stop();
            Pump(()=>app.Shells[0].State==ShellState.Ready,8,"the first prompt");
            int asked=0;
            app.ChooseToLeave=busy=>{asked+=busy.Length;return asked>1?true:null;};
            app.Close();
            check(app.IsVisible && asked==1,"Closing the app asks about the running script, and Cancel keeps it open");
            var clock=Stopwatch.StartNew();
            app.Close();
            check(!app.IsVisible && clock.ElapsedMilliseconds<3500,$"The app closes without waiting for the script ({clock.ElapsedMilliseconds} ms)");
            Pump(()=>ShellRecord.Find(records).Length==1,8,"the idle tab to end");
            check(true,"The idle tab ends with the app, and the script stays");

            var again=Start();
            Wait(again.ReturnShells(),8,"finding the tab");
            check(again.Shells is [{Returned:true,Job.Title:"Convert 2 people",Spec.Name:"Contoso Dev"}] && again.TerminalView.IsVisible && again.Status.Text.Contains("went on while the app was closed"),"Opening the app again shows the script, with a word about it");
            Pump(()=>again.Shells[0].State==ShellState.Waiting,15,"the second question");
            Pump(()=>Shown(again).Contains("Go on:"),5,"the text of the question");
            var missing=Enumerable.Range(1,60).Where(n=>!Shown(again).Contains($"person {n}\n")).ToArray();
            check(missing.Length==0,"Everything it did meanwhile is there"+(missing.Length==0?"":$", except {string.Join(' ',missing)}\n{Shown(again)}"));
            again.Answering=(_,_,_)=>false;
            check(again.Overlaps(Tenant(),["ana@example.org"]),"The app still knows who is being converted");
            Write(again,"sure");
            Wait(again.Shells[0].Over,10,"the end");
            Pump(()=>Shown(again).Contains("then sure"),5,"the last line");
            check(again.Shells[0].Last==ShellState.Finished,"The question can be answered after coming back");
            again.ChooseToLeave=_=>throw new Exception("Nothing is running, so nothing may be asked.");
            again.Close();
            Pump(()=>ShellRecord.Find(records).Length==0,8,"the last helper");
            check(true,"With nothing running the app just closes");
        }
        finally{CleanUp(folder,records);}
    }

    internal static void Run(Action<bool,string> check)
    {
        var folder=Directory.CreateTempSubdirectory("eeid-tabs-").FullName;
        string records=Path.Combine(folder,"tabs");
        Prepare(folder);
        List<(ShellTab Tab,string[] Scopes,bool Browser)> asked=[];
        int number=0;
        double minutes=60;
        Func<ShellTab,ShellAnswer?>? refuse=null;
        Task<ShellAnswer> Access(ShellTab tab,string[] scopes,bool browser,CancellationToken ct)
        {
            asked.Add((tab,scopes,browser));
            if(refuse?.Invoke(tab) is {} no)return Task.FromResult(no);
            return Task.FromResult(new ShellAnswer(0,$"{tab.Spec.Tenant}|{tab.Spec.Client}|{++number}",DateTimeOffset.UtcNow.AddMinutes(minutes)));
        }
        ShellSpec Spec(string? script=null,params (string,string?)[] parameters)=>new("Dev",Dev,"Contoso Dev","dev.example.org",Client,"alex","alex@example.org",folder)
            {Job=script==null?null:new("Test"){Script=script,Parameters=parameters.ToDictionary(p=>p.Item1,p=>p.Item2)}};
        ShellTab Open(ShellSpec spec){var tab=Wait(ShellTab.Open(spec,records),25,"opening a tab");tab.Access=Access;return tab;}
        void Shows(ShellTab tab,string text,double seconds=10)
        {
            try{Pump(()=>tab.Screen.Text().Contains(text),seconds,text);}
            catch(Exception){throw new Exception($"Never shown: {text}\nState {tab.State} {tab.Note}\n{tab.Screen.Text()}");}
        }
        try
        {
            // Started first, checked last: a waiting shell ends by itself when the app is gone.
            var left=Open(Spec());
            var first=Open(Spec("(Import-Module Microsoft.Graph.Authentication -PassThru).Path"));
            Wait(first.Over,20,"the stand-in");
            Pump(()=>first.Screen.Text()!="",5,"its place");
            // Never let these checks near a real tenant.
            if(!first.Screen.Text().Replace("\n","").Contains(Path.GetFileName(folder)))throw new Exception("The real Graph module was loaded: "+first.Screen.Text());
            Wait(first.End(),5,"closing");
            // Several at once, as with one tab per environment.
            var shell=Open(Spec());
            var task=Open(Spec("param([string]$Who,[switch]$Loud)\n$a=Read-Host \"Hello $Who $Loud, continue\"\nif($a -ne 'yes'){throw 'Not confirmed.'}\n'Converted 日本 é'\nWrite-Host 'done' -ForegroundColor Green",("Who","Dev team"),("Loud",null)));
            Pump(()=>task.State==ShellState.Waiting,25,"a question");
            Shows(task,"Hello Dev team True, continue:");
            check(task.Working && asked.All(a=>a.Tab!=task),"A script that asks a question shows as waiting, and gets no access it didn’t ask for");
            task.Type("yes\r");
            check(Wait(task.Over,15,"the end")==ShellState.Finished && task.Live && !task.Working && task.Last==ShellState.Finished,"A finished script leaves its tab open");
            Pump(()=>task.Free && task.Screen.LastLine().EndsWith(">"),10,"the prompt after the script");
            check(task.Screen.Text().Contains("The script has ended.") && asked.Any(a=>a.Tab==task),"Afterwards there is a prompt again, signed in");
            Pump(()=>task.Screen.Text().Contains("done"),5,"last lines");
            check(task.Screen.Text().Contains("Converted 日本 é"),"The last lines arrive, in every script");
            Pump(()=>shell.State==ShellState.Ready && left.State==ShellState.Ready,25,"prompts");
            left.Dispose();
            Shows(shell,"Signed in as alex@example.org");
            Pump(()=>shell.Screen.LastLine().EndsWith(">"),5,"prompt");
            check(shell.Screen.LastLine().StartsWith("Dev  ") && !shell.Working && asked.Count(a=>a.Tab==shell)==1 && asked.First(a=>a.Tab==shell) is {Browser:false,Scopes:["Organization.Read.All"]},"A new tab is signed in and names its tenant");
            shell.Type("6*7; (Invoke-MgGraphRequest -Method GET -Uri https://x/echo -Headers @{a=1;b=2} -Body 'B 1')\r");
            Shows(shell,"\n42");
            Shows(shell,"body=B 1 headers=2");
            shell.Type("try{ & {$ErrorActionPreference='Stop'; Invoke-MgGraphRequest -Method GET -Uri https://x/bad; 'went on'} }catch{'caught '+$_}\r");
            Shows(shell,"\ncaught Refused.");
            check(!shell.Screen.Text().Contains("\nwent on"),"Requests in a tab keep their parameters and stop on errors as before");

            // An exported script needs no IDs here, signs in with the tab's own access and leaves the tab signed in.
            var details=Path.Combine(folder,"details.ps1");
            File.WriteAllText(details,ScriptExport.Build(Goal.TenantDetails,Dev));
            shell.Type("cls\r");
            Pump(()=>!shell.Screen.Text().Contains("caught"),10,"cls");
            shell.Type(".\\details.ps1; \"after=$((Get-MgRequestContext).MaxRetry)\"\r");
            Shows(shell,$"Contoso Dev | {Dev} | dev.example.org");
            Shows(shell,"\nafter=3");
            Pump(()=>shell.State==ShellState.Ready,10,"prompt");
            shell.Type("\"still $((Get-MgContext).AuthType)\"\r");
            Shows(shell,"\nstill UserProvidedAccessToken");
            check(asked.Where(a=>a.Tab==shell).Any(a=>a.Browser),"A saved script runs without IDs and the tab stays signed in");
            var wrong=Path.Combine(folder,"other.ps1");
            File.WriteAllText(wrong,ScriptExport.Build(Goal.TenantDetails,Guid.NewGuid()));
            shell.Type("cls\r");
            Pump(()=>!shell.Screen.Text().Contains("still"),10,"cls");
            shell.Type(".\\other.ps1\r");
            Shows(shell,"Tenant differs from the exported tenant.");
            shell.Type("Connect-MgGraph -TenantId 99999999-9999-9999-9999-999999999999\r");
            Shows(shell,"This tab belongs to Dev");
            check(true,"A script for another tenant stops before it signs in");

            // The app runs a script in the tab that is open already. Its closing table must arrive.
            shell.Type("$mine='kept'; \"mine $(1+1)\"\r");
            Shows(shell,"\nmine 2");
            Pump(()=>shell.Free,10,"prompt");
            shell.Type("half a comm");
            Shows(shell,"half a comm");
            var inside=shell.Run(new("Convert 1 person's sign-in"){Script="param([string]$Who)\n$x=Read-Host \"Convert $Who\"\nfunction Rows{[pscustomobject]@{Record=1;Status='Identity updated';UserId='u-17'}|Select-Object Record,Status,UserId}\nDisconnect-MgGraph\nRows",Parameters=new(){["Who"]="ana"},People=["ana"]});
            check(shell.Working && !shell.Free && shell.Job?.People is ["ana"],"A tab that got a script is taken at once");
            Pump(()=>shell.State==ShellState.Waiting,15,"its question");
            Shows(shell,"Start-AppScript 'Convert 1 person''s sign-in'");
            shell.Type("yes\r");
            check(Wait(inside,15,"the end")==ShellState.Finished,"The app can run a script in an open tab");
            Shows(shell,"Identity updated u-17");
            Pump(()=>shell.Free && shell.Screen.LastLine().EndsWith(">"),10,"the prompt");
            check(!shell.Screen.Text().Contains("half a comm Start") && shell.Screen.Text().IndexOf("u-17")<shell.Screen.Text().IndexOf("The script has ended."),"The closing table is shown, then the prompt comes back");
            shell.Type("\"$mine $((Get-MgContext).AuthType)\"\r");
            Shows(shell,"\nkept UserProvidedAccessToken");
            Pump(()=>shell.Free && shell.Last==null,10,"prompt");
            check(true,"The tab keeps what was in it and signs in again");
            inside=shell.Run(new("Second"){Script="while($true){Start-Sleep -Milliseconds 100}"});
            Pump(()=>shell.State==ShellState.Running,10,"the second script");
            shell.Stop();
            check(Wait(inside,10,"stopping")==ShellState.Stopped,"Stop ends only the script");
            foreach(int pause in new[]{0,2,5,10,20,40,80})
            {
                Pump(()=>shell.Free,10,"prompt");
                inside=shell.Run(new("Stopped early"){Script="1..100|%{Start-Sleep -Milliseconds 100}"});
                var soon=Stopwatch.StartNew();
                Pump(()=>soon.ElapsedMilliseconds>=pause,5,"a moment");
                shell.Stop();
                if(Wait(inside,8,$"stopping after {pause} ms")!=ShellState.Stopped)throw new Exception($"Not stopped after {pause} ms.");
            }
            check(true,"Stop works from the first moment");
            Pump(()=>shell.Free,10,"prompt");
            shell.Type("Start-AppScript 'Second'\r");
            Shows(shell,"The app starts this command by itself.");
            Pump(()=>shell.Free,10,"prompt");
            check(Wait(shell.Run(new("Third"){Script="throw 'It broke, too.'"}),10,"the third script")==ShellState.Failed,"A script can’t be started twice, and a failure is told apart");

            // Microsoft's module refuses what the app gave it.
            refuse=tab=>tab.Spec.Name=="Refused"?new(0,"odd",DateTimeOffset.UtcNow.AddHours(1)):null;
            var odd=Open(Spec() with{Name="Refused"});
            Shows(odd,"refused the sign-in",25);
            Pump(()=>odd.State==ShellState.Ready,10,"a prompt");
            check(!odd.Screen.Text().Contains("Signed in as"),"A refused sign-in is named, and the tab stays usable");
            Wait(odd.End(),5,"closing");

            // Setup scripts use Microsoft's app when this registration has too little access.
            refuse=_=>new(0,Error:"The app registration doesn’t have the access this needs: X.ReadWrite.All");
            shell.Type("cls\r");
            shell.Type($"Connect-MgGraph -TenantId {Dev} -Scopes X.ReadWrite.All -NoWelcome; \"now $((Get-MgContext).ClientId)\"\r");
            Shows(shell,"\nnow microsoft");
            check(!asked.Last(a=>a.Tab==shell && a.Scopes[0]=="X.ReadWrite.All").Browser,"A setup script signs in by itself when the registration can’t do it");
            shell.Type($"try{{Connect-MgGraph -ClientId {Client} -TenantId {Dev} -Scopes X.ReadWrite.All}}catch{{\"no: $_\"}}\r");
            Shows(shell,"\nno: Not signed in.");
            check(shell.Screen.Text().Contains("have the access this needs"),"Missing access is named");
            refuse=null;

            // A command is put at the prompt, instead of what was half typed there.
            Pump(()=>shell.Free,10,"prompt");
            shell.Type("half a comm");
            Shows(shell,"> half a comm");
            check(Wait(shell.Command("\"x$(40+2)\"",false),5,"a command"),"A command can be put at the prompt");
            Shows(shell,"> \"x$(40+2)\"");
            check(!shell.Screen.Text().Contains("\nx42") && !shell.Screen.LastLine().Contains("half"),"It replaces what was typed and waits for Enter");
            shell.Type("\r");
            Shows(shell,"\nx42");
            shell.Type("$env:Path='C:\\nowhere';\"path $(1+1)\"\r");
            Shows(shell,"\npath 2");
            Pump(()=>shell.Free,10,"prompt");
            check(Wait(shell.Command("\"missing $(@([Environment]::GetEnvironmentVariable('Path','Machine') -split ';'|?{$_ -and $_ -notin ($env:Path -split ';')}).Count)\"",true),5,"a command"),"A command can run right away");
            Shows(shell,"\nmissing 0");
            check(true,"Programs that were installed after the app was opened are found");

            // A setup signs in by itself, and never with what the app has.
            var own=Open(Spec($"Connect-MgGraph -TenantId {Dev} -Scopes X -NoWelcome; \"now $((Get-MgContext).ClientId)\"; Read-Host 'Go on'") with{Own=true,Name="Setup",Client=Guid.Empty,Account="",User=""});
            Pump(()=>own.State==ShellState.Waiting && own.Screen.Text().Contains("Go on"),25,"its question");
            Shows(own,"\nnow microsoft");
            own.Type("yes\r");
            check(Wait(own.Over,15,"the end")==ShellState.Finished && own.Process!=0,"A setup signs in by itself");
            Pump(()=>own.Free,15,"its prompt");
            check(asked.All(a=>a.Tab!=own) && !own.Screen.Text().Contains("Not signed in"),"It never asks the app for access, not even at its prompt");
            HandBack(check,own);
            Wait(own.End(),5,"closing");

            // Renewal: a token that is about to end is replaced before the next request.
            minutes=5.02;
            var renew=Open(Spec("Import-Module Microsoft.Graph.Authentication\nConnect-MgGraph -ClientId $EeidTab.ClientId -Scopes A.Read\nSet-MgRequestContext -MaxRetry 0|Out-Null\n1..3|%{Invoke-MgGraphRequest -Method GET -Uri https://x/echo;Start-Sleep 2}"));
            Wait(renew.Over,25,"renewal");
            Pump(()=>renew.Screen.Text().Split("retry=0").Length==4,5,"three answers");
            minutes=60;
            check(asked.Count(a=>a.Tab==renew && a.Scopes is ["A.Read"])>1 && asked.Where(a=>a.Tab==renew).Skip(1).All(a=>!a.Browser && a.Scopes is ["A.Read"] or ["Organization.Read.All"]),"Access is renewed during a long script, without a question and without changing how it repeats requests");

            var failing=Open(Spec("Write-Host 'before'; throw 'It broke.'"));
            check(Wait(failing.Over,20,"failure")==ShellState.Failed && failing.Screen.Text().Contains("It broke."),"A failed script says so and why");
            var coded=Open(Spec("exit 3"));
            check(Wait(coded.Over,20,"exit code")==ShellState.Failed,"An exit code counts as a failure");
            var stopped=Open(Spec("try{Write-Host 'busy';while($true){Start-Sleep -Milliseconds 100}}finally{Write-Host 'cleaned up'}"));
            Shows(stopped,"busy");
            stopped.Stop();
            check(Wait(stopped.Over,15,"stop")==ShellState.Stopped,"Stop ends a script");
            Shows(stopped,"cleaned up",5);
            check(true,"A stopped script can still clean up");
            var cleaned=Path.Combine(folder,"cleaned.txt");
            var ended=Open(Spec($"try{{Write-Host 'busy';while($true){{Start-Sleep -Milliseconds 100}}}}finally{{[IO.File]::WriteAllText('{cleaned}','yes')}}"));
            Shows(ended,"busy");
            Wait(ended.End(),5,"closing a busy tab");
            Pump(()=>File.Exists(cleaned),6,"the script to clean up");
            check(true,"Closing a tab lets its script clean up first");

            // The app closes in the middle and comes back.
            var beat=Path.Combine(folder,"beat.txt");
            var going=Open(Spec($"1..400|%{{\"step $_\";[IO.File]::WriteAllText('{beat}',\"$_\");Start-Sleep -Milliseconds 25}}\nRead-Host 'Ready for you'"));
            Shows(going,"step 20");
            var record=ShellRecord.Find(records).Single(r=>r.Id==going.Id);
            check(ShellRecord.Find(records).Length>=2 && !File.ReadAllText(Directory.GetFiles(records,going.Id.ToString("N")+".json").Single()).Contains("Contoso"),"The list of running tabs holds nothing about the tenant");
            check(Wait(ShellTab.Return(record),6,"second window")==null,"A second window of the app can’t take a tab over");
            int at=0;
            Pump(()=>int.TryParse(Read(beat),out at),5,"the first steps");
            going.Dispose();
            Pump(()=>File.Exists(beat) && int.TryParse(Read(beat),out int now) && now>at+20,10,"the script to go on");
            check(true,"A script goes on after the app closes");
            var back=Wait(ShellTab.Return(record),6,"return")??throw new Exception("Not found again.");
            back.Access=Access;
            check(back.Returned && back.Spec.Name=="Dev" && back.State==ShellState.Running,"The app finds the tab again");
            Pump(()=>back.State==ShellState.Waiting,30,"the question");
            Shows(back,"Ready for you:");
            var steps=back.Screen.Text().Split('\n').Where(l=>l.StartsWith("step ")).Select(l=>int.Parse(l[5..])).ToArray();
            check(steps.SequenceEqual(Enumerable.Range(1,400)),"Nothing is missing from what it showed meanwhile");
            back.Type("ok\r");
            check(Wait(back.Over,10,"end")==ShellState.Finished,"It can be answered after coming back");
            Wait(back.End(),5,"end");

            // A flood of output: the window stays usable and the script isn't held up.
            var clock=Stopwatch.StartNew();
            long last=0,worst=0;
            var pulse=new DispatcherTimer(TimeSpan.FromMilliseconds(10),DispatcherPriority.Input,(_,_)=>{worst=Math.Max(worst,clock.ElapsedMilliseconds-last);last=clock.ElapsedMilliseconds;},Dispatcher.CurrentDispatcher);
            var flood=Open(Spec("$b=[Text.StringBuilder]::new();1..20000|%{[void]$b.Append(\"line $_ \").AppendLine('x'*60)};[Console]::Out.Write($b.ToString());'the end'"));
            last=clock.ElapsedMilliseconds;worst=0;
            Wait(flood.Over,60,"flood");
            Pump(()=>flood.Screen.Text().Contains("\nthe end"),10,"end of the flood");
            pulse.Stop();
            check(flood.Screen.Text().Contains("line 20000 ") && worst<1000,$"A flood of output never blocks the window ({worst} ms at most)");

            // Size
            shell.Type("cls\r");
            shell.Resize(60,8);
            Pump(()=>shell.Screen is {Columns:60,Rows:8},5,"new size");
            shell.Type("\"$([Console]::WindowWidth)x$([Console]::WindowHeight)\"\r");
            Shows(shell,"\n60x8");
            shell.Resize(100,20);
            Pump(()=>shell.Screen is {Columns:100,Rows:20},5,"new size");
            shell.Type("'wide '*15\r");
            Shows(shell,string.Concat(Enumerable.Repeat("wide ",15)).TrimEnd());
            check(true,"PowerShell follows the size of the panel");

            // Ending
            string temp=Path.GetTempPath();
            using(var helper=Process.GetProcessById(ShellRecord.Find(records).Single(r=>r.Id==shell.Id).Process))
            {
                Wait(shell.End(),5,"closing");
                Pump(()=>helper.HasExited,8,"the helper to end");
            }
            check(ShellRecord.Find(records).All(r=>r.Id!=shell.Id),"Closing a tab ends its PowerShell and its helper");
            foreach(var tab in new[]{task,renew,failing,coded,stopped,flood})Wait(tab.End(),5,"closing");
            Pump(()=>ShellRecord.Find(records).Length==0,32,"the last helper");
            check(true,"A waiting shell ends by itself when the app doesn’t come back");
        }
        finally
        {
            CleanUp(folder,records);
        }
    }

    // The setup sends the new IDs back over a connection of its own. Only the PowerShell in that tab may answer.
    static void HandBack(Action<bool,string> check,ShellTab tab)
    {
        var template=ScriptExport.Template("Register").Replace("\r","");
        int from=template.IndexOf("function Send-SetupResult",StringComparison.Ordinal),to=template.IndexOf("\nfunction Initialize-Graph",StringComparison.Ordinal);
        Guid tenant=Guid.NewGuid(),client=Guid.NewGuid();
        RegistrationResult? Ask(string script,Func<int> process)=>Wait(RegistrationResult.Run(tenant,pipe=>Task.FromResult(new SetupRun(process,
            tab.Run(new("App registration"){Script="param([guid]$TenantId,[string]$ResultPipe)\n$consent='Granted'\n"+template[from..to]+"\n"+script,Parameters=new(){["TenantId"]=tenant.ToString(),["ResultPipe"]=pipe}}))),default),20,"the IDs");
        check(Ask($"Send-SetupResult '{client}'",()=>tab.Process)==new RegistrationResult(tenant,client,RegistrationConsent.Granted),"A setup sends the new IDs back to the app");
        Pump(()=>tab.Free,10,"prompt");
        check(Ask("'Nothing to do'",()=>tab.Process)==null,"A setup that ends without an app says so");
        Pump(()=>tab.Free,10,"prompt");
        try{Ask($"Send-SetupResult '{client}'",()=>4);throw new Exception("Another process was believed.");}
        catch(InvalidDataException){check(true,"IDs from another program are refused");}
        Pump(()=>tab.Free,10,"prompt");
    }

    // The whole setup script in a tab, with a made-up tenant. The desktop checks write the scripts it uses.
    internal static void Handoff(Action<bool,string> check)
    {
        var folder=Directory.CreateTempSubdirectory("eeid-handoff-").FullName;
        string records=Path.Combine(folder,"tabs"),probe=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../RegistrationChecks.ps1"));
        Prepare(folder);
        try
        {
            Guid tenant=Guid.NewGuid(),client=Guid.NewGuid();
            var tab=Wait(ShellTab.Open(new("Setup",tenant,"Setup","",Guid.Empty,"","",folder){Own=true},records),25,"opening a tab");
            foreach(string mode in new[]{"New","Partial","Granted","Missing","Unknown","AdditionalGrants"})
            {
                Pump(()=>tab.Free,25,"prompt");
                var result=Wait(RegistrationResult.Run(tenant,pipe=>Task.FromResult(new SetupRun(()=>tab.Process,tab.Run(new(mode){File=probe,
                    Parameters=new(){["ProbePipe"]=pipe,["ProbeTenant"]=tenant.ToString(),["ProbeClient"]=client.ToString(),["Mode"]=mode}}))),default),30,mode);
                check(mode=="Partial"?result==null:result==new RegistrationResult(tenant,client,Enum.Parse<RegistrationConsent>(mode)),"PowerShell handoff for "+mode);
            }
            // Both teams in one answer, and the first one when the second fails.
            foreach(string mode in new[]{"Both","BothPartial"})
            {
                Pump(()=>tab.Free,25,"prompt");
                var result=Wait(RegistrationResult.Run(tenant,pipe=>Task.FromResult(new SetupRun(()=>tab.Process,tab.Run(new(mode){File=probe,
                    Parameters=new(){["ProbePipe"]=pipe,["ProbeTenant"]=tenant.ToString(),["ProbeClient"]=client.ToString(),["Mode"]=mode}}))),default,2),30,mode);
                check(result?.Client==client && (mode=="Both"?result.Help is {} help && help.Tenant==tenant && help.Client!=client:result.Help==null),"PowerShell handoff for "+mode);
            }
            Pump(()=>tab.Free,15,"prompt");
            Wait(tab.End(),5,"closing");
        }
        finally{CleanUp(folder,records);}
    }

    static string Read(string path)
    {
        // Never in the way of the script that writes it.
        try
        {
            using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            using var reader=new StreamReader(file);
            return reader.ReadToEnd();
        }
        catch(IOException){return "";}
    }
}

// The other end of a tab, without PowerShell. It speaks the real protocol over a real connection.
sealed class FakeShell:IDisposable
{
    readonly System.IO.Pipes.NamedPipeServerStream server;
    readonly ShellPipe pipe;
    internal ShellTab Tab {get;private set;}=null!;
    internal ShellSpec Spec {get;private set;}=null!;
    internal List<(ShellKind Kind,string Text)> Heard {get;}=[];
    internal bool Gone {get;private set;}

    FakeShell(System.IO.Pipes.NamedPipeServerStream server){this.server=server;pipe=new(server);}

    internal static async Task<FakeShell> Make(ShellSpec spec,ShellState state,string text)
    {
        var id=Guid.NewGuid();
        var server=new System.IO.Pipes.NamedPipeServerStream(ShellPipe.Name(id),System.IO.Pipes.PipeDirection.InOut,1,System.IO.Pipes.PipeTransmissionMode.Byte,
            System.IO.Pipes.PipeOptions.Asynchronous|System.IO.Pipes.PipeOptions.CurrentUserOnly);
        var client=new System.IO.Pipes.NamedPipeClientStream(".",ShellPipe.Name(id),System.IO.Pipes.PipeDirection.InOut,System.IO.Pipes.PipeOptions.Asynchronous|System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await Task.WhenAll(server.WaitForConnectionAsync(),client.ConnectAsync());
        var fake=new FakeShell(server){Spec=spec};
        _=Task.Run(async()=>{while(await fake.pipe.Read() is {} heard)lock(fake.Heard)fake.Heard.Add(heard);fake.Gone=true;});
        // Sending ends when the other side has read it, so both go on at once.
        var hello=fake.pipe.Send(ShellKind.Hello,new ShellHello(spec,state,DateTimeOffset.Now,spec.Columns,spec.Rows,spec.Job,null,true));
        fake.Tab=(await ShellTab.Greet(id,new(client),false))!;
        await hello;
        await fake.Show(text);
        return fake;
    }

    internal bool Has(ShellKind kind,string? text=null){lock(Heard)return Heard.Any(h=>h.Kind==kind && (text==null || h.Text==text));}
    // Never on the window's thread, because checks wait there for the message to be sent.
    internal Task Show(string text)=>Task.Run(()=>pipe.Send(ShellKind.Output,text));
    internal string Typed{get{lock(Heard)return string.Concat(Heard.Where(h=>h.Kind==ShellKind.Input).Select(h=>h.Text));}}
    // These checks answer for the script, so this process is its PowerShell.
    internal Task Say(ShellState state,ShellState? result=null)=>Task.Run(()=>pipe.Send(ShellKind.News,new ShellNews(state,"",result,true,Environment.ProcessId)));
    internal static Task Answer(string name,byte[] said)=>Task.Run(()=>
    {
        using var back=new System.IO.Pipes.NamedPipeClientStream(".",name,System.IO.Pipes.PipeDirection.Out);
        back.Connect(5000);
        back.Write(said);
    });
    internal Task Ask(int id,bool browser,params string[] scopes)=>Task.Run(()=>pipe.Send(ShellKind.Ask,new ShellAsk(id,scopes,browser)));
    internal ShellAnswer? Answered(int id){lock(Heard)return Heard.Where(h=>h.Kind==ShellKind.Answer).Select(h=>System.Text.Json.JsonSerializer.Deserialize<ShellAnswer>(h.Text)).FirstOrDefault(a=>a!.Id==id);}
    public void Dispose()=>pipe.Dispose();

    // A signed-in tenant with a name of its own.
    internal static Graph Tenant(Guid id,Guid client,string name,string domain,string person="alex")
    {
        var json=$$"""{"value":[{"id":"{{id}}","displayName":"{{name}}","tenantType":"CIAM","verifiedDomains":[{"name":"{{domain}}","isDefault":true}]}]}""";
        var directory=new Graph(new HttpClient(new Same(json)),_=>Task.FromResult("fake"),id){ConnectedClient=client,Person=(person+"-id",person+"@example.org")};
        directory.Share=(scopes,_,_)=>Task.FromResult(new ShellAnswer(0,$"token for {name}: {string.Join(' ',scopes)}",DateTimeOffset.UtcNow.AddHours(1)));
        Task.Run(()=>directory.VerifyTenant(default)).GetAwaiter().GetResult();
        return directory;
    }

    sealed class Same(string json):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK){Content=new StringContent(json,Encoding.UTF8,"application/json")});
    }
}
