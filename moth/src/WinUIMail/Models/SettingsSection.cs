using Microsoft.UI.Xaml;

namespace WinUIMail.Models;

/// <summary>One section of Settings: its line in the list, and the part of the page it shows.</summary>
public sealed class SettingsSection(string name, string glyph, FrameworkElement content)
{
    public string Name { get; } = name;

    public string Glyph { get; } = glyph;

    public FrameworkElement Content { get; } = content;
}
