using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Eeid;

internal sealed record PowerShellHost(string Executable,string Label)
{
    internal const string Help="Could not start PowerShell 7.4+. Check the pwsh.exe app execution alias in Windows Settings or install PowerShell 7.4+.";

    internal static IEnumerable<PowerShellHost> Available()=>Discover(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetEnvironmentVariable("PATH"),File.Exists,VersionOf);

    // Text as one PowerShell argument. PowerShell treats typographic single quotes as delimiters, too.
    internal static string Quote(string text)=>"'"+System.Text.RegularExpressions.Regex.Replace(text,"['\u2018-\u201B]","$0$0")+"'";

    static Version? VersionOf(string path)
    {
        try
        {
            var info=FileVersionInfo.GetVersionInfo(path);
            return info.ProductName=="PowerShell"?new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart):null;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception){return null;}
    }

    internal static IEnumerable<PowerShellHost> Discover(string programFiles,string local,string? searchPath,
        Func<string,bool> exists,Func<string,Version?> versionOf)
    {
        // The Store exposes execution aliases, not ordinary versioned executables.
        // All launched scripts also enforce #Requires -Version 7.4 at runtime.
        var aliases=Path.Combine(local,"Microsoft","WindowsApps");
        IEnumerable<(string folder,bool store)> Folders()
        {
            if(Path.IsPathFullyQualified(programFiles))yield return (Path.Combine(programFiles,"PowerShell","7"),false);
            if(Path.IsPathFullyQualified(local))
            {
                yield return (aliases,true);
                yield return (Path.Combine(aliases,"Microsoft.PowerShell_8wekyb3d8bbwe"),true);
            }
            foreach(var entry in (searchPath??"").Split(Path.PathSeparator,StringSplitOptions.RemoveEmptyEntries))
            {
                var folder=entry.Trim().Trim('"');
                // Never search relative paths, the working directory or UNC locations for an admin shell.
                if(!Path.IsPathFullyQualified(folder) || !char.IsAsciiLetter(folder[0]) || folder[1]!=':')continue;
                string full;
                try { full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); }
                catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException){continue;}
                if(!full.Equals(Path.TrimEndingDirectorySeparator(Environment.CurrentDirectory),StringComparison.OrdinalIgnoreCase))
                    yield return (full,false);
            }
        }

        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var (folder,store) in Folders())
        {
            string path=Path.Combine(folder,"pwsh.exe");
            if(!seen.Add(path) || !exists(path))continue;
            if(store)yield return new(path,"PowerShell · Microsoft Store");
            else if(versionOf(path) is {} version && version>=new Version(7,4))
                yield return new(path,"PowerShell "+version);
        }
    }
}
