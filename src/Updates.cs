using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

public record UpdateField(int Column, string Name, string Type = "String")
{
    public static readonly Dictionary<string,int> Standard = new()
    {
        ["displayName"]=256, ["givenName"]=64, ["surname"]=64, ["employeeId"]=16,
        ["companyName"]=64, ["department"]=64, ["jobTitle"]=128, ["officeLocation"]=128,
        ["city"]=128, ["country"]=128, ["state"]=128, ["postalCode"]=40, ["streetAddress"]=1024,
        ["employeeType"]=64, ["faxNumber"]=64
    };

    // Offered for new accounts only. Changing a phone number later needs a privileged role.
    public static readonly Dictionary<string,int> CreateOnly = new() { ["mobilePhone"]=64, ["preferredLanguage"]=5, ["usageLocation"]=2 };

    // Changed for one person at a time. Lists and dates don't fit a file column.
    internal static readonly Dictionary<string,int> OnePerson = new() { ["employeeHireDate"]=10, ["businessPhones"]=64, ["otherMails"]=2000, ["ageGroup"]=10, ["consentProvidedForMinor"]=12 };

    // The same groups as the Entra admin center.
    internal static readonly (string Title,string[] Names)[] Groups =
    [
        ("Identity",["displayName","givenName","surname"]),
        ("Job",["jobTitle","companyName","department","employeeId","employeeType","employeeHireDate","officeLocation"]),
        ("Contact",["streetAddress","city","state","postalCode","country","mobilePhone","businessPhones","faxNumber","otherMails"]),
        ("Settings",["usageLocation","preferredLanguage"]),
        ("Parental controls",["ageGroup","consentProvidedForMinor"])
    ];

    // The values Entra accepts, with the words shown for them.
    internal static readonly Dictionary<string,(string Value,string Text)[]> Choices = new()
    {
        ["ageGroup"]=[("Minor","Minor"),("NotAdult","Not adult"),("Adult","Adult")],
        ["consentProvidedForMinor"]=[("Granted","Granted"),("Denied","Denied"),("NotRequired","Not required")]
    };

    // Set when Entra answers that a fax number is read-only. It then leaves the files too.
    internal static bool FaxRefused;
    internal static IEnumerable<string> ForFiles => Standard.Keys.Where(n => n != "faxNumber" || !FaxRefused);

    public bool Extension => Name.StartsWith("extension_", StringComparison.Ordinal);
    public Guid AppId => Guid.ParseExact(Name.Substring(10,32), "N");
    public bool Supported => Extension
        ? Regex.IsMatch(Name, @"\Aextension_[0-9a-fA-F]{32}_[a-zA-Z0-9_]{1,256}\z") && Type is "String" or "Integer" or "Boolean"
        : Standard.ContainsKey(Name) && Type == "String";
    public bool Creatable => Supported || CreateOnly.ContainsKey(Name) && Type == "String";
    internal bool Personal => Creatable || OnePerson.ContainsKey(Name) && Type == "String";
    int Longest => Extension ? 256 : Standard.TryGetValue(Name, out int most) || CreateOnly.TryGetValue(Name, out most) ? most : OnePerson[Name];

    // What a cell may hold.
    internal string Rule => Type switch
    {
        "Boolean" => "true or false", "Integer" => "whole number",
        _ => Name switch { "usageLocation" => "two capital letters, such as US", "preferredLanguage" => "a language code, such as en-US",
            "employeeHireDate" => "a date, such as 2026-01-31", "otherMails" => "email addresses with a comma between them",
            "ageGroup" or "consentProvidedForMinor" => "one of the listed choices", _ => $"up to {Longest} characters on one line" }
    };
    bool Fits(string value) => Name switch
    {
        "usageLocation" => Regex.IsMatch(value, @"\A[A-Z]{2}\z"),
        "preferredLanguage" => Regex.IsMatch(value, @"\A[a-z]{2}(-[A-Z]{2})?\z"),
        "employeeHireDate" => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
        "otherMails" => value.Length <= Longest && value.Split(", ").All(m => m.Length <= 250 && Regex.IsMatch(m, @"\A[^@\s,;]+@[^@\s,;]+\.[^@\s,;]+\z")),
        "ageGroup" or "consentProvidedForMinor" => Choices[Name].Any(c => c.Value == value),
        _ => value.Length <= Longest && !value.Any(char.IsControl)
    };

    public object? Parse(string value) => Type switch
    {
        "String" when Fits(value) => value,
        "Boolean" when bool.TryParse(value, out var b) => b,
        "Integer" when int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) => n,
        _ => null
    };
}

public record UpdateMap(int Key, bool ById, UpdateField[] Fields)
{
    public bool Extensions => Fields.Any(f => f.Extension);

    public UpdateRow[] Prepare(Import file)
    {
        if (Key < 0 || Key >= file.Headers.Length || Fields.Length == 0)
            throw new InvalidDataException("Choose one match column and at least one attribute.");
        if(Fields.Any(f=>f.Name=="Username") && Fields.Length!=1)throw new InvalidDataException("Update Username separately to review sign-in identity changes.");
        if (Fields.Any(f => f.Column < 0 || f.Column >= file.Headers.Length || f.Column == Key || (!f.Supported && !(f.Name=="Username" && f.Type=="String"))))
            throw new InvalidDataException("Check column mappings. Extensions need the full extension_<32 hex digits>_<name> and a supported type.");
        if (Fields.Select(f => f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != Fields.Length ||
            Fields.Select(f => f.Column).Distinct().Count() != Fields.Length)
            throw new InvalidDataException("Map each source and target only once.");

        var emails = ById ? null : file.Map(Key, -1, assess:true);
        var rows = file.Records.Select((cells, i) =>
        {
            var key = cells[Key].Trim();
            var row = new UpdateRow(i+1, key, new());
            if (ById)
            {
                if (!Guid.TryParse(key, out var id) || id == Guid.Empty) return row with { Status = "Invalid ID" };
                row = row with { Key = id.ToString(), Id = id };
            }
            else if (emails![i].Status != "Unchecked") return row with { Status = emails[i].Status };
            foreach (var f in Fields)
            {
                string value = cells[f.Column].Trim();
                if (value.Length == 0) continue;
                var parsed = f.Name=="Username" ? Username.Valid(value)?value:null : f.Parse(value);
                if (parsed == null) return row with { Status = $"Invalid column {f.Column + 1}", Values = new() };
                row.Values.Add(f.Name, parsed);
            }
            return row.Values.Count == 0 ? row with { Status = "Blank" } : row;
        }).ToArray();
        foreach(var duplicate in rows.Where(r=>r.Values.ContainsKey("Username")).GroupBy(r=>(string)r.Values["Username"],StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1))
            foreach(var r in duplicate)rows[r.Record-1]=r with{Status="Duplicate username"};
        if (ById) RejectDuplicates(rows);
        return rows;
    }

    public static void RejectDuplicates(UpdateRow[] rows)
    {
        var ids = rows.Where(r => r.Id.HasValue).GroupBy(r => r.Id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        for (int i = 0; i < rows.Length; i++)
            if (ids.Contains(rows[i].Id)) rows[i] = rows[i] with { Status = "Duplicate", Changes = null };
    }
}

public record Change(string Name, object? Before, object After);
public record UpdateRow(int Record, string Key, Dictionary<string,object> Values, Guid? Id = null,
    string Status = "Unchecked", Change[]? Changes = null, string? IdentitySnapshot = null);

public sealed class Updates(Graph graph, UpdateMap map)
{
    internal Action<int,int>? Reading { get; init; }
    internal Action<UpdateRow>? Saved { get; init; }

    public async Task Run(UpdateRow[] rows, bool apply, Action<int,int> progress, CancellationToken ct) => await Run(rows, apply, progress, ct, int.MaxValue);

    internal async Task<Outcome> Run(UpdateRow[] rows, bool apply, Action<int,int> progress, CancellationToken ct, int most)
    {
        await graph.AuthorizeUpdates(map.Extensions, apply, ct,map.Fields.Any(f=>f.Name=="Username"));
        await graph.VerifyExtensions(map, ct);
        bool Eligible(UpdateRow r) => r.Status == (apply ? "Ready" : "Unchecked");
        Outcome outcome;
        using (apply ? null : await graph.ReadEveryone(rows.Count(Eligible), rows.Where(Eligible).SelectMany(Questions), map.Fields.Select(f => f.Name).Where(n => n != "Username"), Reading ?? progress, ct))
            outcome = await Crowd.Run(graph, rows, Eligible, r => Process(r, apply, ct), progress, ct,
                r => r.Status is "Deferred" or "Unknown" || r.Status.StartsWith("Failed", StringComparison.Ordinal), null, Saved, most);
        if (!apply) UpdateMap.RejectDuplicates(rows);
        return outcome;
    }

    IEnumerable<(string,string,string)> Questions(UpdateRow row)
    {
        if (map.ById) yield return ("id", row.Key, "");
        else
        {
            yield return ("who", row.Key, graph.Tenant.Issuer);
            yield return ("who", row.Key, "mail");
        }
        if (row.Values.TryGetValue("Username", out var name)) yield return ("who", (string)name, graph.Tenant.Issuer);
    }

    // Still the address of this person. One read of the account answers it, without two searches.
    bool Theirs(JsonElement user, string email) => user.GetProperty("identities").EnumerateArray().Any(i =>
        string.Equals(i.GetProperty("issuerAssignedId").GetString(), email, StringComparison.OrdinalIgnoreCase) &&
        (i.GetProperty("signInType").GetString() == "emailAddress" || i.GetProperty("issuer").GetString() == "mail"));

    // The answer to a change got lost. The account shows whether it went through. If it didn’t, the change can be sent again:
    // setting the same value twice gives the same result.
    async Task<(UpdateRow,TimeSpan?)> Settle(UpdateRow row, CancellationToken ct)
    {
        bool untouched = false;
        foreach (int seconds in new[] { 2, 6, 15 })
        {
            try
            {
                await graph.Pause(TimeSpan.FromSeconds(seconds), ct);
                if (row.Values.TryGetValue("Username", out var name))
                {
                    if (await graph.HasUsername(row.Id!.Value, (string)name, ct, StringComparison.Ordinal)) return (row with { Status = "Updated" }, null);
                    continue;
                }
                var now = await graph.Profile(row.Id!.Value, row.Values.Keys, ct);
                if (row.Changes!.All(c => Equals(Read(now, c.Name), c.After))) return (row with { Status = "Updated" }, null);
                untouched = row.Changes!.All(c => Equals(Read(now, c.Name), c.Before));
            }
            catch (Exception) { if (ct.IsCancellationRequested) break; }
        }
        return untouched && !ct.IsCancellationRequested ? (row with { Status = "Deferred" }, TimeSpan.Zero) : (row with { Status = "Unknown" }, null);
    }

    static object? Read(JsonElement profile, string name)
    {
        if (!profile.TryGetProperty(name, out var v))
        {
            if (name.StartsWith("extension_", StringComparison.Ordinal)) return null;
            throw new InvalidDataException();
        }
        return v.ValueKind switch
        {
            JsonValueKind.Null => null, JsonValueKind.String => v.GetString(),
            JsonValueKind.True or JsonValueKind.False => v.GetBoolean(),
            JsonValueKind.Number => v.GetInt32(), _ => throw new InvalidDataException()
        };
    }

    async Task<(UpdateRow,TimeSpan?)> Process(UpdateRow row, bool apply, CancellationToken ct)
    {
        bool sending = false;
        try
        {
            var id = map.ById ? Guid.Parse(row.Key) : apply ? row.Id : await graph.FindEmail(row.Key, ct);
            if (apply && id != row.Id) return (row with { Status="Conflict" }, null);
            if (!id.HasValue) return (row with { Status="Not found" }, null);
            row = row with { Id = id };
            if(row.Values.TryGetValue("Username",out var name))
            {
                if(await graph.UsernameOwner((string)name,ct) is Guid owner && owner!=id)return(row with{Status="Username in use"},null);
                var profile=await graph.Profile(id.Value,["identities"],ct);
                if(profile.GetProperty("id").GetGuid()!=id || apply && !map.ById && !Theirs(profile,row.Key))return(row with{Status="Conflict"},null);
                var alias=Username.Prepare(profile,graph.Tenant.Issuer,(string)name);
                var diff=new Change("Username",alias.Before,name);
                if(Equals(name,alias.Before))return(row with{Status="Unchanged"},null);
                var snapshot=profile.GetProperty("identities").GetRawText();
                if(!apply)return(row with{Status="Ready",Changes=[diff],IdentitySnapshot=snapshot},null);
                if(row.Changes is not [var prior] || prior!=diff || snapshot!=row.IdentitySnapshot)return(row with{Status="Conflict"},null);
                sending=true;
                await graph.Patch(id.Value,new(){["identities"]=alias.Identities},ct);
                // Graph confirmed the change. A slow or throttled read must not report it as failed or deferred.
                var visible=await graph.HasUsername(id.Value,(string)name,ct,StringComparison.Ordinal);
                return(row with{Status=visible?"Updated":"Verify identity"},null);
            }
            var current = await graph.Profile(id.Value, apply && !map.ById ? row.Values.Keys.Append("identities") : row.Values.Keys, ct);
            if (current.GetProperty("id").GetGuid() != id || apply && !map.ById && !Theirs(current, row.Key)) return (row with { Status="Conflict" }, null);
            var changes = row.Values.Select(p => new Change(p.Key, Read(current, p.Key), p.Value))
                .Where(c => !Equals(c.Before, c.After)).ToArray();
            if (!apply) return (row with { Changes=changes, Status=changes.Length > 0 ? "Ready" : "Unchanged" }, null);
            if (changes.Length == 0) return (row with { Status="Unchanged" }, null);
            if (row.Changes == null || !changes.SequenceEqual(row.Changes)) return (row with { Status="Conflict" }, null);
            ct.ThrowIfCancellationRequested();
            sending = true;
            await graph.Patch(id.Value, changes.ToDictionary(c => c.Name, c => c.After), ct);
            return (row with { Status="Updated" }, null);
        }
        // Still ready, because nothing was sent. The next run looks at this person again anyway.
        catch (NotSentException) { return (row with { Status="Ready" }, null); }
        catch (GraphError e) when (e.Status == 429 || (!sending && e.Status is 408 or >= 500))
        {
            return (row with { Status="Deferred" }, e.Wait ?? TimeSpan.Zero);
        }
        catch (GraphError e) when (e.Status is >= 400 and < 500 and not 408)
        {
            return (row with { Status=e.Status == 404 ? "Not found" : $"Failed {e.Status}" }, null);
        }
        catch (Exception e)
        {
            if (sending) return await Settle(row, ct);
            if (ct.IsCancellationRequested) return (row with { Status=apply ? "Ready" : "Unchecked" }, null);
            if (e is HttpRequestException or OperationCanceledException) return (row with { Status="Deferred" }, TimeSpan.Zero);
            return (row with { Status="Failed" }, null);
        }
    }
}
