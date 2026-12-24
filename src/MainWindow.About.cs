using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;

namespace Eeid;

// The welcome on the first start. The same page opens later from the version in the corner.
public partial class MainWindow
{
    // Raise this when the welcome changes enough that people should read it again.
    internal const int WelcomeVersion=1;
    bool welcoming;
    IInputElement? beforeAbout;

    static readonly GuideStep[] Promises=[
        new("\uE72E","You stay in control","Every change is shown first and waits for your yes. You can save most of them as PowerShell, to read and run yourself."),
        new("\uE753","Between you and Microsoft","The app signs in with your account and talks to Microsoft Graph. Nothing is sent to Patience0."),
        new("\uE7BA","Try a test tenant first","Check each task before using it with real customers. Features marked Preview can still change."),
        new("\uE8A5","Free, open source, and as-is","Licensed under the Microsoft Public License, with no warranty. You use it at your own risk."),
        new("\uE77B","Independent","Made by Patience0. Not affiliated with, sponsored by, or endorsed by Microsoft.")];

    void Welcome()
    {
        ProductFoot.Content=$"Version {Product.Version}  ·  Patience0";
        if(display.Welcomed>=WelcomeVersion)return;
        welcoming=true;
        OpenAbout();
        Loaded+=(_,_)=>AboutDone.Focus();
    }

    void ShowAbout(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        beforeAbout=System.Windows.Input.Keyboard.FocusedElement;
        OpenAbout();
    }

    void OpenAbout()
    {
        AboutTitle.Text=welcoming?"Welcome":"About";
        AboutVersion.Text=$"{Product.Name}   ·   version {Product.Version}";
        AboutPoints.ItemsSource=Promises;
        AboutTerms.Visibility=LeaveApp.Visibility=welcoming?Visibility.Visible:Visibility.Collapsed;
        ShowNotices.Visibility=welcoming?Visibility.Collapsed:Visibility.Visible;
        AboutDone.Content=welcoming?"Continue":"Close";
        ShowDocument(null);
        Shell.IsEnabled=false;
        AboutDialog.Visibility=Visibility.Visible;
        AboutDone.Focus();
    }

    // The points, or one of the files that come with the app.
    void ShowDocument(string? file)
    {
        AboutPoints.Visibility=file==null?Visibility.Visible:Visibility.Collapsed;
        AboutText.Visibility=AboutBack.Visibility=file==null?Visibility.Collapsed:Visibility.Visible;
        AboutLinks.Visibility=AboutPoints.Visibility;
        if(file!=null)
        {
            using var reader=new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream(file)!);
            // The files are written for GitHub. Leave out the marks that only mean something there.
            AboutText.Text=Regex.Replace(reader.ReadToEnd().Replace("\r",""),@"^(#+ |```\w*\n?)","",RegexOptions.Multiline);
        }
        AboutScroll.ScrollToTop();
    }

    void ReadLicense(object sender,RoutedEventArgs e){ShowDocument("LICENSE");AboutBack.Focus();}
    void ReadNotices(object sender,RoutedEventArgs e){ShowDocument("THIRD-PARTY-NOTICES.md");AboutBack.Focus();}
    void LeaveDocument(object sender,RoutedEventArgs e){ShowDocument(null);AboutDone.Focus();}
    void QuitApp(object sender,RoutedEventArgs e)=>Close();

    void DismissAbout(object sender,RoutedEventArgs e)
    {
        if(welcoming)
        {
            welcoming=false;
            display.Welcomed=WelcomeVersion;
            display.Save();
        }
        AboutDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        beforeAbout?.Focus();
    }

    void AboutKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape || e.Handled)return;
        e.Handled=true;
        if(AboutBack.Visibility==Visibility.Visible)LeaveDocument(sender,e);
        else if(!welcoming)DismissAbout(sender,e);
    }
}
