namespace WinUIMail.Core.Appearance;

/// <summary>What Settings search knows about one setting. <paramref name="Words"/> are other words people may type for it.</summary>
public sealed record SettingText(string Section, string Name, string Description = "", string Words = "");

/// <summary>Finds settings by what people type.</summary>
public static class SettingsFinder
{
    private static readonly char[] Separators = [' ', ',', '.', ';', ':', '/', '(', ')', '-', '+', '"', '?', '\t', '\n', '\r'];

    /// <summary>
    /// The settings where every typed word starts a word of the name, description, section or other words. Best first:
    /// matches in the name, then other words, then the section, then the description; otherwise in the page's order.
    /// </summary>
    public static IReadOnlyList<T> Find<T>(IEnumerable<T> settings, Func<T, SettingText> text, string query, int limit)
    {
        var typed = Split(query);
        if (typed.Length == 0) return [];
        return settings
            .Select(s => (Setting: s, Score: Score(text(s), typed)))
            .Where(s => s.Score is not null)
            .OrderBy(s => s.Score)
            .Take(limit)
            .Select(s => s.Setting)
            .ToList();
    }

    private static int? Score(SettingText setting, string[] typed)
    {
        string[][] places = [Split(setting.Name), Split(setting.Words), Split(setting.Section), Split(setting.Description)];
        var score = 0;
        foreach (var word in typed)
        {
            var place = Array.FindIndex(places, words => words.Any(w => w.StartsWith(word, StringComparison.CurrentCultureIgnoreCase)));
            if (place < 0) return null;
            score += place;
        }

        return score;
    }

    private static string[] Split(string text) =>
        text.Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
