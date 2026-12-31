using System.Diagnostics;
using System.Text.RegularExpressions;
using WyT.VPN.Windows.Models;

namespace WyT.VPN.Windows.Services;

public enum TunnelState { MissingEngine, Disconnected, Connecting, Connected, Disconnecting, Error }

public sealed class AmneziaWgController
{
    private static readonly Regex RunningState = new(@"STATE\s*:\s*4\s+RUNNING", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private readonly string _enginePath = Path.Combine(AppContext.BaseDirectory, "engine", "amneziawg.exe");

    public bool EngineAvailable => File.Exists(_enginePath);

    public async Task<TunnelState> GetStateAsync(VpnProfile? profile, CancellationToken cancellationToken = default)
    {
        if (!EngineAvailable) return TunnelState.MissingEngine;
        if (profile is null) return TunnelState.Disconnected;
        var result = await RunScAsync("query", ServiceName(profile), cancellationToken);
        return result.ExitCode == 0 && RunningState.IsMatch(result.Output)
            ? TunnelState.Connected : TunnelState.Disconnected;
    }

    public async Task ConnectAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        if (!File.Exists(profile.ConfigPath))
            throw new FileNotFoundException("Файл выбранного профиля не найден.", profile.ConfigPath);

        var state = await GetStateAsync(profile, cancellationToken);
        if (state == TunnelState.Connected) return;

        await RunElevatedAsync($"/installtunnelservice \"{profile.ConfigPath}\"", cancellationToken);
        for (var i = 0; i < 20; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await GetStateAsync(profile, cancellationToken) == TunnelState.Connected) return;
            await Task.Delay(500, cancellationToken);
        }
        throw new InvalidOperationException("Служба AmneziaWG не перешла в состояние RUNNING. Проверьте права администратора и журнал Windows.");
    }

    public async Task DisconnectAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        await RunElevatedAsync($"/uninstalltunnelservice \"{profile.Name}\"", cancellationToken);
        for (var i = 0; i < 20; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var result = await RunScAsync("query", ServiceName(profile), cancellationToken);
            if (result.ExitCode != 0) return;
            await Task.Delay(500, cancellationToken);
        }
        throw new InvalidOperationException("Служба AmneziaWG не остановилась за отведённое время.");
    }

    private void EnsureEngine()
    {
        if (!EngineAvailable)
            throw new FileNotFoundException("Не найден официальный движок AmneziaWG. Ожидается engine\\amneziawg.exe рядом с приложением.", _enginePath);
    }

    private static string ServiceName(VpnProfile profile) => "AmneziaWGTunnel$" + profile.Name;

    private async Task RunElevatedAsync(string arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_enginePath, arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить процесс AmneziaWG.");
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"AmneziaWG завершился с кодом {process.ExitCode}.");
    }

    private static async Task<(int ExitCode, string Output)> RunScAsync(string command, string serviceName, CancellationToken cancellationToken)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo("sc.exe", $"{command} \"{serviceName}\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            }
        };
        process.Start();
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, (await stdout) + Environment.NewLine + (await stderr));
    }
}
