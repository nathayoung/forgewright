using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Moth.Views;

public sealed partial class WelcomePage : Page
{
    public WelcomePage()
    {
        InitializeComponent();
    }

    private async void AddAccount_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindow is { } window)
        {
            await window.ShowAddAccountDialogAsync();
        }
    }
}
