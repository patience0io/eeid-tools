using System.Text;
using System.Text.RegularExpressions;

namespace Eeid;

// One thing a help desk can do, with the permissions it takes. Usual ones are chosen from the start.
internal sealed record HelpTask(string Id,string Name,string Detail,string[] Scopes,bool Usual,string Role)
{
    // Roles are from the Microsoft Graph pages of each call and the list of built-in roles in Entra.
    internal const string Reader="Directory Readers",Users="User Administrator",Flows="External ID User Flow Administrator";

    static string[] For(Goal goal){var tool=ScriptExport.For(goal);return tool.WriteScope==null?tool.ReadScopes:[..tool.ReadScopes,tool.WriteScope];}

    internal static readonly HelpTask[] All=[
        new("find","Find people","See their details, groups and custom attributes.",["User.Read.All","User.ReadBasic.All","GroupMember.Read.All","Application.Read.All"],true,Reader),
        new("create","Create users","Add one customer or a whole list.",For(Goal.Provision),true,Users),
        new("update","Update users","Change details for one person or many.",For(Goal.Update),true,Users),
        new("groups","Add to and remove from groups","This decides who can use an app.",For(Goal.AddMembers),true,Users),
        new("apps","See apps and test a sign-in","See which groups can use an app, and open it like a customer.",["Application.Read.All"],true,Reader),
        new("switch","Turn sign-in on or off","For one person, for example when an account was taken over.",["User.Read.All","GroupMember.Read.All",SignInSwitch.Permission],false,Users),
        new("convert","Change how they sign in","From a password to an email code. The account stays the same.",
            ["User.Read.All","EventListener.Read.All","IdentityProvider.Read.All","User.ManageIdentities.All","User.ReadUpdate.All"],false,Users+" and "+Flows)];

    internal static HashSet<string> Usually=>All.Where(t=>t.Usual).Select(t=>t.Id).ToHashSet();
    internal static string[] ScopesOf(IReadOnlySet<string> chosen)=>All.Where(t=>chosen.Contains(t.Id)).SelectMany(t=>t.Scopes).Prepend("Organization.Read.All").Distinct().ToArray();

    internal static string Reason(string scope)=>scope switch{
        "Organization.Read.All"=>"check that it is the right tenant",
        "User.Read.All"=>"find people and read their details",
        "User.ReadBasic.All"=>"list people for a report",
        "GroupMember.Read.All"=>"see groups and who is in them",
        "GroupMember.ReadWrite.All"=>"add people to groups and remove them",
        "Application.Read.All"=>"read apps and custom attributes",
        "User.Create"=>"create customer accounts",
        "User.ReadUpdate.All"=>"change people’s details",
        SignInSwitch.Permission=>"turn one person’s sign-in on or off",
        "User.ManageIdentities.All"=>"change how someone signs in",
        "EventListener.Read.All"=>"read user flows, to check that they offer the new way",
        "IdentityProvider.Read.All"=>"read which ways to sign in are set up",
        _=>"used by one of the tasks above"};

    // What each person needs besides the app. The app itself gives nobody a role.
    internal static string Roles(IReadOnlySet<string> chosen)
    {
        var tasks=All.Where(t=>chosen.Contains(t.Id)).ToArray();
        bool change=tasks.Any(t=>t.Role!=Reader);
        return change?$"Each person also needs the Entra role {Users}."+(chosen.Contains("convert")?$" To change how someone signs in, they also need {Flows}.":""):
            $"Each person also needs the Entra role {Reader}.";
    }
}

// The IDs that one person sends to another.
internal sealed record ConnectionDetails(Guid Tenant,Guid Client,string Name)
{
    internal static string Block(string tenantName,Guid tenant,Guid client)=>$"Tenant: {tenantName}\nTenant ID: {tenant}\nClient ID: {client}";

    // Reads a whole message. Only an ID with its label counts, so another ID is never mistaken for one of these.
    internal static ConnectionDetails? Read(string? text)
    {
        if(text is not {Length:>0 and <20000})return null;
        const string id=@"\s*[:=|]?\s*[""'{(]?([0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})";
        Guid One(string label)
        {
            var found=Regex.Matches(text,label+id,RegexOptions.IgnoreCase|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)).Select(m=>Guid.Parse(m.Groups[1].Value)).Distinct().ToArray();
            return found.Length==1?found[0]:Guid.Empty;
        }
        try
        {
            Guid tenant=One(@"(?:directory\s*\(tenant\)|tenant)\s*ID"),client=One(@"(?:application\s*\(client\)|client|application)\s*ID");
            if(tenant==Guid.Empty || client==Guid.Empty || tenant==client)return null;
            var name=Regex.Match(text,@"^[ \t>*-]*Tenant[ \t]*:[ \t]*(\S[^\r\n]{0,99})",RegexOptions.IgnoreCase|RegexOptions.Multiline|RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1));
            return new(tenant,client,name.Success?name.Groups[1].Value.Trim():"");
        }
        catch(RegexMatchTimeoutException){return null;}
    }
}

internal static class HelpMessages
{
    internal const string Site="https://github.com/patience0io/eeid-tools",App="EEID Tools - "+Product.Help,Script="EEID-Register-HelpDesk.ps1";

    static string List(IEnumerable<string> lines)=>string.Join("\n",lines.Select(l=>"- "+l));

    // From someone at the help desk, before there is a registration.
    internal static string Request(IReadOnlySet<string> chosen)
    {
        var tasks=HelpTask.All.Where(t=>chosen.Contains(t.Id));
        var scopes=HelpTask.ScopesOf(chosen);
        return new StringBuilder("Hello,\n\n")
            .Append($"Our help desk would like to use {Product.Name}. It is a free, open source Windows app for looking after customer accounts in Microsoft Entra External ID. Everyone signs in with their own account. The app saves no password or token.\n{Site}\n\n")
            .Append("WHAT WE WANT TO DO\n").Append(List(tasks.Select(t=>t.Name))).Append("\n\n")
            .Append($"WHAT IT NEEDS\nAn app registration in our external tenant, called “{App}”, with these delegated Microsoft Graph permissions:\n")
            .Append(List(scopes.Select(s=>$"{s}: {HelpTask.Reason(s)}"))).Append("\nYour approval applies to the whole tenant. So please also turn on “Assignment required”, and add only our team.\n\n")
            .Append("CHOOSE ONE OF THREE WAYS\n")
            .Append($"1. With the app. Install it, choose {Product.Full} and connect to the tenant. Then open Configuration > Set up help desk access.\n")
            .Append($"2. With the attached script, {Script}. You can read it first. It needs PowerShell 7.4 or later and shows a preview before it changes anything:\n   ./{Script} -TenantId <tenant ID> -Guided\n   Then approve the permissions in Entra, under App registrations > {App} > API permissions.\n")
            .Append("3. By hand in Entra. Create a single-tenant app registration with the name above. Under Authentication, add the platform “Mobile and desktop applications” with the address http://localhost. Add the permissions above and approve them. Then set Assignment required to Yes in its enterprise app, and assign our team.\n\n")
            .Append("ROLES\n").Append(HelpTask.Roles(chosen)).Append("\n\n")
            .Append("WHAT TO SEND BACK\nThe name of the tenant and two IDs. They aren’t secret. The app and the script give you this text to copy:\nTenant: (name)\nTenant ID: (ID)\nClient ID: (ID)\n\nThank you!").ToString();
    }

    // The registration is there, but a tool is missing.
    internal static string More(IReadOnlySet<string> chosen,Tenant tenant,Guid client,string[] missing)=>
        $"Hello,\n\nOur help desk uses {Product.Name}. We would like to use it for this:\n{List(HelpTask.All.Where(t=>chosen.Contains(t.Id)).Select(t=>t.Name))}\n\n"+
        (missing.Length==0?"The app registration already has the permissions for this. Please check our roles.\n\n":"")+HelpTask.Roles(chosen)+
        (missing.Length==0?$"\n\n{ConnectionDetails.Block(tenant.Name,tenant.Id,client)}":"\n\n"+MainWindow.AccessRequest(tenant,client,missing));

    // From the administrator, when everything is ready.
    internal static string Invite(Tenant tenant,Guid client,IReadOnlySet<string> chosen)=>
        $"Hello,\n\nYou can now use {Product.Name} to help our customers.\n\n1. Download and install it: {Site}/releases\n2. Choose {Product.Help} when it asks what you use it for.\n"+
        $"3. Choose Connect a tenant, and paste this whole message.\n4. Sign in with your own account.\n\n{ConnectionDetails.Block(tenant.Name,tenant.Id,client)}\n\n"+
        $"What you can do:\n{List(HelpTask.All.Where(t=>chosen.Contains(t.Id)).Select(t=>t.Name))}\n\n"+
        $"If Microsoft says that you aren’t assigned to the app, ask me to add you to the group “{App} Operators”. {HelpTask.Roles(chosen)}";
}
