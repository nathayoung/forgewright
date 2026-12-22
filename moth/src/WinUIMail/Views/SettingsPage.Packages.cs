using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Packages.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Packages settings. Called once from the constructor.</summary>
    private void ShowPackageSettings()
    {
        Bind(PackageLookBackCombo, AppSettings.PackageLookBackChoices, d => $"{d} days", _settings.PackageLookBackDays, v => _settings.PackageLookBackDays = v);
        Bind(PackageStaleCombo, AppSettings.PackageStaleChoices, d => $"{d} days", _settings.PackageStaleDays, v => _settings.PackageStaleDays = v);
    }
}
