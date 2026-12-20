using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using WinUIMail.Models;

namespace WinUIMail.Views;

/// <summary>
/// A small pop-up with the color palette, a "Custom color…" picker and, optionally, a reset
/// link. Used for calendar colors (the same palette as account colors).
/// </summary>
public static class ColorChoiceFlyout
{
    /// <param name="anchor">What the pop-up points at.</param>
    /// <param name="currentHex">The chosen color as #RRGGBB, marked with a check; null if none.</param>
    /// <param name="current">The color shown now, the picker's starting point.</param>
    /// <param name="apply">Called with the new #RRGGBB, or null for the reset link.</param>
    /// <param name="resetText">Text of the reset link; null hides it.</param>
    public static void Show(FrameworkElement anchor, string? currentHex, Windows.UI.Color current, Action<string?> apply,
        string? resetText)
    {
        var flyout = new Flyout();
        var swatches = new GridView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = true,
            MaxWidth = 260,
        };
        foreach (var choice in AccountColorChoice.All)
        {
            var swatch = new Grid { Width = 32, Height = 32, Tag = choice.Hex };
            swatch.Children.Add(new Ellipse { Fill = choice.Brush });
            if (string.Equals(choice.Hex, currentHex, StringComparison.OrdinalIgnoreCase))
            {
                swatch.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 14,
                    Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                });
            }
            ToolTipService.SetToolTip(swatch, choice.Name);
            swatches.Items.Add(swatch);
        }

        swatches.ItemClick += (_, args) =>
        {
            var hex = args.ClickedItem switch
            {
                FrameworkElement { Tag: string h } => h,
                ContentControl { Content: FrameworkElement { Tag: string h } } => h,
                _ => null,
            };
            if (hex is not null) Apply(hex);
        };

        var panel = new StackPanel { Spacing = 8 };
        panel.Children.Add(swatches);

        var custom = new HyperlinkButton { Content = "Custom color…" };
        custom.Click += (_, _) =>
        {
            var picker = new ColorPicker { IsAlphaEnabled = false, IsMoreButtonVisible = true, Color = current };
            var use = new Button { Content = "Use this color", Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            use.Click += (_, _) => Apply($"#{picker.Color.R:X2}{picker.Color.G:X2}{picker.Color.B:X2}");
            var customPanel = new StackPanel { Spacing = 8 };
            customPanel.Children.Add(picker);
            customPanel.Children.Add(use);
            flyout.Content = customPanel;
        };
        panel.Children.Add(custom);

        if (resetText is not null && currentHex is not null)
        {
            var reset = new HyperlinkButton { Content = resetText };
            reset.Click += (_, _) => Apply(null);
            panel.Children.Add(reset);
        }

        flyout.Content = panel;
        flyout.ShowAt(anchor);

        void Apply(string? hex)
        {
            flyout.Hide();
            apply(hex);
        }
    }
}
