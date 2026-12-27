using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Eeid;

internal record AppRole(Guid Id,string Name);
internal record AppGrant(string Id,Guid Principal,string Type,string Name,Guid Role,string RoleName)
{
    public string Label=>$"{Name}   ·   {RoleName}";
}
internal enum AccessAction { Open, Require, Assign, Unassign, TurnOff, TurnOn }

internal record AccessState(Guid Tenant,Guid Client,Guid Enterprise,string Name,bool Required,bool Enabled,
    AppRole[] Roles,AppGrant[] Grants)
{
    internal AppGrant[] GroupGrants=>Grants.Where(g=>g.Type=="Group").ToArray();
    internal int People=>Grants.Where(g=>g.Type=="User").Select(g=>g.Principal).Distinct().Count();
    internal string Summary=>$"{(Required?"Assignment required":"Anyone in the directory")}   ·   Groups  {GroupGrants.Select(g=>g.Principal).Distinct().Count()}   ·   Direct users  {People}";
    // Assignment IDs are opaque strings, not directory object GUIDs. Export a
    // digest of the reviewed set so scripts can reject changes without listing users.
    internal string Stamp=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join("\n",Grants.Select(g=>g.Id).Order(StringComparer.Ordinal)))));

    internal AccessChange Plan(AccessAction action,Guid group=default,Guid role=default,string? assignment=null)
    {
        if(action is AccessAction.TurnOff or AccessAction.TurnOn)
            return Enabled==(action==AccessAction.TurnOff)?new(this,action):throw new InvalidDataException($"Sign-in to this app is already {(Enabled?"on":"off")}.");
        if(!Enabled)throw new InvalidDataException("Sign-in to this app is off. Turn it on before you change who has access.");
        if(action is AccessAction.Open or AccessAction.Require)
        {
            if(Required==(action==AccessAction.Require))throw new InvalidDataException("This setting is already in effect.");
            if(!Required && !Grants.Any(g=>g.Type is "Group" or "User"))
                throw new InvalidDataException("Assign a group or a user before restricting sign-in.");
            return new(this,action);
        }
        if(action==AccessAction.Unassign)
        {
            var grant=GroupGrants.SingleOrDefault(g=>g.Id==assignment)
                ?? throw new InvalidDataException("Choose an existing group assignment.");
            if(Required && !Grants.Any(g=>g.Id!=assignment && g.Type is "User" or "Group"))
                throw new InvalidDataException("Add replacement access before removing the last user or group assignment.");
            return new(this,action,grant.Principal,grant.Role,grant.Id,grant.Name,grant.RoleName);
        }
        if(action!=AccessAction.Assign || group==Guid.Empty)throw new InvalidDataException("Select a security group.");
        if(GroupGrants.Any(g=>g.Principal==group && g.Role==role))throw new InvalidDataException("This group already has that role.");
        var selected=Roles.SingleOrDefault(r=>r.Id==role)??throw new InvalidDataException("Select an enabled user role.");
        return new(this,action,group,role,RoleName:selected.Name);
    }
}

internal record AccessChange(AccessState Before,AccessAction Action,Guid Group=default,Guid Role=default,
    string? Assignment=null,string? GroupName=null,string? RoleName=null,string? TesterName=null)
{
    // Turning sign-in on or off concerns the whole app, not who is assigned to it.
    internal bool Power=>Action is AccessAction.TurnOff or AccessAction.TurnOn;
    internal string Scope=>Power || Action is AccessAction.Open or AccessAction.Require ? "Application.ReadWrite.All":"AppRoleAssignment.ReadWrite.All";
    internal string Script()
    {
        string read="'Organization.Read.All','Application.Read.All'"+(Action==AccessAction.Assign?",'GroupMember.Read.All'":"");
        var tester=Convert.ToBase64String(Encoding.UTF8.GetBytes(TesterName??""));
        var input=$"$testerName=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{tester}'))\n$enterprise=[guid]'{Before.Enterprise}'\n$target=[guid]'{Before.Client}'\n$group=[guid]'{Group}'\n$role=[guid]'{Role}'\n"+
            $"$action='{Action}'\n$required=${Before.Required}\n$stamp='{Before.Stamp}'\n"+
            "if ($ValidateOnly) { Write-Host 'Reviewed access plan for' $target; return }";
        return ScriptExport.Template("Session").Replace("@TITLE@","Application access")
            .Replace("@USAGE@",@".\EEID-ApplicationAccess.ps1 -TenantId <tenant> -ClientId <operator app> [-Apply]")
            .Replace("@GUIDANCE@","Preview first. Apply requires the external tenant domain.")
            .Replace("@TENANT@",Before.Tenant.ToString()).Replace("@PARAMETERS@","    [switch]$Apply,")
            .Replace("@INPUT@",input).Replace("@SCOPES@",read)
            .Replace("@WRITE_SCOPE@","if ($Apply) { $scopes += '"+Scope+"' }")
            .Replace("@OPERATION@",ScriptExport.Template("GroupRead")+"\n"+ScriptExport.Template("ApplicationAccess"))
            .ReplaceLineEndings(Environment.NewLine);
    }
    internal string Preview=>Action switch {
        AccessAction.TurnOff=>"Sign-in on → Sign-in off\nNobody can sign in to this app, including administrators. People who are already signed in can stay in until their token or the app’s own session ends.\nSettings, assignments and secrets stay as they are.",
        AccessAction.TurnOn=>"Sign-in off → Sign-in on\n"+(Before.Required?"People and groups that are assigned to the app can sign in again.":"Anyone in the directory can sign in again, subject to other policies."),
        AccessAction.Open=>"Require assignment → Anyone in the directory\nUnassigned users can sign in, subject to other policies. Existing roles stay assigned.",
        AccessAction.Require=>"Anyone in the directory → Require assignment\nUnassigned users can lose access. Verify group members and direct assignments first.",
        AccessAction.Assign=>$"Assign {GroupName} to {RoleName}\nGroup   {Group}\nRole   {Role}\nDirect members receive this role. "+(Before.Required?"Other assignments stay in place.":"Sign-in stays open until you require assignment."),
        _=>$"Remove {RoleName} from {GroupName}\nGroup   {Group}\nRole   {Role}\nMembers may lose access. The group and its membership stay intact."
    };
}

public sealed partial class Graph
{
    internal async Task<AccessState> ReadAccess(Guid enterprise,Guid client,CancellationToken ct,AccessChange? change=null)
    {
        if(enterprise==Guid.Empty || client==Guid.Empty)throw new InvalidDataException();
        List<string> scopes=["Organization.Read.All","Application.Read.All"];
        if(change!=null)
        {
            if(change.Before.Tenant!=expected || change.Before.Client!=client || change.Before.Enterprise!=enterprise ||
                client==ConnectedClient)throw new InvalidDataException("Reconnect with a different administrative client.");
            scopes.Add(change.Scope);
            if(change.Action==AccessAction.Assign)scopes.Add("GroupMember.Read.All");
        }
        if(authorize!=null)await authorize(scopes.ToArray(),ct);
        await VerifyTenant(ct);
        string path=$"servicePrincipals/{enterprise}";
        var sp=await GroupRead(path+"?$select=id,appId,displayName,accountEnabled,appRoleAssignmentRequired,appRoles,appOwnerOrganizationId,servicePrincipalType",ct);
        if(sp.GetProperty("id").GetGuid()!=enterprise || sp.GetProperty("appId").GetGuid()!=client ||
            sp.GetProperty("servicePrincipalType").GetString()!="Application" ||
            AppOwnership.Classify(client.ToString(),sp.GetProperty("appOwnerOrganizationId").GetString()??"",expected,false)==AppOwnership.Microsoft)
            throw new InvalidDataException("Application identity changed or is protected. Refresh inventory.");
        var roles=sp.GetProperty("appRoles").EnumerateArray().ToDictionary(r=>r.GetProperty("id").GetGuid());
        var available=roles.Where(r=>r.Value.GetProperty("isEnabled").GetBoolean() &&
            r.Value.GetProperty("allowedMemberTypes").EnumerateArray().Any(t=>t.GetString()=="User"))
            .Select(r=>new AppRole(r.Key,r.Value.GetProperty("displayName").GetString()??r.Key.ToString())).OrderBy(r=>r.Name).ToList();
        if(roles.Count==0)available.Add(new(Guid.Empty,"Default access"));
        List<AppGrant> grants=[];
        await foreach(var item in Pages(path+"/appRoleAssignedTo?$select=id,principalId,principalDisplayName,principalType,appRoleId,resourceId",ct))
        {
            var id=item.GetProperty("id").GetString()??"";
            var role=item.GetProperty("appRoleId").GetGuid();
            var principal=item.GetProperty("principalId").GetGuid();
            if(!Regex.IsMatch(id,@"\A[a-zA-Z0-9_-]+\z") || principal==Guid.Empty || item.GetProperty("resourceId").GetGuid()!=enterprise)
                throw new InvalidDataException("Incomplete assignment data. Review the application in Entra.");
            var label=role==Guid.Empty?"Default access":roles.TryGetValue(role,out var r)?r.GetProperty("displayName").GetString():null;
            grants.Add(new(id,principal,item.GetProperty("principalType").GetString()??"",
                item.GetProperty("principalDisplayName").GetString()??principal.ToString(),role,label??role.ToString()));
        }
        return new(expected,client,enterprise,sp.GetProperty("displayName").GetString()??client.ToString(),
            sp.GetProperty("appRoleAssignmentRequired").GetBoolean(),sp.GetProperty("accountEnabled").GetBoolean(),
            available.ToArray(),grants.OrderBy(x=>x.Name).ThenBy(x=>x.RoleName).ToArray());
    }

    internal async Task<AccessChange> ResolveGroup(AccessChange change,CancellationToken ct,bool applying=false)
    {
        if(change.Before.Tenant!=expected)throw new InvalidDataException("Tenant changed.");
        if(!applying)
        {
            if(authorize!=null)await authorize(change.TesterName==null?["Organization.Read.All","GroupMember.Read.All"]:
                ["Organization.Read.All","GroupMember.Read.All","Application.Read.All"],ct);
            await VerifyTenant(ct);
        }
        var group=await GroupRead($"groups/{change.Group}?$select={Groups.TargetFields}",ct);
        if(group.GetProperty("id").GetGuid()!=change.Group || !Groups.Manageable(group))
            throw new InvalidDataException("Choose an assigned, cloud-only security group without mail or directory roles.");
        var name=group.GetProperty("displayName").GetString()??change.Group.ToString();
        if(change.TesterName!=null && !TestTeams.Allow(change.TesterName,name,change.Group,await OperatorGroups(ct)))
            throw new InvalidDataException("Use a separate security group named "+change.TesterName+". Do not assign the EEID Tools operators.");
        return change with{GroupName=name};
    }

    internal async Task ApplyAccess(AccessChange change,CancellationToken ct)
    {
        var s=change.Before;
        var fresh=await ReadAccess(s.Enterprise,s.Client,ct,change);
        var check=fresh.Plan(change.Action,change.Group,change.Role,change.Assignment);
        if(change.Action==AccessAction.Assign)check=await ResolveGroup(check with{TesterName=change.TesterName},ct,true);
        if(fresh.Stamp!=s.Stamp || fresh.Required!=s.Required || fresh.Name!=s.Name || (check with{Before=s})!=change)
            throw new InvalidDataException("Access changed after review. Reload the app and preview again.");
        string path=$"servicePrincipals/{s.Enterprise}";
        ct.ThrowIfCancellationRequested();
        if(change.Action==AccessAction.Assign)
        {
            var response=await Send(path+"/appRoleAssignedTo",ct,new {principalId=change.Group,resourceId=s.Enterprise,appRoleId=change.Role});
            if(response.GetProperty("principalId").GetGuid()!=change.Group || response.GetProperty("resourceId").GetGuid()!=s.Enterprise ||
                response.GetProperty("appRoleId").GetGuid()!=change.Role)throw new InvalidDataException("Verify the assignment in Entra before retrying.");
        }
        else if(change.Action==AccessAction.Unassign)
            await Send(path+"/appRoleAssignedTo/"+change.Assignment,ct,method:HttpMethod.Delete);
        else if(change.Power)await Send(path,ct,new{accountEnabled=change.Action==AccessAction.TurnOn},HttpMethod.Patch);
        else await Send(path,ct,new{appRoleAssignmentRequired=change.Action==AccessAction.Require},HttpMethod.Patch);
    }
}
