using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace Eeid;

internal sealed record SmartSlot(string Name,bool YesNo,string Operator,string Value,string Purpose);
// PerGroup templates use the first attribute's value to choose between several groups.
internal sealed record SmartTemplate(string Icon,string Title,string Detail,bool PerGroup,SmartSlot[] Slots,(string Value,string Group)[] Groups,string Upkeep)
{
    internal bool Mfa=>Slots.All(s=>MfaFacts.Label(s.Name)!=null);
    internal static readonly SmartTemplate[] All=
    [
        new("\uE716","Birthright access","Each kind of customer gets their own group.",true,
            [new("CustomerType",false,"Equals","","Says which kind of customer someone is")],[("Customer","Customers"),("Vendor","Vendors"),("Contractor","Contractors")],
            "Set CustomerType when you create accounts, or from the system that knows who your vendors and contractors are."),
        new("\uE73E","Administrative approval","Only people an administrator approved become members.",false,
            [new("AdminApproved",true,"Equals","true","Set to true after someone reviews the request")],[("","Approved customers")],
            "An administrator, or your approval process, sets AdminApproved to true. Set it back to false to remove access."),
        new("\uE823","Contractor lifecycle","Active and approved contractors, until their end date.",false,
            [new("ContractorActive",true,"Equals","true","Set to false when the contract stops early"),new("ContractorApproved",true,"Equals","true","Set to true after the sponsor approves"),
             new("ContractorEndDate",false,"Today or later","","The last day of access, such as 2026-12-31")],[("","Active contractors")],
            "The team that manages contracts keeps all three up to date. Write dates as year-month-day, such as 2026-12-31."),
        new("\uE821","Organization membership","One group for each partner or customer organization.",true,
            [new("OrganizationId",false,"Equals","","Says which organization someone belongs to")],[("Contoso","Contoso members"),("Fabrikam","Fabrikam members")],
            "Set OrganizationId when you invite or create someone. Never take it from what they type at sign-up."),
        new("\uE734","Feature or beta access","People you chose to try something new.",false,
            [new("BetaApproved",true,"Equals","true","Set to true for people in the trial")],[("","Beta testers")],
            "Your product team decides who is in. Set BetaApproved to false when the trial ends."),
        new("\uE7BA","No MFA set up","No passkey, authenticator app or phone number yet.",false,[new(MfaFacts.All[0].Key,true,"Equals","false","")],[("","No MFA set up")],
            "People leave the group by themselves once they set up a method, and come back if they remove it."),
        new("\uE8D7","Passkey set up","People who registered a passkey.",false,[new(MfaFacts.All[1].Key,true,"Equals","true","")],[("","Passkey users")],
            "People join by themselves once they register a passkey, and leave if they remove it."),
        new("\uE8EA","Authenticator app set up","People who get codes from an authenticator app.",false,[new(MfaFacts.All[2].Key,true,"Equals","true","")],[("","Authenticator app users")],
            "People join by themselves once they set up an app, and leave if they remove it.")
    ];
}

public partial class MainWindow
{
    sealed class SmartTarget
    {
        internal string Value="",Name="";
        internal Guid Id;
    }
    sealed class RuleLine
    {
        internal string Field="",Operator="Equals",Value="";
    }
    sealed class SmartPlan:AzurePlan
    {
        internal SmartTemplate? Template;
        internal bool Blank,Any,Made;
        internal bool? New,Automatic;
        internal List<SmartTarget> Groups=[];
        internal List<RuleLine> Lines=[];
        internal bool PerGroup=>Template?.PerGroup==true;
        internal bool Chosen=>Template!=null || Blank;
        internal string TestKey="",AttributeName="";
        internal bool AttributeForm,AttributeYesNo;
        // Attributes created here, and values to set on one person.
        internal readonly HashSet<string> Fresh=[];
        internal readonly Dictionary<string,string> Given=[];
        internal bool Fill;
        internal string FillNote="";
        internal PersonCheck? Test;
        internal string TestNote="";
        internal string Filter="";
        internal string Limit="";
        internal GroupDetails[]? Details;
        internal string? Script;
        internal bool Applied;
        // The people in an existing group who don't match lose their membership.
        internal bool Accepted;
        // The job in Azure that is being changed. It keeps its name when the groups change, so no second job appears.
        internal string? Job;
    }

    SmartPlan smart=new();

    static readonly (string Operator,string Text)[] Comparisons=[("Equals","is"),("Not equal","is not"),("Present","has any value"),("Today or later","is today or later"),("Before today","is before today")];
    static string Spoken(string comparison)=>Comparisons.Single(c=>c.Operator==comparison).Text;

    void StartSmart()
    {
        ClearGroups();
        smart=new();
        OpenGuide(new("Groups","Build a smart group",[
            new("Start","Who should be in the group?","Start from an example or build your own rule. Nothing changes until you review everyone affected.",DrawSmartStart)
                {Needs=()=>graph==null?"Connect a tenant to continue":smart.Chosen?null:"Choose a starting point"},
            new("Group","Which group should it fill?","",DrawSmartGroups){Needs=SmartGroupNeeds,Leave=PrepareSmartGroups},
            new("Attributes","Which attributes decide who belongs?","The rule reads these from each person’s profile.",DrawSmartAttributes)
                {Included=()=>smart.Template is {Mfa:false},Needs=()=>smart.Lines.Any(l=>FieldOf(l.Field)==null)?"Create or choose each attribute":null},
            new("Conditions","Check the rule","",DrawSmartRule){Needs=SmartRuleNeeds},
            new("Preview","","Nothing has changed yet. Choose a number to see those people.")
                {Page=GroupPage,Enter=PreviewSmart,Needs=()=>groupPlan==null?"Preview first":null},
            new("Run","When should it run?","",DrawSmartRun){Needs=()=>smart.Automatic==true?null:smart.Automatic==false?"Finish here, or choose Keep it updated":"Choose an option"},
            new("Safety","How many removals are normal?","A mistake in your data could remove a lot of people at once. The limit stops that.",DrawSmartLimit)
                {Included=()=>smart.Automatic==true,Needs=()=>SmartLimit()==null?"Enter a whole number from 0 to 10,000":null,Enter=()=>_=LoadSmartOwners()},
            new("Azure","Who will set it up in Azure?","The rule runs as an Azure Automation job in a workforce tenant with an Azure subscription.",body=>DrawAzure(body,smart))
                {Included=()=>smart.Automatic==true,Needs=()=>AzureNeeds(smart),Move=()=>AzureMove(smart,()=>OpenJob(SmartJob(),guide))},
            new("Save","Save the setup folder","",DrawSmartFolder){Included=()=>smart.Automatic==true && smart.HandOff!=false,Next="Finish",Needs=()=>smart.Folder==null?"Save the folder":null}
        ]){Need=SmartNeed,Closed=()=>{smart=new();GroupTable.Columns[0].Visibility=Visibility.Visible;ClearGroups();},TenantChanged=cleared=>{if(!cleared)return;smart=new();groupPlan=null;guide!.Current=guide.Included[0];}});
    }

    AccessNeed SmartNeed()
    {
        List<string> write=["GroupMember.ReadWrite.All"];
        if(smart.New!=false && !smart.Made)write.Add("Group.ReadWrite.All");
        if(smart.AttributeForm || smart.Template!=null && (inventory!=null || guide?.Current.Name=="Attributes") && smart.Lines.Any(l=>FieldOf(l.Field)==null))write.Add("IdentityUserFlow.ReadWrite.All");
        if(smart.Fill)write.Add("User.ReadUpdate.All");
        return new("Smart groups",["User.Read.All","GroupMember.Read.All","Application.Read.All",..SmartMfa?new[]{Graph.MfaScope}:[]],[..write]){Inline=true};
    }

    // ---- 1. Start ----

    void DrawSmartStart(StackPanel body)
    {
        void Show(Panel cards,bool mfa)
        {
            foreach(var template in SmartTemplate.All.Where(t=>t.Mfa==mfa))
                Choice(cards,template.Icon,template.Title,template.Detail,smart.Template==template,()=>{if(smart.Template!=template)UseSmartTemplate(template);});
        }
        Heading(body,"By what their profile says",0);
        var grid=CardGrid(body,3);
        Show(grid,false);
        Choice(grid,"\uE710","Start with a blank rule","Combine any attributes and MFA methods.",smart.Blank,()=>{if(!smart.Blank)UseSmartTemplate(null);});
        Heading(body,"By their MFA methods");
        Show(CardGrid(body,3),true);
        if(graph==null)Tip(body,"Connect a tenant to find its groups and attributes and to preview who is affected.");
        Action(Actions(body,10),"Use the rule editor instead (CSV lists and saved rules)",()=>{
            CloseGuide();
            StartRule();
        });
    }

    void UseSmartTemplate(SmartTemplate? template)
    {
        smart=new(){Template=template,Blank=template==null,Job=smart.Job};
        smart.Groups=template==null?[new()]:template.Groups.Select(g=>new SmartTarget{Value=g.Value,Name=g.Group}).ToList();
        smart.Lines=template==null?[new()]:template.Slots.Select(s=>new RuleLine{Field=template.Mfa?s.Name:"Custom · "+s.Name,Operator=s.Operator,Value=s.Value}).ToList();
    }

    // ---- 2. Groups ----

    void DrawSmartGroups(StackPanel body)
    {
        bool several=smart.PerGroup;
        var ways=CardGrid(body,2);
        void Use(bool fresh){if(smart.New==fresh)return;smart.New=fresh;smart.Made=smart.Accepted=false;foreach(var g in smart.Groups)g.Id=default;groupPlan=null;}
        Choice(ways,"\uE902",several?"Create new groups":"Create a new group",several?"One empty security group for each value.":"Starts as an empty security group.",smart.New==true,()=>Use(true));
        Choice(ways,"\uE716",several?"Use existing groups":"Use an existing group","For a group you already use. The rule takes over who is in it.",smart.New==false,()=>Use(false));
        if(smart.New==null)return;
        if(several)
        {
            Heading(body,smart.Template!.Slots[0].Name+" value and its group");
            Words(body,"Values must match exactly what is stored in the profile. Capital letters don’t matter.");
        }
        else Heading(body,smart.New==true?"Group name":"Group");
        foreach(var target in smart.Groups.ToArray())
        {
            var row=new Grid{Margin=new Thickness(0,0,0,10)};
            row.ColumnDefinitions.Add(new(){Width=several?new GridLength(1,GridUnitType.Star):new GridLength(0)});
            row.ColumnDefinitions.Add(new(){Width=new GridLength(2,GridUnitType.Star)});
            row.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            string label=several?target.Value+" group":"Group";
            if(several)
            {
                var value=Input("Attribute value",target.Value,text=>{target.Value=text;groupPlan=null;});
                value.Margin=new Thickness(0,0,10,0);
                row.Children.Add(value);
            }
            FrameworkElement name;
            if(smart.New==true)
            {
                var box=Input(label+" name",target.Name,text=>target.Name=text);
                box.IsEnabled=target.Id==default;
                name=box;
            }
            else
            {
                var picker=new DirectoryPicker();
                picker.Configure(graph?.Tenant.Id,LookupKind.SecurityGroups);
                if(target.Id!=default)picker.SetCreated(new(target.Id,target.Name));
                picker.Requested+=FindTargets;
                picker.TextChanged+=(_,_)=>{
                    Guid.TryParse(picker.Text,out var id);
                    if(id!=target.Id && target.Id!=default)
                    {
                        // Another group needs its own answer.
                        smart.Accepted=false;
                        foreach(var risk in body.Children.OfType<CheckBox>())risk.IsChecked=false;
                    }
                    if(id!=target.Id)groupPlan=null;
                    target.Id=id;
                    target.Name=picker.Entry.Text;
                    CheckScreen();
                };
                name=picker;
            }
            Grid.SetColumn(name,1);
            row.Children.Add(name);
            if(several && smart.Groups.Count>1 && !smart.Made)
            {
                var remove=new Button{Content="Remove",Style=(Style)Resources["Quiet"],Margin=new Thickness(10,0,0,0)};
                AutomationProperties.SetName(remove,"Remove "+target.Value);
                remove.Click+=(_,_)=>{smart.Groups.Remove(target);groupPlan=null;DrawScreen();};
                Grid.SetColumn(remove,2);
                row.Children.Add(remove);
            }
            body.Children.Add(row);
        }
        if(several && smart.Groups.Count<20 && !smart.Made)Action(Actions(body,0),"Add another value",()=>{smart.Groups.Add(new());DrawScreen();});
        if(smart.Made)Tip(body,"Created in your tenant. They stay empty until you run the rule.");
        else if(smart.New==true)Tip(body,"Continue creates "+(smart.Groups.Count==1?"the empty group":$"{smart.Groups.Count} empty groups")+" after you confirm. An empty group gives nobody access."+(graph?.Missing(SmartNeed().Write).Length>0?" If Microsoft asks, allow the access for the whole setup.":""));
        else
        {
            Words(body,"Choose cloud security groups with assigned members. Groups used for roles, email or synced from on-premises are refused.");
            string them=smart.Groups.Count==1?"this group":"these groups";
            Option(body,"\uE7BA",$"I understand the rule decides who is in {them}",$"People in {them} who don’t match are removed, and lose the access it gives them. You see who first.",smart.Accepted,on=>smart.Accepted=on);
        }
    }

    string? SmartGroupNeeds()
    {
        if(smart.New==null)return "Choose an option";
        if(smart.PerGroup && smart.Groups.Any(g=>g.Value==""))return "Enter each value";
        if(smart.PerGroup && smart.Groups.DistinctBy(g=>g.Value,StringComparer.OrdinalIgnoreCase).Count()!=smart.Groups.Count)return "Use each value once";
        if(smart.New==true)
            return smart.Groups.Any(g=>g.Name=="")?"Enter a name":smart.Groups.DistinctBy(g=>g.Name,StringComparer.OrdinalIgnoreCase).Count()!=smart.Groups.Count?"Use a different name for each group":null;
        if(smart.Groups.Any(g=>g.Id==default))return smart.Groups.Count==1?"Choose a group":"Choose each group";
        if(smart.Groups.DistinctBy(g=>g.Id).Count()!=smart.Groups.Count)return "Choose a different group for each value";
        return smart.Accepted?null:"Confirm the risk to continue";
    }

    internal static string AliasFor(string name)
    {
        var alias=Regex.Replace(name.Normalize(System.Text.NormalizationForm.FormD).ToLowerInvariant(),"[^a-z0-9]+","-").Trim('-');
        if(alias.Length>50)alias=alias[..50].TrimEnd('-');
        return alias==""?"group-"+Guid.NewGuid().ToString("N")[..8]:alias;
    }

    async Task<bool> PrepareSmartGroups()
    {
        if(graph is not {} directory)return false;
        var plan=smart;
        bool ready=false;
        if(plan.New==true && plan.Groups.Any(g=>g.Id==default))
        {
            // Everything the setup needs, in one sign-in.
            if(!await AskAccess(SmartNeed()) || smart!=plan || graph!=directory)return false;
            var missing=plan.Groups.Where(g=>g.Id==default).ToArray();
            var request=new GroupRequest(Goal.CreateGroup,Definitions:missing.Select(g=>new GroupSpec(g.Name,AliasFor(g.Name))).ToArray());
            GroupPlan? create=null;
            await Busy("Checking group names…",async ct=>{
                try{create=await new Groups(directory).Preview(request,(_,_)=>{},ct);}
                catch(InvalidDataException ex){Status.Text=ex.Message;}
            });
            if(create==null || smart!=plan || graph!=directory)return false;
            if(create.Rows.FirstOrDefault(r=>r.Action=="Blocked") is {} taken)
            {
                Status.Text=$"A group named “{taken.Label}”, or one with the same alias, already exists. Choose another name or use the existing group.";
                return false;
            }
            if(!Confirm(directory.Tenant,missing.Length==1?"Create this group?":"Create these groups?","Create",string.Join("\n",missing.Select(g=>g.Name))+"\n\nEmpty security groups with assigned members. No email address."))return false;
            await Busy("Creating…",async ct=>{
                try{await new Groups(directory).Apply(create,(_,_)=>{},ct);}
                catch(InvalidDataException ex){Status.Text=ex.Message;}
                refreshNeeded=true;
            });
            if(smart!=plan || graph!=directory)return false;
            for(int i=0;i<missing.Length;i++)
                if(create.Rows[i] is {Status:"Completed",Id:{} id})missing[i].Id=id;
            GroupId.InvalidateChoices();
            ReportId.InvalidateChoices();
            if(plan.Groups.Any(g=>g.Id==default))
            {
                Status.Text="Not every group was confirmed. Check Entra before trying again.";
                DrawScreen();
                return false;
            }
            plan.Made=true;
        }
        await Busy("Checking the group…",async ct=>{
            for(int attempt=1;;attempt++)
                try
                {
                    var found=await new Groups(directory).Describe(plan.Groups.Select(g=>g.Id),ct);
                    if(smart!=plan)return;
                    foreach(var item in found)plan.Groups.Single(g=>g.Id==item.Id).Name=item.Name;
                    plan.Details=null;
                    ready=true;
                    Status.Text="";
                    return;
                }
                catch(InvalidDataException ex){Status.Text=ex.Message;return;}
                // A new group can take a few seconds to appear.
                catch(GraphError ex) when(ex.Status==404 && plan.Made && attempt<6){await Task.Delay(2000,ct);}
                catch(GraphError ex){Status.Text=ex.Status==404?"This group no longer exists.":$"Couldn’t read the group (HTTP {ex.Status}). Check your access.";return;}
        });
        return ready;
    }

    // ---- 3. Attributes ----

    UpdateField? FieldOf(string key)=>customFields.GetValueOrDefault(key)??(UpdateField.Standard.ContainsKey(key)?new UpdateField(-1,key):MfaFacts.Field(key));
    bool SmartMfa=>smart.Lines.Any(l=>MfaFacts.Field(l.Field)!=null);
    bool OnlySmartMfa=>smart.Lines.All(l=>MfaFacts.Field(l.Field)!=null);

    // User flows where customers can type this value themselves.
    string[] SignUpFlows(string attribute)=>inventory?.In(Graph.Flows).Where(flow=>(flow.Fields.GetValueOrDefault("Sign-up inputs")??"").Split('\n')
        .Any(line=>line.Split(" · ") is var parts && parts.Contains("attribute = "+attribute,StringComparer.OrdinalIgnoreCase) &&
            !parts.Contains("hidden = true",StringComparer.OrdinalIgnoreCase) && !parts.Contains("editable = false",StringComparer.OrdinalIgnoreCase))).Select(flow=>flow.Name).ToArray()??[];

    void WarnAboutSignUp(StackPanel body)
    {
        if(OnlySmartMfa)return;
        foreach(var field in smart.Lines.Select(l=>FieldOf(l.Field)).OfType<UpdateField>().DistinctBy(f=>f.Name))
            if(SignUpFlows(field.Name) is {Length:>0} flows)
                Tip(body,$"Customers can fill in {(field.Extension?field.Name[43..]:Friendly(field.Name))} themselves when they sign up with {string.Join(", ",flows)}. They could give themselves access. Hide it in the user flow, or use another attribute.",warn:true);
        if(inventory==null || inventory.Issues.ContainsKey(Graph.Flows))
            Words(body,"Your user flows couldn’t be checked. Make sure customers can’t type these values when they sign up.",top:12);
    }

    void DrawSmartAttributes(StackPanel body)
    {
        var template=smart.Template!;
        for(int i=0;i<template.Slots.Length;i++)
        {
            var slot=template.Slots[i];
            var line=smart.Lines[i];
            bool found=FieldOf(line.Field)!=null;
            var suited=customFields.Where(f=>f.Value.Type==(slot.YesNo?"Boolean":"String")).Select(f=>f.Key).Concat(slot.YesNo?[]:UpdateField.Standard.Keys).ToArray();
            var side=new DockPanel();
            if(!found)
            {
                var create=new Button{Content="Create it",Margin=new Thickness(8,0,0,0)};
                AutomationProperties.SetName(create,"Create "+slot.Name);
                create.Click+=(_,_)=>_=CreateSmartAttribute(slot.Name,slot.Purpose,slot.YesNo);
                DockPanel.SetDock(create,Dock.Right);
                side.Children.Add(create);
            }
            side.Children.Add(Pick(slot.Name+" attribute",suited,found?line.Field:null,key=>{line.Field=key;groupPlan=null;}));
            Row(body,slot.Name,slot.Purpose+(slot.YesNo?" · true or false":"")+(found?"":" · Not in this tenant yet"),side,found);
        }
        if(smart.Lines.Any(l=>FieldOf(l.Field)==null))
            Words(body,"Create it adds a custom user attribute to your tenant. Its name and type can’t be changed later. You can also choose one you already have.");
        if(customFields.Count==0)Action(Actions(body,0),"Look for custom attributes again",async()=>{await Busy("Finding custom user attributes…",ct=>ReadAttributes(ct,true));DrawScreen();});
        Heading(body,"Who keeps this up to date?");
        Words(body,template.Upkeep+" To change many people at once, use Users > Update users.");
        WarnAboutSignUp(body);
    }

    async Task CreateSmartAttribute(string name,string purpose,bool yesNo)
    {
        if(graph is not {} directory || running!=null)return;
        if(customFields.ContainsKey("Custom · "+name)){Status.Text="This attribute already exists.";return;}
        if(!Confirm(directory.Tenant,$"Create {name}?","Create attribute",$"{name}\n{purpose}\nType: {(yesNo?"true or false":"text")}\n\nThe name and type can’t be changed later. Nobody has a value until you set one."))return;
        await Busy(log:"Creating a custom attribute",message:$"Creating {name}…",action:async ct=>{
            try
            {
                await directory.CreateAttribute(name,purpose,yesNo,ct);
                refreshNeeded=true;
                smart.Fresh.Add(name);
                // It can take a moment to appear in the directory.
                for(int attempt=0;attempt<6 && graph==directory;attempt++)
                {
                    if(attempt>0)await Task.Delay(2000,ct);
                    await ReadAttributes(ct,true);
                    if(customFields.ContainsKey("Custom · "+name)){smart.AttributeForm=false;smart.AttributeName="";Status.Text=$"{name} is ready.";return;}
                }
                Status.Text=$"{name} was created but isn’t visible yet. Wait a minute, then look for custom attributes again.";
            }
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(GraphError ex){Status.Text=$"The attribute wasn’t created (HTTP {ex.Status}{ex.Reason}). You need the External ID User Flow Attribute Administrator role.";}
        });
        DrawScreen();
    }

    // ---- 4. Conditions ----

    void DrawSmartRule(StackPanel body)
    {
        if(smart.PerGroup)Words(body,$"Each group gets the people whose {Friendly(smart.Lines[0].Field)} matches its value. Add more conditions if they apply to every group.");
        if(smart.Lines.Count>1)
        {
            var join=Pick("Combine conditions",["Everyone who meets all of these","Everyone who meets any of these"],smart.Any?"Everyone who meets any of these":"Everyone who meets all of these",t=>{smart.Any=t.Contains("any");Changed();});
            join.HorizontalAlignment=HorizontalAlignment.Left;
            join.Width=330;
            join.Margin=new Thickness(0,0,0,12);
            body.Children.Add(join);
        }
        var fields=MfaFacts.All.Select(f=>f.Key).Concat(UpdateField.Standard.Keys).Concat(customFields.Keys).ToArray();
        for(int i=0;i<smart.Lines.Count;i++)
        {
            var line=smart.Lines[i];
            bool fixedValue=smart.PerGroup && i==0;
            string type=FieldOf(line.Field)?.Type??"String";
            bool mfa=MfaFacts.Field(line.Field)!=null;
            var row=new Grid{Margin=new Thickness(0,0,0,10)};
            foreach(var width in new[]{new GridLength(1.4,GridUnitType.Star),new GridLength(170),new GridLength(1.2,GridUnitType.Star),new GridLength(96)})row.ColumnDefinitions.Add(new(){Width=width});
            void Add(FrameworkElement item,int column){item.Margin=new Thickness(0,0,column<3?10:0,0);Grid.SetColumn(item,column);row.Children.Add(item);}
            var pick=Pick("Attribute "+(i+1),fields,line.Field,key=>{
                bool before=SmartMfa;
                line.Field=key;
                if(MfaFacts.Field(key)!=null)line.Operator="Equals";
                var now=FieldOf(key)?.Type;
                if(now!="String" && line.Operator is "Today or later" or "Before today")line.Operator="Equals";
                line.Value=now=="Boolean"?"true":"";
                Changed();
                if(before!=SmartMfa)UpdateAccess();
            });
            pick.IsEnabled=smart.Template==null || i>=smart.Template.Slots.Length;
            Add(pick,0);
            var options=Comparisons.Where(c=>type=="String" || c.Operator is "Equals" or "Not equal" or "Present").Select(c=>c.Text);
            var compare=Pick("Comparison "+(i+1),options,Spoken(line.Operator),text=>{line.Operator=Comparisons.Single(c=>c.Text==text).Operator;Changed();});
            compare.IsEnabled=!fixedValue && !mfa;
            Add(compare,1);
            if(fixedValue)Add(new TextBlock{Text=string.Join(", ",smart.Groups.Select(g=>g.Value)),Foreground=Muted,VerticalAlignment=VerticalAlignment.Center},2);
            else if(SmartCondition.TakesValue(line.Operator))
                Add(mfa?Pick("Value "+(i+1),["set up","not set up"],line.Value=="true"?"set up":"not set up",text=>{line.Value=text=="set up"?"true":"false";Changed();}):type=="Boolean"?Pick("Value "+(i+1),["true","false"],line.Value,text=>{line.Value=text;Changed();}):Input("Value "+(i+1),line.Value,text=>{line.Value=text;Changed();}),2);
            if(smart.Lines.Count>1 && (smart.Template==null || i>=smart.Template.Slots.Length))
            {
                var remove=new Button{Content="Remove",Style=(Style)Resources["Quiet"],Padding=new Thickness(10,7,10,7)};
                AutomationProperties.SetName(remove,"Remove condition "+(i+1));
                remove.Click+=(_,_)=>{smart.Lines.Remove(line);Changed();DrawScreen();};
                Add(remove,3);
            }
            body.Children.Add(row);
        }
        var actions=Actions(body,0);
        if(smart.Lines.Count<8)Action(actions,"Add a condition",()=>{smart.Lines.Add(new());Changed();DrawScreen();});
        if(!OnlySmartMfa || smart.AttributeForm)Action(actions,smart.AttributeForm?"Cancel new attribute":"Create an attribute…",()=>{smart.AttributeForm=!smart.AttributeForm;DrawScreen();UpdateAccess();});
        if(smart.AttributeForm)
        {
            Row(body,"New attribute","Letters and numbers. Can’t be renamed later",Input("New attribute name",smart.AttributeName,text=>smart.AttributeName=text));
            Row(body,"Type","For a date, use text such as 2026-12-31",Pick("New attribute type",["Text","True or false"],smart.AttributeYesNo?"True or false":"Text",text=>smart.AttributeYesNo=text!="Text"));
            Action(Actions(body,0),"Create",()=>_=CreateSmartAttribute(smart.AttributeName,"Used by a smart group",smart.AttributeYesNo));
        }
        if(SmartMfa)
        {
            if(smart.Template is {Mfa:true} example)Words(body,example.Upkeep,top:8);
            if(smart.Lines.Any(l=>l.Field==MfaFacts.All[0].Key))Tip(body,"Email codes don’t count. They work for everyone with an email address, so nobody sets them up. Someone without a method here can still pass MFA with an email code.");
        }
        Words(body,OnlySmartMfa?"If someone’s methods can’t be read, nothing changes for them and they are listed for you. With many thousands of people, reading takes a while.":
            $"People with a blank attribute{(SmartMfa?", or MFA methods that can’t be read,":"")} are never added. If they are already in the group, they stay and are listed for you.",top:8);
        WarnAboutSignUp(body);
        Heading(body,"Try it on one person");
        DrawGiveValue(body);
        var test=new DockPanel();
        var run=new Button{Content="Check",Style=(Style)Resources["Quiet"],Margin=new Thickness(10,0,0,0)};
        run.Click+=(_,_)=>_=TestSmartRule();
        DockPanel.SetDock(run,Dock.Right);
        test.Children.Add(run);
        test.Children.Add(Input("Sign-in email or object ID",smart.TestKey,text=>smart.TestKey=text,"Sign-in email or object ID"));
        Row(body,"Sign-in email or object ID",smart.Fill?"The existing user to change":SmartMfa?"Reads one profile and its MFA methods. Changes nothing":"Reads one profile. Changes nothing",test);
        DrawValueForm(body);
        if(smart.TestNote!="")Tip(body,smart.TestNote,warn:true);
        if(smart.Test is {} person)DrawPersonCheck(body,person);

        void Changed(){groupPlan=null;smart.Test=null;smart.TestNote="";smart.Given.Clear();CheckScreen();}
    }

    void DrawPersonCheck(StackPanel body,PersonCheck person)
    {
        var joins=person.Groups.Where(g=>g.Match==true).Select(g=>smart.Groups.Single(t=>t.Id==g.Group).Name).ToArray();
        string result=!person.Customer?"Not added. This account is disabled or isn’t a customer.":joins.Length>0?"Belongs in "+string.Join(", ",joins)+".":
            person.Groups.Any(g=>g.Match==null)?"Can’t be decided because a value is blank, isn’t a valid date or couldn’t be read. Not added.":"Doesn’t match.";
        Heading(body,person.Name,10);
        Words(body,result,muted:false);
        if(person.GroupValue!=null)Row(body,Friendly(smart.Lines[0].Field),"Decides the group",new TextBlock{Text=person.GroupValue==""?"Blank":person.GroupValue},joins.Length>0);
        foreach(var (condition,value,ok) in person.Parts)
            if(condition.Mfa)Row(body,Friendly(condition.Field.Name),"The rule asks for “"+(condition.Value=="true"?"set up":"not set up")+"”",new TextBlock{Text=value==""?"Couldn’t be read":value.Equals("true",StringComparison.OrdinalIgnoreCase)?"Set up":"Not set up"},ok==true);
            else Row(body,(condition.Field.Extension?condition.Field.Name[43..]:Friendly(condition.Field.Name))+" "+Spoken(condition.Operator)+" "+condition.Value,"",new TextBlock{Text=value==""?"Blank":value},ok==true);
    }

    string? SmartRuleNeeds()
    {
        if(smart.Lines.Any(l=>FieldOf(l.Field)==null))return "Choose an attribute";
        for(int i=smart.PerGroup?1:0;i<smart.Lines.Count;i++)
            if(SmartCondition.TakesValue(smart.Lines[i].Operator) && smart.Lines[i].Value=="")return "Enter each value";
        try{SmartRequest().Validate();return null;}
        catch(InvalidDataException ex){return ex.Message;}
    }

    GroupRequest SmartRequest()
    {
        SmartCondition Read(RuleLine line)=>new(FieldOf(line.Field)??new(-1,line.Field),line.Operator,SmartCondition.TakesValue(line.Operator)?line.Value:"");
        var first=Read(smart.Lines[0]);
        return new(Goal.Reconcile,smart.Groups[0].Id,Attribute:first.Field,Operator:first.Operator,Expected:smart.PerGroup?smart.Groups[0].Value:first.Value,
            More:smart.Lines.Skip(1).Select(Read).ToArray(),Any:smart.Any,Prune:true,Limit:10000,
            Values:smart.PerGroup?smart.Groups.Select(g=>new GroupValue(g.Id,g.Value)).ToArray():null);
    }

    async Task TestSmartRule()
    {
        if(graph is not {} directory || running!=null)return;
        smart.Test=null;
        if(SmartRuleNeeds() is {} missing){smart.TestNote=missing+" first.";DrawScreen();return;}
        if(smart.TestKey==""){smart.TestNote="Enter an email address or object ID.";DrawScreen();return;}
        var plan=smart;
        await Busy("Reading one profile…",async ct=>{
            try
            {
                var found=await new Groups(directory).Explain(SmartRequest(),plan.TestKey,ct);
                plan.Test=found;
                plan.TestNote=found==null?"No unique person was found with that email or ID.":"";
                Status.Text="";
            }
            catch(InvalidDataException ex){plan.TestNote=ex.Message;}
        });
        if(smart==plan)DrawScreen();
    }

    // ---- 5. Preview ----

    async void PreviewSmart()
    {
        TargetColumn.Visibility=smart.Groups.Count>1?Visibility.Visible:Visibility.Collapsed;
        MemberIdColumn.Visibility=smart.Groups.Count>1?Visibility.Collapsed:Visibility.Visible;
        GroupTable.Columns[0].Visibility=Visibility.Collapsed;
        if(groupPlan==null || smart.Applied)
        {
            smart.Applied=false;
            smart.Filter="";
            smart.Folder=smart.Script=null;
            groupPlan=null;
            GroupTable.ItemsSource=null;
            GroupCounts.Children.Clear();
            GroupBlank.Visibility=Visibility.Visible;
            GroupBlankText.Text="Reading people and members…";
            CheckScreen();
            var plan=smart;
            await RunPreview(SmartRequest());
            if(smart!=plan || guide==null)return;
        }
        ShowSmartRows();
        CheckScreen();
    }

    void ShowSmartRows()
    {
        GroupCounts.Children.Clear();
        if(groupPlan is not {} plan){GroupBlank.Visibility=Visibility.Visible;GroupBlankText.Text="The preview didn’t finish";GuideHosted.Text=Status.Text;return;}
        (string Name,string Label,GroupRow[] Rows)[] sets=[
            ("Add","will be added",plan.Rows.Where(r=>r.Action=="Add").ToArray()),("Remove","will be removed",plan.Rows.Where(r=>r.Action=="Remove").ToArray()),
            ("Keep","stay in the group",plan.Rows.Where(r=>r.Action=="Keep").ToArray()),("Undecided",OnlySmartMfa?"kept, couldn’t be read":SmartMfa?"kept, not decided":"kept, value is blank",plan.Rows.Where(r=>r.Action=="Unknown" && r.Member).ToArray())];
        if(smart.Filter=="")smart.Filter=(sets.Skip(1).Take(1).Concat(sets).FirstOrDefault(s=>s.Rows.Length>0)).Name??"Add";
        foreach(var set in sets)
        {
            var text=new StackPanel();
            text.Children.Add(new TextBlock{Text=set.Rows.Length.ToString("N0"),FontSize=24,FontWeight=FontWeights.SemiBold,Foreground=set.Name=="Remove" && set.Rows.Length>0?Amber:Ink});
            text.Children.Add(new TextBlock{Text=set.Label,FontSize=13,Foreground=Muted});
            var card=new RadioButton{Style=(Style)FindResource("BrandChoice"),GroupName="SmartCounts",IsChecked=smart.Filter==set.Name,Content=text,Margin=new Thickness(6,0,6,0)};
            AutomationProperties.SetName(card,$"{set.Rows.Length} {set.Label}");
            card.Click+=(_,_)=>{smart.Filter=set.Name;ShowSmartRows();};
            GroupCounts.Children.Add(card);
        }
        var shown=sets.Single(s=>s.Name==smart.Filter).Rows;
        GroupTable.ItemsSource=shown;
        GroupBlank.Visibility=shown.Length>0?Visibility.Collapsed:Visibility.Visible;
        GroupBlankText.Text="Nobody here";
        int blank=plan.Rows.Count(r=>r.Action=="Unknown" && !r.Member);
        GuideHosted.Text=plan.Emptied is {} empty?$"Nobody matches the rule for {empty.TargetName}, so it would be emptied. That is blocked. Go back and check the attribute.":
            smart.Filter=="Remove" && shown.Length>0?"These people no longer match and will lose this group. That includes people who were added by hand.":
            "Nothing has changed yet. Choose a number to see those people."+(blank>0?$" {blank:N0} other people {(SmartMfa?"couldn’t be decided":"have a blank attribute")} and won’t be added.":"");
    }

    // ---- 6. Run ----

    void DrawSmartRun(StackPanel body)
    {
        var plan=groupPlan;
        int add=plan?.Rows.Count(r=>r.Action=="Add")??0,remove=plan?.Rows.Count(r=>r.Action=="Remove")??0;
        var ways=CardGrid(body,2);
        Choice(ways,"\uE768","Run it once now","Make the changes you just reviewed.",smart.Automatic==false,()=>smart.Automatic=false);
        Choice(ways,"\uE895","Keep it updated","An Azure job checks everyone every hour or every day.",smart.Automatic==true,()=>smart.Automatic=true);
        if(smart.Automatic==null || plan==null)return;
        if(smart.Automatic==true)
        {
            if(plan.CanApply && !smart.Applied)Tip(body,$"{add:N0} additions and {remove:N0} removals are waiting now. You can run it once first, so the scheduled job starts from a clean group.");
            return;
        }
        if(smart.Applied)
        {
            int done=plan.Rows.Count(r=>r.Status=="Completed"),wanted=plan.Rows.Count(r=>r.Changes);
            Tip(body,done==wanted?$"Done. {done:N0} changes were made. To keep the group in step from now on, choose Keep it updated.":
                $"Stopped after {done:N0} of {wanted:N0} changes. Check the group in Entra, then go back and preview again.",warn:done!=wanted);
            Action(Actions(body,12),"Export results…",()=>ExportGroups(this,new()));
            return;
        }
        Heading(body,"Ready to run");
        Words(body,plan.CanApply?$"{add:N0} people will be added and {remove:N0} removed. The app checks everyone again first and stops if anything changed.":
            plan.Emptied!=null?"Nobody matches the rule, so the group would be emptied. Go back and check the attribute.":
            plan.ExceedsLimit?"This is more than 10,000 changes. Use Keep it updated, or narrow the rule.":"The group is already up to date.");
        var actions=Actions(body,4);
        if(plan.CanApply)Action(actions,"Apply these changes",async()=>{
            await ApplyPlan();
            smart.Applied=plan.Rows.Any(r=>r.Status!="Preview");
            smart.Details=null;
            DrawScreen();
        },quiet:false);
        Action(actions,"Save as a PowerShell script…",SaveSmartScript);
        if(smart.Script!=null)Tip(body,smart.Script);
    }

    void SaveSmartScript()
    {
        if(graph==null)return;
        try
        {
            var code=ScriptExport.Build(Goal.Reconcile,graph.Tenant.Id,group:SmartRequest());
            var dialog=ScriptDialog("EEID-SmartGroup.ps1");
            if(dialog.ShowDialog(this)!=true)return;
            File.WriteAllText(dialog.FileName,code);
            smart.Script=$"Saved {dialog.SafeFileName}. It previews first. Add -Apply to make changes after you confirm in PowerShell.";
            DrawScreen();
            Status.Text="Script saved. It shows a preview first.";
            ScriptSaved(dialog.FileName);
        }
        catch(InvalidDataException ex){Status.Text=ex.Message;}
        catch(Exception){Status.Text="Cannot save the script. Check folder permissions.";}
    }

    // ---- 7. Removal limit ----

    int Pending(Guid group)=>groupPlan is {} plan && !smart.Applied?plan.Rows.Count(r=>r.TargetId==group && r.Action=="Remove"):0;
    // A tenth of the members, but never so low that ordinary changes stop the job.
    int SuggestedLimit()=>groupPlan is {} plan?Math.Clamp((int)Math.Ceiling(plan.Rows.Where(r=>r.Action is "Add" or "Keep").GroupBy(r=>r.TargetId).Select(g=>g.Count()).DefaultIfEmpty().Max()/10.0),10,10000):10;
    int? SmartLimit()=>smart.Limit==""?SuggestedLimit():int.TryParse(smart.Limit,NumberStyles.None,CultureInfo.InvariantCulture,out int limit) && limit<=10000?limit:null;

    async Task LoadSmartOwners()
    {
        if(graph is not {} directory || smart.Details!=null || running!=null)return;
        var plan=smart;
        await Busy("Reading group owners…",async ct=>{
            try{plan.Details=await new Groups(directory).Describe(plan.Groups.Select(g=>g.Id),ct,owners:true);Status.Text="";}
            catch(InvalidDataException ex){Status.Text=ex.Message;}
        });
        if(smart==plan && guide?.Current.Name=="Safety")DrawScreen();
    }

    void DrawSmartLimit(StackPanel body)
    {
        int suggested=SuggestedLimit();
        var box=Input("Removal limit",smart.Limit==""?suggested.ToString(CultureInfo.InvariantCulture):smart.Limit,text=>{smart.Limit=text==""?"-":text;smart.Folder=null;});
        Row(body,"Stop if more than this many people would be removed",$"In one run, for each group. Suggested: {suggested:N0}, about a tenth of the members",box);
        if(smart.Groups.Where(g=>Pending(g.Id)>(SmartLimit()??0)).ToArray() is {Length:>0} over)
            Tip(body,$"The first run would stop: {string.Join(", ",over.Select(g=>$"{Pending(g.Id):N0} people would leave {g.Name}"))}. Run it once now from the step before, or approve it with the tag below.",warn:true);
        Heading(body,"When a run goes over the limit");
        Words(body,"Nothing changes in that group and the job shows as failed. The error gives the numbers and the exact text that approves it.");
        Words(body,"To approve it, someone adds this text to the group’s description in Entra. Nobody has to edit the runbook:");
        body.Children.Add(CodeLine(new RemovalTag(Math.Max(suggested*5,50),SmartCondition.Today().AddDays(7)).Text));
        Words(body,"It works for that group only and ends after the date. You can also use Groups > Approve an automated removal.",top:8);
        Heading(body,"Who can approve");
        if(smart.Details==null)Words(body,"Group owners and anyone who can edit groups in your tenant.");
        else foreach(var group in smart.Details)
            Words(body,$"{group.Name}: "+(group.Owners.Length==0?"no owners, so only administrators who can edit groups.":string.Join(", ",group.Owners.Take(8))+(group.Owners.Length>8?$" and {group.Owners.Length-8} more":"")+", plus administrators who can edit groups."));
        Heading(body,"How often should it run?");
        var often=CardGrid(body,2);
        Choice(often,"\uE787","Every day","Enough for most groups.",!smart.Hourly,()=>{smart.Hourly=false;smart.Folder=null;});
        Choice(often,"\uE823","Every hour","When people are waiting for access.",smart.Hourly,()=>{smart.Hourly=true;smart.Folder=null;});
    }

    internal SmartHandoff BuildHandoff()
    {
        var request=SmartRequest();
        request.Validate();
        var saved=SavedRule.From(graph!.Tenant.Id,request) with{Remove=true,RemoveLimit=SmartLimit()??throw new InvalidDataException("Check the removal limit."),
            Groups=smart.Groups.Select(g=>new SavedGroup(g.Id,g.Name,smart.PerGroup?g.Value:null)).ToArray()};
        return new(saved,graph.Tenant.Name,smart.Groups.Count==1?smart.Groups[0].Name:smart.Template!.Title,smart.Hourly);
    }

    internal string SmartJobName=>smart.Job??AzureJob.NameFor(SmartHandoff.Book,graph!.Tenant.Id,smart.Groups.Select(g=>g.Id));

    internal AzureJob SmartJob()
    {
        var hand=BuildHandoff();
        // What the last preview found, for the comparison after the test.
        JobCount[]? expected=groupPlan is {} plan?[..hand.Rule.Groups!.Select(g=>new JobCount(g.Id.ToString(),g.Name,smart.Applied?0:plan.Rows.Count(r=>r.TargetId==g.Id && r.Action=="Add"),Pending(g.Id)))]:null;
        return new(SmartHandoff.Book,SmartJobName,hand.Rule.Tenant,hand.TenantName,hand.Title,hand.Hourly,SmartHandoff.Runbook(hand.Rule),hand.Reads,expected);
    }

    void DrawSmartFolder(StackPanel body)=>DrawFolder(body,smart,"It holds the runbook, your rule, and your group names and IDs, but no passwords or keys.",[
            ("START-HERE.md","Set it up, step by step","What the job does and the order of the steps"),("SmartGroups.ps1","The runbook","Your rule, limit and group IDs are built in"),
            ("Deploy.ps1","Creates the job as a draft","Shows what it would do first. Never publishes"),("PERMISSIONS.md","Access for the job","The app, certificate and Graph permissions"),
            ("settings.json","The rule in plain values","For reviews and change records"),("TEST-PLAN.md","Checks before going live","Six short tests"),("REMOVALS.md","Limit and approval tag","For the people who own the group"),("ROLLBACK.md","Stop or undo","How to find and reverse changes")],
        " Give REMOVALS.md to the group’s owners, so they know how to approve a large removal.",parent=>BuildHandoff().Save(parent));

    // ---- Approve an automated removal ----

    sealed class ApprovalPlan
    {
        internal Guid Id;
        internal string Name="",Count="",Until=SmartCondition.Today().AddDays(7).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        internal GroupDetails? Group;
        internal string Done="";
    }

    ApprovalPlan approval=new();

    void StartRemovalTag(object sender,RoutedEventArgs e)
    {
        approval=new();
        OpenGuide(new("Smart groups","Approve an automated removal",[
            new("Group","Which group was stopped?","The failed job names the group and says how many people would be removed.",body=>{
                var picker=new DirectoryPicker();
                picker.Configure(graph?.Tenant.Id,LookupKind.SecurityGroups);
                if(approval.Id!=default)picker.SetCreated(new(approval.Id,approval.Name));
                picker.Requested+=FindTargets;
                picker.TextChanged+=(_,_)=>{Guid.TryParse(picker.Text,out approval.Id);approval.Name=picker.Entry.Text;CheckScreen();};
                body.Children.Add(picker);
                Words(body,"Only for a smart group that Azure Automation updates on a schedule. A group you update by hand or here in the app doesn’t need this.",top:12);
                Tip(body,"The approval is a short tag in the group’s description. It raises the removal limit for this group until the date you choose. It doesn’t remove anyone by itself.");
            }){Needs=()=>graph==null?"Connect a tenant to continue":approval.Id==default?"Choose a group":null,Leave=LoadApproval},
            new("Approval","How many removals do you approve?","Use the number from the failed job. The approval ends after the date you choose (UTC).",DrawApproval)
                {Next="Finish",Needs=()=>approval.Done!=""?null:"Add the tag, or exit setup"}
        ]){Need=()=>new("Approve a removal",["GroupMember.Read.All"],["Group.ReadWrite.All"]),Closed=()=>approval=new(),TenantChanged=cleared=>{if(cleared){approval=new();guide!.Current=guide.Included[0];}}});
    }

    async Task<bool> LoadApproval()
    {
        if(graph is not {} directory)return false;
        var plan=approval;
        plan.Group=null;
        await Busy("Reading the group…",async ct=>{
            try{plan.Group=(await new Groups(directory).Describe([plan.Id],ct,owners:true))[0];Status.Text="";}
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(GraphError ex) when(ex.Status==404){Status.Text="This group no longer exists.";}
        });
        return approval==plan && plan.Group!=null;
    }

    internal RemovalTag? ApprovalTag()=>int.TryParse(approval.Count,NumberStyles.None,CultureInfo.InvariantCulture,out int count) && count is >0 and <=99999 &&
        DateOnly.TryParseExact(approval.Until,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var until) && until>=SmartCondition.Today()?new(count,until):null;

    void DrawApproval(StackPanel body)
    {
        var group=approval.Group!;
        Heading(body,$"{group.Name} · {group.Members:N0} members",0);
        var (tag,note)=RemovalTag.Read(group.Description,SmartCondition.Today());
        if(tag!=null)Words(body,$"Now approved: up to {tag.Limit:N0} removals until {tag.Until:yyyy-MM-dd}.",muted:false);
        else if(note!="")Tip(body,note,warn:true);
        else Words(body,"No approval is set. The job uses its normal limit.");
        var preview=CodeLine("");
        void Show()=>((TextBox)preview.Child).Text=ApprovalTag()?.Text??"Enter a number and a date from today on";
        Row(body,"Most people one run may remove",$"The group has {group.Members:N0} members now",Input("Removals to approve",approval.Count,text=>{approval.Count=text;Show();}));
        Row(body,"Last day","Year-month-day. Keep it short",Input("Approval end date",approval.Until,text=>{approval.Until=text;Show();}));
        Show();
        body.Children.Add(preview);
        var actions=Actions(body,12);
        Action(actions,"Add to the group",()=>_=SaveApproval(false),quiet:false);
        if(tag!=null || note!="")Action(actions,"Remove the tag",()=>_=SaveApproval(true));
        Words(body,"You can also paste this text into the description in Entra yourself. "+(group.Owners.Length==0?"This group has no owners.":"Owners who can do that: "+string.Join(", ",group.Owners.Take(8))+(group.Owners.Length>8?$" and {group.Owners.Length-8} more.":".")),top:6);
        if(approval.Done!="")Tip(body,approval.Done);
    }

    async Task SaveApproval(bool remove)
    {
        if(graph is not {} directory || running!=null || approval.Group is not {} group)return;
        var tag=remove?null:ApprovalTag();
        if(!remove && tag==null){Status.Text="Enter a number and a date from today on.";return;}
        var text=RemovalTag.Write(group.Description,tag);
        if(!Confirm(directory.Tenant,remove?"Remove the approval?":"Approve this removal?",remove?"Remove tag":"Add tag",$"{group.Name}\n{group.Id}\n\nNew description:\n{(text==""?"(empty)":text)}",
            tag==null?null:[$"The job may remove up to {tag.Limit:N0} people from this group in each run until {tag.Until:yyyy-MM-dd}."]))return;
        var plan=approval;
        await Busy("Updating the description…",async ct=>{
            try
            {
                await directory.SetGroupDescription(group.Id,group.Description,text,ct);
                plan.Group=group with{Description=text};
                plan.Done=remove?"The approval was removed. The job uses its normal limit.":"Approved. Run the job again, or wait for the next scheduled run.";
                Status.Text="";
            }
            catch(InvalidDataException ex){Status.Text=ex.Message;}
            catch(GraphError ex){Status.Text=$"The description wasn’t changed (HTTP {ex.Status}{ex.Reason}).";}
        });
        if(approval==plan)DrawScreen();
    }
}
