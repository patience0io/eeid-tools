# Architecture

One Windows desktop app (.NET 10, WPF) that talks to Microsoft Graph with the signed-in person's own access. There is no server, database or background service. A PowerShell tab can outlive the window, if you choose so. Both [Windows packages](installation.md) include the desktop runtime, Microsoft's sign-in library MSAL.NET and its dependency. See [third-party notices](../THIRD-PARTY-NOTICES.md).

## The idea

- **One menu of areas,** the same before and after you connect: Overview, Users, Groups, Apps, Sign-in, Branding and Configuration. The help desk has the first four.
- **Hidden for the help desk, marked for administrators.** The help desk doesn't see what it can't use. Administrators see it, with a mark that says what is missing.
- **One question at a time.** Every larger task is a guide with a visible list of steps. Nothing is written until a final review.
- **One way to change things:** preview, confirm, read again, write, report.
- **A script for the same job.** Tasks that change many things can also be saved as PowerShell.
- **Don't repeat Entra.** A feature is here because it is hard to do, or missing, in the admin center.

## Where things are

| Part | Files in `src` |
| --- | --- |
| Window and pages | `MainWindow.xaml`, and one `MainWindow.*.cs` for each area |
| Guides | `MainWindow.Guide.cs` draws the steps. `GuidePlan` and `GuideScreen` describe them |
| One person or one group | `MainWindow.OnePerson.cs` creates a customer, `MainWindow.People.cs` finds and changes one, `MainWindow.GroupGuides.cs` does groups and members |
| Customer emails | `MainWindow.Emails.cs` for the guide, `EmailDesign.cs` and `Mail/Customer.html` for what it says and looks like, `EmailPreview.cs` draws it, `EmailStore.cs` keeps templates, `MailGroup.cs` reads the people of a group, `MailSend.cs` sends through Graph or SMTP |
| Role and help desk | `MainWindow.Role.cs` decides what shows. `HelpAccess.cs` has the tasks with their permissions and roles, and the messages. `MainWindow.HelpAccess.cs` has the request, the pasted reply and the setup for both teams. `MainWindow.TrySignIn.cs` is the one-page test |
| Search | `Search.cs` reads people and groups with its own token, and never opens a sign-in. `MainWindow.Search.cs` shows the results |
| Waiting | `MainWindow.Waiting.cs`: the card for everything that goes through `Busy`. It comes after half a second, or at once when the browser is needed |
| Missing access | `ToolNeeds` in `MainWindow.Permissions.cs` lists what each tool needs. `AccessPrompt.cs` shows it |
| Look | `Shared.xaml` for colors and buttons, `Sections.cs` for tags and sections that open and close. `CompactView.cs` makes the Minimal view: it shrinks the spacing of any page and turns notices into tooltips, so pages need no second layout |
| Microsoft Graph | `Graph.cs` for the session and all requests, `Graph.*.cs`, `GroupGraph.cs` and `SmartGraph.cs` for each area |
| What the tenant has | `Graph.Inventory.cs` reads it, `Inventory.cs` holds it |
| Files people bring | `Import.cs` reads CSVs. `CustomerFiles.cs` writes filled templates |
| Bulk work | `Runner.cs` sends changes in small waves and slows down when Graph asks |
| Smart groups | `Groups.cs` decides who belongs. `MfaFacts.cs` reads MFA methods. `SmartRule.ps1.template` does the same in PowerShell |
| MFA | `MfaScope.cs` answers whether an app needs MFA. `MfaSetup.cs` creates and switches policies |
| Backups of the setup | `Snapshot.cs` and `Setup.cs` read it, `Restore.cs` and `SetupPlan.cs` plan an import, `Graph.Snapshot.cs` sends it, `ImportReport.cs` lists what is left. The first four also run inside the saved scripts, so they must compile there |
| Backups of customers | `PeopleFile.cs` for the encrypted file and the plan, `Graph.People.cs` reads and writes |
| Recently deleted | `RecentlyDeleted.cs`, and `MainWindow.Deleted.cs` for the pages |
| Reset a tenant | `TenantReset.cs` decides what goes, what stays and in which order. `Graph.Reset.cs` reads and deletes, `MainWindow.Reset.cs` has the pages. There is no script for it, on purpose |
| One app in a file | `AppSnapshot.cs` reads the app and writes the report. `SnapshotView.cs` compares it |
| Theme assignments | `ThemeAssignment.cs`. Graph beta, not documented by Microsoft |
| Modern themes | `ModernExperience*.cs`, `BrandKit.cs`, `StyleArt.cs` and the photos in `Modern` |
| Saved scripts | `ScriptExport.cs` and `*.ps1.template` |
| PowerShell in the app | `MainWindow.Shells.cs` for the panel and its tabs, `TerminalView.cs` draws, `TerminalScreen.cs` turns output into lines, `ShellTab.cs` is the app's end of a tab, `ShellHost.cs` the helper that keeps it running, and `Tab.ps1.template` the first script in it |
| Jobs in Azure | `Automation/*.ps1` are the jobs. `SmartHandoff.cs`, `DisplayNames.cs` and `Deployment.cs` save the folder |
| Setting jobs up from the app | `MainWindow.AzureJobs.cs` for the guide and `MainWindow.AzureJobList.cs` for the list. `AzureSession.cs` and `AzureSignIn.ps1.template` sign in, `Azure.cs` sends requests, `AzureJob.cs` creates, tests and switches jobs, `Graph.Jobs.cs` looks after the job's app registration |
| Unexpected errors | `App.xaml.cs` |
| Name and access types | `Product.cs` |

## Connecting

`Graph.Connect` signs in through the browser and keeps the tokens in memory only. It then checks four things, and checks them again before a preview and before a change:

1. The token belongs to the tenant that was asked for.
2. The tenant is an external one (`tenantType` is `CIAM`).
3. Its ID matches.
4. It has one default domain, which is the domain people type to confirm. The Microsoft ending, such as `.onmicrosoft.com`, can be left out.

More permissions are asked for when a task needs them, always for the same account. The app compares what a task needs with what Entra reported in the tokens. It never calls a permission missing when it doesn't know. It also never sends anyone to the tenant-wide consent page to add one permission, because that page can remove others.

## Signing in to Azure

The registration for the external tenant can't be used for Azure. The app therefore starts a hidden PowerShell that signs in with Microsoft's Az.Accounts module and answers over a private pipe. It keeps nothing on disk and changes no settings of other PowerShell windows. Access tokens stay in memory, and the hidden PowerShell ends with the app.

## PowerShell tabs

```mermaid
flowchart LR
  App["App window"] <-->|"private pipe: keys, output, state"| Helper["Helper, one for each tab"]
  Helper <-->|"Windows pseudo console"| Shell["pwsh"]
  Shell -.->|"private pipe: asks for access"| Helper
```

- **A tab is its own process.** PowerShell runs under a small helper, which is this same app started without a window. A busy script can't freeze the app, and a closed app doesn't end the script.
- **Scripts run at the prompt.** The app hands a script to the helper and presses a key that keyboards don't have (F24). The tab then fetches the script, shows `Start-AppScript` with its name, runs it and returns to its prompt.
- **The app keeps the sign-in.** A tab asks for access when a script needs it, and gets an access token for its own tenant and account. The refresh token never leaves the app.
- **Scripts don't know the difference.** In a tab, `Connect-MgGraph` uses the access that is there. When the registration can't do what a setup script asks, Microsoft's own sign-in opens instead.
- **Setups sign in by themselves.** Their tabs never ask the app for access. A setup sends the new IDs back over a pipe of its own, and the app only accepts them from the PowerShell in that tab.
- **Found again.** Each helper leaves a file with its process number. A new app window connects to it and gets everything the tab showed.
- **Slow never blocks.** When output comes faster than the window can draw, it gets one picture of the screen instead.

## Reading

Each area of the tenant is read on its own. If one fails, that area says why and the rest still shows. A failed count is shown as a dash, never as zero.

## Writing

- **Preview** reads the current state and works out each change.
- **Confirm** names the tenant and the number of changes. Changes to many people or to the whole tenant need the domain typed.
- **Check again:** the plan is built a second time just before the first write, and each person is read once more. If anything differs, nothing is sent for it.
- **Bulk changes** start with two at a time and go up to eight. If Graph is busy, the app waits as long as Graph asks and slows down.
- **From 40 people on, requests travel 20 at a time** (`Bulk.cs`), just under Microsoft's limit of 20 changes a second. Each person still has their own steps and is read again right before the change. For large files, all users are read once if that is faster.
- **A run file** (`RunFile.cs`) records row numbers, object IDs and results as they happen, so the same file can go on after a stop.
- **Preferences** (`MainWindow.Preferences.cs`) lists everything the app saves for next time. Something new that is saved needs a line in `Remembered`, so people can see and clear it.
- **Customer ID** (`AppIdentity.cs`) compares what one app gets with the decision for the tenant. The decision is saved with the wizard's answers. The app reads the NameID by itself only if the connection already has the permission.
- **New versions** (`NewVersion.cs`) come from GitHub's list of releases, at most once a day and only after the welcome was accepted. Only tags like `v1.3.0` count, and the app makes the link itself. The choice in Setup is in `versions.ini`, the choice in the app in `window.json`. Tests answer instead of GitHub.
- **The log** (`Log.cs`) must never hold a name, an address or a token. `Log.Plain` only lets fixed sentences of the app through, and `Log.Clean` takes names and values out of what Microsoft answers. A title with a name in it needs its own `log:` text in `Busy`. The desktop checks write everything they do into a log and then look for made-up people in it.
- **A lost answer is looked up.** If that doesn't help, it is "Unknown". A creation is never sent twice, and nothing unclear is reported as done.
- **There is no transaction.** What was changed before a stop stays changed, and the report says which.

## Choices worth knowing

- **"EEID Tools" stays the short name** in registrations, policies, script names and the data folder. The app recognizes its own objects by it.
- **External tenants have no dynamic groups,** so smart groups compare profiles with a rule. A blank value never removes anyone, and neither do MFA methods that can't be read. A large removal needs approval in the group's description, where group owners can see it.
- **Email code accounts** use an identity from `mail`. Microsoft doesn't document this. An account whose `creationType` is `LocalAccount` can get a password sign-in back. Others can't. This comes from tests in a real tenant on 27 and 28 December 2026, so Entra's answer always wins over what the app expected. How Entra marks people who registered themselves with a code is still open.
- **An email code and a password sign-in together** make Entra ask for the password. A code with a `userName` still gets a code. So the app never adds one next to the other, and Undo removes the email sign-in. Tested on 28 December 2026.
- **The reset email comes before the sign-in.** If it fails, the account hasn't changed. An address that is already there stays. One that was just added is removed again when Entra refuses the switch.
- **Reads can be behind.** A new account's reset email can return 404, and `identities` showed the old value for 3 to 6 seconds after a change. Read again before you call something wrong.
- **An old address stays reserved** in `proxyAddresses`. A signed-in administrator can free it through Graph beta. An app without a user still can't edit `proxyAddresses`, whatever permissions it had in the test. But deleting the account frees the address at once, also for an app. Account Portal does that, creates the new account and restores the old one with `autoReconcileProxyConflict`. Our script doesn't need to, because an administrator runs it. Tested in one real tenant on 28 December 2026.
- **Every new account gets `mail`.** Whether Entra fills it in from a password sign-in isn't confirmed, so the app always sends it. The made-up tenants in the tests don't fill it in either.
- **A restored account needs patience.** Graph can answer 404 right after a restore, even after a good read. Once, it accepted a change to `mail` but still didn't show it 28 seconds later. Seen on 28 December 2026.
- **Only a replaced account may lose an address when it is restored.** Its own sign-in is `<its object ID>@archived.invalid`, and the new account may use the real address by then. For everyone else a conflict stops the restore, as before.
- **MFA policies start in report-only mode.** Security defaults and a policy can't be on together, so the switch is done in one step that puts security defaults back if the policy doesn't turn on.
- **Previews are kept apart.** Anything that uses Graph beta can fail without affecting the rest.
