using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

public partial class MainWindow : Window
{
    Graph? graph;
    Import? file;
    string? importPath;
    Result[] rows = [];
    CancellationTokenSource? running;
    Tool SelectedTool => ScriptExport.For(Mode);
    Goal Mode => SignInPreset==null ? Goal.Provision : SignInPreset.Migration ?? throw new InvalidOperationException("Assessment only.");
    bool Assess => SignInPreset!=null;
    FlowCheck? inspected;

    public MainWindow():this(LearningStore.Open(Path.Combine(ScriptStore.LocalRoot,"new-tenant.json")),
        DisplaySettings.Open(Path.Combine(ScriptStore.LocalRoot,"window.json")))
    {
        Loaded+=async(_,_)=>{WatchVersion();await ReturnShells();};
    }

    internal MainWindow(LearningStore store,DisplaySettings? settings=null)
    {
        learning=store;
        display=settings??new(){Welcomed=WelcomeVersion,Role=Product.Full};
        UpdateField.FaxRefused=display.FaxRefused;
        InitializeComponent();
        SetupDisplay();
        SetupView();
        SetupPreferences();
        Welcome();
        SetupConnection();
        RestoreLearning();
        SetupSnapshots();
        SetupGroups();
        SetupReports();
        SetupShells();
        SetupWaiting();
        SetupWorkbench();
        GroupId.Configure(null,LookupKind.SecurityGroups);
        FlowId.Configure(null,LookupKind.UserFlows);
        SetupPermissions();
        SetupSearch();
        SetupTry();
        SetupRole();
        Operation.ItemsSource = ChangePreset.All;
        Operation.Visibility=Visibility.Collapsed;
        UpdateScript.Tag = ScriptExport.For(Goal.Update);
        MatchColumn.SelectionChanged += (_, _) => RefreshMatch();
        var original = Notice.Text;
        Operation.SelectionChanged += (_, _) =>
        {
            FlowPanel.Visibility = Assess ? Visibility.Visible : Visibility.Collapsed;
            Apply.Visibility = Federating ? Visibility.Collapsed : Visibility.Visible;
            Migration.Visibility = Visibility.Collapsed;
            Table.Columns[6].Visibility=Assess ? Visibility.Visible : Visibility.Collapsed;
            ProvisionUsername.Visibility=Assess?Visibility.Collapsed:Visibility.Visible;
            foreach (var box in new[] { Display, Given, Surname })
                ((FrameworkElement)box.Parent).Visibility = Assess ? Visibility.Collapsed : Visibility.Visible;
            for (int i = 2; i <= 5; i++) Table.Columns[i].Visibility = Assess ? Visibility.Collapsed : Visibility.Visible;
            Notice.Text = SignInPreset?.Migration switch
            {
                Goal.ToPassword => "People who had a password before keep their account. Everyone else gets a new account with a new ID, and the original is disabled. A file with only emails can be checked, not converted.",
                Goal.ToOtp => "The account keeps its ID. The person can’t use passkeys, and can go back to a password later if the account was made with one. A file with only emails can be checked, not converted.",
                _ when Federating => $"Read-only assessment. Supply ObjectId, Email and {SignInPreset!.Subject} from a trusted source. Never infer the external identifier from email. Linking requires a verified lab sign-in.",
                _ => original
            };
            Script.Content=Federating?"Save read-only PowerShell…":"Save as PowerShell…";
            if(file!=null)
            {
                file=null;
                importPath=null;
                Columns.Visibility=Visibility.Collapsed;
                FileName.Text="Choose a CSV for this method.";
                Preview.IsEnabled=Script.IsEnabled=false;
            }
            ResetPreview();
            RefreshTargets();
            Status.Text = Federating ? "Use a synthetic customer after a successful federated sign-in. Check providers to select the issuer." :
                Assess ? "The check changes nothing. You approve the conversion after it."
                : "Review account types before creating users.";
        };
        FlowId.TextChanged += (_, _) => ResetPreview();
        foreach (var box in new[] { Email, Display, Given, Surname })
            box.SelectionChanged += (_, _) => ResetPreview();
        Closed += (_, _) => { pendingSetup?.Cancel(); LeaveAzure(); };
        Closing += (_, e) =>
        {
            if (running == null)
            {
                e.Cancel = !LeaveShells();
                return;
            }
            e.Cancel = true;
            StopRunning("Stopping. Review and export results before closing.");
        };
    }

    void ResetPreview()
    {
        ResetReport();
        ResetGroups();
        ResetChanges();
        inspected = null;
        FlowStatus.Text = TargetFlow.SelectedItem!=null ? "Provider linked  ·  Verify with a test sign-in." :
            Federating ? "Check providers and choose a matching flow." : "Use the flow linked to your customer app.";
        rows = [];
        Table.ItemsSource = null;
        Summary.Text = "";
        (earlier,roomNote,switchedTo,ran)=(0,"",null,default);
        DrawCreateLeftover();
        (EmptyTitle.Text,EmptyDetail.Text)=("Your preview will appear here","Map the required columns, then check the file or save a script.");
        Export.IsEnabled = false;
        DrawApply();
        Step.Text = "01   /   IMPORT & MAP";
        Preview.Content = graph == null ? "Validate file" : "Check directory";
        CheckScreen();
    }

    void Back(object sender, RoutedEventArgs e)
    {
        if(ReturnFromEmails())return;
        CloseGuide();
        var client=returnToClient;
        var created=createdGroup;
        createdGroup=null;
        returnToClient=null;
        GroupBack.Content="←  Back";
        ReportPage.Visibility=Visibility.Collapsed;
        ReportId.Clear();
        AutomationPage.Visibility = Visibility.Collapsed;
        Connection.IsEnabled = true;
        if (GroupPage.Visibility == Visibility.Visible)
        {
            GroupPage.Visibility = Visibility.Collapsed;
            ClearGroups();
        }
        if (UpdatePage.Visibility == Visibility.Visible)
        {
            UpdatePage.Visibility = Visibility.Collapsed;
            ClearUpdateFile();
        }
        ResetPreview();
        Home.Visibility = Visibility.Visible;
        if(refreshNeeded && OnWorkbench(currentPage)) ShowPage(currentPage);
        Workflow.Visibility = Visibility.Collapsed;
        Operation.SelectedIndex=-1;
        file = null;
        importPath=null;
        FileName.Text = "UTF-8 with headers  •  Leave passwords out of the file.";
        Script.IsEnabled = Preview.IsEnabled = false;
        Columns.Visibility = Visibility.Collapsed;
        Status.Text = "Ready";
        if(client!=null)ReturnToAccess(client,created);
    }

    void Start(object sender, RoutedEventArgs e)
    {
        if(sender==OpenConversion)StartConversion();
        else StartCreate();
    }

    void SaveUserTemplate(object sender,RoutedEventArgs e)
    {
        const string name="convert-users.csv";
        var dialog=new SaveFileDialog { FileName=name, Filter="CSV|*.csv" };
        if (dialog.ShowDialog(this)!=true) return;
        try {
            using var reader=new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream(name)!);
            File.WriteAllText(dialog.FileName,Federating?SignInPreset!.Sample:reader.ReadToEnd());
            Status.Text="Template saved. Enter your own records before importing.";
        } catch (Exception) { Status.Text="Cannot save template. Check folder permissions."; }
    }

    void Details(object sender, RoutedEventArgs e)
    {
        if (graph == null) ShowConnection(0);
        else ShowNotice("Connected external tenant",$"{TenantName.Text}\n{TenantId.Text}\nDefault issuer    {graph.Tenant.Issuer}");
    }

    void SwitchConnection(object sender,RoutedEventArgs e) => ShowConnection(0);

    async void ToggleConnection(object sender, RoutedEventArgs e)
    {
        if (graph is {} leaving)
        {
            if(!await LeaveTenant(leaving))return;
            graph = null;
            SetAccess(false);
            RestoreLearning();
            ClearDiscovery();
            UpdateScriptFolder();
            ClearInventory();
            GroupId.Clear();
            SwitchTenant.Visibility=Visibility.Collapsed;
            ConfigurePickers();
            TenantName.Text = "No tenant connected";
            TenantId.Text = "Offline validation available";
            Connection.Content = "Connect tenant";
            ResetPreview();
            TenantChangedInGuide(true);
            UpdateAccess();
            DrawShells();
            Log.Info("Tenant","Disconnected");
            Status.Text = "Disconnected. Browser sign-in sessions may remain active.";
        }
        else ShowConnection(0);
    }

    // How long the last task took.
    TimeSpan lastTook;
    // How long the runs with the current list took together.
    RunTime ran;

    // False when something went wrong that the task itself didn't explain.
    internal async Task<bool> Busy(string message, Func<CancellationToken, Task> action, string? detail=null, string? stop=null, string? stopped=null, string? log=null)
    {
        using var source = new CancellationTokenSource();
        bool good=true;
        // A title with a name in it doesn't go into the log. Whoever shows one says what to write instead.
        string task=log??Log.Plain(message).TrimEnd('…');
        if(task=="")task="A task";
        var clock=System.Diagnostics.Stopwatch.StartNew();
        Exception? wrong=null;
        Log.Info("Task",task);
        running = source;
        StartWait(message,detail,stop);
        Status.Text = message;
        SwitchTenant.IsEnabled = Connection.IsEnabled = Body.IsEnabled = false;
        AccessDialog.IsEnabled=FlowDialog.IsEnabled=ThemeDialog.IsEnabled=ModernDialog.IsEnabled=false;
        try { await action(source.Token); }
        catch (Exception) when (source.IsCancellationRequested) { Status.Text = stopped??"Stopped. Recheck the directory before applying changes."; }
        // Never true. It only keeps the error for the log, and one of the lines below handles it.
        catch (Exception error) when (error is not OperationCanceledException && (wrong=error)==null) { }
        catch (OperationCanceledException) { Status.Text = "Stopped. Recheck the directory before applying changes."; }
        catch (Microsoft.Identity.Client.MsalException) { good=false; Status.Text = "Sign-in failed. Verify the client ID, localhost redirect and delegated admin consent."; }
        catch (GraphError error) { good=false; Status.Text = $"Tenant verification failed ({error.Status}). Check tenant ID, CIAM type, permissions and default domain. Reconnect."; }
        catch (Exception) { good=false; Status.Text = "Operation interrupted. Verify connectivity and check the directory again before proceeding."; }
        finally
        {
            lastTook=clock.Elapsed;
            string end=$"{task}  {(source.IsCancellationRequested?"stopped":good?"ended":"failed")} after {RunTime.Said(clock.Elapsed)}. {Log.Plain(Status.Text)}".TrimEnd();
            if(good)Log.Info("Task",end);else Log.Error("Task",end+(wrong==null?"":"\n"+Log.Why(wrong)+"\n"+wrong.StackTrace));
            running = null;
            EndWait();
            Body.IsEnabled = Connection.IsEnabled = SwitchTenant.IsEnabled = true;
            AccessDialog.IsEnabled=FlowDialog.IsEnabled=ThemeDialog.IsEnabled=ModernDialog.IsEnabled=true;
            UpdateAccess();
            if(AccessDialog.Visibility==Visibility.Visible)AccessFeedback.Text=Status.Text;
            FlowFeedback.Text=ModernFeedback.Text=Status.Text;
        }
        return good;
    }

    // False when the sign-in went wrong. Stopping it is not a problem.
    internal async Task<bool> SignIn(Guid tenant, Guid client,bool help,Button? page=null)
    {
        // A tenant that a PowerShell tab uses is signed in already. Connecting again to the one on the page asks again, for example for new permissions.
        bool known=connections.TryGetValue((tenant,client),out var open) && open!=graph;
        string? name=SavedProfiles().FirstOrDefault(p=>p.TenantId==tenant && p.ClientId==client)?.Name;
        return await Busy(known?$"Switching to {PlaceName(open!)}…":"Checking the tenant…", log:known?"Switching to another tenant":null, action:async ct =>
        {
            if(!known)BrowseToSignIn(name);
            if(known)await open!.VerifyTenant(ct);
            var verified = known ? open! : await Connecting(tenant, client, ct);
            OnBrowser(null);
            ct.ThrowIfCancellationRequested();
            UseDirectory(verified,help);
            if(page!=null)ShowPage(page);
            if(Home.Visibility==Visibility.Visible && (!helpDesk || OnWorkbench(currentPage))) await ReadInventory(ct);
            else if(guide!=null){await ReadInventory(ct);DrawScreen();}
            else if(UpdatePage.Visibility==Visibility.Visible || GroupPage.Visibility==Visibility.Visible) await ReadAttributes(ct,false);
        },stopped:"Sign-in canceled. Nothing was changed.");
    }

    // The bottom of the window says the same, for people who read there.
    void BrowseToSignIn(string? name)
    {
        Status.Text="Complete sign-in in your browser…";
        Browse("Sign in using your browser",$"Choose the account you use to manage {name??"this tenant"}.","Cancel sign-in");
    }

    internal void UseDirectory(Graph verified,bool help=false)
    {
        bool switching=graph!=null;
        if (graph!=null)
        {
            GroupId.Clear();
            foreach (var picker in new[]{GroupId,ReportId,FlowId})
            {
                picker.InvalidateChoices();
                picker.Clear();
            }
        }
        graph=verified;
        Log.Hide(verified.Tenant.Name,verified.Tenant.Issuer,verified.Tenant.Issuer.Split('.')[0],verified.Person.Name);
        Log.Info("Tenant",$"Connected to {verified.Tenant.Id} with app {verified.ConnectedClient}{(help?", Help desk":"")}");
        Remember(verified);
        hiddenAccess.Clear();
        refusedAccess.Clear();
        bool changed=SetAccess(help);
        if(helpDesk && (snap.Task!=SnapshotTask.None || reset.Goal!=ResetGoal.None || AutomationPage.Visibility==Visibility.Visible))Back(this,new());
        RestoreLearning();
        ClearDiscovery();
        UpdateScriptFolder();
        ClearInventory(clearMappings:switching);
        ConfigurePickers();
        TenantName.Text = graph.Tenant.Name;
        TenantId.Text = graph.Tenant.Id.ToString();
        Connection.Content = "Disconnect";
        SwitchTenant.Visibility=Visibility.Visible;
        ResetPreview();
        TenantChangedInGuide(switching);
        UpdateAccess();
        DrawShells();
        Status.Text = $"Verified external tenant  •  Default issuer    {graph.Tenant.Issuer}";
    }

    async void Choose(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "CSV files|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        LoadUsers(dialog.FileName);
    }

    internal async void LoadUsers(string path)
    {
        ResetPreview();
        file=null;
        importPath=null;
        fileIssue=null;
        Script.IsEnabled = Preview.IsEnabled = false;
        Columns.Visibility = Visibility.Collapsed;
        FileName.Text = Path.GetFileName(path);
        await Busy("Reading file…", async ct =>
        {
            Import read;
            try { read = await Task.Run(() => Import.Read(path), ct); }
            catch (Exception error) when(!ct.IsCancellationRequested) { Status.Text = fileIssue = Import.Explain(error); return; }
            if(graph!=null && inventory==null && customFields.Count==0 && !Assess)await ReadAttributes(ct,false);
            UseUsers(read,path);
            Status.Text = guide==null?$"{read.Records.Count:N0} records loaded. Review the mappings. * Required":read.Records.Count==1?"1 row loaded.":$"{read.Records.Count:N0} rows loaded.";
        });
        DrawScreen();
    }

    void UseUsers(Import users,string? path)
    {
        file=users;
        void Populate(ComboBox box, params string[] aliases)
        {
            box.ItemsSource = new[] { "— Not in this file —" }.Concat(users.Headers);
            box.SelectedIndex = Array.FindIndex(users.Headers,
                h => aliases.Contains(h.Replace(" ", ""), StringComparer.OrdinalIgnoreCase)) + 1;
        }
        Populate(Email, "email", "mail", "emailaddress");
        Populate(Display, "displayname", "fullname");
        Populate(Given, "givenname", "firstname");
        Populate(Surname, "surname", "lastname");
        MatchExtras(reset:true);
        importPath=path;
        Columns.Visibility = Visibility.Visible;
        Script.IsEnabled = Preview.IsEnabled = true;
    }

    // One person chosen in the app has no file yet. The script needs it, so it is saved beside the script or journal.
    internal string SaveList(string beside)
    {
        if(file?.Bytes is not {} bytes)return importPath!;
        var path=Path.ChangeExtension(beside,".csv");
        if(File.Exists(path) && !File.ReadAllBytes(path).SequenceEqual(bytes))throw new InvalidDataException($"{Path.GetFileName(path)} already exists. Choose another name.");
        File.WriteAllBytes(path,bytes);
        return path;
    }

    int[] Indexes => [Email.SelectedIndex - 1, Display.SelectedIndex - 1, Given.SelectedIndex - 1, Surname.SelectedIndex - 1];

    Result[] Mapped()
    {
        var i = Indexes;
        var mapped=file!.Map(i[0], i[1], i[2], i[3], Assess, Extras());
        if(!Assess && create.Later)
            for(int n=0;n<mapped.Length;n++)if(mapped[n].Person.AccountType=="EmailOTP")mapped[n]=mapped[n] with{Person=mapped[n].Person with{Later=true}};
        return mapped;
    }

    async void Check(object sender, RoutedEventArgs e)
    {
        ResetPreview();
        try
        {
            if(Federating)
            {
                rows=Federation.Map(file!,Indexes[0],SignInPreset!);
                Step.Text="02   /   READ-ONLY PILOT";
                await CheckPilot();
                return;
            }
            rows = Mapped();
        }
        catch (InvalidDataException error) { Status.Text = error.Message; return; }
        Step.Text = "02   /   PREVIEW";
        if (graph == null)
        {
            ShowRows();
            Status.Text = "The file looks fine. Connect a tenant to check people against it, or save a script to run yourself.";
            return;
        }
        SkipCreated();
        SkipSwitched();
        await Process(false);
    }

    void ShowRows()
    {
        Table.ItemsSource = rows;
        Table.Items.Refresh();
        Summary.Text = string.Join("    •    ", rows.GroupBy(r => r.Status).Select(g => $"{g.Count():N0} {g.Key}"));
        Export.IsEnabled = rows.Length > 0;
    }

    internal async Task Process(bool apply)
    {
        Apply.IsEnabled = false;
        var directory = graph!;
        await Busy(apply?"Creating accounts…":"Checking people…", async ct =>
        {
            try { await directory.ProvisioningAccess(Mode, apply, ct, Assess?null:Extras(),!Assess && rows.Any(r=>r.Person.Later)); }
            catch(InvalidDataException issue) { Status.Text = issue.Message; return; }
            if (Assess)
            {
                if (!Guid.TryParse(FlowId.Text, out var flow) || flow == Guid.Empty) { Status.Text = "Select a user flow or paste its object ID."; return; }
                try { inspected = await directory.InspectFlow(flow, Mode, ct); }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    Status.Text = "Check the flow ID, IdentityProvider.Read.All, EventListener.Read.All and your directory role.";
                    return;
                }
                FlowStatus.Text = inspected.Summary + (inspected.Matches ? " • Target matches" : " • Check target");
            }
            if(!Assess && !apply && rows.Any(r=>r.Person.AccountType=="Password"))
                recovery=await directory.RecoveryReview(ct);
            var verb = apply ? "Creating accounts" : "Checking people";
            Status.Text = verb + "…";
            if(apply) refreshNeeded=true;
            int most=apply?CreateTurn:int.MaxValue;
            using var record=apply && file!=null && rows.Length>=Bulk.From?new RunFile(Scripts.Runs,"create",file.Digest,CreateKey(),directory.Tenant.Id):null;
            var runner=new Runner(directory, inspected){Reading=Paced("Reading everyone in the tenant"),
                Saved=apply?r=>{if(r.Status is "Created" or Runner.Half)record?.Add(r.Person.Record,r.Status,r.Id);}:null};
            Outcome outcome;
            Awake.Keep(true);
            try { outcome=await runner.Run(rows, apply, Paced(verb), ct, most); }
            finally { Awake.Keep(false); }
            if(!apply && !Assess && !ct.IsCancellationRequested)await LearnRoom(directory,rows.Count(r=>r.Status=="Ready"),ct);
            if(apply && rows.All(r=>r.Status!="Ready"))record?.Finish();
            ran=apply?ran+outcome.Time:default;
            LogResult(rows.Select(r=>r.Status));
            ShowRows();
            if(guide!=null && !Assess && HasPasswords && !apply)
                GuideHosted.Text=CreateHint()+"\nPassword recovery: "+recovery;
            bool convert = Assess && inspected?.Matches==true && !ct.IsCancellationRequested && !outcome.Halted && rows.Any(CanConvert);
            // One person who can't be checked doesn't hold up the others. Someone who is ready is looked at again right before.
            bool create = !Assess && rows.Any(r => r.Status == "Ready") && (apply || !ct.IsCancellationRequested && !outcome.Halted);
            DrawApply(create,convert);
            DrawCreateLeftover(apply);
            string lost=record?.Broken==true?" The app couldn’t keep a record of this run, so export the results.":"";
            Status.Text = outcome.Halted ? outcome.Why
                : ct.IsCancellationRequested ? apply ? "Stopped. Continue here, or later with the same file."+lost : "Stopped. Check the file again to continue."
                : convert ? "Nothing has changed yet. Only the people who can be converted go ahead."
                : Assess ? "Check only. A conversion needs a matching flow and a verified ObjectId and email on every row."
                : apply && create ? "The first ones are created. Look at them in Entra, then create the others."+lost
                : apply ? "Run complete. Export results before changing the file or leaving this tool."+lost
                : create ? "Only Ready records can be created. All other rows will be skipped."
                : "No eligible run. Resolve any directory errors or correct the file and check again.";
        },apply?KeepOpen:null);
    }

    async void StartConversion(object sender, RoutedEventArgs e)
    {
        if (!Migration.IsEnabled || !Assess || graph is not {} directory || inspected==null || importPath==null && file?.Bytes==null) return;
        if (StartShell==null && !PowerShellHost.Available().Any())
        {
            Status.Text=PowerShellHost.Help;
            return;
        }
        // Only those who need a new account. The others are converted on this page.
        var fresh=rows.Where(r=>r.Status==Switcher.Fresh && CanConvert(r)).ToArray();
        if(fresh.Length==0)return;
        var people=fresh.SelectMany(r=>new[]{r.Person.Email,r.Id?.ToString()??r.Person.SourceObjectId?.ToString()??""}).Where(p=>p!="").ToArray();
        if(Overlaps(directory,people))return;
        var tenant=directory.Tenant;
        bool password=Mode==Goal.ToPassword;
        string title="Convert "+HowMany(fresh.Length);
        if (!Ask("Start this conversion?",$"{tenant.Name}\n{tenant.Id}\n\n{SelectedTool.Title}  ·  {HowMany(fresh.Length)}\n\n"+
            "These people get a new account with a new ID. Check first that every app can handle that.\n\n"+
            "It runs in a PowerShell tab at the bottom, signed in as you. Check the plan there and type the confirmation. Nothing changes before that, and you can keep using the app.\n\n"+
            (password?"First choose where to keep the journal. It records every step, and a copy of your list is saved beside it. You need both to finish or undo the conversion.":
                "First choose where to keep the journal. It records every step. Keep it private."),
            "Save journal and start…")) return;
        var save=new SaveFileDialog { Filter="Conversion journal|*.jsonl", FileName=$"conversion-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl" };
        if (save.ShowDialog(this)!=true) return;
        if (File.Exists(save.FileName)) { Status.Text="Choose an unused journal name."; return; }
        try
        {
            // Everyone else on the list stays out of the script.
            if(fresh.Length<rows.Length){file=Import.Make(file!.Headers,[..fresh.Select(r=>file.Records[r.Person.Record-1])]);importPath=null;}
            var list=KeepList(save.FileName);
            var script=ScriptExport.Build(Mode,tenant.Id,file,Indexes,inspected.Id);
            int rowsBefore=fresh.Length;
            ResetPreview();
            string busy=$"Converting {HowMany(rowsBefore)}";
            Dictionary<string,string?> parameters=new(){["Csv"]=list,["Apply"]=null,["Journal"]=save.FileName};
            // Entra refused these although they look like accounts that can keep their ID, so the script shouldn't try that again.
            if(RefusedRecords(fresh) is {Length:>0} refused)parameters["NewAccount"]=refused;
            (EmptyTitle.Text,EmptyDetail.Text)=(busy,"Go on in PowerShell below. It shows the plan and asks before it changes anything.");
            var ended=await RunInTab(directory,title,script,parameters,people);
            var (said,next)=ConversionResult(ended,save.FileName,password);
            // By now the pages may show another tenant, or another list.
            if(EmptyTitle.Text==busy)(EmptyTitle.Text,EmptyDetail.Text)=(said,next);
            if(ended!=null && graph==directory)Status.Text=said+". "+next;
        }
        catch (InvalidDataException error) { Status.Text=error.Message; }
        catch (Exception) { Status.Text="The conversion couldn’t be started. Save the script and run it yourself."; }
    }

    // Their places in the list that the script gets.
    internal static string RefusedRecords(Result[] fresh)=>string.Join(',',fresh.Select((r,i)=>(r,i)).Where(p=>p.r.Detail.StartsWith(Switcher.Refused,StringComparison.Ordinal)).Select(p=>p.i+1));

    // What the page says afterwards. The journal decides, because a script can also end in the middle.
    internal static (string Title,string Detail) ConversionResult(ShellState? ended,string journal,bool password)
    {
        if(ended==null)return ("The conversion didn’t start","PowerShell couldn’t be opened. Nothing was changed.");
        (int done,int all)=(0,0);
        try{if(File.Exists(journal))(done,all)=ConversionJournal.Count(journal);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){return ("The script has ended","The journal can’t be opened. PowerShell below shows the result.");}
        if(all==0)return ("Nobody was converted","The script ended before it changed anything. PowerShell below says why.");
        if(done<all)return ($"{done:N0} of {HowMany(all)} converted","The script stopped before the end. PowerShell below and the journal show where. Check those accounts before you go on.");
        return (done==1?"1 person was converted":$"{done:N0} people were converted",password?
            "They choose Forgot password? to set a password. To add their groups or go back, choose Finish or undo a conversion at the start of this setup.":
            "Sign in as one of them with an emailed code to make sure it works.");
    }

    async void Execute(object sender, RoutedEventArgs e)
    {
        if (Assess && Apply.IsEnabled) { await ConvertHere(); return; }
        if (Assess || graph == null || !Apply.IsEnabled || Overlaps(graph,rows.Select(r=>r.Person.Email))) return;
        if(NamesBlocked && guide!=null){ShowScreen(guide.Included.Single(s=>s.Name=="Columns"));return;}
        var tenant = graph.Tenant;
        int all=rows.Count(r => r.Status == "Ready"),count=Math.Min(all,CreateTurn);
        var review=ProvisionReview(count<all?[..rows.Where(r=>r.Status=="Ready").Take(count)]:rows,recovery,Extras().Select(DetailName),Usernames==null);
        string first=count<all?"the first ":"";
        if(!Confirm(tenant,$"Create {first}{count:N0} accounts?",$"Create {first}{count:N0} accounts",
            count<all?OthersWait+"\n\n"+review.Message:review.Message+HowLong(count,rows.Any(r=>r.Status=="Ready" && r.Person.Later)?2:1),roomNote==""?review.Risks:[roomNote,..review.Risks]))return;
        await Process(true);
    }

    bool ShowNotice(string title,string message,string? action=null)
    {
        var body=new StackPanel{Margin=new Thickness(24,20,24,22)};
        var dialog=new Window{Title=title,Owner=this,ShowInTaskbar=false,Width=530,
            WindowStartupLocation=WindowStartupLocation.CenterOwner,SizeToContent=SizeToContent.Height,
            ResizeMode=ResizeMode.NoResize,FontFamily=FontFamily,FontSize=14,Foreground=Foreground,
            Background=System.Windows.Media.Brushes.White,Content=body};
        body.Children.Add(new TextBlock{Text=action==null?"TENANT DETAILS":"PLEASE CONFIRM",Style=(Style)Resources["Label"]});
        body.Children.Add(new TextBlock{Text=title,Style=(Style)Resources["Title"],TextWrapping=TextWrapping.Wrap});
        body.Children.Add(new Border{Background=(System.Windows.Media.Brush)Resources["TenantHighlight"],
            CornerRadius=new CornerRadius(8),Padding=new Thickness(14),Margin=new Thickness(0,14,0,18),
            Child=new ScrollViewer{MaxHeight=320,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Content=new TextBlock{Text=message,LineHeight=21,TextWrapping=TextWrapping.Wrap}}});
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button{Content=action==null?"Close":"Cancel",Style=(Style)Resources["Quiet"],IsCancel=true};
        buttons.Children.Add(cancel);
        if(action!=null)
        {
            var proceed=new Button{Content=action,Style=(Style)Resources[typeof(Button)],Margin=new Thickness(10,0,0,0)};
            proceed.Click+=(_,_)=>dialog.DialogResult=true;
            buttons.Children.Add(proceed);
        }
        body.Children.Add(buttons);
        dialog.Loaded+=(_,_)=>cancel.Focus();
        FitDialog(dialog);
        return dialog.ShowDialog()==true;
    }

    void SavePeopleScript(object sender,RoutedEventArgs e){if(Federating)SavePilot();else SaveScript(sender,e);}

    // The last button of a tool names the action. When it can’t be used yet, its tooltip says why.
    void DrawApply(bool create=false,bool convert=false)
    {
        // A page is locked while it checks, so a button there can’t be asked whether it is ready.
        Apply.IsEnabled=create;
        Migration.IsEnabled=false;
        bool told=guide!=null && !this.create.One && Made.Length>0 && !create;
        TellCustomers.Visibility=told?Visibility.Visible:Visibility.Collapsed;
        if(!Assess)Apply.Visibility=told?Visibility.Collapsed:Visibility.Visible;
        else if(!Federating)DrawConvert(convert);
        if(told)DrawScreen();
        if(Assess)return;
        int ready=rows.Count(r=>r.Status=="Ready"),turn=CreateTurn;
        Apply.Content=!create?"Create accounts   →":turn<ready?$"Create the first {turn}   →":Made.Length>0?Counted("Create the other",ready,"account")+"   →":Counted("Create",ready,"account")+"   →";
        Apply.ToolTip=create?null:graph==null?ConnectFirst:"Nobody on this list is ready to be created.";
    }

    const string ConnectFirst="Connect a tenant first.";
    internal static string Counted(string verb,int count,string one,string? many=null)=>$"{verb} {count:N0} {(count==1?one:many??one+"s")}";

    void SaveScript(object sender, RoutedEventArgs e)
    {
        var tool = sender==GroupScript ? ScriptExport.For(Goal.Reconcile) : (sender as Button)?.Tag as Tool ?? SelectedTool;
        try
        {
            Guid.TryParse(FlowId.Text, out var flow);
            var script = tool.Input == ScriptInput.Report ? ScriptExport.Build(tool.Id,graph?.Tenant.Id,reportId:ReportTarget(false),days:ReportDays)
                : tool.Input == ScriptInput.Configuration ? ScriptExport.Build(tool.Id,graph?.Tenant.Id,areas:Chosen & Areas.All)
                : tool.Input == ScriptInput.Group ? ScriptExport.Build(tool.Id, graph?.Tenant.Id, group:GroupSettings())
                : tool.Id == Goal.Update
                ? ScriptExport.Build(tool.Id, graph?.Tenant.Id, updateFile, updates: CurrentMap())
                : ScriptExport.Build(tool.Id, graph?.Tenant.Id, file, Indexes, flow,more:tool.Id==Goal.Provision?Extras():null,later:tool.Id==Goal.Provision && create.Later && HasCodes);
            var dialog = ScriptDialog(tool.FileName);
            if (dialog.ShowDialog(this) != true) return;
            string? list=tool.Input is ScriptInput.Users or ScriptInput.FlowUsers?SaveList(dialog.FileName):null;
            File.WriteAllText(dialog.FileName, script);
            Status.Text = $"Saved {tool.Title}. Review the usage instructions at the top of the script before running it in PowerShell 7.4+.";
            ScriptSaved(dialog.FileName,("Csv",list));
        }
        catch (InvalidDataException error) { Status.Text = error.Message; }
        catch (Exception) { Status.Text = "Unable to export script. Check folder access."; }
    }

    void Save(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = $"eeid-{DateTime.Now:yyyyMMdd-HHmmss}.csv", Filter = "CSV files|*.csv" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            using var writer = new StreamWriter(dialog.FileName);
            if(Federating)
            {
                writer.WriteLine("Record,Target,Status,Observation");
                foreach(var row in rows)writer.WriteLine($"{row.Person.Record},{SignInPreset!.Kind},{row.Status},\"{row.Detail.Replace("\"","\"\"")}\"");
            }
            else Import.Report(writer, graph?.Tenant.Id, rows, inspected);
            Status.Text = "Report saved. Match record numbers to the original CSV, starting at 1 after the header.";
        }
        catch (Exception) { Status.Text = "Cannot save report. Choose a writable folder and close any open copy."; }
    }
}
