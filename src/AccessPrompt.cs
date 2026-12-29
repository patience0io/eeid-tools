using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Eeid;

// Delegated permissions a task uses. Read covers previews and results, Write covers changes made in this app.
internal sealed record AccessNeed(string Task,string[] Read,string[] Write)
{
    static readonly HashSet<string> Privileged=["Application.ReadWrite.All","AppRoleAssignment.ReadWrite.All","Organization.ReadWrite.All",Graph.AsUser];
    // The page's own button asks for the access, so the line above it only shows after a refusal.
    internal bool Inline {get;init;}
    internal bool Elevated=>Write.Any(Privileged.Contains);

    internal static AccessNeed For(Goal goal)
    {
        var tool=ScriptExport.For(goal);
        return new(tool.Title,tool.ReadScopes,tool.WriteScope==null?[]:[tool.WriteScope]);
    }
}

// What the connected app registration allows a tool to do.
public enum ToolAccess{Full,ReadOnly,Missing}

// One line per task: what is missing, and one action that asks Microsoft Entra for it.
public sealed class AccessPrompt:Border
{
    public static readonly DependencyProperty AccessProperty=DependencyProperty.RegisterAttached(
        "Access",typeof(ToolAccess),typeof(AccessPrompt),new PropertyMetadata(ToolAccess.Full));
    // The card around this button already says what is missing.
    public static readonly DependencyProperty TaggedProperty=DependencyProperty.RegisterAttached(
        "Tagged",typeof(bool),typeof(AccessPrompt),new PropertyMetadata(false));
    public static bool GetTagged(DependencyObject item)=>(bool)item.GetValue(TaggedProperty);
    public static void SetTagged(DependencyObject item,bool value)=>item.SetValue(TaggedProperty,value);
    // A short label beside a task card's icon.
    public static readonly DependencyProperty BadgeProperty=DependencyProperty.RegisterAttached("Badge",typeof(string),typeof(AccessPrompt),
        new PropertyMetadata("",(item,e)=>item.SetValue(HasBadgeKey,e.NewValue is string {Length:>0})));
    static readonly DependencyPropertyKey HasBadgeKey=DependencyProperty.RegisterAttachedReadOnly("HasBadge",typeof(bool),typeof(AccessPrompt),new PropertyMetadata(false));
    public static readonly DependencyProperty HasBadgeProperty=HasBadgeKey.DependencyProperty;
    public static string GetBadge(DependencyObject item)=>(string)item.GetValue(BadgeProperty);
    public static void SetBadge(DependencyObject item,string value)=>item.SetValue(BadgeProperty,value);
    public static bool GetHasBadge(DependencyObject item)=>(bool)item.GetValue(HasBadgeProperty);
    public static ToolAccess GetAccess(DependencyObject item)=>(ToolAccess)item.GetValue(AccessProperty);
    public static void SetAccess(DependencyObject item,ToolAccess value)=>item.SetValue(AccessProperty,value);

    internal TextBlock Summary {get;}=new(){FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Foreground=Paint(0x16,0x2F,0x42)};
    internal TextBlock Detail {get;}=new(){TextWrapping=TextWrapping.Wrap,FontSize=13,Margin=new Thickness(0,3,0,0),Foreground=Paint(0x40,0x59,0x70)};
    internal Button Grant {get;}=new(){Content="Grant access   ↗",Padding=new Thickness(12,8,12,8)};
    internal Button Copy {get;}=new(){Content="Copy request",Padding=new Thickness(11,8,11,8),Margin=new Thickness(0,0,8,0)};
    internal Button Hide {get;}=new(){Content="Not now",Padding=new Thickness(11,8,11,8),Margin=new Thickness(8,0,0,0)};
    internal string[] Missing {get;private set;}=[];

    static SolidColorBrush Paint(byte r,byte g,byte b)=>new(Color.FromRgb(r,g,b));

    public AccessPrompt()
    {
        Visibility=Visibility.Collapsed;
        Background=Paint(0xFF,0xF6,0xE3);
        BorderBrush=Paint(0xEB,0xD3,0xA0);
        BorderThickness=new Thickness(1);
        CornerRadius=new CornerRadius(8);
        Padding=new Thickness(16,10,12,10);
        Copy.SetResourceReference(StyleProperty,"Quiet");
        Hide.SetResourceReference(StyleProperty,"Quiet");
        AutomationProperties.SetLiveSetting(Summary,AutomationLiveSetting.Polite);
        var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(14,0,0,0),Children={Copy,Grant,Hide}};
        DockPanel.SetDock(actions,Dock.Right);
        Child=new DockPanel{Children={actions,new StackPanel{VerticalAlignment=VerticalAlignment.Center,Children={Summary,Detail}}}};
    }

    internal void Clear()
    {
        Missing=[];
        Visibility=Visibility.Collapsed;
    }

    internal void Show(AccessNeed need,string[] read,string[] write,bool refused)
    {
        Missing=[..read.Union(write)];
        string List(string[] scopes)=>string.Join(", ",scopes);
        Summary.Text=read.Length>0 && write.Length>0?$"Missing access: {List(read)}. Applying changes also needs {List(write)}.":
            read.Length>0?$"Missing access: {List(read)}.":$"You can preview. Applying changes needs {List(write)}.";
        Detail.Text=refused?"Access was not granted. Copy the request and send it to an administrator who can approve permissions.":
            Missing.Contains(Graph.AsUser)?$"With {Graph.AsUser}, this app can do anything you can do in the directory, also in later sessions. Approve it only if you need it.":
            need.Elevated?"Highly privileged. Approve it only for a restricted operator registration.":
            "Grant access opens Microsoft sign-in. An administrator may need to approve it.";
        Copy.Visibility=refused?Visibility.Visible:Visibility.Collapsed;
        Visibility=Visibility.Visible;
    }
}
