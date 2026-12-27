using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Eeid;

// Sign-in to Azure, in a tenant that has nothing to do with the connected one.
internal interface IAzureSignIn:IDisposable
{
    // Without a tenant, the person's own. Opens the browser.
    Task<(string Account,Guid Tenant)> SignIn(Guid? tenant,CancellationToken ct);
    // Throws AzureBrowserNeeded when Microsoft wants to see the person again.
    Task<(string Token,DateTimeOffset Expires)> Token(Guid tenant,CancellationToken ct);
    Task Install(CancellationToken ct);
}

internal sealed class AzureModuleMissing():Exception("Microsoft’s Azure sign-in module isn’t installed.");
internal sealed class AzureBrowserNeeded():Exception("Sign in to this Azure tenant again.");

// Microsoft's own PowerShell module does the sign-in, in a process without a window. Tokens come back over a
// private connection and stay in memory. Everything ends with the app.
internal sealed class AzureSession:IAzureSignIn
{
    sealed record Reply(string? Account=null,Guid? Tenant=null,string? Token=null,DateTimeOffset? Expires=null,string? Error=null);

    readonly SemaphoreSlim turn=new(1,1);
    readonly string folder=Path.Combine(Path.GetTempPath(),"EEID-"+Guid.NewGuid().ToString("N"));
    NamedPipeServerStream? pipe;
    StreamReader? reader;
    StreamWriter? writer;
    Process? process;
    FileStream? held;

    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint processId);

    public async Task<(string Account,Guid Tenant)> SignIn(Guid? tenant,CancellationToken ct)
    {
        var reply=await Ask(new{Ask="signin",Tenant=tenant},ct);
        if(reply.Account is not {Length:>0} account || reply.Tenant is not {} signed || tenant!=null && signed!=tenant)
            throw new InvalidDataException("Azure signed in to a different tenant. Try again and choose the right account.");
        return (account,signed);
    }

    public async Task<(string Token,DateTimeOffset Expires)> Token(Guid tenant,CancellationToken ct)
    {
        var reply=await Ask(new{Ask="token",Tenant=tenant},ct);
        return (reply.Token is {Length:>0} token?token:throw new AzureBrowserNeeded(),reply.Expires??DateTimeOffset.UtcNow.AddMinutes(10));
    }

    public Task Install(CancellationToken ct)=>Ask(new{Ask="install"},ct);

    async Task<Reply> Ask(object request,CancellationToken ct)
    {
        await turn.WaitAsync(ct);
        try
        {
            if(pipe is not {IsConnected:true})await Start(ct);
            await writer!.WriteLineAsync(JsonSerializer.Serialize(request).AsMemory(),ct);
            var line=await reader!.ReadLineAsync(ct)??throw new InvalidDataException("The Azure sign-in ended. Try again.");
            var reply=JsonSerializer.Deserialize<Reply>(line)??new();
            return reply.Error switch{null=>reply,"module"=>throw new AzureModuleMissing(),"browser"=>throw new AzureBrowserNeeded(),
                var said=>throw new InvalidDataException(Short(said))};
        }
        catch(Exception error) when(error is OperationCanceledException or IOException or JsonException)
        {
            // A sign-in that waits in the browser can only be stopped with its process.
            End();
            throw;
        }
        finally{turn.Release();}
    }

    static string Short(string said)
    {
        string line=said.Split('\n')[0].Trim();
        return line.Length>300?line[..300]+"…":line;
    }

    async Task Start(CancellationToken ct)
    {
        End();
        string name="EEID-Azure-"+Guid.NewGuid().ToString("N"),script=Path.Combine(folder,"AzureSignIn.ps1");
        Directory.CreateDirectory(folder);
        string text=ScriptExport.Template("AzureSignIn");
        await File.WriteAllTextAsync(script,text,new System.Text.UTF8Encoding(true),ct);
        // Held while PowerShell runs, so nothing can change it.
        held=new(script,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(await File.ReadAllTextAsync(script,ct)!=text)throw new IOException();
        pipe=new(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.CurrentUserOnly|PipeOptions.Asynchronous);
        process=Launch(script,name);
        using var patience=CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(TimeSpan.FromSeconds(30));
        var connected=pipe.WaitForConnectionAsync(patience.Token);
        await Task.WhenAny(connected,process.WaitForExitAsync(patience.Token));
        ct.ThrowIfCancellationRequested();
        if(!connected.IsCompletedSuccessfully || !GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid) || pid!=process.Id)
        {
            End();
            throw new InvalidDataException("PowerShell didn’t start. Check that PowerShell 7.4 or later is installed.");
        }
        reader=new(pipe,leaveOpen:true);
        writer=new(pipe,leaveOpen:true){AutoFlush=true};
    }

    static Process Launch(string script,string name)
    {
        foreach(var host in PowerShellHost.Available())
        {
            var start=new ProcessStartInfo(host.Executable){UseShellExecute=false,CreateNoWindow=true,ArgumentList={"-NoProfile","-NonInteractive","-File",script,"-Pipe",name}};
            try{return Process.Start(start)??throw new InvalidOperationException();}
            catch(Win32Exception error) when(error.NativeErrorCode is 2 or 3 or 193){ /* Try the next one. */ }
        }
        throw new InvalidDataException(PowerShellHost.Help);
    }

    void End()
    {
        reader=null;
        writer=null;
        pipe?.Dispose();
        pipe=null;
        try{if(process is {HasExited:false})process.Kill(entireProcessTree:false);}
        catch(Exception error) when(error is InvalidOperationException or Win32Exception){ /* It ended by itself. */ }
        process?.Dispose();
        process=null;
        held?.Dispose();
        held=null;
        try{if(Directory.Exists(folder))Directory.Delete(folder,true);}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){ /* Windows cleans its temporary folder. */ }
    }

    public void Dispose()=>End();
}
