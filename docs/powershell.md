# PowerShell

There are two ways to use it: in the app, where you are already signed in, or in your own PowerShell window with a saved script. The second works on any computer, without this app.

## Before you start

Both need [PowerShell 7.4 or later](https://learn.microsoft.com/en-us/powershell/scripting/install/installing-powershell-on-windows) and one module:

```powershell
Install-Module -Name Microsoft.Graph.Authentication -Scope CurrentUser
```

## In the app

Choose **PowerShell** at the bottom of the window, or press <kbd>Ctrl</kbd>+<kbd>`</kbd>.

![PowerShell at the bottom of the window with a tab each for Dev, QA and Production. In Production, a conversion waits for confirmation.](images/powershell.png)

- **One tab for each tenant.** With **+** you open a tab for any saved profile, such as dev, QA and production. Each tab has its own sign-in and its own color, and stays in its tenant. The pages above can show another one. The tab then says **Not the tenant above**.
- **Already signed in.** A tab uses the sign-in of the app, so commands and saved scripts need no IDs and no second sign-in: `./EEID-Provision.ps1 -Csv ./customers.csv`. It can do what your admin role and the app registration's permissions allow, and it changes the real tenant.
- **Conversions run here,** in the tab that is already open for that tenant. While that one is busy, the script gets another tab. Afterwards you see the result and have the prompt back. A command you had only started typing is cleared.
- **Other scripts, too.** Scripts for user flows and test apps run the same way. If your registration doesn't have the permissions they need, Microsoft's sign-in opens from the tab.
- **Setups have their own tab.** The registration, the app for sending email and [SSO Test App](apps.md#every-claim) sign in by themselves, because they need more than this app. Their tabs are named **Setup**, **Email setup** and **SSO Test App**, and never use the app's sign-in. The guide above stays open while you answer below.
- **Saved a script?** Choose **Open in PowerShell** at the bottom of the window. The command waits at the prompt until you press <kbd>Enter</kbd>.
- **The rest of the app stays usable.** Hide the panel with **Hide** and it still shows whether a script is running, waiting for you, finished or failed. Only a second change to someone who is being converted has to wait.

| To | Do this |
| --- | --- |
| Copy | Select with the mouse, then <kbd>Ctrl</kbd>+<kbd>C</kbd> |
| Paste | <kbd>Ctrl</kbd>+<kbd>V</kbd>. Several lines ask first, because PowerShell runs each one right away |
| Stop a script | **Stop**, or <kbd>Ctrl</kbd>+<kbd>C</kbd> with nothing selected |
| Leave the terminal with the keyboard | <kbd>F6</kbd> |
| Close a tab | **×**, or type `exit` |

### Closing the app while a script runs

The app names the scripts that are still running and asks what to do:

- **Keep running and close.** The scripts go on. Open the app again to see their result, or to answer a question. Choose **Sign in** on the tab, because the new window isn't connected yet.
- **Stop and close.** The scripts are asked to stop, and then ended. The journal of a conversion shows how far it got.

Without the app nobody renews the sign-in, so a script loses its access after about an hour. A script that waits for you for a whole day is ended. Scripts also end when you sign out of Windows or restart.

## In your own window

- Start a fresh window with `pwsh -NoProfile` for each task. The scripts refuse to use a sign-in that is already open.
- Have the **tenant ID** and the **client ID** of [this app's registration](connect.md) at hand. You sign in with your own account, in a window that Windows opens.
- If that window says **AADSTS50011**, the registration was made before the Windows sign-in address was part of the setup. [Run the PowerShell setup again](connect.md) to add it, or add it by hand.
- Read the script. The first lines say what it does and how to run it.

## How the scripts behave

Most scripts use the same switches. A few short ones have no `-ValidateOnly`.

| Switch | What happens |
| --- | --- |
| none | Signs in, reads the tenant and shows a preview. Nothing changes |
| `-ValidateOnly` | Checks the script and your file. Doesn't sign in |
| `-Apply` | Shows a new preview, asks you to type the tenant's domain (`contoso` is enough for `contoso.onmicrosoft.com`), reads everything again and makes the changes |

- A script saved while you are connected only works for that tenant.
- Permission to write is requested only with `-Apply`.
- If a result is unclear, the script stops. Check that item in Entra before you run it again. Creating and updating people works 20 at a time. These scripts look for a lost change themselves, list people that Entra refused, and go on with the rest.
- Scripts never contain passwords, tokens or the rows of your CSV. They can contain tenant, group, app and user IDs, group names and rules, so keep them private.

## The scripts

| Script | From | Extra input |
| --- | --- | --- |
| `EEID-Register.ps1`, `EEID-Register-HelpDesk.ps1`, `EEID-Register-Teams.ps1` | Connect a tenant → Guided setup. The one for the help desk also under **Ask your administrator** | `-TenantId`. Add `-Guided` to be asked at the end |
| `EEID-Provision.ps1` | Users → Create users | `-Csv` |
| `EEID-Update.ps1` | Users → Update users | `-Csv` |
| `EEID-ToOtp.ps1`, `EEID-ToPassword.ps1` | Users → Convert users | `-Csv`, and `-Journal` with `-Apply`. The second also has [`-Finish` and `-Undo`](convert-users.md#run-the-script-yourself) |
| `EEID-FederationCheck.ps1` | Users → Convert users | `-Csv`. Only reads |
| `EEID-SignIn-On.ps1`, `EEID-SignIn-Off.ps1` | Users → Turn sign-in on or off | |
| `EEID-TenantUsers.ps1`, `EEID-AppSignIns.ps1` | Reports | `-ExportPath`. Only read |
| `EEID-UsernamePolicy.ps1` | Users → Username setup | |
| `EEID-CreateGroup.ps1` | Groups → Create groups | |
| `EEID-AddMembers.ps1`, `EEID-RemoveMembers.ps1` | Groups | `-Csv` |
| `EEID-SmartGroup.ps1`, `EEID-Reconcile.ps1` | Groups → Build a smart group, or its rule editor | `-Csv` when the rule is limited to a file |
| `EEID-ApplicationAccess.ps1` | Apps → Manage access | |
| `EEID-CreateFlow.ps1` | Sign-in → Flow templates | |
| `EEID-UserSignIn-Preview.ps1`, `EEID-CreateTestApp.ps1` | Test user sign-in, and the New tenant wizard | |
| `EEID-MailApp-….ps1` | Users → Email customers | `-TenantId` of your own organization |
| `EEID-ExportConfig.ps1` | Configuration → Backup & restore → Export | `-ExportPath` |
| `EEID-ImportConfig.ps1` | Configuration → Backup & restore → Import | `-Template`, and `-BackupPath`, `-AnswersPath` or `-RemoveExtras` |
| `EEID-TenantDetails.ps1` | Overview → More | Only reads |

The jobs for Azure Automation are different. They run without anyone signed in. See [Tenant automation](tenant-automation.md).

## Example: create users

```powershell
# Check the file. Nothing is contacted
./EEID-Provision.ps1 -Csv ./customers.csv -ValidateOnly

# Preview
$connection = @{ TenantId = '<tenant ID>'; ClientId = '<client ID>' }
./EEID-Provision.ps1 @connection -Csv ./customers.csv | Export-Csv ./preview.csv -NoTypeInformation -NoClobber

# Create them, after you have read the preview
./EEID-Provision.ps1 @connection -Csv ./customers.csv -Apply | Export-Csv ./results.csv -NoTypeInformation -NoClobber
```

The script knows the exact file it was made for. If you change the CSV, even only its line endings, save the script again. Add `-ReviewRecovery` to check that customers can use **Forgot password**. If the file has password accounts, the script also asks you to confirm that you tested it.

For profile updates, the output includes the old and new values of real people. Leave those out of a results file:

```powershell
./EEID-Update.ps1 @connection -Csv ./customers.csv -Apply |
    Select-Object TenantId, Record, UserId, Attribute, Status |
    Export-Csv ./results.csv -NoTypeInformation -NoClobber
```

## Example: back up and import

```powershell
# Save the setup
./EEID-ExportConfig.ps1 @connection -ExportPath ./backup.json

# Compare two backups, without signing in
./EEID-ImportConfig.ps1 -Template ./backup.json -CompareWith ./newer.json

# Preview putting branding back
./EEID-ImportConfig.ps1 @connection -Template ./backup.json -Areas branding

# Preview an import into another tenant, with answers that the app saved
./EEID-ImportConfig.ps1 @production -Template ./backup.json -AnswersPath ./answers.json
```

Add `-Apply` to make the changes, and `-BackupPath ./before.json` to save today's settings first. New secrets are asked for in the window. Links that the backup doesn't have stay, unless you add `-RemoveExtras`. Use a new file name each time: the scripts never overwrite a file. Customers can only be exported and imported in the app.

## Where scripts are saved

**Files → Open this tenant’s scripts folder** at the bottom of the window opens the folder for the connected tenant. Without a connection it opens the one for offline scripts.

```text
%LOCALAPPDATA%\Patience0\eeid-tools\<domain>\<tenant ID>\Scripts
%LOCALAPPDATA%\Patience0\eeid-tools\Unbound\Scripts
```

You can save anywhere else. The app only stops you from saving a script in another tenant's folder.
