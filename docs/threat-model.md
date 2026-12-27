# Threat model

What this app protects, what it can't, and why. Report problems as [SECURITY.md](../SECURITY.md) describes.

## What it touches

| Asset | Where it is |
| --- | --- |
| Your access to the tenant | Tokens in the app's memory. Never written to disk by the app, and gone when you disconnect or close it. Your browser may stay signed in |
| Access in a PowerShell tab | An access token for one tenant, valid for about an hour, in the memory of that PowerShell. The app keeps the sign-in itself and hands out a new token only while it is open |
| Access to Azure, if you set up a job here | An access token in the app's memory and the sign-in in a hidden PowerShell. Both are gone when you close the app or choose another account |
| A job's private key | Made in memory and sent to Azure Automation, marked as not exportable. Never on disk, never shown, never sent to Entra |
| Customer data | In memory while you look at it. On disk only in files you save |
| Tenant settings | In memory, and in snapshots and scripts you save |
| Your mailbox, if you send customer emails | A token or password in the app's memory, until you close the app or leave the tenant. The token can send mail but not read it |
| Your choices | `%LOCALAPPDATA%\Patience0\eeid-tools`: saved profiles (names and IDs), wizard progress, window size, email templates, email setups (mailbox addresses, server names and IDs, never a password or sign-in), where a job runs in Azure (names and IDs), the scripts folder, and a list of open PowerShell tabs (process numbers only) |

Nothing is sent to Patience0. There is no telemetry, no update check and no crash upload.

## Who the app talks to

| Address | Why |
| --- | --- |
| `login.microsoftonline.com` and your tenant's `ciamlogin.com` address | Signing in, and the wizard's test sign-in |
| `graph.microsoft.com` | Everything the app reads and changes |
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
| **A harmful CSV or snapshot** | Data is never put into a script's code. A script checks the exact file it was made for. CSS from another tenant isn't restored | Only use files you trust. Snapshots aren't signed |
| **A harmful name in the tenant,** such as a user called `=cmd…` | Text that a spreadsheet could run is made harmless in reports and results. Such values are left blank in filled templates | |
| **A changed script** | The app only starts a script right after writing it, and you still confirm in PowerShell. It never starts one that you saved earlier without comparing it first | Scripts aren't signed. Sign them if your organization needs it, and protect the folder |
| **A command in a PowerShell tab** | Every tab shows its tenant's name and color, says so when the page above shows another tenant, and refuses scripts made for another one. Pasting several lines asks first | A tab can do what your role and the app registration allow, without the app's previews. Only run what you have read |
| **Another program reaches into a tab** | The app, the tab and its helper talk over private connections that only your Windows account can open, one at a time. Text that a script prints can't set the clipboard or press keys | Programs that run as you are trusted, as everywhere in Windows |
| **A script goes on after the app is closed** | Closing the app names what is running and asks. Without the app the access ends after about an hour | Choose **Stop** if you are leaving the computer |
| **Saved files leak** | Reports leave out names where they aren't needed. The app warns that a file is private | Store and delete them by your own rules |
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

Reports, filled templates, snapshots, conversion journals, setup folders and most saved scripts contain IDs, names or settings of your tenant. Details from the error message can too. Read them before you share anything.
