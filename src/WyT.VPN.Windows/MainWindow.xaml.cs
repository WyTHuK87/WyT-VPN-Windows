using System.Collections.ObjectModel;
using System.Diagnostics;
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
    private readonly ProfileStore _profileStore = new();
    private readonly AmneziaWgController _controller = new();
    private readonly ObservableCollection<VpnProfile> _profiles = [];
    private readonly DispatcherTimer _statusTimer;
    private readonly Forms.NotifyIcon _trayIcon;
    private readonly Stopwatch _sessionClock = new();
    private bool _operationInProgress;
    private bool _pollInProgress;
    private bool _allowExit;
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

        _trayIcon = new Forms.NotifyIcon
        {
            Text = "WyT-VPN",
            Icon = System.Drawing.SystemIcons.Application,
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
        UpdateButton(TunnelState.Disconnected);
        _ = RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        if (_pollInProgress || _operationInProgress || !IsLoaded) return;
        _pollInProgress = true;
        try
        {
            var profile = SelectedProfile;
            var state = await _controller.GetStateAsync(profile);
            if (state == TunnelState.MissingEngine)
            {
                ConnectionStatus.Text = "Движок не найден";
                StatusDot.Fill = WpfBrushes.IndianRed;
                ConnectionDetails.Text = "Проверьте bin\\engine";
            }
            else if (state == TunnelState.Connected)
            {
                ConnectionStatus.Text = "Подключено";
                StatusDot.Fill = WpfBrushes.LimeGreen;
                ConnectionDetails.Text = profile?.Name ?? "Активный профиль";
                _sessionClock.Start();
                SessionTime.Text = _sessionClock.Elapsed.ToString(@"hh\:mm\:ss");
                try
                {
                    var transfer = await _controller.GetTransferStatsAsync(profile!, CancellationToken.None);
                    var now = DateTime.UtcNow;
                    var elapsed = _lastSample == default ? 1 : Math.Max(0.1, (now - _lastSample).TotalSeconds);
                    DownloadSpeed.Text = "↓  " + FormatRate(Math.Max(0, transfer.Rx - _lastRx) / elapsed);
                    UploadSpeed.Text = "↑  " + FormatRate(Math.Max(0, transfer.Tx - _lastTx) / elapsed);
                    DownloadedTotal.Text = "Всего: " + FormatBytes(transfer.Rx);
                    UploadedTotal.Text = "Всего: " + FormatBytes(transfer.Tx);
                    _lastRx = transfer.Rx; _lastTx = transfer.Tx; _lastSample = now;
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
                ConnectionStatus.Text = "Отключено";
                StatusDot.Fill = new SolidColorBrush(WpfColor.FromRgb(120, 136, 154));
                ConnectionDetails.Text = profile is null ? "Импортируйте профиль .conf" : profile.Name;
                _sessionClock.Reset(); _lastRx = 0; _lastTx = 0; _lastSample = DateTime.UtcNow;
                DownloadSpeed.Text = "↓  0 Б/с"; UploadSpeed.Text = "↑  0 Б/с";
                DownloadedTotal.Text = "Всего: 0 Б"; UploadedTotal.Text = "Всего: 0 Б";
                SessionTime.Text = "00:00:00";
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
        ToggleConnectionButton.Content = state == TunnelState.Connected ? "Отключить" : "Подключить";
        ToggleConnectionButton.IsEnabled = !_operationInProgress && _controller.EngineAvailable && SelectedProfile is not null;
    }

    private async void ToggleConnection_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile || _operationInProgress) return;
        _operationInProgress = true; ToggleConnectionButton.IsEnabled = false;
        try
        {
            var state = await _controller.GetStateAsync(profile);
            if (state == TunnelState.Connected)
            {
                ConnectionStatus.Text = "Отключение...";
                await _controller.DisconnectAsync(profile);
                _sessionClock.Reset();
            }
            else
            {
                ConnectionStatus.Text = "Подключение...";
                await _controller.ConnectAsync(profile);
                _sessionClock.Restart();
                _lastRx = 0; _lastTx = 0; _lastSample = DateTime.UtcNow;
            }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            WpfMessageBox.Show("Запрос прав администратора был отменён.", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) { WpfMessageBox.Show(ex.Message, "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Error); }
        finally { _operationInProgress = false; await RefreshStatusAsync(); }
    }

    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new WpfOpenFileDialog { Filter = "Конфигурации AmneziaWG (*.conf)|*.conf", Multiselect = true, Title = "Импорт профиля AmneziaWG" };
        if (dialog.ShowDialog(this) != true) return;
        string? lastImported = null;
        foreach (var file in dialog.FileNames)
        {
            try { lastImported = _profileStore.Import(file).Name; }
            catch (Exception ex) { WpfMessageBox.Show($"Не удалось импортировать {System.IO.Path.GetFileName(file)}:\\n{ex.Message}", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Warning); }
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