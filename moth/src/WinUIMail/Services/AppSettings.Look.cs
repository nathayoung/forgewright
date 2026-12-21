using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Services;

// How Moth's windows look: light or dark, and what they are drawn on. Applied to every open window at once.
public sealed partial class AppSettings
{
    private const string BackdropKey = "WindowBackdrop";

    /// <summary>The open windows that follow these settings.</summary>
    private readonly List<Window> _windows = [];

    /// <summary>Moth's own values for some of Windows' theme resources; null while none are changed.</summary>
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
        var merged = Application.Current.Resources.MergedDictionaries;
        var before = _lookResources;
        _lookResources = BuildLookResources();
        if (before is null && _lookResources is null) return;
        if (before is not null) merged.Remove(before);
        if (_lookResources is not null) merged.Add(_lookResources);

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

    private ResourceDictionary? BuildLookResources()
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

        if (light.Count == 0) return null;
        // "Dark", not "Default": Default would also be used for the contrast themes.
        return new ResourceDictionary { ThemeDictionaries = { ["Light"] = light, ["Dark"] = dark } };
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
}
