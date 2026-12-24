using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Eeid;

// Draws a PowerShell tab and passes on what is typed. It never waits for PowerShell.
internal sealed class TerminalView:FrameworkElement
{
    internal const double TextSize=13.5;
    const double Side=16,Above=8;
    internal static readonly Color Ground=Shade("#0C2B35"),Plain=Shade("#DCE8EC");
    static readonly Color[] Basic=[Shade("#0A1F27"),Shade("#FF8A7A"),Shade("#7BE0B0"),Shade("#FFD27A"),Shade("#8CC8FF"),Shade("#D7A8FF"),Shade("#7FE0E0"),Plain,
        Shade("#8FA6AF"),Shade("#FFA79A"),Shade("#8FF0C0"),Shade("#FFE08A"),Shade("#A9D6FF"),Shade("#E4C4FF"),Shade("#A0F0F0"),Shade("#FFFFFF")];
    static readonly Dictionary<Color,SolidColorBrush> brushes=[];
    static readonly Brush Picked=Solid(Shade("#2F6B78"));
    static readonly FontFamily Face=new("Cascadia Mono, Consolas, Courier New");
    static readonly Typeface[] Faces=Enumerable.Range(0,4).Select(i=>new Typeface(Face,(i&2)!=0?FontStyles.Italic:FontStyles.Normal,(i&1)!=0?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal)).ToArray();
    readonly DispatcherTimer settle;
    double cell,row;
    int back;
    long lines;
    (long Line,int At)? from,to;
    bool dragging;
    ShellTab? tab;

    // Asked before several lines are pasted, because PowerShell runs each of them right away.
    internal Func<int,bool>? MayPaste {get;set;}
    internal event Action? Scrolled,Left;

    internal TerminalView()
    {
        Focusable=true;
        ClipToBounds=true;
        Cursor=Cursors.IBeam;
        FocusVisualStyle=null;
        SnapsToDevicePixels=true;
        InputMethod.SetIsInputMethodEnabled(this,true);
        settle=new(TimeSpan.FromMilliseconds(120),DispatcherPriority.Background,(_,_)=>{settle!.Stop();tab?.Resize(Fits.Columns,Fits.Rows);},Dispatcher);
        settle.Stop();
        var letter=new FormattedText("0000000000",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Faces[0],TextSize,Brushes.White,1.25);
        (cell,row)=(letter.WidthIncludingTrailingWhitespace/10,Math.Ceiling(letter.Height)+2);
        var menu=new ContextMenu();
        MenuItem Item(string text,string keys,Action run){var item=new MenuItem{Header=text,InputGestureText=keys};item.Click+=(_,_)=>run();menu.Items.Add(item);return item;}
        var copy=Item("Copy","Ctrl+C",Copy);
        var paste=Item("Paste","Ctrl+V",Paste);
        Item("Select all","Ctrl+Shift+A",SelectAll);
        menu.Opened+=(_,_)=>{copy.IsEnabled=Selected!="";paste.IsEnabled=tab?.Live==true;};
        ContextMenu=menu;
    }

    internal ShellTab? Tab
    {
        get=>tab;
        set
        {
            if(tab==value)return;
            if(tab!=null)tab.Drawn-=Fresh;
            tab=value;
            (back,from,to)=(0,null,null);
            if(tab!=null)
            {
                tab.Drawn+=Fresh;
                lines=End;
                settle.Start();
            }
            InvalidateVisual();
            Scrolled?.Invoke();
        }
    }

    TerminalScreen? Screen=>tab?.Screen;
    long End=>Screen is {} s?s.Dropped+s.Count:0;
    internal (int Columns,int Rows) Fits=>(Math.Max(20,(int)((ActualWidth-Side*2)/cell)),Math.Max(2,(int)((ActualHeight-Above*2)/row)));
    // The first line in view, how many fit, and how many there are.
    internal (int First,int Shown,int All) View
    {
        get
        {
            if(Screen is not {} s)return (0,1,1);
            int shown=Math.Min(Fits.Rows,s.Count);
            return (Math.Max(0,s.Count-shown-back),shown,s.Count);
        }
    }

    internal void ScrollTo(int first)
    {
        var (_,shown,all)=View;
        int next=Math.Clamp(all-shown-first,0,Math.Max(0,all-shown));
        if(next==back)return;
        back=next;
        InvalidateVisual();
        Scrolled?.Invoke();
    }

    void Fresh()
    {
        // Someone reading further up stays there while more arrives.
        if(back>0)back=(int)Math.Clamp(back+End-lines,0,Math.Max(0,Screen!.Count-Fits.Rows));
        lines=End;
        InvalidateVisual();
        Scrolled?.Invoke();
    }

    protected override Size MeasureOverride(Size room)=>new(double.IsInfinity(room.Width)?600:room.Width,double.IsInfinity(room.Height)?200:room.Height);

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        // Dragging the edge gives many sizes. PowerShell only hears the last one.
        settle.Stop();
        settle.Start();
        Scrolled?.Invoke();
    }

    // ---- Drawing ----

    static Color Shade(string text)=>(Color)ColorConverter.ConvertFromString(text);

    static SolidColorBrush Solid(Color color)
    {
        if(brushes.TryGetValue(color,out var brush))return brush;
        brush=new(color);
        brush.Freeze();
        if(brushes.Count>2000)brushes.Clear();
        return brushes[color]=brush;
    }

    internal static Color Shade(int code)
    {
        if((code&Cell.Rgb)!=0)return Color.FromRgb((byte)(code>>16),(byte)(code>>8),(byte)code);
        if(code<16)return Basic[Math.Max(0,code)];
        if(code>=232){byte grey=(byte)(8+(code-232)*10);return Color.FromRgb(grey,grey,grey);}
        static byte Part(int n)=>(byte)(n==0?0:55+n*40);
        code-=16;
        return Color.FromRgb(Part(code/36),Part(code/6%6),Part(code%6));
    }

    static double Light(Color c)
    {
        static double Part(byte v){double n=v/255.0;return n<=.04045?n/12.92:Math.Pow((n+.055)/1.055,2.4);}
        return .2126*Part(c.R)+.7152*Part(c.G)+.0722*Part(c.B);
    }

    internal static double Contrast(Color a,Color b){double x=Light(a),y=Light(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}

    // Scripts pick colors for their own console. Text that would be hard to read here is drawn in a color that isn't.
    internal static (Color Text,Color? Behind) Colors(in Cell cell)
    {
        Color text=cell.Fore<0?Plain:Shade(cell.Fore);
        Color? behind=cell.Back<0?null:Shade(cell.Back);
        if(cell.Style.HasFlag(Ink.Inverse))(text,behind)=(behind??Ground,text);
        var under=behind??Ground;
        if(cell.Style.HasFlag(Ink.Dim))text=Color.FromRgb((byte)((text.R*2+under.R)/3),(byte)((text.G*2+under.G)/3),(byte)((text.B*2+under.B)/3));
        if(Contrast(text,under)<4.5)text=Contrast(Plain,under)>=4.5?Plain:Contrast(Basic[15],under)>=4.5?Basic[15]:System.Windows.Media.Colors.Black;
        return (text,behind);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        drawing.DrawRectangle(Solid(Ground),null,new(RenderSize));
        if(Screen is not {} screen)return;
        double dots=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var (first,shown,_)=View;
        var picked=Range();
        for(int i=0;i<shown;i++)
        {
            var line=screen.Line(first+i);
            double y=Above+i*row;
            int end=Math.Min(line.Cells.Length,Fits.Columns+1);
            (int From,int To) chosen=(0,0);
            if(picked is {} p)
            {
                long at=screen.Dropped+first+i;
                if(at>=p.From.Line && at<=p.To.Line)chosen=(at==p.From.Line?p.From.At:0,at==p.To.Line?p.To.At:Math.Max(line.Length+1,1));
                if(chosen.To>chosen.From)drawing.DrawRectangle(Picked,null,new(Side+chosen.From*cell,y,(chosen.To-chosen.From)*cell,row));
            }
            for(int x=0;x<end;)
            {
                var start=line.Cells[x];
                int next=x+1;
                // Plain letters are drawn together. Anything else can have its own width in the font, so it gets its own place.
                if(Simple(start))while(next<end && Simple(line.Cells[next]) && line.Cells[next].SameInk(start))next++;
                else if(start.Width==2)next++;
                var (color,behind)=Colors(start);
                double left=Side+x*cell,width=(next-x)*cell;
                if(behind is {} fill && !(x>=chosen.From && x<chosen.To))drawing.DrawRectangle(Solid(fill),null,new(left,y,width,row));
                string text=line.Text(x,next);
                if(text.Trim()!="")
                {
                    var words=new FormattedText(text,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                        Faces[(start.Style.HasFlag(Ink.Bold)?1:0)|(start.Style.HasFlag(Ink.Italic)?2:0)],TextSize,Solid(color),dots);
                    drawing.DrawText(words,new(left,y+1));
                }
                if(start.Style.HasFlag(Ink.Underline))drawing.DrawRectangle(Solid(color),null,new(left,y+row-2,width,1));
                if(start.Style.HasFlag(Ink.Strike))drawing.DrawRectangle(Solid(color),null,new(left,y+row/2,width,1));
                x=next;
            }
        }
        int cursor=screen.History.Count+screen.Y-first;
        if(tab!.Live && screen.CursorShown && cursor>=0 && cursor<shown)
        {
            var place=new Rect(Side+screen.X*cell,Above+cursor*row+1,cell,row-2);
            if(IsKeyboardFocused)drawing.DrawRectangle(Solid(Plain),null,new(place.X,place.Y,2,place.Height));
            else drawing.DrawRectangle(null,new Pen(Solid(Basic[8]),1),new(place.X+.5,place.Y+.5,place.Width-1,place.Height-1));
        }
        if(IsKeyboardFocused)drawing.DrawRectangle(null,new Pen(Solid(Basic[6]),1),new(.5,.5,Math.Max(0,ActualWidth-1),Math.Max(0,ActualHeight-1)));
    }

    static bool Simple(in Cell cell)=>cell.Width==1 && cell.Rune<0x250;

    // ---- Selecting ----

    ((long Line,int At) From,(long Line,int At) To)? Range()=>from is {} a && to is {} b && a!=b?a.CompareTo(b)<0?(a,b):(b,a):null;

    internal string Selected
    {
        get
        {
            if(Range() is not {} range || Screen is not {} screen)return "";
            var text=new StringBuilder();
            for(long at=Math.Max(range.From.Line,screen.Dropped);at<=range.To.Line && at<End;at++)
            {
                var line=screen.Line((int)(at-screen.Dropped));
                int stop=at==range.To.Line?range.To.At:int.MaxValue;
                text.Append(line.Text(at==range.From.Line?range.From.At:0,line.Wraps?stop:Math.Min(stop,line.Length)));
                if(at<range.To.Line && !line.Wraps)text.Append("\r\n");
            }
            return text.ToString();
        }
    }

    (long,int) Place(Point point)
    {
        var (first,shown,_)=View;
        int line=Math.Clamp((int)((point.Y-Above)/row),0,Math.Max(0,shown-1));
        return (Screen!.Dropped+first+line,Math.Clamp((int)Math.Round((point.X-Side)/cell),0,Screen.Columns));
    }

    internal void SelectAll()
    {
        if(Screen is not {} screen)return;
        (from,to)=((screen.Dropped,0),(End-1,screen.Columns));
        InvalidateVisual();
    }

    void ClearSelection(){(from,to)=(null,null);InvalidateVisual();}

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        e.Handled=true;
        if(Screen is not {} screen)return;
        var (line,at)=Place(e.GetPosition(this));
        var text=screen.Line((int)(line-screen.Dropped));
        if(e.ClickCount==3)(from,to)=((line,0),(line,Math.Max(1,text.Length)));
        else if(e.ClickCount==2)
        {
            int left=Math.Min(at,text.Cells.Length-1),right=left;
            bool Word(int i)=>text.Cells[i].Rune!=' ';
            while(left>0 && Word(left-1))left--;
            while(right<text.Cells.Length && Word(right))right++;
            (from,to)=((line,left),(line,right));
        }
        else
        {
            if(Keyboard.Modifiers==ModifierKeys.Shift && from!=null)to=(line,at);
            else from=to=(line,at);
            dragging=CaptureMouse();
        }
        InvalidateVisual();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if(!dragging || Screen==null)return;
        var point=e.GetPosition(this);
        if(point.Y<0)ScrollTo(View.First-1);
        else if(point.Y>ActualHeight)ScrollTo(View.First+1);
        to=Place(point);
        InvalidateVisual();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e){if(dragging){dragging=false;ReleaseMouseCapture();}}

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ScrollTo(View.First-Math.Sign(e.Delta)*3);
        e.Handled=true;
    }

    internal void Copy()
    {
        if(Selected is not {Length:>0} text)return;
        try{Clipboard.SetText(text);ClearSelection();}
        catch(ExternalException){ /* Another program is using the clipboard. The selection stays. */ }
    }

    internal void Paste()
    {
        try{if(tab?.Live==true && Clipboard.ContainsText())Insert(Clipboard.GetText());}
        catch(ExternalException){ /* Another program is using the clipboard. */ }
    }

    // Only text and line breaks. A copied page can hide codes that would do something else.
    internal static string Clean(string text)
    {
        var clean=string.Concat(text.Replace("\r\n","\r").Replace('\n','\r').Where(c=>c=='\r' || c=='\t' || !char.IsControl(c)));
        // One copied line often has a break at the end. It should not run before it was read.
        return clean.TrimEnd('\r');
    }

    internal void Insert(string pasted)
    {
        var text=Clean(pasted);
        int count=text.Count(c=>c=='\r')+1;
        if(text=="" || count>1 && Screen?.BracketedPaste!=true && MayPaste?.Invoke(count)==false)return;
        Type(Screen?.BracketedPaste==true?$"\x1b[200~{text}\x1b[201~":text);
    }

    // ---- Keyboard ----

    void Type(string text)
    {
        ClearSelection();
        ScrollTo(int.MaxValue);
        tab?.Type(text);
    }

    protected override void OnTextInput(TextCompositionEventArgs e)
    {
        if(e.Text.Length>0 && !char.IsControl(e.Text[0])){Type(e.Text);e.Handled=true;}
        base.OnTextInput(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        var key=e.Key==Key.System?e.SystemKey:e.Key;
        var held=Keyboard.Modifiers;
        e.Handled=true;
        if(held==ModifierKeys.None && key==Key.F6)Left?.Invoke();
        else if(held==(ModifierKeys.Control|ModifierKeys.Shift) && key==Key.A)SelectAll();
        else if(key==Key.C && (held==ModifierKeys.Control && Selected!="" || held==(ModifierKeys.Control|ModifierKeys.Shift)) || held==ModifierKeys.Control && key==Key.Insert)Copy();
        else if(key==Key.V && (held==ModifierKeys.Control || held==(ModifierKeys.Control|ModifierKeys.Shift)) || held==ModifierKeys.Shift && key==Key.Insert)Paste();
        else if(held==ModifierKeys.Shift && (key is Key.PageUp or Key.PageDown))ScrollTo(View.First+(key==Key.PageUp?-1:1)*Math.Max(1,View.Shown-1));
        else if(tab?.Live==true && Code(key,held,Screen!.CursorKeys) is {} code)Type(code);
        else e.Handled=false;
        base.OnKeyDown(e);
    }

    // What a terminal sends for keys that aren't letters. Null leaves the key to the window.
    internal static string? Code(Key key,ModifierKeys held,bool cursorKeys)
    {
        // AltGr arrives as Ctrl+Alt, and types a letter.
        if(held.HasFlag(ModifierKeys.Windows))return null;
        bool control=held.HasFlag(ModifierKeys.Control),alt=held.HasFlag(ModifierKeys.Alt),shift=held.HasFlag(ModifierKeys.Shift);
        int extra=1+(shift?1:0)+(alt?2:0)+(control?4:0);
        string Arrow(char end)=>extra>1?$"\x1b[1;{extra}{end}":cursorKeys?$"\x1bO{end}":$"\x1b[{end}";
        string Numbered(int n)=>extra>1?$"\x1b[{n};{extra}~":$"\x1b[{n}~";
        switch(key)
        {
            case Key.Enter:return alt?"\x1b\r":control?"\n":"\r";
            case Key.Back:return control?"\x17":alt?"\x1b\x7f":"\x7f";
            case Key.Tab:return control || alt?null:shift?"\x1b[Z":"\t";
            case Key.Escape:return alt?null:"\x1b";
            case Key.Up:return Arrow('A');
            case Key.Down:return Arrow('B');
            case Key.Right:return Arrow('C');
            case Key.Left:return Arrow('D');
            case Key.Home:return Arrow('H');
            case Key.End:return Arrow('F');
            case Key.Insert:return Numbered(2);
            case Key.Delete:return Numbered(3);
            case Key.PageUp:return Numbered(5);
            case Key.PageDown:return Numbered(6);
            case Key.F1 or Key.F2 or Key.F3 or Key.F4:
                if(alt)return null;
                char f=(char)('P'+(key-Key.F1));
                return extra>1?$"\x1b[1;{extra}{f}":$"\x1bO{f}";
            case Key.F5:return Numbered(15);
            case Key.F7:return Numbered(18);
            case Key.F8:return Numbered(19);
            case Key.F9:return Numbered(20);
            case Key.F11:return Numbered(23);
            case Key.F12:return Numbered(24);
            case Key.Space:return control && !alt?"\0":null;
        }
        if(key is >=Key.A and <=Key.Z)
        {
            if(control && !alt)return ((char)(key-Key.A+1)).ToString();
            if(alt && !control)return "\x1b"+(char)((shift?'A':'a')+(key-Key.A));
        }
        return null;
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnGotKeyboardFocus(e);InvalidateVisual();}
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e){base.OnLostKeyboardFocus(e);InvalidateVisual();}

    // Screen readers get the name of the tab and its last lines as text.
    protected override AutomationPeer OnCreateAutomationPeer()=>new Peer(this);
    sealed class Peer(TerminalView view):FrameworkElementAutomationPeer(view),IValueProvider
    {
        protected override string GetClassNameCore()=>"Terminal";
        protected override AutomationControlType GetAutomationControlTypeCore()=>AutomationControlType.Document;
        protected override bool IsKeyboardFocusableCore()=>true;
        public override object? GetPattern(PatternInterface pattern)=>pattern==PatternInterface.Value?this:base.GetPattern(pattern);
        public bool IsReadOnly=>true;
        public string Value
        {
            get
            {
                if(view.Screen is not {} screen)return "";
                return string.Join('\n',Enumerable.Range(Math.Max(0,screen.Count-60),Math.Min(60,screen.Count)).Select(i=>screen.Line(i)).Select(l=>l.Text(0,l.Length))).Trim('\n');
            }
        }
        public void SetValue(string value)=>throw new InvalidOperationException();
    }
}

// The view with its scroll bar.
internal sealed class TerminalPane:DockPanel
{
    readonly ScrollBar bar=new(){Orientation=Orientation.Vertical,Width=14,Margin=new Thickness(0,4,2,4),SmallChange=1,Focusable=false,Opacity=.75};
    internal TerminalView View {get;}=new();
    bool syncing;

    internal TerminalPane()
    {
        Background=new SolidColorBrush(TerminalView.Ground);
        SetDock(bar,Dock.Right);
        Children.Add(bar);
        Children.Add(View);
        AutomationProperties.SetName(bar,"Scroll PowerShell");
        bar.ValueChanged+=(_,_)=>{if(!syncing)View.ScrollTo((int)Math.Round(bar.Value));};
        View.Scrolled+=()=>
        {
            var (first,shown,all)=View.View;
            syncing=true;
            (bar.Minimum,bar.Maximum,bar.ViewportSize,bar.LargeChange,bar.Value)=(0,all-shown,shown,shown,first);
            // Hidden, not collapsed: the text must not move when the first line scrolls away.
            bar.Visibility=all>shown?Visibility.Visible:Visibility.Hidden;
            syncing=false;
        };
    }
}
