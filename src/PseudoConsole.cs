using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Eeid;

// A console without a window. Windows calls it a pseudo console. The program inside can't tell the difference.
internal sealed class PseudoConsole:IDisposable
{
    readonly FileStream input,output;
    readonly object gate=new();
    IntPtr console;
    internal Process Child {get;}

    internal PseudoConsole(string executable,IEnumerable<string> arguments,string folder,int columns,int rows)
    {
        if(!CreatePipe(out var childIn,out var write,0,0))throw new Win32Exception();
        if(!CreatePipe(out var read,out var childOut,0,0)){childIn.Dispose();write.Dispose();throw new Win32Exception();}
        try
        {
            int code=CreatePseudoConsole(Size(columns,rows),childIn,childOut,0,out console);
            if(code!=0)throw new Win32Exception(code);
            Child=Start(executable,arguments,folder,console);
        }
        catch
        {
            if(console!=0)ClosePseudoConsole(console);
            write.Dispose();
            read.Dispose();
            throw;
        }
        finally{childIn.Dispose();childOut.Dispose();}
        input=new(write,FileAccess.Write,1);
        output=new(read,FileAccess.Read,1);
    }

    static Coordinates Size(int columns,int rows)=>new(){X=(short)Math.Clamp(columns,2,1000),Y=(short)Math.Clamp(rows,1,500)};

    // Calls back for every piece of text until the console is closed.
    internal void ReadAll(Action<string> text)
    {
        var bytes=new byte[32768];
        var chars=new char[32768];
        var decoder=Encoding.UTF8.GetDecoder();
        try
        {
            for(int n;(n=output.Read(bytes,0,bytes.Length))>0;)
                if(decoder.GetChars(bytes,0,n,chars,0) is >0 and var count)text(new(chars,0,count));
        }
        catch(IOException){ /* The console closed. */ }
        catch(ObjectDisposedException){ }
    }

    internal void Write(string text)
    {
        try
        {
            lock(gate)
            {
                input.Write(Encoding.UTF8.GetBytes(text));
                input.Flush();
            }
        }
        catch(IOException){ /* The program ended first. */ }
        catch(ObjectDisposedException){ }
    }

    internal void Resize(int columns,int rows){if(console!=0)_=ResizePseudoConsole(console,Size(columns,rows));}

    // Ends every program in the console. Older versions of Windows wait here until all output was read.
    internal void Close()
    {
        var open=Interlocked.Exchange(ref console,0);
        if(open!=0)ClosePseudoConsole(open);
    }

    public void Dispose()
    {
        Close();
        input.Dispose();
        output.Dispose();
        Child.Dispose();
    }

    // Starts a program that shares nothing with this one, so it can go on after this one closes.
    internal static Process Detach(string executable,params string[] arguments)=>Start(executable,arguments,null,0);

    static Process Start(string executable,IEnumerable<string> arguments,string? folder,IntPtr console)
    {
        const uint Extended=0x80000,Breakaway=0x1000000,NewGroup=0x200;
        var line=new StringBuilder();
        foreach(var part in arguments.Prepend(executable))Quote(line,part);
        var start=new StartupInfoEx();
        start.Info.Size=Marshal.SizeOf<StartupInfoEx>();
        IntPtr list=0,size=0;
        try
        {
            if(console!=0)
            {
                InitializeProcThreadAttributeList(0,1,0,ref size);
                list=Marshal.AllocHGlobal(size);
                if(!InitializeProcThreadAttributeList(list,1,0,ref size))throw new Win32Exception();
                if(!UpdateProcThreadAttribute(list,0,0x20016,console,IntPtr.Size,0,0))throw new Win32Exception();
                start.List=list;
                // Empty handles, so the program can't pick up this one's own output by accident.
                start.Info.Flags=0x100;
            }
            uint flags=Extended|(console==0?NewGroup|Breakaway:0);
            bool ok=CreateProcess(executable,line,0,0,false,flags,0,folder,ref start,out var made);
            // Not every parent lets its programs live on. Then they end together, as they would have before.
            if(!ok && Marshal.GetLastPInvokeError()==5 && console==0)
                ok=CreateProcess(executable,line,0,0,false,flags&~Breakaway,0,folder,ref start,out made);
            if(!ok)throw new Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                var process=Process.GetProcessById(made.Id);
                _=process.SafeHandle;
                return process;
            }
            finally{CloseHandle(made.Thread);CloseHandle(made.Process);}
        }
        finally
        {
            if(start.List!=0)DeleteProcThreadAttributeList(list);
            if(list!=0)Marshal.FreeHGlobal(list);
        }
    }

    // The rules every Windows program uses to split its command line.
    internal static void Quote(StringBuilder line,string part)
    {
        if(line.Length>0)line.Append(' ');
        if(part.Length>0 && !part.Any(c=>char.IsWhiteSpace(c) || c=='"')){line.Append(part);return;}
        line.Append('"');
        int slashes=0;
        foreach(char c in part)
        {
            if(c=='\\'){slashes++;continue;}
            line.Append('\\',c=='"'?slashes*2+1:slashes).Append(c);
            slashes=0;
        }
        line.Append('\\',slashes*2).Append('"');
    }

    // The program at the other end of a named pipe.
    internal static int Client(SafePipeHandle pipe)=>GetNamedPipeClientProcessId(pipe,out int id)?id:0;
    internal static int Server(SafePipeHandle pipe)=>GetNamedPipeServerProcessId(pipe,out int id)?id:0;
    // A program can start with Ctrl+C switched off, and pass that on. A shell needs it.
    internal static void AllowStop()=>SetConsoleCtrlHandler(0,false);

    [StructLayout(LayoutKind.Sequential)] struct Coordinates { public short X,Y; }
    [StructLayout(LayoutKind.Sequential)] struct StartupInfo
    {
        public int Size;
        public IntPtr Reserved,Desktop,Title;
        public int X,Y,Width,Height,Columns,Rows,Fill,Flags;
        public short Show,More;
        public IntPtr Reserved2,Input,Output,Error;
    }
    [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx { public StartupInfo Info; public IntPtr List; }
    [StructLayout(LayoutKind.Sequential)] struct Made { public IntPtr Process,Thread; public int Id,ThreadId; }
    [DllImport("kernel32",SetLastError=true)] static extern bool CreatePipe(out SafeFileHandle read,out SafeFileHandle write,IntPtr security,int size);
    [DllImport("kernel32")] static extern int CreatePseudoConsole(Coordinates size,SafeFileHandle input,SafeFileHandle output,uint flags,out IntPtr console);
    [DllImport("kernel32")] static extern int ResizePseudoConsole(IntPtr console,Coordinates size);
    [DllImport("kernel32")] static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32",SetLastError=true)] static extern bool InitializeProcThreadAttributeList(IntPtr list,int count,int flags,ref IntPtr size);
    [DllImport("kernel32",SetLastError=true)] static extern bool UpdateProcThreadAttribute(IntPtr list,uint flags,IntPtr attribute,IntPtr value,IntPtr size,IntPtr previous,IntPtr returned);
    [DllImport("kernel32")] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32",EntryPoint="CreateProcessW",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool CreateProcess(string application,StringBuilder line,IntPtr process,IntPtr thread,bool inherit,uint flags,IntPtr environment,string? folder,ref StartupInfoEx start,out Made made);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32",SetLastError=true)] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int id);
    [DllImport("kernel32",SetLastError=true)] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int id);
    [DllImport("kernel32")] static extern bool SetConsoleCtrlHandler(IntPtr handler,bool add);
}
