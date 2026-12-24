using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Eeid;

// Throws a real error inside a running app and reads the message people get.
static class ProblemChecks
{
    internal static void Run(Action<bool,string> check)
    {
        var app=new App{ShutdownMode=ShutdownMode.OnExplicitShutdown};
        var main=new Window{Width=400,Height=300,ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-4000,Top=-4000};
        app.MainWindow=main;
        int opened=0;
        List<string> said=[];
        var watch=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(40)};
        void Next(string button)
        {
            var window=app.Windows.OfType<Window>().FirstOrDefault(w=>w!=main && w.IsLoaded);
            if(window==null)return;
            opened++;
            watch.Stop();
            var all=Inside(window).ToArray();
            said.Add(string.Join("\n",all.OfType<TextBlock>().Select(t=>t.Text))+"\n"+string.Join("\n",all.OfType<TextBox>().Select(t=>t.Text)));
            all.OfType<Button>().Single(b=>Equals(b.Content,button)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        string answer="Go back to the app";
        watch.Tick+=(_,_)=>Next(answer);
        // An error after a wait, as in a button that talks to Graph.
        async void Fail(string text){await Task.Delay(1);throw new InvalidOperationException(text);}
        main.Loaded+=async(_,_)=>{
            watch.Start();
            Fail("first");Fail("second");
            while(opened<1)await Task.Delay(20);
            await Task.Delay(150);
            bool stayed=main.IsVisible;
            answer="Close the app";
            watch.Start();
            said.Add(stayed?"stayed":"closed");
            Fail("third");
        };
        main.Show();
        var limit=new DispatcherTimer{Interval=TimeSpan.FromSeconds(20)};
        limit.Tick+=(_,_)=>app.Shutdown(9);
        limit.Start();
        int code=app.Run();
        Environment.ExitCode=0;
        check(said.Count==3 && said[0].Contains("Something went wrong") && said[0].Contains("Nothing was being changed") &&
            said[0].Contains(Product.Name+" "+Product.Version) && said[0].Contains("InvalidOperationException"),"An unexpected error is explained, with details to copy");
        check(said[1]=="stayed" && opened==2,"Errors at the same moment show one message, and the app stays open");
        check(code==1 && said[2].Contains("third"),"The app closes when asked to");
        check(!said[0].Contains(@":\Users"),"The details don't name folders on the computer the app was built on");
        var now=DateTimeOffset.Now;
        check(Problem.Impact(now.AddSeconds(-10),now).Contains("partly done") && Problem.Impact(now.AddMinutes(-5),now)==Problem.Impact(null,now),
            "A change sent just before the error is named");
    }

    static IEnumerable<DependencyObject> Inside(DependencyObject item)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(item);i++)
        {
            var child=VisualTreeHelper.GetChild(item,i);
            yield return child;
            foreach(var deeper in Inside(child))yield return deeper;
        }
    }
}
