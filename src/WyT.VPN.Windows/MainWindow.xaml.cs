using System.IO;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using WyT.VPN.Windows.Models;
using WyT.VPN.Windows.Services;

namespace WyT.VPN.Windows;

public partial class MainWindow : Window
{
    private readonly ProfileStore _profileStore = new();
    private readonly AmneziaWgController _controller = new();
    private readonly ObservableCollection<VpnProfile> _profiles = [];
    private readonly ObservableCollection<string> _logs = [];
    private readonly UIElement[] _pages;
    private readonly DispatcherTimer _statusTimer;
    private bool _operationInProgress;
    private bool _pollInProgress;

    public MainWindow()
    {
        InitializeComponent();
        _pages = [DashboardPage, ProfilesPage, DnsPage, SettingsPage, LogsPage];
        ActiveProfileCombo.ItemsSource = _profiles;
        ProfilesList.ItemsSource = _profiles;
        LogsList.ItemsSource = _logs;
        ShowPage(DashboardPage);
        ReloadProfiles();
        EngineStatus.Text = _controller.EngineAvailable ? "Движок найден" : "Движок не установлен";
        AddLog("Приложение запущено.");
        if (!_controller.EngineAvailable)
            AddLog("Не найден engine\\amneziawg.exe. Подключение недоступно до установки движка.");

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusTimer.Tick += async (_, _) => await RefreshStatusAsync();
        _statusTimer.Start();
        Loaded += async (_, _) => await RefreshStatusAsync();
        Closed += (_, _) => _statusTimer.Stop();
    }

    private void ReloadProfiles()
    {
        var selectedName = (ActiveProfileCombo.SelectedItem as VpnProfile)?.Name;
        _profiles.Clear();
        foreach (var profile in _profileStore.GetProfiles()) _profiles.Add(profile);
        ActiveProfileCombo.SelectedItem = _profiles.FirstOrDefault(p => p.Name == selectedName) ?? _profiles.FirstOrDefault();
        ProfileCount.Text = $"{_profiles.Count} профилей";
        UpdateButtons();
    }

    private VpnProfile? SelectedProfile => ActiveProfileCombo.SelectedItem as VpnProfile;

    private async Task RefreshStatusAsync()
    {
        if (_pollInProgress || _operationInProgress) return;
        _pollInProgress = true;
        try
        {
            var state = await _controller.GetStateAsync(SelectedProfile);
            switch (state)
            {
                case TunnelState.MissingEngine:
                    ConnectionStatus.Text = "Движок не установлен";
                    ConnectionDetails.Text = "В комплекте приложения отсутствует официальный компонент AmneziaWG.";
                    break;
                case TunnelState.Connected:
                    ConnectionStatus.Text = "Подключено";
                    ConnectionDetails.Text = $"Активный профиль: {SelectedProfile?.Name}";
                    break;
                default:
                    ConnectionStatus.Text = "Отключено";
                    ConnectionDetails.Text = SelectedProfile is null ? "Импортируйте или выберите профиль .conf." : $"Выбран профиль: {SelectedProfile.Name}";
                    break;
            }
            UpdateButtons(state);
        }
        catch (Exception ex)
        {
            AddLog("Ошибка проверки состояния: " + ex.Message);
            ConnectionStatus.Text = "Ошибка состояния";
        }
        finally { _pollInProgress = false; }
    }

    private void UpdateButtons(TunnelState? state = null)
    {
        var available = _controller.EngineAvailable && SelectedProfile is not null && !_operationInProgress;
        ConnectButton.IsEnabled = available && state != TunnelState.Connected;
        DisconnectButton.IsEnabled = available && state == TunnelState.Connected;
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile) return;
        await RunOperationAsync(async () =>
        {
            ConnectionStatus.Text = "Подключение...";
            AddLog($"Запрос подключения профиля «{profile.Name}».");
            await _controller.ConnectAsync(profile);
            AddLog($"Туннель «{profile.Name}» запущен.");
        });
    }

    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile) return;
        await RunOperationAsync(async () =>
        {
            ConnectionStatus.Text = "Отключение...";
            AddLog($"Запрос отключения профиля «{profile.Name}».");
            await _controller.DisconnectAsync(profile);
            AddLog($"Туннель «{profile.Name}» остановлен.");
        });
    }

    private async Task RunOperationAsync(Func<Task> operation)
    {
        _operationInProgress = true;
        UpdateButtons();
        try { await operation(); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            AddLog("Операция отменена пользователем в запросе UAC.");
            MessageBox.Show("Для управления VPN-службой необходимо подтвердить запрос Windows UAC.", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AddLog("Ошибка: " + ex.Message);
            MessageBox.Show(ex.Message, "Ошибка WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operationInProgress = false;
            await RefreshStatusAsync();
        }
    }

    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Конфигурации VPN (*.conf)|*.conf", Multiselect = true, Title = "Импорт профиля AmneziaWG" };
        if (dialog.ShowDialog(this) != true) return;
        foreach (var file in dialog.FileNames)
        {
            try
            {
                var profile = _profileStore.Import(file);
                AddLog($"Импортирован профиль «{profile.Name}».");
            }
            catch (Exception ex) { AddLog($"Не удалось импортировать {Path.GetFileName(file)}: {ex.Message}"); }
        }
        ReloadProfiles();
        ShowPage(DashboardPage);
    }

    private async void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (ProfilesList.SelectedItem is not VpnProfile profile) return;
        if (await _controller.GetStateAsync(profile) == TunnelState.Connected)
        {
            MessageBox.Show("Сначала отключите профиль.", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (MessageBox.Show($"Удалить профиль «{profile.Name}»?", "WyT-VPN", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _profileStore.Delete(profile);
        AddLog($"Профиль «{profile.Name}» удалён.");
        ReloadProfiles();
    }

    private void ActiveProfile_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) _ = RefreshStatusAsync();
    }

    private void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ProfilesList.SelectedItem is VpnProfile profile)
            ActiveProfileCombo.SelectedItem = profile;
    }

    private void AddLog(string message)
    {
        _logs.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {message}");
        while (_logs.Count > 500) _logs.RemoveAt(_logs.Count - 1);
    }

    private void ShowPage(UIElement page)
    {
        foreach (var item in _pages) item.Visibility = item == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Dashboard_Click(object sender, RoutedEventArgs e) => ShowPage(DashboardPage);
    private void Profiles_Click(object sender, RoutedEventArgs e) => ShowPage(ProfilesPage);
    private void Dns_Click(object sender, RoutedEventArgs e) => ShowPage(DnsPage);
    private void Settings_Click(object sender, RoutedEventArgs e) => ShowPage(SettingsPage);
    private void Logs_Click(object sender, RoutedEventArgs e) => ShowPage(LogsPage);
}