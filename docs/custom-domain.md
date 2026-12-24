# Sign in on your own domain

With a custom domain, customers sign in at an address such as `login.contoso.com`. You need one for a [full-page design](branding.md#add-the-full-page) and for [passkeys](sign-in.md#passkeys).

Open **Guides → Sign in on your own domain**. Enter the hostname, the tenant subdomain and the tenant ID. A connected tenant fills in the last two when it can. The guide then gives you the exact values for each step. It changes nothing in Entra, Azure or DNS.

1. **Entra.** Verify the hostname, remove its verification TXT record, and add it as a [custom URL domain](https://learn.microsoft.com/en-us/entra/external-id/customers/how-to-custom-url-domain).
2. **Azure Front Door.** Save `front-door.bicep` and run the Azure CLI commands yourself. The file creates one Front Door Standard profile without caching or firewall rules. [Azure charges](https://azure.microsoft.com/en-us/pricing/details/frontdoor/) start when you deploy it.
3. **DNS.** Add the `_dnsauth` TXT record and the CNAME, and turn off any DNS proxy. Wait until the domain shows **Approved** and has a certificate.
4. **Test.** **Check domain** reads your tenant's public sign-in settings through the new address and names the step that isn't finished. Then test a user flow, and move your apps together.

**Before you move real customers:** open sessions don't move to the new address, so people sign in again. Passkeys only work on the address where they were created.

**To undo it,** move the apps back first. Then delete the CNAME, the Azure resource group and the custom URL domain, in that order.
