using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace Eeid;

internal enum SwitchState {Unchecked,Ready,Same,Skipped,Done,Failed,Unsure}

// One person in a list. On is what Entra says now.
internal sealed record SwitchRow(int Record,string Key,Guid Id=default,string Name="",string SignIn="",bool? On=null,SwitchState State=SwitchState.Unchecked,string Note="")
{
    // What the table shows.
    public string Person=>Name!=""?Name:Key;
    public string Account=>SignIn!=""?SignIn:Key;
    public string Now=>On switch{true=>"On",false=>"Off",_=>"—"};
    public string Outcome=>Note;
    public string Tone=>State switch{SwitchState.Ready or SwitchState.Done=>"Good",SwitchState.Failed or SwitchState.Unsure=>"Warn",_=>"Plain"};
}

// Whether people can sign in. Accounts, groups and details are never touched.
internal static class SignInSwitch
{
    internal const string Permission="User.EnableDisableAccount.All";
    internal const int Most=5000;
    static readonly string[] Columns=["ObjectId","UserId","Id","SignInEmail","Email","EmailAddress","Mail","Username","UserPrincipalName"];
    internal static readonly string[] Fields=["displayName","mail","userPrincipalName","accountEnabled","userType","identities","onPremisesSyncEnabled"];

    // The column that says who each row is. Object IDs win over addresses.
    internal static int Column(Import file)=>Columns.Select(name=>Array.FindIndex(file.Headers,h=>h.Replace(" ","").Replace("-","").Replace("_","").Equals(name,StringComparison.OrdinalIgnoreCase))).FirstOrDefault(i=>i>=0,-1);

    internal static SwitchRow[] Rows(Import file,int column)
    {
        if(column<0 || column>=file.Headers.Length)throw new InvalidDataException("Choose the column that says who each person is.");
        if(file.Records.Count>Most)throw new InvalidDataException($"Use at most {Most:N0} rows at a time.");
        HashSet<string> seen=new(StringComparer.OrdinalIgnoreCase);
        return file.Records.Select((cells,i)=>{
            string key=cells[column].Trim();
            var row=new SwitchRow(i+1,key==""?$"Row {i+2}":key);
            return key==""?row with{State=SwitchState.Skipped,Note="The cell is empty"}:seen.Add(key)?row:row with{State=SwitchState.Skipped,Note="Listed twice"};
        }).ToArray();
    }

    // Two addresses can belong to one person.
    internal static void RejectRepeats(SwitchRow[] rows)
    {
        HashSet<Guid> seen=[];
        for(int i=0;i<rows.Length;i++)
            if(rows[i].State==SwitchState.Ready && !seen.Add(rows[i].Id))rows[i]=rows[i] with{State=SwitchState.Skipped,Note="Listed twice"};
    }

    // Null when the switch may be changed.
    internal static string? Refusal(JsonElement user,IEnumerable<JsonElement> memberships)
    {
        if(user.TryGetProperty("onPremisesSyncEnabled",out var synced) && synced.ValueKind==JsonValueKind.True)return "Synced from on-premises, change it there";
        if(user.GetProperty("userType").ValueKind!=JsonValueKind.String || user.GetProperty("userType").GetString()!="Member" || !Groups.HasCustomerSignIn(user))return "Not a customer, change it in Entra";
        return memberships.Any(m=>m.TryGetProperty("@odata.type",out var type) && type.GetString()=="#microsoft.graph.directoryRole" ||
            m.TryGetProperty("isAssignableToRole",out var role) && role.ValueKind==JsonValueKind.True)?"Has an administrator role, change it in Entra":null;
    }

    internal static string Script(Guid tenant,Guid client,bool on,Guid[] ids)
    {
        if(tenant==Guid.Empty || client==Guid.Empty || ids.Length is <1 or >Most || ids.Contains(Guid.Empty) || ids.Distinct().Count()!=ids.Length)
            throw new InvalidDataException("Choose at least one person.");
        return ScriptExport.Template("Session")
            .Replace("@TITLE@",$"Turn sign-in {(on?"on":"off")}").Replace("@TENANT@",tenant.ToString())
            .Replace("    [guid]$TenantId,",$"    [guid]$TenantId='{tenant}',")
            .Replace("    [guid]$ClientId,",$"    [guid]$ClientId='{client}',")
            .Replace("@USAGE@","Run this file without flags to see what would change. Add -Apply to change it after you confirm.")
            .Replace("@GUIDANCE@","Use current Microsoft.Graph.Authentication. Keep this file private. It holds user IDs.")
            .Replace("@PARAMETERS@","    [switch]$Apply,")
            .Replace("@INPUT@",ScriptExport.Template("SignInSwitchInput").Replace("__CLIENT__",client.ToString()).Replace("__ON__",on?"$true":"$false")
                .Replace("__IDS__",string.Join(",\n    ",ids.Select(id=>$"'{id}'"))))
            .Replace("@SCOPES@","'Organization.Read.All','User.Read.All','GroupMember.Read.All'")
            .Replace("@WRITE_SCOPE@","if($Apply){$scopes+='"+Permission+"'}")
            .Replace("@OPERATION@",ScriptExport.Template("GroupRead")+"\n"+ScriptExport.Template("SignInSwitch"));
    }

    // Can be used again to turn the same people back.
    internal static string Report(IEnumerable<SwitchRow> rows)
    {
        using var text=new StringWriter();
        text.WriteLine("ObjectId,Person,SignIn,Result");
        foreach(var row in rows)text.WriteLine(string.Join(',',new[]{row.Id==default?"":row.Id.ToString(),row.Person,row.Account,row.Note}.Select(DirectoryReport.Cell)));
        return text.ToString();
    }
}

public sealed partial class Graph
{
    internal async Task SwitchAccess(bool write,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All","GroupMember.Read.All",..write?new[]{SignInSwitch.Permission}:[]],ct);
        await VerifyTenant(ct);
    }

    async Task<SwitchRow> ReadSwitch(SwitchRow row,bool on,CancellationToken ct)
    {
        Guid? id;
        try{id=row.Id!=default?row.Id:await OnePerson(row.Key,ct);}
        catch(InvalidDataException){return row with{State=SwitchState.Skipped,Note="More than one account uses this address"};}
        if(id is not {} person)return row with{State=SwitchState.Skipped,Note="Nobody was found"};
        JsonElement user;
        try{user=await Profile(person,SignInSwitch.Fields,ct);}
        catch(GraphError e) when(e.Status==404){return row with{State=SwitchState.Skipped,Note="Nobody was found"};}
        if(user.GetProperty("id").GetGuid()!=person)throw new InvalidDataException("Entra returned a different user.");
        var seen=Summary(user,Tenant.Issuer);
        bool now=user.GetProperty("accountEnabled").ValueKind switch{JsonValueKind.True=>true,JsonValueKind.False=>false,_=>throw new InvalidDataException("Entra didn’t say if sign-in is on.")};
        row=row with{Id=person,Name=seen.Name,SignIn=seen.SignIn,On=now};
        List<JsonElement> memberships=[];
        await foreach(var item in Pages($"users/{person}/transitiveMemberOf?$select=id,isAssignableToRole",ct))memberships.Add(item);
        ct.ThrowIfCancellationRequested();
        return SignInSwitch.Refusal(user,memberships) is {} why?row with{State=SwitchState.Skipped,Note=why}:
            now==on?row with{State=SwitchState.Same,Note=on?"Already on":"Already off"}:row with{State=SwitchState.Ready,Note=on?"Will be turned on":"Will be turned off"};
    }

    // Reads everyone again just before writing, so a new administrator role or a change by someone else stops that person.
    internal async Task<(SwitchRow,TimeSpan?)> Switch(SwitchRow row,bool on,bool apply,CancellationToken ct)
    {
        bool sending=false;
        try
        {
            var now=await ReadSwitch(row,on,ct);
            if(!apply || now.State!=SwitchState.Ready)return(now,null);
            ct.ThrowIfCancellationRequested();
            sending=true;
            await Patch(now.Id,new(){["accountEnabled"]=on},ct);
            return(now with{On=on,State=SwitchState.Done,Note=on?"Turned on":"Turned off"},null);
        }
        catch(NotSentException){return(row with{State=SwitchState.Failed,Note="Stopped before it was changed"},null);}
        catch(GraphError e) when(e.Status==429 || !sending && e.Status is 408 or >=500){return(row with{State=SwitchState.Failed,Note="Entra was busy, try again"},e.Wait??TimeSpan.Zero);}
        catch(GraphError e) when(e.Status is >=400 and <500 and not 408){return(row with{State=SwitchState.Failed,Note=e.Status==403?(sending?"Your role can’t change this person":"No access to read this person"):$"Not changed (HTTP {e.Status})"},null);}
        catch(Exception e) when(e is GraphError or HttpRequestException or OperationCanceledException or JsonException or InvalidDataException or KeyNotFoundException or InvalidOperationException)
        {
            if(sending)return(row with{State=SwitchState.Unsure,Note="The answer was lost, check again"},null);
            if(ct.IsCancellationRequested)return(row with{State=apply?SwitchState.Failed:SwitchState.Unchecked,Note="Stopped"},null);
            return e is HttpRequestException or OperationCanceledException?(row with{State=SwitchState.Failed,Note="No connection, try again"},TimeSpan.Zero):(row with{State=SwitchState.Failed,Note="This account couldn’t be read"},null);
        }
    }
}
