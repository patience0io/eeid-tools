using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

public partial class MainWindow
{
    Button? DesignReturn;

    void SetupFlowTools()
    {
        FlowCards.ItemsSource=FlowTemplate.All;
        FlowRiskText.Text=FlowTemplate.CodeRisk;
        NewFlowName.TextChanged+=(_,_)=>ValidateDraft();
        CollectNames.Click+=(_,_)=>ValidateDraft();
        TestAccess.SelectionChanged+=(_,_)=>UpdateTesterSummary();
        TestFlow.SelectionChanged+=(_,_)=>TestRoute();
    }

    void ShowPortal(object sender,RoutedEventArgs e)=>new RequirementsGuide(this,Companion.Portal).ShowGuide(this);
    void ShowTester(object sender,RoutedEventArgs e)=>new RequirementsGuide(this,Companion.Tester).ShowGuide(this);

    void OpenValidation(object sender,RoutedEventArgs e)
    {
        if(graph==null)return;
        ShowDesigner(false);
        DesignReturn=(Button)sender;
        DesignTitle.Text="Set up a test app";
        DesignLabel.Text="APPLICATIONS    /    SIGN-IN TESTING";
        DesignBack.Content="Close";
        TestFlow.ItemsSource=inventory?.Tenant.Id==graph.Tenant.Id && !refreshNeeded?
            inventory.In(Graph.Flows).OrderBy(f=>f.Name).ToArray():[];
        TestFlow.SelectedItem=sender==ValidateFlow?InventoryList.SelectedItem:null;
        TestAddress.Text=Companion.LocalAddress;
        TestAccess.SelectedIndex=0;
        TestNext.IsExpanded=false;
        TestRoute();
    }

    void TestRoute()
    {
        if(TestOptions.Visibility!=Visibility.Visible)return;
        DesignGo.Content="Save & run setup…";
        var flow=TestFlow.SelectedItem as InventoryItem;
        ValidationName.Text=flow==null?"":Companion.Validation+flow.Name;
        UpdateTesterSummary();
        ValidationId.Text=flow==null?"Choose the user flow to associate with the new application.":"Flow ID   ·   "+flow.Id;
        bool valid=flow!=null && Guid.TryParse(flow.Id,out var id) && id!=Guid.Empty && ValidationName.Text.Length<=256 &&
            !string.IsNullOrWhiteSpace(flow.Name) && !Regex.IsMatch(flow.Name,@"[\p{Cc}\p{Cf}]");
        var address=Companion.TestAddress(TestAddress.Text);
        AddressNote.Text=address==null?"Use https, or http for localhost, without a path. For example https://test.contoso.com":
            address==Companion.LocalAddress?"Keep this to run it on your computer. Sign-in results stay in your browser.":"The app will be registered with "+address;
        DesignGo.IsEnabled=DesignSave.IsEnabled=valid && address!=null;
        DesignMessage.Text=valid?"":TestFlow.Items.Count==0?
            refreshNeeded || inventory==null || inventory.Issues.ContainsKey(Graph.Flows)?
                "Refresh inventory with EventListener.Read.All to choose a flow.":
                "Create a flow under Sign-in → Flow templates first.":
            flow==null?"Choose a flow to enable setup.":"Check the flow ID and name length before exporting.";
    }

    void UpdateTesterSummary()
    {
        bool dedicated=TestAccess.SelectedIndex==0;
        TesterGroup.Text=dedicated && TestFlow.SelectedItem is InventoryItem flow?
            TestTeams.Name(flow.Name):"";
        TesterGroup.Visibility=TesterGroup.Text.Length>0?Visibility.Visible:Visibility.Collapsed;
        TesterInfo.Text=dedicated?
            "Creates an empty security group for this app only. Add synthetic testers after setup. Never add them to an EEID Tools operator group.":
            "Only the PowerShell operator is assigned. No group is created. Use a tester group to see what a customer would get.";
    }
}
