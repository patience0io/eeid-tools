using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Eeid;

public partial class DirectoryPicker : UserControl
{
    readonly DispatcherTimer delay=new(){Interval=TimeSpan.FromMilliseconds(400)};
    DirectoryChoice[]? choices;
    DirectoryChoice? selected;
    Guid? tenant;
    bool setting;
    internal LookupKind Kind {get;private set;}
    internal string Noun=>Kind switch {
        LookupKind.Applications=>"application",
        LookupKind.UserFlows=>"user flow",
        _=>"group"
    };
    public event EventHandler? Requested;
    public event EventHandler? TextChanged;
    public string Text
    {
        get=>selected?.Identifier ?? Entry.Text;
        set=>SetEntry(null,value);
    }

    public DirectoryPicker()
    {
        InitializeComponent();
        delay.Tick+=(_,_)=>{
            delay.Stop();
            if (IsVisible && IsEnabled && Entry.IsKeyboardFocused) Browse();
        };
        IsVisibleChanged+=(_,_)=>{ if (!IsVisible) CloseMenu(); };
        IsEnabledChanged+=(_,_)=>{ if (!IsEnabled) CloseMenu(); };
        Entry.LostKeyboardFocus+=(_,_)=>Dispatcher.BeginInvoke(()=>{
            if (!Entry.IsKeyboardFocused && !Menu.IsKeyboardFocusWithin && !Matches.IsKeyboardFocusWithin) CloseMenu();
        },DispatcherPriority.Background);
    }

    internal void Configure(Guid? directory, LookupKind kind)
    {
        if (tenant!=directory || Kind!=kind)
        {
            InvalidateChoices();
            if (tenant!=null || Kind!=kind) Clear();
        }
        tenant=directory;
        Kind=kind;
        var noun=Noun;
        var id=kind==LookupKind.Applications ? "client ID" : "object ID";
        Hint.Text=tenant==null ? $"Enter {noun} {id}" : $"Search by name or paste {id}";
        Expand.Visibility=tenant==null ? Visibility.Collapsed : Visibility.Visible;
        Expand.ToolTip=$"Search {noun}s • {Graph.LookupScope(kind)}";
        AutomationProperties.SetName(Entry,$"{noun} name or {id}");
    }

    internal void InvalidateChoices()
    {
        CloseMenu();
        choices=null;
        Matches.ItemsSource=null;
    }

    public void Clear()=>Text="";
    internal void SetCreated(DirectoryChoice choice)=>SetEntry(choice,choice.Name);

    void SetEntry(DirectoryChoice? choice,string text)
    {
        CloseMenu();
        setting=true;
        selected=choice;
        Entry.Text=text;
        setting=false;
        ShowValue();
    }

    void ShowValue()
    {
        Hint.Visibility=Entry.Text.Length==0 ? Visibility.Visible : Visibility.Collapsed;
        Identifier.Visibility=selected==null ? Visibility.Collapsed : Visibility.Visible;
        Identifier.Text=selected?.Identifier ?? "";
        TextChanged?.Invoke(this,EventArgs.Empty);
    }

    void Edited(object sender,TextChangedEventArgs e)
    {
        if (setting) return;
        selected=null;
        ShowValue();
        delay.Stop();
        if (!tenant.HasValue || !Entry.IsKeyboardFocused || Guid.TryParse(Entry.Text,out _)) { CloseMenu(); return; }
        if (choices!=null) Filter();
        else if (!string.IsNullOrWhiteSpace(Entry.Text)) delay.Start();
    }

    void CloseMenu()
    {
        delay.Stop();
        Menu.IsOpen=false;
    }

    void ExpandChoices(object sender,RoutedEventArgs e)=>Browse();

    void RefreshChoices(object sender,RoutedEventArgs e)
    {
        InvalidateChoices();
        Browse();
    }

    void Browse()
    {
        delay.Stop();
        if (tenant==null) return;
        if (choices==null) Requested?.Invoke(this,EventArgs.Empty);
        else ShowChoices(choices);
    }

    internal void ShowChoices(DirectoryChoice[] items)
    {
        if (selected!=null && !ReferenceEquals(items,choices))
        {
            var current=items.FirstOrDefault(x=>x.Id==selected.Id);
            if (current!=selected) SetEntry(current,current?.Name??"");
        }
        choices=items;
        Entry.Focus();
        if (selected!=null || Guid.TryParse(Entry.Text,out _)) Entry.SelectAll();
        else Entry.CaretIndex=Entry.Text.Length;
        Filter();
    }

    void Filter()
    {
        var query=selected!=null ? "" : Entry.Text.Trim();
        var results=choices!.Where(item=>item.Matches(query)).ToArray();
        Matches.ItemsSource=results;
        Matches.SelectedIndex=-1;
        Count.Text=results.Length switch {
            0=>"No matches. Try another name or paste an ID.",
            1=>"1 match   •   Select a result",
            _=>$"{results.Length:N0} matches   •   Select a result"
        };
        if (results.Length>0) Matches.ScrollIntoView(results[0]);
        if (IsVisible) Menu.IsOpen=true;
    }

    internal void SelectChoice(DirectoryChoice choice)
    {
        if (tenant==null || !Matches.Items.Contains(choice)) return;
        SetEntry(choice,choice.Name);
        Entry.Focus();
        Entry.SelectAll();
    }

    void PickMouse(object sender,MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Matches,(DependencyObject)e.OriginalSource) is ListBoxItem {Content:DirectoryChoice choice})
        {
            SelectChoice(choice);
            e.Handled=true;
        }
    }

    void Navigate(object sender,KeyEventArgs e)
    {
        if (tenant==null) return;
        if (e.Key==Key.Escape && (Menu.IsOpen || delay.IsEnabled)) { CloseMenu(); Entry.Focus(); }
        else if (e.Key==Key.Tab) { CloseMenu(); return; }
        else if (e.Key==Key.Down || (e.Key==Key.Up && Menu.IsOpen))
        {
            if (!Menu.IsOpen) Browse();
            if (Matches.Items.Count>0)
            {
                Matches.SelectedIndex=Math.Clamp(Matches.SelectedIndex+(e.Key==Key.Down ? 1 : -1),0,Matches.Items.Count-1);
                Matches.ScrollIntoView(Matches.SelectedItem);
            }
        }
        else if (e.Key==Key.Enter && Menu.IsOpen && Matches.SelectedItem is DirectoryChoice choice) SelectChoice(choice);
        else return;
        e.Handled=true;
    }
}
