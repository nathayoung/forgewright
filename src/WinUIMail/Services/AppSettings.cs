using Microsoft.UI.Xaml;
using Windows.Foundation.Collections;
using Windows.Storage;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Services;

/// <summary>
/// The person's display choices (theme, reading pane, account colors), saved in the app's
/// Windows settings store (ApplicationData.LocalSettings), so they survive restarts and updates.
/// Removing the app removes them. Change events fire on the UI thread that made the change.
/// </summary>
public sealed class AppSettings
{
    private const string ThemeKey = "Theme";
    private const string ReadingPaneKey = "ReadingPane";
    private const string AccountColorPrefix = "AccountColor.";
    private const string CalendarRemindersKey = "CalendarReminders";

    private readonly IPropertySet _values = ApplicationData.Current.LocalSettings.Values;

    /// <summary>Raised after <see cref="ReadingPane"/> changes.</summary>
    public event EventHandler? ReadingPaneChanged;

    /// <summary>Raised with the account's id after its color changes.</summary>
    public event EventHandler<Guid>? AccountColorChanged;

    /// <summary>Light, dark, or <see cref="ElementTheme.Default"/> to follow Windows.</summary>
    public ElementTheme Theme
    {
        get => _values[ThemeKey] is int i && Enum.IsDefined((ElementTheme)i) ? (ElementTheme)i : ElementTheme.Default;
        set
        {
            _values[ThemeKey] = (int)value;
            ApplyTheme();
        }
    }

    /// <summary>Puts <see cref="Theme"/> on the window (the main window if none is given), title bar buttons included.</summary>
    public void ApplyTheme(Window? window = null)
    {
        window ??= App.MainWindow;
        if (window is null) return;
        if (window.Content is FrameworkElement root) root.RequestedTheme = Theme;
        window.AppWindow.TitleBar.PreferredTheme = Theme switch
        {
            ElementTheme.Light => Microsoft.UI.Windowing.TitleBarTheme.Light,
            ElementTheme.Dark => Microsoft.UI.Windowing.TitleBarTheme.Dark,
            _ => Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode,
        };
    }

    public ReadingPanePosition ReadingPane
    {
        get => _values[ReadingPaneKey] is int i && Enum.IsDefined((ReadingPanePosition)i) ? (ReadingPanePosition)i : ReadingPanePosition.Right;
        set
        {
            if (value == ReadingPane) return;
            _values[ReadingPaneKey] = (int)value;
            ReadingPaneChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether event reminders show as Windows notifications. On unless turned off.</summary>
    public bool CalendarReminders
    {
        get => _values[CalendarRemindersKey] is not bool b || b;
        set => _values[CalendarRemindersKey] = value;
    }

    /// <summary>The account's saved color as "#RRGGBB", or null if it has none yet.</summary>
    public string? GetAccountColor(Guid accountId) =>
        _values[AccountColorPrefix + accountId] is string s && AccountColors.TryNormalize(s, out var hex) ? hex : null;

    /// <param name="raiseChanged">False when giving a new account its first color while the folder pane is being built.</param>
    public void SetAccountColor(Guid accountId, string hex, bool raiseChanged = true)
    {
        if (!AccountColors.TryNormalize(hex, out var normal)) throw new ArgumentException($"'{hex}' is not a color.");
        if (GetAccountColor(accountId) == normal) return;
        _values[AccountColorPrefix + accountId] = normal;
        if (raiseChanged) AccountColorChanged?.Invoke(this, accountId);
    }

    public void RemoveAccountColor(Guid accountId) => _values.Remove(AccountColorPrefix + accountId);
}
