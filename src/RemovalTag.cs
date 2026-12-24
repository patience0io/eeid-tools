using System.Globalization;
using System.Text.RegularExpressions;

namespace Eeid;

// A group owner can allow one large removal by adding this to the group's description. The runbook reads it on every run.
public sealed record RemovalTag(int Limit,DateOnly Until)
{
    public string Text=>$"[#AllowRemovals:{Limit.ToString(CultureInfo.InvariantCulture)} until {Until.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)}]";

    // Returns the approval, or why the text in the description is ignored.
    public static (RemovalTag? Tag,string Note) Read(string? description,DateOnly today)
    {
        var text=description??"";
        int mentions=Regex.Count(text,"#AllowRemovals",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(mentions==0)return(null,"");
        if(mentions>1)return(null,"Ignored: the description has more than one #AllowRemovals tag.");
        var match=Regex.Match(text,@"\[#AllowRemovals:([1-9][0-9]{0,4}) until ([0-9]{4}-[0-9]{2}-[0-9]{2})\]",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        if(!match.Success || !DateOnly.TryParseExact(match.Groups[2].Value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var until))
            return(null,"Ignored: write the tag as [#AllowRemovals:250 until 2026-12-31].");
        if(until<today)return(null,$"Ignored: the tag ended on {match.Groups[2].Value}.");
        return(new(int.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture),until),"");
    }

    // Keeps the rest of the description and leaves at most one tag.
    public static string Write(string? description,RemovalTag? tag)
    {
        var rest=Regex.Replace(description??"",@"[ \t]*\[?#AllowRemovals[^\]\r\n]*\]?","",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant).Trim();
        return tag==null?rest:rest==""?tag.Text:rest+" "+tag.Text;
    }
}
