namespace Eeid;

internal static class Entry
{
    // The same program is also the helper behind a PowerShell tab. That one never opens a window.
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length is 2 or 3 && args[0]==ShellHost.Argument)return ShellHost.Run(args[1],args.ElementAtOrDefault(2));
        App.Main();
        return Environment.ExitCode;
    }
}
