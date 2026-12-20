using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinUIMail.Core;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Rendering;
using WinUIMail.Core.Sending;
using WinUIMail.Services;
using WinUIMail.ViewModels;

namespace WinUIMail.Views;

/// <summary>
/// The new mail window: write a new message, or reply to or forward one. Each opens in its own window, so you can
/// keep reading (and open several). The message answered is shown under the editor and sent along as it was.
/// </summary>
public sealed partial class ComposeWindow : Window
{
    private bool _closingConfirmed;

    private ComposeWindow(ComposeViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Title = $"{viewModel.Title} - Moth";
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var settings = App.Services.GetRequiredService<AppSettings>();
        settings.ApplyTheme(this);
        Editor.FontSize = ReadingTextSize.Normal.FontSize();

        AppWindow.Resize(new Windows.Graphics.SizeInt32(Scale(760), Scale(720)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Scale(420);
            presenter.PreferredMinimumHeight = Scale(400);
        }

        ShowOriginal(settings);
        AppWindow.Closing += AppWindow_Closing;
        RootGrid.Loaded += (_, _) =>
        {
            // A reply starts in the text; a new mail or forward starts in To.
            if (ViewModel.Start.Kind is ComposeKind.Reply or ComposeKind.ReplyAll && ViewModel.To.Length > 0)
                Editor.Focus(FocusState.Programmatic);
            else
                ToBox.Focus(FocusState.Programmatic);
        };
    }

    public ComposeViewModel ViewModel { get; }

    /// <summary>Opens a new mail window for <paramref name="start"/>.</summary>
    public static void Open(ComposeStart start)
    {
        var shell = App.Services.GetRequiredService<ShellViewModel>();
        var viewModel = new ComposeViewModel(App.Services.GetRequiredService<MailService>(), shell.Accounts.ToList(), start);
        var window = new ComposeWindow(viewModel);
        window.Activate();
        _ = viewModel.LoadForwardedAttachmentsAsync();
    }

    private int Scale(double viewPixels)
    {
        var dpi = Content?.XamlRoot?.RasterizationScale ?? GetDpiScale();
        return (int)Math.Round(viewPixels * dpi);
    }

    private double GetDpiScale()
    {
        var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
        return dpi > 0 ? dpi / 96.0 : 1.0;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    /// <summary>Shows the answered or forwarded message under the editor, folded away.</summary>
    private void ShowOriginal(AppSettings settings)
    {
        if (ViewModel.Start.Original is not { } original) return;
        OriginalExpander.Visibility = Visibility.Visible;
        OriginalHeader.Text = original.IsForward ? "Forwarded message" : original.Header;
        UIElement content;
        try
        {
            var document = original.Html is { } html ? MailHtmlConverter.Convert(html) : MailDocument.Empty;
            content = document.IsEmpty
                ? MailBodyRenderer.PlainText(original.Text ?? string.Empty)
                : new MailBodyRenderer(OpenLinkAsync, settings.ReadingTextSize.Scale()).Render(document);
        }
        catch (Exception)
        {
            content = MailBodyRenderer.PlainText(original.Text ?? string.Empty);
        }

        OriginalHost.Content = original.IsForward
            ? new StackPanel
            {
                Spacing = 12,
                Children = { new TextBlock { Text = original.Header, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap }, content },
            }
            : content;
    }

    private static async Task OpenLinkAsync(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var target) &&
            (target.Scheme == Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeMailto))
            await Launcher.LaunchUriAsync(target);
    }

    private ComposedText Typed() => ComposedTextReader.Read(Editor.Document);

    // ------------------------------------------------------------ send, discard, close

    private async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.CanEdit) return;
        if (string.IsNullOrWhiteSpace(ViewModel.Subject) &&
            !await ConfirmAsync("Send without a subject?", "This message has no subject.", "Send", "Don't send"))
            return;

        if (await ViewModel.SendAsync(Typed()) && !ViewModel.HasWarning)
        {
            _closingConfirmed = true;
            Close();
        }
    }

    private async void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.HasChanges(Typed()) &&
            !await ConfirmAsync("Discard this message?", "What you wrote will be lost.", "Discard", "Keep writing"))
            return;

        _closingConfirmed = true;
        Close();
    }

    private void CloseWindow_Click(object sender, RoutedEventArgs e)
    {
        _closingConfirmed = true;
        Close();
    }

    /// <summary>Closing with unsent writing asks first (drafts are not kept yet).</summary>
    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closingConfirmed || ViewModel.IsSending == false && !ViewModel.HasChanges(Typed())) return;
        args.Cancel = true;
        if (ViewModel.IsSending) return; // let it finish; the window closes itself when sent

        if (await ConfirmAsync("Discard this message?", "It hasn't been sent, and what you wrote will be lost.", "Discard", "Keep writing"))
        {
            _closingConfirmed = true;
            Close();
        }
    }

    private async Task<bool> ConfirmAsync(string title, string text, string yes, string no)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = Content.XamlRoot,
            Title = title,
            Content = text,
            PrimaryButtonText = yes,
            CloseButtonText = no,
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    // ------------------------------------------------------------ attachments

    private async void Attach_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(this));
        var files = await picker.PickMultipleFilesAsync();
        foreach (var file in files)
        {
            try
            {
                var bytes = await File.ReadAllBytesAsync(file.Path);
                if (!ViewModel.AddAttachment(file.Name, bytes)) break;
            }
            catch (Exception ex)
            {
                ViewModel.ErrorMessage = $"Couldn't attach {file.Name}: {ex.Message}";
            }
        }
    }

    private void RemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ComposeAttachment attachment) ViewModel.Attachments.Remove(attachment);
    }

    // ------------------------------------------------------------ formatting

    private ITextSelection Selection => Editor.Document.Selection;

    private void Bold_Click(object sender, RoutedEventArgs e) => Toggle(f => f.Bold = FormatEffect.Toggle);

    private void Italic_Click(object sender, RoutedEventArgs e) => Toggle(f => f.Italic = FormatEffect.Toggle);

    private void Underline_Click(object sender, RoutedEventArgs e) =>
        Toggle(f => f.Underline = f.Underline == UnderlineType.None ? UnderlineType.Single : UnderlineType.None);

    private void Toggle(Action<ITextCharacterFormat> change)
    {
        change(Selection.CharacterFormat);
        Editor.Focus(FocusState.Programmatic);
    }

    private void Bullets_Click(object sender, RoutedEventArgs e) => ToggleList(MarkerType.Bullet);

    private void Numbers_Click(object sender, RoutedEventArgs e) => ToggleList(MarkerType.Arabic);

    private void ToggleList(MarkerType type)
    {
        var format = Selection.ParagraphFormat;
        if (format.ListType == type)
        {
            format.ListType = MarkerType.None;
            format.SetIndents(0, 0, 0);
        }
        else
        {
            format.ListType = type;
            format.ListStyle = MarkerStyle.Period;
            format.ListStart = 1;
            // Room for the bullet or number, about one em in from the margin.
            var em = (float)Editor.FontSize;
            format.SetIndents(-em, em * 1.5f, 0);
        }

        Editor.Focus(FocusState.Programmatic);
    }

    private void LinkFlyout_Opening(object sender, object e)
    {
        var current = Selection.Link?.Trim('"');
        LinkAddressBox.Text = string.IsNullOrEmpty(current) ? string.Empty : current;
    }

    private void LinkAddressBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter) return;
        e.Handled = true;
        InsertLink_Click(sender, new RoutedEventArgs());
    }

    /// <summary>Links the selected text, or inserts the address itself as a link when nothing is selected.</summary>
    private void InsertLink_Click(object sender, RoutedEventArgs e)
    {
        var address = LinkAddressBox.Text.Trim();
        LinkFlyout.Hide();
        if (address.Length == 0) return;
        if (!address.Contains("://") && !address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            address = address.Contains('@') && !address.Contains('/') ? "mailto:" + address : "https://" + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out _))
        {
            ViewModel.ErrorMessage = $"\"{address}\" isn't a web address.";
            return;
        }

        var selection = Selection;
        if (selection.Length == 0)
        {
            selection.TypeText(address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? address[7..] : address);
            selection.StartPosition = selection.EndPosition - (address.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? address.Length - 7 : address.Length);
        }

        selection.Link = $"\"{address}\"";
        selection.Collapse(false);
        Editor.Focus(FocusState.Programmatic);
    }
}
