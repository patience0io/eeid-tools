# Sign-in

**Sign-in** shows how customers get in: user flows, sign-in methods, identity providers, custom attributes and extensions. Use the chips at the top to combine areas. A dash means an area couldn't be read.

From here you can [create a user flow](#create-a-user-flow), [test one](#test-a-sign-in), and [set up MFA](#set-up-mfa).

## Choose how customers sign in

- **Anyone can sign up, or not?** A shop often needs sign-up and sign-in. If you create the accounts yourself, a [flow with sign-in only](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-disable-sign-up-user-flow) fits better. It doesn't decide who may use an app. Use [app access](apps.md#manage-access) for that.
- **Password or email code?** Email codes have nothing to forget, but the choice matters later:
  - Customers who sign in with a code [can't use passkeys](#passkeys) yet.
  - Customers who register themselves with a code may need a [new account with a new ID](convert-users.md#know-the-risks) to change to a password later. Accounts that you create can [keep that possible](users.md#email-codes-that-can-switch-later).
  - A code can't also be the second factor, so they need SMS or an authenticator app for MFA.

  If you may want passkeys one day, choose **Email and password**.
- **One flow or several?** [Apps can share a flow](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-user-flow-add-application), but each app gets only one.

Changing a flow doesn't change how existing customers sign in. See [Convert users](convert-users.md).

## Create a user flow

Choose **Flow templates** and pick one of four starting points: sign up and sign in, or sign in only, each with email codes or passwords.

1. Enter a name and choose **Continue**. The app looks for a flow with the same name.
2. Keep **Ask for first and last name** if you want names. The templates don't ask for a display name, and Entra then calls new customers "unknown". [A small job](tenant-automation.md#populate-unknown-display-names) can fix that.
3. Choose **Create flow** and confirm the tenant's domain, or save the PowerShell script.

Existing flows, accounts and apps don't change. The new flow has no app until you [link one](apps.md#change-the-user-flow). Creating needs EventListener.ReadWrite.All and the External ID User Flow Administrator role.

## Test a sign-in

On the help desk? Your test is one page: choose an app and open it in a private window. It starts at the address that Entra has for the app. If there is none, the app writes a request for your administrator.

Choose **Test user sign-in** on a user flow or an app. It asks one thing per page: which app, if the flow has several, what you want to see, and where the sign-in should end. A question with only one answer is skipped. The last page shows the theme and the addresses, and opens your browser or a private window. **Copy link** lets you use another browser.

Use a made-up customer. Signing up creates a real account in the tenant. The app only opens the link and never sees the sign-in.

| Card | What you see |
| --- | --- |
| **Start at the app** | The whole journey, as a customer has it. The best final check |
| **Only the sign-in pages** | The user flow and theme, through a small [preview app](apps.md#only-the-sign-in-pages). Your own app doesn't change |
| **Every claim** | Everything that an app gets, with OIDC or SAML, through [SSO Test App](apps.md#every-claim) and the same user flow |
| **Start from My Apps** | Opens a SAML app from Microsoft's app list. Can use your work account, so prefer the app itself |

If your choice needs a test app, the last page offers to set it up with the same user flow.

Close other private windows first, because they can share a session. If no app is linked to the flow, you can [set up a test app](apps.md#set-up-a-test-app).

## Check MFA for one app

Open **Apps**, select an app and choose **Check MFA**. The answer names the policy and says if it covers every app or names this one. **MFA details** in the **…** menu, or **Review MFA** here, opens the full review.

| Answer | Meaning |
| --- | --- |
| MFA is required for this app | A policy that is on covers the app and all users. Exclusions are counted |
| MFA is required for some sign-ins | The policy covers only some people or conditions, or accepts another control instead |
| MFA might be required | The policy chooses apps with a filter or authentication context. Check it in Entra |
| MFA isn't enforced yet | The policy is report-only |
| MFA isn't guaranteed for this app | No policy covers the app, but security defaults are on. They protect admins and may ask other users at times |
| Nothing requires MFA for this app | No policy that is on covers the app, and security defaults are off |
| No policy requires MFA for this app | No policy that is on covers the app. Security defaults couldn't be read |
| The policies couldn't be read | Access is missing. This doesn't mean MFA is off |

The check only reads settings and needs Policy.Read.All. Confirm the result with a test sign-in.

Customers can use an email code, SMS or an authenticator app as their [second factor](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-multifactor-authentication-customers). An email code can't count twice, so customers who sign in with one need another method. SMS costs money per text.

## Set up MFA

![The three ways a tenant can ask for MFA, with the current one marked.](images/mfa.png)

**Set up MFA**, on an app's page or the **Sign-in** page, sets how the whole tenant asks for MFA. The option in use now is marked **Current**.

| Option | What it does |
| --- | --- |
| Security defaults | Protects admins. Microsoft decides when anyone else is asked, so there is no guarantee for customers |
| MFA unless excluded (recommended) | Every app needs MFA, including apps you add later. Leaving an app out changes the policy, which you can do from the app's page |
| MFA if included (not recommended) | Only the apps you pick need MFA. New apps start without it. A second policy covers the admin portals |
| Your own policies | Appears when other policies already ask for MFA. The app lists them and never edits a policy it didn't create |

For the two middle options, the guide has these steps:

1. **Apps:** checks that customers of every app can pass MFA. Customers who sign in with an email code need SMS or an authenticator app, so turn one on or leave the app out.
2. **Accounts:** pick the emergency accounts to leave out. Microsoft [recommends two](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/security-emergency-access). They still need their own MFA for the admin center.
3. **Review:** creates the policy in report-only mode. Security defaults stay on and nobody is asked for anything new.
4. **Switch over:** come back after a few days of report-only results. Confirm that an admin has signed in with MFA first.

[Security defaults](https://learn.microsoft.com/en-us/entra/fundamentals/security-defaults) and a Conditional Access policy can't be on together, so the switch turns security defaults off and then turns the policy on. There is a gap of a few seconds. If the policy doesn't turn on, the app turns security defaults back on, reads the result back from Entra and tells you which one is on. Keep the app open until it finishes. **Go back to security defaults** does the reverse. It isn't possible while other policies are on.

After the switch, the button on each app's page adds or removes just that app. An exclusion may not work for every app. Microsoft can still ask for MFA when a single-page, mobile or desktop app only requests basic permissions, or when a web app reads directory data such as User.Read. The app warns you before it sends the change.

The app recognizes its own policies by name and settings. Their names start with "EEID Tools". If you change one in Entra beyond its apps or left-out accounts, the app stops editing it.

Besides what the Apps page uses, this needs Policy.Read.All and Policy.ReadWrite.ConditionalAccess. The switch also needs Policy.ReadWrite.SecurityDefaults, and finding emergency accounts needs User.Read.All. Your account needs the Conditional Access Administrator role.

## Passkeys

This app doesn't set up passkeys. They need all of these:

- **An account with a password,** with an email address or a username. Microsoft [doesn't support them yet](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-sign-in-with-passkey) for email codes, social accounts or work accounts.
- **Your own [sign-in domain](custom-domain.md)** and Microsoft's hosted sign-in pages.
- **MFA first.** A customer passes another second factor before adding a passkey.
- **A page where customers add and remove them.** Microsoft has no built-in one. Use [Account Portal](#account-portal), or build your own.

Keep another second factor and a way to recover accounts.

## Account Portal

[Account Portal](https://github.com/patience0io/eeid-tools-account-portal) is a companion project, also open source. You host it in your own Azure subscription, and customers use it to:

- add and remove passkeys
- edit their profile, with the fields you choose
- see their groups

Start with its lab guide on your own computer and a test tenant. You need Node.js 22.12 or later.

**Know this before you turn on profile editing:** the permission it needs lets every customer change their own name, job title, address, country and language, including fields you hide. Never base access, prices or a smart group on those fields.

## Usernames

See [Username setup](users.md#username-setup).
