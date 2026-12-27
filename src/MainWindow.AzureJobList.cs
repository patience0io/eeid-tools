using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Eeid;

// Tenant automation: the jobs made here for the connected tenant, with pause, a new rule and a new certificate.
public partial class MainWindow
{
    JobHealth[]? azureJobs;
    AzureName[]? jobHosts;
    Guid jobHost;
    string jobsProblem="";

    void ForgetJobs()
    {
        azureJobs=null;
        jobsProblem="";
        if(AutomationPage.Visibility==Visibility.Visible)DrawJobs();
    }

    void DrawJobs()
    {
        var body=AzureJobsPanel;
        body.Children.Clear();
        Heading(body,"Your jobs in Azure",0);
        if(graph==null){Words(body,"Connect a tenant to see the jobs that were set up for it.");return;}
        if(jobHosts is {Length:>1} hosts && azureUser!=null)
        {
            var labels=Labels(hosts);
            Row(body,"Azure tenant","",Pick("Azure tenant for jobs",labels.Keys,labels.FirstOrDefault(l=>l.Value.Id==jobHost.ToString()).Key,text=>{jobHost=Guid.Parse(labels[text].Id);_=LoadJobs();}));
        }
        if(azureJobs==null)
        {
            Words(body,azureUser==null?$"Sign in to Azure to see how the jobs for {graph.Tenant.Name} are doing, and to pause, change or renew them.":$"See how the jobs for {graph.Tenant.Name} are doing, and pause, change or renew them.");
            Action(Actions(body,2),azureUser==null?"Sign in and show my jobs   ↗":"Show my jobs",()=>_=LoadJobs());
        }
        else
        {
            if(azureJobs.Length==0)Words(body,$"No jobs were found for {graph.Tenant.Name}. Only jobs set up with “Set it up here” are listed. A job you just created can take a few minutes to show.");
            foreach(var job in azureJobs)JobCard(body,job);
            Action(Actions(body,2),"Refresh",()=>_=LoadJobs());
        }
        if(jobsProblem!="")Tip(body,jobsProblem,true);
    }

    static string When(DateTimeOffset time)
    {
        var local=time.ToLocalTime();
        return local.Date==DateTime.Today?$"today {local:t}":local.Date==DateTime.Today.AddDays(1)?$"tomorrow {local:t}":local.Date==DateTime.Today.AddDays(-1)?$"yesterday {local:t}":$"{local:d MMM} {local:t}";
    }

    void JobCard(StackPanel body,JobHealth job)
    {
        bool failed=job.LastStatus is "Failed" or "Suspended" or "Blocked",ends=job.CertificateEnds<DateTimeOffset.UtcNow.AddDays(30);
        var text=new StackPanel();
        var title=new WrapPanel();
        title.Children.Add(new TextBlock{Text=job.Job.Title,FontSize=16,FontWeight=FontWeights.SemiBold,Foreground=Ink,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0)});
        void Tag(string label,Tone tone){var chip=Chips.Make(label,tone);chip.Margin=new Thickness(0,0,6,0);title.Children.Add(chip);}
        Tag(job.Enabled switch{true=>"On",false=>"Paused",_=>"Not turned on"},job.Enabled==true?Tone.Good:Tone.Plain);
        if(failed)Tag("Last run failed",Tone.Bad);
        if(ends)Tag(job.CertificateEnds<DateTimeOffset.UtcNow?"Certificate ended":"Certificate ends soon",Tone.Warn);
        text.Children.Add(title);
        void Line(string line)=>text.Children.Add(new TextBlock{Text=line,Foreground=Muted,FontSize=13,Margin=new Thickness(0,4,0,0)});
        Line(string.Join("   ·   ",new[]{job.Job.Smart?"Smart group":"Display names",job.Enabled==null?"":"Runs "+job.Job.Often,job.Enabled==true && job.Next is {} next?"Next run "+When(next):"",
            job.Last is {} last?(job.LastStatus switch{"Completed"=>"Last run worked, ","Failed"=>"Last run failed, ",_=>$"Last run {job.LastStatus.ToLowerInvariant()}, "})+When(last):job.Enabled==true?"No run yet":""}.Where(t=>t!="")));
        Line($"{job.Place.SubscriptionName}   ·   {job.Place.Account}"+(job.CertificateEnds is {} end?$"   ·   Certificate until {end.ToLocalTime():d MMM yyyy}":""));
        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(14,0,0,0)};
        var main=ends && job.Enabled!=null?Action(actions,"Renew certificate",()=>_=RenewJob(job)):job.Enabled==null?Action(actions,"Continue setup   →",()=>_=ContinueJob(job)):
            Action(actions,job.Enabled==true?"Pause":"Turn back on",()=>_=SwitchJob(job));
        main.Margin=new Thickness(0,0,8,0);
        AutomationProperties.SetName(main,$"{main.Content.ToString()!.Trim('→',' ')}: {job.Job.Title}");
        var more=new Button{Style=(Style)Resources["Quiet"],Padding=new Thickness(13,9,13,9),ToolTip="More for this job",Content=new TextBlock{FontFamily=Icons,Text="\uE712",FontSize=15}};
        AutomationProperties.SetName(more,"More for "+job.Job.Title);
        var menu=new ContextMenu{Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom,PlacementTarget=more};
        void Item(string icon,string label,Action run)
        {
            var item=new MenuItem{Icon=icon,Header=label};
            item.Click+=(_,_)=>run();
            menu.Items.Add(item);
        }
        if(ends && job.Enabled is {} on)Item(on?"\uE769":"\uE768",on?"Pause":"Turn back on",()=>_=SwitchJob(job));
        Item("\uE70F",job.Job.Smart?"Change the rule…":"Change the settings…",()=>_=ChangeJob(job));
        if(!ends || job.Enabled==null)Item("\uE72C","Renew the certificate…",()=>_=RenewJob(job));
        menu.Items.Add(new Separator());
        Item("\uE8A7","Open in Azure",()=>OpenWeb(job.Place.Page(job.Job.Name)));
        Item("\uE8A7","Open its app registration in Entra",()=>OpenWeb("https://entra.microsoft.com/#view/Microsoft_AAD_RegisteredApps/ApplicationMenuBlade/~/CallAnAPI/appId/"+job.Client));
        more.ContextMenu=menu;
        more.Click+=(_,_)=>menu.IsOpen=true;
        actions.Children.Add(more);
        var row=new DockPanel();
        DockPanel.SetDock(actions,Dock.Right);
        row.Children.Add(actions);
        row.Children.Add(IconTile(job.Job.Smart?"\uE716":"\uE77B"));
        row.Children.Add(text);
        body.Children.Add(new Border{Background=System.Windows.Media.Brushes.White,BorderBrush=Edge,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(10),Padding=new Thickness(16,14,14,14),Margin=new Thickness(0,0,0,10),Child=row});
    }

    async Task<bool> JobListWork(string message,Func<CancellationToken,Task> action,string? detail=null)
    {
        if(running!=null || graph is not {} directory)return false;
        bool done=await JobBusy(message,action,text=>jobsProblem=text,detail);
        if(graph==directory && AutomationPage.Visibility==Visibility.Visible)DrawJobs();
        return done;
    }

    Task LoadJobs()=>JobListWork("Finding your jobs…",async ct=>{
        var tenant=graph!.Tenant.Id;
        if(azureUser==null)
        {
            azureUser=await AzureInBrowser(null,ct);
            jobHosts=[..(await Arm().Tenants(azureUser.Value.Tenant,ct)).Where(t=>t.Id!=tenant.ToString())];
            jobHost=display.Azure.GetValueOrDefault(tenant)?.Tenant is {} known && jobHosts.Any(h=>h.Id==known.ToString())?known:azureUser.Value.Tenant;
        }
        jobHosts??=[..(await Arm().Tenants(azureUser!.Value.Tenant,ct)).Where(t=>t.Id!=tenant.ToString())];
        if(jobHosts.All(h=>h.Id!=jobHost.ToString()))jobHost=Guid.TryParse(jobHosts.FirstOrDefault()?.Id,out var first)?first:throw new InvalidDataException("This account has no Azure tenant other than the external one.");
        azureJobs=await Jobs().Find(jobHost,jobHosts.First(h=>h.Id==jobHost.ToString()).Name,tenant,ct);
        if(graph?.Tenant.Id!=tenant)azureJobs=null;
    });

    async Task RefreshJob(JobHealth job,CancellationToken ct)
    {
        var now=await Jobs().Health(job.Place,job.Job.Name,graph!.Tenant.Id,ct);
        azureJobs=[..(azureJobs??[]).Select(j=>j==job?now:j).OfType<JobHealth>()];
    }

    async Task SwitchJob(JobHealth job)
    {
        if(graph is not {} directory || running!=null || job is not {Enabled:{} on,ScheduleName:{} schedule})return;
        if(!Confirm(directory.Tenant,on?"Pause this job?":"Turn this job back on?",on?"Pause":"Turn back on",on?$"{job.Job.Title}\n\nIt stops running until you turn it back on. A run that already started finishes.":
            $"{job.Job.Title}\n\nIt runs {job.Job.Often} again. The next run also catches up on everything that changed since."))return;
        await JobListWork(on?"Pausing the job…":"Turning the job back on…",async ct=>{
            await Jobs().Switch(job.Place,schedule,!on,ct);
            await RefreshJob(job,ct);
        });
    }

    async Task RenewJob(JobHealth job)
    {
        if(graph is not {} directory || running!=null)return;
        if(!Confirm(directory.Tenant,"Renew the job’s certificate?","Renew",$"{job.Job.Title}\n\nThe app makes a new certificate that is valid for one year, sends it to Azure and removes the old one. The job keeps running."))return;
        await JobListWork("Renewing the certificate…",async ct=>{
            var app=await directory.JobAppFor(job.Client,job.Job.Name,ct)??throw new InvalidDataException("The job’s app registration is gone. Set the job up again with Change the rule.");
            await directory.RenewJobKey(app,job.Job.Name,made=>Jobs().Upload(job.Place,job.Job.Name,made,ct),ct);
            await RefreshJob(job,ct);
        });
    }

    async Task ContinueJob(JobHealth job)
    {
        if(graph is not {} directory)return;
        JobApp? app=null;
        JobState? state=null;
        var known=job.Job with{TenantName=directory.Tenant.Name};
        if(!await JobListWork("Reading the job…",async ct=>{
            app=await directory.JobAppFor(job.Client,job.Job.Name,ct)??throw new InvalidDataException("The job’s app registration is gone. Set the job up again.");
            known=known with{Read=[..app.Asked.Where(a=>a!=known.Write)]};
            state=await Jobs().Look(job.Place,known,ct);
        }))return;
        AutomationPage.Visibility=Visibility.Collapsed;
        OpenJob(known,null,start=>(start.Place,start.App,start.State)=(job.Place,app,state));
    }

    // Opens the setup with the rule the job has now. Going through it again replaces the rule in the same job.
    async Task ChangeJob(JobHealth job)
    {
        if(graph==null)return;
        string script="";
        if(!await JobListWork("Reading the job…",async ct=>{
            script=await Jobs().Script(job.Place,job.Job.Name,ct);
            if(job.Job.Smart && customFields.Count==0)await ReadAttributes(ct,true);
        }))return;
        if(!job.Job.Smart)
        {
            StartNames(this,new());
            (names.Once,names.Hourly,names.LastFirst,names.Partial,names.HandOff)=(false,job.Job.Hourly,script.Contains("$lastFirst = $true"),script.Contains("$partial = $true"),false);
            DrawScreen();
            return;
        }
        if(ReadJobRule(script) is not {} rule){jobsProblem="This job’s rule can’t be read. It may have been edited in Azure. Build the rule again to replace it.";DrawJobs();return;}
        AutomationPage.Visibility=Visibility.Collapsed;
        ShowPage(NavGroups);
        StartSmart();
        UseSmartRule(rule);
        smart.Job=job.Job.Name;
        smart.Hourly=job.Job.Hourly;
        smart.HandOff=false;
        ShowScreen(guide!.Included.Single(s=>s.Name=="Group"));
    }

    internal sealed record JobCondition(string Attribute,string Operator,JsonElement Expected)
    {
        internal string Value=>Expected.ValueKind switch{JsonValueKind.String=>Expected.GetString()??"",JsonValueKind.True=>"true",JsonValueKind.False=>"false",JsonValueKind.Number=>Expected.GetRawText(),_=>""};
    }
    internal sealed record JobGroup(Guid Id,JobCondition[] Conditions);
    internal sealed record JobRule(bool Any,int RemoveLimit,JobGroup[] Groups);

    internal static JobRule? ReadJobRule(string script)
    {
        try
        {
            return Regex.Match(script,@"^\$rule = '(.+)' \| ConvertFrom-Json\r?$",RegexOptions.Multiline) is {Success:true} found && JsonSerializer.Deserialize<JobRule>(found.Groups[1].Value) is
                {Groups.Length:>0} rule && rule.Groups.All(g=>g.Conditions is {Length:>0})?rule:null;
        }
        catch(JsonException){return null;}
    }

    void UseSmartRule(JobRule rule)
    {
        // Several groups differ in the first value only.
        var first=rule.Groups[0].Conditions;
        smart=new(){Blank=true,New=false,Accepted=true,Any=rule.Any,Automatic=true,Limit=rule.RemoveLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)};
        string Key(string attribute)=>customFields.FirstOrDefault(f=>f.Value.Name==attribute).Key??attribute;
        smart.Lines=[..first.Select(c=>new RuleLine{Field=Key(c.Attribute),Operator=c.Operator,Value=c.Value})];
        smart.Groups=[..rule.Groups.Select(g=>new SmartTarget{Id=g.Id,Value=g.Conditions[0].Value})];
        if(rule.Groups.Length>1)
        {
            var known=SmartTemplate.All.First(t=>t.PerGroup);
            string label=smart.Lines[0].Field;
            smart.Template=known with{Title=label.StartsWith("Custom · ")?label[9..]:label,Slots=[known.Slots[0] with{Name=label.StartsWith("Custom · ")?label[9..]:label}]};
            smart.Blank=false;
        }
    }
}
