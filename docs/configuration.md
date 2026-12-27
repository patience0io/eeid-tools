# Snapshots and recovery

A snapshot is one file with your tenant's settings. Microsoft's [Backup and Recovery](https://learn.microsoft.com/en-us/entra/backup/overview) doesn't cover external tenants, so this is a way to keep a copy, see what changed, and put settings back.

Open **Configuration → Snapshots & recovery**, or **Snapshots & recovery** on most pages.

![A comparison of two snapshots, with one line for each difference.](images/snapshots.png)

| Task | What it does | Needs a connection |
| --- | --- | --- |
| **Save a snapshot** | Reads the settings you pick into a file | Yes |
| **Compare** | Shows the differences between a snapshot and the tenant, or between two snapshots | Only to compare with a tenant |
| **Recover or copy settings** | Puts settings back, or copies them to another tenant | Yes |

To look around without a tenant, compare the two [samples](../samples), `snapshot.json` and `snapshot-changed.json`.

## What a snapshot holds

| Settings | Saved | Can be put back |
| --- | --- | --- |
| Company branding | Texts, colors, layout, images and CSS in every language | Texts, colors, layout, images and missing languages. Links for reset, privacy and terms, and custom CSS, only in the same tenant |
| User flows | Name, sign-in methods, sign-up questions, layout and linked apps | Name, sign-up setting and sign-up questions. A missing flow can be created if it has one built-in email method, without any apps |
| Email codes | Whether customers can use a code from their email, and for whom | The two on and off settings, not the groups |
| Apps | Addresses, assigned groups, theme, user flow, roles and permissions by name | No, compare only |

**Never saved:** customers, passwords, secrets, certificates, people's names, groups with their members, Conditional Access policies, and the design of modern themes. An app's snapshot does name its groups and theme.

The file does hold IDs, names and settings of your tenant. Keep it private, and only use snapshots you trust.

## Save

Save one before a change, and on a regular basis. If settings can't be read, no file is written. Details of an app that couldn't be read, such as its theme, are marked in the file, so a snapshot is never silently incomplete. **Save as PowerShell** gives you a script for the same job. It asks you to sign in each time, and leaves out apps.

## Compare

Differences are listed first. Select one and choose **View details** to see everything about it. Tick **Show settings that match** to see the rest. **Save comparison** writes the list to a file.

In the same tenant, flows are matched by their ID, even after a rename. Between tenants they are matched by name, so names have to be unique. Apps work the same way.

**One app:** a file from [Export this app](apps.md#export-one-app) is compared with only that app. In another tenant, the app is found by its name.

**Not compared** names app settings that only one side has, for example because a snapshot from version 1.0.0 didn't save them yet.

## Recover or copy

1. Choose the snapshot and the settings, and read the list. **What happens** says what each line would do. Some lines say that you have to do them by hand.
2. Choose **Recover settings** (the button shows how many). The next window offers to save the current settings first. You can recover from that file if you change your mind.
3. Type the tenant's domain to confirm. The app reads the tenant again and stops if something changed.
4. The changes are made one by one, and stop at the first problem. The **Result** column shows what was changed.
5. Choose **Check again**. Adding a missing sign-up question can need a second round for its place on the page.
6. Test sign-up, sign-in and password reset in a test app.

Good to know:

- Nothing is ever deleted. Extra flows, languages and settings stay, and a value that is empty in the snapshot isn't cleared.
- There is no automatic undo.
- If the tenant has no company branding yet, [set it up in Entra](branding.md) first.
- In another tenant, new flows start without apps. Recreate social and other identity providers, custom extensions and custom attributes there yourself.

## Permissions

| Settings | To read, besides Organization.Read.All | To put back |
| --- | --- | --- |
| Company branding | None | OrganizationalBranding.ReadWrite.All |
| User flows | EventListener.Read.All | EventListener.ReadWrite.All |
| Email codes | Policy.Read.AuthenticationMethod | Policy.ReadWrite.AuthenticationMethod |
| Apps | Application.Read.All. EventListener.Read.All, IdentityProvider.Read.All and OrganizationalBranding.Read.All add the user flow, methods and theme | |

Your account also needs an Entra role that can change these settings.
