using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using WinUIMail.Models;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

/// <summary>The Packages page. The list and the reading of emails live in <see cref="PackagesViewModel"/>.</summary>
public sealed partial class PackagesPage : Page
{
    /// <summary>Widest the column gets; it stays centered in wider windows.</summary>
    private const double MaxContentWidth = 900;

    /// <summary>Space kept on each side of the column.</summary>
    private const double SideMargin = 36;

    public PackagesPage()
    {
        ViewModel = App.Services.GetRequiredService<PackagesViewModel>();
        InitializeComponent();
        Loaded += async (_, _) => await ViewModel.LoadAsync();
    }

    public PackagesViewModel ViewModel { get; }

    private void PageScroller_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ContentColumn.Width = Math.Max(0, Math.Min(MaxContentWidth, e.NewSize.Width - 2 * SideMargin));
    }

    private static PackageItem? ItemOf(object sender) => (sender as FrameworkElement)?.Tag as PackageItem;

    private async void Scan_Click(object sender, RoutedEventArgs e) => await ViewModel.ScanAsync(userAsked: true);

    private async void Track_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.TrackingPage is { } uri) await Windows.System.Launcher.LaunchUriAsync(uri);
    }

    private async void OpenEmail_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.Package.MailMessageId is { } id && App.MainWindow is { } window)
        {
            await window.OpenMessageFromPackagesAsync(id);
        }
    }

    private void CopyNumber_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var data = new DataPackage();
        data.SetText(item.Package.TrackingNumber);
        Clipboard.SetContent(data);
    }

    private async void ToggleDelivered_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) await ViewModel.ToggleDeliveredAsync(item);
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) await ViewModel.RemoveAsync(item);
    }

    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        var box = new TextBox
        {
            Header = "Name",
            PlaceholderText = item.Package.Sender ?? "Leave empty to use the sender's name",
            Text = item.Package.Name ?? string.Empty,
        };
        box.SelectAll();
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Rename package",
            Content = box,
            PrimaryButtonText = "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.RenameAsync(item, box.Text);
        }
    }

    /// <summary>Asks for a tracking number (and an optional name) and adds it.</summary>
    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        var number = new TextBox { Header = "Tracking number", PlaceholderText = "A tracking number, or an Amazon order number" };
        var name = new TextBox { Header = "Name (optional)", PlaceholderText = "For example New headphones" };
        var problem = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Add a package",
            Content = new StackPanel { Spacing = 12, MinWidth = 320, Children = { number, name, problem } },
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                var error = await ViewModel.AddAsync(number.Text, name.Text);
                if (error is not null)
                {
                    problem.Text = error;
                    problem.Visibility = Visibility.Visible;
                    args.Cancel = true;
                }
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
    }
}
