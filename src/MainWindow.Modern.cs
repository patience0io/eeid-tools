using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Eeid;

public partial class MainWindow
{
    bool modernReview,assignNext;
    Guid? modernTenant;
    const string OfflineName="Contoso";

    // Null when offline, not refreshed or not returned by Graph.
    internal bool? ModernState=>inventory?.In("Directory").FirstOrDefault()?.Fields.GetValueOrDefault(SignInDesign.Preview) switch{"On"=>true,"Off"=>false,_=>null};

    void DrawModernBanner()
    {
        bool on=ModernState==true;
        ModernTitle.Text=on?"The modernized sign-in UX is on":"Try the new modernized UX";
        ModernNote.Text=on?"Light and dark modes are active for the whole tenant. Customize them with a modern theme.":
            "Preview: light and dark modes, brand color palettes and clearer sign-in steps.";
        OpenModern.Content=on?"Manage preview":"Learn more";
        ModernBanner.Background=on?new SolidColorBrush(Color.FromRgb(0x12,0x3C,0x4A)):
            new LinearGradientBrush(Color.FromRgb(0x12,0x6C,0x69),Color.FromRgb(0x1C,0x3F,0x73),0);
    }

    void ShowModern(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        DrawModern();
        ModernFeedback.Text="";
        Shell.IsEnabled=false;
        ModernDialog.Visibility=Visibility.Visible;
        ModernScroll.ScrollToTop();
        CloseModern.Focus();
    }

    // Graph keeps the setting to itself until it has the broad permission. Then the button asks for that first.
    bool ModernAsk=>graph is {} directory && inventory!=null && !refreshNeeded && ModernState==null && !directory.Known(Graph.AsUser);

    void DrawModern()
    {
        ModernStatus.Text=graph==null?"Connect a tenant to check or change this preview.":ModernState switch{
            true=>"On for the whole tenant",false=>"Off. Customers see the current experience.",
            _=>refreshNeeded || inventory==null?"Refresh inventory to check the current setting.":ModernAsk?"Graph doesn’t show this setting yet":"Graph did not return this setting. Check it in Entra."};
        ModernTenant.Text=graph==null?"No tenant connected":$"{graph.Tenant.Name}   ·   {graph.Tenant.Id}";
        ModernFlows.Text=FluentSummary(inventory);
        ModernWhy.Visibility=ModernAsk?Visibility.Visible:Visibility.Collapsed;
        ModernSwitch.Visibility=graph!=null && (ModernState!=null || ModernAsk) && !refreshNeeded?Visibility.Visible:Visibility.Collapsed;
        ModernSwitch.Content=ModernAsk?"Allow and check…":ModernState==true?"Turn off preview…":"Turn on preview…";
    }

    async void SwitchModern(object sender,RoutedEventArgs e)
    {
        if(running==null && ModernAsk){await AllowModern();return;}
        if(running!=null || graph is not {} directory || ModernState is not bool now)return;
        bool on=!now;
        if(!Confirm(directory.Tenant,on?"Turn on the modernized UX?":"Turn off the modernized UX?",on?"Turn on preview":"Turn off preview",
            on?"Customers in every app and user flow get the new sign-in pages, including apps without a theme.\n\n"+FluentSummary(inventory):
                "Every app and user flow returns to the current sign-in pages. Modern themes stay saved, but their new settings may not show.",
            on?["I understand this changes sign-in for the whole tenant.","Federated sign-in is not supported in this preview. I checked the flows that need it."]:null))return;
        string outcome="";
        await Busy(on?"Turning on the preview…":"Turning off the preview…",async ct=>{
            refreshNeeded=true;
            try
            {
                await directory.SetModernUx(on,ct);
                outcome=on?"The preview is on. Test every flow in a private browser.":"The preview is off.";
            }
            catch(InvalidDataException ex){outcome=ex.Message;}
            catch(NotSentException){outcome="Stopped before anything was sent.";}
            catch(GraphError ex){outcome=ex.Status is 401 or 403?"Graph refused the change. Check your admin role, or use Entra.":
                $"Graph returned HTTP {ex.Status}. Use Entra to change the preview.";}
            catch(Microsoft.Identity.Client.MsalException){outcome="The permissions were not granted. Ask an administrator, or use Entra.";}
            await ReadInventory(ct);
        });
        DrawModern();
        if(outcome!="")ModernFeedback.Text=Status.Text=outcome;
    }

    internal async Task AllowModern()
    {
        if(graph is not {} directory)return;
        string outcome="";
        await Busy("Checking the preview…",async ct=>{
            try{await directory.AllowModernUx(ct);}
            catch(Microsoft.Identity.Client.MsalException){outcome="The permission was not granted. Ask an administrator, or use Entra.";return;}
            refreshNeeded=true;
            await ReadInventory(ct);
            outcome=ModernState switch{true=>"The preview is on. You can turn it off here.",false=>"The preview is off. You can turn it on here.",_=>"Graph still doesn’t show this setting. Use Entra."};
        });
        DrawModern();
        UpdateAccess();
        if(outcome!="")ModernFeedback.Text=Status.Text=outcome;
    }

    void DismissModern(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        ModernDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        OpenModern.Focus();
    }

    void ModernKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape || e.Handled)return;
        DismissModern(sender,e);
        e.Handled=true;
    }

    void OpenEntra(object sender,RoutedEventArgs e)
    {
        try{System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://entra.microsoft.com/"){UseShellExecute=true});}
        catch(Exception){ModernFeedback.Text="Open https://entra.microsoft.com/ in your browser.";}
    }

    // First design step: modern themes are made here, company branding in Entra.
    void ChooseUx()
    {
        modernReview=false;
        BrandPage(BrandUx,"BRANDING    /    1 OF 4","What do you want to brand?");
        ModernUx.IsChecked=true;
        DesignGo.Content="Continue   →";
        UxChanged();
    }

    void UxChanged()
    {
        if(BrandUx.Visibility!=Visibility.Visible)return;
        UxNote.Text=ModernState switch{
            true=>"The preview is on in this tenant.",
            false=>"The preview is off in this tenant. You can create the theme now, but its modern settings show only after you turn the preview on.",
            _=>"The preview must be on in the tenant before customers see modern settings."};
    }

    BrandDetails Details()=>new(ModernOrg.Text.Trim(),ModernHelp.Text.Trim(),ModernPrivacy.Text.Trim(),ModernTerms.Text.Trim());

    void ChooseModern()
    {
        modernReview=false;
        OwnTenant();
        BrandPage(ModernPage,"MODERN THEME    /    3 OF 4","Make it yours");
        PaintDesign(Design());
        DesignSave.Visibility=Visibility.Visible;
        DesignSave.Content="Save template files…";
        DesignGo.Content=graph==null?"Connect tenant   →":"Continue   →";
        ModernChanged();
    }

    void ModernChanged()
    {
        if(ModernPage.Visibility!=Visibility.Visible)return;
        var issue=Details().Issue();
        DesignSave.IsEnabled=PreviewPage.IsEnabled=issue=="";
        DesignGo.IsEnabled=issue=="" && (graph==null || ModernApp.SelectedItem is ThemeTarget);
        ModernTargets.Visibility=graph==null?Visibility.Collapsed:Visibility.Visible;
        DesignMessage.Text=issue!=""?issue:graph==null?"Connect to create the theme. You can preview and save the files offline.":
            ModernApp.Items.Count==0?"No eligible local apps. Refresh inventory or create a test app under Apps.":ModernApp.SelectedItem==null?"Choose a test app to continue.":"";
    }

    void OpenPagePreview(object sender,RoutedEventArgs e)
    {
        try
        {
            var file=Path.Combine(Directory.CreateTempSubdirectory("EEID-Preview-").FullName,"preview.html");
            File.WriteAllText(file,Design().PagePreview(Details()));
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file){UseShellExecute=true});
        }
        catch(Exception){DesignMessage.Text="Could not open the preview. Save the template files and open sign-in-page.html instead.";}
    }

    void ReviewModern()
    {
        if(graph==null || ModernApp.SelectedItem is not ThemeTarget app)return;
        modernReview=true;
        BrandPage(BrandReviewPage,"MODERN THEME    /    4 OF 4","Review your modern theme");
        BrandImpact.Text=app.Label;
        BrandExplanation.Text=$"Theme  ·  {app.ThemeName}\nMicrosoft Graph beta creates a non-default theme for all browser languages, then adds the images and styling. No app uses it until you assign it."+
            (ModernState==false?"\nThe modernized UX is off, so modern settings won't show yet.":"");
        BrandHeadings.Visibility=Visibility.Visible;
        BrandDifferences.ItemsSource=Design().Preview(Details());
        PortalSteps.Visibility=Visibility.Collapsed;
        DesignSave.Visibility=Visibility.Visible;
        DesignSave.Content="Save template files…";
        DesignGo.Content="Create theme…";
        DesignMessage.Text="No changes yet. The next step asks you to confirm the tenant.";
    }

    void SaveKit()
    {
        var picker=new OpenFolderDialog{Title="Choose where to save the template files"};
        if(picker.ShowDialog(this)!=true)return;
        try{DesignMessage.Text="Saved to "+Design().SaveKit(picker.FolderName,Details());}
        catch(Exception){DesignMessage.Text="Could not save the files. Check folder access.";}
    }

    async Task CreateModern()
    {
        if(graph is not {} directory || ModernApp.SelectedItem is not ThemeTarget app)return;
        if(brandComplete)
        {
            if(assignNext)await AssignNewTheme(app);
            else CloseDesigner(DesignGo,new());
            return;
        }
        if(!Confirm(directory.Tenant,"Create an unassigned modern theme?","Create theme",
            $"{app.Label}\nTheme   {app.ThemeName}\n\nUses Microsoft Graph beta. The theme is not the tenant default and no app is assigned."))return;
        await BrandTask("Creating the theme and uploading its files. This can take a minute or two…",async ct=>{
            refreshNeeded=true;
            ShowModernResult(app,await directory.CreateModernTheme(Design(),Details(),app,ct));
        });
    }

    internal void ShowModernResult(ThemeTarget app,string[] missing)
    {
        modernReview=brandComplete=true;
        assignNext=missing.Length==0;
        DesignTitle.Text=missing.Length==0?"Theme created":"Theme created  ·  Some files not added";
        BrandExplanation.Text=$"{app.ThemeName}\n"+(missing.Length==0?"No app uses it yet. Assign it now, or later from the app or from Branding.":
            $"Graph did not accept: {string.Join(", ",missing)}. Save the template files and add them in Entra.");
        BrandHeadings.Visibility=Visibility.Collapsed;
        BrandDifferences.ItemsSource=Array.Empty<ThemeField>();
        var steps=ThemeInstructions(app).ToList();
        if(missing.Length>0)steps.Insert(0,new("","Add the missing files","In Entra ID → Custom branding → Branding themes, open the theme. Upload the images under Assets, including the dark mode ones. For styling.json choose Styling → Advanced → Upload → Save → Apply.","Segoe UI Semibold"));
        steps.Insert(steps.Count-1,new("","Optional: add the full page","With a custom domain, upload sign-in-page.html under Custom HTML and choose Apply. Test through that domain. The custom domain guide has the steps.","Segoe UI Semibold"));
        PortalSteps.ItemsSource=steps.Select((s,i)=>s with{Icon=(i+1).ToString()}).ToArray();
        PortalSteps.Visibility=Visibility.Visible;
        DesignSave.Visibility=Visibility.Visible;
        DesignSave.Content="Save template files…";
        DesignBack.Content="Close";
        DesignGo.Content=assignNext?"Assign to "+(app.Name.Length>28?"the app":app.Name)+"   →":"Done";
        DesignMessage.Text=Status.Text="Closing refreshes the inventory.";
        DesignScroll.ScrollToTop();
    }
}
