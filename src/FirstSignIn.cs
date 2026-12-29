using System.IO;
using System.Text.Json;

namespace Eeid;

// Customers can be offered several. None means no second factor for now.
[Flags]
internal enum SecondFactor { None=0, Sms=1, Email=2, Authenticator=4, All=Sms|Email|Authenticator }

// Answers and confirmations for one tenant. Results of live checks keep only a date, never customer details.
internal sealed class LearningPlan
{
    internal const int LastStep=9;
    public int Step {get;set;}
    // Null means not answered yet.
    public bool? Managed {get;set;}
    public bool? Password {get;set;}
    public bool? Names {get;set;}
    // What apps recognize a customer by, and the custom attribute when it's an ID of their own.
    public PersonKey? Key {get;set;}
    public string KeyName {get;set;}="";
    public bool? Real {get;set;}
    public SecondFactor? Factor {get;set;}
    public bool? TwoHolders {get;set;}
    // The app can't see these, so the person confirms them.
    public bool Created {get;set;}
    public bool Admins {get;set;}
    public bool Emergency {get;set;}
    public bool Recovery {get;set;}
    public bool RecoveryLater {get;set;}
    public Guid Flow {get;set;}
    public Guid App {get;set;}
    public bool Attested {get;set;}
    // The last live result, so finished steps stay finished after disconnecting.
    public bool FlowChecked {get;set;}
    public bool AppChecked {get;set;}
    public DateTimeOffset? TestedAt {get;set;}
    public bool TestedMatch {get;set;}
    public bool TestedAgain {get;set;}
    // The offline answers were offered to this tenant.
    public bool Asked {get;set;}

    internal bool Begun=>Managed!=null || Password!=null || Names!=null || Real!=null || Factor!=null || TwoHolders!=null ||
        Created || Admins || Emergency || Recovery || RecoveryLater || Attested || Flow!=Guid.Empty || App!=Guid.Empty || TestedAt!=null;
    // Sign-up questions only matter when customers fill in a form.
    internal bool Experience=>Managed!=null && Password!=null && (Managed==true || Names!=null);
    internal bool Identity=>Key is {} key && (key!=PersonKey.OwnId || AppIdentity.ValidName(KeyName));
    internal bool Security=>Real!=null && Factor!=null && TwoHolders!=null;
    internal bool Protected=>Admins && Emergency && (Recovery || Real==false && RecoveryLater);
    internal string Method=>Password==true?"Email and password":"Email code";
    internal string Registration=>Managed==true?"Administrators create accounts":"Customers register themselves";
    internal string Form=>Managed==true?"":Names==true?"Email, first and last name":"Email only";

    internal void Select(Guid flow,Guid app=default)
    {
        if(Flow!=flow)FlowChecked=false;
        if(Flow!=flow || App!=app)Untest();
        Flow=flow;
        App=app;
        AppChecked=false;
    }

    // A test only proves the way of signing in that it used.
    internal void ChangeSignIn(bool? managed,bool? password)
    {
        if(Managed==managed && Password==password)return;
        Managed=managed;
        Password=password;
        // An email code can't be the second factor when it is already the first.
        if(password!=true)Allow(SecondFactor.Email,false);
        FlowChecked=AppChecked=false;
        Untest();
    }

    internal bool Allows(SecondFactor factor)=>Factor is {} chosen && chosen.HasFlag(factor);

    // Choosing a method replaces "none", and removing the last one leaves the question open.
    internal void Allow(SecondFactor factor,bool on)
    {
        if(!on && !Allows(factor))return;
        var next=on?(Factor??SecondFactor.None)|factor:Factor!.Value&~factor;
        Factor=next==SecondFactor.None?null:next;
    }

    void Untest()
    {
        TestedAt=null;
        TestedMatch=TestedAgain=Attested=false;
    }

    internal void Record(LabEvidence test)
    {
        TestedAt=test.At;
        TestedMatch=test.DirectoryMatch;
        TestedAgain=test.Repeated;
    }
}

internal sealed class LearningStore
{
    static readonly JsonSerializerOptions Format=new(){WriteIndented=true,AllowDuplicateProperties=false,
        UnmappedMemberHandling=System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow};
    public Dictionary<Guid,LearningPlan> Plans {get;set;}=[];
    // The tenant whose answers are shown while nothing is connected.
    public Guid Last {get;set;}
    internal bool Unavailable {get;private set;}
    string? path;

    internal static LearningStore Open(string path)
    {
        try
        {
            var store=JsonSerializer.Deserialize<LearningStore>(File.ReadAllText(path),Format);
            if(store?.Plans==null || store.Plans.Values.Any(p=>p==null || p.Step is <0 or >LearningPlan.LastStep ||
                p.KeyName==null || p.Key is {} key && (key==PersonKey.None || !Enum.IsDefined(key)) || p.Factor is {} factor && (factor&~SecondFactor.All)!=0))throw new InvalidDataException();
            store.path=path;
            return store;
        }
        catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){return new(){path=path};}
        catch(Exception){return new(){Unavailable=true};}
    }

    internal LearningPlan For(Guid tenant)
    {
        if(!Plans.TryGetValue(tenant,out var plan))Plans[tenant]=plan=new();
        return plan;
    }
    internal void Save()
    {
        if(path==null)return;
        var temp=path+"."+Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temp,JsonSerializer.Serialize(this,Format));
            File.Move(temp,path,true);
            Unavailable=false;
        }
        catch(Exception){Unavailable=true;}
        finally {try{File.Delete(temp);}catch(Exception){}}
    }
}

internal sealed record LabEvidence(Guid Tenant,Guid Flow,Guid Client,Guid Subject,DateTimeOffset At,
    bool DirectoryMatch,bool HasEmail,bool HasName,bool Repeated);

internal sealed record LearningReview(InventoryItem? Flow,InventoryItem? Client,string? FlowIssue,string? AppIssue,LabEvidence? Test)
{
    internal bool Ready=>FlowIssue==null && AppIssue==null;
    internal static LearningReview Assess(LearningPlan plan,Guid tenant,Inventory? data,LabEvidence? test)
    {
        if(tenant==Guid.Empty || data==null || data.Tenant.Id!=tenant)
            return new(null,null,"Connect to the tenant to check the flow.","Connect to the tenant to check the app.",null);
        var flow=data.In(Graph.Flows).FirstOrDefault(i=>Guid.TryParse(i.Id,out var id) && id==plan.Flow);
        var app=data.In(Graph.Apps).FirstOrDefault(i=>Guid.TryParse(i.Id,out var id) && id==plan.App);
        string? flowIssue=data.Issues.ContainsKey(Graph.Flows)?"The app can’t read user flows. It needs EventListener.Read.All and a role that can see them.":
            flow==null?plan.Flow==Guid.Empty?"Create a flow, or choose one you already have.":"The flow you used before isn’t in this tenant. Choose another one.":
            flow.Fields.GetValueOrDefault("Sign-up allowed")!=(plan.Managed==true?"false":"true")?
                plan.Managed==true?"This flow lets customers sign up. You chose that administrators create the accounts.":"Sign-up is turned off in this flow. You chose that customers register themselves.":
            !flow.ProviderKeys.Contains(plan.Password==true?FlowSpec.Password:FlowSpec.Otp)?
                $"This flow doesn’t offer {plan.Method.ToLowerInvariant()}. Choose another flow, or check its identity providers in Entra.":null;
        string? appIssue=data.Issues.ContainsKey(Graph.Apps)?"The app can’t read app registrations. It needs Application.Read.All and a role that can see them.":
            app==null?plan.App==Guid.Empty?"No test app is linked to this flow yet.":"The test app you used before isn’t in this tenant.":
            flow==null || !flow.Related.Contains(app) || app.Related.Count(x=>x.Area==Graph.Flows)!=1?
                "Link the test app to this user flow, and to no other.":
            app.SystemApp || app.DesktopClient || app.Kind is not ("OIDC" or AppKind.None or AppKind.Unreported)?
                "This app can’t be used for the test. Create a separate one.":
            app.Fields.GetValueOrDefault("Enabled")!="true" || app.Fields.GetValueOrDefault("Audience")!="AzureADMyOrg"?
                "The test app must be turned on and limited to this tenant.":
            app.Fields.GetValueOrDefault("Assignment required")!="false"?
                "This app requires assignment, which stops new customers. Use a separate test app with assignment off.":
            !app.LabRedirect?"Add http://localhost to the test app under Mobile and desktop applications.":
            !app.LabScopes?"The test app should ask only for openid, profile and offline_access.":null;
        if(flowIssue!=null || appIssue!=null || test?.Tenant!=tenant || test.Flow!=plan.Flow ||
            test.Client!=plan.App || test.Subject==Guid.Empty || test.At<data.ReadAt)test=null;
        return new(flow,app,flowIssue,appIssue,test);
    }

    internal enum Outcome { Open, Manual, Verified }

    // What the app checked, what the person confirmed, and what is left.
    internal (Outcome Status,string Detail)[] Findings(LearningPlan plan,Guid tenant,MfaVerdict? mfa=null)
    {
        List<(Outcome,string)> list=[];
        void Add(bool done,Outcome status,string yes,string no)=>list.Add(done?(status,yes):(Outcome.Open,no));
        static string On(DateTimeOffset at)=>at.ToLocalTime().ToString("d MMM yyyy, HH:mm");

        Add(tenant!=Guid.Empty,Outcome.Verified,"Connected to an external tenant","Connect this app to the tenant.");
        Add(FlowIssue==null || Flow==null && plan.FlowChecked,Outcome.Verified,"The sign-in flow matches your answers",FlowIssue??"");
        Add(Ready || Client==null && plan.FlowChecked && plan.AppChecked,Outcome.Verified,"The test app is linked to the flow and set up safely",AppIssue??FlowIssue??"");
        Add(plan.TestedAt!=null,Outcome.Verified,"A customer signed in on "+(plan.TestedAt is {} at?On(at):""),"Sign in as a customer.");
        if(plan.TestedAt!=null)
        {
            Add(plan.TestedMatch,Outcome.Verified,"The customer’s account exists in the tenant","Look up the customer’s account in the tenant.");
            Add(plan.TestedAgain,Outcome.Verified,"The same customer signed in again","Sign in again with the same account, as a returning customer would.");
        }
        Add(plan.Experience,Outcome.Manual,string.Join(" · ",new[]{plan.Registration,plan.Method,plan.Form}.Where(t=>t!="")),"Answer the questions in User experience.");
        if(plan.Password==false)list.Add((Outcome.Manual,"Email codes: no passkeys yet, and a change to passwords later needs new accounts for most customers"));
        if(!plan.Identity)list.Add((Outcome.Open,"Answer the question in Customer ID."));
        else if(!AppIdentity.Decided(plan.Key))list.Add((Outcome.Open,"Decide what your apps recognize a customer by, before customers use them."));
        else list.AddRange([(Outcome.Manual,"Your apps recognize a customer by "+AppIdentity.Spoken(plan.Key,plan.KeyName)),(Outcome.Open,plan.Key==PersonKey.OwnId?
            $"Create the attribute {plan.KeyName}, give everyone an ID, and send it to each app.":$"In SAML apps, choose {AppIdentity.Spoken(plan.Key,"")} as the NameID. Otherwise they get the username (UPN).")]);
        if(plan.Real!=null)list.Add((Outcome.Manual,plan.Real==true?"This tenant is for real customers":"This tenant is a lab"));
        Add(plan.Admins,Outcome.Manual,"Everyday administrators are set up","Set up everyday administrators.");
        Add(plan.Emergency,Outcome.Manual,"Two emergency accounts exist","Create two emergency accounts.");
        if(plan.TwoHolders==false)list.Add((Outcome.Open,"Decide who holds the two emergency accounts."));
        Add(plan.Recovery,Outcome.Manual,"Recovery was tested with both emergency accounts",
            plan.Real==false && plan.RecoveryLater?"Test recovery. You put this off for the lab.":"Test recovery with both emergency accounts.");
        if(plan.TestedAt!=null)Add(plan.Attested,Outcome.Manual,plan.Managed==true?"The test used an account created beforehand":"The test included a new registration",
            plan.Managed==true?"Confirm that you used an account created beforehand.":"Confirm that you registered a new customer.");
        // The wizard records the decision. Entra is where the methods and the policy are turned on.
        if(plan.Allows(SecondFactor.Email))list.Add((Outcome.Open,"Turn on email codes as a second factor "+Methods+" → Email OTP."));
        if(plan.Allows(SecondFactor.Sms))list.Add((Outcome.Open,"Turn on text messages "+Methods+" → SMS. This needs a linked subscription."));
        if(plan.Allows(SecondFactor.Authenticator))
            list.Add((Outcome.Open,"Turn on authenticator apps "+Methods+" → Microsoft Authenticator, with OTP allowed, and Third-party software OATH tokens."));
        // Policy names are typed by administrators, so keep them out of links and bold text.
        string live=mfa is null or {Answer:MfaAnswer.Unknown}?"":string.Concat($"{mfa.Title}. {mfa.Detail}".Where(c=>!"*[]".Contains(c)));
        if(plan.Factor is {} chosen && chosen!=SecondFactor.None)
            list.Add(mfa?.Answer==MfaAnswer.Required?(Outcome.Verified,live.Replace("this app","the test app")):
                (Outcome.Open,"Require the second factor with a Conditional Access policy. Start it in report-only mode."+(live==""?"":" Now: "+live.Replace("this app","the test app"))));
        else if(mfa?.Answer==MfaAnswer.Required)list.Add((Outcome.Open,"You chose no second factor, but a policy asks for one. "+live.Replace("this app","the test app")));
        if(plan is {Real:true,Factor:SecondFactor.None})list.Add((Outcome.Open,"Choose a second factor before real customers sign in."));
        return [..list];
    }

    const string Methods="in Entra under Authentication methods";
    internal const string Limit="A successful test sign-in doesn’t mean the tenant is ready for real customers. Review policies, consent, monitoring and cleanup separately.";
    internal string Summary(LearningPlan plan,Guid tenant,DateTimeOffset? readAt,MfaVerdict? mfa=null)=>
        string.Join(Environment.NewLine,new[]{Product.Name+" · New tenant wizard",DateTimeOffset.UtcNow.ToString("u"),
            "External tenant · "+tenant,"Last read (UTC) · "+(readAt?.ToString("u")??"not connected"),
            "Flow ID · "+plan.Flow,"Test app (client) ID · "+plan.App,""}
            .Concat(Findings(plan,tenant,mfa).Select(f=>(f.Status==Outcome.Manual?"Confirmed by you":f.Status.ToString())+" · "+f.Detail))
            .Append("").Append(Limit));
}
