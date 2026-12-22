using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinUIMail.Core.Appearance;
using WinUIMail.Services;

namespace WinUIMail.Views;

// How the controls on the page are tied to the settings, for every section:
// - on/off switches are bound in the XAML (IsOn="{x:Bind Settings.X, Mode=TwoWay}"), and rows that only matter when a
//   switch is on follow it (IsEnabled="{x:Bind XSwitch.IsOn, Mode=OneWay}");
// - drop-downs are tied in each section's Show...Settings method with Choose (choices written in the XAML) or Bind
//   (choices made here);
// - the At a glance list refreshes itself after any setting changes.
public sealed partial class SettingsPage
{
    private bool _glanceQueued;

    /// <summary>The settings, for the bindings in the XAML.</summary>
    public AppSettings Settings => _settings;

    /// <summary>Refreshes At a glance once after a burst of changes.</summary>
    private void Settings_SettingChanged(object? sender, string key)
    {
        if (_glanceQueued) return;
        _glanceQueued = true;
        DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, async () =>
        {
            _glanceQueued = false;
            await ShowGlanceAsync();
        });
    }

    /// <summary>For a drop-down whose choices are written in the XAML: shows the saved one, and saves each pick.</summary>
    private static void Choose(ComboBox box, int current, Action<int> save)
    {
        box.SelectedIndex = current;
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0) save(box.SelectedIndex);
        };
    }

    /// <summary>For a drop-down of numbers: fills it with <paramref name="choices"/>, shows the saved one, and saves each pick.</summary>
    private static void Bind(ComboBox box, IReadOnlyList<int> choices, Func<int, string> label, int current, Action<int> save)
    {
        foreach (var c in choices) box.Items.Add(label(c));
        Choose(box, Math.Max(0, choices.ToList().IndexOf(current)), i => save(choices[i]));
    }

    // For the IsEnabled bindings in the XAML, which call them on the page (so they can't be static).
    private bool Both(bool a, bool b) => a && b;

    private bool IsComfortable(int densityIndex) => (MessageListDensity)densityIndex == MessageListDensity.Comfortable;

    private bool IsWebView(int rendererIndex) => (MessageRenderer)rendererIndex == MessageRenderer.WebView;

    private static string Hour(int h) => new DateTime(2000, 1, 1, h % 24, 0, 0).ToString("t");

    private static string TimeText(int minutes) => DateTime.Today.AddMinutes(minutes).ToShortTimeString();

    /// <summary>"Only when I press Sync", "Every 15 minutes", "Every hour", "Every 2 hours".</summary>
    private static string SyncEvery(int minutes) =>
        minutes == 0 ? "Only when I press Sync"
        : minutes % 60 == 0 ? (minutes == 60 ? "Every hour" : $"Every {minutes / 60} hours")
        : $"Every {minutes} minutes";

    /// <summary>"500 KB", "1 MB", "1.5 MB"...</summary>
    internal static string WebViewSize(int kb) => kb < 1000 ? $"{kb} KB" : $"{kb / 1000.0:0.#} MB";

    private static Button IconButton(string glyph, string name, bool enabled, Func<Task> action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14 },
            IsEnabled = enabled,
            Padding = new Thickness(8),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        ToolTipService.SetToolTip(button, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
        button.Click += async (_, _) => await action();
        return button;
    }
}
