# Convert users

**Users → Convert users** changes how existing customers sign in. It is a **preview**. Microsoft doesn't document a way to do this, and says that [changing a user flow only affects new customers](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-authentication-methods-customers).

Test with one account that you control, in a test tenant, before you convert anyone who matters.

| Change | What happens | Made by the app? |
| --- | --- | --- |
| From password to email code | The account keeps its ID. The password and passkeys are lost | Yes, in PowerShell |
| From email code to password | Most people get a new account with a new ID. The original is disabled and kept | Yes, in PowerShell |
| To a work account | For employees with an account in another Entra tenant | No, checks only |
| To another identity provider | For a provider connected with OpenID Connect | No, checks only |

## Know the risks

**From email code to password.** Entra can't add a password to an account that only uses email codes. The person needs a new account, and that has consequences:

- **The object ID changes.** An app that stores data under the old ID sees a new person. Check every app first.
- **Password reset must work.** The new account has a random password that nobody knows. If **Forgot password?** is missing or broken in your user flow, nobody can sign in.
- **Anyone who can read the person's email can set the password.** That is why groups come later, after you have checked that it's really them.
- **Not copied:** the authenticator app, phone, app consents, apps assigned directly, and anything your own systems store.

**From password to email code.** The ID stays the same, but it's hard to go back:

- The person loses the password, and [can't use passkeys](sign-in.md#passkeys).
- An email code can't count twice, so MFA needs SMS or an authenticator app.
- Going back to a password means a new account for most people.

The app shows these points and asks you to confirm them before you choose anyone.

![What changes when someone moves from an email code to a password: a new ID, groups that follow later, and an original account that is kept.](images/convert.png)

## Before you start

For **email code to password**, check these in Entra. The script checks the first two again and stops if they are wrong.

1. The user flow offers **Email with password**.
2. [Email one-time passcode](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-enable-password-reset-customers) is on under **Authentication methods**. Password reset needs it.
3. **Forgot password?** shows on the sign-in page. You can turn it on in Company Branding, under **Show self-service password reset**.
4. A test customer has reset a password in this user flow and signed in with it.

You need PowerShell 7.4 or later and [Microsoft.Graph.Authentication](powershell.md#before-you-start). Your account needs the User Administrator and Authentication Administrator roles.

## Steps

1. **Start:** choose one person, let the app find the people it can convert, or use your own CSV.
2. **Change:** pick one of the four changes.
3. **What to expect:** read what changes and confirm it.
4. **User flow:** pick the flow your customers will use. The app checks that it offers the new sign-in method.
5. **Person:** search for them. For a work account or another provider, also enter the ID they have there.
   **People:** for several, save the list the app found, remove anyone you don't want to convert, and choose that file on the next step.
6. **Check and convert:** the app checks everyone. Then **Start conversion** asks where to keep the journal and runs the script in a [PowerShell tab](powershell.md#in-the-app) at the bottom, already signed in. If one is open for this tenant and not busy, it is used. Check the plan there and type the confirmation. You can keep using the app while it runs. When it ends, the page says how many people were converted.

Your own file needs two columns, `ObjectId` and `Email`. See the [sample](../samples/convert-users.csv). A file with only emails gives a read-only check. Use one direction per file.

One person who doesn't pass stops the whole file, so fix or remove that row and check again.

### The journal

The journal records each step before and after it happens, with object IDs and no emails or passwords. For email code to password, the app saves a copy of the list beside it. **Keep both files, and keep them private.** You need them to finish or undo the conversion.

## From email code to password

Customers convert in small groups, together with you. Each of them has to do something.

1. **Convert.** The script shows a plan for each person. You type `RESET TESTED`, the tenant's domain and `REPLACE AND ARCHIVE`. It then disables and renames the original account, creates the new one with the same email, copies the profile and custom attributes, and checks the result. If a step fails, it puts the original back.
2. **The customer sets a password.** Ask them to close every browser window, open your app, enter the same email address and choose **Forgot password?**. Then they sign in and set up MFA.
3. **Check that it's really them,** by phone or another way that isn't their email.
4. **Finish.** On the first page of Convert users, choose **Finish or undo a conversion** and open the journal. The script adds the person's groups. It leaves out anyone without a second factor, so you can run it again later. It also lists the apps to assign by hand.

Someone who already has a username or a password sign-in keeps the account and its ID. The script changes that account instead of replacing it.

Some people can't be converted: administrators, invited guests, accounts synced from your own network, and people who also sign in with a social or work account. The app says why.

## From password to email code

The account must be enabled, live only in the cloud, and sign in with an email and password. You type the tenant's domain and `OTP PILOT`. Then check that the person gets a code, can pass MFA and still reaches your apps.

## Undo

For **email code to password**, choose **Finish or undo a conversion**, open the journal, choose **Undo** and pick who should go back. The original account gets its email address back and works as before, with its groups. The new account is disabled, not deleted. Anything your apps saved under the new ID stays there.

There is no undo for **password to email code**.

Keep the disabled accounts until every app works with the new ID. Then delete them in Entra. After that, undo isn't possible.

## If it stops partway

Read what the script says about each person. The journal shows the same in the app: **Interrupted, undo now** means the original wasn't put back, so choose **Undo** for that person first. Undo looks at the real state of both accounts, so it also works after a crash.

For password to email code, look at the person in Entra before you run anything again. A step marked pending in the journal may still have happened.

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

Without `-Apply` nothing changes. `EEID-ToOtp.ps1` works the same way, without `-Finish` and `-Undo`. Closing the app doesn't stop a script that is already running.

The method for email code to password comes from [Account Portal](sign-in.md#account-portal), which tested it on a real tenant in December 2026. This script follows the same steps, but has only run against a simulated tenant so far.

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
| Email code to password, preview | also Directory.Read.All, Policy.Read.AuthenticationMethod |
| Email code to password, convert or undo | also User.ReadWrite.All, User.ManageIdentities.All, User.EnableDisableAccount.All, User.RevokeSessions.All, UserAuthenticationMethod.ReadWrite.All |
| Email code to password, finish | the preview's permissions, UserAuthenticationMethod.Read.All and GroupMember.ReadWrite.All |

These are powerful together. Use a separate registration for conversions, with only the people who run them assigned to it.
