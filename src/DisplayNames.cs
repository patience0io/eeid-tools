using System.IO;
using System.Text.Json;

namespace Eeid;

internal sealed record UnknownPerson(Guid Id,string First,string Last)
{
    internal string? Name(bool lastFirst,bool partial)
    {
        string name=First!="" && Last!=""?lastFirst?$"{Last}, {First}":$"{First} {Last}":partial?First+Last:"";
        return name=="" || name.Length>256 || name.Equals("unknown",StringComparison.OrdinalIgnoreCase)?null:name;
    }
}

public sealed partial class Graph
{
    // Entra calls someone "unknown" when the user flow that created them didn't ask for a display name.
    internal async Task<UnknownPerson[]> UnknownPeople(Action<int> progress,CancellationToken ct)
    {
        if(authorize!=null)await authorize(["Organization.Read.All","User.Read.All"],ct);
        await VerifyTenant(ct);
        List<UnknownPerson> people=[];
        await foreach(var user in Pages("users?$filter=displayName eq 'unknown'&$select=id,displayName,givenName,surname&$top=500",ct))
        {
            if(!SameText(Property(user,"displayName"),"unknown"))continue;
            people.Add(new(user.GetProperty("id").GetGuid(),(Property(user,"givenName")??"").Trim(),(Property(user,"surname")??"").Trim()));
            progress(people.Count);
        }
        ct.ThrowIfCancellationRequested();
        return [..people];
    }

    // A file for Update profiles. Names a spreadsheet would run as a formula are left out.
    internal static (string Text,int Count) NameFile(IEnumerable<UnknownPerson> people,bool lastFirst,bool partial)
    {
        using var text=new StringWriter();
        text.WriteLine("ObjectId,displayName");
        int count=0;
        foreach(var person in people)
        {
            if(person.Name(lastFirst,partial) is not {} name || SafeValue(name,out var risky)!=name || risky)continue;
            text.WriteLine(person.Id+","+Cell(name));
            count++;
        }
        return (text.ToString(),count);
    }
}

// Everything needed to run the job in Azure, with or without this app.
internal sealed record NameHandoff(Guid Tenant,string TenantName,bool LastFirst,bool Partial,bool Hourly,Deployment? Azure)
{
    internal const string File="DisplayNames.ps1",Book="EEID-DisplayNames";
    string Often=>Hourly?"every hour":"once a day";
    string Shape=>LastFirst?"Lovelace, Ada":"Ada Lovelace";

    internal string Runbook()=>SetupFolder.Pin(SetupFolder.Resource("DisplayName.ps1").Replace("# SETTINGS",
        $"# Edit these to change the result.\n$lastFirst = ${(LastFirst?"true":"false")}\n$partial = ${(Partial?"true":"false")}\n$limit = 500"),Tenant);

    internal Dictionary<string,string> Files()=>new()
    {
        [File]=Runbook(),
        ["Deploy.ps1"]=Deployment.ForFolder(Tenant,Azure,File,Book),
        ["START-HERE.md"]=$"""
            # Populate unknown display names

            This folder sets up an Azure Automation job for the external tenant **{TenantName}** (`{Tenant}`).

            Entra calls a new customer **unknown** when the user flow doesn't ask for a display name. The job finds those people {Often} and builds the name from their first and last name, such as **{Shape}**.

            - Only people whose display name is exactly `unknown` are considered.
            - {(Partial?"When someone has only a first or only a last name, the job uses that one.":"People without both a first and a last name are left alone.")}
            - Only the display name changes. Accounts are never created, turned off or deleted.
            - Up to 500 people are named in one run. The rest wait for the next run.

            ## Set it up

            {SetupFolder.Steps(Azure,File,Often,Tenant,"Add an alert for failed jobs. Run one job at a time.")}

            See `ROLLBACK.md` to stop or undo.
            """,
        ["PERMISSIONS.md"]=$"""
            # Permissions

            Create one app registration in the external tenant `{Tenant}`, used only for this job.

            | When | Microsoft Graph application permissions |
            |---|---|
            | Preview | `User.Read.All` |
            | After the test plan passes | Add `User.ReadUpdate.All` |

            - Use a certificate, not a client secret. Upload the public part to the app and the private part to the Automation account.
            - An administrator must grant consent in the external tenant.
            - `User.ReadUpdate.All` can change the profile of anyone in the tenant. Limit who can edit the runbook and use the certificate.
            - The job warns when the certificate expires within 14 days.
            """,
        ["TEST-PLAN.md"]=$"""
            # Test plan

            Use the **Test pane** in Azure Automation. Leave **ApplyTo** empty for steps 1 to 3.

            1. Sign up a test customer through your user flow and enter a first and last name. In Entra, their display name is `unknown`. If it isn't, this tenant doesn't need the job.
            2. Run it. **Named** shows how many people would get a name. Compare it with the check in {Product.Name}.
            3. **WithoutName** counts people without enough of a name. If it keeps growing, ask for first and last name in the user flow.
            4. Grant the write permission and set ApplyTo to `{Tenant}`. Run it once and open the test customer in Entra.
            5. Run it again. **Named** should be 0.
            """,
        ["ROLLBACK.md"]=$"""
            # Stop or undo

            1. **Stop:** unlink the schedule from the runbook. A run that already started can be stopped under **Jobs**.
            2. **See what changed:** open the job's output. Every change is logged as `Named <user ID>`. Names are never logged.
            3. **Undo:** set the display name for those IDs with a CSV, under **Users > Update profiles** in {Product.Name}.
            4. **Retire it:** delete the runbook, the certificate and the app registration.
            """
    };
}
