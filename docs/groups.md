# Groups

Open **Groups** to work with security groups. There are two kinds of work here:

- **Security groups** you change by hand or from a file, one or many at a time: [create groups](#create-groups), and [add or remove members](#add-or-remove-members).
- **Smart groups** that follow user attributes: [build one](#build-a-smart-group), and [approve a large removal](#approve-an-automated-removal).

You can check files and save scripts without connecting.

## Which groups can be changed

Only security groups that live in the cloud and have assigned members. Microsoft 365 groups, mail-enabled groups, synced groups, dynamic groups and groups that can hold Entra roles are refused.

## Create groups

1. **Groups:** choose **One group** and enter a name, or choose **Several groups** and type them or use **Import CSV**. **Save template** gives you the right columns, `DisplayName` and `MailNickname`.
2. Entra also wants a **short name** (the mail nickname), even though the group gets no mailbox. The app suggests one. Use 1 to 64 letters, digits, dots, hyphens or underscores, starting with a letter or digit.
3. **Check** looks for the same names in the tenant. Groups that already exist are left as they are.
4. **Create.** Several groups need the tenant's domain typed first. If one fails or its result is unclear, creation stops.

New groups are empty and have no extra owners. They can take a minute to appear. **Add members** on the last step continues with the new group.

## Add or remove members

1. **Groups:** search for a group and choose it. You can add more than one. Compare the IDs if names repeat.
2. **People:** choose **One person** and search for them, or **A list of people** with a CSV that has an object ID or sign-in email on each row. Object IDs are safer. Try the [sample](../samples/group-members.csv).
3. **Check** shows what happens for each group and person. Nothing is changed until everyone on the list is found.
4. **Add** or **remove.** A list needs the tenant's domain typed first, and removals need an extra tick.

People who already belong, or already don't, are left as they are. Someone can still have access through another group. Only the membership is removed, never the account. **Save the results** writes the outcome of a list to a CSV, without names. **Save as PowerShell** does the same work in a script.

## Build a smart group

![The preview of a smart group: who is added, removed, kept, and who has a blank value.](images/smart-group.png)

Choose **Groups → Build a smart group**. The setup asks one question at a time and changes nothing until you review everyone affected. External tenants don't support dynamic groups, so the app compares profiles with your rule and updates an assigned group.

1. **Start** from an example or a blank rule.

   | Example | Rule |
   | --- | --- |
   | Birthright access | `CustomerType` is Customer, Vendor or Contractor, with one group for each value |
   | Administrative approval | `AdminApproved` is true |
   | Contractor lifecycle | `ContractorActive` and `ContractorApproved` are true, and `ContractorEndDate` is today or later |
   | Organization membership | `OrganizationId` matches, with one group for each organization |
   | Feature or beta access | `BetaApproved` is true |
   | No MFA set up | No passkey, authenticator app or phone number |
   | Passkey set up | Has a passkey |
   | Authenticator app set up | Has an authenticator app |

2. **Group:** choose existing groups or create empty ones. Role, mail-enabled, synced and dynamic groups are refused. For an existing group you confirm that people who don't match are removed. For new groups, the app asks for all the access it needs in one sign-in.
3. **Attributes:** use the ones you have or create the missing ones. The MFA examples skip this step. A custom attribute's name and type can't be changed later. The setup warns when customers can type the value themselves at sign-up.
4. **Conditions:** combine up to eight. Use **Try it on one person** to see why someone matches or doesn't. Nobody has a value for a new custom attribute yet, so choose **Give someone a value first** to set it on an existing user. You see the old and new value before saving, and the rule is checked again afterwards.
5. **Preview:** see who is added, removed, kept, or can't be decided because a value is blank or couldn't be read.
6. **Run** it once now, save it as PowerShell, or keep it updated with [Azure Automation](tenant-automation.md#smart-groups). The app can set that up for you.

### How people are decided

| Person | Result |
| --- | --- |
| Enabled customer who matches | Added or kept |
| Member who doesn't match, including someone added by hand | Removed |
| Member with a blank attribute, or an end date not written like `2026-12-31` | Kept and listed |
| Non-member with a blank attribute | Not added |
| Anyone whose MFA methods can't be read | Nothing changes. Members stay and are listed |
| Administrators and guests from other tenants, disabled accounts | Never added. Existing members follow the rule |
| Apps, devices and nested groups in the group | Never touched |

Text is compared without regard to case or surrounding spaces. Store dates as text, for example `2026-12-31`. The end date is the last day of access, in UTC.

A run stops without changes if the users or members can't be read completely, or if nobody matches the rule. A rule about MFA alone may leave a group empty, because everyone can have set it up. Before writing, the plan is checked again. Additions come before removals. Only the membership is removed, never the account.

### Groups by MFA method

A condition can ask if someone set up **any method**, a **passkey**, an **authenticator app** or a **phone number**. Combine it with attributes, for example vendors without MFA.

- **Email codes don't count.** They work for everyone with an email address, so nobody sets them up. Someone in **No MFA set up** can still [pass MFA with an email code](https://learn.microsoft.com/en-us/entra/external-id/customers/concept-multifactor-authentication-customers).
- **It shows what is set up, not what was used.** Use a report or the sign-in logs to see how people signed in.
- **It takes longer.** Methods are read 20 people at a time, and Microsoft [advises against doing this for every user](https://learn.microsoft.com/en-us/graph/api/authentication-list-methods?view=graph-rest-1.0). Add an attribute to the rule in a large tenant: methods are then only read for people who fit it.
- **It needs more access:** UserAuthenticationMethod.Read.All, and a role such as Authentication Administrator or Global Reader for the person signed in.

People move in and out as they add or remove methods, so **Keep it updated** suits these groups best.

### Rule editor

Choose **Use the rule editor instead** on the first step to work offline, limit a rule to a CSV, or open a saved rule. **Limit to managed CSV** only looks at the people in your file. Removals there need their own tick, and people with a blank value are kept.

## Approve an automated removal

This is only for smart groups that Azure Automation updates on a schedule. The job stops for a group when too many people would be removed. If the removal is expected, someone who can edit the group approves it by adding a tag to the group's description:

```text
[#AllowRemovals:250 until 2026-12-31]
```

The failed job gives the exact text. Paste it in Entra, or use **Groups → Approve an automated removal**, which shows the group's owners, adds the tag after you confirm, and can remove it again. Then run the job again.

- It raises the limit for that group only, until the end of that day (UTC). Every run until then may remove that many people, so keep the date close.
- A mistyped, expired or repeated tag is ignored and the job log says why.
- It never overrides an incomplete read, a missing attribute or a rule nobody matches.
- Anyone who can edit the description can approve, including group owners.

## Permissions

Besides Organization.Read.All:

| Action | Permissions |
| --- | --- |
| Create groups | GroupMember.Read.All to preview, Group.ReadWrite.All to create |
| Change members, or run a smart group | GroupMember.Read.All and User.Read.All to preview, GroupMember.ReadWrite.All to change |
| Use a custom attribute in a rule | Application.Read.All |
| Use an MFA method in a rule | UserAuthenticationMethod.Read.All, and a role such as Authentication Administrator or Global Reader |
| Create a custom attribute | IdentityUserFlow.ReadWrite.All, and the External ID User Flow Attribute Administrator role |
| Give someone a value | User.ReadUpdate.All |
| Approve a removal | GroupMember.Read.All to look up, Group.ReadWrite.All to change the description |

[Saved scripts](powershell.md) use the same permissions and confirmations. They contain group IDs and the rule, so keep them private.
