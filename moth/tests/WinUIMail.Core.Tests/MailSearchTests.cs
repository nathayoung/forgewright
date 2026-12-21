using WinUIMail.Core.Model;
using WinUIMail.Core.Search;

namespace WinUIMail.Core.Tests;

public class MailSearchTests
{
    private static readonly DateOnly Today = new(2026, 12, 21);

    private static MailSearch Parse(string text) => MailSearch.Parse(text, Today);

    [Fact]
    public void Plain_words_stay_words()
    {
        var s = Parse("  amazon   ORDER ");
        Assert.Equal(["amazon", "ORDER"], s.Words);
        Assert.Empty(s.From);
        Assert.False(s.IsEmpty);
        Assert.True(Parse("   ").IsEmpty);
        Assert.True(MailSearch.Parse(null).IsEmpty);
    }

    [Fact]
    public void Search_words_are_picked_out()
    {
        var s = Parse("from:ben To:Anna subject:fence has:attachment is:unread is:flagged wood");
        Assert.Equal(["ben"], s.From);
        Assert.Equal(["Anna"], s.To);
        Assert.Equal(["fence"], s.Subject);
        Assert.True(s.HasAttachment);
        Assert.False(s.IsRead);
        Assert.True(s.IsFlagged);
        Assert.Equal(["wood"], s.Words);
    }

    [Theory]
    [InlineData("from:\"Ben Carter\"", "Ben Carter")]
    [InlineData("from:\u201CBen Carter\u201D", "Ben Carter")]
    [InlineData("from:\"Ben Car", "Ben Car")]
    [InlineData("from: ben", "ben")]
    [InlineData("from: \"Ben Carter\"", "Ben Carter")]
    public void From_takes_a_phrase_and_a_space(string text, string from)
    {
        var s = Parse(text);
        Assert.Equal([from], s.From);
        Assert.Empty(s.Words);
    }

    [Theory]
    [InlineData("re: lunch", new[] { "re:", "lunch" })]
    [InlineData("https://example.com/a", new[] { "https://example.com/a" })]
    [InlineData("12:30", new[] { "12:30" })]
    [InlineData(":-) :", new[] { ":-)", ":" })]
    [InlineData("\"from: the desk of\"", new[] { "from: the desk of" })]
    [InlineData("is:purple", new[] { "is:purple" })]
    [InlineData("before:lunch", new[] { "before:lunch" })]
    [InlineData("6\" pipe", new[] { "6\"", "pipe" })]
    [InlineData("\"\" x", new[] { "x" })]
    public void Anything_else_is_just_words(string text, string[] words)
    {
        var s = Parse(text);
        Assert.Equal(words, s.Words);
        Assert.Empty(s.From);
        Assert.Null(s.Before);
    }

    [Theory]
    [InlineData("from:")]
    [InlineData("is:")]
    [InlineData("before:")]
    public void Half_typed_words_search_nothing_yet(string text) => Assert.True(Parse(text).IsEmpty);

    [Theory]
    [InlineData("after:2026-12-01", 2026, 12, 1)]
    [InlineData("after:2026/12/1", 2026, 12, 1)]
    [InlineData("after:today", 2026, 12, 21)]
    [InlineData("newer:7d", 2026, 12, 14)]
    [InlineData("newer_than:2w", 2026, 12, 7)]
    [InlineData("after:3m", 2026, 9, 21)]
    [InlineData("newer:1y", 2025, 12, 21)]
    public void Dates_can_be_days_or_how_long_ago(string text, int y, int m, int d)
    {
        Assert.Equal(new DateOnly(y, m, d), Parse(text).After);
        Assert.Equal(new DateOnly(y, m, d), Parse(text.Replace("after", "before").Replace("newer", "older")).Before);
    }

    [Theory]
    [InlineData("newer:99999999999d")]
    [InlineData("newer:5000y")]
    [InlineData("before:2026")]
    [InlineData("before:2026-13-45")]
    public void Impossible_dates_do_not_throw(string text)
    {
        var s = Parse(text);
        Assert.Null(s.After);
        Assert.Null(s.Before);
    }

    [Fact]
    public void Gmail_gets_the_same_search_in_its_own_words() =>
        Assert.Equal("\"wood glue\" from:\"Ben Carter\" has:attachment is:unread is:starred before:2026/12/01",
            Parse("\"wood glue\" from:\"Ben Carter\" has:files is:unread is:flagged before:2026-12-1").ToGmail());

    [Fact]
    public async Task The_downloaded_mail_is_searched_with_them()
    {
        await using var temp = await TempStore.CreateAsync();
        var account = TestAccounts.Create();
        await temp.Store.SaveAccountAsync(account);
        var inbox = (await temp.Store.ReplaceFoldersAsync(account.Id,
            [new MailFolder { FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox }])).Single();
        var noon = new DateTimeOffset(new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Local));
        await temp.Store.UpsertMessagesAsync(inbox.Id,
        [
            Message(1, "Fence", "Ben Carter", noon, MessageFlags.Seen, attachment: true),
            Message(2, "About Ben", "Anna", noon.AddDays(1), MessageFlags.None),
            Message(3, "50% off", "Shop", noon.AddDays(2), MessageFlags.Seen | MessageFlags.Flagged),
        ]);

        Assert.Equal(["Fence"], await Find("from:ben"));
        Assert.Equal(["About Ben", "Fence"], await Find("ben"));
        Assert.Equal(["About Ben"], await Find("subject:ben is:unread"));
        Assert.Equal(["Fence"], await Find("has:attachment"));
        Assert.Equal(["50% off"], await Find("is:flagged"));
        Assert.Equal(["50% off", "Fence"], await Find("is:read"));
        Assert.Equal(["50% off"], await Find("subject:50%"));
        Assert.Equal(["Fence"], await Find("before:2026-12-11"));
        Assert.Equal(["50% off", "About Ben"], await Find("after:2026-12-11"));
        Assert.Equal(["About Ben"], await Find("after:2026-12-11 before:2026-12-12"));
        Assert.Equal(3, (await Find("to:user@")).Count);
        Assert.Empty(await Find("from:"));
        Assert.Equal(["About Ben"], (await temp.Store.SearchAsync(null, "ben", filter: MessageFilter.Unread)).Select(m => m.Subject));

        async Task<IReadOnlyList<string>> Find(string text) =>
            (await temp.Store.SearchAsync(null, text)).Select(m => m.Subject).ToList();
    }

    [Fact]
    public async Task Filters_reach_mail_older_than_the_first_page()
    {
        await using var temp = await TempStore.CreateAsync();
        var account = TestAccounts.Create();
        await temp.Store.SaveAccountAsync(account);
        var inbox = (await temp.Store.ReplaceFoldersAsync(account.Id,
            [new MailFolder { FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox }])).Single();
        var now = DateTimeOffset.UtcNow;
        await temp.Store.UpsertMessagesAsync(inbox.Id, Enumerable.Range(1, 400).Select(i => Message((uint)i, $"M{i}", "A", now.AddHours(i),
            i == 3 ? MessageFlags.None : i == 5 ? MessageFlags.Seen | MessageFlags.Flagged : MessageFlags.Seen)));

        Assert.Equal(["M3"], (await temp.Store.GetMessagesAsync(inbox.Id, 0, 300, filter: MessageFilter.Unread)).Select(m => m.Subject));
        Assert.Equal(["M5"], (await temp.Store.GetMessagesAsync(inbox.Id, 0, 300, filter: MessageFilter.Flagged)).Select(m => m.Subject));
        Assert.Equal(300, (await temp.Store.GetMessagesAsync(inbox.Id, 0, 300)).Count);
    }

    private static MessageSummary Message(uint uid, string subject, string from, DateTimeOffset date, MessageFlags flags, bool attachment = false) => new()
    {
        Uid = uid,
        MessageId = $"{uid}@example.com",
        Subject = subject,
        From = new EmailAddress(from, from.Split(' ')[0].ToLowerInvariant() + "@example.com"),
        To = [new EmailAddress("User", "user@example.com")],
        Date = date,
        Flags = flags,
        HasAttachments = attachment,
    };
}
