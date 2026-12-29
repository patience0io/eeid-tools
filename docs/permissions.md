# Permissions

The app uses **delegated** Microsoft Graph permissions. It acts as the person who signed in, so every action needs two things: the permission, and an Entra role that allows it.

**Organization.Read.All is the only permission you always need.** It proves which tenant you are connected to, and reads company branding. Everything else is optional. Add a permission when you need the task. If one is missing, that task is [marked](connect.md#missing-access) and the rest keeps working.

You pick permissions by task in **Connect a tenant → Guided setup**, or later with **Grant access**. See [Connect a tenant](connect.md).

## Permissions that only read

| Permission | Used for | Without it |
| --- | --- | --- |
| Organization.Read.All | Checking the tenant, company branding | The app can't connect |
| User.ReadBasic.All | Tenant user report, user count, the wizard's test customer | The report is unavailable. The help desk's count uses User.Read.All instead |
| User.Read.All | Searching for people, creating, updating, converting and inspecting users, emailing a group, group members, smart groups, usernames in the report, unknown display names, emergency accounts for MFA | These tasks can't check people first, so they don't start |
| Group.Read.All | Listing deleted groups | Deleted groups can't be listed |
| Group.ReadBasic.All | Group count on Overview | The count shows a dash. The help desk's count uses GroupMember.Read.All instead |
| GroupMember.Read.All | Searching for groups, group members, emailing a group, smart groups, inspecting a user, assigning a group to an app, turning sign-in on or off | These tasks don't start. When you inspect a user, only the groups are missing |
| Application.Read.All | The Apps page, custom attributes, searching for an app in reports, backing up apps, exporting and importing customers | No Apps page. Custom attributes can't be offered or checked |
| EventListener.Read.All | User flows, their apps, which theme an app uses (preview), converting users | Flows show as unavailable. Apps still open, without their flow and theme |
| IdentityUserFlow.Read.All | Backing up custom attributes and user flows, resetting a tenant | They are left out of the backup, and the file says so |
| IdentityProvider.Read.All | Sign-in methods, converting users, backing up providers, resetting a tenant | Providers show as unavailable |
| CustomAuthenticationExtension.Read.All | Custom extensions on the Sign-in page | Extensions show as unavailable |
| OrganizationalBranding.Read.All | Themes and their design (preview) | Company branding still shows |
| Policy.Read.All | Checking, setting up and backing up MFA, the MFA filter, MFA in an exported app | MFA shows as **Not checked**. This never means that MFA is off |
| Policy.Read.AuthenticationMethod | Email code setting, backing up sign-in methods, checking password recovery, converting email code to password | That setting shows as unavailable |
| AuditLog.Read.All | App sign-in report, last sign-in of one user | The report doesn't start. The rest of the user's page works |
| UserAuthenticationMethod.Read.All | Second factors of one user, noting MFA methods in a file with customers, smart groups by MFA method, finishing a conversion to a password | The rest of the user's page and other smart groups work. The conversion can't be finished |
| Directory.Read.All | Converting email code to password: checking administrator roles, groups and custom attributes. Showing the consent that people gave an app | That conversion doesn't start. The consent isn't shown |
| SignInIdentifier.Read.All | Knowing if the tenant allows usernames (Graph beta), so **Create users** and **Update users** only offer them when they work | The app says it hasn't checked. Check it in Entra |

## Permissions that change something

Most tasks can still show a preview when only one of these is missing.

| Permission | Used for | How far it reaches |
| --- | --- | --- |
| User.Create | Creating users, importing customers | Can create accounts |
| User.DeleteRestore.All | Bringing back deleted people, undoing an import of customers, resetting a tenant | Can delete and restore any user the role allows |
| User.ReadUpdate.All | Updating profiles, custom attributes, giving someone a value, importing customers, filling in a missing contact email when converting | Can change the profile of any user the role allows |
| User.ManageIdentities.All | Usernames, converting users, creating email code customers who can switch to a password later | Can change how people sign in |
| SignInIdentifier.ReadWrite.All | **Turn on usernames** (Graph beta). Your account needs the Authentication Policy Administrator role | Can change which sign-in names the whole tenant accepts |
| User.EnableDisableAccount.All | Turning sign-in on or off, converting email code to password | Can block or unblock accounts |
| User.RevokeSessions.All, UserAuthenticationMethod.ReadWrite.All | Converting email code to password | Can end people's sessions and change how they reset a password. Give these only to a separate registration |
| User.ReadWrite.All | Converting email code to password with a new account | Can change any user the role allows. Give this only to a separate registration |
| User-Phone.ReadWrite.All, User-Mail.ReadWrite.All | Phone numbers and other emails of one user | Only those fields |
| GroupMember.ReadWrite.All | Adding and removing members, importing customers, running a smart group once | Members of every group that isn't used for Entra roles |
| Group.ReadWrite.All | Creating, importing and restoring groups, approving a removal, resetting a tenant | All groups |
| IdentityUserFlow.ReadWrite.All | Creating or importing custom attributes, resetting a tenant | Custom attributes of the tenant |
| IdentityProvider.ReadWrite.All | Importing Google, Facebook or Apple, resetting a tenant | All identity providers and their secrets |
| CustomAuthenticationExtension.ReadWrite.All | Importing custom extensions, resetting a tenant | All custom extensions, which can call an API during sign-in |
| EventListener.ReadWrite.All | Creating user flows, changing an app's flow, assigning a theme to an app (preview), importing flows, resetting a tenant | All user flows and theme assignments |
| OrganizationalBranding.ReadWrite.All | Creating a theme, importing themes and company branding, resetting a tenant | The tenant's branding |
| Policy.ReadWrite.AuthenticationMethod | Importing the email code setting and other sign-in methods | Sign-in methods of the whole tenant |
| Policy.ReadWrite.ConditionalAccess | Setting up MFA, importing policies and named locations, resetting a tenant | All Conditional Access policies |
| Policy.ReadWrite.SecurityDefaults | Switching between security defaults and an MFA policy, resetting a tenant | Security defaults |
| **Policy.ReadWrite.ApplicationConfiguration** | Backing up and importing claims and NameID, and checking what an app [recognizes a customer by](apps.md#customer-id). There is no permission that only reads them | What every app is told about the person who signs in |
| **Application.ReadWrite.All** | Requiring or opening sign-in for an app, turning an app off or on, importing and restoring apps, resetting a tenant | Every app in the tenant, including their secrets |
| **AppRoleAssignment.ReadWrite.All** | Assigning a group to an app, importing app roles | Can also grant application permissions. Treat it like a high administrator role |
| **Organization.ReadWrite.All** | The modern sign-in switch (preview), also when you turn it off in a reset | Settings of the whole organization |
| **Directory.AccessAsUser.All** | The same switch. Graph hides the setting without it | Anything you can do in the directory. Entra includes it in later sign-ins to this app too, until an administrator removes it |

The five in bold reach much further than the task. **Select all** in the setup never includes them, restoring deleted people, the conversion to a password or reading everyone's MFA methods, and the app doesn't ask for any of them until you use the task. If you don't need the task, leave them out. Everything they do can also be done in the Entra admin center.

## Scripts that ask for more

These run in your own PowerShell session, with a sign-in there. Their permissions are never added to the app's registration.

| Script | Asks for |
| --- | --- |
| [Create the registration](connect.md#with-powershell) | Application.ReadWrite.All, and more for an operator group |
| [Wizard's test app](new-tenant-wizard.md#8-test-app) | Application.ReadWrite.All, EventListener.ReadWrite.All, Directory.Read.All, DelegatedPermissionGrant.ReadWrite.All |
| [Preview of the sign-in pages](apps.md#only-the-sign-in-pages) | Application.ReadWrite.All, EventListener.ReadWrite.All, Directory.Read.All, DelegatedPermissionGrant.ReadWrite.All |
| [SSO Test App](apps.md#every-claim), with its own setup | Application.ReadWrite.All, DelegatedPermissionGrant.ReadWrite.All, EventListener.ReadWrite.All, AppRoleAssignment.ReadWrite.All, User.Read.All. For a group also GroupMember.Read.All, and Group.ReadWrite.All to create one |
| [Username setup](users.md#username-setup) | SignInIdentifier.ReadWrite.All |
| [Mailbox for customer emails](customer-emails.md#microsoft-365-mailbox) | Organization.Read.All and Application.ReadWrite.All, in your own organization's tenant |

**Sending customer emails** uses a separate app registration in your own organization's tenant, with Mail.Send and Mail.Send.Shared. The registration for the customer tenant never gets a mail permission.

[Jobs in Azure](tenant-automation.md) use application permissions, on an app registration of their own. The app can create that registration with Application.ReadWrite.All, but an administrator always approves its permissions on Microsoft's page. Signing in to Azure is separate and adds nothing to your registration.

## Good habits

- Use one registration for people who run the tenant and another for the help desk. The app can [set up both at once](connect.md#set-up-both-teams).
- Require assignment, so only the people you choose can use the registration.
- Use a separate registration for [converting users](convert-users.md), and remove it afterwards.
- Look at the list in Entra now and then, under **App registrations → API permissions**, and take out what nobody uses.
