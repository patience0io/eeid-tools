# New tenant wizard

The wizard takes you from the first decisions to a test sign-in in a new Microsoft Entra external tenant. Choose **Set up a new one** on the start page, or **Guides → New tenant wizard**.

![Step 4 of the wizard, with the steps on the left and the items to confirm on the right.](images/wizard.png)

It has nine steps in three groups. A step stays locked until the steps before it are done. You can open a locked step to see what it contains.

| Group | Step | Done when |
|---|---|---|
| Decide | 1. User experience | You answered each question |
| | 2. Secure access | You answered each question |
| Prepare the tenant | 3. Create the tenant | You confirm it, or the app is connected to a tenant |
| | 4. Protect admin access | You confirm each item |
| | 5. Connect this app | The app verified the external tenant |
| Build and test | 6. Sign-in flow | The app verified that the flow matches your answers |
| | 7. Test app | The app verified the test app |
| | 8. Try it | A customer signed in |
| | 9. Results | |

Steps 1 to 4 work without a connection. Changing an answer reopens only the steps that depend on it, and the page tells you which ones first.

## 1. User experience

Decide who creates accounts, how customers sign in, and what sign-up asks for. If administrators create the accounts, there is no sign-up form to plan. The answers fill in the sign-in flow in step 6. Customers who sign in with an email code can't use passkeys yet, and [most need a new account](convert-users.md#know-the-risks) if you change them to a password later. See [how to choose an authentication approach](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-choose-authentication-approach).

## 2. Secure access

Say whether the tenant is a lab or for real customers, which second factors customers can use, and who holds the two emergency accounts. A lab can put off the recovery test in step 4.

You can choose several second factors. The list runs from weakest to strongest:

| Second factor | Risk | Cost | Good to know |
|---|---|---|---|
| No second factor yet | High | | Clears the other choices. For real customers, Results keeps it open |
| Email code | Medium | No extra charge | Only for customers who sign in with a password. An email code can't count twice |
| Text message (SMS) | Medium | Paid per text | Needs a linked subscription. Some countries need opt-in |
| Authenticator app | Medium | No extra charge | Customers scan a QR code once, then type a code from the app |
| Passkey | Low | No extra charge | Can't be chosen here. It needs a password account, a custom domain and [a page to manage it](sign-in.md#passkeys) |

This is a decision to record. The wizard doesn't turn anything on. Results lists where to turn on each method in Entra, and links to the [MFA setup](sign-in.md#set-up-mfa). See [multifactor authentication for customers](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-multifactor-authentication-customers). The setup starts in report-only mode, so you can see what a policy would do before anyone is asked.

## 3. Create the tenant

Follow the steps in the Entra admin center, then choose **I've created it**. If you already have an external tenant, skip to the next step. See [how to create an external tenant](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-create-external-tenant-portal).

## 4. Protect admin access

Set up [everyday administrators](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-manage-admin-accounts) and [two emergency accounts](https://learn.microsoft.com/en-us/entra/identity/role-based-access-control/security-emergency-access), then test recovery. The app can't see these, so it marks them **Confirmed by you**. Don't enter passwords or recovery codes.

## 5. Connect this app

**Register and connect** opens the [registration setup](connect.md) with these delegated permissions already chosen:

| Permission | Used for |
|---|---|
| Organization.Read.All | Verify the external tenant |
| Application.Read.All | Check the test app |
| EventListener.Read.All | Check the sign-in flow |
| User.ReadBasic.All | Look up the test customer |
| EventListener.ReadWrite.All | Create the sign-in flow. Turn off **Let this app create the sign-in flow** to leave it out. You still connect here, then create the flow yourself in step 6 |

Your Entra roles still apply. If you already registered this app, choose **I have a client ID**.

If you answered questions before connecting, the wizard shows the tenant's name and asks once whether to use those answers for it.

## 6. Sign-in flow

**Create this flow** opens a review with everything filled in from your answers. You confirm the tenant before anything is created. Existing flows and apps don't change. You can also save the PowerShell script, or choose a flow you already have.

The app checks that sign-up and the sign-in method match your answers. It can't check whether email codes are turned on for the tenant. Look under External Identities → All identity providers.

If the connection doesn't have EventListener.ReadWrite.All, you have two other ways to create the flow:

- **Create it with PowerShell** saves a script with your answers and runs it. You sign in and confirm the tenant there. Then choose **Check again**, and the wizard uses the new flow.
- **Create it in the Entra admin center instead** lists the steps. If only administrators create accounts, you also [turn sign-up off with Microsoft Graph](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-disable-sign-up-user-flow), because the admin center can't.

A Help desk connection can't create flows. Switch to a Full administration registration, or choose an existing flow.

## 7. Test app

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

## 8. Try it

**Sign in as a customer** opens your browser. Use an inbox that doesn't belong to an administrator. Registering creates a real account in the tenant. If administrators create the accounts, make a test customer first.

The app checks the [tenant and app in the sign-in](https://learn.microsoft.com/en-us/entra/identity-platform/id-token-claims-reference) and looks up the account's ID. It doesn't save the customer's tokens, and it doesn't show names or email addresses from them. Sign in again with the same account to test a returning customer.

If it fails, check that the test app has admin consent, that the sign-in method is turned on, and that no Conditional Access policy blocks the customer. New settings can take a few minutes.

## 9. Results

Results lists what is still open, what the app verified and what you confirmed. Each second factor you chose stays open, with the place in Entra where you turn it on. The app doesn't check whether you did. **Save summary** writes a text file with tenant, flow and app IDs but no customer details.

A working sign-in doesn't show that a tenant is ready for production. Delete the test app and the test customer when you no longer need them.

## Your progress

Progress is saved for each tenant in `%LOCALAPPDATA%\Patience0\eeid-tools\new-tenant.json`. It contains your answers, confirmed items, and flow and app IDs.

- **Save and exit** leaves the wizard. You return to the same step.
- **Start over** clears the answers for the tenant you see. Without a connection, it clears your offline answers and the tenant you used last. Connections and other tenants stay.
- If you disconnect, finished steps stay finished. Checking or changing something in steps 6 to 8 needs a connection.
