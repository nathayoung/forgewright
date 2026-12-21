namespace WinUIMail.Core.Widgets;

/// <summary>What one pinned widget shows. Windows keeps it with the widget, as the text from <see cref="Save"/>.</summary>
/// <param name="Mail">Unread mail. Off at first: anyone who sees the screen could read it.</param>
/// <param name="Calendar">Coming events.</param>
/// <param name="Packages">Packages on the way.</param>
/// <param name="IsChoosing">The widget is showing its choices (... > Customize) instead of its contents.</param>
public sealed record WidgetChoices(bool Mail = false, bool Calendar = true, bool Packages = true, bool IsChoosing = false)
{
    public static WidgetChoices Default { get; } = new();

    public static WidgetChoices Load(string? saved)
    {
        if (string.IsNullOrWhiteSpace(saved)) return Default;
        var parts = saved.Split(',', StringSplitOptions.TrimEntries);
        return parts.Contains("v1")
            ? new WidgetChoices(parts.Contains("mail"), parts.Contains("calendar"), parts.Contains("packages"), parts.Contains("choosing"))
            : Default;
    }

    public string Save() => string.Join(',', new[]
    {
        "v1", Mail ? "mail" : null, Calendar ? "calendar" : null, Packages ? "packages" : null, IsChoosing ? "choosing" : null,
    }.OfType<string>());

    /// <summary>Switches "mail", "calendar" or "packages" on or off.</summary>
    public WidgetChoices Toggle(string section) => section switch
    {
        "mail" => this with { Mail = !Mail },
        "calendar" => this with { Calendar = !Calendar },
        "packages" => this with { Packages = !Packages },
        _ => this,
    };
}
