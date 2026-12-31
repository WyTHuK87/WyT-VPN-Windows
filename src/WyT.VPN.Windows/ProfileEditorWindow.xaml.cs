using System.Windows;
using WpfMessageBox = System.Windows.MessageBox;

namespace WyT.VPN.Windows;

public partial class ProfileEditorWindow : Window
{
    public string ProfileName => NameBox.Text.Trim();
    public string ConfigText => ConfigBox.Text;

    public ProfileEditorWindow(string name, string config)
    {
        InitializeComponent();
        NameBox.Text = name;
        ConfigBox.Text = config;
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(ProfileName))
        {
            WpfMessageBox.Show("Укажите название профиля.", "WyT-VPN", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}