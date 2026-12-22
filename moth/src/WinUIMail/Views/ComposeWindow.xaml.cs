using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using WinUIMail.Core;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Appearance;
using WinUIMail.Core.Mail;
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
        settings.Follow(this);
        Editor.FontSize = ReadingTextSize.Normal.FontSize();

        AppWindow.Resize(new Windows.Graphics.SizeInt32(Scale(760), Scale(720)));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = Scale(420);
            presenter.PreferredMinimumHeight = Scale(400);
        }

        ShowOriginal(settings);
        FillEditor(settings);
        _signatureAccount = ViewModel.SelectedAccount;
        ViewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ComposeViewModel.SelectedAccount)) SwapSignature(settings);
        };
        AppWindow.Closing += AppWindow_Closing;

        TemplatesButton.Visibility = settings.TemplatesInCompose ? Visibility.Visible : Visibility.Collapsed;

        // Address suggestions under To, Cc and Bcc, from the people in mail on this PC and saved contacts.
        ContactSuggestions? contacts = null;
        foreach (var box in new[] { ToBox, CcBox, BccBox }) AddressSuggester.Attach(box, () => contacts);
        _ = LoadContactsAsync();
        async Task LoadContactsAsync()
        {
            try
            {
                // Saved contacts (People) are suggested too, unless turned off in Settings > People.
                var book = settings.ContactsEnabled && settings.ContactsInSuggestions
                    ? await App.Services.GetRequiredService<WinUIMail.Core.Contacts.ContactsService>().GetAddressBookAsync()
                    : null;
                contacts = await App.Services.GetRequiredService<MailService>().GetContactSuggestionsAsync(book);
            }
            catch (Exception ex)
            {
                CrashReporter.Report(ex, "Loading address suggestions");
            }
        }

        // Saves a draft every minute while there is something new, so a crash or power cut loses little.
        _autosave = DispatcherQueue.CreateTimer();
        _autosave.Interval = TimeSpan.FromMinutes(1);
        _autosave.Tick += async (_, _) =>
        {
            if (ViewModel.CanEdit && ViewModel.HasChanges(Typed())) await ViewModel.SaveDraftAsync(Typed(), quiet: true);
        };
        _autosave.Start();
        Closed += (_, _) => _autosave.Stop();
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

    private readonly Microsoft.UI.Dispatching.DispatcherQueueTimer _autosave;

    private MailAccount? _signatureAccount;

    /// <summary>Picking another From account swaps the old account's signature (if still there, unchanged) for the new one's.</summary>
    private void SwapSignature(AppSettings settings)
    {
        var previous = _signatureAccount;
        _signatureAccount = ViewModel.SelectedAccount;
        if (previous is null || ViewModel.SelectedAccount is not { } account || previous.Id == account.Id) return;

        var oldSignature = settings.GetSignature(previous.Id).Replace("\n", "\r");
        var newSignature = settings.GetSignature(account.Id).Replace("\n", "\r");
        Editor.Document.GetText(TextGetOptions.None, out var text);
        var body = text.TrimEnd('\r');
        if (oldSignature.Length > 0)
        {
            if (!body.EndsWith(oldSignature, StringComparison.Ordinal)) return; // edited by hand: leave it
            var start = body.Length - oldSignature.Length;
            Editor.Document.GetRange(start, start + oldSignature.Length).SetText(TextSetOptions.None, newSignature);
        }
        else if (newSignature.Length > 0)
        {
            // Before the story's closing paragraph mark, which can't have text after it.
            var end = Math.Max(0, Editor.Document.GetRange(0, TextConstants.MaxUnitCount).EndPosition - 1);
            Editor.Document.GetRange(end, end).SetText(TextSetOptions.None, "\r\r" + newSignature);
        }
    }

    /// <summary>
    /// Starts the editor with a reopened draft's text, or with the account's signature under two empty lines (new mail
    /// always; replies and forwards when Settings > Writing says so). The cursor starts at the top.
    /// </summary>
    private void FillEditor(AppSettings settings)
    {
        var listIndent = (float)Editor.FontSize;
        if (ViewModel.Start.Text is { } draft)
        {
            ComposedTextWriter.Write(Editor.Document, draft, listIndent);
            ViewModel.SetStartText(draft);
            return;
        }

        if (ViewModel.SelectedAccount is not { } account) return;
        if (ViewModel.Start.Kind != ComposeKind.New && !settings.SignatureOnReplies) return;
        var signature = settings.GetSignature(account.Id);
        if (signature.Length == 0) return;

        var text = ComposedText.FromPlainText("\n\n" + signature);
        ComposedTextWriter.Write(Editor.Document, text, listIndent);
        ViewModel.SetStartText(text);
    }

    /// <summary>Opens a saved draft (from a Drafts folder) in a new mail window.</summary>
    public static async Task<bool> OpenDraftAsync(long messageId, Action<string> showError)
    {
        try
        {
            Open(await App.Services.GetRequiredService<MailService>().OpenDraftAsync(messageId));
            return true;
        }
        catch (Exception ex)
        {
            showError($"Couldn't open the draft. {MailErrorMessages.Describe(ex)}");
            return false;
        }
    }

    /// <summary>Opens a new mail window for <paramref name="start"/>.</summary>
    public static void Open(ComposeStart start)
    {
        var shell = App.Services.GetRequiredService<ShellViewModel>();
        var viewModel = new ComposeViewModel(App.Services.GetRequiredService<MailService>(),
            App.Services.GetRequiredService<OutboxViewModel>(), shell.Accounts.ToList(), start);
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
                : new MailBodyRenderer(OpenLinkAsync, settings.Theme == ElementTheme.Default ? ((FrameworkElement)Content).ActualTheme : settings.Theme, settings.ReadingTextSize.Scale()).Render(document);
        }
        catch (Exception ex)
        {
            // A message Moth can't draw is quoted as plain text; the log says why, so it can be fixed.
            CrashReporter.Report(ex, "Drawing the message being replied to");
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

    private async void Send_Click(object sender, RoutedEventArgs e) => await SendAsync(null);

    private async Task SendAsync(DateTimeOffset? sendAt)
    {
        if (!ViewModel.CanEdit) return;
        if (string.IsNullOrWhiteSpace(ViewModel.Subject) &&
            !await ConfirmAsync("Send without a subject?", "This message has no subject.", "Send", "Don't send"))
            return;

        // Only what is typed here: a reply's subject and quoted text are the other person's words.
        if (ViewModel.Attachments.Count == 0 && App.Services.GetRequiredService<Services.AppSettings>().AttachmentReminder &&
            AttachmentReminder.FindMention(ViewModel.Start.Kind == ComposeKind.New ? ViewModel.Subject : null, Typed().ToPlainText()) is { } word &&
            !await ConfirmAsync("Send without an attachment?", $"You wrote \u201C{word}\u201D, but no file is attached.", "Send anyway", "Go back"))
            return;

        if (await ViewModel.SendAsync(Typed(), sendAt))
        {
            _closingConfirmed = true;
            Close();
        }
    }

    /// <summary>Send later choices, worked out when the menu opens: in an hour, this evening, tomorrow morning, Monday morning, or a picked time.</summary>
    private void SendLaterMenu_Opening(object sender, object e)
    {
        SendLaterMenu.Items.Clear();
        var now = DateTime.Now;
        void Add(string label, DateTime at)
        {
            var item = new MenuFlyoutItem { Text = $"{label} ({at:ddd h:mm tt})" };
            item.Click += async (_, _) => await SendAsync(new DateTimeOffset(at));
            SendLaterMenu.Items.Add(item);
        }

        Add("In 1 hour", now.AddHours(1));
        if (now.Hour < 17) Add("This evening", now.Date.AddHours(18));
        Add("Tomorrow morning", now.Date.AddDays(1).AddHours(8));
        // Next Monday, unless that is tomorrow (already offered).
        var daysToMonday = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        if (daysToMonday == 0) daysToMonday = 7;
        if (daysToMonday > 1) Add("Monday morning", now.Date.AddDays(daysToMonday).AddHours(8));

        SendLaterMenu.Items.Add(new MenuFlyoutSeparator());
        var pick = new MenuFlyoutItem { Text = "Pick a date and time..." };
        pick.Click += async (_, _) => await PickSendTimeAsync();
        SendLaterMenu.Items.Add(pick);
    }

    private async Task PickSendTimeAsync()
    {
        var tomorrow = DateTime.Today.AddDays(1).AddHours(8);
        var date = new CalendarDatePicker { Header = "Date", Date = tomorrow, MinDate = DateTime.Today, HorizontalAlignment = HorizontalAlignment.Stretch };
        var time = new TimePicker { Header = "Time", Time = tomorrow.TimeOfDay, MinuteIncrement = 5, HorizontalAlignment = HorizontalAlignment.Stretch };
        var dialog = Dialog("Send later", string.Empty, "Schedule", "Cancel");
        dialog.Content = new StackPanel { Spacing = 12, MinWidth = 280, Children = { date, time } };
        dialog.DefaultButton = ContentDialogButton.Primary;
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || date.Date is not { } day) return;

        var at = day.Date + time.Time;
        if (at <= DateTime.Now)
        {
            ViewModel.ErrorMessage = "That time has already passed. Pick a later one.";
            return;
        }

        await SendAsync(new DateTimeOffset(at));
    }

    private async void Discard_Click(object sender, RoutedEventArgs e)
    {
        if (!await ConfirmAsync("Discard this message?", "What you wrote will be lost, and its draft deleted.", "Discard", "Keep writing"))
            return;

        _closingConfirmed = true;
        Close();
        await ViewModel.DiscardAsync();
    }

    private async void SaveDraft_Click(object sender, RoutedEventArgs e) => await ViewModel.SaveDraftAsync(Typed());

    /// <summary>Closing with unsaved writing offers to keep it as a draft.</summary>
    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_closingConfirmed || !ViewModel.IsSending && !ViewModel.HasChanges(Typed())) return;
        args.Cancel = true;
        if (ViewModel.IsSending) return; // let it finish; the window closes itself when sent

        var dialog = Dialog("Save this message as a draft?",
            "It hasn't been sent. A draft goes in your Drafts folder, where you can finish it later.", "Save draft", "Keep writing");
        dialog.SecondaryButtonText = "Don't save";
        dialog.DefaultButton = ContentDialogButton.Primary;
        switch (await dialog.ShowAsync())
        {
            case ContentDialogResult.Primary:
                if (!await ViewModel.SaveDraftAsync(Typed())) return; // the error shows; the window stays
                break;
            case ContentDialogResult.Secondary:
                break;
            default:
                return;
        }

        _closingConfirmed = true;
        Close();
    }

    private ContentDialog Dialog(string title, string text, string yes, string no) => new()
    {
        XamlRoot = Content.XamlRoot,
        Title = title,
        Content = text,
        PrimaryButtonText = yes,
        CloseButtonText = no,
        DefaultButton = ContentDialogButton.Close,
        RequestedTheme = (Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
    };

    private async Task<bool> ConfirmAsync(string title, string text, string yes, string no) =>
        await Dialog(title, text, yes, no).ShowAsync() == ContentDialogResult.Primary;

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
