# Changelog

## [1.2.0] - 2026-12-29

Back up a whole tenant and bring its setup to another one, work with up to 100,000 people at a time, decide how your apps recognize a customer, and give the help desk its own view.

### Backup and restore

- **Backup & restore** replaces Snapshots & recovery. One guide exports, imports, compares, and brings back what was deleted. See [Backup and restore](docs/configuration.md).
- **Back up the whole setup.** The file now also holds apps with their full settings, claims and NameID, groups, custom attributes, identity providers, custom extensions, themes, and MFA and sign-in policies. It says which parts couldn't be read, and never holds secrets.
- **Undo changes.** User flows, apps and the other parts can be put back in one go, also when a flow or app is gone. Today's settings are saved first, every time.
- **Set up another tenant the same way.** Bring everything, some parts or one app from dev to production, or back. The app asks once for what differs, such as web addresses and client IDs, and can remember the answers. New MFA policies start in report-only.
- **Bring back what was deleted.** Restore people, groups and apps from the last 30 days, also from the Users, Groups and Apps pages. An app returns with its client ID and secrets.
- **Back up customers** in a separate file that is always encrypted. Put them back, or bring them to another tenant, with their attributes, way to sign in, groups and app roles. Try one person first, and undo it with the journal. Passwords and MFA methods can't be exported.
- **Reset a dev or test tenant** to how a new one looks: everything, only the setup or only the customers. The guide saves a backup first and shows every item. Administrators, this app's own access and Microsoft's apps always stay. See [Reset a tenant](docs/configuration.md#reset-a-tenant).
- **Apps go back into their user flow and theme.** Every link is checked after an import and made again if Entra dropped it. Test apps are in the backup too, and come back in the same tenant.
- **Extra settings stay** unless you tick them. Whole apps, flows, groups and people are never deleted by importing a setup.
- **If a change is refused, the rest continues.** The last page lists what is left, with old and new client IDs, and can be saved.
- **PowerShell** exports and imports the same setup, and can use saved answers.

### Customers and sign-in

- **Decide how your apps know who someone is.** The New tenant wizard compares the email address, an ID of your own and the object ID, and says what each one means when someone changes their address or needs a new account. The Apps page shows the decision on each app, and can check the app’s NameID or claim. See [Customer ID](docs/new-tenant-wizard.md#2-customer-id).
- **Large files.** Create, update, convert, import or block 10,000 to 100,000 people at a time, as fast as Microsoft allows. The app does the first 20, shows the time left, and goes on after a stop with the same file. One person who can't be changed no longer holds up the others. See [Large files](docs/users.md#large-files).
- **Switch between a password and an email code with the same ID.** The check shows who keeps the account and who needs a new one. Those who keep it are converted in the app, and you can undo it. It also names people with both sign-ins, because Entra asks them for a password. See [Convert users](docs/convert-users.md).
- **New email code customers can switch to a password later.** This is on by default in Create users.
- **Replaced accounts have a name.** Find users and the conversion check mark an account that was set aside when someone got another one, and Find users says where to find the other one. **Recently deleted** warns when a conversion may still be under way.
- **New password customers have a contact email.** Create users, the script and restoring customers from a backup now also fill in `mail`.
- **Conversions fill in a missing contact email.** Someone who keeps their account and has no contact email gets the address they sign in with. This needs User.ReadUpdate.All, and the app asks only when someone needs it. See [Convert users](docs/convert-users.md).
- **See every claim with one command.** Test user sign-in now fills in the setup of SSO Test App for your tenant and user flow, on your PC or on the web. It covers OIDC and SAML, and replaces the separate script, the certificate step and the profile import. See [Every claim](docs/apps.md#every-claim).
- **How long it took.** After a large run, the result shows the time, the speed and whether Microsoft asked the app to slow down.
- **PowerShell** creates and updates people 20 at a time.

### Help desk

- **Choose what you see.** The app asks once if you use it for full administration or for the help desk. The help desk gets a shorter menu, and its own Overview with counts and common tasks. Tools it can't use are hidden instead of dimmed. Change it any time in Preferences. See [The help desk](docs/connect.md#the-help-desk).
- **One search** on Overview, for everyone. Find people, groups, apps and user flows, and go straight to what you want to do with them. Press Ctrl+K.
- **A one-page sign-in test** for the help desk: choose an app and open it in a private window.
- **Turn one person's sign-in on or off** as the help desk, if an administrator allows it.
- **Ask your administrator.** The app writes the message, with a reason for each permission, and a script to attach. When the reply comes, paste it to connect.
- **Set up both teams at once.** One run makes a registration and a group of people for administrators and for the help desk. **Configuration → Set up help desk access** adds the help desk later. See [Set up both teams](docs/connect.md#set-up-both-teams).

### The app

- **Hear about new versions.** The app asks GitHub once a day and shows **Update available** at the bottom right. It never downloads or installs anything. You can turn it off in Setup or in the app. See [Hear about new versions](docs/installation.md#hear-about-new-versions).
- **PowerShell stays in the window.** The setup of the registration, the app for sending email, test apps and SSO Test App now run in a tab at the bottom instead of a separate window, while their guide stays open. After you save a script, **Open in PowerShell** puts it at the prompt. See [PowerShell](docs/powershell.md#in-the-app).
- **Preferences** at the bottom of the window shows what the app has saved on your computer, and lets you change or clear it. See [Preferences](docs/installation.md#preferences).
- **One name for one task.** Update profiles is now called Update users everywhere.
- **A log for each session.** **Files** at the bottom of the window opens the log, your scripts and the app’s folder. The log stays on your computer and has no names, addresses or sign-ins. See [Logs](docs/installation.md#logs).

### When you upgrade

- **The app asks what you use it for.** The likely answer is already chosen. If you use a help desk registration, the app now shows only the help desk's tools and opens Overview first.
- **New permissions,** only when you use these tasks. Existing registrations keep working. See [Permissions](docs/permissions.md).
- **Snapshots from 1.0 and 1.1 still open.** Their apps can only be compared, because these files don't hold the full settings.
- **Set up SSO Test App again** if you used it with 1.1. It now needs `https`, and the old test apps use `http://localhost:3000`. See [Every claim](docs/apps.md#every-claim).
- **Your saved profiles, templates and wizard progress stay.** The wizard has one more step, Customer ID. If you were past it, the wizard opens there once. Your other answers are kept.

## [1.1.0] - 2026-12-26

- **Themes on every app.** An app's page shows its theme and lets you change it. A theme's page lists the apps that use it. After you create a theme, you can assign it right away. This uses a Microsoft preview, and links to Entra when it isn't available.
- **Turn an app off.** **Turn off sign-in** in an app's menu stops new sign-ins for everyone, and keeps its settings. Apps that are off, or deactivated, say so at the top.
- **Email your customers.** Create your own email in your colors and with your logo, or start from an example such as a welcome or planned maintenance. Send it to a list of people or everyone in a group. Emails about signing in have the right steps for each kind of account. Save what you write as a template. Copy it, open it in your mail app, or send it from a Microsoft 365 mailbox or another mail server, also as another address. See [Customer emails](docs/customer-emails.md).
- **One way to test: Test user sign-in.** Apps and user flows show the same choices, including only the sign-in pages, which needs nothing to install. The test and its setup ask one thing per page, with the steps at the top, and skip what is already known. Test apps have clearer names, and apps with the old names still work. See [Test a sign-in](docs/sign-in.md#test-a-sign-in).
- **Save email setups.** Name a mailbox or mail server and pick it next time. Passwords and sign-ins are never saved.
- **Usernames follow your tenant.** If your tenant doesn't allow usernames, the forms leave them out, and a CSV with usernames stops with a way to fix it. **Turn on usernames** does it from the app.
- **Set up Azure jobs from the app.** For smart groups and unknown display names, choose **Set it up here**: sign in to Azure, pick where it runs, approve the job's access, run a test and turn it on. Later you can pause it, change it or renew its certificate. See [Tenant automation](docs/tenant-automation.md#set-it-up-from-the-app).
- **Smart groups by MFA method.** Group people who have no MFA set up, have a passkey or use an authenticator app, or add that to any rule. Anyone who can't be read is left as they are. See [Groups by MFA method](docs/groups.md#groups-by-mfa-method).
- **Shorter confirmations.** Type `contoso` instead of `contoso.onmicrosoft.com`, in the app and in every script.
- **Minimal view.** A choice at the bottom of the window fits much more on a page: tighter spacing, smaller cards, and notices behind a **?**.
- **New menus** for **More** and **…**, with icons.
- **Export one app** as a report to read or print and a snapshot to compare later. It never holds secret values or people's names.
- **Snapshots know more about apps:** assigned groups, themes, sign-in methods and permission names. Settings that only one file has are named instead of shown as changes. Files from 1.0.0 still work.
- **Create users** explains when to create, invite or let people register, shows which user flows your customers can use, and ends with an email you can send them.
- **Fixed:** the waiting card no longer shakes in the Minimal view.
- **Fixed:** Azure jobs now write each change to the output that Azure keeps. Before, the list of changes could be missing from a job's history. Jobs from 1.0.0 keep running, but need a new version for this. See [Replace a job from 1.0.0](docs/tenant-automation.md#replace-a-job-from-100).

## [1.0.0] - 2026-12-24

- Choose a Windows x64 installer or a portable ZIP. Both include the .NET 10 desktop runtime.
- Install for yourself or all users. Repair the current version, keep the previous version during an upgrade or uninstall without removing tenant profiles and saved work.
- Verify both downloads with SHA-256 checksums and GitHub build attestations.

## [0.9.0] - 2026-12-24

The first public preview.

### What's in it

- **New tenant wizard**, from the first decisions to a test customer signing in.
- **Users:** create and update one person or a whole CSV, inspect and change one person, turn sign-in on or off, and pull reports.
- **Convert users** between passwords and email codes, with the risks explained first. A change to passwords can be finished later or undone.
- **Groups:** create one group or several, add or remove one person or a list, and build smart groups that run once or on a schedule in Azure.
- **Apps:** access, user flow, MFA, permissions and expiring secrets on one page, with filters.
- **Sign-in:** user flows from a template, test sign-ins, and a guided MFA setup that starts in report-only mode.
- **Branding:** modern themes in seven styles or your own brand, and a guide for a custom domain.
- **Snapshots and recovery:** save settings, compare them and put them back.
- **Tenant automation:** name customers who are called "unknown", now or on a schedule.
- **Companion projects:** passkeys and profile editing with Account Portal, and sign-in tests with SSO Test App.
- **Access at a glance:** tools show when your app registration lacks a permission, and you can hide the ones you can't use.
- **Clear waiting:** a card in the middle of the window shows what is going on, how far it is and how to stop it.
- **PowerShell** for most tasks, and PowerShell tabs in the app that are already signed in: one for each tenant, and still running after you close the app.
