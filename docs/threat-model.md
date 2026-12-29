# Threat model

What this app protects, what it can't, and why. Report problems as [SECURITY.md](../SECURITY.md) describes.

## What it touches

| Asset | Where it is |
| --- | --- |
| Your access to the tenant | Tokens in the app's memory. Never written to disk by the app, and gone when you disconnect or close it. Your browser may stay signed in |
| Access in a PowerShell tab | An access token for one tenant, valid for about an hour, in the memory of that PowerShell. The app keeps the sign-in itself and hands out a new token only while it is open |
| Access to Azure, if you set up a job here | An access token in the app's memory and the sign-in in a hidden PowerShell. Both are gone when you close the app or choose another account |
| A job's private key | Made in memory and sent to Azure Automation, marked as not exportable. Never on disk, never shown, never sent to Entra |
| Customer data | In memory while you look at it. On disk only in files you save. A backup of customers is always encrypted with your passphrase, and can't be opened without it |
| Tenant settings | In memory, and in backups and scripts you save. Backups hold no secrets. A secret you enter for an import stays in memory until it is done |
| Your mailbox, if you send customer emails | A token or password in the app's memory, until you close the app or leave the tenant. The token can send mail but not read it |
| Your choices | `%LOCALAPPDATA%\Patience0\eeid-tools`: saved profiles (names and IDs), wizard progress, window size, email templates, email setups (mailbox addresses, server names and IDs, never a password or sign-in), where a job runs in Azure (names and IDs), the scripts folder, and a list of open PowerShell tabs (process numbers only). [Preferences](installation.md#preferences) shows and clears most of it |
| A large run | A run file under `%LOCALAPPDATA%\Patience0\eeid-tools`, in a folder called `Runs`: row numbers, object IDs and results. No names, addresses or values. Deleted after 30 days |
| The log | One text file for each start of the app, in a folder called `Logs` in the same place: pages, tasks, where requests went, answers, errors and times. It holds IDs from your tenant, and no names, addresses, file contents or tokens. Deleted after 30 days |

Nothing is sent to Patience0. There is no telemetry and no crash upload. Once a day the app asks GitHub whether a newer version is out. That request holds no ID, no tenant data and not even the version you have. GitHub sees your internet address and the name of the app. You can [turn it off](installation.md#hear-about-new-versions). The app never downloads or installs a version.

## Who the app talks to

| Address | Why |
| --- | --- |
| `login.microsoftonline.com` and your tenant's `ciamlogin.com` address | Signing in, and the wizard's test sign-in |
| `graph.microsoft.com` | Everything the app reads and changes |
| `api.github.com` | Once a day, or when you select **Check now**: the list of released versions. Not when you or your organization turned it off |
| `management.azure.com` | Only when you set up or manage a job in Azure |
| `www.powershellgallery.com` | Only when you let the app install Microsoft's Az.Accounts module |
| The custom domain you enter | **Check domain** reads its public sign-in settings |
| The mail server you enter | Only when you send customer emails or a test that way |
| `http://localhost` | Your browser returns the sign-in or consent result here. Only open while it waits |

A Microsoft 365 mailbox uses the first two addresses. Links to Entra, Microsoft Learn, GitHub and your own apps open in your browser. Redirects from Graph are not followed.

## What could go wrong

| Risk | What the app does | What is left to you |
| --- | --- | --- |
| **Changing the wrong tenant** | Shows the name and ID in every header and confirmation. Checks them before a preview and before a change. Large changes need the domain typed. Saved scripts are bound to their tenant | Read the name before you type |
| **Changing the wrong people** | Shows each person first, and stops when something changed since. Leaves out administrators where a task is meant for customers | Check the list |
| **An email to the wrong people, or twice** | Names the sender, subject and number of people first, and offers a test. Each person gets their own email. One that may have arrived is never sent again | Check the list. An email can't be taken back |
| **Half-finished changes** | Stops at an unclear answer and reports each result. An unexpected error says whether a change was just sent | Look at the unclear ones in Entra |
| **Too many permissions** | Asks by task and names each permission. The widest ones are never selected for you | Leave out what you don't need, and review consent |
| **Someone else uses the registration** | The setup turns on required assignment and creates no secret | Choose who is assigned, and protect the owners |
| **A harmful CSV or backup** | Data is never put into a script's code. A script checks the exact file it was made for. An import shows every change first, never turns an MFA policy on, and leaves out CSS from another tenant | Only use files you trust, and read the addresses in the preview. Setup backups aren't signed |
| **A stolen backup of customers** | AES-256 encryption, with a slow key from a passphrase of at least 12 characters. The app never saves the passphrase | Choose a long one, keep it apart from the file, and delete files you no longer need |
| **Resetting the wrong tenant** | Lists every item first, saves the setup, and needs the full domain typed. Reads the tenant again before the first deletion, and goes back if something is new. Never deletes administrators, its own registration or Microsoft's apps | Only use it on dev and test tenants. Flows, themes, branding and policies only come back from the backup |
| **An import into the wrong place** | Names both tenants, warns that people in a test tenant are real, saves today's settings first, and imports one person before the others | Check the undo file, and try it on a test tenant |
| **A harmful name in the tenant,** such as a user called `=cmd…` | Text that a spreadsheet could run is made harmless in reports and results. Such values are left blank in filled templates | |
| **A changed script** | The app only starts a script right after writing it, and you still confirm in PowerShell. It never starts one that you saved earlier without comparing it first | Scripts aren't signed. Sign them if your organization needs it, and protect the folder |
| **A command in a PowerShell tab** | Every tab shows its tenant's name and color, says so when the page above shows another tenant, and refuses scripts made for another one. Pasting several lines asks first | A tab can do what your role and the app registration allow, without the app's previews. Only run what you have read |
| **Another program reaches into a tab** | The app, the tab and its helper talk over private connections that only your Windows account can open, one at a time. Text that a script prints can't set the clipboard or press keys | Programs that run as you are trusted, as everywhere in Windows |
| **A script goes on after the app is closed** | Closing the app names what is running and asks. Without the app the access ends after about an hour | Choose **Stop** if you are leaving the computer |
| **Saved files leak** | Reports leave out names where they aren't needed. The app warns that a file is private | Store and delete them by your own rules |
| **A log is shared** | Only fixed sentences of the app are written. Search terms and what was sent are left out. Names, addresses and quoted values are taken out of what Microsoft answers | It holds tenant and object IDs. Read it before you share it, and don't post it in public |
| **Passwords** | New accounts get a random password that is thrown away. The app never shows, saves or exports it | Test **Forgot password** first |
| **An Azure job goes wrong** | Starts as a draft that only counts. Changes nothing until you turn it on. Stops at a limit you set, and never deletes accounts | Anyone who can edit the Automation account can use the job's access. Limit who that is |
| **Setting up Azure in the wrong place** | Names both tenants on every page. Never offers the external tenant, and never changes a job it didn't make | Read both names before you confirm |
| **Locking people out with MFA** | Checks each app's sign-in method, leaves out emergency accounts and starts in report-only mode | Test, and keep two emergency accounts |

## Things it doesn't protect against

- Someone who controls your Windows account or computer. They can read the app's memory and files.
- An administrator who means harm. The app can do what their role allows, and nothing more.
- Changes to Microsoft previews or beta addresses that the app depends on. See the [list](../README.md#what-is-and-isnt-tested).
- A copy of the app from somewhere else. Development builds aren't signed.

## Data you should treat as private

Reports, filled templates, backups, saved answers, journals, setup folders and most saved scripts contain IDs, names or settings of your tenant. Details from the error message can too. Read them before you share anything.
