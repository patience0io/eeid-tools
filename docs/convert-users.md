# Convert users

**Users → Convert users** changes how existing customers sign in. It is a **preview**. Microsoft doesn't document a way to do this, and says that [changing a user flow only affects new customers](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-authentication-methods-customers).

Test with one account that you control, in a test tenant, before you convert anyone who matters.

| Change | What happens | Made by the app? |
| --- | --- | --- |
| From password to email code | The account keeps its ID. The password and passkeys are no longer used | Yes, in the app |
| From email code to password, for people who had a password before | The account keeps its ID, groups and apps | Yes, in the app |
| From email code to password, for everyone else | A new account with a new ID. The original is disabled and kept | Yes, in PowerShell |
| To a work account | For employees with an account in another Entra tenant | No, checks only |
| To another identity provider | For a provider connected with OpenID Connect | No, checks only |

**Contact email.** Apps can get their email address from `mail`, the contact email. A new account gets the address the person signs in with. An account that stays keeps its contact email. If it has none, the app and the scripts fill in the sign-in address after the change, and undo leaves it there. If another account still holds that address, Entra refuses it. The person is still converted, and the result says that the contact email is empty. Someone whose contact email **differs** from their sign-in email is **Blocked**, because only you can tell which one is right.

## Know the risks

**Same ID or a new account?** Entra remembers if an account was made with a password. Such an account can move between a password and an email code, and back, and keeps its ID. An account that was made with only an email code can't get a password. The check says which it is for each person:

| Tag | Meaning |
| --- | --- |
| **Same ID** | The account stays, with its groups and apps. For password to email code, the detail says if the way back is open too |
| **New account** | Never had a password. Needs a new account with a new ID |
| **Blocked** | Can't be converted, with the reason. Others can still go ahead. **Replaced by another account** means that an earlier conversion already did this |

If Entra refuses a change, that account stays as it was. If it refuses a password for someone tagged **Same ID**, the tag changes to **New account**.

**Both sign-ins on one account?** If someone has an email code and an email sign-in with a password for the same address, Entra asks for the **password**. The check says so. Converting removes the one you don't want.

**A new account** has consequences:

- **The object ID changes.** An app that stores data under the old ID sees a new person. Check every app first.
- **Password reset must work.** The new account has a random password that nobody knows. If **Forgot password?** is missing or broken in your user flow, nobody can sign in.
- **Anyone who can read the person's email can set the password.** That is why groups come later, after you have checked that it's really them.
- **Not copied:** the authenticator app, phone, app consents, apps assigned directly, and anything your own systems store.

**From password to email code.** The ID stays the same:

- The person stops using the password, and [can't use passkeys](sign-in.md#passkeys).
- An email code can't count twice, so MFA needs SMS or an authenticator app.
- Going back to a password works with the same ID if the account was made with one.

**From email code to password, with the same ID.** The person is signed out everywhere and chooses **Forgot password?**, so password reset must work here too. The app sets the reset email first. If that fails, nothing changes. If the account already has another reset email, it stays, because the person may have chosen it. The result says so. Codes for **Forgot password?** then go to that address, so ask the person if they can still read it.

The app shows these points before you choose anyone.

![What changes when someone moves from an email code to a password. People who had a password before keep their account. Everyone else gets a new ID, groups that follow later, and an original account that is kept.](images/convert.png)

## Before you start

For **email code to password**, check these in Entra. For new accounts, the script checks the first two again and stops if they are wrong.

1. The user flow offers **Email with password**.
2. [Email one-time passcode](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-enable-password-reset-customers) is on under **Authentication methods**. Password reset needs it.
3. **Forgot password?** shows on the sign-in page. You can turn it on in Company Branding, under **Show self-service password reset**.
4. A test customer has reset a password in this user flow and signed in with it.

For new accounts you also need PowerShell 7.4 or later and [Microsoft.Graph.Authentication](powershell.md#before-you-start). Your account needs the User Administrator and Authentication Administrator roles.

## Steps

1. **Start:** choose one person, let the app find the people it can convert, or use your own CSV.
2. **Change:** pick one of the four changes.
3. **What to expect:** read what changes and confirm it.
4. **User flow:** pick the flow your customers will use. The app checks that it offers the new sign-in method.
5. **Person:** search for them. For a work account or another provider, also enter the ID they have there.
   **People:** for several, save the list the app found. You can save only those who keep their ID. Remove anyone you don't want to convert, and choose that file on the next step.
6. **Check and convert:** the app checks everyone and shows a tag for each person. **Convert** changes the people who keep their ID. For more than 1,000 people it does the first 20, so you can try one of them. After a stop, choose the same file again to go on. See [Large files](users.md#large-files).
7. **New accounts:** when the others are done, **Convert … in PowerShell** asks where to keep the journal and runs the script in a [PowerShell tab](powershell.md#in-the-app) at the bottom, already signed in. If one is open for this tenant and not busy, it is used. Check the plan there and type the confirmation. You can keep using the app while it runs. When it ends, the page says how many people were converted.

Your own file needs two columns, `ObjectId` and `Email`. See the [sample](../samples/convert-users.csv). A file with only emails gives a read-only check. Use one direction per file.

People who can't be converted are left out. The page lists them, and can save those rows as a CSV.

### The journal

New accounts have a journal. It records each step before and after it happens, with object IDs and no emails or passwords. For email code to password, the app saves a copy of the list beside it. **Keep both files, and keep them private.** You need them to finish or undo the conversion.

## New accounts for a password

This is for people who never had a password. They convert in small groups, together with you. Each of them has to do something.

1. **Convert.** The script shows a plan for each person. You type `RESET TESTED`, the tenant's domain and `REPLACE AND ARCHIVE`. It then disables and renames the original account, creates the new one with the same email, copies the profile and custom attributes, and checks the result. If a step fails, it puts the original back.
2. **The customer sets a password.** Ask them to close every browser window, open your app, enter the same email address and choose **Forgot password?**. Then they sign in and set up MFA.
3. **Check that it's really them,** by phone or another way that isn't their email.
4. **Finish.** On the first page of Convert users, choose **Finish or undo a conversion** and open the journal. The script adds the person's groups. It leaves out anyone without a second factor, so you can run it again later. It also lists the apps to assign by hand.

Some people can't be converted: administrators, invited guests, accounts synced from your own network, and people who also sign in with a social or work account. The app says why.

## From password to email code

The account must be enabled, live only in the cloud, and sign in with an email and password. Accounts with a username can't be converted. You type the tenant's domain. Then check that the person gets a code, can pass MFA and still reaches your apps.

## Undo

**Same ID:** choose **Undo** under the list, before you leave the page. Later, run the opposite change for the same people. The account and its ID stay either way. Going back to a password, people choose **Forgot password?** if the old one doesn't work. Going back to an email code removes the password sign-in, also for someone who had both before. Otherwise Entra would keep asking for the password. A username stays.

**New account:** choose **Finish or undo a conversion**, open the journal, choose **Undo** and pick who should go back. The original account gets its email address back and works as before, with its groups. The new account is disabled, not deleted. Anything your apps saved under the new ID stays there.

Keep the disabled accounts until every app works with the new ID. Then delete them in Entra. After that, undo isn't possible. Don't delete them while [Account Portal](sign-in.md#account-portal) is still converting someone.

## If it stops partway

Read what the script says about each person. The journal shows the same in the app: **Interrupted, undo now** means the original wasn't put back, so choose **Undo** for that person first. Undo looks at the real state of both accounts, so it also works after a crash.

For people who keep their ID, choose the same file again. The app checks everyone and shows who is left. **Unknown** means that Entra's answer was lost.

## Run the script yourself

```powershell
$run = @{ Csv='./pilot.csv'; TenantId=$tenantId; ClientId=$clientId }
./EEID-ToPassword.ps1 @run
# After you have read the plan
./EEID-ToPassword.ps1 @run -Apply -Journal ./pilot-01.jsonl
# After the customers have set up MFA
./EEID-ToPassword.ps1 @run -Finish -Apply -Journal ./pilot-01.jsonl
# Or go back, for the people in rows 2 and 5
./EEID-ToPassword.ps1 @run -Undo -Only 2,5 -Apply -Journal ./pilot-01.jsonl
```

If the script says **Entra needs a new account for this person**, the account is as it was. Run it again with a new journal, and add the row to both `-Only` and `-NewAccount`, such as `-Only 3 -NewAccount 3`. The app does this for you.

Without `-Apply` nothing changes. `EEID-ToOtp.ps1` works the same way, without `-Finish` and `-Undo`. Both do one person at a time, so use the app for many people who keep their ID. Closing the app doesn't stop a script that is already running.

The method for email code to password comes from [Account Portal](sign-in.md#account-portal), which tested it on a real tenant in December 2026. This script follows the steps of the portal's support script. The portal's own conversions delete the old account for a moment and restore it, because an app can't free the address in another way. This script has only run against a simulated tenant so far. So has filling in a missing contact email. Converting large files has only run against a simulated one too.

## What was tested in a real tenant

With test accounts, on 27 and 28 December 2026:

| Test | Result |
| --- | --- |
| Made with a password, changed to only an email code, then back to a password | Works with the same ID |
| Made with only an email code, then a password added | Refused. It needs a new account |
| Signing in with an email code and an email sign-in for the same address | Asks for a password |
| Signing in with an email code and a hidden username | Asks for a code |
| Removing an old address from `proxyAddresses` | Works for a signed-in administrator, through Graph beta. Refused for an app without a user, and still reserved after 10 minutes |
| Deleting the account that holds an address, by an app without a user | Frees the address at once. A new account could then have it as sign-in and contact email, and the old account could be restored. Tested with Account Portal on 28 December 2026 |

These show what Entra does, not that every step of the app or the script works. **Still open:** how Entra marks people who registered themselves with an email code, and whether apps receive the contact email in their tokens after a conversion. For the first, the app asks Entra either way.

## Check work accounts and other providers

These two checks only read. They compare how an account is stored with the provider you picked, which helps before you plan a move.

1. Sign in once with a test account through the provider.
2. Choose **To a work account** or **To another identity provider**, then **Check providers**. If the issuer isn't shown, turn on **Graph beta · OIDC details** and check again.
3. Save the template and fill in one row: the object ID and contact email in the **external** tenant, and the ID at the provider. For a work account that is the employee's object ID in the workforce tenant. For another provider, it is the exact identifier from its [claims mapping](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-custom-oidc-federation-customers), never a token or a password.
4. Check the file. A match shows how the account is stored today. It doesn't prove that changing another account the same way would work.

To create work accounts from a CSV, see [Create users](users.md#create-users).

## Permissions

| Step | Permissions, besides Organization.Read.All |
| --- | --- |
| Check | User.Read.All, IdentityProvider.Read.All, EventListener.Read.All |
| Password to email code | also User.ManageIdentities.All |
| Fill in a missing contact email | also User.ReadUpdate.All. The app asks for it only when someone needs it. `EEID-ToOtp.ps1` always asks with `-Apply` |
| Email code to password, same ID | also User.ManageIdentities.All, User.RevokeSessions.All, UserAuthenticationMethod.ReadWrite.All |
| New account, preview | also Directory.Read.All, Policy.Read.AuthenticationMethod |
| New account, convert or undo | also User.ReadWrite.All, User.ManageIdentities.All, User.EnableDisableAccount.All, User.RevokeSessions.All, UserAuthenticationMethod.ReadWrite.All |
| New account, finish | the preview's permissions, UserAuthenticationMethod.Read.All and GroupMember.ReadWrite.All |

These are powerful together. Use a separate registration for conversions, with only the people who run them assigned to it.
