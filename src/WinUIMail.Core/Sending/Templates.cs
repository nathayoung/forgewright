using System.Globalization;
using System.Text.Json;
using WinUIMail.Core.Model;

namespace WinUIMail.Core.Sending;

/// <summary>What a saved piece of text is for.</summary>
public enum TemplateKind
{
    /// <summary>Put into a new mail window from its Templates button; may set the subject too.</summary>
    Template = 0,

    /// <summary>A short answer offered under Quick reply on an open message; starts a reply with this text.</summary>
    QuickReply = 1,
}

/// <summary>
/// Text the user sends often. The body may hold placeholders that are filled in when it is used:
/// {first name} and {name} of the person written to, {my name}, and {date} (today).
/// </summary>
public sealed record MessageTemplate
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public TemplateKind Kind { get; init; }
    public string Name { get; init; } = "";
    public string? Subject { get; init; }
    public string Body { get; init; } = "";

    /// <summary>The name to list it by: its name, else the start of its text.</summary>
    public string Label
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Name)) return Name.Trim();
            var line = Body.Split('\n')[0].Trim();
            return line.Length <= 40 ? line : line[..40] + "…";
        }
    }
}

/// <summary>Fills in a template's placeholders.</summary>
public static class TemplateText
{
    public static readonly IReadOnlyList<string> Placeholders = ["{first name}", "{name}", "{my name}", "{date}"];

    /// <summary>
    /// Replaces the placeholders. A placeholder with nothing to put in (no recipient yet) is removed, along with a
    /// space before it, so "Hi {first name}," becomes "Hi,".
    /// </summary>
    public static string Fill(string text, EmailAddress? to, string? myName, DateOnly today, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        var name = NameOf(to);
        var first = name?.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var result = text;
        foreach (var (key, value) in new[]
                 {
                     ("{first name}", first), ("{name}", name), ("{my name}", string.IsNullOrWhiteSpace(myName) ? null : myName.Trim()),
                     ("{date}", today.ToString("D", culture)),
                 })
        {
            result = value is null
                ? result.Replace(" " + key, "", StringComparison.OrdinalIgnoreCase).Replace(key, "", StringComparison.OrdinalIgnoreCase)
                : result.Replace(key, value, StringComparison.OrdinalIgnoreCase);
        }
        return result;
    }

    /// <summary>"Ann Baker" from "Baker, Ann" or the name part of the address when there is no name.</summary>
    private static string? NameOf(EmailAddress? to)
    {
        if (to is null) return null;
        var name = to.Name?.Trim().Trim('"');
        if (!string.IsNullOrEmpty(name) && !name.Contains('@'))
        {
            var comma = name.IndexOf(',');
            return comma > 0 ? $"{name[(comma + 1)..].Trim()} {name[..comma].Trim()}" : name;
        }
        return null;
    }
}

/// <summary>
/// Templates and quick replies, kept as a small JSON file (templates.json, next to mail.db). The first time, a few
/// quick replies are put in to start with; the user can change or delete them.
/// </summary>
public sealed class TemplateStore(string path)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);

    /// <summary>The quick replies a new install starts with.</summary>
    public static IReadOnlyList<MessageTemplate> Starters { get; } =
    [
        new() { Kind = TemplateKind.QuickReply, Body = "Thanks!" },
        new() { Kind = TemplateKind.QuickReply, Body = "Got it, thank you." },
        new() { Kind = TemplateKind.QuickReply, Body = "Sounds good to me." },
        new() { Kind = TemplateKind.QuickReply, Body = "I'll get back to you soon." },
    ];

    public event EventHandler? Changed;

    public async Task<IReadOnlyList<MessageTemplate>> GetAllAsync(CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await ReadAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<IReadOnlyList<MessageTemplate>> GetAsync(TemplateKind kind, CancellationToken ct = default) =>
        (await GetAllAsync(ct).ConfigureAwait(false)).Where(t => t.Kind == kind).ToList();

    /// <summary>Adds a template, or replaces the one with the same id.</summary>
    public Task SaveAsync(MessageTemplate template, CancellationToken ct = default) => ChangeAsync(list =>
    {
        var i = list.FindIndex(t => t.Id == template.Id);
        if (i >= 0) list[i] = template;
        else list.Add(template);
    }, ct);

    public Task DeleteAsync(Guid id, CancellationToken ct = default) => ChangeAsync(list => list.RemoveAll(t => t.Id == id), ct);

    /// <summary>Moves a template one place up (-1) or down (+1) among those of its kind.</summary>
    public Task MoveAsync(Guid id, int step, CancellationToken ct = default) => ChangeAsync(list =>
    {
        var i = list.FindIndex(t => t.Id == id);
        if (i < 0) return;
        var kind = list[i].Kind;
        var j = i + step;
        while (j >= 0 && j < list.Count && list[j].Kind != kind) j += step;
        if (j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
    }, ct);

    private async Task ChangeAsync(Action<List<MessageTemplate>> change, CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var list = (await ReadAsync(ct).ConfigureAwait(false)).ToList();
            change(list);
            var temp = path + ".tmp";
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(list, Json), ct).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task<IReadOnlyList<MessageTemplate>> ReadAsync(CancellationToken ct)
    {
        if (!File.Exists(path)) return Starters;
        try
        {
            return JsonSerializer.Deserialize<List<MessageTemplate>>(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false)) ?? [];
        }
        catch (JsonException)
        {
            // A damaged file: keep it for a look, start again.
            File.Move(path, path + ".damaged", overwrite: true);
            return Starters;
        }
    }
}
