# Tenant automation

Small jobs that keep working after you close the app. They run in **Azure Automation**, in a workforce tenant with an Azure subscription, because an external tenant has none of its own. The app prepares a folder with everything the job needs. It never signs in to Azure.

| Job | Where | What it does |
| --- | --- | --- |
| [Populate unknown display names](#populate-unknown-display-names) | **Configuration → Open automation** | Names customers who are called "unknown" |
| [Smart groups](#smart-groups) | **Groups → Build a smart group** | Keeps group membership in step with attributes |

## Populate unknown display names

When a user flow doesn't ask for a display name, Entra calls the new customer "unknown". Apps and emails then greet people that way. This job builds the name from their first and last name.

1. **Check** counts the people affected and changes nothing. It also lists sign-up flows that don't ask for both names. Fix those first, or their customers stay unknown.
2. **Name:** choose "Ada Lovelace" or "Lovelace, Ada", and what to do when someone has only one of the two names.
3. **Schedule:** every hour, every day, or **Just once**. Just once saves a CSV that you apply with [Update profiles](users.md#update-profiles), without Azure.
4. **Azure:** hand the folder to your cloud team, or fill in your own Azure details.
5. **Save** the folder and follow its `START-HERE.md`.

The job only looks at people whose display name is exactly `unknown`, and changes nothing else. It reads each person again before the change, so a name that someone just entered is kept. It names up to 500 people in one run. The rest wait for the next one.

## Smart groups

Follow [Build a smart group](groups.md#build-a-smart-group), and choose **Keep it updated** on the **Run** step. Then set how many removals are normal, how often it runs and who sets it up in Azure.

On every run, the job:

1. Checks that each custom attribute in the rule still exists.
2. Reads every group, its members, its description and all users. Any gap stops the job.
3. Stops for a group if nobody matches, if more people than the limit would be removed, or if more than 10,000 would be added. Nothing changes in that group. Other groups are still updated.
4. Reads each person again before adding or removing them, and logs each change by object ID.
5. Fails at the end if any group was stopped, so an alert can pick it up.

[Approving a large removal](groups.md#approve-an-automated-removal) needs no change to the job.

## What's in the folder

| File | Purpose |
| --- | --- |
| `START-HERE.md` | What the job does and how to set it up, step by step |
| `DisplayNames.ps1` or `SmartGroups.ps1` | The job itself, with your choices built in |
| `Deploy.ps1` | Creates the job as a draft. Never publishes, schedules or overwrites |
| `PERMISSIONS.md` | The app, certificate and permissions it needs |
| `TEST-PLAN.md` | Checks before it goes live |
| `ROLLBACK.md` | How to stop it or undo changes |
| `REMOVALS.md`, `settings.json` | Smart groups only: approvals, and the rule in plain values |

The folder holds no passwords or keys. It does hold IDs of your tenant and groups, so share it only with the people who need it.

## Set it up in Azure

`START-HERE.md` has the exact commands. In short:

1. In the external tenant, create an app registration used only by this job, with a certificate. Give it the permission to read, and grant consent.
2. Run `Deploy.ps1` without switches. It only checks the subscription and what exists.
3. Run it with `-Prepare` to create the resource group and the Automation account. Azure may charge for these.
4. In Azure, add a [PowerShell 7.4 runtime](https://learn.microsoft.com/en-us/azure/automation/manage-runtime-environment) with Microsoft.Graph.Authentication, and upload the certificate.
5. Run `Deploy.ps1 -ImportDraft`, and work through the test plan in the **Test pane**. While `ApplyTo` is empty, the job only counts.
6. Add the permission to write, publish the job, and link a schedule with `ApplyTo` set to the external tenant's ID.
7. Add an alert for failed jobs.

| Job | Application permissions to read | To write |
| --- | --- | --- |
| Display names | User.Read.All | User.ReadUpdate.All |
| Smart groups | User.Read.All, GroupMember.Read.All, and Application.Read.All for custom attributes | GroupMember.ReadWrite.All |

These work without anyone signed in, so limit who can edit the job and use its certificate. Run only one job at a time. The job warns when its certificate expires within 14 days.

To change the rule or a choice, build a new folder and replace the draft in Azure yourself.
