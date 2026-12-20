using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core;

namespace WinUIMail.Views;

// Settings > Import and export.
public sealed partial class SettingsPage
{
    private void ShowTransferSettings()
    {
        ImportExportSwitch.IsOn = _settings.ImportExportEnabled;
        ExportFormatCombo.SelectedIndex = (int)_settings.DefaultExportFormat;
        ImportMarkReadSwitch.IsOn = _settings.ImportMarkRead;
        EnableTransferCards();
    }

    private void EnableTransferCards() =>
        ExportFormatCard.IsEnabled = ImportMarkReadCard.IsEnabled = _settings.ImportExportEnabled;

    private void ImportExportSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.ImportExportEnabled = ImportExportSwitch.IsOn;
        EnableTransferCards();
    }

    private void ExportFormatCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ExportFormatCombo.SelectedIndex >= 0) _settings.DefaultExportFormat = (ExportFormat)ExportFormatCombo.SelectedIndex;
    }

    private void ImportMarkReadSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.ImportMarkRead = ImportMarkReadSwitch.IsOn;
}
