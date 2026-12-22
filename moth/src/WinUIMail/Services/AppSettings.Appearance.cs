using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Services;

/// <summary>The round pictures with initials in the message list and above an open message.</summary>
public enum SenderPictures
{
    /// <summary>Each person has a color, the same as on the People page.</summary>
    Colored = 0,
    Plain = 1,
    None = 2,
}

/// <summary>The page Moth opens on.</summary>
public enum StartPage
{
    Mail = 0,
    Calendar = 1,
    People = 2,
    Tasks = 3,
    Packages = 4,
}

// Settings > Appearance: light or dark, the accent color and what windows are drawn on (applied to every open
// window at once), where the reading pane goes, how the message list looks, and the page Moth opens on.
public sealed partial class AppSettings
{
    /// <summary>Sender pictures: colored unless changed.</summary>
    public SenderPictures SenderPictures
    {
        get => (SenderPictures)Choice("SenderPictures", [0, 1, 2], 0);
        set { if (SetChoice("SenderPictures", [0, 1, 2], 0, (int)value)) ListLookChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>The page Moth opens on. Mail unless changed.</summary>
    public StartPage StartPage
    {
        get => (StartPage)Choice("StartPage", [0, 1, 2, 3, 4], 0);
        set => SetChoice("StartPage", [0, 1, 2, 3, 4], 0, (int)value);
    }

    private const string ThemeKey = "Theme";

    private const string BackdropKey = "WindowBackdrop";

    private const string AccentKey = "AccentColor";

    /// <summary>Windows' own colors; kept, because its change event stops when this is collected.</summary>
    private readonly Windows.UI.ViewManagement.UISettings _windowsColors = new();

    private bool _followsWindowsColors;

    /// <summary>The open windows that follow these settings.</summary>
    private readonly List<Window> _windows = [];

    /// <summary>Moth's own values for some of Windows' theme resources; null until the first <see cref="ApplyLook"/>.</summary>
    private ResourceDictionary? _lookResources;

    /// <summary>Raised after theme resources changed, for parts that took their colors from them in code.</summary>
    public event EventHandler? LookChanged;

    /// <summary>Light, dark, or <see cref="ElementTheme.Default"/> to follow Windows.</summary>
    public ElementTheme Theme
    {
        get => _values[ThemeKey] is int i && Enum.IsDefined((ElementTheme)i) ? (ElementTheme)i : ElementTheme.Default;
        set
        {
            _values[ThemeKey] = (int)value;
            foreach (var window in _windows) ApplyThemeTo(window);
        }
    }

    /// <summary>What the windows are drawn on: Mica unless changed.</summary>
    public WindowBackdrop Backdrop
    {
        get => _values[BackdropKey] is int i && Enum.IsDefined((WindowBackdrop)i) ? (WindowBackdrop)i : WindowBackdrop.Mica;
        set
        {
            if (value == Backdrop) return;
            _values[BackdropKey] = (int)value;
            foreach (var window in _windows) ApplyBackdropTo(window);
            ApplyLook();
        }
    }

    /// <summary>The accent color as "#RRGGBB", or null to use the one picked in Windows.</summary>
    public string? Accent
    {
        get => _values[AccentKey] is string s && AccountColors.TryNormalize(s, out var hex) ? hex : null;
        set
        {
            if (value == Accent) return;
            if (value is null) _values.Remove(AccentKey);
            else _values[AccentKey] = value;
            ApplyLook();
        }
    }

    /// <summary>The accent color with its shades: Moth's own, or Windows' (made readable where they aren't).</summary>
    public AccentShades AccentColors => Accent is { } hex ? AccentShades.From(hex) : WindowsAccent().Readable();

    private AccentShades WindowsAccent()
    {
        string Get(Windows.UI.ViewManagement.UIColorType type)
        {
            var c = _windowsColors.GetColorValue(type);
            return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }

        return new AccentShades(
            Get(Windows.UI.ViewManagement.UIColorType.Accent),
            Get(Windows.UI.ViewManagement.UIColorType.AccentLight1),
            Get(Windows.UI.ViewManagement.UIColorType.AccentLight2),
            Get(Windows.UI.ViewManagement.UIColorType.AccentLight3),
            Get(Windows.UI.ViewManagement.UIColorType.AccentDark1),
            Get(Windows.UI.ViewManagement.UIColorType.AccentDark2),
            Get(Windows.UI.ViewManagement.UIColorType.AccentDark3));
    }

    /// <summary>Gives a new window the theme and backdrop, and keeps it up to date until it closes.</summary>
    public void Follow(Window window)
    {
        _windows.Add(window);
        window.Closed += (_, _) => _windows.Remove(window);
        ApplyThemeTo(window);
        ApplyBackdropTo(window);
        // The solid color is Moth's own, so it has to follow light and dark by hand.
        if (window.Content is FrameworkElement root) root.ActualThemeChanged += (_, _) => ApplyBackdropTo(window);
    }

    /// <summary>
    /// Puts Moth's changes to Windows' theme resources in place. Runs before the first window opens and after a change
    /// in Settings; open windows then look every color up again.
    /// </summary>
    public void ApplyLook()
    {
        if (!_followsWindowsColors)
        {
            _followsWindowsColors = true;
            var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
            var shown = AccentColors;
            _windowsColors.ColorValuesChanged += (_, _) => dispatcher.TryEnqueue(() =>
            {
                // Also raised for light and dark, which windows follow by themselves.
                if (AccentColors == shown) return;
                shown = AccentColors;
                ApplyLook();
            });
        }

        var merged = Application.Current.Resources.MergedDictionaries;
        var before = _lookResources;
        _lookResources = BuildLookResources();
        if (before is not null) merged.Remove(before);
        merged.Add(_lookResources);

        foreach (var window in _windows)
        {
            if (window.Content is FrameworkElement root) LookUpColorsAgain(root);
        }
        LookChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>XAML looks theme colors up again only when the theme changes, so this changes it and puts it back.</summary>
    public static void LookUpColorsAgain(FrameworkElement element)
    {
        var requested = element.RequestedTheme;
        element.RequestedTheme = element.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        element.RequestedTheme = requested;
    }

    private ResourceDictionary BuildLookResources()
    {
        var light = new ResourceDictionary();
        var dark = new ResourceDictionary();
        if (Backdrop is WindowBackdrop.MicaAlt or WindowBackdrop.Acrylic)
        {
            // The layer Windows puts over the backdrop behind lists and pages, at half its usual strength: at full
            // strength it hides most of these two.
            light["LayerFillColorDefaultBrush"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            dark["LayerFillColorDefaultBrush"] = new SolidColorBrush(Windows.UI.Color.FromArgb(0x26, 0x3A, 0x3A, 0x3A));
        }

        // "Dark", not "Default": Default would also be used for the contrast themes.
        var resources = new ResourceDictionary { ThemeDictionaries = { ["Light"] = light, ["Dark"] = dark } };
        var accent = AccentColors;
        resources["SystemAccentColor"] = ToColor(accent.Base);
        resources["SystemAccentColorLight1"] = ToColor(accent.Light1);
        resources["SystemAccentColorLight2"] = ToColor(accent.Light2);
        resources["SystemAccentColorLight3"] = ToColor(accent.Light3);
        resources["SystemAccentColorDark1"] = ToColor(accent.Dark1);
        resources["SystemAccentColorDark2"] = ToColor(accent.Dark2);
        resources["SystemAccentColorDark3"] = ToColor(accent.Dark3);
        return resources;
    }

    private static Windows.UI.Color ToColor(string hex)
    {
        var c = AccountColors.FromHex(hex);
        return Windows.UI.Color.FromArgb(255, c.R, c.G, c.B);
    }

    private void ApplyThemeTo(Window window)
    {
        if (window.Content is FrameworkElement root) root.RequestedTheme = Theme;
        window.AppWindow.TitleBar.PreferredTheme = Theme switch
        {
            ElementTheme.Light => Microsoft.UI.Windowing.TitleBarTheme.Light,
            ElementTheme.Dark => Microsoft.UI.Windowing.TitleBarTheme.Dark,
            _ => Microsoft.UI.Windowing.TitleBarTheme.UseDefaultAppMode,
        };
    }

    private void ApplyBackdropTo(Window window)
    {
        var backdrop = Backdrop;
        switch (backdrop)
        {
            case WindowBackdrop.Mica or WindowBackdrop.MicaAlt:
                var kind = backdrop == WindowBackdrop.Mica ? MicaKind.Base : MicaKind.BaseAlt;
                if (window.SystemBackdrop is not MicaBackdrop mica || mica.Kind != kind) window.SystemBackdrop = new MicaBackdrop { Kind = kind };
                break;
            case WindowBackdrop.Acrylic:
                if (window.SystemBackdrop is not DesktopAcrylicBackdrop) window.SystemBackdrop = new DesktopAcrylicBackdrop();
                break;
            default:
                window.SystemBackdrop = null;
                break;
        }

        if (window.Content is Panel root)
            root.Background = backdrop == WindowBackdrop.Solid ? ThemeBrushes.Get("SolidBackgroundFillColorBaseBrush", root.ActualTheme) : null;
    }

    private const string ReadingPaneKey = "ReadingPane";

    /// <summary>Raised after <see cref="ReadingPane"/> changes.</summary>
    public event EventHandler? ReadingPaneChanged;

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

    private const string ListDensityKey = "MessageListDensity";

    /// <summary>Raised after <see cref="ListDensity"/> changes.</summary>
    public event EventHandler? ListDensityChanged;

    /// <summary>Comfortable (picture and preview) or compact message list rows.</summary>
    public MessageListDensity ListDensity
    {
        get => _values[ListDensityKey] is int i && Enum.IsDefined((MessageListDensity)i) ? (MessageListDensity)i : MessageListDensity.Comfortable;
        set
        {
            if (value == ListDensity) return;
            _values[ListDensityKey] = (int)value;
            ListDensityChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Raised after <see cref="PreviewLines"/> or <see cref="SenderPictures"/> changes.</summary>
    public event EventHandler? ListLookChanged;

    public static IReadOnlyList<int> PreviewLineChoices { get; } = [0, 1, 2, 3];

    /// <summary>Lines of text under the subject in a comfortable list. 1 unless changed.</summary>
    public int PreviewLines
    {
        get => Choice("PreviewLines", PreviewLineChoices, 1);
        set { if (SetChoice("PreviewLines", PreviewLineChoices, 1, value)) ListLookChanged?.Invoke(this, EventArgs.Empty); }
    }
}
