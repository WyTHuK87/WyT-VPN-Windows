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
    private readonly DispatcherTimer _statusTimer;
    private bool _operationInProgress;
    private bool _pollInProgress;

    public MainWindow()
    {
        InitializeComponent();
        ProfilesList.ItemsSource = _profiles;
        ReloadProfiles();

        EngineStatus.Text = _controller.EngineAvailable
            ? "Движок AmneziaWG готов"
            : "Движок AmneziaWG не найден в папке bin\\engine";

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statusTimer.Tick += async (_, _) => await RefreshStatusAsync();
        _statusTimer.Start();
        Loaded += async (_, _) => await RefreshStatusAsync();
        Closed += (_, _) => _statusTimer.Stop();
    }

    private VpnProfile? SelectedProfile => ProfilesList.SelectedItem as VpnProfile;

    private void ReloadProfiles(string? selectedName = null)
    {
        _profiles.Clear();
        foreach (var profile in _profileStore.GetProfiles())
            _profiles.Add(profile);

        ProfilesList.SelectedItem = _profiles.FirstOrDefault(p => p.Name == selectedName)
            ?? _profiles.FirstOrDefault();

        UpdateButton(TunnelState.Disconnected);
        _ = RefreshStatusAsync();
    }

    private async Task RefreshStatusAsync()
    {
        if (_pollInProgress || _operationInProgress)
            return;

        _pollInProgress = true;
        try
        {
            var profile = SelectedProfile;
            var state = await _controller.GetStateAsync(profile);
            if (state == TunnelState.MissingEngine)
            {
                ConnectionStatus.Text = "Движок не найден";
                ConnectionDetails.Text = "Проверьте папку bin\\engine";
            }
            else if (state == TunnelState.Connected)
            {
                ConnectionStatus.Text = "Подключено";
                ConnectionDetails.Text = profile?.Name ?? "Активный профиль";
            }
            else
            {
                ConnectionStatus.Text = "Отключено";
                ConnectionDetails.Text = profile is null ? "Импортируйте профиль .conf" : profile.Name;
            }

            UpdateButton(state);
        }
        catch (Exception ex)
        {
            ConnectionStatus.Text = "Ошибка";
            ConnectionDetails.Text = ex.Message;
            ToggleConnectionButton.IsEnabled = false;
        }
        finally
        {
            _pollInProgress = false;
        }
    }

    private void UpdateButton(TunnelState state)
    {
        ToggleConnectionButton.Content = state == TunnelState.Connected ? "Отключить" : "Включить";
        ToggleConnectionButton.IsEnabled =
            !_operationInProgress && _controller.EngineAvailable && SelectedProfile is not null;
    }

    private async void ToggleConnection_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedProfile is not { } profile || _operationInProgress)
            return;

        _operationInProgress = true;
        ToggleConnectionButton.IsEnabled = false;
        try
        {
            var state = await _controller.GetStateAsync(profile);
            if (state == TunnelState.Connected)
            {
                ConnectionStatus.Text = "Отключение...";
                await _controller.DisconnectAsync(profile);
            }
            else
            {
                ConnectionStatus.Text = "Подключение...";
                await _controller.ConnectAsync(profile);
            }
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            MessageBox.Show("Запрос прав администратора был отменён.", "WyT-VPN",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operationInProgress = false;
            await RefreshStatusAsync();
        }
    }

    private void ImportProfile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Конфигурации AmneziaWG (*.conf)|*.conf",
            Multiselect = true,
            Title = "Импорт профиля AmneziaWG"
        };

        if (dialog.ShowDialog(this) != true)
            return;

        string? lastImported = null;
        foreach (var file in dialog.FileNames)
        {
            try
            {
                lastImported = _profileStore.Import(file).Name;
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Не удалось импортировать {Path.GetFileName(file)}:\n{ex.Message}",
                    "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        ReloadProfiles(lastImported);
    }

    private async void ProfilesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded)
            await RefreshStatusAsync();
    }
}