namespace Eeid;

// The questions the filter pane asks about apps. Within one question any pick counts. Across questions all must match.
internal static class AppFilters
{
    internal const string Status="Status",Type="Sign-in type",Flow="User flow",Theme="Theme",Mfa="MFA",Assigned="Assignment required",Keys="Certificates and secrets",Api="API permissions",Owner="Owner";
    internal const string NoFlow="No user flow",NoTheme="No theme of its own",Expired="Expired",Expiring="Expires within 30 days",Microsoft="Microsoft";
    internal static readonly string[] Names=[Status,Type,Flow,Theme,Mfa,Assigned,Keys,Api,Owner];

    static readonly Dictionary<string,string[]> Known=new(){
        [Status]=["Enabled","Disabled"],[Type]=["OIDC","SAML","Other",AppKind.None],[Flow]=[NoFlow],[Theme]=[NoTheme],
        [Mfa]=["Required","Some sign-ins","Might be required","Report-only","Not guaranteed","Not required"],
        [Assigned]=["Yes","No"],[Keys]=[Expired,Expiring,"OK","None"],[Api]=["Application","Delegated only","None"],
        [Owner]=["This tenant","Another publisher",Microsoft,"EEID Tools"]};

    static string? Switch(InventoryItem app,string field,string on,string off)=>app.Fields.GetValueOrDefault(field) switch{"true"=>on,"false"=>off,_=>null};

    // The answers one app gives to a question. Nothing when Entra didn't say.
    internal static string[] Answers(string name,InventoryItem app,Func<InventoryItem,MfaAnswer?> mfa)
    {
        string? one=name switch{
            Status=>app.Deactivated?"Deactivated":Switch(app,"Enabled","Enabled","Disabled"),
            Type=>app.ExtensionStore?null:app.Kind is "OIDC" or "SAML" or AppKind.None or AppKind.Unreported?app.Kind:"Other",
            Mfa=>app.SystemApp?null:mfa(app) switch{MfaAnswer.Required=>"Required",MfaAnswer.Partly=>"Some sign-ins",MfaAnswer.Possible=>"Might be required",MfaAnswer.ReportOnly=>"Report-only",
                MfaAnswer.NotGuaranteed=>"Not guaranteed",MfaAnswer.No=>"Not required",_=>null},
            Assigned=>Switch(app,"Assignment required","Yes","No"),
            Api=>app.SystemApp?null:app.Parts.Permissions.Length==0?"None":app.Parts.Permissions.Any(p=>p.Application)?"Application":"Delegated only",
            Owner=>MainWindow.OwnerOf(app),
            _=>null};
        if(name==Flow)return app.SystemApp?[]:AppKind.Flows(app.Fields) is {Length:>0} flows?flows:app.Fields.GetValueOrDefault("User flows")=="Unavailable"?[]:[NoFlow];
        if(name==Theme)return app.SystemApp?[]:app.Fields.GetValueOrDefault("Theme") switch{null or "" or "Unavailable"=>[],"None listed"=>[NoTheme],var own=>own.Split('\n')};
        if(name==Keys)
        {
            var keys=app.Parts.Credentials;
            return app.SystemApp?[]:keys.Length==0?["None"]:[..new[]{keys.Any(c=>c.Expired)?Expired:"",keys.Any(c=>c.Soon)?Expiring:""}.Where(t=>t!="").DefaultIfEmpty("OK")];
        }
        return one==null?[]:[one];
    }

    // Microsoft apps are left out until someone asks for them.
    internal static bool Match(InventoryItem app,IReadOnlyDictionary<string,HashSet<string>> picked,Func<InventoryItem,MfaAnswer?> mfa,string skip="")
    {
        if(skip!=Owner && app.SystemApp && !(picked.TryGetValue(Owner,out var owners) && owners.Contains(Microsoft)))return false;
        return picked.Where(p=>p.Key!=skip && p.Value.Count>0).All(p=>Answers(p.Key,app,mfa).Any(p.Value.Contains));
    }

    // Every choice for one question, with how many apps it would show next to the other picks.
    internal static (string Choice,int Count)[] Choices(string name,InventoryItem[] apps,IReadOnlyDictionary<string,HashSet<string>> picked,Func<InventoryItem,MfaAnswer?> mfa,IEnumerable<string>? more=null)
    {
        var counts=apps.Where(a=>Match(a,picked,mfa,name)).SelectMany(a=>Answers(name,a,mfa)).GroupBy(t=>t).ToDictionary(g=>g.Key,g=>g.Count());
        // Answers outside the usual list, such as an unknown owner, appear only when an app gives them.
        return [..Known[name].Concat(more??[]).Concat(apps.SelectMany(a=>Answers(name,a,mfa))).Distinct().Select(c=>(c,counts.GetValueOrDefault(c)))];
    }

    internal static int Urgency(InventoryItem app)=>app.Alerts.Any(a=>a.Look==nameof(Tone.Bad))?0:app.Alerts.Length>0?1:2;
}
