# New tenant wizard

The wizard takes you from the first decisions to a test sign-in in a new Microsoft Entra external tenant. Choose **Set up a new one** on the start page, or **Guides → New tenant wizard**.

![The Protect admin access step of the wizard, with the steps on the left and the items to confirm on the right.](images/wizard.png)

It has ten steps in three groups. A step stays locked until the steps before it are done. You can open a locked step to see what it contains.

| Group | Step | Done when |
|---|---|---|
| Decide | 1. User experience | You answered each question |
| | 2. Customer ID | You accepted the email address, or chose something else |
| | 3. Secure access | You answered each question |
| Prepare the tenant | 4. Create the tenant | You confirm it, or the app is connected to a tenant |
| | 5. Protect admin access | You confirm each item |
| | 6. Connect this app | The app verified the external tenant |
| Build and test | 7. Sign-in flow | The app verified that the flow matches your answers |
| | 8. Test app | The app verified the test app |
| | 9. Try it | A customer signed in |
| | 10. Results | |

Steps 1 to 5 work without a connection. Changing an answer reopens only the steps that depend on it, and the page tells you which ones first.

## 1. User experience

Decide who creates accounts, how customers sign in, and what sign-up asks for. If administrators create the accounts, there is no sign-up form to plan. The answers fill in the sign-in flow in step 7. Customers who sign in with an email code can't use passkeys yet, and [most need a new account](convert-users.md#know-the-risks) if you change them to a password later. See [how to choose an authentication approach](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-choose-authentication-approach).

## 2. Customer ID

Every sign-in gives your app an ID for the customer: the NameID in SAML, or a claim in OpenID Connect. The app looks up the customer's profile by it. If the ID changes, the customer gets a new, empty profile. Changing your mind later means updating every profile in every app, so decide early.

The step starts with the email address. Choose something else if its weak spots matter to you.

![The Customer ID step: four choices, a table that compares them, and what to do before you rely on the email address.](images/customer-id.png)

| | Email address | An ID of your own | Object ID from Entra |
|---|---|---|---|
| Someone changes their email address | **New profile** | Same profile | Same profile |
| Someone needs a [new account](convert-users.md) | Same profile | Same profile, if you copy the ID | **New profile** |
| Someone has two accounts, for example as employee and customer | **Two profiles** | One profile, if both have the ID | **Two profiles** |
| You move to another tenant | Same profile | Same profile | **New profile** |
| What it asks of you | Keep Email filled in | Give everyone an ID | Nothing |

- **Email address** is the simplest start. It's there from the first sign-in, and it survives a new account.
  - When someone gets a new address, update their profile in each app before they sign in again.
  - An address can be given to someone else, who could then open the old profile. Microsoft [advises against](https://learn.microsoft.com/en-us/entra/identity-platform/id-token-claims-reference) using it to decide who may see what.
- **An ID of your own** is a custom attribute, for example PersonId, with a value that you give each person. It's worth the work if people have several addresses, or change them often.
  - Fill it in before the first sign-in, with [Create users](users.md#create-users) or [Update users](users.md#update-users). For sign-up, use a [custom extension](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-custom-extensions) on your server. If it's empty, SAML apps [get the username (UPN)](https://learn.microsoft.com/en-us/entra/identity-platform/saml-claims-customization) instead.
  - Never give two people the same ID. Entra doesn't check, and they would open each other's profile.
  - Don't let customers type it. Leave it out of sign-up, or hide it there.
- **Object ID** is what Microsoft recommends for apps, because it never changes. But a new account gets a new one. With email codes, that can include [people who switch to a password later](convert-users.md#know-the-risks). In OpenID Connect, use `oid`, because `sub` is different for every app. SAML apps get the username (UPN) unless you choose the object ID. The username also belongs to the account, so it has the same limits, and an administrator can change it.

The page also shows where to set your choice in Entra. The wizard doesn't change your apps. [Apps](apps.md#customer-id) shows the decision for each app, and an [export of customers](configuration.md#how-apps-recognize-someone) starts with it.

## 3. Secure access

Say whether the tenant is a lab or for real customers, which second factors customers can use, and who holds the two emergency accounts. A lab can put off the recovery test in step 5.

You can choose several second factors. The list runs from weakest to strongest:

| Second factor | Risk | Cost | Good to know |
|---|---|---|---|
| No second factor yet | High | | Clears the other choices. For real customers, Results keeps it open |
| Email code | Medium | No extra charge | Only for customers who sign in with a password. An email code can't count twice |
| Text message (SMS) | Medium | Paid per text | Needs a linked subscription. Some countries need opt-in |
| Authenticator app | Medium | No extra charge | Customers scan a QR code once, then type a code from the app |
| Passkey | Low | No extra charge | Can't be chosen here. It needs a password account, a custom domain and [a page to manage it](sign-in.md#passkeys) |

This is a decision to record. The wizard doesn't turn anything on. Results lists where to turn on each method in Entra, and links to the [MFA setup](sign-in.md#set-up-mfa). See [multifactor authentication for customers](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-multifactor-authentication-customers). The setup starts in report-only mode, so you can see what a policy would do before anyone is asked.

## 4. Create the tenant

Follow the steps in the Entra admin center, then choose **I've created it**. If you already have an external tenant, skip to the next step. See [how to create an external tenant](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-create-external-tenant-portal).

## 5. Protect admin access

Set up [everyday administrators](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-manage-admin-accounts) and [two emergency accounts](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/security-emergency-access), then test recovery. The app can't see these, so it marks them **Confirmed by you**. Don't enter passwords or recovery codes.

## 6. Connect this app

**Register and connect** opens the [registration setup](connect.md) with these delegated permissions already chosen:

| Permission | Used for |
|---|---|
| Organization.Read.All | Verify the external tenant |
| Application.Read.All | Check the test app |
| EventListener.Read.All | Check the sign-in flow |
| User.ReadBasic.All | Look up the test customer |
| EventListener.ReadWrite.All | Create the sign-in flow. Turn off **Let this app create the sign-in flow** to leave it out. You still connect here, then create the flow yourself in step 7 |

Your Entra roles still apply. If you already registered this app, choose **I have a client ID**.

If you answered questions before connecting, the wizard shows the tenant's name and asks once whether to use those answers for it.

## 7. Sign-in flow

**Create this flow** opens a review with everything filled in from your answers. You confirm the tenant before anything is created. Existing flows and apps don't change. You can also save the PowerShell script, or choose a flow you already have.

The app checks that sign-up and the sign-in method match your answers. It can't check whether email codes are turned on for the tenant. Look under External Identities → All identity providers.

If the connection doesn't have EventListener.ReadWrite.All, you have two other ways to create the flow:

- **Create it with PowerShell** saves a script with your answers and runs it. You sign in and confirm the tenant there. Then choose **Check again**, and the wizard uses the new flow.
- **Create it in the Entra admin center instead** lists the steps. If only administrators create accounts, you also [turn sign-up off with Microsoft Graph](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-disable-sign-up-user-flow), because the admin center can't.

A Help desk connection can't create flows. Switch to a Full administration registration, or choose an existing flow.

## 8. Test app

**Create it with PowerShell** saves a script and runs it. The script needs PowerShell 7.4 or later and the Microsoft.Graph.Authentication module. It shows what it will do, and you type the tenant's default domain to confirm. It then:

1. Creates **EEID Tools - User Sign-In (Wizard) - *your flow***, for this tenant only, with `http://localhost` and no secret.
2. Turns off assignment, so new customers can use it.
3. Grants admin consent for openid, profile and offline_access, for this app only.
4. Links it to the flow.

Customers in an external tenant can't consent themselves, which is why the script does. Creating the app this way asks for Application.ReadWrite.All, EventListener.ReadWrite.All, Directory.Read.All and DelegatedPermissionGrant.ReadWrite.All in your PowerShell session. This app's own registration doesn't change.

| To do this | Run the saved script |
|---|---|
| Preview without changing anything | without `-Apply` |
| Approve the permissions yourself in Entra | with `-Apply -SkipConsent` |
| Finish a setup that stopped partway | again with `-Apply` |

The script never changes an app that has the same name but different settings.

To use the portal instead, open **Create it in the Entra admin center instead** and follow the steps. An app can be linked to only one flow. See [how to add an app to a user flow](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-user-flow-add-application).

## 9. Try it

**Sign in as a customer** opens your browser. Use an inbox that doesn't belong to an administrator. Registering creates a real account in the tenant. If administrators create the accounts, make a test customer first.

The app checks the [tenant and app in the sign-in](https://learn.microsoft.com/en-us/entra/identity-platform/id-token-claims-reference) and looks up the account's ID. It doesn't save the customer's tokens, and it doesn't show names or email addresses from them. Sign in again with the same account to test a returning customer.

If it fails, check that the test app has admin consent, that the sign-in method is turned on, and that no Conditional Access policy blocks the customer. New settings can take a few minutes.

## 10. Results

Results lists what is still open, what the app verified and what you confirmed. Each second factor you chose stays open, with the place in Entra where you turn it on. The app doesn't check whether you did. **Save summary** writes a text file with tenant, flow and app IDs but no customer details.

A working sign-in doesn't show that a tenant is ready for production. Delete the test app and the test customer when you no longer need them.

## Your progress

Progress is saved for each tenant in `%LOCALAPPDATA%\Patience0\eeid-tools\new-tenant.json`. It contains your answers, confirmed items, and flow and app IDs.

- **Save and exit** leaves the wizard. You return to the same step.
- **Start over** clears the answers for the tenant you see. Without a connection, it clears your offline answers and the tenant you used last. Connections and other tenants stay.
- If you disconnect, finished steps stay finished. Checking or changing something in steps 7 to 9 needs a connection.
