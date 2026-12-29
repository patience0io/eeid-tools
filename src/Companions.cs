using System.Text.RegularExpressions;

namespace Eeid;

// Two separate open source projects that start where this app stops. Their public names are only written here.
internal sealed record Companion(string Name,string Repository,string Question,GuideStep[] Steps,string Lead,string Tip)
{
    internal string Url=>"https://github.com/patience0io/"+Repository;

    internal static readonly Companion Portal=new("Account Portal","eeid-tools-account-portal","Let customers manage their own account",[
        new("\uE77B","Customers edit their own profile",
            "You choose which fields they see. They see their groups too, but can’t change them."),
        new("\uE8D7","They add and remove passkeys",
            "Microsoft has no built-in page for this. It needs accounts with a password, MFA and your own sign-in domain."),
        new("\uE7BA","Don’t base access on what customers can edit",
            "With profile editing on, they can also change fields you hide, such as job title and country."),
        new("\uE9F5","Try it on your computer first",
            "Follow its lab guide with a test tenant. You need Node.js 22.12 or later. It includes templates to host it in Azure.")],
        "You host and update it.","It’s free, open source and separate from this app. Hosting it in Azure has its own costs.");

    internal static readonly Companion Tester=new("SSO Test App","eeid-tools-sso-test-app","See what a sign-in really sends to an app",[
        new("\uE8A1","Read the result in plain words",
            "It shows who signed in, whether MFA was used and every claim. Tokens are read in your browser."),
        new("\uE756","Set it up with one command",
            "It registers its two apps in Entra, asks who may sign in, and opens at https://localhost:3000."),
        new("\uE774","Test OIDC and SAML",
            "Under Apps, Test user sign-in fills in the command for your tenant and user flow."),
        new("\uE753","Share it, or remove it",
            "Another command puts it on the web with Azure’s free plan. One more removes everything again.")],
        "Use test customers only.","Tokens contain personal data. Remove the test app when you’re done.");

    // SSO Test App registers itself with these names, one of each per tenant.
    internal const string Own="EEID Tools - SSO Test App (OIDC ",OwnSaml="EEID Tools - SSO Test App (SAML ";
    // Up to version 1.1.0 this app registered it, once per user flow.
    internal const string Validation="EEID Tools - User Sign-In (OIDC) - ";
    // Small apps this app sets up itself: one for the new tenant wizard, one that only shows the sign-in pages.
    internal const string Lab="EEID Tools - User Sign-In (Wizard) - ",Pages="EEID Tools - User Sign-In (Preview) - ",PagesEnd="https://localhost";
    // Names from version 1.0.0 and its previews. Apps that already exist keep working.
    internal const string OldValidation="EEID Tools - User Flow Validation - ",OldPages="EEID Tools - Sign-in Preview - ";
    internal static bool IsPages(string? name)=>name!=null && (name.StartsWith(Pages,StringComparison.Ordinal) || name.StartsWith(OldPages,StringComparison.Ordinal));
    // Every app that is only there to try a sign-in, also from the test app's own scripts.
    internal static bool IsTestApp(string name)=>Archive.Setup.TestApp(name);
    internal const string LocalAddress="https://localhost:3000";
    internal static bool IsOwn(string? name)=>name!=null && (name.StartsWith(Own,StringComparison.Ordinal) || name.StartsWith(OwnSaml,StringComparison.Ordinal));
    internal static bool IsTester(string? name)=>name!=null && (name.StartsWith(Validation,StringComparison.Ordinal) || name.StartsWith(OldValidation,StringComparison.Ordinal) || name.StartsWith(Own,StringComparison.Ordinal));

    // The test app signs in at the root of its address. Entra compares it exactly, so it's always written the same way.
    internal static string? TestAddress(string? text)
    {
        var value=(text??"").Trim().TrimEnd('/').ToLowerInvariant()+"/";
        return value.Length<=256 && Regex.IsMatch(value,@"\A(?:https://(?:[a-z0-9](?:[a-z0-9-]*[a-z0-9])?\.)+[a-z0-9](?:[a-z0-9-]*[a-z0-9])?|https?://localhost)(?::[1-9][0-9]{0,4})?/\z") &&
            Uri.TryCreate(value,UriKind.Absolute,out _)?value:null;
    }
}
