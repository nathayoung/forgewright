using Microsoft.UI.Xaml.Media;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Models;

/// <summary>Brushes for account colors. Create these on the UI thread.</summary>
public static class AccountBrushes
{
    public static SolidColorBrush For(string hex)
    {
        var c = AccountColors.FromHex(hex);
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, c.R, c.G, c.B));
    }
}

/// <summary>One color choice in the Settings color menu.</summary>
public sealed record AccountColorChoice(string Name, string Hex)
{
    public SolidColorBrush Brush { get; } = AccountBrushes.For(Hex);

    public static IReadOnlyList<AccountColorChoice> All { get; } =
        AccountColors.Palette.Select(c => new AccountColorChoice(c.Name, c.Hex)).ToList();
}
