# Users

Open **Users** to work with customer accounts. You can prepare files and scripts without connecting. Everything that reads or changes the tenant needs a [connection](connect.md).

| Task | What it does |
| --- | --- |
| [Create users](#create-users) | Adds one customer, or many from a CSV |
| [Update users](#update-users) | Changes details for one person or many |
| [Convert users](convert-users.md) | Changes how people sign in |
| [Find users](#find-users) | Shows one person, or saves a list. The search on Overview finds one person faster |
| [Username setup](#username-setup) | Lets customers sign in with a username |
| [Turn sign-in on or off](#turn-sign-in-on-or-off) | Blocks people, or lets them back in |
| [Email customers](customer-emails.md) | Writes an email to a list of people or a group, and sends it if you like |

To delete someone, use **Users** in the Entra admin center. Entra keeps them for 30 days, and **Restore deleted users** [brings them back](configuration.md#bring-back-something-deleted). To keep a copy of your customers, or bring them to another tenant, see [Customers](configuration.md#customers).

## CSV files

Use comma-separated UTF-8 with a header row and one person per row. **CSV UTF-8 (Comma delimited)** in Excel is right. You can keep the file open in Excel, but save it first, because unsaved changes aren't included. Never put passwords in the file.

The guided setups can write the file for you. To try one without a tenant, load a [sample](../samples).

## Create users

### Create, invite or let them register?

| You have | Do this |
| --- | --- |
| A public site or shop | Let people register: use a user flow with sign-up on. Don't create accounts first |
| A list of customers you know, such as a portal for vendors | Create their accounts, and use a user flow with [sign-in only](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-disable-sign-up-user-flow) |
| Business customers who use their employer's Entra account, and you know their object IDs | Create them as work accounts. Try one person first |
| The same, but you don't know their IDs, or they use another provider | An invitation fits best. This app doesn't send them, because Microsoft's pages disagree about [inviting customers](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-invite-external-identity-provider-users-customers). Test it in Entra first |
| Someone who will help manage the tenant | [Invite them in Entra](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-manage-admin-accounts) as an administrator |

**Sign-in only** means that nobody can register. It doesn't decide who may use an app. For a customer to get in, three things have to be right:

1. The account exists before the first sign-in. Someone without one gets a "couldn't find an account" message.
2. The user flow offers the method that the account uses. The setup lists the flows that do.
3. The customer is assigned, if the [app requires it](apps.md#manage-access).

**Entra sends no email about a new account.** The last step offers one that you can change, copy or send from your mailbox. See [Customer emails](customer-emails.md).

### One customer

Choose **One customer**, how they sign in, and fill in the form. Email and display name are required. **Custom attributes** and the other details are optional and start closed. **Check** looks for the email address first and shows what will be stored. If someone already uses that address, nothing is created and you can open that person instead.

Afterwards, **Open this person** shows their page, where you can add them to groups.

### Several customers

Choose **Help me prepare a CSV** or **I already have a CSV**. The first asks how customers sign in and what to store, then saves a template with the right columns. With your own file, common column names are matched for you, and any other column is left out until you choose what it is.

| AccountType | How they sign in | Good to know |
| --- | --- | --- |
| `Password` | Email and password | The app creates a random password and throws it away. Customers choose their own with **Forgot password** |
| `EmailOTP` | A code sent by email | No [passkeys](sign-in.md#passkeys) yet. Can [switch to a password later](#email-codes-that-can-switch-later). Microsoft doesn't document how to create these, so let customers register themselves if you can |
| `Federated` | Their employer's Entra account | Pilot with one employee first. Needs `SourceDomain` (the workforce tenant's onmicrosoft.com domain) and `SourceObjectId` (the employee's Entra object ID) |

A file without an `AccountType` column creates password accounts.

The email address becomes the sign-in and also the contact email (`mail`). If another account still holds that address, Entra refuses the new one.

#### Email codes that can switch later

For customers with an email code, the setup asks **Could they need a password later?** With **Keep that possible**, the app makes the account with a random password that nobody sees and then changes it to an email code. Entra remembers that, so the person can [move to a password](convert-users.md) one day and keep the same ID. It takes two changes for each person instead of one.

If the second change doesn't go through, the row says so, and **Create** finishes it. After a crash, a few accounts can be left with a password sign-in. They show as **Existing** when you check the file again. [Convert them](convert-users.md) to an email code.

Don't leave a password sign-in next to the email code. Entra then asks for the password, which the person doesn't know. That is why the app replaces one with the other.

People who register themselves with a code may need a new account. How Entra marks those accounts isn't confirmed yet, so look at the check in **Convert users**.

#### Check the password reset

**Test Forgot password first.** Create one test customer and [reset the password](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-enable-password-reset-customers) in your real user flow. If that doesn't work, nobody you create with a password can sign in.

**Details** decides what else to store:

- **First name, last name and username.** A username only works for customers with a password, after the [tenant allows it](#username-setup).
- **Other details**, such as department, city, employee ID, language and usage location. The mobile phone is a contact number and isn't used for sign-in codes. Usage location is two capital letters, such as US.
- **Custom attributes in this tenant.** The app and the script check each name and type before they create anyone. For an attribute that belongs to another app, use its full name as the column header, such as `extension_33333333333333333333333333333333_Tier`.

A value that doesn't fit makes its row **Invalid**, and the row is skipped. So is every copy of a repeated email address, and anyone whose address already belongs to an account.

**Check and create** shows the result for each row. Rows that can't go ahead are left out, and you can save them as a CSV to fix. You then confirm the number and the tenant's domain. If you choose **Stop**, no new accounts are started, and the app waits for the ones already sent.

If Entra's answer gets lost, the app looks for the account. A row says **Unknown** only if it still can't tell. Check the file again to see who is left. Running the same file again is safe, because existing accounts are skipped.

## Update users

For **One person**, search for them and change what you need. This is the same page as [Inspect one user](#inspect-one-user).

For several people, choose **Help me prepare a CSV** for an empty template or, when connected, a file filled with the current values. With your own file, the app suggests a match for each column and flags attributes that aren't in the tenant.

- **Match people** by object ID, which works for everyone, or by the email they sign in with, by password or email code.
- **Blank cells keep the current value.** This task can't clear a value. Use [Inspect one user](#inspect-one-user) for that.
- **Usernames** are updated on their own, because they change how someone signs in.
- Employee IDs are text, so keep leading zeros. Microsoft Graph may refuse the fax number. If it does, the app says so.
- This task never creates accounts.

**Check and update** lists the old and new value for each person. Each person is read again just before the change. **Conflict** means something changed in between, so check again. Changes made before you stop stay in place.

Custom attributes come from the tenant's b2c-extensions-app. For another app's attribute, choose **Directory extension** and look it up with that app's client ID. The app supports [text, whole numbers and true or false](https://learn.microsoft.com/en-us/graph/api/resources/extensionproperty?view=graph-rest-1.0), and never creates an attribute here.

## Large files

Creating, updating, converting and turning sign-in on or off all work for 10,000 to 100,000 people at a time.

- **How long it takes.** Microsoft allows [3,000 changes in 2.5 minutes](https://learn.microsoft.com/en-us/graph/throttling-limits) for one app in one tenant, about 20 a second. 100,000 people take about an hour and a half, and longer with two changes each. The app shows the time left, and at the end how long it took. Other tools with the same app registration share this limit.
- **The first 20.** For more than 1,000 people, the main button does 20 first. Look at one of them in Entra, then do the others.
- **Stop and go on.** After a stop, a crash or a lost connection, choose the same file with the same columns. The app skips everyone who is done. For this it keeps row numbers, object IDs and results on this computer for up to 30 days, and no names, addresses or values.
- **When too many fail,** the app stops by itself, because something else is probably wrong, such as a role that ended.
- **Room in the tenant.** An external tenant holds [300,000 users and apps](https://learn.microsoft.com/en-us/entra/external-id/customers/reference-service-limits), or 10,000 in a trial. Deleted users count while they can be restored. Ask Microsoft Support for more before you start. The app warns you if Entra tells it the number.
- **Match updates by object ID** if you can. That needs the fewest questions.
- The computer stays awake during a run. Keep the app open.

The [saved scripts](powershell.md) handle large files too, but several times slower, and a sign-in in a tab can end before they do.

## Find users

### Inspect one user

1. **Find:** enter a name, email, username or object ID. Enter all of an email address. Part of a name is enough.
2. **Details:** see custom attributes, common attributes, sign-in and groups. Clear a box to remove its value. Display name and usage location can't be blank.
3. **Review:** compare each value before and after, then choose **Save changes**.

**Everything else** lists read-only properties. **Show second factors and last sign-in** reads them only when you ask, because they need more access.

- **Replaced** marks an account that nobody can sign in to, because a [conversion](convert-users.md) gave the person another one. If it still has the real address as contact email, the page links to the other account. Otherwise it says where to find both object IDs: in the `password_converted` event in [Account Portal](sign-in.md#account-portal)'s log, or in the journal of the conversion script.
- Administrators and accounts synced from on-premises are read-only here.
- Usernames can be added or changed for customers who sign in with an email and password. They can't be removed.
- Only cloud security groups with assigned members can be changed. If a smart group's rule still matches someone you remove, its next run adds them back.
- If a value changed in Entra after you opened the page, nothing is saved. If one part of a save fails, the page says what was saved and what wasn't.

### Reports

**Pull a report** lists many people at once. **Configuration → Open reports** opens the same page.

| Report | What you get |
| --- | --- |
| Tenant users | Every account, including guests and disabled ones. Tick **Include usernames** to add them |
| People who signed in to an app | One row per person with the number of successful sign-ins and the latest time, for 24 hours, 7 days or 30 days |

- For app sign-ins, search for the app by name or paste its client ID. Failed attempts aren't included.
- Entra only returns the sign-ins it still keeps, so an empty report doesn't mean that nobody ever signed in. Reading sign-in logs also needs a [role such as Reports Reader](https://learn.microsoft.com/en-us/graph/api/signin-list?view=graph-rest-1.0) and can need a license.
- Double-click a row to inspect that person.
- **Export CSV** saves a list of real people. Keep it somewhere private. Text that a spreadsheet could run as a formula is made harmless.

## Username setup

Customers with a password can also sign in with a [username](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-sign-in-alias). The guide has three parts: allow it for the tenant, collect it during sign-up, and give usernames to existing customers.

**Check** reads the setting, which needs `SignInIdentifier.Read.All`. If usernames are off, **Turn on…** changes it for the whole tenant, after you type the domain. That needs `SignInIdentifier.ReadWrite.All` and the Authentication Policy Administrator role. Nobody gets a username by it. The app only sends the on switch, so if you set your own username rules, check them in Entra afterwards. You can also save a script, or do it in Entra. Both use a [Graph beta address](https://learn.microsoft.com/en-us/graph/api/signinidentifierbase-update?view=graph-rest-beta).

The other tools follow this setting:

| Usernames in the tenant | What you see |
| --- | --- |
| On | The username field and column, as usual |
| Off | No username field. A CSV with usernames stops at **Columns**, where you turn usernames on or go on without them. Entra would save them, but signing in with one would fail |
| Not checked | The field, with a **Check now** link. A CSV with usernames asks you to confirm that the tenant allows them |

The app looks by itself only if it already has `SignInIdentifier.Read.All`. It never opens a sign-in page for it.

## Turn sign-in on or off

Choose **Turn off** or **Turn on**, then pick one person or a CSV with an object ID, email or username column. A report saved from **Find users** works too. A saved script holds at most 5,000 people. The app has no limit.

- Only customers can be changed. Administrators, guests, work accounts and accounts synced from on-premises are left out, with the reason.
- The account, its groups and its details stay as they are.
- Apps that are already open can keep working until that sign-in ends, usually within an hour.
- When you turn sign-in back on, people get back the groups and app access they still have.

Each person is read again before the change. The last step lists who was changed, and **Save the results** writes that list to a CSV. Choose **Save as PowerShell** to do the same in a script. The script contains the object IDs, so keep it private.
