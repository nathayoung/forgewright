namespace WinUIMail.Core.Contacts;

/// <summary>The color of a person's round picture. The same name always gets the same one. White text reads on all of them.</summary>
public static class PersonColors
{
    public static IReadOnlyList<string> Palette { get; } =
    [
        "#0F6CBD", "#C4314B", "#0E700E", "#B7470F", "#7A57A8", "#037679",
        "#C2017A", "#7C5E00", "#4458C8", "#8E562E", "#5A6A70", "#4B6E00",
    ];

    public static string For(string name)
    {
        // string.GetHashCode changes every time the app starts.
        var hash = 2166136261u;
        foreach (var ch in name.Trim().ToUpperInvariant()) hash = (hash ^ ch) * 16777619u;
        return Palette[(int)((hash ^ (hash >> 15)) % (uint)Palette.Count)];
    }
}
