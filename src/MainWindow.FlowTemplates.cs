using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

public partial class MainWindow
{
    FlowTemplate? flowChoice;
    FlowDraft? reviewedFlow;
    internal Guid? createdFlow;
    bool guidedFlow;

    void OpenFlowGallery(object sender,RoutedEventArgs e)
    {
        OpenFlowTemplates(null,true);
    }

    // The wizard passes the template its answers point to, already chosen.
    void OpenFlowTemplates(FlowTemplate? planned,bool names,string name="")
    {
        if(graph==null)return;
        ShowDesigner(false);
        guidedFlow=planned!=null;
        FlowCards.ItemsSource=planned==null?FlowTemplate.All:[planned];
        TestOptions.Visibility=Visibility.Collapsed;
        DesignReturn=FlowGallery;
        FlowOptions.Visibility=Visibility.Visible;
        CollectNames.IsChecked=names;
        if(planned!=null)
        {
            flowChoice=null;
            NewFlowName.Clear();
            FlowCards.UpdateLayout();
            if(FlowCards.ItemContainerGenerator.ContainerFromIndex(0) is ContentPresenter {ContentTemplate:not null} card)
            {
                card.ApplyTemplate();
                if(System.Windows.Media.VisualTreeHelper.GetChildrenCount(card)>0 && System.Windows.Media.VisualTreeHelper.GetChild(card,0) is RadioButton choice)choice.IsChecked=true;
            }
            flowChoice=planned;
            NewFlowName.Text=name;
        }
        EditNewFlow();
    }

    void EditNewFlow()
    {
        reviewedFlow=null;
        createdFlow=null;
        FlowEditor.Visibility=Visibility.Visible;
        FlowReview.Visibility=Visibility.Collapsed;
        DesignSave.Visibility=Visibility.Visible;
        DesignTitle.Text="Create a user flow";
        DesignLabel.Text="AUTHENTICATION    /    1 OF 2";
        DesignBack.Content="Cancel";
        DesignGo.Content="Continue   →";
        ValidateDraft();
        DesignScroll.ScrollToTop();
    }

    void ChooseFlowTemplate(object sender,RoutedEventArgs e)
    {
        if(((RadioButton)sender).DataContext is not FlowTemplate template)return;
        if(string.IsNullOrWhiteSpace(NewFlowName.Text) || NewFlowName.Text==flowChoice?.Name)
            NewFlowName.Text=template.Name;
        flowChoice=template;
        ValidateDraft();
    }

    FlowDraft Draft()
    {
        if(flowChoice==null || graph==null)throw new InvalidDataException("Choose a template to continue.");
        var draft=new FlowDraft(graph.Tenant.Id,flowChoice,NewFlowName.Text.Trim(),flowChoice.SignUp && CollectNames.IsChecked==true);
        _=draft.Body();
        return draft;
    }

    void ValidateDraft()
    {
        if(FlowOptions.Visibility!=Visibility.Visible)return;
        CollectNames.Visibility=flowChoice?.SignUp==true?Visibility.Visible:Visibility.Collapsed;
        NewFlowName.IsEnabled=flowChoice!=null;
        FlowRisk.Visibility=flowChoice?.Provider==FlowSpec.Otp?Visibility.Visible:Visibility.Collapsed;
        ProfileNote.Text=flowChoice==null?"":!flowChoice.SignUp?"Registration is disabled. Use accounts already set up for this sign-in method.":
            CollectNames.IsChecked==true?"Display name is never requested. Populate unknown display names, under Configuration → Tenant automation, builds it from the first and last name.":
            "Email only. Without names, customers show up as “unknown” in Entra.";
        try
        {
            _=Draft();
            DesignMessage.Text="Create a new flow only. Existing flows and applications stay unchanged.";
            DesignSave.IsEnabled=DesignGo.IsEnabled=true;
        }
        catch(InvalidDataException ex){DesignMessage.Text=ex.Message;DesignSave.IsEnabled=DesignGo.IsEnabled=false;}
    }

    async Task SubmitFlowTemplate(object sender)
    {
        if(graph==null || running!=null)return;
        if(createdFlow is {} id)
        {
            if(guidedFlow){CloseDesigner(sender,new());return;}
            CloseDesigner(sender,new());
            if(inventory?.In(Graph.Flows).FirstOrDefault(x=>Guid.TryParse(x.Id,out var key) && key==id) is {} flow && !refreshNeeded)
            {
                OpenValidation(TestApps,new());
                TestFlow.SelectedItem=flow;
            }
            return;
        }
        if(sender==DesignSave)
        {
            try
            {
                var dialog=ScriptDialog("EEID-CreateFlow.ps1");
                if(dialog.ShowDialog(this)==true)
                {
                    File.WriteAllText(dialog.FileName,(reviewedFlow??Draft()).Script());
                    DesignMessage.Text="Saved. Run in PowerShell 7.4+ to preview. Add -Apply to confirm creation.";
                    Status.Text="Script saved. It shows a preview first.";
                    ScriptSaved(dialog.FileName);
                }
            }
            catch(Exception){DesignMessage.Text="Could not save the script. Check the output folder and permissions.";}
            return;
        }

        bool apply=reviewedFlow!=null;
        var draft=reviewedFlow??Draft();
        if(apply && !Confirm(graph.Tenant,"Create this user flow?","Create flow",draft.Summary+"\nNo applications will be linked."))return;
        string progress=apply?"Rechecking the tenant and creating the flow…":"Checking for duplicate flow names…";
        DesignMessage.Text=progress;
        DesignGo.IsEnabled=DesignBack.IsEnabled=DesignSave.IsEnabled=CloseDesign.IsEnabled=DesignScroll.IsEnabled=false;
        await Busy(progress,async ct=>{
            try
            {
                if(apply)refreshNeeded=true;
                createdFlow=await graph.CreateFromTemplate(draft,apply,ct);
                if(apply)
                {
                    DesignLabel.Text="AUTHENTICATION    /    COMPLETE";
                    DesignTitle.Text="User flow created";
                    FlowActionLabel.Text="FLOW ID    /    "+createdFlow;
                    FlowImpact.Text="No applications are linked yet. Connect a disposable test app first and run the flow with a synthetic account.";
                    DesignBack.Content="Close";
                    DesignGo.Content=guidedFlow?"Back to the wizard   →":"Set up OIDC test app   →";
                    DesignSave.Visibility=Visibility.Collapsed;
                    FlowSample.Visibility=guidedFlow?Visibility.Collapsed:Visibility.Visible;
                    FlowAutomation.Visibility=draft.Names?Visibility.Visible:Visibility.Collapsed;
                    DesignMessage.Text="Refreshing user flows…";
                    if(!guidedFlow)ShowPage(NavAuthentication);
                    await ReadInventory(ct);
                    if(inventory?.In(Graph.Flows).Any(x=>Guid.TryParse(x.Id,out var key) && key==createdFlow)!=true)
                        throw new InvalidDataException();
                    DesignMessage.Text=Status.Text="Created "+draft.Name+". Review the sign-in method and fields before rollout.";
                }
                else
                {
                    reviewedFlow=draft;
                    FlowEditor.Visibility=FlowAutomation.Visibility=Visibility.Collapsed;
                    FlowReview.Visibility=DesignSave.Visibility=Visibility.Visible;
                    DesignLabel.Text="AUTHENTICATION    /    2 OF 2";
                    DesignTitle.Text="Review user flow";
                    FlowActionLabel.Text="CREATE ONE FLOW    /    NO APPLICATIONS LINKED";
                    NewFlowSummary.Text=draft.Summary;
                    FlowImpact.Text="The name is available. This creates a separate flow without changing tenant authentication policies or existing accounts."+
                        (draft.Template.Provider==FlowSpec.Otp?"\n\n"+FlowTemplate.CodeRisk:"")+
                        (draft.Names?"\n\nThe flow doesn’t ask for a display name, so new customers are called “unknown”. Configuration > Tenant automation fills in their name.":"")+
                        "\n\nDirect creation requires EventListener.ReadWrite.All and the External ID User Flow Administrator role. You’ll confirm the tenant domain first.";
                    DesignBack.Content="←  Back";
                    DesignGo.Content="Create flow…";
                    DesignMessage.Text="Save PowerShell for separate execution or create the flow here.";
                    Status.Text="Flow review ready. No changes made.";
                }
                DesignScroll.ScrollToTop();
            }
            catch(Exception ex)
            {
                if(createdFlow!=null)
                {
                    DesignGo.Content="Done";
                    DesignMessage.Text="Created. Refresh Authentication before setting up a test application.";
                }
                else
                {
                    DesignMessage.Text=ex switch{
                        InvalidDataException=>ex.Message,
                        GraphError {Status:401 or 403} or Microsoft.Identity.Client.MsalException=>
                            "Check sign-in, External ID User Flow Administrator access and consent for "+(apply?"EventListener.ReadWrite.All.":"EventListener.Read.All."),
                        GraphError error=>$"Graph returned HTTP {error.Status}. Check flow names and availability of the email provider.",
                        _=>"Could not verify the Graph response. Check your connection."
                    };
                    if(apply)
                    {
                        reviewedFlow=null;
                        DesignSave.Visibility=Visibility.Collapsed;
                        DesignGo.Content="Check again";
                        DesignMessage.Text+=" Check Entra before retrying.";
                        if(!guidedFlow)ShowPage(NavAuthentication);
                    }
                }
                Status.Text=DesignMessage.Text;
                DesignScroll.ScrollToEnd();
            }
        });
        DesignGo.IsEnabled=DesignBack.IsEnabled=DesignSave.IsEnabled=CloseDesign.IsEnabled=DesignScroll.IsEnabled=true;
    }
}
