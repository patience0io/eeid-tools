using System.IO;
using System.Windows;

namespace Eeid;

public partial class MainWindow
{
    bool resumeBranding;
    bool brandComplete;

    void SetupBranding()
    {
        SetupBrandKit();
        ModernUx.Checked+=(_,_)=>UxChanged();
        ModernApp.SelectionChanged+=(_,_)=>ModernChanged();
        foreach(var box in new[]{ModernOrg,ModernHelp,ModernPrivacy,ModernTerms})box.TextChanged+=(_,_)=>ModernChanged();
    }

    void BrandPage(System.Windows.Controls.StackPanel content,string label,string title)
    {
        foreach(var panel in new[]{BrandUx,BrandStart,BrandBuild,ModernPage,BrandReviewPage})
            panel.Visibility=panel==content?Visibility.Visible:Visibility.Collapsed;
        DesignLabel.Text=label;
        DesignTitle.Text=title;
        DesignBack.Content=content==BrandUx?"Cancel":"←  Back";
        DesignGo.IsEnabled=DesignSave.IsEnabled=true;
        DesignSave.Visibility=Visibility.Collapsed;
        DesignMessage.Text="";
        DesignScroll.ScrollToTop();
        brandComplete=false;
    }

    void DesignerBack(object sender,RoutedEventArgs e)
    {
        if(FlowOptions.Visibility==Visibility.Visible && FlowReview.Visibility==Visibility.Visible && createdFlow==null)
        {
            EditNewFlow();
            return;
        }
        if(BrandReviewPage.Visibility==Visibility.Visible && !brandComplete)ChooseModern();
        else if(ModernPage.Visibility==Visibility.Visible)DesignSource();
        else if(BrandBuild.Visibility==Visibility.Visible)ChooseStart();
        else if(BrandStart.Visibility==Visibility.Visible)ChooseUx();
        else CloseDesigner(sender,e);
    }

    async Task BrandTask(string progress,Func<CancellationToken,Task> action)
    {
        DesignMessage.Text=progress;
        DesignScroll.IsEnabled=CloseDesign.IsEnabled=DesignGo.IsEnabled=DesignSave.IsEnabled=DesignBack.IsEnabled=false;
        await Busy(progress,async ct=>{
            try {await action(ct);}
            catch(Exception ex)
            {
                var info=ex switch{
                    InvalidDataException=>ex.Message,
                    GraphError {Status:401 or 403} or Microsoft.Identity.Client.MsalException=>
                        "Check sign-in, the Organizational Branding Administrator role and admin consent for OrganizationalBranding.ReadWrite.All and Application.Read.All.",
                    GraphError error=>$"Graph returned HTTP {error.Status} for {error.Detail}.",
                    OperationCanceledException=>"Operation stopped.",
                    _=>"Could not verify the Graph response. Check your connection and review again."
                };
                DesignGo.Content="Try again…";
                if(!info.Contains("same theme"))info+=" Check Entra for partial changes before retrying.";
                DesignMessage.Text=Status.Text=info;
                DesignScroll.ScrollToEnd();
            }
        });
        DesignScroll.IsEnabled=CloseDesign.IsEnabled=DesignGo.IsEnabled=DesignSave.IsEnabled=DesignBack.IsEnabled=true;
    }

    static GuideStep[] ThemeInstructions(ThemeTarget app)=>[
        new("1","Open your new theme","In Entra ID → Custom branding → Branding themes → Themes, open the theme you created.","Segoe UI Semibold"),
        new("2","Assign only "+app.Name,
            "Under Basics → Apply theme to, choose Edit. Check existing assignments and verify client ID "+app.Client+" before saving.","Segoe UI Semibold"),
        new("3","Test the sign-in","Run the associated user flow with this app in a private browser.","Segoe UI Semibold")
    ];

    // Entra has a full editor for company branding, so this app reads it and links there.
    void DrawCompanyBrand()
    {
        bool known=inventory!=null && !refreshNeeded && !inventory.Issues.ContainsKey(Graph.Branding),set=known && inventory!.In(Graph.Branding).Any();
        CompanyState.Text=!known?"Not checked":set?"Set up":"Not set up yet";
        CompanyState.Foreground=new System.Windows.Media.SolidColorBrush(set?System.Windows.Media.Color.FromRgb(0x12,0x6C,0x69):System.Windows.Media.Color.FromRgb(0x80,0x50,0x1D));
        CompanyChip.Background=new System.Windows.Media.SolidColorBrush(set?System.Windows.Media.Color.FromRgb(0xE3,0xF3,0xF0):System.Windows.Media.Color.FromRgb(0xFD,0xF1,0xDE));
        CompanyBrandNote.Text="Customers see it wherever modern themes don’t apply, like federated sign-in. "+
            (set?"Change it in Entra. Snapshots keep a copy.":"Set it up in Entra, even if you use modern themes.");
    }
}
