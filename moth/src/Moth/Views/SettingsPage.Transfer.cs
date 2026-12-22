using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moth.Core;

namespace Moth.Views;

// Settings > Import and export.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Import and export settings. Called once from the constructor.</summary>
    private void ShowTransferSettings() =>
        Choose(ExportFormatCombo, (int)_settings.DefaultExportFormat, i => _settings.DefaultExportFormat = (ExportFormat)i);
}
