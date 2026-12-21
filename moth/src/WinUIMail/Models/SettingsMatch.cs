using Microsoft.UI.Xaml;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Models;

/// <summary>
/// A line under the search box while Settings is open: a setting and where it is on the page, or
/// (without a <see cref="Card"/>) searching mail instead.
/// </summary>
public sealed class SettingsMatch(SettingText text, FrameworkElement? card = null, FrameworkElement? inside = null)
{
    public SettingText Text { get; } = text;

    public string Name => Text.Name;

    public string Section => Text.Section;

    public FrameworkElement? Card { get; } = card;

    /// <summary>The card that has to be open for <see cref="Card"/> to show, if it is in one.</summary>
    public FrameworkElement? Inside { get; } = inside;

    // What screen readers say for the line.
    public override string ToString() => Section.Length == 0 ? Name : $"{Name}, {Section}";
}
