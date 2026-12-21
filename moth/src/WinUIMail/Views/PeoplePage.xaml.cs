using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using WinUIMail.Core.Contacts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Sending;
using WinUIMail.Models;
using WinUIMail.Services;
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
        Loaded += async (_, _) =>
        {
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            UpdateLayoutMode();
            await ViewModel.LoadAsync();
        };
        Unloaded += (_, _) => ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
    }

    public PeopleViewModel ViewModel { get; }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _narrow = e.NewSize.Width < NarrowWidth;
        UpdateLayoutMode();
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PeopleViewModel.Selected)) UpdateLayoutMode();
        // A new list starts at the top; go back to the highlighted person once the rows are there.
        if (e.PropertyName == nameof(PeopleViewModel.ListSelection) && ViewModel.ListSelection is { } row)
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (ReferenceEquals(ViewModel.ListSelection, row)) ContactList.ScrollIntoView(row);
            });
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ViewModel.Show(null);

    private void Birthday_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ContactItem person) ViewModel.Show(person);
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

    private void Edit_Click(object sender, RoutedEventArgs e) => ForOneBook(EditButton, b => b.Contact.IsLocal ? "Edit on this PC" : $"Edit in {b.Label}", async book =>
        await ContactEditor.EditAsync(XamlRoot, book.Contact, ViewModel.Books, ViewModel.DefaultBook,
            (_, contact) => ViewModel.UpdateAsync(book.Contact, contact)));

    private void Delete_Click(object sender, RoutedEventArgs e) => ForOneBook(DeleteButton, b => b.Contact.IsLocal ? "Delete from this PC" : $"Delete from {b.Label}", async book =>
    {
        var where = book.Contact.IsLocal ? "from this PC" : $"from {book.Label}, on every device that uses that account";
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Delete {book.Contact.Name}?",
            Content = $"The contact is deleted {where}. Their mail stays.",
            PrimaryButtonText = "Delete",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary) await ViewModel.DeleteAsync(book.Contact);
    });

    /// <summary>Does <paramref name="action"/> to the person's contact, asking which one if they are in several address books.</summary>
    private void ForOneBook(FrameworkElement button, Func<PersonBook, string> text, Func<PersonBook, Task> action)
    {
        if (ViewModel.Selected is { } item) Choose(button, item.Books, text, action);
    }

    /// <summary>Goes ahead with the only choice there is, or shows a menu of them under the button.</summary>
    private static async void Choose<T>(FrameworkElement button, IReadOnlyList<T> choices, Func<T, string> text, Func<T, Task> action)
    {
        try
        {
            if (choices.Count == 1) await action(choices[0]);
            if (choices.Count < 2) return;
            var menu = new MenuFlyout();
            foreach (var choice in choices)
            {
                var entry = new MenuFlyoutItem { Text = text(choice) };
                entry.Click += (_, _) => Choose(button, [choice], text, action);
                menu.Items.Add(entry);
            }
            menu.ShowAt(button);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "People page");
        }
    }

    private async void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is { } item) await ViewModel.ToggleFavoriteAsync(item);
    }

    private async void Save_Click(SplitButton sender, SplitButtonClickEventArgs args)
    {
        if (ViewModel.Selected is { } item) await ViewModel.SaveUnsavedAsync(item, ViewModel.DefaultBook);
    }

    private void SaveMenu_Opening(object sender, object e)
    {
        SaveMenu.Items.Clear();
        foreach (var book in ViewModel.Books)
        {
            var entry = new MenuFlyoutItem { Text = book.AccountId is null ? "Save on this PC" : $"Save in {book.Label}" };
            entry.Click += async (_, _) =>
            {
                if (ViewModel.Selected is { } item) await ViewModel.SaveUnsavedAsync(item, book);
            };
            SaveMenu.Items.Add(entry);
        }
    }

    private void AllMail_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected is not { } item || App.MainWindow is not { } window) return;
        var addresses = item.Person.Emails.Select(v => v.Value.Trim()).Where(a => a.Contains('@')).ToList();
        Choose(AllMailButton, addresses, a => a, window.SearchMailAsync);
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PersonDetail detail) return;
        var data = new DataPackage();
        data.SetText(detail.Value);
        Clipboard.SetContent(data);
    }

    /// <summary>Writes to the address, calls the number with the PC's phone app, or opens the place in a web map.</summary>
    private async void Detail_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not PersonDetail detail || ViewModel.Selected is not { } item) return;
        if (detail.Kind == PersonDetailKind.Email)
        {
            Compose(new EmailAddress(item.Name, detail.Value));
            return;
        }

        var target = detail.Kind == PersonDetailKind.Phone
            ? "tel:" + new string(detail.Value.Where(c => char.IsAsciiDigit(c) || c is '+' or '*' or '#').ToArray()).Replace("#", "%23")
            : "https://www.bing.com/maps?q=" + Uri.EscapeDataString(detail.Value.ReplaceLineEndings(", "));
        try
        {
            await Windows.System.Launcher.LaunchUriAsync(new Uri(target));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            CrashReporter.Report(ex, "Opening a phone number or address");
        }
    }

    private async void Connect_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is FeatureAccountItem item) await ViewModel.ConnectAsync(item);
    }

    private void ErrorBar_Closed(InfoBar sender, InfoBarClosedEventArgs args) => ViewModel.ErrorMessage = null;

    private void Email_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Selected?.Person.Contacts.SelectMany(c => c.MailAddresses).FirstOrDefault() is { } address)
            Compose(address with { Name = ViewModel.Selected.Name });
    }

    /// <summary>A new message to <paramref name="to"/>, from the contact's own account if it is a mail account here.</summary>
    private void Compose(EmailAddress to)
    {
        var accounts = App.Services.GetRequiredService<ShellViewModel>().Accounts;
        if (accounts.Count == 0) return;
        var from = accounts.FirstOrDefault(a => ViewModel.Selected?.Person.Contacts.Any(c => c.AccountId == a.Id) == true) ?? accounts[0];
        ComposeWindow.Open(ComposeStart.New(from.Id) with { To = [to] });
    }

    private async void RecentMail_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is RecentMailItem mail && App.MainWindow is { } window)
            await window.OpenMessageFromPageAsync(mail.Id, window.ShowPeople);
    }
}
