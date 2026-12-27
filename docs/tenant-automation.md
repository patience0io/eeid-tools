# Tenant automation

Small jobs that keep working after you close the app. They run in **Azure Automation**, in a workforce tenant with an Azure subscription, because an external tenant has none of its own. The app can [set the job up for you](#set-it-up-from-the-app), or save a folder that your cloud team can use without it.

| Job | Where | What it does |
| --- | --- | --- |
| [Populate unknown display names](#populate-unknown-display-names) | **Configuration → Open automation** | Names customers who are called "unknown" |
| [Smart groups](#smart-groups) | **Groups → Build a smart group** | Keeps group membership in step with attributes |

## Populate unknown display names

When a user flow doesn't ask for a display name, Entra calls the new customer "unknown". Apps and emails then greet people that way. This job builds the name from their first and last name.

1. **Check** counts the people affected and changes nothing. It also lists sign-up flows that don't ask for both names. Fix those first, or their customers stay unknown.
2. **Name:** choose "Ada Lovelace" or "Lovelace, Ada", and what to do when someone has only one of the two names.
3. **Schedule:** every hour, every day, or **Just once**. Just once saves a CSV that you apply with [Update profiles](users.md#update-profiles), without Azure.
4. **Azure:** choose **Set it up here**, or **Hand off to my cloud team** to save a folder.

The job only looks at people whose display name is exactly `unknown`, and changes nothing else. It reads each person again before the change, so a name that someone just entered is kept. It names up to 500 people in one run. The rest wait for the next one.

## Smart groups

Follow [Build a smart group](groups.md#build-a-smart-group), and choose **Keep it updated** on the **Run** step. Then set how many removals are normal, how often it runs and who sets it up in Azure.

On every run, the job:

1. Checks that each custom attribute in the rule still exists.
2. Reads every group, its members, its description and all users. Any gap stops the job. For a rule about MFA it then reads the methods of the people it needs. Someone whose methods can't be read is left as they are.
3. Stops for a group if nobody matches (except for a rule about MFA alone), if more people than the limit would be removed, or if more than 10,000 would be added. Nothing changes in that group. Other groups are still updated.
4. Reads each person again before adding or removing them, and logs each change by object ID.
5. Fails at the end if any group was stopped, so an alert can pick it up.

[Approving a large removal](groups.md#approve-an-automated-removal) needs no change to the job.

## Set it up from the app

Choose **Set it up here**. It takes about 15 minutes. You can stop after any part and continue later.

| Step | What happens |
| --- | --- |
| **Azure** | Sign in to the tenant with your Azure subscription, and pick where the job runs. Your sign-in to the external tenant stays as it is |
| **Access** | Creates an app registration for this job in the external tenant. An administrator approves everything it needs, once, on Microsoft's page |
| **Create** | Lists what is new, then creates it in Azure after you confirm. The job is only a draft |
| **Test** | Runs the draft in Azure. It counts and changes nothing. The numbers are shown next to the ones from the app |
| **Turn on** | Publishes the job after you confirm. Its first run starts about 15 minutes later |

### What you need

| Where | What |
| --- | --- |
| This computer | Microsoft's PowerShell module Az.Accounts, version 3 or later. The app offers to install it for your Windows account |
| Azure, in a workforce tenant | **Contributor** on the subscription or resource group. For an Automation account that already exists, [Automation Contributor](https://learn.microsoft.com/en-us/azure/automation/automation-role-based-access-control) is enough |
| External tenant, to create the app registration | Application.ReadWrite.All, and a role such as Application Administrator |
| External tenant, to approve | [Global Administrator or Privileged Role Administrator](https://learn.microsoft.com/en-us/graph/permissions-overview). It can be someone else: copy the link and send it |

Azure includes [500 job minutes a month](https://azure.microsoft.com/en-us/pricing/details/automation/) for free. A job that runs every hour can need more than that.

### What the app is careful about

- **The certificate** is made in memory. Its private key goes to Azure only and is marked as not exportable. It is never saved on your computer.
- **Approved doesn't mean active.** The job may change things once it is approved, but it only does so after you turn it on. The test only counts.
- **Nothing made by someone else is changed.** The app only touches a job that it created for this tenant.
- **Nothing is deleted,** except the link to an old schedule when you change how often the job runs.
- The job carries tags in Azure with its name, the external tenant's ID and its app's ID, so the app can find it again.

It works in Azure's public cloud. Regions without the [PowerShell 7.4 runtime](https://learn.microsoft.com/en-us/azure/automation/manage-runtime-environment) aren't offered.

### Later

**Configuration → Open automation → Show my jobs** lists the jobs made here: whether they are on, the last and next run, and when the certificate ends.

| To | Do this |
| --- | --- |
| Stop the job for a while | **Pause**. **Turn back on** starts it again |
| Change the rule, names or schedule | **… → Change the rule** or **Change the settings**. Your answers are filled in. You test the new version before it replaces the old one |
| Renew the certificate | **… → Renew the certificate**, before it ends after one year. The old one works until the new one is in place |
| Get an email when a run fails | [Set up an alert](https://learn.microsoft.com/en-us/azure/automation/automation-alert-metric) in Azure |

### If Azure shows PowerShell 5.1

The job runs on PowerShell 7.4. The older view of the Azure portal [labels such jobs 5.1](https://learn.microsoft.com/en-us/azure/automation/runtime-environment-overview#limitations). To see the real version, open the Automation account's **Overview** and choose **Try Runtime environment experience**. The job stops by itself if it ever runs on an older version.

### Run it by hand

You don't need to: the schedule does it. To run the job sooner, first finish **Turn on**. Then open the job in Azure, choose **Start** and enter:

| Parameter | Value |
| --- | --- |
| `TenantId` | The external tenant's ID |
| `ClientId` | The client ID of the job's app registration |
| `CertificateName` | The name of the job, such as `EEID-SmartGroups-1a2b3c4d` |
| `ApplyTo` | Empty to only count. The external tenant's ID to make changes |

Making changes needs the permission that an administrator approves in **Access**. Without it, Entra answers `403 Forbidden` with "Insufficient privileges". After an approval, it can take a few minutes until the job's sign-in includes it. The job waits up to 10 minutes for that, then stops without changes.

## What's in the folder

**Hand off to my cloud team** saves these files:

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

## Set it up in Azure from the folder

`START-HERE.md` has the exact commands. In short:

1. In the external tenant, create an app registration used only by this job, with a certificate. Give it the permissions below, and grant consent once.
2. Run `Deploy.ps1` without switches. It only checks the subscription and what exists.
3. Run it with `-Prepare` to create the resource group and the Automation account. Azure may charge for these.
4. In Azure, add a [PowerShell 7.4 runtime](https://learn.microsoft.com/en-us/azure/automation/manage-runtime-environment) with Microsoft.Graph.Authentication, and upload the certificate.
5. Run `Deploy.ps1 -ImportDraft`, and work through the test plan in the **Test pane**. While `ApplyTo` is empty, the job only counts.
6. Publish the job, and link a schedule with `ApplyTo` set to the external tenant's ID.
7. Add an alert for failed jobs.

| Job | Application permissions to read | To write |
| --- | --- | --- |
| Display names | User.Read.All | User.ReadUpdate.All |
| Smart groups | User.Read.All, GroupMember.Read.All, Application.Read.All for custom attributes, and UserAuthenticationMethod.Read.All for MFA methods | GroupMember.ReadWrite.All |

These work without anyone signed in, so limit who can edit the job and use its certificate. Run only one job at a time. The job warns when its certificate expires within 14 days.

To change the rule or a choice, build a new folder and replace the draft in Azure yourself. A job set up this way isn't listed in the app.

### Replace a job from 1.0.0

A job from version 1.0.0 keeps running after you update the app. Replace it so that every change is written to the job's history. There are two ways:

| | Set up a new job in the app | Update the job in Azure |
| --- | --- | --- |
| Good for | Managing the job from the app later | Keeping the same schedule, certificate and app registration |
| 1 | Enter the same rule or choices, and choose **Set it up here** | Enter the same rule or choices, and save a new folder with **Hand off to my cloud team** |
| 2 | Continue until the test is done, and compare its numbers | Open the runbook in Azure, choose **Edit**, and replace its text with the new `SmartGroups.ps1` or `DisplayNames.ps1` |
| 3 | In Azure, unlink the schedule from the old job | Run it in the **Test pane** with `ApplyTo` empty, and compare its numbers |
| 4 | Choose **Turn on** in the app | Publish it |

`Deploy.ps1` never overwrites a runbook, so it can't do the update for you. `ROLLBACK.md` says how to retire the old job.
