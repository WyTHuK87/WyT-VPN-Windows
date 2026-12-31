using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using WyT.VPN.Windows.Models;

namespace WyT.VPN.Windows.Services;

public enum TunnelState { MissingEngine, Disconnected, Connected }

public sealed class AmneziaWgController
{
    private const string ServicePrefix = "AmneziaWGTunnel$";
    private readonly string _enginePath = Path.Combine(AppContext.BaseDirectory, "bin", "engine", "amneziawg.exe");
    public bool EngineAvailable => File.Exists(_enginePath);

    public Task<TunnelState> GetStateAsync(VpnProfile? profile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!EngineAvailable) return Task.FromResult(TunnelState.MissingEngine);
        if (profile is null) return Task.FromResult(TunnelState.Disconnected);

        try
        {
            using var service = new ServiceController(ServiceName(profile.Name));
            service.Refresh();
            return Task.FromResult(service.Status == ServiceControllerStatus.Running
                ? TunnelState.Connected
                : TunnelState.Disconnected);
        }
        catch (InvalidOperationException) { return Task.FromResult(TunnelState.Disconnected); }
        catch (Win32Exception ex) when (ex.NativeErrorCode is 1060 or 1072)
        {
            return Task.FromResult(TunnelState.Disconnected);
        }
    }

    public async Task<(long Rx, long Tx)> GetTransferStatsAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var output = await RunCaptureAsync($"show \"{profile.Name}\" transfer", timeout.Token);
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
        await UninstallTunnelAsync(profile.Name, cancellationToken);
    }

    public async Task DisconnectAllAsync(CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        var tunnelNames = new List<string>();
        foreach (var service in ServiceController.GetServices())
        {
            using (service)
            {
                if (service.ServiceName.StartsWith(ServicePrefix, StringComparison.OrdinalIgnoreCase))
                    tunnelNames.Add(service.ServiceName[ServicePrefix.Length..]);
            }
        }

        var errors = new List<string>();
        foreach (var name in tunnelNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { await UninstallTunnelAsync(name, cancellationToken); }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
        }

        if (errors.Count > 0)
            throw new InvalidOperationException("Не удалось остановить следующие туннели:\n" + string.Join("\n", errors));
    }

    private async Task UninstallTunnelAsync(string tunnelName, CancellationToken cancellationToken)
    {
        try
        {
            await RunElevatedAsync($"/uninstalltunnelservice \"{tunnelName}\"", cancellationToken);
        }
        catch (Exception) when (!ServiceExists(tunnelName))
        {
            return;
        }

        var serviceName = ServiceName(tunnelName);
        for (var i = 0; i < 40; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var service = new ServiceController(serviceName);
                service.Refresh();
                if (service.Status == ServiceControllerStatus.Stopped) return;
            }
            catch (InvalidOperationException) { return; }
            catch (Win32Exception ex) when (ex.NativeErrorCode is 1060 or 1072) { return; }
            await Task.Delay(250, cancellationToken);
        }

        throw new InvalidOperationException($"Служба {serviceName} не остановилась за 10 секунд.");
    }

    private static bool ServiceExists(string tunnelName)
    {
        var serviceName = ServiceName(tunnelName);
        foreach (var service in ServiceController.GetServices())
        {
            using (service)
            {
                if (string.Equals(service.ServiceName, serviceName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        return false;
    }

    private async Task<string> RunCaptureAsync(string arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_enginePath, arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запросить статистику AmneziaWG.");
        try
        {
            var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            var stdout = await stdoutTask;
            var stderr = await stderrTask;
            if (process.ExitCode != 0)
                throw new InvalidOperationException(string.IsNullOrWhiteSpace(stderr)
                    ? $"Команда AmneziaWG завершилась с кодом {process.ExitCode}."
                    : stderr.Trim());
            return stdout;
        }
        catch
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            throw;
        }
    }

    private void EnsureEngine()
    {
        if (!EngineAvailable)
            throw new FileNotFoundException("Не найден движок AmneziaWG. Ожидается bin\\engine\\amneziawg.exe рядом с приложением.", _enginePath);
    }

    private static string ServiceName(string tunnelName) => ServicePrefix + tunnelName;

    private async Task RunElevatedAsync(string arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(_enginePath, arguments)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить процесс AmneziaWG.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new System.TimeoutException("Команда управления службой AmneziaWG не завершилась за 30 секунд.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"AmneziaWG завершился с кодом {process.ExitCode}.");
    }
}
