using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.ServiceProcess;
using WyT.VPN.Windows.Models;

namespace WyT.VPN.Windows.Services;

public enum TunnelState { MissingEngine, Disconnected, Connected }

public sealed class AmneziaWgController
{
    private readonly string _enginePath = Path.Combine(AppContext.BaseDirectory, "bin", "engine", "amneziawg.exe");
    public bool EngineAvailable => File.Exists(_enginePath);

    public Task<TunnelState> GetStateAsync(VpnProfile? profile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!EngineAvailable) return Task.FromResult(TunnelState.MissingEngine);
        if (profile is null) return Task.FromResult(TunnelState.Disconnected);
        try
        {
            using var service = new ServiceController(ServiceName(profile));
            return Task.FromResult(service.Status == ServiceControllerStatus.Running ? TunnelState.Connected : TunnelState.Disconnected);
        }
        catch (InvalidOperationException) { return Task.FromResult(TunnelState.Disconnected); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1060) { return Task.FromResult(TunnelState.Disconnected); }
    }

    public async Task<(long Rx, long Tx)> GetTransferStatsAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        var output = await RunCaptureAsync($"show \"{profile.Name}\" transfer", cancellationToken);
        long rx = 0, tx = 0;
        foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3) continue;
            if (long.TryParse(parts[^2], out var received)) rx += received;
            if (long.TryParse(parts[^1], out var sent)) tx += sent;
        }
        return (rx, tx);
    }

    public async Task ConnectAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        if (!File.Exists(profile.ConfigPath)) throw new FileNotFoundException("Файл выбранного профиля не найден.", profile.ConfigPath);
        if (await GetStateAsync(profile, cancellationToken) == TunnelState.Connected) return;
        await RunElevatedAsync($"/installtunnelservice \"{profile.ConfigPath}\"", cancellationToken);
        for (var i = 0; i < 30; i++)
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
        for (var i = 0; i < 30; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await GetStateAsync(profile, cancellationToken) != TunnelState.Connected) return;
            await Task.Delay(500, cancellationToken);
        }
        throw new InvalidOperationException("Служба AmneziaWG не остановилась за отведённое время.");
    }

    private async Task<string> RunCaptureAsync(string arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_enginePath, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запросить статистику AmneziaWG.");
        var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0) throw new InvalidOperationException("Не удалось получить статистику интерфейса AmneziaWG.");
        return stdout;
    }

    private void EnsureEngine()
    {
        if (!EngineAvailable) throw new FileNotFoundException("Не найден движок AmneziaWG. Ожидается bin\\engine\\amneziawg.exe рядом с приложением.", _enginePath);
    }

    private static string ServiceName(VpnProfile profile) => "AmneziaWGTunnel$" + profile.Name;

    private async Task RunElevatedAsync(string arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_enginePath, arguments) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить процесс AmneziaWG.");
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0) throw new InvalidOperationException($"AmneziaWG завершился с кодом {process.ExitCode}.");
    }
}