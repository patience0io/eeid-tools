using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace Eeid;

internal record SavedCondition(string Name,string Type,string Operator,string Value)
{
    internal SmartCondition Read()=>new(new(-1,Name,Type),Operator,Value);
}
internal record SavedGroup(Guid Id,string Name,string? Value);
internal record SavedRule(Guid Tenant,Guid Group,bool Any,int Limit,bool Scoped,SavedCondition[] Conditions,
    SavedGroup[]? Groups=null,bool Remove=false,int RemoveLimit=0)
{
    internal static SavedRule From(Guid tenant,GroupRequest r)=>new(tenant,r.GroupId,r.Any,r.Limit,r.File!=null,
        r.Conditions.Select(c=>new SavedCondition(c.Field.Name,c.Field.Type,c.Operator,c.Value)).ToArray());
    internal void Check(Guid tenant)
    {
        if(Tenant!=tenant || tenant==Guid.Empty || Group==Guid.Empty || Conditions==null ||
            Conditions.Length is <1 or >8 || Limit is <1 or >10000)throw new InvalidDataException();
        if(RemoveLimit is <0 or >10000 || Groups is {Length:<1 or >20} || Groups?.Any(g=>g.Id==Guid.Empty)==true)throw new InvalidDataException();
        foreach(var field in Conditions.Skip(Groups?[0].Value==null?0:1))field.Read().Validate();
        foreach(var value in Groups?.Where(g=>g.Value!=null)??[])(Conditions[0] with{Value=value.Value!}).Read().Validate();
    }
}

public partial class MainWindow
{
    readonly List<SmartCondition> pinned=[];
    SmartCondition CurrentCondition()
    {
        string name=GroupField.Text.Trim();
        var field=customFields.GetValueOrDefault(name)??new(-1,name,(string)GroupType.SelectedItem);
        string op=(string)RuleOperator.SelectedItem;
        return new(field,op,SmartCondition.TakesValue(op)?GroupValue.Text.Trim():"");
    }
    void UpdateSmartControls()
    {
        GroupValue.IsEnabled=SmartCondition.TakesValue((string)RuleOperator.SelectedItem);
        RuleChips.Children.Clear();
        foreach(var entry in pinned)
        {
            var button=new Button{Content=$"{entry.Field.Name}  {entry.Operator}  {entry.Value}  ×",
                Style=(Style)Resources["Quiet"],Margin=new Thickness(0,3,6,0),ToolTip="Remove this condition",MaxWidth=420};
            button.Click+=(_,_)=>{pinned.Remove(entry);ResetGroups();};
            RuleChips.Children.Add(button);
        }
    }
    void AddCondition(object sender,RoutedEventArgs e)
    {
        try{
            if(pinned.Count>=7)throw new InvalidDataException("Use up to eight conditions.");
            var current=CurrentCondition();
            current.Validate();
            pinned.Add(current);
            GroupValue.Clear();
            RuleOperator.SelectedIndex=0;
            ResetGroups();
            GroupField.Focus();
        }catch(InvalidDataException error){Status.Text=error.Message;}
    }
    void RuleFile(object sender,RoutedEventArgs e)
    {
        if(graph==null){Status.Text="Connect a tenant before saving or opening a rule.";return;}
        const string filter="EEID smart group|*.json";
        try
        {
            if(sender==SaveRule)
            {
                var request=GroupSettings();
                request.Validate();
                var dialog=new SaveFileDialog{FileName=$"Smart-{request.GroupId}.json",Filter=filter};
                if(dialog.ShowDialog(this)!=true)return;
                File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(SavedRule.From(graph.Tenant.Id,request),new JsonSerializerOptions{WriteIndented=true}));
                Status.Text="Rule saved without customer lists or removal approval. Protect the file as tenant configuration.";
                return;
            }
            var open=new OpenFileDialog{Filter=filter};
            if(open.ShowDialog(this)!=true)return;
            var saved=JsonSerializer.Deserialize<SavedRule>(File.ReadAllText(open.FileName))!;
            saved.Check(graph.Tenant.Id);
            if(saved.Groups!=null)throw new InvalidDataException();
            GroupId.Clear();
            groupFile=null;
            GroupFileName.Text="Select a user list";
            GroupColumn.ItemsSource=null;
            GroupId.Text=saved.Group.ToString();
            GroupPrune.IsChecked=false;
            GroupScoped.IsChecked=saved.Scoped;
            RuleJoin.SelectedIndex=saved.Any?1:0;
            RuleLimit.Text=saved.Limit.ToString();
            pinned.Clear();
            pinned.AddRange(saved.Conditions.Skip(1).Select(c=>c.Read()));
            var first=saved.Conditions[0];
            GroupField.Text=first.Name;
            GroupType.SelectedItem=first.Type;
            RuleOperator.SelectedItem=first.Operator;
            GroupValue.Text=first.Value;
            ResetGroups();
            Status.Text="Rule loaded • check the target and preview again. Reattach any managed CSV.";
        }
        catch(InvalidDataException ex) when(sender==SaveRule){Status.Text=ex.Message;}
        catch(Exception){Status.Text="Check the file, attributes, tenant and folder permissions.";}
    }
}
