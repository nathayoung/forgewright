using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

/// <summary>
/// The add-account form. Stays open with an error message until the server accepts the sign-in;
/// closes itself after a successful Sign in with Microsoft/Google.
/// </summary>
public sealed partial class AddAccountDialog : ContentDialog
{
    /// <param name="again">An account Moth has already, to sign in to it again.</param>
    public AddAccountDialog(Core.Accounts.MailAccount? again = null)
    {
        ViewModel = App.Services.GetRequiredService<AccountSetupViewModel>();
        if (again is not null) ViewModel.SignInAgainTo(again);
        InitializeComponent();
    }

    public AccountSetupViewModel ViewModel { get; }

    private async void OnMicrosoftClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (await ViewModel.SignInWithMicrosoftAsync()) Hide();
    }

    private async void OnGoogleClick(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (await ViewModel.SignInWithGoogleAsync()) Hide();
    }

    private async void OnSignInClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        // Hold the dialog open while the server is checked; cancel the close if sign-in fails.
        var deferral = args.GetDeferral();
        try
        {
            args.Cancel = !await ViewModel.SignInAsync();
        }
        finally
        {
            deferral.Complete();
        }
    }
}
