using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace WinUIMail.Services;

/// <summary>
/// Windows' theme colors for a given theme. Asking <see cref="Application.Resources"/> directly always answers for
/// Windows' own light or dark mode, which is wrong when Moth, or just the open message, is set to the other one.
/// </summary>
internal static class ThemeBrushes
{
    /// <param name="key">A brush named like its color plus "Brush", as Windows' are ("TextFillColorSecondaryBrush").</param>
    /// <param name="theme">Light or dark; Default means Windows' own.</param>
    public static Brush Get(string key, ElementTheme theme)
    {
        var resources = Application.Current.Resources;
        // The brushes in the Light dictionary still come out dark when Windows is dark (their color is looked up in
        // the current theme), so the brush is made from the color itself, which doesn't.
        if (theme != ElementTheme.Default && !new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast &&
            Find(WindowsColors(resources), key[..^"Brush".Length], theme == ElementTheme.Light ? "Light" : "Default") is { } color)
            return new SolidColorBrush(color);
        return (Brush)resources[key];
    }

    /// <summary>
    /// Windows' own dictionary, not Moth's additions (AppSettings.ApplyLook): a theme dictionary asked for a color it
    /// doesn't have can answer with the current theme's color instead of "not found", so light came out dark.
    /// </summary>
    private static ResourceDictionary WindowsColors(ResourceDictionary resources) =>
        resources.MergedDictionaries.OfType<XamlControlsResources>().First();

    private static Windows.UI.Color? Find(ResourceDictionary dictionary, string key, string theme)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(theme, out var themed) && themed is ResourceDictionary colors &&
            colors.TryGetValue(key, out var value) && value is Windows.UI.Color color) return color;

        // Later dictionaries win over earlier ones, as in XAML.
        for (var i = dictionary.MergedDictionaries.Count - 1; i >= 0; i--)
        {
            if (Find(dictionary.MergedDictionaries[i], key, theme) is { } found) return found;
        }

        return null;
    }
}
