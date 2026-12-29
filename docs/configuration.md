# Backup and restore

Microsoft's [Backup and Recovery](https://learn.microsoft.com/en-us/entra/backup/overview) doesn't cover external tenants. Here you export a tenant's setup or its customers to a file, and import it later: in the same tenant to undo changes, or in another one to set it up the same way.

Open **Configuration → Backup & restore**. It is also under **More** on Overview and Apps, and on the Branding and Sign-in pages.

![The preview of an import. Each line is one setting, with a tick to include it and what will happen.](images/import.png)

| Choice | What it does |
| --- | --- |
| **Export or back up** | Saves the setup to a `.json` file, or customers to an encrypted `.eeidpeople` file |
| **Import or restore** | Undoes changes in this tenant, or brings a setup or customers to another one |
| **Compare** | Shows what changed since a backup, or how two tenants differ. Two files need no connection |
| **Bring back something deleted** | People, groups and apps from the last 30 days, without a file |

To look around without a tenant, compare the two [samples](../samples), `backup.json` and `backup-changed.json`.

## Which one do I need?

| What happened | Do this |
| --- | --- |
| Someone, a group or an app was deleted less than 30 days ago | **Bring back something deleted.** It keeps the ID, so everything that points to it works again |
| Settings were changed | **Import** a backup of this tenant |
| A test or production tenant has to match another one | **Export** there, connect here, and **import** |
| A person was removed for good | **Import** a file with customers |

## What comes back

| Part | An import can | Still up to you |
| --- | --- | --- |
| Apps | Change settings back, or create a missing app with its roles, scopes, assigned groups and SAML mode | A new app gets **a new client ID**. Create new secrets and certificates, and give consent. Add gallery apps and apps of other organizations first |
| Claims and NameID | Put back what each app is told about a customer | Test one sign-in for each app |
| User flows | Create and repair flows with their sign-in methods, questions and apps | Changing between email code and password: use [Convert users](convert-users.md) |
| Custom attributes | Create missing ones | The type can't be changed. Values belong to customers |
| Groups | Create security groups, with the rule of a smart group | Members come from a file with customers, or from the smart group |
| Identity providers | Create Google, Facebook and Apple | You enter the secret. Add other kinds in Entra |
| Custom extensions | Create them and connect them to apps | The API has to accept this tenant |
| Themes (preview) | Create missing ones with images and texts, and assign them | Change an existing theme in Entra |
| Company branding | Texts, colors, layout, images and languages | Custom CSS from another tenant. Clear a text that was empty before |
| Email codes | Turn them on or off, with their target groups | |
| MFA and sign-in policies | Create policies and named locations, and turn sign-in methods on or off | New policies are **report-only**. Turn them on after you checked them. A policy that is on is never changed |

These are never in a file: passwords, secrets, private keys, administrators and their roles, custom domains and logs. Customers are never in the file with the setup.

## Export the setup

1. Choose **Everything**, or only some parts.
2. Choose where to save the file. The last page says what is inside, and which parts couldn't be read and why. An import never treats those as empty.

Save one before a change, and on a regular basis. The file holds IDs, names and settings of your tenant, so keep it private.

**Claims and NameID** need Policy.ReadWrite.ApplicationConfiguration. Microsoft has no permission that only reads them. When you export, the app only reads. Leave this part out if you don't want to give that permission.

## Import a setup

1. **Backup.** Choose the file. The page says if it undoes changes here, or brings a setup from another tenant.
2. **Contents.** Take everything, some parts, or **one app** with what it needs.
3. **A few questions,** only if they matter:

   | Question | When |
   | --- | --- |
   | Bring these back first? | Entra still has a deleted app or group from the backup, or an app that a user flow or theme in the backup needs. They keep their IDs |
   | Which addresses does this tenant use? | Another tenant. Enter `www.contoso.com` for `dev.contoso.com` once, and it is changed everywhere |
   | Which ones belong together? | Two apps or groups have the same name |
   | Which client IDs? | Google and other providers in another tenant |
   | Which emergency accounts are left out? | MFA policies in another tenant |

4. **Preview.** Every change is one line. Untick what you don't want. What is only in this tenant stays, and links or settings that are extra start unticked. Whole apps, flows, groups, themes, policies and people are never deleted.
5. **Secrets.** Enter the ones that are new. They stay in memory and are gone after the import.
6. Type the tenant's domain to confirm. Today's settings are saved first, as `undo-….json` next to your backup. Without that file, nothing is imported.
7. **Result.** You see what was done, what is left for you, and old and new client IDs. Save the list to share it.

**Links between apps, user flows and themes** are looked up again at the end. A link that Entra didn't keep is made once more. If it still doesn't show, the result says **Not linked**, and you choose it on the app's page.

**Test apps** that you made with this app are in the backup too. They come back in the same tenant, but aren't copied to another one. A backup from before this change only has their names: bring the apps back first, or make new ones with the same name, and the import links them.

If something is refused, the rest continues. Solve it and import the same file again: it only does what is left. After an unclear answer, the import stops. **Check the tenant now** shows how it stands.

**To undo an import,** import the `undo` file. It changes settings back, but doesn't delete what was added.

**For a regular refresh,** choose **Save my answers** at the end and **Use saved answers** the next time. The file holds addresses and IDs, never secrets.

## Compare

Differences come first. Select one and choose **View details** to see all of it. Tick **Show settings that match** to see the rest. **Save comparison** writes the list to a file. Nothing changes.

![A comparison of two backups, with one line for each difference.](images/snapshots.png)

In the same tenant, items are matched by ID, even after a rename. Between tenants they are matched by name. A file from [Export this app](apps.md#export-one-app) is compared with only that app. A line below the counts names settings that only one side has.

Files from versions 1.0 and 1.1, called snapshots, still open. They can put back branding, email codes and simple user flows, but only compare apps.

## Bring back something deleted

Entra keeps people, groups and apps for 30 days. Also under **Users → Restore deleted users**, **Groups → Restore deleted groups** and **Apps → More**.

1. Choose the kind, and tick what you want back. **Kept for** shows how many days are left.
2. Read the result. For apps, it also says if the user flow has to be linked again. Entra doesn't keep that link. [Import a backup](#import-a-setup) to put it back, together with the theme, or choose both on the app's page.

- A person can't come back while another account uses the same email or username. The result names the problem. The app never takes an address away from someone.
- **Replaced** marks an account that a [conversion](convert-users.md) set aside. [Account Portal](sign-in.md#account-portal) deletes it for a moment and normally restores it by itself. Don't delete it permanently, and wait at least 30 minutes after it was deleted before you bring it back here. If the new account uses the real address by then, Entra may remove it from this one. Nobody can sign in to it.
- An app comes back together with its enterprise app. If only the app returns, the result says so.
- Deleted MFA policies and named locations are kept too, but Microsoft doesn't let apps restore them. Do that in the [Entra admin center](https://entra.microsoft.com).

See [what Entra keeps](https://learn.microsoft.com/en-us/entra/architecture/recover-from-deletions).

## Customers

A file with customers holds who they are, their custom attributes, how they sign in, whether sign-in is on, their groups and their app roles. Administrators and guests are left out.

### How apps recognize someone

An export asks how your apps know who someone is, because a person who has to be created again gets a **new object ID**.

| Your apps use | After an import |
| --- | --- |
| The email address | Recognized, if the address is the same |
| An ID of your own, in a custom attribute | Recognized. The value is in the file |
| The object ID, or `sub` | Not recognized. Save the list of old and new IDs, and change them in your apps |

If you already [decided this for the tenant](new-tenant-wizard.md#2-customer-id), the export starts with that answer.

Not sure? Look at the NameID or claim that the app reads, for example with [SSO Test App](apps.md#sso-test-app). An import finds people by this value, so the export lists who has none, and who shares one.

### Export customers

1. Choose everyone, one group, or a list from a CSV file.
2. Say how your apps recognize them, and check the numbers.
3. Choose a passphrase of at least 12 characters. **Without it, nobody can open the file, and nobody can recover it.** Keep it in a password manager, not next to the file.

The file holds personal data. Delete it when you no longer need it.

### Import customers

1. Choose the file and enter its passphrase. In another tenant, [import the setup](#import-a-setup) first, so groups, apps and attributes are there.
2. Choose who and what: everyone or one group, their details, groups, app roles and sign-in. You can start with sign-in turned off.
3. Read what happens to each person:

   | Shown as | Meaning |
   | --- | --- |
   | Will be updated | The person is here, and something differs. An empty value in the file never clears anything |
   | Will be brought back | Deleted less than 30 days ago. Same object ID |
   | Will be created | Gone, or another tenant. New object ID. A password customer without a contact email in the file gets the sign-in address |
   | Left out, with the reason | The app can't be sure who it is, for example because someone else uses the address, or because a conversion may be under way |

4. Import one person first, look at the account, and then import the others.

Afterwards:

- **Passwords can't be exported.** People who had one choose **Forgot password** on the sign-in page. Check that [recovery works](users.md#create-users) before you import, and tell them with [Customer emails](customer-emails.md).
- **MFA methods can't be exported** either. People set them up again.
- **The journal** (`.jsonl`) is saved next to your file. It holds object IDs only. Import it to delete the accounts that were created. Entra keeps those for 30 days.

> People in the file are real, also in a test tenant. A password reset, a sign-in code or an app can send them real emails.

## Reset a tenant

**Configuration → Reset this tenant** takes a dev or test tenant back to how a new one looks. To refresh a test tenant, export the good one, reset the old one, and import.

![The page What goes, with a ticked card and a count for each part of the tenant.](images/reset.png)

1. Choose **Everything**, **Setup only** or **Customers only**.
2. **What goes.** Untick a part, or choose it under **Look inside** and untick single items. Test apps that you made with this app go too. If something you keep needs a provider, attribute, group or location, that stays too.
3. **What stays.** Tick guests, work accounts and apps you also want gone.
4. **Back up.** The setup is saved and checked. Without that file, nothing in the setup is deleted. Customers go in an [encrypted file](#export-customers), unless you don't need them.
5. **Review.** Type the full domain, such as `contosodev.onmicrosoft.com`. The tenant is read once more. If something is new or different, you go back to the list, and nothing is deleted.
6. **Result.** It lists what Entra refused. **Check what's left** reads the tenant again and goes on from there.

**Stop** ends the reset after the current step. What is already gone stays gone. A journal next to your backup lists the IDs of what was deleted, without names.

| Part | Can it come back? |
| --- | --- |
| Customers, groups and apps | For 30 days, with **Bring back something deleted** |
| User flows, themes, branding, custom attributes, providers and custom extensions | From the backup, with new IDs. Enter secrets again |
| Values of custom attributes | From the file with customers |
| MFA policies and named locations | From the backup, or for 30 days in the [Entra admin center](https://entra.microsoft.com) |

These always stay:

- Everyone with an administrator role, the person who is signed in, and groups that can hold roles. If the app can't read who is an administrator, it lists no people at all.
- The app registration that this app uses, `b2c-extensions-app`, which holds the custom attributes, and Microsoft's own apps.
- Custom domains, the tenant's name, subscriptions and logs.
- Sign-in methods, email codes and the username setting. Check them under **Sign-in** if you changed them.

Security defaults are turned on if no MFA policy stays on, so administrators still need MFA. Untick **Turn on security defaults** if you don't want that. The default theme only goes if you tick it. So does the modernized UX preview, because Microsoft Graph only shows it to an app with [Directory.AccessAsUser.All](permissions.md). With the tick, the app asks for that right before the reset. You can also turn the preview off in Entra.

> The apps that this tool uses for email, Azure jobs and its own sign-in are never in a backup. Entra keeps deleted ones for 30 days. Jobs and scripts lose their access if you tick their app registration. Look at **What stays** before you do.

## Try a recovery before you need one

Do this on a test tenant, for example twice a year. It takes about half an hour.

1. Export the setup and the customers of the test tenant.
2. Delete a test app and a test customer, change a color in the branding, and remove a question from a user flow.
3. Bring the app and the customer back with **Bring back something deleted**.
4. Import the setup. The preview should list the color and the question, and nothing you don't expect.
5. Sign in to the app as the test customer. Check the NameID or claim that the app uses.
6. Import the setup into a second, empty tenant and work through the list at the end. This shows what a real loss would ask of you.
7. Write down what you missed, and how long it took.

## Permissions

The app asks for what the chosen parts need, in one go. Organization.Read.All is always needed.

| Part | To read | To import |
| --- | --- | --- |
| Apps | Application.Read.All, GroupMember.Read.All, EventListener.Read.All, IdentityProvider.Read.All, OrganizationalBranding.Read.All | Application.ReadWrite.All, AppRoleAssignment.ReadWrite.All |
| Claims and NameID | Policy.ReadWrite.ApplicationConfiguration, Application.Read.All | The same |
| User flows | EventListener.Read.All, Application.Read.All, IdentityUserFlow.Read.All, IdentityProvider.Read.All | EventListener.ReadWrite.All |
| Custom attributes | IdentityUserFlow.Read.All, Application.Read.All | IdentityUserFlow.ReadWrite.All |
| Groups | GroupMember.Read.All | Group.ReadWrite.All |
| Identity providers | IdentityProvider.Read.All | IdentityProvider.ReadWrite.All |
| Custom extensions | CustomAuthenticationExtension.Read.All, EventListener.Read.All, Application.Read.All | CustomAuthenticationExtension.ReadWrite.All, EventListener.ReadWrite.All |
| Themes | OrganizationalBranding.Read.All, EventListener.Read.All, Application.Read.All | OrganizationalBranding.ReadWrite.All, EventListener.ReadWrite.All |
| Company branding | None | OrganizationalBranding.ReadWrite.All |
| Email codes | Policy.Read.AuthenticationMethod | Policy.ReadWrite.AuthenticationMethod |
| MFA and sign-in policies | Policy.Read.All, Policy.Read.AuthenticationMethod, SignInIdentifier.Read.All, Application.Read.All, GroupMember.Read.All | Policy.ReadWrite.ConditionalAccess, Policy.ReadWrite.AuthenticationMethod, SignInIdentifier.ReadWrite.All |

| Task | Permissions |
| --- | --- |
| Restore deleted people | User.Read.All, User.DeleteRestore.All |
| Restore deleted groups | Group.Read.All, Group.ReadWrite.All |
| Restore deleted apps | Application.Read.All, EventListener.Read.All, Application.ReadWrite.All |
| Export customers | User.Read.All, GroupMember.Read.All, Application.Read.All. UserAuthenticationMethod.Read.All adds which MFA methods they have |
| Import customers | The same, and what the preview needs: User.Create, User.ReadUpdate.All, User.DeleteRestore.All, User.EnableDisableAccount.All, GroupMember.ReadWrite.All, AppRoleAssignment.ReadWrite.All |

[Resetting a tenant](#reset-a-tenant) reads the same parts, and deletes with the permissions in the last column. It also uses User.DeleteRestore.All for customers, Policy.ReadWrite.SecurityDefaults for MFA, and Organization.ReadWrite.All with Directory.AccessAsUser.All if you turn off the modernized UX preview.

Your account also needs an Entra role that allows it. An import reaches most of the tenant, so consider a separate registration for it, and remove it afterwards.
