# Installing Tools for Entra External ID

Both Windows x64 packages include the same app and .NET 10 desktop runtime. The installer adds Windows shortcuts and maintenance options. Choose the portable ZIP if you manage the folder yourself.

Get signed builds from [Releases](https://github.com/patience0io/eeid-tools/releases). [Verify your download](releasing.md#verify-a-download) before running it. PowerShell tasks need [PowerShell 7.4 or later](powershell.md). Setup doesn't install PowerShell modules, sign in or make tenant changes.

## Choose where to install

| Choice | Location | Windows integration |
| --- | --- | --- |
| Current user (default) | `%LOCALAPPDATA%\Programs\Patience0\EeidTools\<version>` | Start menu, optional desktop icon and Installed Apps for you |
| All users | `%ProgramFiles%\Patience0\EeidTools\<version>` | Shared shortcuts and Installed Apps. Setup asks for elevation. |
| Portable | Extract the **entire** ZIP into a fresh folder you control. Run `EeidTools.exe` there. | No registration or shortcuts |

Run Setup normally and choose the scope. To switch scopes, uninstall the existing copy first. The installer checks the current account and the machine. When entering another administrator's credentials, check which account Windows is using.

## Update, repair or remove

Let PowerShell tasks finish and close all tabs and windows first. A PowerShell task can continue after the main window closes. On shared computers, check other sessions too.

- **Update** by running a newer Setup in the same scope. The Start shortcut follows the latest version. Keep the previous version to run its EXE directly if needed. A later upgrade retires the older copy. Setup blocks downgrades.
- **Repair** by running the same Setup again and choosing **Repair**. This restores the app files and shortcuts. Clear the retention option to remove a previously retained version.
- **Uninstall** through Windows Installed Apps or the same Setup. This removes managed versions, including the retained one.
- **Portable** users can extract a newer ZIP alongside the old one, test it and remove the old folder. Avoid extracting over another version.

Both editions use the same Windows profile for data. Connection profiles, scripts and other saved work under `%LOCALAPPDATA%\Patience0\eeid-tools` remain after removal. Protect this folder and back it up before upgrading. Running an earlier binary does not roll back saved data or tenant changes. Version 1.1.0 can't show wizard progress that 1.2.0 saved, but leaves it alone. Install a new build to update the bundled runtime.

## Preferences

**Preferences** at the bottom of the window shows what the app has saved for you, and lets you change or clear it. **Show tools for** switches between [Full administration and Help desk](connect.md#choose-what-you-see).

| Part | What you can do |
| --- | --- |
| Look | Choose the view and page size, and hide tools that the connected app registration can't use. **Reset look** also puts sections, tab colors and the PowerShell panel back |
| New versions | Turn the [daily check](#hear-about-new-versions) on or off |
| Remembered for next time | Clear connection profiles, wizard progress, email templates, email setups, email sender and colors, or where Azure jobs run |

- Each line says what is saved, and the app asks before it clears something you'd have to enter again. **Clear all** does everything at once, except your choice about new versions.
- To clear only one profile or template, remove it where you use it, such as in **Connect tenant**.
- Something that an open guide uses can be cleared after you close the guide.
- Scripts, backups, logs and password files for new users are not cleared. **Open app folder** shows them. Nothing changes in Entra or Azure, and jobs keep running.

## Hear about new versions

Once a day, the app asks GitHub whether a newer version is out. If so, **Update available** shows at the bottom right. Select it to see what's new and open the download page. A version that fixes a security problem says so. The app never downloads or installs anything by itself.

- **In Setup,** clear **Let me know when a newer version is available**.
- **In the app,** clear the same box under **Preferences**, or select the version at the bottom right. **Check now** always works, also when the box is clear. Running Setup again with the box ticked doesn't turn on what you turned off here.
- **When it's off,** the app asks about once a month whether you want to check. Nothing is sent unless you do.
- **For an organization,** set the environment variable `EEID_TOOLS_UPDATECHECK` to `Off`. The box is then grey, and nobody is asked once a month. **Check now** still works for someone who selects it.

Versions 1.0.0 and 1.1.0 can't do this. On GitHub, **Watch → Custom → Releases** sends an email for each version.

## Logs

**Files → Open log file** at the bottom of the window opens the log of this session. It shows each task and how long it took, every request to Microsoft with its answer, and what was behind an error. For a large run it also shows the speed, and when Microsoft asked the app to slow down.

- Each start of the app has its own file, in `%LOCALAPPDATA%\Patience0\eeid-tools\Logs`. **Files → Open app folder** takes you there. Logs are deleted after 30 days.
- A log has no names, email addresses, file contents or sign-ins. It does have tenant and object IDs, so read it before you share it, and don't post it in public.
- Nothing is sent anywhere. Scripts in a PowerShell tab show their own output, and the log only says when they started and ended.

## Silent setup

From an unelevated PowerShell session, install for the current user. Use `/ALLUSERS` in an elevated deployment instead for a shared installation.

```powershell
$p = Start-Process .\EeidTools-1.2.0-Setup.exe -Wait -PassThru -ArgumentList '/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG'
if ($p.ExitCode) { throw "Setup exited with $($p.ExitCode)" }
```

A silent rerun repairs the same version. Use `/TASKS="retain,desktopicon,updates"` to request all optional tasks or `/TASKS=""` to omit them. `updates` is on by default. Use `/MERGETASKS="!updates"` to leave out only that one. For silent removal use the registered uninstaller with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`.

## Build and test locally

On Windows x64 with PowerShell 7.4+, Git and the .NET 10 SDK, run from the project root.

```powershell
pwsh -NoProfile -File .\installer\Build.ps1 -TestInstall
```

The script prints a new folder under `out` with **unsigned development builds** and `SHA256SUMS.txt`. It retrieves the runtime packs through NuGet. The first build downloads Inno Setup 6.7.4, verifies its SHA-256 and Windows signature and extracts it under `out\compiler`. To use an existing download, run `./installer/Get-Compiler.ps1 -Installer <path-to-innosetup-6.7.4.exe>` first. Normal source builds need no Inno compiler.

Every build extracts and checks the ZIP. `-TestInstall` also builds a temporary installer without elevation, registration, shortcuts or automatic launch. It runs the real payload in a test folder, compares files, checks repair and uses small upgrade fixtures to test version changes and uninstall. Only [the release workflow](releasing.md) signs packages.
