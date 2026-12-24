using System.Globalization;
using System.Text;

namespace Eeid;

[Flags] internal enum Ink:byte { None=0, Bold=1, Dim=2, Italic=4, Underline=8, Inverse=16, Strike=32 }

// Colors: -1 is the default, 0 to 255 is the palette, and anything with Rgb set is an exact color.
internal struct Cell
{
    internal const int Rgb=1<<24;
    internal static readonly Cell Blank=new(){Rune=' ',Fore=-1,Back=-1,Width=1};
    public int Rune,Fore,Back;
    public Ink Style;
    // 2 is the first half of a wide character and 0 its second half.
    public byte Width;
    internal readonly bool Empty=>Rune==' ' && Width==1 && Back==-1 && (Style&(Ink.Inverse|Ink.Underline|Ink.Strike))==0;
    internal readonly bool SameInk(in Cell other)=>Fore==other.Fore && Back==other.Back && Style==other.Style;
}

internal sealed class TerminalLine(Cell[] cells)
{
    internal Cell[] Cells=cells;
    // The text continues on the next line without a line break.
    internal bool Wraps;

    internal int Length
    {
        get
        {
            int end=Cells.Length;
            while(end>0 && Cells[end-1].Empty)end--;
            return end;
        }
    }

    internal string Text(int from=0,int to=int.MaxValue)
    {
        var text=new StringBuilder();
        to=Math.Min(to,Cells.Length);
        for(int i=Math.Max(0,from);i<to;i++)if(Cells[i].Width>0)text.Append(new Rune(Cells[i].Rune).ToString());
        return text.ToString();
    }
}

// Turns what a console program writes into lines of text. It draws nothing, and it knows nothing about windows.
// Anything a program sends that isn't understood is left out, never shown as text.
internal sealed class TerminalScreen
{
    internal const int Keep=5000;
    internal int Columns {get;private set;}
    internal int Rows {get;private set;}
    internal int X {get;private set;}
    internal int Y {get;private set;}
    internal bool CursorShown {get;private set;}=true;
    internal bool CursorKeys {get;private set;}
    internal bool BracketedPaste {get;private set;}
    // Lines that scrolled out of the top, and how many of those were dropped since the start.
    internal List<TerminalLine> History {get;}=[];
    internal long Dropped {get;private set;}
    internal int Version {get;private set;}
    // Answers to questions a program asks the terminal. Only one side may answer, so it is off by default.
    internal Action<string>? Answer {get;set;}

    TerminalLine[] grid,saved=[];
    bool wrap,alternate,insert;
    int top,bottom,keptX,keptY;
    (int X,int Y) before;
    Cell pen=Cell.Blank,keptPen=Cell.Blank;
    enum Reading { Text, Escape, Sequence, Command, CommandEnd, Skip }
    Reading reading;
    readonly StringBuilder code=new();
    char high;

    internal TerminalScreen(int columns,int rows)
    {
        (Columns,Rows)=(Math.Max(2,columns),Math.Max(1,rows));
        grid=Blank(Rows);
        bottom=Rows-1;
    }

    TerminalLine Blank()
    {
        var cells=new Cell[Columns];
        Array.Fill(cells,Cell.Blank);
        return new(cells);
    }

    TerminalLine[] Blank(int rows)=>Enumerable.Range(0,rows).Select(_=>Blank()).ToArray();

    internal int Count=>History.Count+Rows;
    internal TerminalLine Line(int index)=>index<History.Count?History[index]:grid[index-History.Count];

    internal string Text()
    {
        var lines=Enumerable.Range(0,Count).Select(i=>Line(i)).Select(l=>l.Text(0,l.Length));
        return string.Join('\n',lines).TrimEnd('\n');
    }

    // The last line with something on it, such as a question.
    internal string LastLine()
    {
        for(int i=Count-1;i>=0;i--)if(Line(i) is {Length:>0} line)return line.Text(0,line.Length).Trim();
        return "";
    }

    internal void Write(string text)
    {
        foreach(char c in text)Read(c);
        Version++;
    }

    void Read(char c)
    {
        switch(reading)
        {
            case Reading.Escape:
                reading=Reading.Text;
                switch(c)
                {
                    case '[':code.Clear();reading=Reading.Sequence;break;
                    case ']':case 'P':case 'X':case '^':case '_':reading=Reading.Command;break;
                    case '(':case ')':case '*':case '+':case '#':case '%':reading=Reading.Skip;break;
                    case '7':(keptX,keptY,keptPen)=(X,Y,pen);break;
                    case '8':(X,Y,pen)=(Math.Min(keptX,Columns-1),Math.Min(keptY,Rows-1),keptPen);wrap=false;break;
                    case 'M':if(Y==top)Scroll(-1);else if(Y>0)Y--;break;
                    case 'D':Feed();break;
                    case 'E':X=0;wrap=false;Feed();break;
                    case 'c':Reset();break;
                }
                return;
            case Reading.Skip:reading=Reading.Text;return;
            // Titles, links and clipboard requests. None of them may do anything here.
            case Reading.Command:
                if(c=='\a')reading=Reading.Text;
                else if(c=='\x1b')reading=Reading.CommandEnd;
                return;
            case Reading.CommandEnd:
                reading=c=='\\'?Reading.Text:Reading.Command;
                return;
            case Reading.Sequence:
                if(c is >='@' and <='~'){reading=Reading.Text;Sequence(c,code.ToString());}
                else if(c=='\x1b')reading=Reading.Escape;
                else if(c<' ')Control(c);
                else if(code.Length<256)code.Append(c);
                return;
        }
        if(c=='\x1b'){reading=Reading.Escape;high='\0';return;}
        if(c<' ' || c=='\x7f'){high='\0';Control(c);return;}
        if(char.IsHighSurrogate(c)){high=c;return;}
        int rune=c;
        if(char.IsLowSurrogate(c))
        {
            if(high=='\0')rune=0xFFFD;
            else rune=char.ConvertToUtf32(high,c);
        }
        high='\0';
        Put(rune);
    }

    void Control(char c)
    {
        switch(c)
        {
            case '\r':X=0;wrap=false;break;
            case '\n':case '\v':case '\f':Feed();break;
            case '\b':if(X>0)X--;wrap=false;break;
            case '\t':X=Math.Min(Columns-1,(X/8+1)*8);break;
        }
    }

    void Put(int rune)
    {
        int width=Width(rune);
        if(width==0){Join(rune);return;}
        if(width>Columns)return;
        if(wrap || X+width>Columns)
        {
            grid[Y].Wraps=true;
            X=0;
            Feed();
        }
        var line=grid[Y];
        if(insert)Shift(line,X,width);
        Split(line,X);
        Split(line,X+width);
        line.Cells[X]=pen with{Rune=rune,Width=(byte)width};
        if(width==2)line.Cells[X+1]=pen with{Rune=' ',Width=0};
        line.Wraps=false;
        X+=width;
        wrap=X>=Columns;
        if(wrap)X=Columns-1;
    }

    // Accents that arrive after their letter become one character where Unicode has one.
    void Join(int rune)
    {
        int at=wrap?X:X-1;
        if(at>0 && grid[Y].Cells[at].Width==0)at--;
        if(at<0 || CharUnicodeInfo.GetUnicodeCategory(rune)!=UnicodeCategory.NonSpacingMark)return;
        var joined=(new Rune(grid[Y].Cells[at].Rune).ToString()+new Rune(rune)).Normalize(NormalizationForm.FormC);
        if(Rune.TryGetRuneAt(joined,0,out var one) && one.Utf16SequenceLength==joined.Length)grid[Y].Cells[at].Rune=one.Value;
    }

    // Writing over half of a wide character removes the other half.
    static void Split(TerminalLine line,int at)
    {
        if(at<=0 || at>=line.Cells.Length || line.Cells[at].Width!=0)return;
        line.Cells[at-1]=line.Cells[at-1] with{Rune=' ',Width=1};
        line.Cells[at]=line.Cells[at] with{Rune=' ',Width=1};
    }

    void Feed()
    {
        wrap=false;
        if(Y==bottom)Scroll(1);
        else if(Y<Rows-1)Y++;
    }

    void Scroll(int by,int? from=null)
    {
        int first=from??top,count=Math.Min(Math.Abs(by),bottom-first+1);
        for(int n=0;n<count;n++)
        {
            if(by>0)
            {
                if(first==0 && from==null && !alternate)Remember(grid[0]);
                Array.Copy(grid,first+1,grid,first,bottom-first);
                grid[bottom]=Blank();
            }
            else
            {
                Array.Copy(grid,first,grid,first+1,bottom-first);
                grid[first]=Blank();
            }
        }
    }

    void Remember(TerminalLine line)
    {
        // Blank ends of lines aren't worth keeping, except where the text runs on.
        if(!line.Wraps)line.Cells=line.Cells[..line.Length];
        History.Add(line);
        if(History.Count<=Keep)return;
        int extra=History.Count-Keep;
        History.RemoveRange(0,extra);
        Dropped+=extra;
    }

    void Wipe(int row,int from,int to)
    {
        var line=grid[row];
        (from,to)=(Math.Clamp(from,0,Columns),Math.Clamp(to,0,Columns));
        if(from>=to)return;
        Split(line,from);
        Split(line,to);
        Array.Fill(line.Cells,Cell.Blank with{Back=pen.Back},from,to-from);
        if(to==Columns)line.Wraps=false;
    }

    void Shift(TerminalLine line,int at,int by)
    {
        Split(line,at);
        by=Math.Min(by,Columns-at);
        Array.Copy(line.Cells,at,line.Cells,at+by,Columns-at-by);
        Array.Fill(line.Cells,Cell.Blank with{Back=pen.Back},at,by);
        if(line.Cells[^1].Width==2)line.Cells[^1]=Cell.Blank;
    }

    void Reset()
    {
        (X,Y,top,bottom)=(0,0,0,Rows-1);
        (wrap,insert,alternate,CursorKeys,BracketedPaste,CursorShown)=(false,false,false,false,false,true);
        pen=keptPen=Cell.Blank;
        keptX=keptY=0;
        grid=Blank(Rows);
    }

    void Sequence(char end,string text)
    {
        char mark=text.Length>0 && text[0] is '?' or '>' or '=' or '<'?text[0]:'\0';
        if(mark!='\0')text=text[1..];
        // A letter such as the space in "2 q" changes the meaning. None of those matter here.
        if(text.Any(c=>c is >=' ' and <='/'))return;
        var numbers=text.Split(';').Select(p=>int.TryParse(p.Split(':')[0],NumberStyles.None,CultureInfo.InvariantCulture,out int n)?Math.Min(n,100000):0).ToArray();
        int first=numbers[0],one=Math.Max(1,first);
        int second=numbers.Length>1?numbers[1]:0;
        if(mark=='?')
        {
            if(end is 'h' or 'l')foreach(int mode in numbers)Mode(mode,end=='h');
            return;
        }
        if(mark!='\0')return;
        switch(end)
        {
            case 'A':Y=Math.Max(Y>=top?top:0,Y-one);wrap=false;break;
            case 'B':case 'e':Y=Math.Min(Y<=bottom?bottom:Rows-1,Y+one);wrap=false;break;
            case 'C':case 'a':X=Math.Min(Columns-1,X+one);wrap=false;break;
            case 'D':X=Math.Max(0,X-one);wrap=false;break;
            case 'E':X=0;Y=Math.Min(Rows-1,Y+one);wrap=false;break;
            case 'F':X=0;Y=Math.Max(0,Y-one);wrap=false;break;
            case 'G':case '`':X=Math.Min(Columns,one)-1;wrap=false;break;
            case 'd':Y=Math.Min(Rows,one)-1;wrap=false;break;
            case 'H':case 'f':Y=Math.Min(Rows,one)-1;X=Math.Min(Columns,Math.Max(1,second))-1;wrap=false;break;
            case 'J':
                if(first==3){Dropped+=History.Count;History.Clear();break;}
                if(first==0){Wipe(Y,X,Columns);for(int row=Y+1;row<Rows;row++)Wipe(row,0,Columns);}
                else if(first==1){Wipe(Y,0,X+1);for(int row=0;row<Y;row++)Wipe(row,0,Columns);}
                else if(first==2)for(int row=0;row<Rows;row++)Wipe(row,0,Columns);
                wrap=false;
                break;
            case 'K':Wipe(Y,first==0?X:0,first==1?X+1:Columns);wrap=false;break;
            case 'X':Wipe(Y,X,X+one);break;
            case '@':Shift(grid[Y],X,one);break;
            case 'P':
            {
                var line=grid[Y];
                int count=Math.Min(one,Columns-X);
                Split(line,X);
                Split(line,X+count);
                Array.Copy(line.Cells,X+count,line.Cells,X,Columns-X-count);
                Array.Fill(line.Cells,Cell.Blank with{Back=pen.Back},Columns-count,count);
                break;
            }
            case 'L':if(Y>=top && Y<=bottom)Scroll(-one,Y);X=0;wrap=false;break;
            case 'M':if(Y>=top && Y<=bottom)Scroll(one,Y);X=0;wrap=false;break;
            case 'S':Scroll(one);break;
            case 'T':Scroll(-one);break;
            case 'b':
                if(X>0){int rune=grid[Y].Cells[wrap?X:X-1].Rune;for(int n=0;n<Math.Min(one,Columns*Rows);n++)Put(rune);}
                break;
            case 'r':
                (top,bottom)=(Math.Min(Rows,one)-1,(second==0?Rows:Math.Min(Rows,second))-1);
                if(top>=bottom)(top,bottom)=(0,Rows-1);
                (X,Y,wrap)=(0,0,false);
                break;
            case 's':(keptX,keptY,keptPen)=(X,Y,pen);break;
            case 'u':(X,Y,pen,wrap)=(Math.Min(keptX,Columns-1),Math.Min(keptY,Rows-1),keptPen,false);break;
            case 'h':case 'l':if(first==4)insert=end=='h';break;
            case 'm':Paint(text);break;
            case 'n':Answer?.Invoke(first==6?$"\x1b[{Y+1};{X+1}R":"\x1b[0n");break;
            case 'c':Answer?.Invoke("\x1b[?1;2c");break;
        }
    }

    void Mode(int mode,bool on)
    {
        switch(mode)
        {
            case 1:CursorKeys=on;break;
            case 25:CursorShown=on;break;
            case 2004:BracketedPaste=on;break;
            case 47:case 1047:case 1049:
                if(on==alternate)break;
                alternate=on;
                if(on){(saved,before)=(grid,(X,Y));grid=Blank(Rows);}
                else
                {
                    grid=saved;
                    saved=[];
                    (X,Y)=(Math.Min(before.X,Columns-1),Math.Min(before.Y,Rows-1));
                }
                (top,bottom,wrap)=(0,Rows-1,false);
                break;
        }
    }

    void Paint(string text)
    {
        // Some programs separate the parts of a color with colons instead of semicolons.
        var n=text.Replace("::",":").Replace(':',';').Split(';').Select(p=>int.TryParse(p,out int v)?v:0).ToArray();
        for(int i=0;i<n.Length;i++)
        {
            switch(n[i])
            {
                case 0:pen=Cell.Blank;break;
                case 1:pen.Style|=Ink.Bold;break;
                case 2:pen.Style|=Ink.Dim;break;
                case 3:pen.Style|=Ink.Italic;break;
                case 4:pen.Style|=Ink.Underline;break;
                case 7:pen.Style|=Ink.Inverse;break;
                case 9:pen.Style|=Ink.Strike;break;
                case 22:pen.Style&=~(Ink.Bold|Ink.Dim);break;
                case 23:pen.Style&=~Ink.Italic;break;
                case 24:pen.Style&=~Ink.Underline;break;
                case 27:pen.Style&=~Ink.Inverse;break;
                case 29:pen.Style&=~Ink.Strike;break;
                case >=30 and <=37:pen.Fore=n[i]-30;break;
                case 39:pen.Fore=-1;break;
                case >=40 and <=47:pen.Back=n[i]-40;break;
                case 49:pen.Back=-1;break;
                case >=90 and <=97:pen.Fore=n[i]-82;break;
                case >=100 and <=107:pen.Back=n[i]-92;break;
                case 38 or 48:
                    bool fore=n[i]==38;
                    int color=-1;
                    if(i+2<n.Length && n[i+1]==5){color=Math.Clamp(n[i+2],0,255);i+=2;}
                    else if(i+4<n.Length && n[i+1]==2){color=Cell.Rgb|(n[i+2]&255)<<16|(n[i+3]&255)<<8|n[i+4]&255;i+=4;}
                    else return;
                    if(fore)pen.Fore=color;else pen.Back=color;
                    break;
            }
        }
    }

    // Windows draws the visible part again after a change of size, so only the frame has to be right here.
    internal void Resize(int columns,int rows)
    {
        (columns,rows)=(Math.Max(2,columns),Math.Max(1,rows));
        if(columns==Columns && rows==Rows)return;
        TerminalLine[] Fit(TerminalLine[] lines,bool main,ref int y)
        {
            var kept=lines.ToList();
            while(kept.Count>rows && kept.Count-1>y && kept[^1].Length==0)kept.RemoveAt(kept.Count-1);
            while(kept.Count>rows)
            {
                if(main)Remember(kept[0]);
                kept.RemoveAt(0);
                y=Math.Max(0,y-1);
            }
            foreach(var line in kept)
            {
                if(line.Cells.Length==columns)continue;
                var cells=new Cell[columns];
                Array.Fill(cells,Cell.Blank);
                Array.Copy(line.Cells,cells,Math.Min(columns,line.Cells.Length));
                if(cells[^1].Width==2)cells[^1]=Cell.Blank;
                line.Cells=cells;
                line.Wraps=false;
            }
            (Columns,Rows)=(columns,rows);
            while(kept.Count<rows)kept.Add(Blank());
            return kept.ToArray();
        }
        int y=Y,other=before.Y;
        if(alternate)saved=Fit(saved,true,ref other);
        grid=Fit(grid,!alternate,ref y);
        before.Y=other;
        (Y,X,top,bottom,wrap)=(y,Math.Min(X,columns-1),0,rows-1,false);
        Version++;
    }

    // Everything on this screen, written so that an empty screen of the same size ends up looking the same.
    internal string Snapshot()
    {
        var text=new StringBuilder("\x1b[0m");
        var ink=Cell.Blank;
        void Write(IReadOnlyList<TerminalLine> lines)
        {
            for(int i=0;i<lines.Count;i++)
            {
                var line=lines[i];
                bool runs=line.Wraps && i+1<lines.Count && lines[i+1].Length>0 && line.Cells.Length==Columns;
                int end=runs?line.Cells.Length:line.Length;
                // A wide character that didn't fit left one empty place at the end.
                if(runs && lines[i+1].Cells is [{Width:2},..] && line.Cells[end-1].Empty)end--;
                for(int x=0;x<end;x++)
                {
                    var cell=line.Cells[x];
                    if(cell.Width==0)continue;
                    if(!cell.SameInk(ink)){text.Append(Code(cell));ink=cell;}
                    text.Append(new Rune(cell.Rune).ToString());
                }
                if(i+1<lines.Count && !runs)
                {
                    if(ink.Back!=-1){text.Append("\x1b[0m");ink=Cell.Blank;}
                    text.Append("\r\n");
                }
            }
        }
        if(alternate)
        {
            Write([..History,..saved]);
            text.Append($"\x1b[{before.Y+1};{before.X+1}H\x1b[0m\x1b[?1049h\x1b[H");
            ink=Cell.Blank;
            Write(grid);
        }
        else Write([..History,..grid]);
        if(top>0 || bottom<Rows-1)text.Append($"\x1b[{top+1};{bottom+1}r");
        if(wrap)
        {
            // Written again, so the next letter starts a new line there, too.
            int last=grid[Y].Cells[X].Width==0?X-1:X;
            text.Append($"\x1b[{Y+1};{last+1}H").Append(Code(grid[Y].Cells[last])).Append(new Rune(grid[Y].Cells[last].Rune).ToString()).Append(Code(pen));
        }
        else text.Append(Code(pen)).Append($"\x1b[{Y+1};{X+1}H");
        if(!CursorShown)text.Append("\x1b[?25l");
        if(CursorKeys)text.Append("\x1b[?1h");
        if(BracketedPaste)text.Append("\x1b[?2004h");
        return text.ToString();
    }

    static string Code(in Cell cell)
    {
        var parts=new List<string>{"0"};
        if(cell.Style.HasFlag(Ink.Bold))parts.Add("1");
        if(cell.Style.HasFlag(Ink.Dim))parts.Add("2");
        if(cell.Style.HasFlag(Ink.Italic))parts.Add("3");
        if(cell.Style.HasFlag(Ink.Underline))parts.Add("4");
        if(cell.Style.HasFlag(Ink.Inverse))parts.Add("7");
        if(cell.Style.HasFlag(Ink.Strike))parts.Add("9");
        void Color(int color,int kind)
        {
            if(color<0)return;
            parts.Add((color&Cell.Rgb)!=0?$"{kind};2;{color>>16&255};{color>>8&255};{color&255}":$"{kind};5;{color}");
        }
        Color(cell.Fore,38);
        Color(cell.Back,48);
        return $"\x1b[{string.Join(';',parts)}m";
    }

    internal static int Width(int rune)
    {
        if(rune<0x300)return 1;
        if(CharUnicodeInfo.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)return 0;
        return rune is >=0x1100 and <=0x115F or >=0x2E80 and <=0x303E or >=0x3041 and <=0x33FF or >=0x3400 and <=0x4DBF or >=0x4E00 and <=0x9FFF
            or >=0xA000 and <=0xA4CF or >=0xAC00 and <=0xD7A3 or >=0xF900 and <=0xFAFF or >=0xFE30 and <=0xFE6F or >=0xFF00 and <=0xFF60 or >=0xFFE0 and <=0xFFE6
            or >=0x1F300 and <=0x1F64F or >=0x1F680 and <=0x1F6FF or >=0x1F900 and <=0x1FAFF or >=0x20000 and <=0x3FFFD?2:1;
    }
}
