using System.Net.Http;
using System.Windows;
using System.Windows.Threading;

namespace Eeid;

// Says when a newer version is out: at the bottom right, and on the About page. It never opens a window for it.
public partial class MainWindow
{
    static readonly Version Own=Version.Parse(Product.Version);
    // Tests answer instead of GitHub, and turn the clock.
    internal HttpClient? NewsFrom {get;set;}
    internal Func<DateTimeOffset> Today {get;set;}=()=>DateTimeOffset.UtcNow;
    internal string? UpdatePolicy {get;set;}=Environment.GetEnvironmentVariable(NewVersion.Variable);
    bool watching;
    Task<bool>? asking;
    VersionSettings Versions=>display.Versions;
    bool NotifyBlocked=>NewVersion.Blocked(UpdatePolicy);

    void SetupVersion()
    {
        Versions.Take(NewVersion.FromSetup(AppContext.BaseDirectory));
        DrawVersion();
    }

    // The app can stay open for days, so it looks at the clock now and then.
    void WatchVersion()
    {
        var timer=new DispatcherTimer{Interval=TimeSpan.FromHours(1)};
        timer.Tick+=async(_,_)=>await LookForVersion();
        timer.Start();
        Closed+=(_,_)=>timer.Stop();
        watching=true;
        _=LookForVersion();
    }

    // Nothing is sent before someone has read the welcome, where this can be turned off.
    internal async Task LookForVersion()
    {
        if(welcoming || NotifyBlocked)return;
        if(Versions.Due(Today()))await AskVersion();
        else if(guide==null && running==null && Shell.IsEnabled && UpdateAsk.Visibility!=Visibility.Visible)
        {
            bool first=Versions.Reminded==null;
            if(Versions.RemindNow(Today()))
            {
                Versions.Reminded=Today();
                AskAboutVersion("Notices about new versions are off. Do you want to check for one now?",true);
                display.Save();
            }
            else if(first && Versions.Reminded!=null)display.Save();
        }
    }

    // False when GitHub couldn't be asked.
    async Task<bool> AskVersion()
    {
        // Two questions at the same time get one answer.
        if(asking is {} open)return await open;
        asking=AskGitHub();
        try{return await asking;}finally{asking=null;}
    }

    async Task<bool> AskGitHub()
    {
        try
        {
            var news=await NewVersion.Ask(Own,NewsFrom);
            Versions.Asked=Today();
            if(news!=null)Versions.Keep(news);
            Log.Info("Version",news==null?"GitHub gave no usable answer":news.Latest>Own?$"{news.Latest} is out{(news.Security?", with a security fix":"")}":"This is the latest");
            display.Save();
            DrawVersion();
            return news!=null;
        }
        // No connection. The next start, or the next hour, tries again.
        catch(HttpRequestException){return false;}
    }

    void DrawVersion()
    {
        var news=Versions.Newer(Own);
        ProductFoot.Content=$"Version {Product.Version}  ·  "+(news==null?"Patience0":news.Security?"Security update available":"Update available");
        ProductFoot.Foreground=news==null?Muted:news.Security?Amber:Teal;
        ProductFoot.FontWeight=news==null?FontWeights.Normal:FontWeights.SemiBold;
        ProductFoot.ToolTip=news==null?"About, license and notices":$"Version {news.Latest} is out. See what’s new.";
        NewsCard.Visibility=news==null || welcoming?Visibility.Collapsed:Visibility.Visible;
        if(news!=null)
        {
            NewsCard.Background=news.Security?AmberFill:Pale;
            NewsTitle.Text=$"Version {news.Latest} is out";
            NewsText.Text=news.Security?$"You have {Product.Version}. The new version fixes a security problem, so please update soon.":$"You have {Product.Version}.";
        }
        NotifyBox.IsEnabled=!NotifyBlocked;
        NotifyBox.IsChecked=Versions.On && !NotifyBlocked;
        NotifyNote.Text=NotifyBlocked?"Your organization turned this off.":"Asks GitHub once a day. GitHub sees your internet address, and nothing about you or your tenant. Nothing is installed by itself.";
        CheckVersion.Visibility=welcoming?Visibility.Collapsed:Visibility.Visible;
    }

    void NotifyChosen(object sender,RoutedEventArgs e)=>ChooseNotify(NotifyBox.IsChecked==true);

    void ChooseNotify(bool on)
    {
        Versions.Choose(on,Today());
        DrawVersion();
        // On the welcome page, Continue saves it.
        if(welcoming)return;
        display.Save();
        if(watching)_=LookForVersion();
    }

    async void CheckVersionNow(object sender,RoutedEventArgs e)
    {
        CheckVersion.IsEnabled=false;
        VersionAnswer.Text="Checking…";
        VersionAnswer.Visibility=Visibility.Visible;
        bool answered=await AskVersion();
        CheckVersion.IsEnabled=true;
        VersionAnswer.Text=VersionSaid(answered);
        if(answered && NewsCard.Visibility==Visibility.Visible)AboutScroll.ScrollToTop();
    }

    string VersionSaid(bool answered)=>!answered?"GitHub couldn’t be asked. Check your connection, or try again later.":Versions.Newer(Own) is {} news?$"Version {news.Latest} is out.":"You have the latest version.";

    void ShowNews(object sender,RoutedEventArgs e){if(Versions.Newer(Own) is {} news)OpenWeb(NewVersion.Page(news.Latest));}

    // ---- Once a month, when the notices are off ----

    void AskAboutVersion(string text,bool ask)
    {
        UpdateAskText.Text=text;
        UpdateAskCheck.Visibility=UpdateAskOn.Visibility=ask?Visibility.Visible:Visibility.Collapsed;
        UpdateAskNews.Visibility=!ask && Versions.Newer(Own)!=null?Visibility.Visible:Visibility.Collapsed;
        UpdateAskClose.Content=ask?"Not now":"Close";
        UpdateAsk.Visibility=Visibility.Visible;
    }

    async void UpdateAnswered(object sender,RoutedEventArgs e)
    {
        if(sender==UpdateAskClose){UpdateAsk.Visibility=Visibility.Collapsed;return;}
        if(sender==UpdateAskOn)
        {
            Versions.Choose(true,Today());
            display.Save();
        }
        UpdateAskCheck.IsEnabled=UpdateAskOn.IsEnabled=false;
        UpdateAskText.Text="Checking…";
        bool answered=await AskVersion();
        UpdateAskCheck.IsEnabled=UpdateAskOn.IsEnabled=true;
        AskAboutVersion((sender==UpdateAskOn?"Notices are on. ":"")+VersionSaid(answered),false);
        DrawVersion();
    }
}
