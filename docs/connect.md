# Connect a tenant

The app needs an **app registration** in your external tenant. It signs you in through that registration, in your browser, with your own account. There is no password or client secret to enter.

No tenant yet? Use the [New tenant wizard](new-tenant-wizard.md).

## Choose what you see

The first time, the app asks what you use it for: **Full administration** or **Help desk**. The [help desk](#the-help-desk) sees a shorter menu with only its own tools. You can change it at any time under **Preferences → Show tools for**, without signing in again.

This only changes what you see. What you can do depends on the app registration and on your Entra role.

## Connect with an existing registration

1. Choose **Connect a tenant**.
2. Pick a saved profile, or enter the **directory (tenant) ID** and the **application (client) ID**.
3. Choose **Sign in with Microsoft**.
4. Compare the tenant name and ID at the top of the window with the ones you expect.

While you sign in, the app shows a card with **Cancel sign-in**. If the page didn't open, or opened in the wrong browser profile, choose **Open it again**, or **Copy link** and paste it where you want to sign in.

Only external tenants in the public cloud are accepted.

## Create the registration

Choose **Connect a tenant → Guided setup**, and then who it is for: **Administrators**, **Help desk** or [**Both**](#set-up-both-teams). Pick the tasks your team needs. The setup lists the permissions that come with them, and you can open a row to see why each one is needed. Start small: you can add more later.

**Select all** leaves out the permissions with the widest reach. Those need their own tick.

### With PowerShell

You need PowerShell 7.4 or later and [Microsoft.Graph.Authentication](powershell.md#before-you-start).

1. Choose **PowerShell (MgGraph)**, enter the tenant ID and choose **Run in PowerShell**. It runs in a tab at the bottom of the window. To read the script first, choose **Save script as**.
2. Sign in as an administrator. The script shows the tenant and everything it would change.
3. Type the tenant's domain to approve, and sign in again with the same account.
4. If you chose it, Microsoft's consent page opens. Read the permissions before you accept, because they apply to the whole tenant.
5. The app fills in the IDs and signs you in.

The script looks for a registration with the same name first. It can reuse one that is safe to use, and then only adds what is missing: permissions, and the address that PowerShell needs to sign in through Windows. It never removes any, and never uses an app whose settings don't fit. If it can't check which permissions were already approved, it asks you to finish in Entra, because [approving again can remove other approvals](https://learn.microsoft.com/en-us/entra/identity/enterprise-apps/grant-admin-consent).

If it stops partway, look at the registration, the enterprise app and the group in Entra before you run it again.

| Step | What your PowerShell session asks for, besides Organization.Read.All and User.Read |
| --- | --- |
| Preview | Application.Read.All, and GroupMember.Read.All when you use an operator group |
| Create, or add permissions | Application.ReadWrite.All |
| Assign an existing group | GroupMember.Read.All and AppRoleAssignment.ReadWrite.All |
| Create and assign a new group | Group.ReadWrite.All and AppRoleAssignment.ReadWrite.All |
| Check earlier approvals, only if you type `CHECK` | Directory.Read.All |

These belong to the setup session. They aren't added to the app.

### In the Entra admin center

Choose **Microsoft Entra portal** in the setup for a step-by-step version. In short:

1. In the external tenant, create a single-tenant app registration with the suggested name.
2. Under **Authentication**, add **Mobile and desktop applications** with two addresses. It needs no secret and no implicit grant.
   - `http://localhost`, for signing in to the app
   - `ms-appx-web://Microsoft.AAD.BrokerPlugin/<client ID>`, for signing in from PowerShell. Use this registration's own client ID.
3. Under **API permissions**, add the delegated Microsoft Graph permissions from the setup's list.
4. Limit who can use it, as described next, and then grant admin consent.

## Limit who can use it

1. Under **Enterprise applications → Properties**, set **Assignment required?** to **Yes**. The PowerShell setup does this for you.
2. Assign people, or the operator group that the setup can create. [Assigning groups in an external tenant](https://learn.microsoft.com/en-us/entra/external-id/customers/reference-group-app-roles-support) works through Graph, which the setup uses.
3. Give each person the Entra role their work needs. Being assigned to the app grants no role.
4. Test with an ordinary account that is assigned and one that isn't. [Global Administrators can always sign in](https://learn.microsoft.com/en-us/entra/identity-platform/howto-restrict-your-app-to-a-set-of-users), so they don't prove anything.

## Two kinds of access

| | Full administration | Help desk |
| --- | --- | --- |
| Meant for | People who run the tenant | People who help customers |
| Shows | Everything | [A shorter menu](#the-help-desk): people, group members, app access and sign-in tests |
| Suggested name | EEID Tools - Full administration | EEID Tools - Help desk |

Use a separate registration for each, with its own permissions and its own people. What someone can really do depends on the registration's permissions and on their Entra role.

### Set up both teams

In the guided setup, choose **Both**. It uses PowerShell.

1. Check the tasks for administrators, and then the tasks for the help desk. The usual ones are ticked.
2. Choose **Run in PowerShell**. The script shows both registrations first. You confirm and sign in once for both.
3. Approve the permissions in your browser. Microsoft asks once for each registration, so its page opens twice.
4. The app connects you as an administrator. On the last page, **Add people to the group** and **Copy message for the help desk**.

Each team gets its own registration and its own operator group, and both require assignment. If the second one fails, you can go on with the first.

Are you already connected as an administrator? Choose **Configuration → Set up help desk access**. It does only the help desk's part, also when an earlier setup stopped halfway.

## The help desk

People who chose **Help desk** see Overview, Users, Groups and Apps. A tool that their registration has no permission for is left out.

![The help desk's Overview with a search box, six tasks and the number of users, groups and apps](images/help-desk.png)

| Task | What it does |
| --- | --- |
| Search | Finds people, groups and apps by name, address or ID, and offers what you can do with each one. <kbd>Ctrl</kbd>+<kbd>K</kbd> opens it. Administrators have it too, and also find user flows |
| Find a person | Shows their details and groups |
| Create users, Update users | One person, or a list from a CSV |
| Add to a group, Remove from a group | One person, or a list. The groups that decide who can use this app can't be changed from the search |
| Test a sign-in | Opens an app in a private window, the way a customer does |
| Change how they sign in | Only when an administrator allowed it |
| Turn sign-in on or off | For one person, on their page. Only when an administrator allowed it |

### Ask for access

Choose **Ask your administrator** on the start page or under **Connect a tenant**. Tick what your team needs. Then copy the message and save the script to go with it. The message explains the app, gives a reason for each permission, and offers three ways to set it up: with the app, with the script, or by hand.

The administrator sends back a message with the name of the tenant and two IDs. Choose **Connect a tenant** and paste all of it. The app finds the IDs.

Need more later? **Ask your administrator** at the end of Overview writes a request with only what is missing.

### Which Entra role they need

| Task | Role |
| --- | --- |
| Find people, see apps | [Directory Readers](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/permissions-reference#directory-readers) |
| Create and update users, change group members, turn sign-in on or off | [User Administrator](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/permissions-reference#user-administrator) |
| Change how someone signs in | User Administrator, and [External ID User Flow Administrator](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/permissions-reference#external-id-user-flow-administrator) to read the user flows |

The Helpdesk Administrator role isn't enough to create or update people. These roles come from Microsoft's documentation, so try them with one person before you rely on them.

## Saved profiles

A profile remembers the name, the two IDs and the kind of access. It is saved after a successful guided setup, or when you choose **Save profile**. Profiles are in `%LOCALAPPDATA%\Patience0\eeid-tools\connections.json` on your computer. They hold no password or token.

- **Switch tenant** opens the list again. If you cancel, the current connection stays.
- A switch clears previews and results, so export what you need first.
- [PowerShell tabs](powershell.md#in-the-app) stay with their own tenant when you switch. While a tenant has a tab open, you can switch back to it without signing in again.
- **Disconnect** ends the session and closes the PowerShell tabs of that tenant. Closing the app ends all sessions. Your browser can stay signed in to Microsoft.
- **Remove** deletes the profile from your computer, and changes nothing in Entra.

## Missing access

When you are connected, the app compares the permissions of your app registration with what each tool needs. The help desk doesn't see tools it can't use. Administrators see a mark:

| Mark | What it means |
| --- | --- |
| None | The registration has every permission the tool starts with |
| **Read only** | You can look and preview. The permission to make changes is missing |
| **Needs access**, or an amber dot on a button | A permission to read is missing, so the tool can't do much yet |

Point at a tool to see which permissions are missing, or open it to ask for them. If the app can't tell which permissions you have, it shows no mark. The marks don't know your Entra role, so a tool without a mark can still be refused.

**Hide unavailable tools** at the bottom of the window leaves marked tools out of the lists. It appears when something is missing, starts off, and is remembered on this computer. Each list says how many tools are hidden, with **Show them** to bring them back.

- **Grant access** asks Microsoft for just those permissions. Use the same account. An administrator may have to approve them.
- **Copy request** gives you text for your administrator, with the IDs and the permission names. They should add these to the existing list, because consent covers the whole list.
- **Not now** hides the request until you connect again.

A permission never replaces an Entra role: Microsoft Graph checks both. See [Permissions](permissions.md) for the complete list.
