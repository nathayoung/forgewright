using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel;

namespace WinUIMail.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        InitializeComponent();

        var root = App.MainWindow?.Content as FrameworkElement;
        ThemeRadioButtons.SelectedIndex = root?.RequestedTheme switch
        {
            ElementTheme.Light => 1,
            ElementTheme.Dark => 2,
            _ => 0,
        };

        var v = Package.Current.Id.Version;
        VersionText.Text = $"WinUI Mail {v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
    }

    private void ThemeRadioButtons_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Placeholder: applies for this session only. Persisting the choice comes with real settings storage.
        if (App.MainWindow?.Content is FrameworkElement root)
        {
            root.RequestedTheme = ThemeRadioButtons.SelectedIndex switch
            {
                1 => ElementTheme.Light,
                2 => ElementTheme.Dark,
                _ => ElementTheme.Default,
            };
        }
    }
}
