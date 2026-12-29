# Tools for Entra External ID

*Manage customer accounts, check who can sign in and preview changes before you apply them.*

Tools for Entra External ID is a Windows app for administrators who run a Microsoft Entra External ID **external tenant**. You can update customer profiles in bulk from a CSV, keep groups in sync with custom attributes and back up your tenant and restore it, or copy its setup to another one.

You sign in with your admin account and the app connects directly to Microsoft Graph. For most tasks, you can review the changes and apply them in the app or save a PowerShell script to run later. [Get started on Windows](#get-started).

| See what needs attention | Preview a smart group change |
| --- | --- |
| ![Tenant overview with an expiring app credential warning, common tasks and inventory counts](docs/images/overview.png) | ![Smart group preview showing who would join or leave the group and why](docs/images/smart-group.png) |

<!-- Shared with the READMEs of the other two tools. Change all three together. -->
These are independent open-source projects by Patience0, not affiliated with, sponsored by, or endorsed by Microsoft.

## Three tools for Entra External ID

Microsoft Entra External ID signs customers in to your apps. Running it is harder: some everyday jobs are missing from the admin center, and customers get no page of their own. These three tools fill those gaps. Use one, or all of them.

![Administrators run the tenant with Tools for Entra External ID. Customers manage their account in Account Portal. Developers and support check sign-in with SSO Test App.](docs/images/eeid-tools-family.svg)

Get them here: [Tools for Entra External ID](https://github.com/patience0io/eeid-tools) ("Tools" below), [Account Portal](https://github.com/patience0io/eeid-tools-account-portal) and [SSO Test App](https://github.com/patience0io/eeid-tools-sso-test-app).

| What External ID lacks today | What helps |
| --- | --- |
| [Passkeys only work](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-sign-in-with-passkey) for customers who have a password | **Tools** moves customers from emailed codes to a password. **Account Portal** can let them ask for it. |
| [No page to add or remove passkeys](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-sign-in-with-passkey). Microsoft tells you to build one | **Account Portal** is that page. |
| No profile page for customers. Microsoft offers [a tutorial](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-web-app-node-edit-profile-prepare-app) | **Account Portal** has an optional one. You choose the fields, read-only or editable. |
| No page where customers change their username or sign-in email | **Account Portal** has an optional one, with MFA and a code to the new address. |
| No dynamic groups | **Tools** keeps groups in step with attributes, once or on a schedule. |
| Custom attribute values don't show on a user in the admin center | **Tools** shows and edits them, for one customer or many. |
| [Bulk create](https://learn.microsoft.com/en-us/entra/identity/users/users-bulk-add) is made for employee accounts | **Tools** creates and updates customers from a CSV, with custom attributes. |
| MFA is easy to get wrong. The [second factors that work](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-multifactor-authentication-customers) depend on how each customer signs in | **Tools** checks every app before you require MFA. **SSO Test App** shows if a sign-in used it. |
| [Backup and Recovery](https://learn.microsoft.com/en-us/entra/backup/overview) doesn't cover external tenants | **Tools** saves your settings, shows what changed and can put many of them back. |
| The built-in [user flow test](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-test-user-flows) doesn't support SAML apps | **SSO Test App** tests SAML and OIDC, and explains every claim. |

We last checked these in December 2026. Microsoft adds features often, so check its [feature list](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-supported-features-customers) too. The tools can't lift Microsoft's limits. For example, customers who sign in with Google still can't use passkeys. Moving customers to a password usually gives them a new account, so test it first.
<!-- End of the shared section. -->

> Try each task on a test tenant before you use it on real customers. Automated checks run against simulated tenants. See [what is and isn't tested](#what-is-and-isnt-tested).

## What do you want to do?

- **Set up a new tenant.** The [New tenant wizard](docs/new-tenant-wizard.md) goes from the first decisions to a test customer signing in.
- **Create or update many customers.** Start from a CSV or let the app prepare one, with usernames and custom attributes. See [Users](docs/users.md).
- **Welcome them with a good email.** Start from a template in your colors, then copy it or send it [from your own mailbox](docs/customer-emails.md).
- **Give the help desk its own view.** A [shorter menu](docs/connect.md#the-help-desk) with only its own tools, a one-page sign-in test, and its own registration. The app can set up both teams at once.
- **Look at one person.** Search from Overview. Details, custom attributes, sign-in and groups on one page. Change what you need to.
- **Keep groups up to date.** External tenants have no dynamic groups. [Smart groups](docs/groups.md#build-a-smart-group) follow attributes, once or on a schedule in Azure.
- **Understand your apps.** Who can sign in, which user flow and theme, whether MFA applies and which permissions, on [one page](docs/apps.md). Filter to what needs attention, turn an app off, or [export it](docs/apps.md#export-one-app) as a report.
- **Require MFA without locking customers out.** The [MFA setup](docs/sign-in.md#set-up-mfa) checks that customers of every app can pass it, and starts in report-only mode.
- **Back up and restore.** Microsoft's backup doesn't cover external tenants. [Export](docs/configuration.md) the setup or your customers, undo changes, bring back what was deleted, or bring a tested setup from dev to production.
- **Work in dev, test and production side by side.** [PowerShell tabs](docs/powershell.md#in-the-app) at the bottom of the window are already signed in, one for each tenant. Long scripts go on while you use the app, and even after you close it.
- **Give an app a modern sign-in page.** Seven ready-made [styles](docs/branding.md) in light and dark, or your own brand. [Look at it](docs/apps.md#only-the-sign-in-pages) in your browser before customers do.

## Screenshots

<table>
  <tr>
    <td width="50%" valign="top">
      <a href="docs/images/apps.png"><img src="docs/images/apps.png" alt="The Apps page: a list with status tags, and one app with its sign-in access, user flow, theme, MFA, customer ID and expired secret."></a>
      <br><sub><b>One app at a glance.</b> Each line has a status and one button to change it.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="docs/images/powershell.png"><img src="docs/images/powershell.png" alt="PowerShell tabs for Dev, QA and Production, with a warning that the active script targets a different tenant than the app."></a>
      <br><sub><b>One PowerShell tab per tenant.</b> Check the destination before you confirm a change.</sub>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <a href="docs/images/person.png"><img src="docs/images/person.png" alt="Inspect one user: custom attributes, common attributes, sign-in and groups in sections that open and close."></a>
      <br><sub><b>Everything about one person.</b> Edit custom attributes and groups in the same place.</sub>
    </td>
    <td width="50%" valign="top">
      <a href="docs/images/snapshots.png"><img src="docs/images/snapshots.png" alt="Two backups compared, with each difference on one line."></a>
      <br><sub><b>What changed?</b> Compare a backup with the tenant, or two tenants with each other.</sub>
    </td>
  </tr>
</table>

The tenants and people in these pictures are made up.

## How it keeps you in control

- **It uses your own access.** You sign in with Microsoft in your browser. The app can only do what your admin role and the permissions you granted allow.
- **You see every change first.** Changes to many people or to the whole tenant ask you to type the tenant's domain. For `contoso.onmicrosoft.com`, `contoso` is enough. Only a reset needs all of it.
- **It reads again before it writes,** and stops if something changed since the preview. Each result says what was changed, what wasn't, and what it couldn't confirm.
- **You can take the script instead.** Most tasks save as PowerShell that you can read, sign and run yourself. See [PowerShell](docs/powershell.md).
- **Nothing is sent to Patience0.** There is no server, no telemetry and no saved password or token. Once a day the app asks GitHub for a newer version, which you can [turn off](docs/installation.md#hear-about-new-versions). Emails go out only through a mailbox you choose. See the [threat model](docs/threat-model.md).

## Get started

You need Windows 10 or 11 (x64) and an external tenant or permission to create one. PowerShell tasks need PowerShell 7.4 or later.

1. Download the app from [Releases](https://github.com/patience0io/eeid-tools/releases). The [Windows installer and the portable ZIP](docs/installation.md) are both signed and include .NET.

   | Option | What to do |
   | --- | --- |
   | **Setup EXE** | Install for yourself or all users, then open **Tools for Entra External ID** from Start. |
   | **Portable ZIP** | Extract the entire archive to a new folder and run `EeidTools.exe`. |

   To run from source, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and run this from the repository folder.

   ```powershell
   dotnet run --project src -c Release
   ```

2. Choose **Connect a tenant** if you have one, or **Set up a new one**. The app needs its own registration in the tenant. **Guided setup** creates it, with only the permissions you pick. See [Connect a tenant](docs/connect.md).
3. Try something that only reads, such as **Users → Find users**.

Users, Groups and Configuration also open without a tenant, to prepare files and scripts. On a small screen, choose **Minimal view** at the bottom of the window to fit more on a page. The [samples](samples) are made up and safe to load.

## Guides

| | |
| --- | --- |
| [Connect a tenant](docs/connect.md) | Registration, access types and saved connections |
| [New tenant wizard](docs/new-tenant-wizard.md) | From decisions to a test sign-in |
| [Users](docs/users.md) | Create, update, inspect, turn off, and reports |
| [Customer emails](docs/customer-emails.md) | Templates, and sending from your mailbox |
| [Convert users](docs/convert-users.md) | Move people between passwords and email codes |
| [Groups](docs/groups.md) | Create groups, change members, and smart groups |
| [Apps](docs/apps.md) | Access, permissions, filters and test apps |
| [Sign-in](docs/sign-in.md) | User flows, test sign-ins and MFA |
| [Account Portal](docs/sign-in.md#account-portal) | Let customers manage their own passkeys and profile |
| [SSO Test App](docs/apps.md#sso-test-app) | Test OIDC or SAML sign-in and inspect claims |
| [Branding](docs/branding.md) | Modern themes, your own brand and the preview |
| [Custom domain](docs/custom-domain.md) | Sign in on your own domain |
| [Backup and restore](docs/configuration.md) | Export, import and compare the setup, back up customers, and restore what was deleted |
| [Tenant automation](docs/tenant-automation.md) | Jobs that keep running in Azure |
| [Permissions](docs/permissions.md) | Every permission, what uses it, and what works without it |
| [PowerShell](docs/powershell.md) | Tabs that are already signed in, and the saved scripts |
| [Installation and logs](docs/installation.md) | Install, update and remove the app, and find its log |

For contributors: [architecture](docs/architecture.md), [development](docs/development.md) and [releasing](docs/releasing.md).

## What is and isn't tested

More than 4,900 automated checks cover the app, its pages and its scripts. They use simulated answers from Microsoft Graph, so they can't prove that Entra behaves the same way. These have also been confirmed on a real tenant: creating customers from a CSV, including 5,000 in one file and customers with email codes, creating a modern theme and assigning it to an app, turning an app off, testing a user sign-in, emailing a group, and resetting a test tenant. Other changes have not yet had a full test on one. Of what is new in 1.2.0, that includes the help desk view and setting up both teams at once, updating or converting large files, bringing a setup to another tenant, importing customers and restoring deleted items. Putting a setup back in the same tenant has been tried, but the step that puts apps back into their user flow and theme has changed since. Try those on a test tenant first.

These depend on Microsoft previews or on methods Microsoft doesn't document, and can change:

| Feature | Why |
| --- | --- |
| Email code accounts from a CSV, and [converting users](docs/convert-users.md) | Microsoft doesn't document how to create or convert these accounts |
| [Modern themes](docs/branding.md) and the modernized sign-in switch | Microsoft preview |
| Checking and turning on usernames | Graph beta |
| [Claims, NameID and themes](docs/configuration.md#what-comes-back) in a backup | Graph beta. The NameID isn't described on Microsoft's page |
| Provider details for work accounts | Graph beta, only if you turn it on |

[Setting up jobs in Azure](docs/tenant-automation.md#set-it-up-from-the-app) has been confirmed on a real subscription with a smart group, including a run on its schedule, pausing it, changing its rule and renewing its certificate. Try yours with an empty test group first.

If Microsoft changes a preview address, that part says it's unavailable and the rest keeps working.

## Support

Report bugs and ideas as an issue in this repository. Never include tokens, passwords or customer data. Report security problems privately, as [SECURITY.md](SECURITY.md) explains. This is a small project, maintained on a best-effort basis. Contributions are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md).

## License

[Microsoft Public License (Ms-PL)](LICENSE). See also [NOTICE](NOTICE.md), [TRADEMARKS](TRADEMARKS.md), [third-party notices](THIRD-PARTY-NOTICES.md) and the [changelog](CHANGELOG.md).
