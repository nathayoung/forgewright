using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel;
using WinUIMail.Core.Accounts;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsPage()
    {
        Shell = App.Services.GetRequiredService<ShellViewModel>();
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

    public ShellViewModel Shell { get; }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is { } window)
        {
            await window.ShowAddAccountDialogAsync();
        }
    }

    private async void RemoveAccount_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not MailAccount account) return;

        var confirm = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Remove {account.EmailAddress}?",
            Content = "Mail downloaded to this PC and the saved password are deleted. Nothing changes on the mail server, and you can add the account again later.",
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await confirm.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            await Shell.RemoveAccountAsync(account);
        }
        catch (Exception ex)
        {
            Shell.ErrorMessage = $"Couldn't remove {account.EmailAddress}: {ex.Message}";
        }
    }
}
