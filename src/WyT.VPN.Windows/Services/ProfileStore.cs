using System.Security.AccessControl;
using System.Security.Principal;
using WyT.VPN.Windows.Models;

namespace WyT.VPN.Windows.Services;

public sealed class ProfileStore
{
    private readonly string _directory;

    public ProfileStore()
    {
        _directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WyT-VPN", "Profiles");
        EnsureSecureDirectory();
    }

    public IReadOnlyList<VpnProfile> GetProfiles()
    {
        EnsureSecureDirectory();
        return Directory.EnumerateFiles(_directory, "*.conf")
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Select(path => new VpnProfile(Path.GetFileNameWithoutExtension(path), path))
            .ToArray();
    }

    public VpnProfile Import(string sourcePath)
    {
        if (!File.Exists(sourcePath))
            throw new FileNotFoundException("Файл профиля не найден.", sourcePath);

        var text = File.ReadAllText(sourcePath);
        if (!text.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Это не похоже на конфигурацию AmneziaWG/WireGuard: отсутствуют секции [Interface] или [Peer].");

        EnsureSecureDirectory();
        var name = MakeSafeName(Path.GetFileNameWithoutExtension(sourcePath));
        var target = Path.Combine(_directory, name + ".conf");
        var suffix = 2;
        while (File.Exists(target))
            target = Path.Combine(_directory, $"{name}-{suffix++}.conf");

        File.Copy(sourcePath, target, false);
        return new VpnProfile(Path.GetFileNameWithoutExtension(target), target);
    }

    public void Delete(VpnProfile profile)
    {
        var fullPath = Path.GetFullPath(profile.ConfigPath);
        var root = Path.GetFullPath(_directory) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Недопустимый путь профиля.");
        if (File.Exists(fullPath))
            File.Delete(fullPath);
    }

    private void EnsureSecureDirectory()
    {
        Directory.CreateDirectory(_directory);
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(true, false);
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        security.AddAccessRule(new FileSystemAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        var currentUser = WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Не удалось определить текущего пользователя Windows.");
        security.AddAccessRule(new FileSystemAccessRule(
            currentUser, FileSystemRights.Modify | FileSystemRights.ReadAndExecute | FileSystemRights.Synchronize,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(_directory).SetAccessControl(security);
    }

    private static string MakeSafeName(string value)
    {
        var safe = new string(value.Where(c => char.IsAsciiLetterOrDigit(c) || "_=+.-".Contains(c)).Take(32).ToArray());
        if (string.IsNullOrWhiteSpace(safe) || safe is "." or "..")
            safe = "Profile";
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }
            .Contains(safe, StringComparer.OrdinalIgnoreCase))
            safe = "Profile-" + safe;
        return safe;
    }
}
