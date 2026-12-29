using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Eeid;

public partial class App:Application
{
    bool showing;

    public App()
    {
        DispatcherUnhandledException+=(_,e)=>{e.Handled=true;Log.Failed("Problem",e.Exception);Report(e.Exception);};
        Exit+=(_,_)=>{Log.Info("App","Closed");Log.End();};
        SessionEnding+=(_,_)=>Eeid.MainWindow.Leaving=true;
        // Windows closes the app after this one, so a plain message is all there is time for.
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>{
            if(e.ExceptionObject is Exception error)Log.Failed("Problem",error);
            MessageBox.Show($"{Problem.Impact(Graph.LastChange,DateTimeOffset.Now)}\n\n{(e.ExceptionObject as Exception)?.Message}",
                Product.Name+" has to close",MessageBoxButton.OK,MessageBoxImage.Error);
        };
        TaskScheduler.UnobservedTaskException+=(_,e)=>Log.Failed("Background",e.Exception);
    }

    void Report(Exception error)
    {
        // The same error can repeat while the message is open. One message is enough.
        if(showing)return;
        showing=true;
        bool started=MainWindow is {IsLoaded:true};
        try
        {
            var window=Problem.Window(error,started);
            if(started)window.Owner=MainWindow;
            if(window.ShowDialog()==true && started)return;
        }
        finally{showing=false;}
        Eeid.MainWindow.Leaving=true;
        Shutdown(1);
    }
}

// What people see instead of the app closing without a word.
internal static class Problem
{
    // Writes that were sent a moment ago can be partly done.
    internal static string Impact(DateTimeOffset? changed,DateTimeOffset now)=>changed is {} time && now-time<TimeSpan.FromMinutes(2)?
        "A change was sent to your tenant just before this. It may be only partly done. Check it in Entra before you repeat it.":
        "Nothing was being changed in your tenant.";

    internal static string Details(Exception error)=>
        $"{Product.Name} {Product.Version}\n{RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.ProcessArchitecture}\n\n{error}";

    internal static Window Window(Exception error,bool started,DateTimeOffset? changed=null)
    {
        changed??=Graph.LastChange;
        string details=Details(error);
        bool risky=Impact(changed,DateTimeOffset.Now)!=Impact(null,DateTimeOffset.Now);
        var ink=Brush("#162F42");
        var body=new StackPanel{Margin=new(28,24,28,24)};
        var window=new Window{Title=Product.Name,Width=600,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=!started,
            WindowStartupLocation=started?WindowStartupLocation.CenterOwner:WindowStartupLocation.CenterScreen,MaxHeight=SystemParameters.WorkArea.Height,
            FontFamily=new("Segoe UI"),FontSize=14,Foreground=ink,Background=Brushes.White,
            Content=new ScrollViewer{Content=body,Background=Brushes.White,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Focusable=false}};
        window.Resources.MergedDictionaries.Add(new(){Source=new("pack://application:,,,/EeidTools;component/Shared.xaml")});
        TextBlock Text(string text,double top,double size=14)
        {
            var block=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,LineHeight=size*1.5,FontSize=size,Margin=new(0,top,0,0),Foreground=ink};
            body.Children.Add(block);
            return block;
        }
        var title=Text(started?"Something went wrong":"The app couldn’t start",0,22);
        title.FontWeight=FontWeights.SemiBold;
        AutomationProperties.SetHeadingLevel(title,AutomationHeadingLevel.Level1);
        Text(started?"An unexpected problem stopped what you were doing. You can go back to the app. If something looks wrong there, close it and start it again.":
            "Start it again. If that doesn’t help, download the latest version.",6);
        body.Children.Add(new Border{Background=Brush(risky?"#FFF4DF":"#E8F5F3"),CornerRadius=new(8),Padding=new(14,11,14,11),Margin=new(0,16,0,0),
            Child=new TextBlock{Text=Impact(changed,DateTimeOffset.Now),TextWrapping=TextWrapping.Wrap,LineHeight=21,Foreground=ink}});
        Text("Details",18).FontWeight=FontWeights.SemiBold;
        var box=new TextBox{Text=details,IsReadOnly=true,Height=150,TextWrapping=TextWrapping.Wrap,FontFamily=new("Consolas"),FontSize=12.5,Padding=new(10),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Margin=new(0,6,0,0),BorderBrush=Brush("#7A93A5"),Foreground=ink,Background=Brush("#F4F7FA")};
        AutomationProperties.SetName(box,"Details");
        body.Children.Add(box);
        Text("Details can include names or IDs from your tenant. Read them before you share them.",6,13).Foreground=Brush("#52677C");
        var buttons=new DockPanel{Margin=new(0,20,0,0),LastChildFill=false};
        Button Add(string text,Dock side,object style,Action run)
        {
            var button=new Button{Content=text,Style=(Style)window.Resources[style],Margin=side==Dock.Right?new(8,0,0,0):new()};
            DockPanel.SetDock(button,side);
            button.Click+=(_,_)=>run();
            buttons.Children.Add(button);
            return button;
        }
        if(Log.Current!="")
        {
            Button? log=null;
            log=Add("Open log file",Dock.Left,"Quiet",()=>{if(!Files.Open(Log.Current))log!.Content="Can’t open the log";});
            log.Margin=new(0,0,8,0);
        }
        Button? copy=null;
        copy=Add("Copy details",Dock.Left,"Quiet",()=>{
            try{Clipboard.SetText(details);copy!.Content="Copied";}
            catch(ExternalException){copy!.Content="Clipboard is in use";}});
        if(started)
        {
            Add("Go back to the app",Dock.Right,typeof(Button),()=>window.DialogResult=true).IsDefault=true;
            Add("Close the app",Dock.Right,"Quiet",window.Close);
        }
        else Add("Close",Dock.Right,typeof(Button),window.Close).IsCancel=true;
        body.Children.Add(buttons);
        return window;
    }

    static SolidColorBrush Brush(string color)=>new((Color)ColorConverter.ConvertFromString(color));
}
