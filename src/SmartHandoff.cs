using System.IO;
using System.Text.Json;

namespace Eeid;

// Everything another team needs to run a smart group in Azure. Nothing here is a secret.
internal sealed record SmartHandoff(SavedRule Rule,string TenantName,string Title,bool Hourly)
{
    internal const string Book="EEID-SmartGroups";
    bool Custom=>Rule.Conditions.Any(c=>c.Name.StartsWith("extension_",StringComparison.Ordinal));
    bool Mfa=>Rule.Conditions.Any(c=>MfaFacts.Is(c.Name));
    bool OnlyMfa=>Rule.Conditions.All(c=>MfaFacts.Is(c.Name));
    SavedGroup[] Groups=>Rule.Groups!;
    static string Short(string name)=>name.StartsWith("extension_",StringComparison.Ordinal) && name.Length>43?name[43..]:name;
    internal string[] Reads=>["User.Read.All","GroupMember.Read.All",..Custom?new[]{"Application.Read.All"}:[],..Mfa?new[]{Graph.MfaScope}:[]];
    string Often=>Hourly?"every hour":"once a day";

    internal static string Describe(SavedCondition condition,string? value=null)=>MfaFacts.Is(condition.Name)?MfaFacts.Say(condition.Name,condition.Value):Short(condition.Name)+" "+condition.Operator switch
    {
        "Equals"=>"is "+(value??condition.Value),"Not equal"=>"is not "+condition.Value,"Present"=>"has any value",
        "Today or later"=>"is today or later","Before today"=>"is before today",_=>condition.Operator
    };

    string RuleText(SavedGroup group)=>string.Join(Rule.Any?" or ":" and ",Rule.Conditions.Select((c,i)=>Describe(c,i==0?group.Value:null)));

    internal static string Runbook(SavedRule rule)
    {
        rule.Check(rule.Tenant);
        if(rule.Scoped)throw new InvalidDataException("A rule limited to a CSV can't run on a schedule.");
        var groups=(rule.Groups??throw new InvalidDataException("Choose at least one group.")).Select(g=>new{g.Id,
            Conditions=rule.Conditions.Select((c,i)=>(i==0 && g.Value!=null?c with{Value=g.Value}:c).Read().ForScript())});
        var data=JsonSerializer.Serialize(new{rule.Any,rule.Remove,rule.RemoveLimit,rule.Limit,Groups=groups}).Replace("'","\\u0027").Replace("@","\\u0040");
        return SetupFolder.Pin(SetupFolder.Resource("SmartGroups.ps1").Replace("# RULE","$rule = '"+data+"' | ConvertFrom-Json").Replace("# SMART",ScriptExport.Template("SmartRule")),rule.Tenant);
    }

    internal Dictionary<string,string> Files()
    {
        string groups=string.Join("\n",Groups.Select(g=>$"| {g.Name.Replace("|","/")} | `{g.Id}` | {RuleText(g).Replace("|","/")} |"));
        string read=string.Join(", ",Reads.Select(r=>$"`{r}`"));
        return new()
        {
            ["SmartGroups.ps1"]=Runbook(Rule),
            ["Deploy.ps1"]=Deployment.ForFolder(Rule.Tenant,"SmartGroups.ps1",Book),
            ["settings.json"]=JsonSerializer.Serialize(new{Tenant=Rule.Tenant,TenantName,Schedule=Often,StopIfMoreRemovalsThan=Rule.RemoveLimit,StopIfMoreAdditionsThan=Rule.Limit,
                Combine=Rule.Any?"Any condition":"All conditions",Groups=Groups.Select(g=>new{g.Id,g.Name,Rule=RuleText(g)}),
                Attributes=Rule.Conditions.Select(c=>c.Name).Distinct()},new JsonSerializerOptions{WriteIndented=true}),
            ["START-HERE.md"]=$"""
                # {Title}

                This folder sets up an Azure Automation job that keeps group membership up to date in the external tenant **{TenantName}** (`{Rule.Tenant}`).

                | Group | Object ID | Who belongs |
                |---|---|---|
                {groups}

                It runs {Often}. It adds people who match and {(Rule.Remove?"removes people who no longer match, including people who were added by hand":"never removes anyone")}. It never creates, changes or deletes accounts.

                ## Set it up

                {SetupFolder.Steps("SmartGroups.ps1",Often,Rule.Tenant,"Add an alert for failed jobs, so someone sees when a large removal needs approval.")}

                Run one job at a time. See `REMOVALS.md` for approvals and `ROLLBACK.md` to stop or undo.
                """,
            ["PERMISSIONS.md"]=$"""
                # Permissions

                Create one app registration in the external tenant `{Rule.Tenant}`, used only for this job.

                | For | Microsoft Graph application permissions |
                |---|---|
                | Reading | {read} |
                | Changing members | `GroupMember.ReadWrite.All` |

                - Use a certificate, not a client secret. Upload the public part to the app and the private part to the Automation account.
                - An administrator grants consent for all of them at once in the external tenant. The job changes nothing while **ApplyTo** is empty.
                - `GroupMember.ReadWrite.All` can change members of any security group that isn't used for roles. Limit who can edit the runbook and use the certificate.
                {(Mfa?"- `UserAuthenticationMethod.Read.All` shows which sign-in methods people have, including phone numbers. The job only uses the kind of method and never logs it.\n":"")}- The job warns when the certificate expires within 14 days.
                """,
            ["TEST-PLAN.md"]=$"""
                # Test plan

                Use the **Test pane** in Azure Automation. Leave **ApplyTo** empty for steps 1 to 4.

                1. Run it. Compare additions, removals and undecided people with what the group owner expects.
                {(OnlyMfa?"2. Set up or remove the method on one test customer so they match. The next preview shows one more addition.\n3. Someone whose MFA methods can't be read is kept and counted as undecided.":"2. Set the attribute on one test customer so they match. The next preview shows one more addition.\n3. Clear the attribute on a test customer who is already a member. They are kept and counted as undecided.")}
                4. If more than {Rule.RemoveLimit} people would be removed, check that the job fails and makes no change.
                5. Set ApplyTo to `{Rule.Tenant}`. Run it once and check the group in Entra.
                6. Run it again. It should change nothing.
                """,
            ["REMOVALS.md"]=$"""
                # Removals and approvals

                {(Rule.Remove?$"The job stops for a group if more than **{Rule.RemoveLimit}** people would be removed in one run. Nothing changes in that group, the job fails and the error shows the exact text needed to approve it.":"This rule never removes anyone.")}

                To approve a larger removal, add this to the **group's description** in Entra, then run the job again:

                ```text
                [#AllowRemovals:250 until 2026-12-31]
                ```

                - The number is the most people one run may remove. The date is the last day it works (UTC).
                - It applies to that group only and can only raise the limit.
                - A mistyped, expired or repeated tag is ignored. The job log says why.
                - The job never edits the description. Remove the tag when you are done, or let it expire.
                - Anyone who can edit the description can approve removals. That includes group owners.

                The tag never overrides these. The job stops when:

                - the users or members can't be read completely
                - an attribute in the rule no longer exists
                - {(OnlyMfa?"nobody's MFA methods can be read":"nobody matches the rule")}

                People with a blank attribute, a date that isn't written like 2026-12-31, or MFA methods that can't be read are kept and counted in the log.
                """,
            ["ROLLBACK.md"]=$"""
                # Stop or undo

                1. **Stop:** unlink the schedule from the runbook. A run that already started can be stopped under **Jobs**.
                2. **See what changed:** open the job's output. Every change is logged as `Added <user ID> to <group ID>` or `Removed <user ID> from <group ID>`.
                3. **Undo:** add or remove those people. {Product.Name} can do this from a CSV with an `ObjectId` column under **Groups > Add members** or **Remove members**.
                4. Correct the attribute or rule before you link the schedule again. Otherwise the next run repeats the change.
                5. **Retire it:** delete the runbook, the certificate and the app registration.
                """
        };
    }

    internal string Save(string parent)=>SetupFolder.Save(parent,Title,Files());
}
