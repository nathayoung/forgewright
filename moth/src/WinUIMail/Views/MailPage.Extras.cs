using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core;
using WinUIMail.Core.Mail;
using WinUIMail.Core.Model;
using WinUIMail.Models;

namespace WinUIMail.Views;

// The parts of the reading pane above the text that depend on the message: its conversation, a meeting invitation,
// Unsubscribe, and the attachments. Also pin, snooze and swipe on list rows.
public sealed partial class MailPage
{
    private void ViewModel_ExtrasChanged(object? sender, EventArgs e) => BuildExtras();

    private void Settings_ConversationViewChanged(object? sender, EventArgs e) =>
        ConversationItem.IsChecked = _settings.ConversationView;

    private void ConversationItem_Click(object sender, RoutedEventArgs e) =>
        _settings.ConversationView = ConversationItem.IsChecked;

    /// <summary>Redraws everything between the message's header and its text.</summary>
    private void BuildExtras()
    {
        MessageExtras.Children.Clear();
        if (ViewModel.ReadingMessage is null) return;
        JunkButton.Label = ViewModel.IsInJunk(ViewModel.ReadingMessage) ? "Not junk" : "Junk";
        if (ViewModel.ConversationMessages.Count > 1) MessageExtras.Children.Add(BuildConversation());
        if (ViewModel.Invite is { } invite) MessageExtras.Children.Add(BuildInvite(invite));
        if (ViewModel.Unsubscribe is { } unsubscribe) MessageExtras.Children.Add(BuildUnsubscribe(unsubscribe));
        if (ViewModel.Attachments.Count > 0) MessageExtras.Children.Add(BuildAttachments());
    }

    // ------------------------------------------------------------ conversation

    /// <summary>The conversation's messages, oldest first; the one shown is highlighted, a click shows another.</summary>
    private FrameworkElement BuildConversation()
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var message in ViewModel.ConversationMessages)
        {
            var isShown = message.Id == ViewModel.ReadingMessage?.Id;
            var grid = new Grid { ColumnSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sender = new TextBlock
            {
                Text = message.FromName,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = message.IsRead ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold,
            };
            var preview = new TextBlock
            {
                Text = message.Preview.Length > 0 ? message.Preview : message.Subject,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = PaneBrush("TextFillColorSecondaryBrush"),
            };
            var date = new TextBlock
            {
                Text = message.ReceivedDisplay,
                Foreground = PaneBrush("TextFillColorSecondaryBrush"),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(preview, 1);
            Grid.SetColumn(date, 2);
            grid.Children.Add(sender);
            grid.Children.Add(preview);
            grid.Children.Add(date);
            var button = new Button
            {
                Content = grid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(8, 4, 8, 4),
                Style = (Style)Application.Current.Resources["SubtleButtonStyle"],
                Tag = message,
            };
            if (isShown) button.Background = PaneBrush("SubtleFillColorSecondaryBrush");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, message.ToString());
            button.Click += (s, _) =>
            {
                if ((s as FrameworkElement)?.Tag is MessageItem m) ViewModel.ShowInConversation(m);
            };
            list.Children.Add(button);
        }

        var header = new TextBlock
        {
            Text = $"{ViewModel.ConversationMessages.Count} messages in this conversation",
            Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            Foreground = PaneBrush("TextFillColorSecondaryBrush"),
        };
        return new StackPanel
        {
            Spacing = 4,
            Children = { header, new ScrollViewer { Content = list, MaxHeight = 180 } },
        };
    }

    // ------------------------------------------------------------ invitation

    /// <summary>A card for a meeting invitation: what, when, where, who, and Accept / Maybe / Decline.</summary>
    private FrameworkElement BuildInvite(CalendarInvite invite)
    {
        var panel = new StackPanel { Spacing = 6 };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(new FontIcon { Glyph = "\uE787", FontSize = 16 });
        titleRow.Children.Add(new TextBlock
        {
            Text = invite.IsCancellation ? $"Canceled: {invite.Title}" : invite.Title.Length > 0 ? invite.Title : "(No title)",
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(titleRow);
        panel.Children.Add(new TextBlock { Text = When(invite), TextWrapping = TextWrapping.Wrap });
        if (invite.Location is { } where) panel.Children.Add(new TextBlock { Text = where, TextWrapping = TextWrapping.Wrap });
        if (invite.OrganizerEmail is { } organizer)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"Organizer: {invite.OrganizerName ?? organizer}",
                Foreground = PaneBrush("TextFillColorSecondaryBrush"),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
            });
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0) };
        if (invite.WantsAnswer)
        {
            buttons.Children.Add(Answer("Accept", "\uE73E", InviteResponse.Accept, accent: true));
            buttons.Children.Add(Answer("Maybe", "\uE9CE", InviteResponse.Tentative, accent: false));
            buttons.Children.Add(Answer("Decline", "\uE711", InviteResponse.Decline, accent: false));
        }

        var show = new Button { Content = "Show in calendar" };
        show.Click += (_, _) => App.MainWindow?.ShowCalendar(invite.IsAllDay ? invite.StartDate : DateOnly.FromDateTime(invite.StartUtc.LocalDateTime));
        buttons.Children.Add(show);
        panel.Children.Add(buttons);
        if (ViewModel.InviteStatus.Length > 0)
        {
            panel.Children.Add(new TextBlock
            {
                Text = ViewModel.InviteStatus,
                Foreground = PaneBrush("TextFillColorSecondaryBrush"),
            });
        }

        return Card(panel);

        Button Answer(string label, string glyph, InviteResponse response, bool accent)
        {
            var button = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 6,
                    Children = { new FontIcon { Glyph = glyph, FontSize = 14 }, new TextBlock { Text = label } },
                },
            };
            if (accent) button.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            button.Click += async (_, _) =>
            {
                buttons.IsHitTestVisible = false;
                await ViewModel.RespondToInviteAsync(response);
                BuildExtras();
            };
            return button;
        }
    }

    /// <summary>"Tue, Jan 5, 10:00 – 11:30" or "All day, Sat, Jan 10 – Sun, Jan 11", in this PC's time zone.</summary>
    private static string When(CalendarInvite invite)
    {
        var culture = CultureInfo.CurrentCulture;
        if (invite.IsAllDay)
        {
            var first = invite.StartDate.ToString("ddd, MMM d", culture);
            return invite.LastDate == invite.StartDate ? $"All day, {first}" : $"All day, {first} \u2013 {invite.LastDate.ToString("ddd, MMM d", culture)}";
        }

        var start = invite.StartUtc.ToLocalTime();
        var end = invite.EndUtc.ToLocalTime();
        var day = start.ToString("ddd, MMM d", culture);
        return start.Date == end.Date
            ? $"{day}, {start:t} \u2013 {end:t}"
            : $"{day}, {start:t} \u2013 {end.ToString("ddd, MMM d", culture)}, {end:t}";
    }

    // ------------------------------------------------------------ unsubscribe

    private FrameworkElement BuildUnsubscribe(UnsubscribeInfo info)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock
        {
            Text = "This message is from a mailing list.",
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = PaneBrush("TextFillColorSecondaryBrush"),
            TextWrapping = TextWrapping.Wrap,
        });
        var button = new Button { Content = "Unsubscribe" };
        Grid.SetColumn(button, 1);
        button.Click += async (_, _) => await UnsubscribeAsync(info);
        row.Children.Add(button);
        return row;
    }

    /// <summary>Asks first, then unsubscribes the way the list allows (one click, an email, or its web page).</summary>
    private async Task UnsubscribeAsync(UnsubscribeInfo info)
    {
        var sender = ViewModel.ReadingMessage?.FromName ?? "this sender";
        var how = info.Method switch
        {
            UnsubscribeMethod.OneClick => "Moth will ask the list to stop sending you mail. Nothing else opens.",
            UnsubscribeMethod.Email => $"Moth will send an unsubscribe email to {info.MailTo} from your account.",
            _ => "This list only offers a web page to unsubscribe. It will open in your browser.",
        };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = $"Unsubscribe from {sender}?",
            Content = new TextBlock { Text = how, TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = info.Method == UnsubscribeMethod.WebPage ? "Open page" : "Unsubscribe",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        if (await ViewModel.UnsubscribeAsync() is not { } result) return;
        if (result.WebPage is { } page)
        {
            await Windows.System.Launcher.LaunchUriAsync(page);
            return;
        }

        if (result.Done)
        {
            await new ContentDialog
            {
                XamlRoot = XamlRoot,
                Title = "Unsubscribed",
                Content = new TextBlock
                {
                    Text = "Done. Lists can take a few days to stop. You may still want to delete or archive what they already sent.",
                    TextWrapping = TextWrapping.Wrap,
                },
                CloseButtonText = "OK",
            }.ShowAsync();
        }
    }

    // ------------------------------------------------------------ attachments

    /// <summary>A button per attachment: click to preview; its menu opens or saves it.</summary>
    private FrameworkElement BuildAttachments()
    {
        var panel = new VariableSizedWrapGrid
        {
            Orientation = Orientation.Horizontal,
            ItemHeight = 44,
            ItemWidth = 220,
        };
        for (var i = 0; i < ViewModel.Attachments.Count; i++)
        {
            var index = i;
            var a = ViewModel.Attachments[i];
            var content = new Grid { ColumnSpacing = 8 };
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            content.Children.Add(new FontIcon { Glyph = AttachmentGlyph(a), FontSize = 16, VerticalAlignment = VerticalAlignment.Center });
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = a.FileName, TextTrimming = TextTrimming.CharacterEllipsis });
            text.Children.Add(new TextBlock
            {
                Text = FormatSize(a.Size),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = PaneBrush("TextFillColorSecondaryBrush"),
            });
            Grid.SetColumn(text, 1);
            content.Children.Add(text);

            var button = new SplitButton
            {
                Content = content,
                Margin = new Thickness(0, 0, 8, 8),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
            };
            ToolTipService.SetToolTip(button, $"Preview {a.FileName}");
            button.Click += async (_, _) => await PreviewAttachmentAsync(index);
            var menu = new MenuFlyout();
            var preview = new MenuFlyoutItem { Text = "Preview", Icon = new FontIcon { Glyph = "\uE8FF" } };
            preview.Click += async (_, _) => await PreviewAttachmentAsync(index);
            var open = new MenuFlyoutItem { Text = "Open", Icon = new FontIcon { Glyph = "\uE8A7" } };
            open.Click += async (_, _) => await OpenAttachmentAsync(index);
            var save = new MenuFlyoutItem { Text = "Save as...", Icon = new FontIcon { Glyph = "\uE792" } };
            save.Click += async (_, _) => await SaveAttachmentAsync(index);
            menu.Items.Add(preview);
            menu.Items.Add(open);
            menu.Items.Add(save);
            button.Flyout = menu;
            panel.Children.Add(button);
        }

        return panel;
    }

    private static string AttachmentGlyph(AttachmentInfo a) => AttachmentPreviewWindow.KindOf(a.FileName, a.ContentType) switch
    {
        PreviewKind.Image => "\uEB9F",
        PreviewKind.Pdf => "\uEA90",
        PreviewKind.Text => "\uE8A5",
        _ => "\uE723",
    };

    private static string FormatSize(long bytes) => bytes switch
    {
        <= 0 => "",
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };

    private async Task PreviewAttachmentAsync(int index)
    {
        if (await ViewModel.GetAttachmentAsync(index) is { } data) AttachmentPreviewWindow.Show(data);
    }

    /// <summary>Opens the attachment in the app Windows uses for its kind (a copy in Moth's temporary folder).</summary>
    private async Task OpenAttachmentAsync(int index)
    {
        if (await ViewModel.GetAttachmentAsync(index) is not { } data) return;
        if (!await AttachmentPreviewWindow.OpenExternallyAsync(data))
            ViewModel.ErrorMessage = $"Windows has no app to open {data.FileName}.";
    }

    private async Task SaveAttachmentAsync(int index)
    {
        if (index >= ViewModel.Attachments.Count || App.MainWindow is not { } window) return;
        var info = ViewModel.Attachments[index];
        var picker = new Windows.Storage.Pickers.FileSavePicker
        {
            SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.Downloads,
            SuggestedFileName = Path.GetFileNameWithoutExtension(info.FileName),
        };
        var extension = Path.GetExtension(info.FileName);
        picker.FileTypeChoices.Add(extension.Length > 1 ? extension.TrimStart('.').ToUpperInvariant() + " file" : "File",
            [extension.Length > 1 ? extension : ".bin"]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
        if (await picker.PickSaveFileAsync() is not { } file) return;
        if (await ViewModel.GetAttachmentAsync(index) is { } data) await File.WriteAllBytesAsync(file.Path, data.Content);
    }

    private Border Card(UIElement child) => new()
    {
        Child = child,
        Padding = new Thickness(16, 12, 16, 12),
        CornerRadius = new CornerRadius(8),
        BorderThickness = new Thickness(1),
        Background = PaneBrush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = PaneBrush("CardStrokeColorDefaultBrush"),
    };

    // ------------------------------------------------------------ pin, snooze, swipe

    private async void PinRow_Click(object sender, RoutedEventArgs e) => await ViewModel.TogglePinRowsAsync(RowMessage(sender));

    private async void UnsnoozeRow_Click(object sender, RoutedEventArgs e) => await ViewModel.ForEachAsync(RowMessage(sender), ViewModel.UnsnoozeAsync);

    private async void SnoozeLaterToday_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.LaterToday(DateTime.Now));

    private async void SnoozeTomorrow_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.Tomorrow(DateTime.Now));

    private async void SnoozeWeekend_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.ThisWeekend(DateTime.Now));

    private async void SnoozeNextWeek_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(RowMessage(sender), SnoozeTimes.NextWeek(DateTime.Now));

    private async void SnoozePick_Click(object sender, RoutedEventArgs e) => await SnoozePickAsync(RowMessage(sender));

    private async void SnoozeOpenLaterToday_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.LaterToday(DateTime.Now));

    private async void SnoozeOpenTomorrow_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.Tomorrow(DateTime.Now));

    private async void SnoozeOpenWeekend_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.ThisWeekend(DateTime.Now));

    private async void SnoozeOpenNextWeek_Click(object sender, RoutedEventArgs e) => await SnoozeAsync(ViewModel.SelectedMessage, SnoozeTimes.NextWeek(DateTime.Now));

    private async void SnoozeOpenPick_Click(object sender, RoutedEventArgs e) => await SnoozePickAsync(ViewModel.SelectedMessage);

    private Task SnoozeAsync(MessageItem? message, DateTime localTime) =>
        ViewModel.ForEachAsync(message, m => ViewModel.SnoozeAsync(m, new DateTimeOffset(localTime)));

    /// <summary>"Pick a date and time": a small dialog with a date and a time.</summary>
    private async Task SnoozePickAsync(MessageItem? message)
    {
        if (message is null) return;
        var tomorrow = SnoozeTimes.Tomorrow(DateTime.Now);
        var date = new CalendarDatePicker
        {
            Header = "Date",
            Date = new DateTimeOffset(tomorrow.Date),
            MinDate = new DateTimeOffset(DateTime.Today),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        var time = new TimePicker { Header = "Time", SelectedTime = tomorrow.TimeOfDay, MinuteIncrement = 15 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = "Snooze until",
            Content = new StackPanel { Spacing = 12, Children = { date, time } },
            PrimaryButtonText = "Snooze",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || date.Date is not { } day) return;
        var when = day.Date + (time.SelectedTime ?? TimeSpan.FromHours(8));
        if (when <= DateTime.Now)
        {
            ViewModel.ErrorMessage = "Pick a time later than now.";
            return;
        }

        await SnoozeAsync(message, when);
    }

    private void Sender_Click(object sender, RoutedEventArgs e) => ShowSender();

    private void SenderName_Click(Microsoft.UI.Xaml.Documents.Hyperlink sender, Microsoft.UI.Xaml.Documents.HyperlinkClickEventArgs args) => ShowSender();

    /// <summary>Opens the sender on the People page, saved or not. Does nothing when that page is turned off.</summary>
    private async void ShowSender()
    {
        if (Shell.People.IsEnabled && ViewModel.ReadingMessage?.Summary.From is { } from && App.MainWindow is { } window)
            await window.ShowPersonAsync(from);
    }
}
