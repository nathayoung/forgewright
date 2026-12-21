using CommunityToolkit.Mvvm.ComponentModel;
using WinUIMail.Core.Appearance;

namespace WinUIMail.Models;

/// <summary>A row in Settings > Reading > Reading pane buttons.</summary>
public sealed partial class ReadingButtonItem(ReadingButtonPlace place) : ObservableObject
{
    public ReadingButton Button { get; } = place.Button;

    public string Label => Button.Label;

    public string Glyph => Button.Glyph;

    /// <summary>On the bar; off means only in the "..." menu.</summary>
    [ObservableProperty]
    public partial bool OnBar { get; set; } = place.OnBar;

    public ReadingButtonPlace Place => new(Button, OnBar);

    /// <summary>What a screen reader says for the row.</summary>
    public override string ToString() => Label;
}
