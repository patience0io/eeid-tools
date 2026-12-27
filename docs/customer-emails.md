# Customer emails

**Email your customers** writes a good-looking email in your colors, for a list of people or everyone in a group. Write your own, or start from an example. It opens from **Users → Email customers**, and from the last step of **Create users**, because Entra sends nothing when you create an account.

![The Message step: the text on the left, and the finished email with its steps and button on the right](images/email.png)

| Step | What you do |
| --- | --- |
| **Email** | Choose **Create your own**, one of your templates or an example |
| **People** | Supply the list, or select a group. Skipped after **Create users** |
| **Look** | Organization, who can help, a color and a logo. Your app's name and address only if the email uses them |
| **Message** | Change any word, next to a preview in light and dark |
| **Send** | Copy it, open your mail app, or send it from a mailbox |

## What to send

**Create your own** starts with a greeting and nothing else. Only a subject and a message are required. Add a title, a button to any `https://` page, the steps to sign in or a closing note if you want them.

| Example | For |
| --- | --- |
| **Welcome** | New customers. Has the steps to sign in |
| **New way to sign in** | After you change how people sign in. Has the steps too |
| **Announcement** | Something new in your service |
| **Planned maintenance** | When your app is down |

Choose **Save template** to use an email again. Your templates, and what you entered for each tenant, stay on this computer in `%LOCALAPPDATA%\Patience0\eeid-tools\emails.json`. Customers' addresses are never saved there.

- `{name}`, `{email}`, `{app}`, `{address}`, `{company}` and `{support}` are filled in for each person. Someone without a name gets "Hello," instead.
- An email with a gap, such as `[day, time and time zone]`, can't be sent. The step says what is missing.
- The steps to sign in follow the account: a password, an email code, a work account or another account such as Google. You're only asked how people sign in if the email shows the steps and you typed the list.
- A web address in the message becomes a link.
- Nothing in the email is loaded from the web, and it doesn't track anyone.

## Who gets it

- **I'll supply the list:** one address on each line. `Alex Rivera <alex@example.org>` adds a name. To try it out, enter only your own address.
- **Select a group:** everyone in a security group of the tenant you're connected to, such as a [smart group](groups.md) for contractors. The app fills in their names and addresses, and shows who gets the email before you go on. It reads the group once, when you choose it.

Some members of a group are left out, each with the reason:

| Reason | Why |
| --- | --- |
| **Sign-in is turned off** | The account is disabled |
| **No email address** | The account has only a username |
| **Not a customer account** | An account of the directory itself, such as an administrator |
| **A group inside this group** | Only direct members are read. Send to that group separately |
| **Same address** | Two accounts share it, so it gets one email |

A group needs GroupMember.Read.All and User.Read.All. A list needs no permission.

## Ways to send

| Way | Good for | What to know |
| --- | --- | --- |
| **Copy it** | A few people | Paste it into Outlook, Gmail or another mail program. It keeps its colors and button, but not the logo |
| **Open your mail app** | A few people | A new email opens with the address and subject. Press **Ctrl+V** in the message |
| **Microsoft 365 mailbox** | Many people | Each customer gets their own email with their name. Needs an app registration, once |
| **Another mail server** | Many people, without Microsoft 365 | The same, with a user name and password (SMTP) |

With the first two, one email goes to everyone. If it shows the steps to sign in, there is one for each way of signing in. Put the addresses in **Bcc**, so nobody sees the others.

### Microsoft 365 mailbox

The mailbox belongs to **your own organization's tenant**, not to the customer tenant, which has no mailboxes. That tenant needs a small app registration.

1. Enter your organization's domain.
2. If you have no registration yet, open **No app registration yet?** and choose **Create it with PowerShell**. It shows what it will do, and you type the domain to confirm. The IDs come back by themselves.
3. Choose **Sign in to the mailbox**. The first time, Microsoft asks you to approve sending mail. Some organizations let only administrators do that.

The script creates **EEID Tools - Customer emails**: for one tenant, with `http://localhost` and no secret. It has two delegated permissions, Mail.Send and Mail.Send.Shared, so it can only send as the person who signed in. It can't read mail.

**To send from another address,** such as a shared mailbox, enter it under **Send as another address**. You need [Send As or Send on behalf](https://learn.microsoft.com/en-us/graph/outlook-send-mail-from-other-user) rights for it in Exchange.

### Another mail server

Enter the server, port, user name, password and the address to send from. Port 587 with STARTTLS is supported, port 465 isn't. The connection is always encrypted. The password stays in memory until you close the app or use another tenant, and is never saved. Many providers want an app password here.

For Microsoft 365 use the mailbox option instead. Microsoft is [turning off passwords for SMTP](https://techcommunity.microsoft.com/blog/exchange/updated-exchange-online-smtp-auth-basic-authentication-deprecation-timeline/4489835).

### Save your setups

Once a mailbox or server is ready, give it a name under **Use this setup again later?** and choose **Save setup**. You can save several, such as a support mailbox and a shop server. They are listed first the next time, and only ask you to sign in or to enter the password.

A setup holds addresses, the server and IDs. It never holds a password or a sign-in. Choose it to rename, change or delete it.

## Sending

Choose **Send a test** first, and look at it on a phone too. **Send** then names the sender, the subject and the number of people, and asks once more.

The app waits about two seconds between emails, because [Exchange Online allows 30 a minute](https://learn.microsoft.com/en-us/defender-office-365/outbound-spam-sending-limits-troubleshoot). So 100 emails take about four minutes. Keep the app open.

| Result | Meaning |
| --- | --- |
| **Sent** | The mail server took it. A wrong address comes back to your mailbox later |
| **Failed** | Nothing was sent. **Send the missing one** tries again |
| **Unsure** | The answer got lost, so it may have arrived. The app never repeats it. Look in **Sent items** |
| **Not sent** | You stopped, or a limit was reached, before its turn |

These emails are for people who expect to hear from you, such as new customers. The app isn't made for marketing, and has no way to unsubscribe.
