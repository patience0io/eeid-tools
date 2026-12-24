using System.Text.Json;

namespace Eeid;

internal enum MfaAnswer { Unknown, Required, Partly, Possible, ReportOnly, NotGuaranteed, No }

// One Conditional Access policy that asks for MFA, read for one app. Covers is null when only Entra can decide.
internal sealed record MfaRule(string Name,string State,bool? Covers,string Scope,bool Everyone,string People,string Except,string[] Limits,bool Optional)
{
    // Enough on its own to make every customer pass MFA in this app.
    internal bool Full=>Covers==true && Everyone && Limits.Length==0 && !Optional;
    internal string Catch=>string.Join(", ",new[]{Everyone?"":"only for "+People,Limits.Length==0?"":"only for "+string.Join(" and ",Limits),
        Optional?"another control is accepted instead of MFA":""}.Where(t=>t!=""));

    internal static string[] List(JsonElement parent,string name)=>parent.ValueKind==JsonValueKind.Object && parent.TryGetProperty(name,out var items) && items.ValueKind==JsonValueKind.Array?
        items.EnumerateArray().Select(v=>v.GetString()??"").Where(v=>v!="").ToArray():[];
    internal static JsonElement Part(JsonElement parent,string name)=>parent.ValueKind==JsonValueKind.Object && parent.TryGetProperty(name,out var item)?item:default;
    internal static string Text(JsonElement parent,string name)=>Part(parent,name) is {ValueKind:JsonValueKind.String} item?item.GetString()!:"";
    static bool Has(string[] items,string value)=>items.Contains(value,StringComparer.OrdinalIgnoreCase);
    static string Count(int count,string one)=>count==0?"":count==1?"1 "+one:$"{count} {one}s";
    static string Join(params string[] parts)=>string.Join(", ",parts.Where(p=>p!=""));

    // Null when the policy has nothing to do with MFA for people.
    internal static MfaRule? Read(JsonElement policy,Guid app)
    {
        var grant=Part(policy,"grantControls");
        var controls=List(grant,"builtInControls");
        var strength=Part(grant,"authenticationStrength");
        // A custom strength can allow a single factor. Graph says whether it counts as MFA.
        bool strong=strength.ValueKind==JsonValueKind.Object && Text(strength,"requirementsSatisfied")!="none";
        if(!Has(controls,"mfa") && !strong)return null;
        var when=Part(policy,"conditions");
        if(List(Part(when,"clientApplications"),"includeServicePrincipals").Length>0)return null;
        var others=controls.Count(c=>c!="mfa")+List(grant,"termsOfUse").Length+List(grant,"customAuthenticationFactors").Length+(strength.ValueKind==JsonValueKind.Object && !strong?1:0);
        bool optional=others>0 && Text(grant,"operator")=="OR";

        var apps=Part(when,"applications");
        string[] include=List(apps,"includeApplications"),exclude=List(apps,"excludeApplications");
        bool Names(string[] ids)=>ids.Any(i=>Guid.TryParse(i,out var id) && id==app);
        var filter=Part(apps,"applicationFilter");
        string mode=filter.ValueKind!=JsonValueKind.Object?"":Text(filter,"mode")=="exclude"?"exclude":"include";
        (bool? covers,string scope)=Names(exclude)?((bool?)false,"This app is excluded"):Names(include)?(true,"Names this app"):
            mode!=""?(null,mode=="exclude"?"All resources, minus an app filter":"Uses an app filter"):
            Has(include,"All")?(true,"All resources"):
            List(apps,"includeAuthenticationContextClassReferences").Length>0?(null,"Only when an app asks for a stronger sign-in"):
            List(apps,"includeUserActions").Length>0?(false,"Only when people register security details or devices"):(false,"Other apps");

        var who=Part(when,"users");
        string[] users=List(who,"includeUsers"),left=List(who,"excludeUsers");
        bool everyone=Has(users,"All");
        int People(string[] ids)=>ids.Count(i=>Guid.TryParse(i,out _));
        bool Guests(string[] ids,string part)=>Has(ids,"GuestsOrExternalUsers") || Part(who,part).ValueKind==JsonValueKind.Object;
        string people=everyone?"everyone":Join(Count(People(users),"account"),Count(List(who,"includeGroups").Length,"group"),
            Count(List(who,"includeRoles").Length,"administrator role"),Guests(users,"includeGuestsOrExternalUsers")?"guests":"");
        if(people=="")(covers,scope,people)=(false,"Applies to nobody","nobody");
        string except=Join(Count(People(left),"account"),Count(List(who,"excludeGroups").Length,"group"),
            Count(List(who,"excludeRoles").Length,"administrator role"),Guests(left,"excludeGuestsOrExternalUsers")?"guests":"");

        List<string> limits=[];
        var clients=List(when,"clientAppTypes");
        bool web=Has(clients,"browser"),native=Has(clients,"mobileAppsAndDesktopClients");
        if(clients.Length>0 && !Has(clients,"all") && !(web && native))limits.Add(web?"browsers":native?"mobile and desktop apps":"older sign-in protocols");
        var platforms=Part(when,"platforms");
        if(platforms.ValueKind==JsonValueKind.Object && (!Has(List(platforms,"includePlatforms"),"all") || List(platforms,"excludePlatforms").Length>0))limits.Add("certain device platforms");
        var places=Part(when,"locations");
        if(places.ValueKind==JsonValueKind.Object && (!Has(List(places,"includeLocations"),"All") || List(places,"excludeLocations").Length>0))limits.Add("certain locations");
        if(List(when,"signInRiskLevels").Length>0)limits.Add("risky sign-ins");
        if(List(when,"userRiskLevels").Length>0)limits.Add("risky users");
        if(Part(when,"insiderRiskLevels") is {ValueKind:JsonValueKind.String or JsonValueKind.Array} insider && !(insider.ValueKind==JsonValueKind.Array && insider.GetArrayLength()==0))limits.Add("insider risk");
        if(Part(Part(when,"devices"),"deviceFilter").ValueKind==JsonValueKind.Object)limits.Add("devices that match a filter");
        if(Part(when,"authenticationFlows").ValueKind==JsonValueKind.Object)limits.Add("certain sign-in flows");

        string state=Text(policy,"state") switch{"enabled"=>"On","enabledForReportingButNotEnforced"=>"Report only","disabled"=>"Off",_=>"Unknown"};
        return new(Text(policy,"displayName") is {Length:>0} name?name:"Unnamed policy",state,covers,scope,everyone,people,except,[..limits],optional);
    }
}

// The answer for one app, in words an app owner can act on.
internal sealed record MfaVerdict(MfaAnswer Answer,string Title,string Detail,MfaRule[] Rules)
{
    // The same answer in a few words, for a chip.
    internal (string Text,Tone Tone) Chip=>Answer switch{
        MfaAnswer.Required=>("Required",Tone.Good),MfaAnswer.Partly=>("Some sign-ins",Tone.Warn),MfaAnswer.Possible=>("Might be required",Tone.Warn),
        MfaAnswer.ReportOnly=>("Report-only",Tone.Warn),MfaAnswer.NotGuaranteed=>("Not guaranteed",Tone.Warn),MfaAnswer.No=>("Not required",Tone.Warn),_=>("Couldn’t be read",Tone.Plain)};

    internal static readonly MfaVerdict Unread=new(MfaAnswer.Unknown,"The policies couldn’t be read","Allow Policy.Read.All and use an account that can view Conditional Access, such as Security Reader.",[]);

    const string DefaultsOn="Security defaults protect admins and may ask other users at times, but don’t rely on them for customers.";

    // Security defaults are null when they couldn't be read.
    internal static MfaVerdict For(IEnumerable<JsonElement> policies,Guid app,bool? defaults=null)
    {
        var rules=policies.Select(p=>MfaRule.Read(p,app)).OfType<MfaRule>().ToArray();
        var on=rules.Where(r=>r.State=="On").ToArray();
        static string Quote(MfaRule rule)=>$"“{rule.Name}”";
        MfaVerdict Say(MfaAnswer answer,string title,string detail)=>new(answer,title,detail,rules);

        // Prefer the policy with the fewest exceptions.
        if(on.Where(r=>r.Full).OrderBy(r=>r.Except!="").ThenBy(r=>r.Scope=="All resources").FirstOrDefault() is {} full)
            return Say(MfaAnswer.Required,"MFA is required for this app",Quote(full)+(full.Scope=="All resources"?" covers every app in the tenant.":" names this app.")+
                (full.Except==""?" Nobody is excluded.":$" It excludes {full.Except}. Check that only emergency accounts are left out."));
        if(on.Where(r=>r.Covers==true).ToArray() is {Length:>0} some)
            return Say(MfaAnswer.Partly,"MFA is required for some sign-ins",string.Join(" ",some.Take(3).Select(r=>$"{Quote(r)}: {r.Catch}."))+" Other sign-ins don’t need MFA.");
        if(on.FirstOrDefault(r=>r.Covers==null) is {} maybe)
            return Say(MfaAnswer.Possible,"MFA might be required",maybe.Scope.StartsWith("Only when")?$"{Quote(maybe)} applies only when an app asks for a stronger sign-in. Check whether this app does.":
                $"{Quote(maybe)} chooses apps with a filter on security attributes. Open the policy in Entra to see if this app matches.");
        if(rules.FirstOrDefault(r=>r.State=="Report only" && r.Covers!=false) is {} watching)
            return Say(MfaAnswer.ReportOnly,"MFA isn’t enforced yet",$"{Quote(watching)} covers this app in report-only mode. It records what would happen, but doesn’t ask anyone for MFA."+(defaults==true?" Security defaults are still on.":""));
        string why=rules.FirstOrDefault(r=>r.State=="On" && r.Scope=="This app is excluded") is {} excluded?$"{Quote(excluded)} excludes this app.":
            rules.FirstOrDefault(r=>r.State=="Off" && r.Covers!=false) is {} off?$"{Quote(off)} would cover it, but the policy is off.":
            rules.Length==0?"No Conditional Access policy asks for it.":"The MFA policies in this tenant target other apps or people.";
        return defaults==true?Say(MfaAnswer.NotGuaranteed,"MFA isn’t guaranteed for this app",why+" "+DefaultsOn):
            defaults==false?Say(MfaAnswer.No,"Nothing requires MFA for this app",rules.Length==0?"No policy asks for it, and security defaults are off.":why+" Security defaults are off."):
            Say(MfaAnswer.No,"No policy requires MFA for this app",why+" Security defaults couldn’t be checked.");
    }

    // MFA is asked for, but customers have no way to pass it.
    internal string? Blocked(MethodEvidence[] methods,bool emailCodes)
    {
        return Answer is MfaAnswer.Required or MfaAnswer.Partly?Gap(methods,emailCodes):null;
    }

    // Why customers of an app couldn't pass MFA. Null when they can, or when the methods couldn't be read.
    internal static string? Gap(MethodEvidence[] methods,bool emailCodes)
    {
        var usable=methods.Where(m=>!m.Name.StartsWith("Passkeys")).ToArray();
        if(usable.Length==0 || usable.Any(m=>m.State=="unverified"))return null;
        var ready=usable.Where(m=>m.State.StartsWith("enabled")).Select(m=>m.Name).ToArray();
        return ready.Length==0?"No second factor is turned on, so customers can’t finish signing in. Turn one on in Entra under Authentication methods.":
            emailCodes && ready is ["Email OTP"]?"Customers of this app sign in with an email code, and only email codes are turned on. An email code can’t count twice. Turn on SMS or an authenticator app.":null;
    }
}
