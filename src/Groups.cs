using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Eeid;

public record GroupSpec(string Name,string Alias)
{
    public static GroupSpec[] FromCsv(Import file)
    {
        int name=file.Column("DisplayName"), alias=file.Column("MailNickname");
        if (alias<0) alias=file.Column("Alias");
        if (name<0 || alias<0)
            throw new InvalidDataException("Use DisplayName and MailNickname headers. Download the template for an example.");
        return file.Records.Select(r=>new GroupSpec(r[name].Trim(),r[alias].Trim())).ToArray();
    }

    // "Customer Support" becomes "customer-support". Names without Latin letters need a short name typed.
    internal static string Suggest(string name)
    {
        var plain=string.Concat(name.Normalize(System.Text.NormalizationForm.FormD).Where(c=>char.GetUnicodeCategory(c)!=System.Globalization.UnicodeCategory.NonSpacingMark));
        var alias=Regex.Replace(plain.ToLowerInvariant(),"[^a-z0-9]+","-").Trim('-');
        return alias.Length>64?alias[..64].TrimEnd('-'):alias;
    }
}

public record SmartCondition(UpdateField Field,string Operator,string Value)
{
    internal static readonly string[] Operators=["Equals","Not equal","Present","Today or later","Before today"];
    internal static Func<DateOnly> Today=()=>DateOnly.FromDateTime(DateTime.UtcNow);
    internal static bool TakesValue(string comparison)=>comparison is "Equals" or "Not equal";
    bool ComparesDate=>Operator is "Today or later" or "Before today";
    internal bool Mfa=>MfaFacts.Is(Field.Name);

    public void Validate()
    {
        if(Field!=null && !string.IsNullOrEmpty(Field.Name) && Mfa)
        {
            if(Field.Type!="Boolean" || Operator!="Equals" || Field.Parse(Value??"") is not bool)throw new InvalidDataException("Choose if the MFA method is set up or not.");
            return;
        }
        if(Field==null || string.IsNullOrEmpty(Field.Name) || !Field.Supported || !Operators.Contains(Operator) || ComparesDate && Field.Type!="String" ||
            (TakesValue(Operator) && (string.IsNullOrWhiteSpace(Value) || Field.Parse(Value)==null)))
            throw new InvalidDataException("Check the attribute, comparison and value type for each condition.");
    }
    internal string Current(JsonElement user)=>user.TryGetProperty(Field.Name,out var raw) && raw.ValueKind!=JsonValueKind.Null?raw.ToString().Trim():"";

    // Null means it can't be decided: the value is blank, or isn't a date such as 2026-12-31.
    public bool? Test(JsonElement user)
    {
        if(!user.TryGetProperty(Field.Name,out var raw) || raw.ValueKind==JsonValueKind.Null || string.IsNullOrWhiteSpace(raw.ToString()))return null;
        object actual=Field.Type switch {
            "String"=>raw.GetString()!.Trim(), "Integer"=>raw.GetInt32(), "Boolean"=>raw.GetBoolean(),
            _=>throw new InvalidDataException()
        };
        if(Operator=="Present")return true;
        if(ComparesDate)
        {
            if(!DateOnly.TryParseExact((string)actual,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var date))return null;
            return Operator=="Before today"?date<Today():date>=Today();
        }
        var expected=Field.Parse(Value);
        bool same=actual is string s ? string.Equals(s,(string?)expected,StringComparison.OrdinalIgnoreCase) : actual.Equals(expected);
        return Operator=="Equals"?same:!same;
    }
    public object ForScript()=>new{Attribute=Field.Name,Field.Type,Operator,
        App=Field.Extension ? Field.AppId.ToString() : null,Expected=TakesValue(Operator)?Field.Parse(Value):null};
}

// One rule can fill several groups when only the first value differs.
public record GroupValue(Guid Group,string Value);

public record GroupRequest(Goal Mode, Guid GroupId = default, GroupSpec[]? Definitions = null,
    Import? File = null, int Column = -1, bool ById = true, UpdateField? Attribute = null,
    string Expected = "", bool Prune = false, Guid[]? AdditionalGroups = null,
    string Operator="Equals", SmartCondition[]? More=null, bool Any=false, int Limit=100, GroupValue[]? Values=null)
{
    public SmartCondition[] Conditions=>Attribute==null?[]:[new(Attribute,Operator,Expected),..More??[]];
    public bool? Matches(JsonElement user)
    {
        // Someone who fails on their profile is outside, whatever their MFA. It isn't even read for them.
        if(!Any && UsesMfa && !OnlyMfa && Profile.Matches(user) is var first and not true)return first;
        var answers=Conditions.Select(c=>c.Test(user)).ToArray();
        if(Any && answers.Contains(true))return true;
        if(answers.Contains(null))return null;
        return answers.All(a=>a==true);
    }
    internal bool UsesMfa=>Conditions.Any(c=>c.Mfa);
    // Everyone can have set up MFA, so a rule about nothing else may leave a group empty.
    internal bool OnlyMfa=>UsesMfa && Conditions.All(c=>c.Mfa);
    GroupRequest Profile=>Conditions.Where(c=>!c.Mfa).ToArray() is var rest?this with{Attribute=rest[0].Field,Operator=rest[0].Operator,Expected=rest[0].Value,More=rest[1..],Values=null}:this;
    // MFA is read one person at a time, so only when it decides something.
    internal bool NeedsMfa(JsonElement user)=>UsesMfa && (OnlyMfa || Profile.Matches(user)==true!=Any);
    public Guid[] Targets => Values!=null ? Values.Select(v=>v.Group).ToArray() : [GroupId,..AdditionalGroups ?? []];
    // The rule for one group.
    public GroupRequest For(Guid target)=>Values==null ? this with {GroupId=target} : this with {GroupId=target,Expected=Values.Single(v=>v.Group==target).Value,Values=null};
    internal string Why(JsonElement user,bool member)
    {
        string Show(SmartCondition c)=>c.Mfa?MfaFacts.Say(c.Field.Name,c.Current(user)):Plain(c);
        string Name(SmartCondition c)=>c.Field.Extension?c.Field.Name[43..]:c.Field.Name;
        string Plain(SmartCondition c)=>c.Current(user) is {Length:>0} now?Name(c)+" is "+(now.Length>40?now[..40]+"…":now):Name(c)+" is blank";
        bool blank=Matches(user)==null;
        var failed=Conditions.Where(c=>blank?c.Test(user)==null && (!c.Mfa || NeedsMfa(user)):c.Test(user)==false).Select(Show).Distinct();
        return string.Join(", ",failed)+(blank?member?" · kept":" · not added":"");
    }
    public bool Removes => Mode == Goal.RemoveMembers || Prune;

    public GroupRow[] Validate()
    {
        if (ScriptExport.For(Mode).Input != ScriptInput.Group) throw new InvalidDataException("Select a group operation.");
        if (AdditionalGroups is {Length:>0} && (Mode is not (Goal.AddMembers or Goal.RemoveMembers) ||
            AdditionalGroups.Contains(Guid.Empty) || Targets.Distinct().Count()!=Targets.Length))
            throw new InvalidDataException("Choose distinct group IDs. Multiple targets are available for adding or removing members.");
        if (Prune && Mode != Goal.Reconcile)
            throw new InvalidDataException("Automatic removals are only available for smart groups.");
        if (Values != null && (Mode != Goal.Reconcile || File != null || Operator != "Equals" || Values.Length is <1 or >20 || Values[0].Group != GroupId ||
            Values.Any(v=>v.Group==Guid.Empty || string.IsNullOrWhiteSpace(v.Value)) || Values.Select(v=>v.Group).Distinct().Count()!=Values.Length ||
            Values.Select(v=>v.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=Values.Length))
            throw new InvalidDataException("Give each group its own value. Use up to 20 groups.");
        if (Mode == Goal.CreateGroup)
        {
            if (Definitions is not { Length: > 0 }) throw new InvalidDataException("Add at least one security group.");
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var aliases=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return Definitions.Select((spec,i)=>{
                if (string.IsNullOrWhiteSpace(spec.Name) || spec.Name!=spec.Name.Trim() ||
                    spec.Name.Length>256 || spec.Name.Any(char.IsControl))
                    throw new InvalidDataException($"Row {i+1} needs a display name of 1–256 characters without control characters.");
                if (!Regex.IsMatch(spec.Alias, @"\A[A-Za-z0-9][A-Za-z0-9_.-]{0,63}\z"))
                    throw new InvalidDataException($"Row {i+1} needs a 1–64 character alias starting with a letter or digit. Use letters, digits, dots, underscores or hyphens.");
                if (!names.Add(spec.Name) || !aliases.Add(spec.Alias))
                    throw new InvalidDataException($"Row {i+1} repeats a name or alias. Keep one row per group.");
                return new GroupRow(i+1,null,spec.Name,"Create",spec.Alias);
            }).ToArray();
        }
        if (GroupId == Guid.Empty) throw new InvalidDataException("Select a security group or enter its object ID.");
        if (Mode == Goal.Reconcile)
        {
            if(Conditions.Length is <1 or >8 || Limit is <1 or >10000)
                throw new InvalidDataException("Choose 1–8 conditions and a limit from 1 to 10,000 changes.");
            foreach(var target in Targets)foreach(var c in For(target).Conditions)c.Validate();
            if (File == null) return [];
        }
        if (File == null || Column < 0 || Column >= File.Headers.Length)
            throw new InvalidDataException("Choose a CSV and its user ID or sign-in email column.");
        var emails = ById ? null : File.Map(Column,-1,assess:true);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return File.Records.Select((fields,i) =>
        {
            var key = fields[Column].Trim();
            Guid? id = null;
            if (ById)
            {
                if (!Guid.TryParse(key,out var parsed) || parsed == Guid.Empty)
                    throw new InvalidDataException($"Invalid user object ID in record {i+1}.");
                id = parsed;
                key = parsed.ToString();
            }
            else if (emails![i].Status == "Invalid") throw new InvalidDataException($"Invalid sign-in email in record {i+1}.");
            if (!seen.Add(key)) throw new InvalidDataException($"Duplicate match key in record {i+1}. Keep one row per user.");
            return new GroupRow(i+1,id,key,"Unchecked","");
        }).ToArray();
    }
}

public record GroupRow(int Record, Guid? Id, string Label, string Action, string Detail, string Status="Preview",
    Guid? TargetId=null,string TargetName="",bool Member=false)
{
    public bool Changes => Action is "Add" or "Remove" or "Create";
}

public record GroupPlan(GroupRequest Request, Guid Tenant, string Name, GroupRow[] Rows)
{
    public bool ExceedsLimit=>Request.Mode==Goal.Reconcile && Rows.Count(r=>r.Changes)>Request.Limit;
    // Removing everyone usually means the attribute is wrong, so it is never treated as a normal change.
    public GroupRow? Emptied => Request.Mode==Goal.Reconcile && Request.File==null && !Request.OnlyMfa ? Rows.GroupBy(r=>r.TargetId)
        .Where(g=>g.Any(r=>r.Action=="Remove") && !g.Any(r=>r.Action is "Add" or "Keep")).Select(g=>g.First()).FirstOrDefault() : null;
    public bool CanApply => !ExceedsLimit && Emptied==null && Rows.Any(r => r.Changes) && !Rows.Any(r => r.Action == "Unresolved");
    public string Summary => Request.Mode==Goal.Reconcile ? string.Join("   •   ",new[]{"Add","Keep","Remove","Skip","Unknown","Unresolved"}.Select(a=>$"{a} {Rows.Count(r=>r.Action==a)}")) + (ExceedsLimit?"   •   Limit exceeded":"") : Request.Mode == Goal.CreateGroup ?
        $"Create {Rows.Count(r=>r.Changes)}   •   Blocked {Rows.Count(r=>!r.Changes)}" :
        $"Add {Rows.Count(r=>r.Action=="Add")}   •   Remove {Rows.Count(r=>r.Action=="Remove")}   •   No action {Rows.Count(r=>!r.Changes)}";
}

public sealed class Groups(Graph graph)
{
    internal const string TargetFields="id,displayName,description,securityEnabled,mailEnabled,groupTypes,onPremisesSyncEnabled,isAssignableToRole";
    internal static bool Manageable(JsonElement group) =>
        group.TryGetProperty("securityEnabled",out var security) && security.ValueKind==JsonValueKind.True &&
        group.TryGetProperty("mailEnabled",out var mail) && mail.ValueKind==JsonValueKind.False &&
        group.TryGetProperty("groupTypes",out var types) && types.ValueKind==JsonValueKind.Array && types.GetArrayLength()==0 &&
        group.TryGetProperty("onPremisesSyncEnabled",out var sync) && sync.ValueKind==JsonValueKind.Null &&
        group.TryGetProperty("isAssignableToRole",out var role) && role.ValueKind is JsonValueKind.Null or JsonValueKind.False;

    public async Task<GroupPlan> Preview(GroupRequest request, Action<int,int> progress, CancellationToken ct, bool apply = false)
    {
        var input = request.Validate();
        await graph.GroupAccess(request,apply,ct);
        if (request.Mode == Goal.CreateGroup)
        {
            await Runner.Waves<GroupRow>(input,_=>true,async row=>
            {
                var spec=request.Definitions![row.Record-1];
                string filter = $"displayName eq '{spec.Name.Replace("'","''")}' or mailNickname eq '{spec.Alias}'";
                await foreach (var item in graph.Pages("groups?$select=id&$filter="+Uri.EscapeDataString(filter),ct))
                    return (row with { Id=item.GetProperty("id").GetGuid(), Action="Blocked" },null);
                return (row,null);
            },progress,ct);
            ct.ThrowIfCancellationRequested();
            return new(request,graph.Tenant.Id,input.Length==1 ? input[0].Label : $"{input.Length:N0} security groups",input);
        }

        if (request.Mode == Goal.Reconcile && request.File == null) return await Scan(request,progress,ct);
        var (name,members,_)=await ReadTarget(request.GroupId,ct);
        var fields = new HashSet<string>{"displayName"};
        foreach(var c in request.Conditions.Where(c=>!c.Mfa))fields.Add(c.Field.Name);
        await Runner.Waves<GroupRow>(input, _ => true, async row =>
        {
            try
            {
                var id = row.Id ?? await graph.FindEmail(row.Label, ct);
                if (id != null)
                {
                    var user = await graph.Profile(id.Value,fields,ct);
                    if (user.GetProperty("id").GetGuid() == id && request.NeedsMfa(user))
                        user = MfaFacts.Add(user,(await graph.ReadMfa([id.Value],(_,_)=>{},ct))[id.Value]);
                    if (user.GetProperty("id").GetGuid() == id)
                        return (Decide(request,user,row.Record,members),null);
                }
            }
            catch (GraphError e) when (e.Status is 429 or 408 or >= 500)
            {
                return (row with { Action="Unresolved",Detail="Retry preview" },e.Wait ?? TimeSpan.Zero);
            }
            catch (GraphError e) when (e.Status is 404 or 409) { }
            return (row with { Action="Unresolved",Detail="No unique user match" },null);
        },progress,ct);
        ct.ThrowIfCancellationRequested();
        if (input.Where(r=>r.Id.HasValue).GroupBy(r=>r.Id).Any(g=>g.Count()>1))
            throw new InvalidDataException("Multiple rows resolve to the same user. Check identities and retry.");
        var rows=input.Select(row=>row with {TargetId=request.GroupId,TargetName=name}).ToList();
        foreach (var target in request.AdditionalGroups ?? [])
        {
            var (otherName,otherMembers,_)=await ReadTarget(target,ct);
            foreach (var row in input)
            {
                var next=row with {TargetId=target,TargetName=otherName};
                rows.Add(row.Action=="Unresolved" ? next : Membership(next,request.Mode,otherMembers.Contains(row.Id!.Value)));
            }
        }
        return new(request,graph.Tenant.Id,request.Targets.Length==1 ? name : $"{request.Targets.Length} security groups",rows.ToArray());
    }

    // Reads everyone once and decides for each group. Any incomplete list stops the preview.
    async Task<GroupPlan> Scan(GroupRequest request,Action<int,int> progress,CancellationToken ct)
    {
        List<(GroupRequest Rule,string Name,HashSet<Guid> Members,HashSet<Guid> People,List<GroupRow> Rows)> targets=[];
        foreach(var id in request.Targets)
        {
            var (name,members,people)=await ReadTarget(id,ct);
            targets.Add((request.For(id),name,members,people,[]));
        }
        var fields=request.Conditions.Where(c=>!c.Mfa).Select(c=>c.Field.Name).Prepend("displayName").Distinct();
        var seen=new HashSet<Guid>();
        List<JsonElement> waiting=[];
        // Only customers are added. When removing, everyone already in the group is checked.
        bool Counts(HashSet<Guid> members,JsonElement user)=>IsCustomer(user) || request.Prune && members.Contains(user.GetProperty("id").GetGuid());
        void Settle(JsonElement user)
        {
            foreach(var target in targets.Where(t=>Counts(t.Members,user)))
                target.Rows.Add(Decide(target.Rule,user,0,target.Members) with{TargetId=target.Rule.GroupId,TargetName=target.Name});
        }
        await foreach(var user in graph.Pages("users?$select=id,accountEnabled,userType,identities,"+string.Join(",",fields)+"&$top=500",ct))
        {
            var id=user.GetProperty("id").GetGuid();
            if(!seen.Add(id))throw new InvalidDataException("The user list changed while it was read. Preview again.");
            if(request.UsesMfa && targets.Any(t=>Counts(t.Members,user) && t.Rule.NeedsMfa(user)))waiting.Add(user.Clone());
            else Settle(user);
            if(seen.Count%500==0)progress(seen.Count,0);
        }
        if(waiting.Count>0)
        {
            var mfa=await graph.ReadMfa([..waiting.Select(u=>u.GetProperty("id").GetGuid())],progress,ct);
            foreach(var user in waiting)Settle(MfaFacts.Add(user,mfa[user.GetProperty("id").GetGuid()]));
        }
        ct.ThrowIfCancellationRequested();
        if(request.Prune && targets.Any(t=>!t.People.IsSubsetOf(seen)))
            throw new InvalidDataException("Some group members were missing from the user list. Nothing was decided. Preview again.");
        return new(request,graph.Tenant.Id,targets.Count==1?targets[0].Name:$"{targets.Count} security groups",targets.SelectMany(t=>t.Rows.OrderBy(r=>r.Id)).ToArray());
    }

    // Enabled people with a customer sign-in. Administrators and guests from other tenants are not customers.
    internal static bool IsCustomer(JsonElement user)=>user.GetProperty("accountEnabled").ValueKind==JsonValueKind.True &&
        user.GetProperty("userType").ValueKind==JsonValueKind.String && user.GetProperty("userType").GetString()=="Member" && HasCustomerSignIn(user);
    internal static bool HasCustomerSignIn(JsonElement user)=>user.GetProperty("identities").EnumerateArray().Any(i=>
        i.GetProperty("signInType").GetString() is "emailAddress" or "userName" || i.GetProperty("signInType").GetString()=="federated" &&
        !(i.TryGetProperty("issuer",out var issuer) && issuer.GetString() is "ExternalAzureAD" or "MicrosoftAccount"));

    // Shows how the rule treats one person before anything runs.
    internal async Task<PersonCheck?> Explain(GroupRequest request,string key,CancellationToken ct)
    {
        await graph.GroupAccess(request,false,ct);
        var id=await graph.OnePerson(key,ct);
        if(id==null)return null;
        var fields=request.Conditions.Where(c=>!c.Mfa).Select(c=>c.Field.Name).Concat(["displayName","accountEnabled","userType","identities"]).Distinct();
        JsonElement user;
        try{user=await graph.Profile(id.Value,fields,ct);}
        catch(GraphError e) when(e.Status==404){return null;}
        if(user.GetProperty("id").GetGuid()!=id)return null;
        if(request.UsesMfa)user=MfaFacts.Add(user,(await graph.ReadMfa([id.Value],(_,_)=>{},ct))[id.Value]);
        var shared=request.Values==null?request.Conditions:request.Conditions.Skip(1);
        return new(user.GetProperty("displayName").GetString()??id.ToString()!,IsCustomer(user),
            request.Targets.Select(t=>(t,request.For(t).Matches(user))).ToArray(),
            shared.Select(c=>(c,c.Current(user),c.Test(user))).ToArray(),request.Values==null?null:request.Conditions[0].Current(user));
    }

    internal async Task<GroupDetails[]> Describe(IEnumerable<Guid> ids,CancellationToken ct,bool owners=false)
    {
        await graph.GroupAccess(new(Goal.AddMembers),false,ct);
        List<GroupDetails> found=[];
        foreach(var id in ids)
        {
            var (name,members,_)=await ReadTarget(id,ct);
            var group=await graph.GroupRead($"groups/{id}?$select=id,description",ct);
            found.Add(new(id,name,group.TryGetProperty("description",out var text)?text.GetString()??"":"",members.Count,owners?await graph.GroupOwners(id,ct):[]));
        }
        return found.ToArray();
    }

    async Task<(string Name,HashSet<Guid> Members,HashSet<Guid> People)> ReadTarget(Guid id,CancellationToken ct)
    {
        var group = await graph.GroupRead($"groups/{id}?$select={TargetFields}",ct);
        if (group.GetProperty("id").GetGuid() != id || !Manageable(group))
            throw new InvalidDataException("Choose a cloud-only, assigned security group without mail or role assignment.");
        var name = group.GetProperty("displayName").GetString();
        if (string.IsNullOrWhiteSpace(name)) throw new InvalidDataException("Unable to verify the group name.");
        HashSet<Guid> members=[],people=[];
        await foreach (var item in graph.Pages($"groups/{id}/members?$select=id",ct))
        {
            var member=item.GetProperty("id").GetGuid();
            if (!members.Add(member)) throw new InvalidDataException("Membership changed during paging. Preview again.");
            if (item.TryGetProperty("@odata.type",out var type) && type.GetString()=="#microsoft.graph.user") people.Add(member);
        }
        return (name,members,people);
    }

    static GroupRow Membership(GroupRow row,Goal mode,bool present)=>row with {
        Action=mode==Goal.RemoveMembers ? (present ? "Remove" : "Absent") : (present ? "Keep" : "Add"),
        Detail=present ? "Direct member" : "Not a direct member"
    };

    static GroupRow Decide(GroupRequest request, JsonElement user, int record, HashSet<Guid> members)
    {
        var id = user.GetProperty("id").GetGuid();
        var present = members.Contains(id);
        var label = user.GetProperty("displayName").GetString() ?? id.ToString();
        var baseline=Membership(new(record,id,label,"",""),request.Mode,present);
        var action=baseline.Action;
        var detail=baseline.Detail;
        if (request.Mode == Goal.Reconcile)
        {
            if(request.Matches(user) is not bool match)return new(record,id,label,"Unknown",request.Why(user,present),Member:present);
            if (!match) action = present && request.Prune ? "Remove" : "Skip";
            detail = match ? "Matches rule" : request.Why(user,present);
        }
        return new(record,id,label,action,detail,Member:present);
    }

    // Compare what would be written. Unrelated customers and profile edits must not cancel an approved plan.
    static IEnumerable<(string,int,Guid?,Guid?,string,string)> Writes(GroupPlan plan) => plan.Rows.Where(r=>r.Changes)
        .Select(r=>(r.Action,r.Record,r.TargetId,r.Id,r.Action=="Create" ? r.Label : "",r.Action=="Create" ? r.Detail : ""));

    public async Task Apply(GroupPlan plan, Action<int,int> progress, CancellationToken ct)
    {
        if (!plan.CanApply || plan.Rows.Any(r=>r.Status!="Preview")) throw new InvalidDataException("Run a new preview.");
        var fresh = await Preview(plan.Request,progress,ct,true);
        if (plan.Tenant != fresh.Tenant || plan.Name != fresh.Name || !Writes(plan).SequenceEqual(Writes(fresh)))
            throw new InvalidDataException("The group, users or actions changed. Run a new preview.");
        var rows = plan.Rows;
        var order = Enumerable.Range(0,rows.Length).Where(i=>rows[i].Changes).OrderBy(i=>rows[i].Action=="Remove").ToArray();
        foreach (var i in order) rows[i] = rows[i] with { Status="Not run" };
        for (int i=0; i<rows.Length; i++)
            if (!rows[i].Changes) rows[i] = rows[i] with { Status="Skipped" };
        int done = 0;
        foreach (var i in order)
        {
            if (ct.IsCancellationRequested) break;
            var row = rows[i];
            try
            {
                if (row.Action == "Create") row = row with { Id=await graph.CreateSecurityGroup(new(row.Label,row.Detail),ct) };
                else await graph.ChangeMember(row.TargetId!.Value,row.Id!.Value,row.Action=="Remove",ct);
                rows[i] = row with { Status="Completed" };
                progress(++done,order.Length);
            }
            catch (NotSentException) { break; }
            catch (GraphError e) when (e.Status is >=400 and <500 and not 408)
            {
                rows[i] = row with { Status=$"Failed {e.Status}" };
                break;
            }
            catch (Exception)
            {
                rows[i] = row with { Status="Unknown" };
                break;
            }
        }
    }
}

internal sealed record PersonCheck(string Name,bool Customer,(Guid Group,bool? Match)[] Groups,(SmartCondition Condition,string Value,bool? Ok)[] Parts,string? GroupValue);
