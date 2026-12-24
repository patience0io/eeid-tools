namespace Eeid;

// The product name, in one place. "EEID Tools" is the short name inside tenants, scripts and folders.
// The app recognizes what it created by that name.
internal static class Product
{
    internal const string Name="Tools for Entra External ID";
    internal static readonly string Version=typeof(Product).Assembly.GetName().Version!.ToString(3);
    // The two kinds of access. Each has its own registration in the tenant.
    internal const string Full="Full administration",Help="Help desk";
    internal static readonly string[] Clients=["EEID Tools - "+Full,"EEID Tools - "+Help];
}
