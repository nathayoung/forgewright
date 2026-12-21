using System.Text.RegularExpressions;

namespace WinUIMail.Core.Sending;

/// <summary>Spots mail that says a file is attached ("see attached", "I've attached"), to ask before it goes without one.</summary>
public static partial class AttachmentReminder
{
    /// <summary>The word that gave it away, such as "attached", or null when nothing suggests a file.</summary>
    public static string? FindMention(string? subject, string? text)
    {
        foreach (var part in new[] { subject, text })
        {
            if (string.IsNullOrEmpty(part)) continue;
            foreach (var line in part.Split('\n', '\r'))
            {
                if (line.TrimStart().StartsWith('>')) continue; // quoted: someone else's words
                if (Mention().Match(NotAFile().Replace(line, " ")) is { Success: true } match) return match.Value;
            }
        }

        return null;
    }

    [GeneratedRegex(@"\b(attached|attaching|attachments?|enclosed)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Mention();

    // "No attachment", "without attachments", "your attachment", "attached to the wall".
    [GeneratedRegex(@"\b(no|not|without|your)\s+(attached|attachments?|enclosed)\b|\battached\s+to\s+(?!this\b|the\s+(e-?mail|message)\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NotAFile();
}
