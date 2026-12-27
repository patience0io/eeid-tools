# Apps

**Apps** lists the applications in the connected tenant and answers the usual questions about each one: who can sign in, through which user flow, with or without MFA, and with which permissions.

![The Apps page with one app selected. Each line has a status and one button.](images/apps.png)

## One app at a glance

| Line | What it shows |
| --- | --- |
| Sign-in access | Whether people must be assigned, and who can sign in |
| User flow | The sign-up or sign-in flow that is linked |
| Theme | The [theme](branding.md) of its sign-in pages. **Default** or **Company branding** means it has none of its own |
| MFA | Whether customers need MFA, after you choose **Check MFA**. See [what the answers mean](sign-in.md#check-mfa-for-one-app) |
| Certificates and secrets | Only when one has expired or expires within 30 days |

Below that are sections for API permissions, authentication, certificates and secrets, app roles, events and IDs. The app remembers which ones you keep open.

- **API permissions** shows what the app asks for, with the name of each permission and what it allows. **Check consent** reads what was granted.
- An expired secret may no longer be in use, and several can overlap while they are replaced.
- **No sign-in set up** means nothing points to a sign-in method. **Not reported** means Entra gave no answer.
- An app that is turned off or deactivated says so on the first line.
- The **…** menu opens the sign-in report, the MFA details or the page in Entra, copies the client ID, [exports the app](#export-one-app) and [turns its sign-in off](#turn-sign-in-off).

## Find the right app

**Filters** opens a pane with status, sign-in type, user flow, theme, MFA, assignment, certificates and secrets, API permissions and owner. Choices in one group widen the result, and the groups narrow each other. Each choice shows how many apps match. Your picks stay above the list, where you can remove them one by one. The MFA filter has to read the policies first, so it asks.

Microsoft's own apps are hidden. To see them, choose **Microsoft** under **Owner**. That includes [b2c-extensions-app](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-define-custom-attributes), which stores the custom attributes of the whole tenant. Never change or delete it. **EEID Tools** under **Owner** shows this app's own registrations and the test apps it made.

Sort by name, or by what needs attention.

## Manage access

Choose **Manage access** on an app to decide who can sign in.

| Option | What it does |
| --- | --- |
| Anyone in directory | Turns off [required assignment](https://learn.microsoft.com/en-us/graph/api/serviceprincipal-update?view=graph-rest-1.0). Other sign-in policies still apply |
| Assigned groups | Lets you pick or create a security group, and a role if the app has any. Then turn on required assignment |
| Attribute rule | Uses an assigned group, and opens a rule for its members in [Groups](groups.md) |

- Assigning a group changes nothing by itself while assignment isn't required. Check who is in the group, and test, before you require it.
- Removing a group from the app keeps its members. A change to the group affects every app that uses it.
- People who are assigned directly keep their access.
- Microsoft's apps and this app's own registrations are protected.

You review each change and type the tenant's domain. **Save PowerShell** gives you a script for this tenant instead.

With **Help desk** access, the page shows which groups give access to an app, and lets you change their members. To change the assignment itself, ask someone with Full administration access.

## Change the user flow

Choose **Change flow** or **Assign flow**. Compare the sign-in methods before you continue, because existing customers may not be able to use the new ones.

An app can use one flow at a time, so it has none for a moment during a switch. If the new link fails, the app puts the old one back and tells you. It stops if someone else changed the link since you looked.

## Change the theme

Choose **Change theme** or **Assign theme**. Only the look of the sign-in pages changes, and it can take a few minutes to show. Test in a private window.

An app can have one theme. During a switch it has none for a moment. If the new one can't be assigned, the app puts the old one back and tells you. An app without its own theme uses the default theme, or [company branding](branding.md).

Microsoft doesn't document this Graph call yet, so it's marked as a preview. If the theme says **Couldn't be read**, assign it in Entra under **Custom branding**.

## Turn sign-in off

**… → Turn off sign-in** stops new sign-ins to one app for everyone, including administrators. Settings, assignments and secrets stay. People who are already signed in can stay in until their token or the app's own session ends. **Turn on sign-in** on the app's page reverses it.

**Deactivated** is a different switch, on the app's registration. It stops the app in every tenant that uses it. The app shows it, and you change it in Entra.

## Export one app

**… → Export this app** saves two files with the same name:

| File | For |
| --- | --- |
| `.html` | A report to read, print or attach to a change request |
| `.json` | A [snapshot](configuration.md) of this one app. Compare it later to see what changed |

Both hold its status, assigned groups and roles, user flow and methods, theme, addresses, token settings, API permissions, app roles, events and IDs, and the names and end dates of secrets. You choose if they also include MFA and the consent that people gave.

- **Never included:** secret values, certificates, people's names or anything about customers. People who are assigned directly are only counted.
- The part of an address after `?` or `#` is left out, because it can hold secrets. The report says where.
- If a part can't be read, both files say which and why.
- A snapshot can't recreate an app. It shows what to change by hand.

## Set up a test app

Choose **Test user sign-in** on an app or a user flow. If the app has no safe way to test it yet, the page offers a test app that uses the same user flow. **Set up a test app** starts it directly. It asks one thing per page, and the first page is what you want to see:

| | Only the sign-in pages | Every claim, OIDC | Every claim, SAML |
| --- | --- | --- | --- |
| Choose it for | A look at the user flow and theme | Most apps you build: websites, single-page and mobile apps | Mostly software you buy |
| Shows | What a customer sees | The same, and every claim that an app gets | The whole SAML answer |
| Needs | A browser | [SSO Test App](#sso-test-app) and Node.js | [SSO Test App](#sso-test-app) and Node.js |

All test apps have names that start with `EEID Tools - User Sign-In`, so you can find and delete them together. Apps from earlier versions keep their names and still work.

To create a test app and sign in with it in one go, use the [New tenant wizard](new-tenant-wizard.md#7-test-app).

### Only the sign-in pages

The setup makes one small app per user flow, named `EEID Tools - User Sign-In (Preview) - <flow>`. It ends at `https://localhost`, where nothing runs. It has no secret and never gets a token.

1. **User flow:** pick one. This page is skipped if the tenant has only one, or if you started from a flow.
2. **Preview app:** choose **Save & run setup**. PowerShell shows the steps and asks for the tenant's domain. Then choose **Check again**. Once the app exists, this page is skipped.
3. **Theme:** keep the current one, or pick another and choose **Use this theme**. Only the preview app changes.
4. **Sign in:** choose **Open in a private window**, or **Copy link** for another browser.

At the end the browser says it can't open localhost. **That is expected:** it means everything before it worked. Signing up creates a real account, so use a test address. Everyone who can use the flow can use this app too, so delete it when you're done.

Your PowerShell session asks for Application.ReadWrite.All, EventListener.ReadWrite.All, Directory.Read.All and DelegatedPermissionGrant.ReadWrite.All.

Your own apps never get this address. For those, use [Test user sign-in](sign-in.md#test-a-sign-in).

### Every claim

This registers [SSO Test App](#sso-test-app) as `EEID Tools - User Sign-In (OIDC) - <flow>`, so you can sign in as a customer and read every claim. It runs on your own computer at `http://localhost:3000/`. If you host a copy, enter its `https` address instead.

The script previews first. With **Save & run setup** or `-Apply`, it:

1. Creates a single-tenant app that asks for `openid`, `profile` and `email`.
2. Requires assignment, and assigns a new, empty group named `EEID Testers - User Sign-In - <flow>`, or only you.
3. Links the app to the flow.
4. Saves a profile beside the script, named `SSO-Test-App-<client ID>.json`. It holds IDs and addresses, and no secrets.

Then:

1. Add test customers to the group, and grant admin consent in Entra.
2. Start SSO Test App and open **Tools → Custom Sign-in Builder**. Choose **Import JSON**, pick the profile, load it and launch the sign-in.
3. Delete the app and the group when you are done.

Your PowerShell session asks for Application.ReadWrite.All, AppRoleAssignment.ReadWrite.All and EventListener.ReadWrite.All, plus Group.ReadWrite.All for a new group. They aren't added to this app.

**If linking the flow failed**, the app exists but isn't connected to the flow yet. New apps can take a minute to be recognized. Run the script again with the client ID it printed. It only adds the missing link:

```powershell
./EEID-UserSignIn.ps1 -ResumeClientId <client ID> -Apply
```

## Test a SAML app

This app doesn't create SAML apps. [Register it in Entra](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-register-saml-app) and start the test from the service itself, so you see what a customer sees. The test button in Entra uses your administrator account.

To see what a SAML app would receive, use [SSO Test App](#sso-test-app). Choose **Every claim, SAML** under **Set up a test app**, and the last page shows these commands with your tenant filled in. SAML needs an `https` address, also on your own computer. Run these in its folder. The first creates a certificate for `localhost`, and the second previews the registration until you add `-Apply`:

```powershell
.\scripts\New-LocalTestAppCert.ps1 -TrustCertificate
```

```powershell
.\scripts\Register-TestAppSaml.ps1 -TenantId <tenant ID> -ReplyUrl "https://localhost:3000/api/sso" -LogoutUrl "https://localhost:3000/api/slo" -GrantConsent
```

## SSO Test App

[SSO Test App](https://github.com/patience0io/eeid-tools-sso-test-app) is a companion project, also open source. It signs in with OIDC or SAML and shows the result in plain words: who signed in, whether MFA was used, custom attributes, groups and every other claim. Tokens are read in your browser and aren't sent to a viewer on someone else's website.

You need Node.js 22.12 or later. In its folder, run `npm install` and then `npm start`. Use test customers only.

## Compare apps between tenants

**Compare** opens [Snapshots & recovery](configuration.md), which compares addresses, assigned groups, themes, roles and permissions. Apps can be compared, but not copied.

## Permissions

| Action | Permissions, besides Organization.Read.All |
| --- | --- |
| Open the page | Application.Read.All. EventListener.Read.All adds the user flows |
| See themes | OrganizationalBranding.Read.All and EventListener.Read.All |
| Check MFA | Policy.Read.All |
| Export one app | The same as the page. MFA needs Policy.Read.All, and consent needs Directory.Read.All |
| Pick a group | GroupMember.Read.All |
| Require or open sign-in, turn an app off or on | Application.ReadWrite.All |
| Assign or remove a group | AppRoleAssignment.ReadWrite.All |
| Change the user flow | EventListener.ReadWrite.All, and the External ID User Flow Administrator role |
| Change the theme (preview) | EventListener.ReadWrite.All, and the Organizational Branding Administrator and Application Administrator roles |
