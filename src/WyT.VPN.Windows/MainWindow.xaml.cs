using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WyT.VPN.Windows.Models;
using WyT.VPN.Windows.Services;
using Forms = System.Windows.Forms;
using WpfMessageBox = System.Windows.MessageBox;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfOpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace WyT.VPN.Windows;

public partial class MainWindow : Window
{
    private static readonly HttpClient WarpHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(45)
    };
    private const string WarpGenerateEndpoint = "https://warp-ru.netlify.app/api/generate";
    private readonly ProfileStore _profileStore = new();
    private readonly AmneziaWgController _controller = new();
    private readonly ObservableCollection<VpnProfile> _profiles = [];
    private readonly DispatcherTimer _statusTimer;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Stopwatch _sessionClock = new();
    private bool _operationInProgress;
    private bool _pollInProgress;
    private bool _allowExit;
    private bool _hasTrafficSample;
    private string? _activeTunnelName;
    private string? _trackedSessionProfile;
    private long _lastRx;
    private long _lastTx;
    private DateTime _lastSample;

    public MainWindow()
    {
        InitializeComponent();
        ProfilesList.ItemsSource = _profiles;
        ReloadProfiles();
        EngineStatus.Text = _controller.EngineAvailable
            ? "Движок AmneziaWG готов"
            : "Движок AmneziaWG не найден в папке bin\\engine";

        var iconResource = System.Windows.Application.GetResourceStream(
            new Uri("pack://application:,,,/Assets/WyT-VPN.ico"));
        var trayIcon = iconResource is null
            ? (System.Drawing.Icon)System.Drawing.SystemIcons.Application.Clone()
            : new System.Drawing.Icon(iconResource.Stream);
        iconResource?.Stream.Dispose();
        _trayIcon = new Forms.NotifyIcon
        {
            Text = "WyT-VPN",
            Icon = trayIcon,
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip()
        };
        _trayIcon.ContextMenuStrip.Items.Add("Открыть WyT-VPN", null, (_, _) => RestoreFromTray());
        _trayIcon.ContextMenuStrip.Items.Add("Выход", null, (_, _) => ExitApplication());
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statusTimer.Tick += async (_, _) => await RefreshStatusAsync();
        _statusTimer.Start();
        Loaded += async (_, _) => await RefreshStatusAsync();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) HideToTray(); };
        Closing += MainWindow_Closing;
        Closed += (_, _) => { _statusTimer.Stop(); _trayIcon.Visible = false; _trayIcon.Dispose(); };
    }

    private VpnProfile? SelectedProfile => ProfilesList.SelectedItem as VpnProfile;

    private void ReloadProfiles(string? selectedName = null)
    {
        _profiles.Clear();
        foreach (var profile in _profileStore.GetProfiles()) _profiles.Add(profile);
        ProfilesList.SelectedItem = _profiles.FirstOrDefault(p => p.Name == selectedName) ?? _profiles.FirstOrDefault();
        _ = RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        if (_pollInProgress || _operationInProgress || !IsLoaded) return;
        _pollInProgress = true;
        try
        {
            var state = await _controller.GetStateAsync(SelectedProfile);
            if (state == TunnelState.MissingEngine)
            {
                _activeTunnelName = null;
                ResetSession();
                ConnectionStatus.Text = "Движок не найден";
                StatusDot.Fill = WpfBrushes.IndianRed;
                ConnectionDetails.Text = "Проверьте папку bin\\engine";
                ResetTrafficDisplay();
            }
            else
            {
                _activeTunnelName = await _controller.GetActiveTunnelNameAsync();
                if (_activeTunnelName is not null)
                {
                    if (!string.Equals(_trackedSessionProfile, _activeTunnelName, StringComparison.OrdinalIgnoreCase))
                    {
                        _sessionClock.Reset();
                        _sessionClock.Start();
                        _trackedSessionProfile = _activeTunnelName;
                        ResetTrafficCounters();
                    }

                    ConnectionStatus.Text = "Подключено";
                    StatusDot.Fill = WpfBrushes.LimeGreen;
                    ConnectionDetails.Text = "Активный профиль: " + _activeTunnelName;
                    ApplyActiveProfileHighlight(_activeTunnelName);
                    SessionTime.Text = _sessionClock.Elapsed.ToString(@"hh\:mm\:ss");

                    var activeProfile = _profiles.FirstOrDefault(p =>
                        string.Equals(p.Name, _activeTunnelName, StringComparison.OrdinalIgnoreCase));
                    if (activeProfile is not null)
                    {
                        try
                        {
                            var transfer = await _controller.GetTransferStatsAsync(activeProfile, CancellationToken.None);
                            var now = DateTime.UtcNow;
                            var elapsed = _lastSample == default ? 0 : Math.Max(0.1, (now - _lastSample).TotalSeconds);
                            var rxRate = _hasTrafficSample ? Math.Max(0, transfer.Rx - _lastRx) / elapsed : 0;
                            var txRate = _hasTrafficSample ? Math.Max(0, transfer.Tx - _lastTx) / elapsed : 0;
                            DownloadSpeed.Text = "↓  " + FormatRate(rxRate);
                            UploadSpeed.Text = "↑  " + FormatRate(txRate);
                            DownloadedTotal.Text = "Всего: " + FormatBytes(transfer.Rx);
                            UploadedTotal.Text = "Всего: " + FormatBytes(transfer.Tx);
                            _lastRx = transfer.Rx;
                            _lastTx = transfer.Tx;
                            _lastSample = now;
                            _hasTrafficSample = true;
                        }
                        catch
                        {
                            DownloadSpeed.Text = "↓  —";
                            UploadSpeed.Text = "↑  —";
                            DownloadedTotal.Text = "Статистика недоступна";
                            UploadedTotal.Text = string.Empty;
                        }
                    }
                    else
                    {
                        DownloadSpeed.Text = "↓  —";
                        UploadSpeed.Text = "↑  —";
                        DownloadedTotal.Text = "Интерфейс не найден";
                        UploadedTotal.Text = string.Empty;
                    }
                }
                else
                {
                    ApplyActiveProfileHighlight(null);
                    ResetSession();
                    ConnectionStatus.Text = "Отключено";
                    StatusDot.Fill = new SolidColorBrush(WpfColor.FromRgb(120, 136, 154));
                    ConnectionDetails.Text = SelectedProfile is null ? "Импортируйте профиль .conf" : SelectedProfile.Name;
                    ResetTrafficDisplay();
                }
            }

            UpdateButton(state);
        }
        catch (Exception ex)
        {
            ConnectionStatus.Text = "Ошибка получения статуса";
            ConnectionDetails.Text = ex.Message;
            StatusDot.Fill = WpfBrushes.IndianRed;
        }
        finally { _pollInProgress = false; }
    }

    private void ApplyActiveProfileHighlight(string? activeName)
    {
        foreach (var item in _profiles)
        {
            if (ProfilesList.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container)
                continue;

            container.ApplyTemplate();
            if (container.Template.FindName("Card", container) is not Border card)
                continue;

            if (string.Equals(item.Name, activeName, StringComparison.OrdinalIgnoreCase))
            {
                card.Background = new SolidColorBrush(WpfColor.FromRgb(25, 55, 43));
                card.BorderBrush = new SolidColorBrush(WpfColor.FromRgb(48, 190, 116));
            }
            else
            {
                card.ClearValue(Border.BackgroundProperty);
                card.ClearValue(Border.BorderBrushProperty);
            }
        }
    }

    private static string NormalizeWarpConfig(string config)
    {
        var lines = config.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        var inInterface = false;
        var interfaceFound = false;
        var dnsFound = false;
        var mtuFound = false;

        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("[") && trimmed.EndsWith("]"))
            {
                inInterface = trimmed.Equals("[Interface]", StringComparison.OrdinalIgnoreCase);
                if (inInterface)
                {
                    interfaceFound = true;
                }
                continue;
            }

            if (!inInterface || trimmed.StartsWith("#") || trimmed.StartsWith(";"))
                continue;

            var equals = trimmed.IndexOf('=');
            if (equals <= 0) continue;
            var key = trimmed[..equals].Trim();
            if (key.Equals("DNS", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = "DNS = 1.1.1.1, 8.8.8.8";
                dnsFound = true;
            }
            else if (key.Equals("MTU", StringComparison.OrdinalIgnoreCase))
            {
                lines[i] = "MTU = 1420";
                mtuFound = true;
            }
        }

        if (!interfaceFound)
            throw new InvalidDataException("В конфигурации WARP отсутствует секция [Interface].");

        var headerIndex = lines.FindIndex(line => line.Trim().Equals("[Interface]", StringComparison.OrdinalIgnoreCase));
        var additions = new List<string>();
        if (!dnsFound) additions.Add("DNS = 1.1.1.1, 8.8.8.8");
        if (!mtuFound) additions.Add("MTU = 1420");
        lines.InsertRange(headerIndex + 1, additions);
        return string.Join(Environment.NewLine, lines).Trim() + Environment.NewLine;
    }

    private void ResetSession()
    {
        _sessionClock.Reset();
        _trackedSessionProfile = null;
        SessionTime.Text = "00:00:00";
    }

    private void ResetTrafficCounters()
    {
        _lastRx = 0;
        _lastTx = 0;
        _lastSample = default;
        _hasTrafficSample = false;
    }

    private void ResetTrafficDisplay()
    {
        ResetTrafficCounters();
        DownloadSpeed.Text = "↓  0 Б/с";
        UploadSpeed.Text = "↑  0 Б/с";
        DownloadedTotal.Text = "Всего: 0 Б";
        UploadedTotal.Text = "Всего: 0 Б";
    }

    private static string FormatBytes(double value)
    {
        string[] units = ["Б", "КБ", "МБ", "ГБ", "ТБ"];
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return $"{value:0.##} {units[unit]}";
    }

    private static string FormatRate(double bytesPerSecond) => FormatBytes(bytesPerSecond) + "/с";

    private void UpdateButton(TunnelState state)
    {
        var selectedIsActive = SelectedProfile is not null &&
            string.Equals(SelectedProfile.Name, _activeTunnelName, StringComparison.OrdinalIgnoreCase);
        ToggleConnectionButton.Content = selectedIsActive ? "Отключить" : "Подключить";
        ToggleConnectionButton.IsEnabled = !_operationInProgress && _controller.EngineAvailable && SelectedProfile is not null;
    }

    private async void ToggleConnection_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile || _operationInProgress) return;
        _operationInProgress = true;
        ToggleConnectionButton.IsEnabled = false;
        try
        {
            var activeName = await _controller.GetActiveTunnelNameAsync();
            if (string.Equals(activeName, profile.Name, StringComparison.OrdinalIgnoreCase))
            {
                ConnectionStatus.Text = "Отключение...";
                await _controller.DisconnectAsync(profile);
                ResetSession();
                ResetTrafficDisplay();
            }
            else
            {
                ConnectionStatus.Text = activeName is null ? "Подключение..." : "Переключение профиля...";
                ResetSession();
                ResetTrafficDisplay();
                await _controller.ConnectAsync(profile);
            }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            WpfMessageBox.Show("Запрос прав администратора был отменён.", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(ex.Message, "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operationInProgress = false;
            await RefreshStatusAsync();
        }
    }

    private async void GenerateWarp_Click(object sender, RoutedEventArgs e)
    {
        if (_operationInProgress) return;

        GenerateWarpButton.IsEnabled = false;
        EngineStatus.Text = "Генерация конфигурации WARP...";
        try
        {
            using var request = new StringContent(
                "{\"format\":\"amneziawg\"}",
                Encoding.UTF8,
                "application/json");
            using var response = await WarpHttpClient.PostAsync(WarpGenerateEndpoint, request);
            var responseText = await response.Content.ReadAsStringAsync();

            using var document = JsonDocument.Parse(responseText);
            var root = document.RootElement;
            if (!response.IsSuccessStatusCode ||
                !root.TryGetProperty("success", out var success) ||
                success.ValueKind != JsonValueKind.True)
            {
                var error = root.TryGetProperty("error", out var errorElement)
                    ? errorElement.GetString()
                    : $"Сервер вернул HTTP {(int)response.StatusCode}.";
                var retry = root.TryGetProperty("retryAfter", out var retryElement) &&
                            retryElement.TryGetInt32(out var seconds)
                    ? $" Повторите попытку примерно через {seconds} сек."
                    : string.Empty;
                throw new InvalidOperationException((error ?? "Не удалось создать конфигурацию WARP.") + retry);
            }

            if (!root.TryGetProperty("data", out var data) ||
                !data.TryGetProperty("config", out var configElement))
                throw new InvalidDataException("Сервер вернул ответ без конфигурации.");

            var config = configElement.GetString();
            if (string.IsNullOrWhiteSpace(config))
                throw new InvalidDataException("Сервер вернул пустую конфигурацию.");

            var suggestedName = data.TryGetProperty("fileName", out var fileNameElement)
                ? fileNameElement.GetString()
                : null;
            var profileName = string.IsNullOrWhiteSpace(suggestedName)
                ? $"WARP-{DateTime.Now:yyyyMMdd-HHmmss}"
                : System.IO.Path.GetFileNameWithoutExtension(suggestedName);

            config = NormalizeWarpConfig(config);
            var profile = _profileStore.SaveGenerated(profileName, config);
            ReloadProfiles(profile.Name);
            EngineStatus.Text = _controller.EngineAvailable
                ? "Движок AmneziaWG готов"
                : "Движок AmneziaWG не найден в папке bin\\engine";
            WpfMessageBox.Show(
                $"Конфигурация WARP создана и добавлена в список профилей: {profile.Name}",
                "WyT-VPN",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (TaskCanceledException)
        {
            WpfMessageBox.Show("Сервер генерации не ответил за отведённое время. Попробуйте позже.",
                "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show("Не удалось сгенерировать WARP:\n" + ex.Message,
                "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            GenerateWarpButton.IsEnabled = true;
            if (EngineStatus.Text == "Генерация конфигурации WARP...")
                EngineStatus.Text = _controller.EngineAvailable
                    ? "Движок AmneziaWG готов"
                    : "Движок AmneziaWG не найден в папке bin\\engine";
        }
    }

    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog { Filter = "Конфигурации AmneziaWG (*.conf)|*.conf", Multiselect = true, Title = "Импорт профиля AmneziaWG" };
        if (dialog.ShowDialog(this) != true) return;
        string? lastImported = null;
        foreach (var file in dialog.FileNames)
        {
            try { lastImported = _profileStore.Import(file).Name; }
            catch (Exception ex) { WpfMessageBox.Show($"Не удалось импортировать {System.IO.Path.GetFileName(file)}:\n{ex.Message}", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Warning); }
        }
        ReloadProfiles(lastImported);
    }

    private void EditProfile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile) return;
        var editor = new ProfileEditorWindow(profile.Name, System.IO.File.ReadAllText(profile.ConfigPath)) { Owner = this };
        if (editor.ShowDialog() != true) return;
        try { _profileStore.Update(profile, editor.ProfileName, editor.ConfigText); ReloadProfiles(editor.ProfileName); }
        catch (Exception ex) { WpfMessageBox.Show(ex.Message, "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile) return;
        if (await _controller.GetStateAsync(profile) == TunnelState.Connected)
        {
            WpfMessageBox.Show("Сначала отключите активный профиль.", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (WpfMessageBox.Show($"Удалить профиль «{profile.Name}»?", "WyT-VPN", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try { _profileStore.Delete(profile); ReloadProfiles(); }
        catch (Exception ex) { WpfMessageBox.Show(ex.Message, "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) _ = RefreshStatusAsync();
    }

    private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowExit) return;
        e.Cancel = true;
        HideToTray();
    }

    private void HideToTray() { Hide(); _trayIcon.ShowBalloonTip(1200, "WyT-VPN", "Программа продолжает работать в фоновом режиме.", Forms.ToolTipIcon.Info); }
    private void RestoreFromTray() { Show(); WindowState = WindowState.Normal; Activate(); }

    private async void ExitApplication()
    {
        if (_operationInProgress) return;
        _operationInProgress = true;
        ToggleConnectionButton.IsEnabled = false;
        ConnectionStatus.Text = "Отключение всех туннелей...";
        try
        {
            await _controller.DisconnectAllAsync();
            _allowExit = true;
            _trayIcon.Visible = false;
            Close();
            System.Windows.Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            _operationInProgress = false;
            await RefreshStatusAsync();
            WpfMessageBox.Show(
                "Не удалось корректно остановить все службы AmneziaWG. Программа останется запущенной, чтобы можно было повторить выход.\n\n" + ex.Message,
                "WyT-VPN",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }
}
