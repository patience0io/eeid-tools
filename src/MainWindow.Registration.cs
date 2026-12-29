using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;

namespace Eeid;

public partial class MainWindow
{
    string? registrationPath;
    string? savedRegistration;

    internal static string RegistrationCommands(string path)
    {
        return "Set-Location -LiteralPath "+PowerShellHost.Quote(Path.GetDirectoryName(path)!)+Environment.NewLine+
            "& "+PowerShellHost.Quote(@".\"+Path.GetFileName(path))+" -TenantId (Read-Host 'External tenant ID') -Guided";
    }

    void ShowRegistrationFile()
    {
        var host=PowerShellHost.Available().FirstOrDefault();
        ShellSource.Text=host?.Label??"PowerShell 7.4+ not found";
        ShellSource.ToolTip=host?.Executable??PowerShellHost.Help;
        if(savedRegistration!=RegistrationScript() || !File.Exists(registrationPath))
            registrationPath=savedRegistration=null;
        bool saved=registrationPath!=null;
        SetupLocationLabel.Text=saved?"SAVED SCRIPT":"RUNNING SAVES A COPY IN";
        SetupLocation.Text=registrationPath??Scripts.Folder(null);
        SavedSetup.Visibility=saved?Visibility.Visible:Visibility.Collapsed;
        SetupCommands.Text=saved?RegistrationCommands(registrationPath!):"";
        ManualSetup.IsExpanded=false;
    }

    internal void WriteRegistration(string path,bool automatic)
    {
        if(!Path.GetExtension(path).Equals(".ps1",StringComparison.OrdinalIgnoreCase) || !Scripts.CanSave(path,null))
            throw new InvalidDataException("Choose a .ps1 file in the offline folder or outside the local store.");
        var script=RegistrationScript();
        using(var stream=new FileStream(path,automatic?FileMode.CreateNew:FileMode.Create,FileAccess.Write,FileShare.None))
            stream.Write(Encoding.UTF8.GetBytes(script));
        savedRegistration=script;
        registrationPath=path;
        ShowRegistrationFile();
        LoginError.Text="";
    }

    void SaveRegistration(object sender,RoutedEventArgs e)
    {
        try
        {
            var dialog=ScriptDialog(RegistrationFile,unbound:true);
            if(dialog.ShowDialog(this)!=true)return;
            WriteRegistration(dialog.FileName,false);
            SetupLocation.BringIntoView();
        }
        catch(InvalidDataException ex){LoginError.Text=ex.Message;}
        catch(Exception){LoginError.Text="Unable to save the script. Check folder access.";}
    }

    void RevealSetup(object sender,RoutedEventArgs e)
    {
        if(registrationPath==null)return;
        try
        {
            var folder=Path.GetDirectoryName(registrationPath)!;
            using var process=System.Diagnostics.Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe"))
                {ArgumentList={folder}});
        }
        catch(Exception){LoginError.Text="Could not open the folder. Copy the path and open it in File Explorer.";}
    }

    internal FileStream LockRegistration()
    {
        if(registrationPath==null)throw new InvalidDataException("Save your script again.");
        var locked=new FileStream(registrationPath,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            var expected=Encoding.UTF8.GetBytes(RegistrationScript());
            if(locked.Length!=expected.Length || !File.ReadAllBytes(registrationPath).SequenceEqual(expected))
                throw new InvalidDataException("The saved script changed. Review it separately or save a fresh copy before running.");
            return locked;
        }
        catch {locked.Dispose();throw;}
    }

    CancellationTokenSource? pendingSetup;
    RegistrationResult? registered;

    void StopWaiting()
    {
        pendingSetup?.Cancel();
        pendingSetup=null;
        LaunchSetup.Content="Run in PowerShell";
        ConsentChoice.IsEnabled=Existing.IsEnabled=DialogNext.IsEnabled=LaunchSetup.IsEnabled=ExportSetup.IsEnabled=SetupTenant.IsEnabled=true;
    }

    internal void ReadyToConnect(RegistrationResult result,string message)
    {
        registered=result;
        ShowConnection(0);
        Profiles.SelectedIndex=0;
        ProfileName.Clear();
        Target.Text=result.Tenant.ToString();
        ClientId.Text=result.Client.ToString();
        RegistrationHeading.Text=result.Consent==RegistrationConsent.New?"APP REGISTERED   /   FINISH ACCESS":"APP REUSED   /   FINISH ACCESS";
        ConsentPrompt.Visibility=result.CanPrompt?Visibility.Visible:Visibility.Collapsed;
        ConsentNote.Text=result.AccessNote;
        RegistrationMessage.Text=message;
        DialogNext.Focus();
    }

    void ReviewAccess(object sender,RoutedEventArgs e)
    {
        if(registered!=null)ShowConnection(Array.IndexOf(teamSetup==TeamSetup.One?scriptSteps:Steps,Stage.Protect));
    }

    async void RequestConsent(object sender,RoutedEventArgs e)
    {
        if(registered is not {CanPrompt:true} result)return;
        if(!ReadIds(out var tenant,out var client) || tenant!=result.Tenant || client!=result.Client)
        {
            LoginError.Text="The IDs changed. Return to the access checklist to restore the reviewed registration before requesting consent.";
            return;
        }
        await PromptAndConnect(result);
    }

    async Task PromptAndConnect(RegistrationResult result)
    {
        using var waiting=new CancellationTokenSource(TimeSpan.FromMinutes(5));
        pendingSetup=waiting;
        DialogNext.IsEnabled=Existing.IsEnabled=false;
        DialogBack.Content="Use manual setup";
        DialogScroll.ScrollToTop();
        RegistrationMessage.Text=teamHelp is {CanPrompt:true} && teamSetup==TeamSetup.Both?"1 of 2: approve the permissions for administrators in your browser. The page for the help desk opens after that.":"Review tenant-wide consent in your browser as a Global Administrator. Sign-in will start after approval.";
        bool approved=false;
        try
        {
            approved=await result.Prompt(Requested,uri=>
            {
                using var browser=System.Diagnostics.Process.Start(new ProcessStartInfo(uri.AbsoluteUri){UseShellExecute=true});
            },waiting.Token,teamSetup==TeamSetup.Both?"Return to the app. The page for the help desk is next.":"Return to the app. Microsoft sign-in will open for your operator account.");
        }
        catch(OperationCanceledException) { }
        catch(Exception) { /* A blocked browser or unavailable loopback listener can use the portal path. */ }
        if(pendingSetup!=waiting)return;
        StopWaiting();
        DialogBack.Content="Cancel";
        if(approved)
        {
            if(teamSetup==TeamSetup.Both)
            {
                await ApproveHelp();
                if(registered==null)return;
            }
            await ConnectEnteredIds();
        }
        else RegistrationMessage.Text="Consent was not confirmed. Retry the prompt or review access and grant consent manually in Entra. Keep this registration.";
    }

    async void RunRegistration(object sender,RoutedEventArgs e)
    {
        if(!LaunchSetup.IsEnabled)return;
        if(!Guid.TryParse(SetupTenant.Text.Trim(),out var id) || id==Guid.Empty)
        {
            LoginError.Text="Enter the external tenant ID from Entra Overview to run the setup script.";
            SetupTenant.Focus();
            return;
        }
        using var waiting=new CancellationTokenSource();
        pendingSetup=waiting;
        bool prompt=AskAdmin.IsChecked==true;
        DialogNext.IsEnabled=LaunchSetup.IsEnabled=ExportSetup.IsEnabled=SetupTenant.IsEnabled=false;
        ConsentChoice.IsEnabled=false;
        RegistrationResult? result;
        try
        {
            LoginError.Text="";
            ShowRegistrationFile();
            if(registrationPath==null)
            {
                string name=Path.GetFileNameWithoutExtension(RegistrationFile)+"-"+Guid.NewGuid().ToString("N")[..8]+".ps1";
                WriteRegistration(Path.Combine(Scripts.Ensure(null),name),true);
            }
            using var locked=LockRegistration();
            LaunchSetup.Content="Go on in PowerShell below…";
            result=await RegistrationResult.Run(id,pipe=>RunSetup("Setup",id,"App registration",registrationPath!,pipe),waiting.Token,teamSetup==TeamSetup.Both?2:1);
            if(waiting.IsCancellationRequested)return;
            if(result==null)
            {
                LoginError.Text="No completed registration received. Check PowerShell and inspect any partial changes in Entra before retrying.";
                return;
            }
        }
        catch(Exception ex)
        {
            if(waiting.IsCancellationRequested)return;
            ManualSetup.IsExpanded=true;
            LoginError.Text=ex switch
            {
                InvalidDataException => ex.Message,
                _ => "Could not finish setup. Check PowerShell and Entra before retrying. If created, enter the two IDs manually."
            };
            return;
        }
        finally { if(pendingSetup==waiting)StopWaiting(); }

        if(teamSetup==TeamSetup.HelpLater){await FinishHelpLater(result,prompt);return;}
        (teamHelp,teamApproved)=(result.Help,result.Help?.Consent==RegistrationConsent.Granted);
        ReadyToConnect(result,"Registration ready. Verify operator access before signing in.");
        if(prompt && result.Consent==RegistrationConsent.Granted)
        {
            if(teamSetup==TeamSetup.Both)
            {
                await ApproveHelp();
                if(registered==null)return;
            }
            await ConnectEnteredIds();
        }
        else if(prompt && result.CanPrompt)await PromptAndConnect(result);
        else ReviewAccess(sender,e);
    }
}
