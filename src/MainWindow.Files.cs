using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

// Opens files and folders with what Windows uses for them.
internal static class Files
{
    // Tests look at what would open.
    internal static Func<string,bool>? Opening {get;set;}

    internal static bool Open(string path)
    {
        if(Opening is {} instead)return instead(path);
        try
        {
            if(Directory.Exists(path)){using var folder=Process.Start(new ProcessStartInfo("explorer.exe"){ArgumentList={path}});return true;}
            if(!File.Exists(path))return false;
            try{using var viewer=Process.Start(new ProcessStartInfo(path){UseShellExecute=true});}
            // Not every computer knows what opens a log.
            catch(System.ComponentModel.Win32Exception){using var notepad=Process.Start(new ProcessStartInfo("notepad.exe"){ArgumentList={path}});}
            return true;
        }
        catch(Exception e) when(e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException){return false;}
    }
}

// The Files menu at the bottom of the window.
public partial class MainWindow
{
    void OpenFiles(object sender,RoutedEventArgs e)
    {
        FilesLog.IsEnabled=Log.Current!="";
        FilesLog.ToolTip=Log.Current==""?"No log could be written. Check whether the disk is full.":Log.Current;
        FilesScripts.Header=graph==null?"Open scripts folder":"Open this tenant’s scripts folder";
        FilesFolder.ToolTip=Scripts.Root;
        FilesButton.ContextMenu.PlacementTarget=FilesButton;
        FilesButton.ContextMenu.IsOpen=true;
    }

    void FileChosen(object sender,RoutedEventArgs e)
    {
        if(sender==FilesLog)OpenLog();
        else if(sender==FilesScripts)OpenScriptFolder(sender,e);
        else if(!OpenRoot())Status.Text="The folder couldn’t be opened. Check your access to Local AppData.";
    }

    bool OpenRoot()
    {
        try{return Files.Open(Directory.CreateDirectory(Scripts.Root).FullName);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }

    void OpenLog(){if(!Files.Open(Log.Current))Status.Text="The log couldn’t be opened. Look in the Logs folder under Files, Open app folder.";}

    // How long it took, under the result. Something quick needs no line.
    void DrawTook(Panel body,RunTime time,double top=8)
    {
        if(time.People<Bulk.From && time.Took<TimeSpan.FromSeconds(10))return;
        Rich(body,time.Text,true,top,new(){["log"]=OpenLog});
        body.Visibility=Visibility.Visible;
    }
}
