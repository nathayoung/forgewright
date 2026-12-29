using Moth.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;
using Moth.Core.Shipping;
using Moth.Models;
using Moth.ViewModels;

namespace Moth.Views;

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

    /// <summary>
    /// Asks for tracking numbers or a shipping email copied from anywhere (and an optional name), shows what it finds in
    /// it, and adds that.
    /// </summary>
    private async void Add_Click(object sender, RoutedEventArgs e)
    {
        var input = new TextBox
        {
            Header = "Tracking number or shipping email",
            PlaceholderText = "Paste a tracking number, an Amazon order number, or a whole shipping email",
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 96,
            MaxHeight = 200,
        };
        ScrollViewer.SetVerticalScrollBarVisibility(input, ScrollBarVisibility.Auto);
        var found = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(found, AutomationLiveSetting.Polite);
        var name = new TextBox { Header = "Name (optional)", PlaceholderText = "For example New headphones" };
        var problem = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        }.Follow(TextBlock.ForegroundProperty, "SystemFillColorCriticalBrush");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Add a package",
            Content = new StackPanel { Spacing = 12, MinWidth = 320, Children = { input, found, name, problem } },
            PrimaryButtonText = "Add",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };

        // The formatted copy of what was pasted: a text box keeps only the text, and the carrier's link may hold the number.
        string? html = null;
        PastedPackages Read() => PastedPackages.Read(input.Text, string.IsNullOrWhiteSpace(input.Text) ? null : html);
        void ShowFound()
        {
            var pasted = Read();
            found.Text = string.Join("\n", pasted.Numbers.Select(n =>
                $"{Carriers.Name(n.Carrier)}: {Carriers.DisplayNumber(n.Number)}" +
                (pasted.Status == PackageStatus.Unknown ? "" : $" · {ShippingEmails.Describe(pasted.Status)}")));
            found.Visibility = pasted.Numbers.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            problem.Visibility = Visibility.Collapsed;
        }
        async Task<bool> AddAsync()
        {
            if (await ViewModel.AddAsync(Read(), name.Text) is not { } error) return true;
            problem.Text = error;
            problem.Visibility = Visibility.Visible;
            return false;
        }

        input.TextChanged += (_, _) => ShowFound();
        input.Paste += async (_, _) =>
        {
            html = await CopiedHtmlAsync();
            ShowFound();
        };
        // Enter adds, as in a one-line box; Shift+Enter starts a new line.
        input.PreviewKeyDown += async (_, args) =>
        {
            if (args.Key != VirtualKey.Enter ||
                InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down)) return;
            args.Handled = true;
            if (await AddAsync()) dialog.Hide();
        };
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var deferral = args.GetDeferral();
            try
            {
                args.Cancel = !await AddAsync();
            }
            finally
            {
                deferral.Complete();
            }
        };
        await dialog.ShowAsync();
    }

    /// <summary>The formatted (HTML) form of what's on the clipboard, or null when there's none or it can't be read.</summary>
    private static async Task<string?> CopiedHtmlAsync()
    {
        try
        {
            var copied = Clipboard.GetContent();
            return copied.Contains(StandardDataFormats.Html)
                ? HtmlFormatHelper.GetStaticFragment(await copied.GetHtmlFormatAsync())
                : null;
        }
        catch (Exception ex)
        {
            // Another app holds the clipboard, or its HTML is malformed. The pasted text still works.
            System.Diagnostics.Debug.WriteLine($"Moth: couldn't read the copied HTML: {ex.Message}");
            return null;
        }
    }
}
