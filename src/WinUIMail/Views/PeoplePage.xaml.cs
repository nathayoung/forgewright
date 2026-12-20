using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;
using WinUIMail.Models;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

/// <summary>The People page. The list, sync and saving live in <see cref="PeopleViewModel"/>.</summary>
public sealed partial class PeoplePage : Page
{
    /// <summary>Below this width the list and the details take turns (with a back button) instead of sitting side by side.</summary>
    private const double NarrowWidth = 680;

    private bool _narrow;

    public PeoplePage()
    {
        ViewModel = App.Services.GetRequiredService<PeopleViewModel>();
        InitializeComponent();
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    public PeopleViewModel ViewModel { get; }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _narrow = e.NewSize.Width < NarrowWidth;
        UpdateLayoutMode();
    }

    private void ContactList_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateLayoutMode();

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.Selected = null;
        UpdateLayoutMode();
    }

    /// <summary>Wide: list and details side by side. Narrow: the list, or the selected person with a back button.</summary>
    private void UpdateLayoutMode()
    {
        if (!_narrow)
        {
            ListColumn.Width = new GridLength(340);
            DetailColumn.Width = new GridLength(1, GridUnitType.Star);
            ListPane.Visibility = DetailPane.Visibility = Visibility.Visible;
            BackButton.Visibility = Visibility.Collapsed;
            Grid.SetColumn(DetailPane, 1);
            return;
        }

        var showDetails = ViewModel.HasSelection;
        ListColumn.Width = new GridLength(1, GridUnitType.Star);
        DetailColumn.Width = new GridLength(0);
        ListPane.Visibility = showDetails ? Visibility.Collapsed : Visibility.Visible;
        DetailPane.Visibility = showDetails ? Visibility.Visible : Visibility.Collapsed;
        BackButton.Visibility = Visibility.Visible;
        Grid.SetColumn(DetailPane, 0);
    }

    private async void New_Click(object sender, RoutedEventArgs e) =>
        await ContactEditor.EditAsync(XamlRoot, null, ViewModel.Books, ViewModel.DefaultBook,
            (book, contact) => ViewModel.CreateAsync(book ?? ViewModel.DefaultBook, contact));

    private async void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } item) return;
        await ContactEditor.EditAsync(XamlRoot, item.Contact, ViewModel.Books, ViewModel.DefaultBook,
            (_, contact) => ViewModel.UpdateAsync(item, contact));
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } item) return;
        var where = item.Contact.IsLocal ? "from this PC" : $"from {item.BookLabel}, on every device that uses that account";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Delete {item.Name}?",
            Content = $"The contact is deleted {where}. Their mail stays.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ViewModel.DeleteAsync(item);
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FeatureAccountItem item) await ViewModel.ConnectAsync(item);
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ErrorMessage = null;

    private void Email_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected?.Contact.MailAddresses.FirstOrDefault() is { } address) Compose(address);
    }

    private void EmailAddress_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string address && ViewModel.Selected is { } item)
            Compose(new EmailAddress(item.Name, address));
    }

    /// <summary>A new message to <paramref name="to"/>, from the contact's own account if it is a mail account here.</summary>
    private void Compose(EmailAddress to)
    {
        var accounts = App.Services.GetRequiredService<ShellViewModel>().Accounts;
        if (accounts.Count == 0) return;
        var from = accounts.FirstOrDefault(a => a.Id == ViewModel.Selected?.Contact.AccountId) ?? accounts[0];
        ComposeWindow.Open(ComposeStart.New(from.Id) with { To = [to] });
    }

    private async void RecentMail_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecentMailItem mail && App.MainWindow is { } window)
            await window.OpenMessageFromPageAsync(mail.Id, window.ShowPeople);
    }
}
