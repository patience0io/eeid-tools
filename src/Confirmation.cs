using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Eeid;

public partial class MainWindow
{
    bool Confirm(Tenant tenant,string title,string action,string message,string[]? risks=null)
    {
        return Confirm(ConfirmationDialog(tenant,title,action,message,risks));
    }

    bool Confirm(Window dialog)
    {
        dialog.Owner=this;
        FitDialog(dialog);
        return dialog.ShowDialog()==true;
    }

    // One screen per run: what changes, each risk to accept and the tenant domain.
    // First is something worth doing before the change. It returns a line about how it went.
    internal Window ConfirmationDialog(Tenant tenant,string title,string action,string message,string[]? risks=null,(string Label,Func<string> Run)? first=null)
    {
        var panel=new StackPanel{Margin=new Thickness(24,20,24,16)};
        var footer=new DockPanel{Margin=new Thickness(24,12,24,22)};
        var layout=new DockPanel();
        DockPanel.SetDock(footer,Dock.Bottom);
        layout.Children.Add(footer);
        layout.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=panel});
        var dialog=new Window{
            Title="Confirm changes",Content=new Border{Background=Brushes.White,Child=layout},Width=560,ShowInTaskbar=false,
            SizeToContent=SizeToContent.Height,MaxHeight=Math.Max(420,SystemParameters.WorkArea.Height-40),
            WindowStartupLocation=WindowStartupLocation.CenterOwner,ResizeMode=ResizeMode.NoResize,
            FontFamily=FontFamily,FontSize=14,Foreground=Foreground
        };
        panel.Children.Add(new TextBlock{Text="VERIFY TENANT",Style=(Style)Resources["Label"]});
        panel.Children.Add(new TextBlock{Text=title,Style=(Style)Resources["Title"],TextWrapping=TextWrapping.Wrap});
        panel.Children.Add(new Border{
            Background=(Brush)Resources["TenantHighlight"],CornerRadius=new CornerRadius(8),Padding=new Thickness(14),Margin=new Thickness(0,14,0,12),
            Child=new TextBlock{Text=$"{tenant.Name}\n{tenant.Id}",FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap}
        });
        panel.Children.Add(new ScrollViewer{MaxHeight=180,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            Content=new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap,LineHeight=21}});
        if(first is {} before)
        {
            var note=new TextBlock{Foreground=(Brush)new BrushConverter().ConvertFrom("#235B60")!,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,6,0,0),Visibility=Visibility.Collapsed};
            AutomationProperties.SetLiveSetting(note,AutomationLiveSetting.Polite);
            var button=new Button{Content=before.Label,Style=(Style)Resources["Quiet"],HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,14,0,0)};
            button.Click+=(_,_)=>{note.Text=before.Run();note.Visibility=note.Text==""?Visibility.Collapsed:Visibility.Visible;};
            panel.Children.Add(button);
            panel.Children.Add(note);
        }
        List<CheckBox> accepted=[];
        if(risks is {Length:>0})
        {
            var list=new StackPanel();
            list.Children.Add(new TextBlock{Text="CONFIRM EACH RISK",Style=(Style)Resources["Label"]});
            foreach(var risk in risks)
            {
                var check=new CheckBox{Style=TryFindResource(typeof(CheckBox)) as Style,Content=new TextBlock{Text=risk,TextWrapping=TextWrapping.Wrap},Margin=new Thickness(0,6,0,0)};
                AutomationProperties.SetName(check,risk);
                accepted.Add(check);
                list.Children.Add(check);
            }
            panel.Children.Add(new Border{Background=new SolidColorBrush(Color.FromRgb(0xFF,0xF4,0xE0)),CornerRadius=new CornerRadius(8),
                Padding=new Thickness(14,12,14,12),Margin=new Thickness(0,14,0,0),Child=list});
        }
        string prompt=$"Type {tenant.Issuer} to confirm";
        panel.Children.Add(new TextBlock{Text=prompt,Margin=new Thickness(0,16,0,6),FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap});
        var input=new TextBox{Style=(Style)Resources[typeof(TextBox)]};
        AutomationProperties.SetName(input,prompt);
        panel.Children.Add(input);

        var accept=new Button{Content=action,Style=(Style)Resources[typeof(Button)],IsEnabled=false,Margin=new Thickness(12,0,0,0)};
        var cancel=new Button{Content="Cancel",IsCancel=true,Style=(Style)Resources["Quiet"]};
        var needed=new TextBlock{VerticalAlignment=VerticalAlignment.Center,FontSize=13,TextWrapping=TextWrapping.Wrap,
            Foreground=new SolidColorBrush(Color.FromRgb(0x52,0x67,0x7C)),Margin=new Thickness(0,0,12,0)};
        AutomationProperties.SetLiveSetting(needed,AutomationLiveSetting.Polite);
        foreach(var button in new[]{accept,cancel}){DockPanel.SetDock(button,Dock.Right);footer.Children.Add(button);}
        footer.Children.Add(needed);
        void Refresh()
        {
            List<string> missing=[];
            if(accepted.Any(c=>c.IsChecked!=true))missing.Add("risks");
            if(!input.Text.Trim().Equals(tenant.Issuer,StringComparison.OrdinalIgnoreCase))missing.Add("tenant domain");
            accept.IsEnabled=missing.Count==0;
            needed.Text=missing.Count==0 ? "" : "Still needed: "+string.Join(", ",missing);
        }
        foreach(var check in accepted){check.Checked+=(_,_)=>Refresh();check.Unchecked+=(_,_)=>Refresh();}
        input.TextChanged+=(_,_)=>Refresh();
        Refresh();
        dialog.Loaded+=(_,_)=>{if(accepted.Count>0)accepted[0].Focus();else input.Focus();};
        accept.Click+=(_,_)=>dialog.DialogResult=true;
        return dialog;
    }

    internal static (string Message,string[] Risks) ProvisionReview(Result[] rows,string hint,IEnumerable<string>? more=null)
    {
        var ready=rows.Where(r=>r.Status=="Ready").ToArray();
        bool passwords=ready.Any(r=>r.Person.AccountType=="Password");
        List<string> risks=[];
        if(passwords)risks.Add("I tested Forgot password for this customer flow. The generated passwords aren’t saved anywhere.");
        var message=string.Join("\n",ready.GroupBy(r=>r.Person.AccountType).Select(g=>$"{g.Key}   {g.Count():N0}"))+
            $"\n{rows.Length-ready.Length:N0} skipped. Verify provider settings."+(more?.ToArray() is {Length:>0} names?"\nAlso stores "+string.Join(", ",names)+".":"")+(passwords && hint!="" ? "\n\n"+hint : "");
        return (message,risks.ToArray());
    }
}
