using System.IO;
using System.Text.Json;

namespace Eeid;

internal sealed record ConvertedPerson(int Record,Guid Id,Guid? NewId,string State,bool InPlace)
{
    internal bool CanFinish=>State=="converted";
    // A conversion that was interrupted can be undone too.
    internal bool CanUndo=>State is "converted" or "finished" or "started" or "attention";
}

// What an email code to password conversion wrote down. The script reads the same file to finish or undo it.
internal sealed record ConversionJournal(string File,Guid Tenant,Guid Flow,string Digest,int EmailColumn,ConvertedPerson[] People)
{
    // How far a conversion got, in either direction. The last line about a person counts.
    internal static (int Done,int All) Count(string path)
    {
        Dictionary<int,bool> people=[];
        foreach(var line in System.IO.File.ReadLines(path))
        {
            try
            {
                var row=JsonSerializer.Deserialize<JsonElement>(line).GetProperty("Row");
                people[row.GetProperty("Record").GetInt32()]=row.TryGetProperty("State",out var state)?state.GetString()=="converted":row.GetProperty("Status").GetString()!.StartsWith("Identity updated",StringComparison.Ordinal);
            }
            catch(Exception error) when(error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException){ /* A line that was cut off. The one before it still counts. */ }
        }
        return (people.Values.Count(done=>done),people.Count);
    }

    internal static ConversionJournal Read(string path)
    {
        const string Other="This isn’t a journal from Convert users. Choose the .jsonl file that you named before the conversion started.";
        ConversionJournal? journal=null;
        var people=new Dictionary<int,ConvertedPerson>();
        if(new FileInfo(path).Length>64_000_000)throw new InvalidDataException(Other);
        foreach(var line in System.IO.File.ReadLines(path))
        {
            JsonElement entry;
            // A crash can cut off a line. The one before it still counts.
            try{entry=JsonSerializer.Deserialize<JsonElement>(line);}catch(JsonException){continue;}
            try
            {
                if(entry.GetProperty("Target").GetString()!="EmailPassword")
                    throw new InvalidDataException("This journal is from a change to email codes. That change can’t be finished or undone here.");
                var row=entry.GetProperty("Row");
                var seen=new ConversionJournal(path,entry.GetProperty("TenantId").GetGuid(),entry.GetProperty("Flow").GetGuid(),
                    entry.GetProperty("CsvHash").GetString()!,entry.GetProperty("Column").GetInt32(),[]);
                if(journal!=null && seen with {People=journal.People}!=journal)throw new InvalidDataException("This journal mixes two conversions, so it can’t be used.");
                journal??=seen;
                int record=row.GetProperty("Record").GetInt32();
                people[record]=new(record,row.GetProperty("UserId").GetGuid(),
                    row.GetProperty("NewId") is {ValueKind:JsonValueKind.String} id?id.GetGuid():null,
                    row.GetProperty("State").GetString()??"",row.GetProperty("InPlace").ValueKind==JsonValueKind.True);
            }
            catch(Exception error) when(error is KeyNotFoundException or InvalidOperationException or FormatException){throw new InvalidDataException(Other);}
        }
        return journal is {} found && people.Count>0?found with {People=[..people.Values.OrderBy(p=>p.Record)]}:throw new InvalidDataException(Other);
    }
}
