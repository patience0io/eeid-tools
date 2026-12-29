using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace Eeid;

internal sealed record ConnectionProfile(string Name, Guid TenantId, Guid ClientId,string? Workspace=null)
{
    [System.Text.Json.Serialization.JsonIgnore] public bool HelpDesk=>Workspace==Product.Help;
    public string Label=>TenantId==Guid.Empty ? Name : $"{Name}   ·   {(HelpDesk?Product.Help:Product.Full)}";
    internal static readonly ConnectionProfile New = new("New connection", Guid.Empty, Guid.Empty);

    internal static void Validate(IEnumerable<ConnectionProfile> entries)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { New.Name };
        var pairs = new HashSet<(Guid,Guid)>();
        foreach (var entry in entries)
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Length > 64 ||
                entry.Name.Trim()!=entry.Name || entry.Name.Any(char.IsControl) ||
                entry.TenantId==Guid.Empty || entry.ClientId==Guid.Empty || entry.TenantId==entry.ClientId)
                throw new InvalidDataException("Enter a profile name and valid IDs.");
            if (!names.Add(entry.Name)) throw new InvalidDataException("Choose a different profile name.");
            if (!pairs.Add((entry.TenantId,entry.ClientId)))
                throw new InvalidDataException("These IDs are already saved. Select that profile to update it.");
        }
    }
}

internal sealed class ProfileStore(string path)
{
    internal ConnectionProfile[] Read()
    {
        try
        {
            var entries = JsonSerializer.Deserialize<ConnectionProfile[]>(File.ReadAllText(path)) ?? throw new JsonException();
            ConnectionProfile.Validate(entries);
            return entries;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }

    // Removes every profile. A file that can't be read stays as it is.
    internal ConnectionProfile[] Clear()
    {
        foreach(var entry in Read())Change(entry,null);
        return Read();
    }

    internal ConnectionProfile[] Change(ConnectionProfile? previous, ConnectionProfile? replacement,bool remember=false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var handle = new FileStream(path+".lock", FileMode.OpenOrCreate, FileAccess.Write,
            FileShare.None, 1, FileOptions.DeleteOnClose);
        var current = Read().ToList();
        if(remember && replacement!=null)
        {
            if(current.Any(p=>p.TenantId==replacement.TenantId && p.ClientId==replacement.ClientId))return current.ToArray();
            string name=new string(replacement.Name.Where(c=>!char.IsControl(c)).Take(52).ToArray()).Trim();
            if(name.Length==0)name="External tenant";
            string candidate=name;
            for(int n=2;candidate.Equals(ConnectionProfile.New.Name,StringComparison.OrdinalIgnoreCase) ||
                current.Any(p=>p.Name.Equals(candidate,StringComparison.OrdinalIgnoreCase));n++)
                candidate=$"{name} ({n})";
            replacement=replacement with{Name=candidate};
        }
        if (previous != null && !current.Remove(previous))
            throw new InvalidDataException("This profile changed elsewhere. Close and reopen Connect tenant.");
        if (replacement != null) current.Add(replacement);
        ConnectionProfile.Validate(current);
        current.Sort((a,b)=>StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name));
        var temp = path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            File.WriteAllText(temp,JsonSerializer.Serialize(current,new JsonSerializerOptions { WriteIndented=true }));
            File.Move(temp,path,true);
        }
        finally { File.Delete(temp); }
        return current.ToArray();
    }
}

public partial class MainWindow
{
    internal ProfileStore ProfileStorage { get; set; } = new(Path.Combine(ScriptStore.LocalRoot,"connections.json"));

    ConnectionProfile? SelectedProfile => Profiles.SelectedIndex>0 ? (ConnectionProfile)Profiles.SelectedItem : null;

    bool ReadIds(out Guid tenant,out Guid client)
    {
        Guid.TryParse(Target.Text,out tenant);
        Guid.TryParse(ClientId.Text,out client);
        if (tenant!=Guid.Empty && client!=Guid.Empty && tenant!=client) return true;
        LoginError.Text="Enter distinct, valid directory and application IDs from the registration overview.";
        return false;
    }

    void LoadProfiles()
    {
        var selected=SelectedProfile;
        try
        {
            var entries=ProfileStorage.Read();
            ProfileEditor.Visibility=Visibility.Visible;
            Profiles.IsEnabled=true;
            if (selected!=null || Profiles.Items.Count==0 || !entries.SequenceEqual(Profiles.Items.Cast<ConnectionProfile>().Skip(1)))
                PopulateProfiles(entries,selected);
            ProfileNotice.Visibility=Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            PopulateProfiles([],null);
            Profiles.IsEnabled=false;
            ProfileEditor.Visibility=Visibility.Collapsed;
            NotifyProfile("Cannot read connections.json. Check the local profile file or enter your IDs manually.");
        }
    }

    internal void RememberRegistration(Tenant tenant,Guid client)
    {
        try
        {
            var saved=ProfileStorage.Change(null,new(tenant.Name,tenant.Id,client,WorkspaceName),remember:true);
            var profile=saved.Single(p=>p.TenantId==tenant.Id && p.ClientId==client);
            PopulateProfiles(saved,profile);
            Status.Text+="  ·  Saved profile: "+profile.Name;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {
            Status.Text="Connected, but the profile could not be saved. Check connections.json and folder access.";
        }
    }

    void PopulateProfiles(ConnectionProfile[] entries,ConnectionProfile? selected)
    {
        Profiles.SelectedIndex=-1;
        Profiles.ItemsSource=entries.Prepend(ConnectionProfile.New).ToArray();
        Profiles.SelectedIndex=selected==null ? 0 : Array.IndexOf(entries,selected)+1;
    }

    void SelectProfile(object sender, SelectionChangedEventArgs e)
    {
        var profile=SelectedProfile;
        if(profile!=null)(profile.HelpDesk?HelpDeskAccess:FullAccess).IsChecked=true;
        ProfileName.Text=profile?.Name ?? "";
        Target.Text=profile?.TenantId.ToString() ?? "";
        ClientId.Text=profile?.ClientId.ToString() ?? "";
        RemoveProfile.IsEnabled=profile!=null;
        StoreProfile.Content=profile==null ? "Save profile" : "Update profile";
        LoginError.Text="";
        ProfileNotice.Visibility=Visibility.Collapsed;
    }

    void NotifyProfile(string message)
    {
        ProfileNotice.Text=message;
        ProfileNotice.Visibility=Visibility.Visible;
    }

    void ChangeProfile(ConnectionProfile? replacement)
    {
        LoginError.Text="";
        ProfileNotice.Visibility=Visibility.Collapsed;
        try
        {
            PopulateProfiles(ProfileStorage.Change(SelectedProfile,replacement),replacement);
            NotifyProfile(replacement==null ? "Profile removed from this device." : "Profile saved on this device.");
        }
        catch (InvalidDataException ex) { LoginError.Text=ex.Message; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { LoginError.Text="Unable to change profiles. Check the local file and reopen Connect tenant."; }
    }

    void SaveProfile(object sender,RoutedEventArgs e)
    {
        ProfileNotice.Visibility=Visibility.Collapsed;
        if (!ReadIds(out var tenant,out var client)) return;
        var profile=new ConnectionProfile(ProfileName.Text.Trim(),tenant,client,WorkspaceName);
        if (SelectedProfile is { } old && (old.TenantId!=tenant || old.ClientId!=client) &&
            !ShowNotice("Update local profile?",$"Replace the saved IDs for {old.Name}?\n\nNew tenant ID    {tenant}\nNew client ID    {client}","Update profile")) return;
        ChangeProfile(profile);
    }

    void ForgetProfile(object sender,RoutedEventArgs e)
    {
        if (SelectedProfile is { } profile && ShowNotice("Remove local profile?",
            $"Remove {profile.Name} from this device?\n\nTenant ID    {profile.TenantId}\nThe Entra app registration will remain unchanged.",
            "Remove profile"))
            ChangeProfile(null);
    }
}
