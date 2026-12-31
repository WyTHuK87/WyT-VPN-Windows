using System.Windows;
using System.Windows.Controls;

namespace WyT.VPN.Windows;

public partial class MainWindow : Window
{
    private readonly UIElement[] _pages;

    public MainWindow()
    {
        InitializeComponent();
        _pages = [DashboardPage, ProfilesPage, DnsPage, SettingsPage, LogsPage];
        ShowPage(DashboardPage);
    }

    private void ShowPage(UIElement page)
    {
        foreach (var item in _pages)
            item.Visibility = item == page ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Dashboard_Click(object sender, RoutedEventArgs e) => ShowPage(DashboardPage);
    private void Profiles_Click(object sender, RoutedEventArgs e) => ShowPage(ProfilesPage);
    private void Dns_Click(object sender, RoutedEventArgs e) => ShowPage(DnsPage);
    private void Settings_Click(object sender, RoutedEventArgs e) => ShowPage(SettingsPage);
    private void Logs_Click(object sender, RoutedEventArgs e) => ShowPage(LogsPage);
}
