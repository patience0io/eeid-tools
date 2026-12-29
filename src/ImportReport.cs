using System.Text;
using System.Text.Json.Nodes;

namespace Eeid;

internal sealed record NewApp(string Name,string Before,string After,bool Saml)
{
    public string App=>Name;
    public string Old=>Before;
    public string New=>After;
}

// What an import did, and what a person still has to do. Everything here can be saved and handed on.
internal sealed class ImportReport(ConfigPlan plan)
{
    static string Text(JsonNode? node)=>node?.ToString()??"";
    readonly JsonObject source=JsonNode.Parse(plan.Source.Json)!.AsObject();
    IEnumerable<JsonNode> Items(string part)=>(source["setup"]?[part] as JsonArray??[]).OfType<JsonNode>();

    internal ConfigChange[] Open=>[..plan.Rows.Where(r=>r.Picked && r.Result!="Applied")];
    internal int Applied=>plan.Rows.Count(r=>r.Result=="Applied");
    internal ConfigChange[] ByHand=>[..plan.Rows.Where(r=>r.Action=="Manual")];

    internal NewApp[] Apps=>[..Items("applications").Where(a=>plan.Made.ContainsKey("applications:"+Text(a["id"]))).Select(a=>
        new NewApp(Text(a["name"]??a["app"]?["displayName"]),Text(a["id"]),plan.Made["applications:"+Text(a["id"])],Text(a["service"]?["preferredSingleSignOnMode"]).Equals("saml",StringComparison.OrdinalIgnoreCase))).OrderBy(a=>a.Name,StringComparer.CurrentCultureIgnoreCase)];

    IEnumerable<JsonNode> MadeApps=>Items("applications").Where(a=>plan.Made.ContainsKey("applications:"+Text(a["id"])));
    static string Names(IEnumerable<string> names)
    {
        var all=names.Distinct().ToArray();
        return string.Join(", ",all.Take(5))+(all.Length>5?$" and {all.Length-5} more":"");
    }

    internal (string Title,string Detail)[] ToDo()
    {
        List<(string,string)> list=[];
        string Name(JsonNode app)=>Text(app["name"]??app["app"]?["displayName"]);
        if(Open.Length>0)list.Add(("Look at what didn’t work",$"{Names(Open.Select(r=>r.Label))}. Import the same file again when that is solved. It only does what is left."));
        var apps=Apps;
        if(apps.Length>0)list.Add(("Give each app its new client ID",$"Change it, and the tenant ID, in the settings of {Names(apps.Select(a=>a.Name))}."));
        var secrets=MadeApps.Where(a=>a["credentials"] is JsonArray {Count:>0}).Select(Name).ToArray();
        if(secrets.Length>0)list.Add(("Make new secrets and certificates",$"{Names(secrets)} had one. A backup never holds them."));
        var asks=MadeApps.Where(a=>a["app"]?["requiredResourceAccess"] is JsonArray {Count:>0}).Select(Name).ToArray();
        if(asks.Length>0)list.Add(("Approve what the apps may do",$"Give admin consent in Entra for {Names(asks)}."));
        var saml=apps.Where(a=>a.Saml).Select(a=>a.Name).ToArray();
        if(saml.Length>0)list.Add(("Exchange SAML details again",$"{Names(saml)} needs the new sign-in address, issuer and signing certificate of this tenant."));
        var extensions=plan.Rows.Where(r=>r.Area==Areas.Extensions && r.Action=="Create" && r.Result=="Applied" && r.Operation?.Key?.StartsWith("extensions:")==true).Select(r=>r.Setting).ToArray();
        if(extensions.Length>0)list.Add(("Test the custom extensions",$"{Names(extensions)} calls an API that has to accept this tenant."));
        var policies=plan.Rows.Where(r=>r.Result=="Applied" && r.Operation?.Key?.StartsWith("policies:")==true && r.After=="Report-only").Select(r=>r.Setting.Replace("Policy ","")).ToArray();
        if(policies.Length>0)list.Add(("Turn on the MFA policies",$"{Names(policies)} only reports for now. Check who it would affect first."));
        if(ByHand.Length>0)list.Add(("Change this in Entra",string.Join("\n",ByHand.Take(8).Select(r=>r.Label+(r.Note==""?"":". "+r.Note)))+(ByHand.Length>8?$"\nand {ByHand.Length-8} more":"")));
        if(apps.Length>0)list.Add(("Sign in once to every app","Check that customers are recognized. Look at the NameID or the claim that the app uses, such as the email address or an ID of your own."));
        return [..list];
    }

    internal string Save()
    {
        var text=new StringBuilder();
        text.AppendLine($"Import into {plan.Target.TenantName} ({plan.Target.TenantId})").AppendLine($"From a backup of {plan.Source.TenantName}, {plan.Source.Captured.ToLocalTime():d MMM yyyy, HH:mm}").AppendLine($"{Applied} changes done, {Open.Length} not done").AppendLine();
        text.AppendLine("TO DO");
        foreach(var (title,detail) in ToDo())text.AppendLine("[ ] "+title).AppendLine("    "+detail.Replace("\n","\n    ")).AppendLine();
        if(Apps is {Length:>0} apps)
        {
            text.AppendLine("CLIENT IDS");
            foreach(var app in apps)text.AppendLine(app.Name).AppendLine("    old  "+app.Before).AppendLine("    new  "+app.After);
            text.AppendLine();
        }
        text.AppendLine("CHANGES");
        foreach(var row in plan.Rows.Where(r=>r.Result!=""))text.AppendLine($"{row.Result,-12}{row.Section}: {row.Label}{(row.Problem==""?"":" ("+row.Problem+")")}");
        return text.ToString();
    }
}
