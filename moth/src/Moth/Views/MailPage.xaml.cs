using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;
using Moth.Core;
using Moth.Core.Model;
using Moth.Models;
using Moth.Core.Appearance;
using Moth.Core.Rendering;
using Moth.Core.Sending;
using Moth.Services;
using Moth.ViewModels;

namespace Moth.Views;

public sealed partial class MailPage : Page
{
    // Counts body changes, so a slow conversion for an earlier message never replaces a newer one.
    private int _renderVersion;

    public MailPage()
    {
        ViewModel = App.Services.GetRequiredService<MailListViewModel>();
        Shell = App.Services.GetRequiredService<ShellViewModel>();
        _settings = App.Services.GetRequiredService<AppSettings>();
        _readAloud = App.Services.GetRequiredService<ReadAloud>();
        InitializeComponent();
        ApplyLayout();
        ApplyDensity();
        ApplyReadingWidth();
        SizeChanged += Page_SizeChanged;
        PaneDivider.Dragging += Divider_Dragging;
        PaneDivider.DragCompleted += Divider_DragCompleted;
        PaneDivider.ResetRequested += Divider_ResetRequested;
        AddShortcuts();
        SyncFilterMenu();
        ApplyTextSize();

        Loaded += (_, _) =>
        {
            ViewModel.PropertyChanged += ViewModel_PropertyChanged;
            ViewModel.BodyLoaded += ViewModel_ExtrasChanged;
            ViewModel.ConversationChanged += ViewModel_ExtrasChanged;
            _settings.ConversationViewChanged += Settings_ConversationViewChanged;
            _settings.SwipeChanged += Settings_SwipeChanged;
            _settings.ListLookChanged += Settings_ListLookChanged;
            _settings.ReadingWidthChanged += Settings_ReadingWidthChanged;
            ConversationItem.IsChecked = _settings.ConversationView;
            QuickReplyButton.Visibility = _settings.QuickReplies ? Visibility.Visible : Visibility.Collapsed;
            ActualThemeChanged += Page_ActualThemeChanged;
            _settings.LookChanged += Settings_LookChanged;
            _settings.ReadingButtonsChanged += Settings_ReadingButtonsChanged;
            ArrangeReadingButtons();
            _settings.ReadingPaneChanged += Settings_ReadingPaneChanged;
            _settings.ListDensityChanged += Settings_ListDensityChanged;
            _settings.ReadingTextSizeChanged += Settings_ReadingTextSizeChanged;
            _settings.MessageRendererChanged += Settings_MessageRendererChanged;
            _readAloud.SpeakingChanged += ReadAloud_SpeakingChanged;
            ApplyLayout();
            ApplyDensity();
            ApplyReadingWidth();
            ApplyPaneTheme(); // draws the message too
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, WarmUpWebView); // after the list has drawn
        };
        Unloaded += (_, _) =>
        {
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            ViewModel.BodyLoaded -= ViewModel_ExtrasChanged;
            ViewModel.ConversationChanged -= ViewModel_ExtrasChanged;
            _settings.ConversationViewChanged -= Settings_ConversationViewChanged;
            _settings.SwipeChanged -= Settings_SwipeChanged;
            _settings.ListLookChanged -= Settings_ListLookChanged;
            _settings.ReadingWidthChanged -= Settings_ReadingWidthChanged;
            ActualThemeChanged -= Page_ActualThemeChanged;
            _settings.LookChanged -= Settings_LookChanged;
            _settings.ReadingButtonsChanged -= Settings_ReadingButtonsChanged;
            _settings.ReadingPaneChanged -= Settings_ReadingPaneChanged;
            _settings.ListDensityChanged -= Settings_ListDensityChanged;
            _settings.ReadingTextSizeChanged -= Settings_ReadingTextSizeChanged;
            _settings.MessageRendererChanged -= Settings_MessageRendererChanged;
            PicturesFor(null); // stops downloads
            CloseWebView(); // frees the Edge processes while Settings or the calendar is open
            _readAloud.SpeakingChanged -= ReadAloud_SpeakingChanged;
            _readAloud.Stop();
        };
    }

    private readonly AppSettings _settings;
    private readonly ReadAloud _readAloud;

    /// <summary>The open HTML message as drawn, for Read aloud; null for plain-text messages.</summary>
    private MailDocument? _shownDocument;

    public MailListViewModel ViewModel { get; }

    public ShellViewModel Shell { get; }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MailListViewModel.Filter))
        {
            SyncFilterMenu();
        }
        else if (e.PropertyName == nameof(MailListViewModel.ReadingMessage))
        {
            _readAloud.Stop(); // a new message was opened
        }
        else if (e.PropertyName == nameof(MailListViewModel.MessageTheme))
        {
            ApplyPaneTheme();
        }
        else if (e.PropertyName is nameof(MailListViewModel.BodyHtml) or nameof(MailListViewModel.ImagesAllowed))
        {
            _ = ShowHtmlAsync(ViewModel.BodyHtml);
        }
        else if (e.PropertyName == nameof(MailListViewModel.HasSelection) && _effective == ReadingPanePosition.Off)
        {
            // One pane at a time: opening a message swaps the list for the message.
            ApplyLayout();
        }
    }

    private void Settings_ReadingPaneChanged(object? sender, EventArgs e) => ApplyLayout();

    private void Settings_ListDensityChanged(object? sender, EventArgs e) => ApplyDensity();

    /// <summary>New reading text size: resize the plain text and redraw the open HTML message (its headings scale too).</summary>
    private void Settings_ReadingTextSizeChanged(object? sender, EventArgs e)
    {
        ApplyTextSize();
        _ = ShowHtmlAsync(ViewModel.BodyHtml);
    }

    private void ApplyTextSize()
    {
        var size = _settings.ReadingTextSize.FontSize();
        HtmlBodyHost.FontSize = size;
        PlainBody.FontSize = size;
    }

    /// <summary>Where the reading pane is right now: the setting, or one pane at a time when the window is too small for it.</summary>
    private ReadingPanePosition _effective;

    /// <summary>The list size while the divider is being dragged (width, or share of the height).</summary>
    private double _dragStartSize;

    /// <summary>
    /// Arranges the list and the reading pane: side by side (right), stacked (bottom), or one at a
    /// time (off, or a window too small for the person's choice).
    /// </summary>
    private void ApplyLayout()
    {
        var chosen = _settings.ReadingPane;
        var position = _effective = AdaptiveLayout.Effective(chosen, ActualWidth, ActualHeight);
        PaneGrid.RowDefinitions.Clear();
        PaneGrid.ColumnDefinitions.Clear();
        Grid.SetRowSpan(PaneDivider, 1);
        Grid.SetColumnSpan(PaneDivider, 1);

        switch (position)
        {
            case ReadingPanePosition.Bottom:
                var fraction = AdaptiveLayout.ClampListFraction(_settings.MessageListFraction);
                PaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(fraction, GridUnitType.Star), MinHeight = AdaptiveLayout.MinStackedHeight });
                PaneGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                PaneGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1 - fraction, GridUnitType.Star), MinHeight = AdaptiveLayout.MinStackedHeight });
                Place(ListPane, 0, 0);
                Place(PaneDivider, 1, 0);
                Place(ReadingPane, 2, 0);
                PaneDivider.Orientation = Orientation.Horizontal;
                break;

            case ReadingPanePosition.Off:
                Place(ListPane, 0, 0);
                Place(PaneDivider, 0, 0);
                Place(ReadingPane, 0, 0);
                break;

            default:
                PaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CurrentListWidth()), MinWidth = AdaptiveLayout.MinListWidth });
                PaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                PaneGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                Place(ListPane, 0, 0);
                Place(PaneDivider, 0, 1);
                Place(ReadingPane, 0, 2);
                PaneDivider.Orientation = Orientation.Vertical;
                break;
        }

        var off = position == ReadingPanePosition.Off;
        var reading = ViewModel.HasSelection;
        ListPane.Visibility = off && reading ? Visibility.Collapsed : Visibility.Visible;
        ReadingPane.Visibility = off && !reading ? Visibility.Collapsed : Visibility.Visible;
        PaneDivider.Visibility = off ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Visibility = off ? Visibility.Visible : Visibility.Collapsed;

        // The menu shows the person's choice, even while a small window overrides it.
        PaneRightItem.IsChecked = chosen == ReadingPanePosition.Right;
        PaneBottomItem.IsChecked = chosen == ReadingPanePosition.Bottom;
        PaneOffItem.IsChecked = chosen == ReadingPanePosition.Off;
    }

    private double CurrentListWidth() => AdaptiveLayout.ClampListWidth(_settings.MessageListWidth, ActualWidth);

    /// <summary>Window resized: switch layouts when the choice stops (or starts) fitting, and keep the list width in bounds.</summary>
    private void Page_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (AdaptiveLayout.Effective(_settings.ReadingPane, e.NewSize.Width, e.NewSize.Height) != _effective)
        {
            ApplyLayout();
        }
        else if (_effective == ReadingPanePosition.Right && PaneGrid.ColumnDefinitions.Count > 0)
        {
            PaneGrid.ColumnDefinitions[0].Width = new GridLength(CurrentListWidth());
        }

        // Narrow list: the Sync button shows just its icon.
        SyncLabel.Visibility = _effective == ReadingPanePosition.Right && CurrentListWidth() < 340 || e.NewSize.Width < 420
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void Divider_Dragging(object? sender, double delta)
    {
        if (_effective == ReadingPanePosition.Right && PaneGrid.ColumnDefinitions.Count > 0)
        {
            if (_dragStartSize <= 0) _dragStartSize = PaneGrid.ColumnDefinitions[0].ActualWidth;
            var width = AdaptiveLayout.ClampListWidth(_dragStartSize + delta, ActualWidth);
            PaneGrid.ColumnDefinitions[0].Width = new GridLength(width);
        }
        else if (_effective == ReadingPanePosition.Bottom && PaneGrid.RowDefinitions.Count == 3 && ActualHeight > 0)
        {
            if (_dragStartSize <= 0) _dragStartSize = PaneGrid.RowDefinitions[0].ActualHeight / Math.Max(1, ActualHeight);
            var fraction = AdaptiveLayout.ClampListFraction(_dragStartSize + delta / ActualHeight);
            PaneGrid.RowDefinitions[0].Height = new GridLength(fraction, GridUnitType.Star);
            PaneGrid.RowDefinitions[2].Height = new GridLength(1 - fraction, GridUnitType.Star);
        }
    }

    /// <summary>Remembers the dragged size for next time.</summary>
    private void Divider_DragCompleted(object? sender, EventArgs e)
    {
        _dragStartSize = 0;
        if (_effective == ReadingPanePosition.Right && PaneGrid.ColumnDefinitions.Count > 0)
        {
            _settings.MessageListWidth = PaneGrid.ColumnDefinitions[0].Width.Value;
        }
        else if (_effective == ReadingPanePosition.Bottom && PaneGrid.RowDefinitions.Count == 3)
        {
            _settings.MessageListFraction = PaneGrid.RowDefinitions[0].Height.Value;
        }
    }

    /// <summary>Double-click on the divider: back to the default sizes.</summary>
    private void Divider_ResetRequested(object? sender, EventArgs e)
    {
        _settings.MessageListWidth = double.NaN;
        _settings.MessageListFraction = double.NaN;
        ApplyLayout();
    }

    /// <summary>A narrow reading pane drops the button labels and tightens the margins.</summary>
    private void ReadingPane_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        ReadingCommands.DefaultLabelPosition = width < 640 ? CommandBarDefaultLabelPosition.Collapsed : CommandBarDefaultLabelPosition.Right;
        var side = width < 480 ? 12 : 24;
        MessageHeader.Padding = new Thickness(side, 8, side, 16);
        TextScroller.Padding = new Thickness(side, 0, side, 24);
        HtmlScroller.Padding = new Thickness(side, 0, side, 24);
    }

    /// <summary>Comfortable or compact rows in the message list.</summary>
    private void ApplyDensity()
    {
        ApplyListLook();
        var compact = _settings.ListDensity == MessageListDensity.Compact;
        MessageList.ItemTemplate = (DataTemplate)Resources[compact ? "CompactTemplate" : "ComfortableTemplate"];
        ComfortableItem.IsChecked = !compact;
        CompactItem.IsChecked = compact;
    }

    private void DensityItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<MessageListDensity>(tag, out var density))
        {
            _settings.ListDensity = density;
        }
    }

    // ------------------------------------------------------------ quick actions

    private static MessageItem? RowMessage(object sender) => (sender as FrameworkElement)?.Tag as MessageItem;

    private async void ArchiveRow_Click(object sender, RoutedEventArgs e) => await ViewModel.ForEachAsync(RowMessage(sender), ViewModel.ArchiveAsync);

    private async void DeleteRow_Click(object sender, RoutedEventArgs e) => await ViewModel.ForEachAsync(RowMessage(sender), ViewModel.DeleteAsync);

    private async void Reply_Click(object sender, RoutedEventArgs e) => await ComposeAsync(ViewModel.ReadingMessage, ComposeKind.Reply);

    private async void ReplyAll_Click(object sender, RoutedEventArgs e) => await ComposeAsync(ViewModel.ReadingMessage, ComposeKind.ReplyAll);

    private async void Forward_Click(object sender, RoutedEventArgs e) => await ComposeAsync(ViewModel.ReadingMessage, ComposeKind.Forward);

    private async void ReplyRow_Click(object sender, RoutedEventArgs e) => await ComposeAsync(RowMessage(sender), ComposeKind.Reply);

    private async void ReplyAllRow_Click(object sender, RoutedEventArgs e) => await ComposeAsync(RowMessage(sender), ComposeKind.ReplyAll);

    private async void ForwardRow_Click(object sender, RoutedEventArgs e) => await ComposeAsync(RowMessage(sender), ComposeKind.Forward);

    private async void EditDraft_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.ReadingMessage is { } m) await ComposeWindow.OpenDraftAsync(m.Id, error => ViewModel.ErrorMessage = error);
    }

    /// <summary>Opens a new mail window replying to or forwarding the message.</summary>
    private async Task ComposeAsync(MessageItem? message, ComposeKind kind)
    {
        if (await ViewModel.StartComposeAsync(message, kind) is { } start) ComposeWindow.Open(start);
    }

    private async void SaveRow_Click(object sender, RoutedEventArgs e) => await SaveMessageAsync(RowMessage(sender));

    private async void SaveMessage_Click(object sender, RoutedEventArgs e) => await SaveMessageAsync(ViewModel.ReadingMessage);

    /// <summary>Asks where to save the message, then downloads it whole into an .eml file there.</summary>
    private async Task SaveMessageAsync(MessageItem? message)
    {
        if (message is null || App.MainWindow is not { } window) return;
        var picker = new Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary,
            SuggestedFileName = Path.GetFileNameWithoutExtension(MailService.SuggestedFileName(message.Summary.Subject)),
        };
        picker.FileTypeChoices.Add("Email message", [".eml"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        if (await picker.PickSaveFileAsync() is not { } file) return;

        await ViewModel.SaveMessageToFileAsync(message, file.Path);
    }

    /// <summary>
    /// Dragging a message out of the list (to the desktop or an Explorer folder) drops it there as an .eml file.
    /// The file is only downloaded when something accepts the drop, into Moth's temporary folder first.
    /// </summary>
    private void MessageList_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        if (e.Items.FirstOrDefault() is not MessageItem message)
        {
            e.Cancel = true;
            return;
        }

        // Move onto a folder in the pane; Copy (as an .eml file) onto the desktop or File Explorer.
        ViewModel.DraggedMessages = [.. e.Items.OfType<MessageItem>()];
        e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Copy |
                                    Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        e.Data.SetText(message.Subject);
        var mail = App.Services.GetRequiredService<MailService>();
        e.Data.SetDataProvider(Windows.ApplicationModel.DataTransfer.StandardDataFormats.StorageItems, async request =>
        {
            var deferral = request.GetDeferral();
            try
            {
                var temp = await Windows.Storage.ApplicationData.Current.TemporaryFolder.CreateFolderAsync(
                    "Dragged mail", Windows.Storage.CreationCollisionOption.OpenIfExists);
                var folder = await temp.CreateFolderAsync(Guid.NewGuid().ToString("N"));
                var file = await folder.CreateFileAsync(MailService.SuggestedFileName(message.Summary.Subject));
                // This runs off the UI thread, so it talks to the mail service directly, not the view model.
                await using (var stream = File.Create(file.Path))
                {
                    await mail.SaveMessageAsync(message.Id, stream);
                }

                request.SetData(new List<Windows.Storage.IStorageItem> { file });
            }
            catch (Exception)
            {
                // Offline or the message is gone: nothing is dropped. Save as (right-click) shows the reason.
            }
            finally
            {
                deferral.Complete();
            }
        });
    }

    private void MessageList_DragItemsCompleted(ListViewBase sender, DragItemsCompletedEventArgs args) =>
        ViewModel.DraggedMessages = null;

    private async void FlagRow_Click(object sender, RoutedEventArgs e) => await ViewModel.ToggleFlagRowsAsync(RowMessage(sender));

    private async void ReadRow_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.ToggleReadRowsAsync(RowMessage(sender));
    }

    /// <summary>Mouse over a row: show its archive, delete, flag and read buttons.</summary>
    private void Row_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        // Mouse only: touch and pen use the right-click (press and hold) menu.
        if (e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse) return;
        SetHoverActions(sender, Visibility.Visible);
    }

    private void Row_PointerExited(object sender, PointerRoutedEventArgs e) => SetHoverActions(sender, Visibility.Collapsed);

    private static void SetHoverActions(object row, Visibility visibility)
    {
        if (row is FrameworkElement element && element.FindName("HoverActions") is UIElement actions)
            actions.Visibility = visibility;
    }

    // ------------------------------------------------------------ filter

    private void FilterItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<MessageFilter>(tag, out var filter))
        {
            ViewModel.Filter = filter;
        }
    }

    private void SyncFilterMenu()
    {
        FilterAllItem.IsChecked = ViewModel.Filter == MessageFilter.All;
        FilterUnreadItem.IsChecked = ViewModel.Filter == MessageFilter.Unread;
        FilterFlaggedItem.IsChecked = ViewModel.Filter == MessageFilter.Flagged;
    }

    // ------------------------------------------------------------ keyboard shortcuts

    /// <summary>
    /// Mail shortcuts (listed in Settings). The single keys (Delete, Backspace, Insert) do nothing
    /// while typing in a text box, so they never act on a message by accident.
    /// </summary>
    private void AddShortcuts()
    {
        KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Add(VirtualKey.Delete, VirtualKeyModifiers.None, typing: false, () => ViewModel.ForEachAsync(ViewModel.SelectedMessage, ViewModel.DeleteAsync));
        Add(VirtualKey.Back, VirtualKeyModifiers.None, typing: false, () => ViewModel.ForEachAsync(ViewModel.SelectedMessage, ViewModel.ArchiveAsync));
        Add(VirtualKey.Insert, VirtualKeyModifiers.None, typing: false, () => ViewModel.ToggleFlagRowsAsync(ViewModel.SelectedMessage));
        Add(VirtualKey.Q, VirtualKeyModifiers.Control, typing: true, () => ViewModel.MarkRowsAsync(ViewModel.SelectedMessage, true));
        Add(VirtualKey.U, VirtualKeyModifiers.Control, typing: true, () => ViewModel.MarkRowsAsync(ViewModel.SelectedMessage, false));
        // Reading text size: Ctrl+Plus, Ctrl+Minus, Ctrl+0 (main keyboard and number pad).
        Add((VirtualKey)187 /* = + */, VirtualKeyModifiers.Control, typing: true, () => StepTextSize(1));
        Add(VirtualKey.Add, VirtualKeyModifiers.Control, typing: true, () => StepTextSize(1));
        Add((VirtualKey)189 /* - */, VirtualKeyModifiers.Control, typing: true, () => StepTextSize(-1));
        Add(VirtualKey.Subtract, VirtualKeyModifiers.Control, typing: true, () => StepTextSize(-1));
        Add(VirtualKey.Number0, VirtualKeyModifiers.Control, typing: true, () => StepTextSize(0));
        Add(VirtualKey.NumberPad0, VirtualKeyModifiers.Control, typing: true, () => StepTextSize(0));
        Add(VirtualKey.R, VirtualKeyModifiers.Control, typing: false, () => ComposeAsync(ViewModel.ReadingMessage, ComposeKind.Reply));
        Add(VirtualKey.R, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, typing: false,
            () => ComposeAsync(ViewModel.ReadingMessage, ComposeKind.ReplyAll));
        Add(VirtualKey.F, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, typing: false,
            () => ComposeAsync(ViewModel.ReadingMessage, ComposeKind.Forward));
        Add(VirtualKey.P, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, typing: false, () => ViewModel.TogglePinRowsAsync(ViewModel.SelectedMessage));
        Add(VirtualKey.V, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, typing: false, () => MoveRowsAsync(ViewModel.SelectedMessage, copy: false));
        Add(VirtualKey.P, VirtualKeyModifiers.Control, typing: false, () => PrintAsync(ViewModel.ReadingMessage));
        Add(VirtualKey.A, VirtualKeyModifiers.Control, typing: false, () =>
        {
            MessageList.SelectAll();
            return Task.CompletedTask;
        });
        Add(VirtualKey.J, VirtualKeyModifiers.Control | VirtualKeyModifiers.Shift, typing: false, () => ViewModel.ForEachAsync(ViewModel.SelectedMessage, ViewModel.JunkAsync));
        Add(VirtualKey.Z, VirtualKeyModifiers.Control, typing: false, ViewModel.UndoAsync);
        Add(VirtualKey.F5, VirtualKeyModifiers.None, typing: true, () =>
        {
            if (Shell.SyncAllCommand.CanExecute(null)) Shell.SyncAllCommand.Execute(null);
            return Task.CompletedTask;
        });

        void Add(VirtualKey key, VirtualKeyModifiers modifiers, bool typing, Func<Task> action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += async (_, args) =>
            {
                if (!typing && IsTyping()) return; // leave the key to the text box
                args.Handled = true;
                await action();
            };
            KeyboardAccelerators.Add(accelerator);
        }
    }

    /// <summary>One size bigger (+1) or smaller (-1); 0 goes back to normal.</summary>
    private Task StepTextSize(int by)
    {
        _settings.ReadingTextSize = by == 0 ? ReadingTextSize.Normal : _settings.ReadingTextSize.Step(by);
        return Task.CompletedTask;
    }

    /// <summary>True while the keyboard is in a text box (search, a dialog), where Delete and Backspace edit text.</summary>
    private bool IsTyping() =>
        XamlRoot is not null && FocusManager.GetFocusedElement(XamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox;

    private static void Place(FrameworkElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
    }

    private void ReadingPaneItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag } && Enum.TryParse<ReadingPanePosition>(tag, out var position))
        {
            _settings.ReadingPane = position;
        }
    }

    /// <summary>Reading pane off: closes the message and shows the list again.</summary>
    private void BackButton_Click(object sender, RoutedEventArgs e)
    {
        var message = ViewModel.SelectedMessage;
        ViewModel.SelectedMessage = null;
        if (message is not null) MessageList.ScrollIntoView(message);
    }

    /// <summary>
    /// Shows an HTML body as native WinUI text and pictures. The HTML is converted on a
    /// background thread, then drawn; if another message was picked meanwhile, the result is dropped.
    /// </summary>
    private async Task ShowHtmlAsync(string? html)
    {
        var version = ++_renderVersion;
        HtmlBodyHost.Content = null;
        _shownDocument = null;
        PicturesBar.IsOpen = false;
        var pictures = PicturesFor(html);
        if (html is null) return;

        try
        {
            // Converted even when the Edge engine draws the message: Read aloud uses it.
            var (document, hasPictures) = await Task.Run(() =>
                (MailHtmlConverter.Convert(html, showRemoteImages: pictures is not null), RemoteImages.Find(html).Count > 0));
            if (version != _renderVersion) return;
            ShowPicturesBar(hasPictures, allowed: pictures is not null);
            _shownDocument = document.IsEmpty ? null : document;

            if (UseWebView && await ShowInWebViewAsync(html, version, pictures))
            {
                return;
            }
            if (version != _renderVersion) return;

            ShowNativeBody();
            HtmlBodyHost.Content = document.IsEmpty
                ? MailBodyRenderer.PlainText(ViewModel.BodyText is { Length: > 0 } text ? text : "(This message has no text.)")
                : new MailBodyRenderer(OpenExternallyAsync, PaneTheme, _settings.ReadingTextSize.Scale(), pictures).Render(document);
            HtmlScroller.ChangeView(null, 0, null, disableAnimation: true);
        }
        catch (Exception ex)
        {
            if (version != _renderVersion) return;
            ShowNativeBody();
            HtmlBodyHost.Content = MailBodyRenderer.PlainText(ViewModel.BodyText ?? string.Empty);
            ViewModel.ErrorMessage = $"Couldn't show this message's formatting: {ex.Message}";
        }
    }

    /// <summary>Reads the open message aloud (sender, subject, then the text without quoted replies), or stops reading.</summary>
    private async void ReadAloud_Click(object sender, RoutedEventArgs e)
    {
        if (_readAloud.IsSpeaking)
        {
            _readAloud.Stop();
            return;
        }

        if (ViewModel.ReadingMessage is not { } message) return;
        var body = _shownDocument is { } document
            ? SpokenText.FromDocument(document)
            : SpokenText.FromPlainText(ViewModel.BodyText ?? string.Empty);
        try
        {
            await _readAloud.SpeakAsync(SpokenText.For(message.FromName, message.Subject, body));
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"Couldn't read this message aloud. Check that a voice is installed in Windows Settings > Time & language > Speech. ({ex.Message})";
        }
    }

    private void ReadAloud_SpeakingChanged(object? sender, EventArgs e) => DispatcherQueue.TryEnqueue(() =>
    {
        var speaking = _readAloud.IsSpeaking;
        ReadAloudButton.Label = speaking ? "Stop reading" : "Read aloud";
        ReadAloudIcon.Glyph = speaking ? "\uE71A" : "\uF2B7";
    });

    /// <summary>
    /// Saves the message's HTML to Moth's temporary folder and opens it in the default browser,
    /// for the odd newsletter that needs a full web layout. The saved copy carries the same
    /// lock as before (no scripts, nothing remote), so opening it doesn't tell the sender. Pictures the person
    /// allowed are put inside the copy.
    /// </summary>
    private async void OpenInBrowser_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.BodyHtml is not { } html) return;
        try
        {
            var folder = Windows.Storage.ApplicationData.Current.TemporaryFolder;
            var file = await folder.CreateFileAsync("Moth message.html", Windows.Storage.CreationCollisionOption.ReplaceExisting);
            if (PicturesFor(html) is { } pictures) html = await pictures.EmbedAsync(html);
            await Windows.Storage.FileIO.WriteTextAsync(file, HtmlBodyFrame.Wrap(html));
            if (!await Windows.System.Launcher.LaunchFileAsync(file))
                ViewModel.ErrorMessage = "Couldn't open your web browser.";
        }
        catch (Exception ex)
        {
            ViewModel.ErrorMessage = $"Couldn't open this message in the browser: {ex.Message}";
        }
    }

    private static async Task OpenExternallyAsync(string uri)
    {
        if (Uri.TryCreate(uri, UriKind.Absolute, out var target) &&
            (target.Scheme == Uri.UriSchemeHttps || target.Scheme == Uri.UriSchemeHttp || target.Scheme == Uri.UriSchemeMailto))
        {
            await Windows.System.Launcher.LaunchUriAsync(target);
        }
    }
}
