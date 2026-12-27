using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Eeid;

public partial class MainWindow
{
    sealed record FlowOption(string Label,InventoryItem? Flow)
    {
        public override string ToString()=>Label;
    }
    InventoryItem? flowApp;

    static InventoryItem[] AppFlows(InventoryItem app)=>app.Related.Where(r=>r.Area==Graph.Flows).Distinct().ToArray();
    static FlowLink LinkTo(InventoryItem flow)=>new(Guid.Parse(flow.Id),flow.Name);

    // Shown for customer apps in the live inventory. Microsoft apps and the EEID desktop clients keep their setup.
    void UpdateFlowStrip(InventoryItem? row)
    {
        bool show=!helpDesk && currentPage==NavApplications && LiveApp(row) && !row!.DesktopClient &&
            Guid.TryParse(row.Fields.GetValueOrDefault("Enterprise object"),out _);
        FlowStrip.Visibility=show?Visibility.Visible:Visibility.Collapsed;
        if(!show)return;
        var issue=inventory!.Issues.GetValueOrDefault(Graph.Flows);
        var linked=AppFlows(row!);
        FlowChip.Content=Chips.Make(issue!=null?"Couldn’t be read":linked.Length==0?"None":linked.Length==1?linked[0].Name:$"{linked.Length} user flows",linked.Length>1?Tone.Warn:Tone.Plain);
        FlowSummary.Text=issue??(linked.Length==0?"No sign-up or sign-in page for customers is linked to this app.":
            linked.Length>1?string.Join(", ",linked.Select(f=>f.Name)):FlowMethods(linked[0]) is "Not returned" or ""?"Sign-in methods weren’t returned.":FlowMethods(linked[0]));
        ChangeFlow.Content=linked.Length==0?"Assign flow":"Change flow";
        ChangeFlow.IsEnabled=issue==null && linked.Length<=1 && (linked.Length==1 || inventory.In(Graph.Flows).Any());
        ChangeFlow.ToolTip=ChangeFlow.IsEnabled?null:issue!=null?"Refresh with EventListener.Read.All first.":
            linked.Length>1?"More than one flow lists this app. Review it in Entra.":"Create a flow under Sign-in first.";
    }

    string FlowMethods(InventoryItem flow)=>flow.ProviderKeys.Length==0?"Not returned":string.Join(", ",flow.ProviderKeys.Select(key=>Graph.MethodName(key,inventory)));

    void OpenAppFlow(object sender,RoutedEventArgs e)
    {
        if(running!=null || graph==null || inventory==null || helpDesk || InventoryList.SelectedItem is not InventoryItem app || !LiveApp(app) || app.DesktopClient)return;
        var current=AppFlows(app).FirstOrDefault();
        flowApp=app;
        FlowApp.Text=app.Name;
        FlowTenant.Text=$"{graph.Tenant.Name}   ·   {graph.Tenant.Id}";
        FlowCurrent.Text=current?.Name??"No user flow";
        FlowClient.Text="Client   "+app.Id;
        FlowTarget.ItemsSource=inventory.In(Graph.Flows).Where(f=>f!=current && Guid.TryParse(f.Id,out _)).OrderBy(f=>f.Name)
            .Select(f=>new FlowOption(f.Name,f)).Concat(current==null?[]:new[]{new FlowOption("Remove from user flow",null)}).ToArray();
        FlowTarget.SelectedIndex=-1;
        FlowFeedback.Text="";
        Shell.IsEnabled=false;
        FlowDialog.Visibility=Visibility.Visible;
        ShowFlowChoice(sender,null!);
        FlowTarget.Focus();
    }

    internal FlowMove? PlannedFlow()
    {
        if(graph==null || flowApp is not {} app || FlowTarget.SelectedItem is not FlowOption choice || !Guid.TryParse(app.Id,out var client))return null;
        var current=AppFlows(app).FirstOrDefault();
        return new(graph.Tenant.Id,client,app.Name,current==null?null:LinkTo(current),choice.Flow==null?null:LinkTo(choice.Flow));
    }

    void ShowFlowChoice(object sender,SelectionChangedEventArgs e)
    {
        var plan=PlannedFlow();
        ApplyFlow.IsEnabled=plan!=null;
        ApplyFlow.Content=plan is {To:null}?"Remove from flow…":plan is {From:not null}?"Switch flow…":"Assign flow…";
        FlowNotes.Visibility=plan==null?Visibility.Collapsed:Visibility.Visible;
        if(plan==null)return;
        var current=AppFlows(flowApp!).FirstOrDefault();
        var next=((FlowOption)FlowTarget.SelectedItem).Flow;
        string Describe(InventoryItem? flow)=>flow==null?"None":FlowMethods(flow)+"   ·   Sign-up "+
            (flow.Fields.GetValueOrDefault("Sign-up allowed")?.ToLowerInvariant() switch{"true"=>"on","false"=>"off",_=>"not returned"});
        FlowCompare.Text=$"Now   {Describe(current)}\nAfter   {Describe(next)}";
        FlowWarning.Text=next==null?"Customers may be unable to sign up or sign in through this app.":
            current==null?"Check that existing customers can use these sign-in methods.":
            "The app has no flow for a moment while it moves. If the new link fails, the old one is restored. Check that existing customers can use the new sign-in methods.";
    }

    async void CommitFlow(object sender,RoutedEventArgs e)
    {
        if(running!=null || graph is not {} directory || PlannedFlow() is not {} plan)return;
        if(!Confirm(directory.Tenant,plan.Title,plan.To==null?"Remove from flow":plan.From==null?"Assign flow":"Switch flow",plan.Preview))return;
        string outcome="";
        await Busy("Rechecking and updating the user flow…",async ct=>{
            refreshNeeded=true;
            try
            {
                await directory.MoveFlow(plan,ct);
                outcome=plan.To==null?$"{plan.App} was removed from {plan.From!.Name}.":$"{plan.App} now uses {plan.To.Name}. Test user sign-in in a private browser.";
            }
            catch(InvalidDataException ex){outcome=ex.Message;}
            catch(NotSentException){outcome="Stopped before anything was sent.";}
            catch(GraphError ex){outcome=ex.Status is 401 or 403?"Check EventListener.ReadWrite.All and the External ID User Flow Administrator role.":
                $"Graph returned HTTP {ex.Status}. Refresh and check the app's user flow.";}
            HideFlow();
            await ReadInventory(ct);
        });
        HideFlow();
        if(outcome!="")Status.Text=refreshNeeded?outcome+" Refresh inventory.":outcome;
        SelectApp(plan.Client);
    }

    // Back to the app after a change. The list was read again, so its rows are new.
    void SelectApp(Guid client)
    {
        if(currentPage==NavApplications && explorerRows.FirstOrDefault(i=>i.Area==Graph.Apps && i.Id.Equals(client.ToString(),StringComparison.OrdinalIgnoreCase)) is {} row)
        {
            FilterInventory();
            InventoryList.SelectedItem=row;
            InventoryList.ScrollIntoView(row);
        }
        else InspectRecord();
    }

    void HideFlow()
    {
        if(FlowDialog.Visibility!=Visibility.Visible)return;
        FlowDialog.Visibility=Visibility.Collapsed;
        Shell.IsEnabled=true;
        flowApp=null;
        FlowTarget.ItemsSource=null;
    }

    void DismissFlow(object sender,RoutedEventArgs e)
    {
        if(running!=null)return;
        HideFlow();
        ChangeFlow.Focus();
    }

    void FlowKeys(object sender,KeyEventArgs e)
    {
        if(e.Key!=Key.Escape || e.Handled || FlowTarget.IsDropDownOpen)return;
        DismissFlow(sender,e);
        e.Handled=true;
    }
}
