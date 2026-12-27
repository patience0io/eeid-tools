using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Eeid;

public partial class MainWindow
{
    static string FluentSummary(Inventory? data)
    {
        if(data==null || data.Issues.ContainsKey(Graph.Flows)) return "User flow coverage unavailable. Verify providers in Entra.";
        var review=data.In(Graph.Flows).Where(x=>x.Fields.GetValueOrDefault("Fluent readiness")!="Local email providers only").ToArray();
        return (review.Length==0?"Test admin journeys, recovery, locales and browser fallbacks before rollout.":
            $"Review {review.Length} flow{(review.Length==1?"":"s")} for federation or missing provider data · "+string.Join(", ",review.Take(3).Select(x=>x.Name))+
            (review.Length>3?" …":""));
    }

    void SetupExperience()
    {
        SetupBranding();
        SetupFlowTools();
        SetupSignIn();
        TestAddress.TextChanged+=(_,_)=>TestRoute();
    }

    void ShowDesigner(bool branding)
    {
        BrandUx.Visibility=BrandStart.Visibility=BrandBuild.Visibility=ModernPage.Visibility=BrandReviewPage.Visibility=Visibility.Collapsed;
        modernReview=brandComplete=false;
        DesignBack.Content="←  Back";
        DesignSave.Visibility=DesignGo.Visibility=Visibility.Visible;
        Shell.IsEnabled=false;
        DesignPanel.Visibility=Visibility.Visible;
        DesignScroll.ScrollToTop();
        FlowOptions.Visibility=Visibility.Collapsed;
        TestOptions.Visibility=branding?Visibility.Collapsed:Visibility.Visible;
        DesignReturn=branding?TemplateGallery:ValidateFlow;
        DesignTitle.Text=branding?"Sign-in branding":"Test user sign-in";
        DesignLabel.Text=branding?"BRANDING":"SIGN-IN";
        DesignTenant.Text=graph==null?"Not connected. You can design offline.":$"{graph.Tenant.Name}   ·   {graph.Tenant.Id}";
        DesignMessage.Text="";
        DesignSave.Content="Save PowerShell…";
        DesignGo.Content="Save & run setup…";
        DesignSave.IsEnabled=DesignGo.IsEnabled=true;
        CloseDesign.Focus();
    }

    void OpenTemplates(object sender,RoutedEventArgs e)
    {
        ShowDesigner(true);
        ModernApp.ItemsSource=inventory?.In(Graph.Apps)
            .Where(a=>!a.SystemApp && Guid.TryParse(a.Id,out _) && Guid.TryParse(a.Fields.GetValueOrDefault("Application object"),out _))
            .OrderByDescending(a=>a.ToolApp).ThenBy(a=>a.Name)
            .Select(a=>new ThemeTarget(a.Fields.GetValueOrDefault("Registration name")??a.Name,Guid.Parse(a.Id),Guid.Parse(a.Fields["Application object"]))).ToArray();
        ModernApp.SelectedIndex=-1;
        ChooseUx();
    }

    InventoryItem ChosenFlow()=>graph==null || inventory?.Tenant.Id!=graph.Tenant.Id || refreshNeeded || TestFlow.SelectedItem is not InventoryItem {Area:Graph.Flows} flow ||
        !inventory.In(Graph.Flows).Contains(flow) || !Guid.TryParse(flow.Id,out var id) || id==Guid.Empty?throw new InvalidDataException("Refresh and choose a user flow."):flow;

    internal string ValidationScript()
    {
        var flow=ChosenFlow();
        if(Companion.TestAddress(TestAddress.Text) is not {} address)throw new InvalidDataException("Check the address of SSO Test App.");
        if(TestAccess.SelectedIndex is not (0 or 1))throw new InvalidDataException("Choose who can test this app.");
        using var reader=new StreamReader(typeof(MainWindow).Assembly.GetManifestResourceStream("ValidateFlow.ps1.template")!);
        return reader.ReadToEnd().Replace("__TENANT__",graph!.Tenant.Id.ToString()).Replace("__CLIENT__",graph.ConnectedClient.ToString())
            .Replace("__FLOW__",Guid.Parse(flow.Id).ToString())
            .Replace("__REDIRECT__",address)
            .Replace("__DEDICATED__",TestAccess.SelectedIndex==0?"$true":"$false")
            .Replace("__NAME__",Convert.ToBase64String(Encoding.UTF8.GetBytes(flow.Name)));
    }

    async void SubmitDesign(object sender,RoutedEventArgs e)
    {
        if(FlowOptions.Visibility==Visibility.Visible){await SubmitFlowTemplate(sender);return;}
        if(TestOptions.Visibility==Visibility.Visible){await TestForward(sender);return;}
        if(BrandUx.Visibility==Visibility.Visible)
        {
            ChooseStart();
            return;
        }
        if(BrandStart.Visibility==Visibility.Visible){if(Custom)ChooseBuild();else UseDesign();return;}
        if(BrandBuild.Visibility==Visibility.Visible){if(sender==DesignSave)SaveBrandFile();else UseDesign();return;}
        if(ModernPage.Visibility==Visibility.Visible)
        {
            if(sender==DesignSave)SaveKit();
            else if(graph==null){CloseDesigner(sender,e);resumeBranding=true;ShowConnection(0);}
            else ReviewModern();
            return;
        }
        if(modernReview && BrandReviewPage.Visibility==Visibility.Visible)
        {
            if(sender==DesignSave)SaveKit();else await CreateModern();
            return;
        }
    }

    void CloseDesigner(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        DesignPanel.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        if(guidedFlow && FlowOptions.Visibility==Visibility.Visible)
        {
            guidedFlow=false;
            flowChoice=null;
            NewFlowName.Clear();
            FlowCards.ItemsSource=FlowTemplate.All;
            if(createdFlow is {} id)SelectLabTarget(id);
            else{DrawScreen();Status.Text="No flow was created.";}
            GuideNext.Focus();
            return;
        }
        DesignReturn?.Focus();
        if(DesignReturn!=TemplateGallery)return;
        if(refreshNeeded && graph!=null)
        {
            ShowPage(NavBranding);
            if(brandComplete)RefreshInventory(sender,e);
        }
    }

    void DesignKeys(object sender,KeyEventArgs e)
    {
        if(e.OriginalSource is HelpTip {IsChecked:true})return;
        if(e.Key==Key.Escape){CloseDesigner(sender,e);e.Handled=true;}
    }
}
