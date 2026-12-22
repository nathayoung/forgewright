using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using WinUIMail.Core.Appearance;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Reading, including the reading pane buttons: drag to reorder, switch off to keep one in the "..." menu only.
public sealed partial class SettingsPage
{
    /// <summary>Shows the saved Reading settings. Called once from the constructor.</summary>
    private void ShowReadingSettings()
    {
        Choose(TextSizeCombo, (int)_settings.ReadingTextSize, i => _settings.ReadingTextSize = (ReadingTextSize)i);
        Choose(RendererCombo, (int)_settings.MessageRenderer, i => _settings.MessageRenderer = (MessageRenderer)i);
        Bind(WebViewMaxCombo, AppSettings.WebViewMaxKbChoices, WebViewSize, _settings.WebViewMaxKb, v => _settings.WebViewMaxKb = v);
        Choose(MarkReadCombo, (int)_settings.MarkRead, i => _settings.MarkRead = (MarkReadMode)i);
        Bind(AfterRemovingCombo, [0, 1, 2], n => (AfterRemoving)n switch
        {
            AfterRemoving.Next => "Open the next message",
            AfterRemoving.Previous => "Open the previous message",
            _ => "Go back to the list",
        }, (int)_settings.AfterRemoving, v => _settings.AfterRemoving = (AfterRemoving)v);
        Bind(ReadingWidthCombo, [0, 1], n => n == 0 ? "Fit the window" : "Comfortable width",
            _settings.ReadingComfortableWidth ? 1 : 0, v => _settings.ReadingComfortableWidth = v == 1);
        Bind(UndoBarCombo, AppSettings.UndoBarChoices, n => n == 0 ? "Don't show it" : $"{n} seconds",
            _settings.UndoBarSeconds, v => _settings.UndoBarSeconds = v);
        Choose(SwipeRightCombo, (int)_settings.SwipeRight, i => _settings.SwipeRight = (SwipeAction)i);
        Choose(SwipeLeftCombo, (int)_settings.SwipeLeft, i => _settings.SwipeLeft = (SwipeAction)i);
        Bind(SnoozeLaterCombo, AppSettings.SnoozeLaterChoices, h => h == 1 ? "1 hour" : $"{h} hours", _settings.SnoozeLaterHours, v => _settings.SnoozeLaterHours = v);
        Bind(SnoozeMorningCombo, AppSettings.SnoozeMorningChoices, Hour, _settings.SnoozeMorningHour, v => _settings.SnoozeMorningHour = v);
        Bind(SnoozeWeekendCombo, AppSettings.SnoozeWeekendChoices, Hour, _settings.SnoozeWeekendHour, v => _settings.SnoozeWeekendHour = v);
        ShowReadingButtons();
        ReadingButtonRows.CollectionChanged += (_, _) => SaveReadingButtons();
    }

    private bool _fillingButtons;

    /// <summary>Set along with <see cref="OpenAt"/> to land on the button list (right-click above a message).</summary>
    public static bool OpenAtReadingButtons { get; set; }

    public ObservableCollection<ReadingButtonItem> ReadingButtonRows { get; } = [];

    private void ShowReadingButtons()
    {
        _fillingButtons = true;
        ReadingButtonRows.Clear();
        foreach (var place in _settings.ReadingButtons)
        {
            var row = new ReadingButtonItem(place);
            row.PropertyChanged += (_, _) => SaveReadingButtons();
            ReadingButtonRows.Add(row);
        }
        _fillingButtons = false;
        ResetButtonsButton.IsEnabled = !_settings.ReadingButtons.SequenceEqual(ReadingButtons.Default);
    }

    private void SaveReadingButtons()
    {
        // Dragging takes a row out before putting it back; only a full list is saved.
        if (_fillingButtons || ReadingButtonRows.Count != ReadingButtons.All.Count) return;
        _settings.ReadingButtons = [.. ReadingButtonRows.Select(r => r.Place)];
        ResetButtonsButton.IsEnabled = !_settings.ReadingButtons.SequenceEqual(ReadingButtons.Default);
    }

    private void ResetButtons_Click(object sender, RoutedEventArgs e)
    {
        _settings.ReadingButtons = ReadingButtons.Default;
        ShowReadingButtons();
    }

    private void ScrollToReadingButtons()
    {
        if (!OpenAtReadingButtons) return;
        OpenAtReadingButtons = false;
        ReadingButtonsExpander.IsExpanded = true;
        // After the page has been laid out with the list open.
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            ReadingButtonsExpander.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false }));
    }
}
