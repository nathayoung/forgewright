using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;
using WinUIMail.Models;
using WinUIMail.Services;

namespace WinUIMail.Views;

// Settings > Reading, including the reading pane buttons: drag to reorder, switch off to keep one in the "..." menu only.
public sealed partial class SettingsPage
{
    private void TextSizeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TextSizeCombo.SelectedIndex >= 0)
            _settings.ReadingTextSize = (ReadingTextSize)TextSizeCombo.SelectedIndex;
    }

    private void RendererCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (RendererCombo.SelectedIndex >= 0)
        {
            _settings.MessageRenderer = (MessageRenderer)RendererCombo.SelectedIndex;
            WebViewMaxCard.IsEnabled = _settings.MessageRenderer == MessageRenderer.WebView;
            if (IsLoaded) _ = ShowGlanceAsync();
        }
    }

    private void MarkReadCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MarkReadCombo.SelectedIndex >= 0)
            _settings.MarkRead = (MarkReadMode)MarkReadCombo.SelectedIndex;
    }

    private void ConversationSwitch_Toggled(object sender, RoutedEventArgs e) =>
        _settings.ConversationView = ConversationSwitch.IsOn;

    private void SwipeSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        _settings.SwipeEnabled = SwipeSwitch.IsOn;
        SwipeRightCard.IsEnabled = SwipeLeftCard.IsEnabled = SwipeSwitch.IsOn;
    }

    private void SwipeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SwipeRightCombo.SelectedIndex >= 0) _settings.SwipeRight = (SwipeAction)SwipeRightCombo.SelectedIndex;
        if (SwipeLeftCombo.SelectedIndex >= 0) _settings.SwipeLeft = (SwipeAction)SwipeLeftCombo.SelectedIndex;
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
