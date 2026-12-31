namespace WyT.VPN.Windows.Models;

public sealed record VpnProfile(string Name, string ConfigPath)
{
    public override string ToString() => Name;
}
