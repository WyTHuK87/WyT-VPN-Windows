using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.ServiceProcess;
using WyT.VPN.Windows.Models;

namespace WyT.VPN.Windows.Services;

public enum TunnelState { MissingEngine, Disconnected, Connected }

public sealed class AmneziaWgController
{
    private const string ServicePrefix = "AmneziaWGTunnel$";
    private readonly string _enginePath = Path.Combine(AppContext.BaseDirectory, "bin", "engine", "amneziawg.exe");
    public bool EngineAvailable => File.Exists(_enginePath);

    public Task<string?> GetActiveTunnelNameAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!EngineAvailable) return Task.FromResult<string?>(null);

        foreach (var service in ServiceController.GetServices())
        {
            using (service)
            {
                if (!service.ServiceName.StartsWith(ServicePrefix, StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    service.Refresh();
                    if (service.Status == ServiceControllerStatus.Running)
                        return Task.FromResult<string?>(service.ServiceName[ServicePrefix.Length..]);
                }
                catch (InvalidOperationException) { }
                catch (Win32Exception ex) when (ex.NativeErrorCode is 1060 or 1072) { }
            }
        }

        return Task.FromResult<string?>(null);
    }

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

    // Read byte counters from the Windows network adapter created for the tunnel.
    // The AmneziaWG Windows service executable is not the wg.exe statistics CLI.
    public Task<(long Rx, long Tx)> GetTransferStatsAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var adapters = NetworkInterface.GetAllNetworkInterfaces();
        var adapter = adapters.FirstOrDefault(n =>
            string.Equals(n.Name, profile.Name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(n.Id, profile.Name, StringComparison.OrdinalIgnoreCase))
            ?? adapters.FirstOrDefault(n =>
                n.Description.Contains(profile.Name, StringComparison.OrdinalIgnoreCase) ||
                n.Name.Contains(profile.Name, StringComparison.OrdinalIgnoreCase));

        if (adapter is null)
            throw new InvalidOperationException("Сетевой интерфейс активного туннеля пока не найден.");

        var statistics = adapter.GetIPStatistics();
        return Task.FromResult((statistics.BytesReceived, statistics.BytesSent));
    }

    public async Task ConnectAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        if (!File.Exists(profile.ConfigPath))
            throw new FileNotFoundException("Файл выбранного профиля не найден.", profile.ConfigPath);

        if (await GetStateAsync(profile, cancellationToken) == TunnelState.Connected)
            return;

        // Only one tunnel may be active: remove every other AmneziaWG tunnel first.
        await DisconnectOtherTunnelsAsync(profile.Name, cancellationToken);
        await RunElevatedAsync("/installtunnelservice \"" + profile.ConfigPath + "\"", cancellationToken);

        for (var i = 0; i < 30; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await GetStateAsync(profile, cancellationToken) == TunnelState.Connected)
                return;
            await Task.Delay(500, cancellationToken);
        }

        throw new InvalidOperationException("Служба AmneziaWG не перешла в состояние RUNNING. Проверьте права администратора и журнал Windows.");
    }

    public async Task DisconnectAsync(VpnProfile profile, CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        await UninstallTunnelAsync(profile.Name, cancellationToken);
    }

    private async Task DisconnectOtherTunnelsAsync(string exceptTunnelName, CancellationToken cancellationToken)
    {
        var tunnelNames = GetTunnelNames()
            .Where(name => !string.Equals(name, exceptTunnelName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var errors = new List<string>();
        foreach (var name in tunnelNames)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { await UninstallTunnelAsync(name, cancellationToken); }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
        }

        if (errors.Count > 0)
            throw new InvalidOperationException("Не удалось отключить предыдущий профиль:\n" + string.Join("\n", errors));
    }

    public async Task DisconnectAllAsync(CancellationToken cancellationToken = default)
    {
        EnsureEngine();
        var errors = new List<string>();
        foreach (var name in GetTunnelNames())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try { await UninstallTunnelAsync(name, cancellationToken); }
            catch (Exception ex) { errors.Add($"{name}: {ex.Message}"); }
        }

        if (errors.Count > 0)
            throw new InvalidOperationException("Не удалось остановить следующие туннели:\n" + string.Join("\n", errors));
    }

    private static List<string> GetTunnelNames()
    {
        var names = new List<string>();
        foreach (var service in ServiceController.GetServices())
        {
            using (service)
            {
                if (service.ServiceName.StartsWith(ServicePrefix, StringComparison.OrdinalIgnoreCase))
                    names.Add(service.ServiceName[ServicePrefix.Length..]);
            }
        }
        return names;
    }

    private async Task UninstallTunnelAsync(string tunnelName, CancellationToken cancellationToken)
    {
        try
        {
            await RunElevatedAsync("/uninstalltunnelservice \"" + tunnelName + "\"", cancellationToken);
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
