using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Eeid;

internal enum RegistrationConsent : byte { New, Granted, Missing, Unknown, AdditionalGrants }

// A setup script that was started in a tab: its PowerShell, once that is known, and when the script is over.
internal sealed record SetupRun(Func<int> Process,Task Over);

internal sealed record RegistrationResult(Guid Tenant, Guid Client, RegistrationConsent Consent=RegistrationConsent.New)
{
    // The registration for the help desk, when the setup made two. Null when that one wasn't finished.
    internal RegistrationResult? Help {get;init;}
    internal bool CanPrompt => Consent is RegistrationConsent.New or RegistrationConsent.Missing;
    internal string AccessNote => Consent switch
    {
        RegistrationConsent.Granted => "All selected delegated permissions already have tenant-wide consent.",
        RegistrationConsent.Missing => "Review the missing grants in PowerShell. The Microsoft prompt covers the full selection.",
        RegistrationConsent.Unknown => "Consent could not be verified. Check the grant status in Entra before approving anything.",
        RegistrationConsent.AdditionalGrants => "Other grants exist. Granting consent again can revoke access. Review all existing grants in Entra first.",
        _ => "Verify operator assignments before granting tenant-wide consent."
    };

    // PowerShell stays open for inspection. Receive two GUIDs and a consent status from this launch,
    // independently of console formatting, output redirection or the process exit code.
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint processId);

    internal static async Task<RegistrationResult?> Run(Guid tenant, Func<string,Task<SetupRun>> start, CancellationToken cancel,int teams=1)
    {
        string name="EEID-Registration-"+Guid.NewGuid().ToString("N");
        using var pipe=new NamedPipeServerStream(name,PipeDirection.In,1,PipeTransmissionMode.Byte,
            PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
        using var waiting=CancellationTokenSource.CreateLinkedTokenSource(cancel);
        try
        {
            var setup=await start(name);
            var connected=pipe.WaitForConnectionAsync(waiting.Token);
            await Task.WhenAny(connected,setup.Over);
            // The script says that it is over right after it answered. Both can arrive at once.
            if(!connected.IsCompleted)await Task.WhenAny(connected,Task.Delay(500,cancel));
            cancel.ThrowIfCancellationRequested();
            if(!connected.IsCompleted)return null;
            await connected;
            // The tab tells the app which PowerShell it has. That can arrive just after the answer.
            for(int i=0;i<50 && setup.Process()==0;i++)await Task.Delay(100,cancel);
            if(!GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid) || pid!=setup.Process())
                throw new InvalidDataException("Unexpected PowerShell process. Verify the registration in Entra and use the IDs manually.");
            var bytes=new byte[33+(teams-1)*17];
            waiting.CancelAfter(TimeSpan.FromSeconds(5));
            await pipe.ReadExactlyAsync(bytes,waiting.Token);
            return Decode(tenant,bytes);
        }
        finally { waiting.Cancel(); }
    }

    internal static RegistrationResult? Decode(Guid expected,ReadOnlySpan<byte> bytes)
    {
        if(bytes.Length is not (33 or 50) || expected==Guid.Empty || new Guid(bytes[..16])!=expected || new Guid(bytes[16..32])==expected ||
            !Enum.IsDefined((RegistrationConsent)bytes[32]))
            throw new InvalidDataException("Invalid registration response. Verify the directory and client IDs in Entra before signing in.");
        var client=new Guid(bytes[16..32]);
        RegistrationResult? help=null;
        if(bytes.Length==50 && new Guid(bytes[33..49]) is var other && other!=Guid.Empty)
        {
            if(other==expected || other==client || !Enum.IsDefined((RegistrationConsent)bytes[49]))
                throw new InvalidDataException("Invalid registration response. Verify the directory and client IDs in Entra before signing in.");
            help=new(expected,other,(RegistrationConsent)bytes[49]);
        }
        return client==Guid.Empty ? null : new(expected,client,(RegistrationConsent)bytes[32]){Help=help};
    }

    internal Uri ConsentUrl(string state,Uri redirect,string[] permissions)
    {
        var scopes=string.Join(" ",permissions.Select(p=>"https://graph.microsoft.com/"+p));
        return new($"https://login.microsoftonline.com/{Tenant}/v2.0/adminconsent?client_id={Client}"+
            $"&redirect_uri={Uri.EscapeDataString(redirect.AbsoluteUri)}&scope={Uri.EscapeDataString(scopes)}&state={state}");
    }

    internal bool Approved(System.Collections.Specialized.NameValueCollection query,string state) =>
        query["state"]==state && query["error"]==null && Guid.TryParse(query["tenant"],out var tenant) &&
        tenant==Tenant && string.Equals(query["admin_consent"],"true",StringComparison.OrdinalIgnoreCase);

    // Consent is a browser decision. Only the subsequent MSAL sign-in and Graph
    // directory verification can establish a connection.
    internal async Task<bool> Prompt(string[] permissions,Action<Uri> openBrowser,CancellationToken cancel,string done="Return to the app. Microsoft sign-in will open for your operator account.")
    {
        using var listener=new HttpListener();
        Uri redirect;
        for(int attempt=0;;attempt++)
        {
            redirect=new Uri($"http://localhost:{Random.Shared.Next(49152,65536)}/");
            listener.Prefixes.Add(redirect.AbsoluteUri);
            try { listener.Start(); break; }
            catch(HttpListenerException) when(attempt<3) { listener.Prefixes.Clear(); }
        }
        var state=Guid.NewGuid().ToString("N");
        openBrowser(ConsentUrl(state,redirect,permissions));
        while(true)
        {
            var context=await listener.GetContextAsync().WaitAsync(cancel);
            var request=context.Request;
            using var response=context.Response;
            if(!request.IsLocal || request.HttpMethod!="GET" || request.Url?.AbsolutePath!="/" || request.QueryString["state"]!=state)
            {
                response.StatusCode=400;
                continue;
            }
            bool approved=Approved(request.QueryString,state);
            response.ContentType="text/plain; charset=utf-8";
            response.Headers["Cache-Control"]="no-store";
            response.Headers["Referrer-Policy"]="no-referrer";
            var message=approved
                ? System.Text.Encoding.UTF8.GetBytes(done)
                : "Consent was not confirmed. Return to the app to review access."u8.ToArray();
            response.KeepAlive=false;
            response.ContentLength64=message.Length;
            response.Close(message,willBlock:true);
            return approved;
        }
    }
}
