# Development

You need Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and PowerShell 7.4 or later.

```powershell
dotnet run --project src -c Release
```

## Run the checks

```powershell
.\tests\Run-Checks.ps1
```

This builds everything and runs every check in about two minutes. Nothing signs in and no tenant is contacted: the checks answer the app's requests with made-up data. GitHub runs the same command on every pull request.

| Part | What it covers |
| --- | --- |
| Desktop | Drives the real window. Checks what the app sends to Graph, what it refuses and what it shows |
| Pages | Opens every page. Nothing is cut off, every control has a name for screen readers, and all text has enough contrast |
| Unexpected error | Makes the running app fail, and checks the message |
| PowerShell tabs | Opens real tabs with a stand-in for Microsoft's module: questions, access, renewal, stopping, and a script that goes on without the app |
| Close and reopen | Types into a real window beside the screen, closes it in the middle of a script and opens it again |
| PowerShell suites | Run the scripts the app saves, against a simulated Graph |

The desktop part writes the scripts that the PowerShell suites run, so it goes first. To run parts by hand:

```powershell
dotnet build tests -c Release
cd tests/bin/Release/net10.0-windows
./Checks.exe                              # desktop
./Checks.exe --fits                       # pages
./Checks.exe --problem                    # unexpected error
./Checks.exe --tabs                       # PowerShell tabs
./Checks.exe --reopen                     # close and reopen
./Checks.exe --helpdesk                   # only the help desk: its pages, the search and the setup for both teams
./Checks.exe --panel                      # only the PowerShell panel and the waiting card, also with --render or --fits
./Checks.exe --render --only=overview     # pictures of pages whose name starts with this
```

`--render` writes PNG files next to `Checks.exe`. Look at them when you change a page. Add `--scale=2` for the sharper ones in [images](images). Use separate copies of the folder to run two of these at the same time.

What the checks can't show is how a real tenant behaves. Anything that changes a tenant also needs a test on one, or a Preview tag that says why not.

## Add a task

1. Is it hard to do, or missing, in the Entra admin center? If not, link to Entra instead.
2. Describe its steps with `GuidePlan` and `GuideScreen`. Ask one question on each.
3. Set `Need` to the permissions it reads and writes with. The app then explains what's missing.
4. Follow preview, confirm, read again, write, report. Use `Confirm` for changes to many people or the tenant.
5. Run it with `Busy`, so the card with **Stop** shows when it takes a while. Report progress with `Count`, or by setting `Status.Text`.
6. If it makes sense as a script, add a `*.ps1.template` and an entry in `ScriptExport.cs`. Never put text from a customer, a file or a token into the script's code.
7. Add checks: what is sent, what is refused, what happens when the tenant changes in between, and when an answer is lost.
8. Update the guide for that page and the [permissions table](permissions.md).

## Texts

Use plain words and short sentences. Name the thing on the button. Say what will happen, and what won't. For administrators, grey out what isn't available and say why, instead of hiding it. The help desk doesn't see what it can't use.

## Dependencies

Keep them few. A new library needs a reason, a license that fits, and a line in [THIRD-PARTY-NOTICES.md](../THIRD-PARTY-NOTICES.md). Warnings are treated as errors.

## Made-up data only

Checks, samples and pictures use domains such as `example.org` and `contoso.com`, and simple GUIDs. Before you open a pull request:

```powershell
.\.github\scripts\Test-PublicContent.ps1 -Path .
```
