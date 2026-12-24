# Installing Tools for Entra External ID

Both Windows x64 packages include the same app and .NET 10 desktop runtime. The installer adds Windows shortcuts and maintenance options. Choose the portable ZIP if you manage the folder yourself.

Get signed builds from [Releases](https://github.com/patience0io/eeid-tools/releases) when available. [Verify your download](releasing.md#verify-a-download) before running it. PowerShell tasks need [PowerShell 7.4 or later](powershell.md). Setup doesn't install PowerShell modules, sign in or make tenant changes.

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

Both editions use the same Windows profile for data. Connection profiles, scripts and other saved work under `%LOCALAPPDATA%\Patience0\eeid-tools` remain after removal. Protect this folder and back it up before upgrading. Running an earlier binary does not roll back saved data or tenant changes. Install a new build to update the bundled runtime.

## Silent setup

From an unelevated PowerShell session, install for the current user. Use `/ALLUSERS` in an elevated deployment instead for a shared installation.

```powershell
$p = Start-Process .\EeidTools-1.0.0-Setup.exe -Wait -PassThru -ArgumentList '/CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /LOG'
if ($p.ExitCode) { throw "Setup exited with $($p.ExitCode)" }
```

A silent rerun repairs the same version. Use `/TASKS="retain,desktopicon"` to request both optional tasks or `/TASKS=""` to omit both. For silent removal use the registered uninstaller with `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`.

## Build and test locally

On Windows x64 with PowerShell 7.4+, Git and the .NET 10 SDK, run from the project root.

```powershell
pwsh -NoProfile -File .\installer\Build.ps1 -TestInstall
```

The script prints a new folder under `out` with **unsigned development builds** and `SHA256SUMS.txt`. It retrieves the runtime packs through NuGet. The first build downloads Inno Setup 6.7.4, verifies its SHA-256 and Windows signature and extracts it under `out\compiler`. To use an existing download, run `./installer/Get-Compiler.ps1 -Installer <path-to-innosetup-6.7.4.exe>` first. Normal source builds need no Inno compiler.

Every build extracts and checks the ZIP. `-TestInstall` also builds a temporary installer without elevation, registration, shortcuts or automatic launch. It runs the real payload in a test folder, compares files, checks repair and uses small upgrade fixtures to test version changes and uninstall. Only [the release workflow](releasing.md) signs packages.
