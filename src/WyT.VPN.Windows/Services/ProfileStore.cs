using System.IO;
using WyT.VPN.Windows.Models;

namespace WyT.VPN.Windows.Services;

public sealed class ProfileStore
{
    private readonly string _directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WyT-VPN", "Profiles");

    public IReadOnlyList<VpnProfile> GetProfiles()
    {
        EnsureDirectory();
        return Directory.EnumerateFiles(_directory, "*.conf")
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .Select(path => new VpnProfile(Path.GetFileNameWithoutExtension(path), path)).ToArray();
    }

    public VpnProfile Import(string sourcePath)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException("Файл профиля не найден.", sourcePath);
        var text = File.ReadAllText(sourcePath);
        ValidateConfig(text);
        EnsureDirectory();
        var name = MakeSafeName(Path.GetFileNameWithoutExtension(sourcePath));
        var target = Path.Combine(_directory, name + ".conf");
        var suffix = 2;
        while (File.Exists(target)) target = Path.Combine(_directory, $"{name}-{suffix++}.conf");
        File.Copy(sourcePath, target, false);
        return new VpnProfile(Path.GetFileNameWithoutExtension(target), target);
    }

    public VpnProfile SaveGenerated(string name, string configText)
    {
        ValidateConfig(configText);
        EnsureDirectory();
        var safeName = MakeSafeName(name);
        var target = Path.Combine(_directory, safeName + ".conf");
        var suffix = 2;
        while (File.Exists(target)) target = Path.Combine(_directory, $"{safeName}-{suffix++}.conf");
        File.WriteAllText(target, configText);
        return new VpnProfile(Path.GetFileNameWithoutExtension(target), target);
    }

    public VpnProfile Update(VpnProfile profile, string newName, string configText)
    {
        ValidateConfig(configText);
        var oldPath = GetOwnedPath(profile);
        var safeName = MakeSafeName(newName);
        var newPath = Path.Combine(_directory, safeName + ".conf");
        if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) && File.Exists(newPath))
            throw new IOException("Профиль с таким именем уже существует.");
        File.WriteAllText(newPath, configText);
        if (!string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase) && File.Exists(oldPath)) File.Delete(oldPath);
        return new VpnProfile(safeName, newPath);
    }

    public void Delete(VpnProfile profile)
    {
        var path = GetOwnedPath(profile);
        if (File.Exists(path)) File.Delete(path);
    }

    private string GetOwnedPath(VpnProfile profile)
    {
        var fullPath = Path.GetFullPath(profile.ConfigPath);
        var root = Path.GetFullPath(_directory) + Path.DirectorySeparatorChar;
        if (!fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Недопустимый путь профиля.");
        return fullPath;
    }

    private static void ValidateConfig(string text)
    {
        if (!text.Contains("[Interface]", StringComparison.OrdinalIgnoreCase) ||
            !text.Contains("[Peer]", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("В конфигурации должны присутствовать секции [Interface] и [Peer].");
    }

    private void EnsureDirectory() => Directory.CreateDirectory(_directory);

    private static string MakeSafeName(string value)
    {
        var safe = new string(value.Where(c => char.IsAsciiLetterOrDigit(c) || "_=+.-".Contains(c)).Take(32).ToArray());
        if (string.IsNullOrWhiteSpace(safe) || safe is "." or "..") safe = "Profile";
        if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(safe, StringComparer.OrdinalIgnoreCase))
            safe = "Profile-" + safe;
        return safe;
    }
}