namespace Eeid;

internal static class Entry
{
    // The same program is also the helper behind a PowerShell tab. That one never opens a window.
    [STAThread]
    static int Main(string[] args)
    {
        // Setup must also see a background PowerShell host after the window closes.
        using var running = new Mutex(false, "Patience0.EeidTools.Running");
        if (args is ["--verify-package"])
        {
            // Exercise the packaged app host and its local WPF runtime without opening a tenant.
            var folder = System.IO.Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
            using var license = typeof(Entry).Assembly.GetManifestResourceStream("LICENSE");
            return new[] { typeof(object), typeof(System.Windows.Application),
                    typeof(Microsoft.Identity.Client.IPublicClientApplication) }
                .All(type => string.Equals(System.IO.Path.GetDirectoryName(type.Assembly.Location),
                    folder, StringComparison.OrdinalIgnoreCase))
                && license is { Length: > 0 } ? 0 : 3;
        }
        if(args.Length is 2 or 3 && args[0]==ShellHost.Argument)return ShellHost.Run(args[1],args.ElementAtOrDefault(2));
        Log.Start(System.IO.Path.Combine(ScriptStore.LocalRoot,"Logs"));
        Log.Watch();
        App.Main();
        return Environment.ExitCode;
    }
}
