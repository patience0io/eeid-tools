using System.IO;
using System.Net.Mail;
using System.Text;
using Microsoft.VisualBasic.FileIO;

namespace Eeid;

public record Person(int Record, string Email, string DisplayName, string? GivenName, string? Surname,
    string AccountType="Password", string? SourceDomain=null, Guid? SourceObjectId=null,string? Username=null,
    Dictionary<string,object>? More=null,bool Later=false)
{
    // Later: signs in with a code, and can switch to a password with the same ID, because the account is made with one.

    public string Issuer(Tenant tenant) => AccountType switch {
        "Password"=>tenant.Issuer, "EmailOTP"=>"mail",
        "Federated" when SourceDomain!=null && SourceObjectId.HasValue =>
            $"https://login.microsoftonline.com/{SourceDomain}/v2.0{tenant.Id}",
        _=>throw new InvalidDataException("Unknown account type.")
    };
}
public record Result(Person Person, string Status, string Detail, Guid? Id = null)
{
    // The account has no contact email. Converting it fills in the address the person signs in with.
    internal bool NoContact {get;init;}
    public static Result Pending(Person person) => new(person, "Unchecked", "Requires directory check");
}

public record Import(string[] Headers, List<string[]> Records, string Digest)
{
    // True when another program, such as Excel, has the file open. Its unsaved changes aren't in here.
    internal bool Busy {get;init;}
    // Set for a list made in the app. A saved copy holds exactly these bytes, so a script recognizes it.
    internal byte[]? Bytes {get;private init;}
    // Spreadsheets need the UTF-8 marker. Without it, Excel saves accented names in another encoding.
    internal static readonly Encoding Spreadsheet=new UTF8Encoding(true);

    // Excel keeps an open file locked for writing, so the first try fails and sharing is allowed.
    static (byte[] Bytes,bool Busy) Load(string path)
    {
        byte[] All(FileShare share)
        {
            using var source=new FileStream(path,FileMode.Open,FileAccess.Read,share);
            using var copy=new MemoryStream();
            source.CopyTo(copy);
            return copy.ToArray();
        }
        try{return (All(FileShare.Read),false);}
        catch(IOException ex) when(ex is not (FileNotFoundException or DirectoryNotFoundException)){return (All(FileShare.ReadWrite|FileShare.Delete),true);}
    }

    // Says what to do about a file that can't be read.
    internal static string Explain(Exception error)=>error switch
    {
        InvalidDataException=>error.Message,
        MalformedLineException bad=>$"Line {bad.LineNumber} has a quotation mark in the wrong place. Fix that line, then choose the file again.",
        DecoderFallbackException=>"This file isn’t saved as UTF-8. In Excel, use Save As and choose CSV UTF-8 (Comma delimited).",
        UnauthorizedAccessException=>"You don’t have permission to open this file.",
        FileNotFoundException or DirectoryNotFoundException=>"This file has moved. Choose it again.",
        IOException=>"Another program has locked this file. Close it there, then choose the file again.",
        _=>"This file can’t be read. Save it as CSV UTF-8 (Comma delimited), then choose it again."
    };

    static void CheckHeaders(string[] headers)
    {
        if(headers.Length==1 && headers[0].Contains(';'))
            throw new InvalidDataException("This file separates its columns with semicolons. Save it with commas instead.");
        int unnamed=Array.FindIndex(headers,string.IsNullOrWhiteSpace);
        if(unnamed>=0)throw new InvalidDataException($"Column {unnamed+1} has no name in the first row. Name it or delete the column.");
        if(headers.GroupBy(h=>h,StringComparer.OrdinalIgnoreCase).FirstOrDefault(g=>g.Count()>1) is {} twice)
            throw new InvalidDataException($"Two columns are named {twice.Key}. Give each column its own name.");
    }

    public static Import Read(string path)
    {
        var (bytes,busy)=Load(path);
        using var stream=new MemoryStream(bytes);
        var digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream));
        stream.Position = 0;
        using var parser = new TextFieldParser(stream, new UTF8Encoding(false, true), false);
        parser.SetDelimiters(",");
        var headers = parser.ReadFields() ?? throw new InvalidDataException("This file is empty.");
        headers[0] = headers[0].TrimStart('\uFEFF');
        CheckHeaders(headers);
        var records = new List<string[]>();
        while (!parser.EndOfData)
        {
            var fields = parser.ReadFields()!;
            if (fields.Length != headers.Length)
                throw new InvalidDataException($"Row {records.Count + 2} has {fields.Length} columns, but the first row has {headers.Length}.");
            records.Add(fields);
        }
        if (records.Count == 0) throw new InvalidDataException("This file has column names but no rows.");
        return new(headers, records, digest){Busy=busy};
    }

    static string Quote(string text)=>"\""+text.Replace("\"","\"\"")+"\"";

    internal static Import Make(string[] headers,params string[][] rows)
    {
        var bytes=Encoding.UTF8.GetBytes(string.Concat(rows.Prepend(headers).Select(row=>string.Join(',',row.Select(Quote))+"\r\n")));
        return new(headers,[..rows],Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))){Bytes=bytes};
    }

    // Quotes every value, so a copied file reads back exactly as it was.
    internal string WithColumn(string name,string value)
    {
        var text=new StringBuilder();
        text.AppendLine(string.Join(',',Headers.Append(name).Select(Quote)));
        foreach(var row in Records)text.AppendLine(string.Join(',',row.Append(value).Select(Quote)));
        return text.ToString();
    }

    internal int Column(string name) => Array.FindIndex(Headers,h=>h.Trim().Equals(name,StringComparison.OrdinalIgnoreCase));

    public Result[] Map(int email, int display, int given = -1, int surname = -1, bool assess = false, UpdateField[]? more = null)
    {
        if(assess)more=null;
        if (assess) display = given = surname = -1;
        int type=Column("AccountType"), domain=Column("SourceDomain"), subject=Column("SourceObjectId"), source=Column("ObjectId");
        if (assess && type>=0 || !assess && source>=0)
            throw new InvalidDataException("Use separate files for new accounts and existing object IDs.");
        if (!assess && type<0 && (domain>=0 || subject>=0))
            throw new InvalidDataException("Add AccountType for federated accounts.");
        int alias=assess?-1:UsernameColumn(more);
        var extra=(more??[]).Where(f=>f.Name!="Username").ToArray();
        if(extra.Any(f=>!f.Creatable) || extra.Select(f=>f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=extra.Length)
            throw new InvalidDataException("Use each detail once. Custom attributes need their full extension_ name and a supported type.");
        int[] indexes = [alias,email, display, given, surname, type, domain, subject, source, ..extra.Select(f=>f.Column)];
        if (email < 0 || (!assess && display < 0) || indexes.Where(i => i >= 0).Any(i => i >= Headers.Length) || extra.Any(f=>f.Column<0) ||
            indexes.Where(i => i >= 0).Distinct().Count() != indexes.Count(i => i >= 0))
            throw new InvalidDataException("Choose separate columns for email, display name and any optional fields.");
        var duplicates = Records.GroupBy(row => row[email].Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var mapped = Records.Select((row, index) =>
        {
            string? Optional(int i) => i < 0 || string.IsNullOrWhiteSpace(row[i]) ? null : row[i].Trim();
            string kind = assess ? "Existing" : type<0 ? "Password" : Optional(type)?.ToLowerInvariant() switch {
                "password"=>"Password","emailotp"=>"EmailOTP","federated"=>"Federated",_=>"Invalid" };
            var origin = Optional(domain)?.ToLowerInvariant();
            Guid? oid = Guid.TryParse(Optional(assess ? source : subject),out var obj) && obj!=Guid.Empty ? obj : null;
            var p = new Person(index + 1, row[email].Trim(), Optional(display) ?? "", Optional(given), Optional(surname),kind,origin,oid,Optional(alias));
            if(p.Username is {} name && (kind!="Password" || !Username.Valid(name)))return new Result(p,"Invalid","Username requires a password account and 1–64 letters, digits, hyphens or underscores. Start with a letter or digit.");
            if (p.Email.Length > 64 || !MailAddress.TryCreate(p.Email, out var address) ||
                address.Address != p.Email || !address.Host.Contains('.') || p.Email.Any(char.IsWhiteSpace))
                return new Result(p, "Invalid", "Check email format and 64-character limit");
            if (duplicates.Contains(p.Email)) return new Result(p, "Duplicate", "Resolve all copies in the CSV");
            if (assess) return source>=0 && oid==null ? new Result(p,"Invalid","Check ObjectId") : Result.Pending(p);
            if (kind=="Invalid" || kind!="Federated" && (origin!=null || Optional(subject)!=null))
                return new Result(p,"Invalid","Check AccountType and source columns");
            if (kind=="Federated" && (oid==null || origin==null ||
                !System.Text.RegularExpressions.Regex.IsMatch(origin,@"^[a-z0-9][a-z0-9-]{0,61}[a-z0-9]?\.onmicrosoft\.com$")))
                return new Result(p,"Invalid","Supply workforce SourceDomain and SourceObjectId");
            if (p.DisplayName.Length is 0 or > 256 || p.GivenName?.Length > 64 || p.Surname?.Length > 64 ||
                new[] { p.DisplayName, p.GivenName, p.Surname }.Any(s => s?.Any(char.IsControl) == true))
                return new Result(p, "Invalid", "Check required name, lengths and control characters");
            var values=new Dictionary<string,object>();
            foreach(var field in extra)
            {
                if(Optional(field.Column) is not {} text)continue;
                if(field.Parse(text) is not {} value)return new Result(p,"Invalid",$"Check {Headers[field.Column].Trim()} • {field.Rule}");
                values.Add(field.Name,value);
            }
            return Result.Pending(values.Count==0?p:p with{More=values});
        }).ToArray();
        foreach(var duplicate in mapped.Where(r=>r.Person.Username!=null).GroupBy(r=>r.Person.Username,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))
            foreach(var r in duplicate)mapped[r.Person.Record-1]=r with{Status="Duplicate",Detail="Duplicate username"};
        return MarkDuplicateObjects(mapped);
    }

    // Matched columns decide this once the app has shown them. Until then the name does.
    internal int UsernameColumn(UpdateField[]? more)=>more==null?Column("Username"):more.FirstOrDefault(f=>f.Name=="Username")?.Column??-1;

    static Result[] MarkDuplicateObjects(Result[] rows)
    {
        foreach (var group in rows.Where(r=>r.Person.SourceObjectId.HasValue)
            .GroupBy(r=>(r.Person.SourceDomain,r.Person.SourceObjectId)).Where(g=>g.Count()>1))
            foreach(var row in group) rows[row.Person.Record-1]=row with {Status="Duplicate",Detail="Duplicate source object"};
        return rows;
    }

    public static void Report(TextWriter writer, Guid? tenant, IEnumerable<Result> rows, FlowCheck? flow = null)
    {
        writer.WriteLine("TenantId,Record,Status,UserId,Detail,FlowId,Target,ProviderCheck,AccountType");
        foreach (var r in rows)
            writer.WriteLine($"{tenant},{r.Person.Record},{r.Status},{r.Id},\"{r.Detail.Replace("\"", "\"\"")}\",{flow?.Id},{flow?.Target},{flow?.Summary},{r.Person.AccountType}");
    }
}
