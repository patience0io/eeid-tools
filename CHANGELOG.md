# Changelog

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
