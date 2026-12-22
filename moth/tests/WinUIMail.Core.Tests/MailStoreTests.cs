using WinUIMail.Core.Accounts;
using WinUIMail.Core.Model;
using WinUIMail.Core.Storage;

namespace WinUIMail.Core.Tests;

public class MailStoreTests
{
    private static MessageSummary Msg(uint uid, string subject, DateTimeOffset date, MessageFlags flags = MessageFlags.None) => new()
    {
        Uid = uid,
        Subject = subject,
        Date = date,
        Flags = flags,
        From = new EmailAddress("Alice", "alice@example.com"),
        To = [new EmailAddress("Smith, John \"JJ\"", "john@example.com"), new EmailAddress(null, "jane@example.com")],
    };

    private static async Task<(TempStore, MailAccount, MailFolder)> SeedAsync()
    {
        var t = await TempStore.CreateAsync();
        var account = TestAccounts.Create();
        await t.Store.SaveAccountAsync(account);
        var folders = await t.Store.ReplaceFoldersAsync(account.Id,
            [new MailFolder { FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox }]);
        return (t, account, folders[0]);
    }

    [Fact]
    public async Task Unread_inbox_mail_is_counted_without_snoozed_messages_or_other_folders()
    {
        await using var t = await TempStore.CreateAsync();
        var account = TestAccounts.Create();
        await t.Store.SaveAccountAsync(account);
        var folders = await t.Store.ReplaceFoldersAsync(account.Id, [
            new MailFolder { AccountId = account.Id, FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox },
            new MailFolder { AccountId = account.Id, FullName = "Junk", DisplayName = "Junk", Role = FolderRole.Junk }]);
        var now = DateTimeOffset.UtcNow;
        MessageSummary New(uint uid, MessageFlags flags = MessageFlags.None) =>
            new() { Uid = uid, MessageId = $"m{uid}", Subject = $"S{uid}", Date = now.AddMinutes(uid), Flags = flags };
        await t.Store.UpsertMessagesAsync(folders.Single(f => f.Role == FolderRole.Inbox).Id,
            [New(1), New(2), New(3), New(4, MessageFlags.Seen), New(5)]);
        await t.Store.UpsertMessagesAsync(folders.Single(f => f.Role == FolderRole.Junk).Id, [New(9)]);
        await t.Store.SaveMarkAsync(new Core.Mail.MessageMark { AccountId = account.Id, Key = "m5", SnoozedUntilUtc = now.AddDays(1) });

        var (count, newest) = await t.Store.GetUnreadInboxAsync(now, 2);

        Assert.Equal(3, count);
        Assert.Equal(["S3", "S2"], newest.Select(m => m.Message.Subject));
        Assert.All(newest, m => Assert.Equal(account.Id, m.AccountId));
    }

    [Fact]
    public async Task Initialize_sets_latest_schema_version_and_is_idempotent()
    {
        await using var t = await TempStore.CreateAsync();
        await t.Store.InitializeAsync();
        Assert.Equal(SchemaMigrations.LatestVersion, await t.Store.GetSchemaVersionAsync());
    }

    [Fact]
    public async Task Initialize_refuses_a_database_from_a_newer_version()
    {
        await using var t = await TempStore.CreateAsync();
        await using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={t.Path}"))
        {
            await db.OpenAsync();
            await SqliteDatabase.Exec(db, $"PRAGMA user_version = {SchemaMigrations.LatestVersion + 1};", default);
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() => t.Store.InitializeAsync());
    }

    [Fact]
    public async Task Unread_counts_match_each_folder_and_leave_out_other_accounts()
    {
        await using var t = await TempStore.CreateAsync();
        var account = TestAccounts.Create();
        var other = TestAccounts.Create("other@example.com");
        await t.Store.SaveAccountAsync(account);
        await t.Store.SaveAccountAsync(other);
        var folders = await t.Store.ReplaceFoldersAsync(account.Id,
        [
            new MailFolder { FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox },
            new MailFolder { FullName = "Read", DisplayName = "Read" },
            new MailFolder { FullName = "Empty", DisplayName = "Empty" },
        ]);
        var otherInbox = (await t.Store.ReplaceFoldersAsync(other.Id,
            [new MailFolder { FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox }]))[0];
        var now = DateTimeOffset.UtcNow;
        long Id(string name) => folders.Single(f => f.FullName == name).Id;
        await t.Store.UpsertMessagesAsync(Id("INBOX"), [Msg(1, "a", now), Msg(2, "b", now, MessageFlags.Seen), Msg(3, "c", now, MessageFlags.Flagged)]);
        await t.Store.UpsertMessagesAsync(Id("Read"), [Msg(1, "d", now, MessageFlags.Seen)]);
        await t.Store.UpsertMessagesAsync(otherInbox.Id, [Msg(1, "e", now)]);

        var counts = await t.Store.GetUnreadCountsAsync(account.Id);

        Assert.Equal(new Dictionary<long, int> { [Id("INBOX")] = 2 }, counts);
        foreach (var f in folders) Assert.Equal(await t.Store.GetUnreadCountAsync(f.Id), counts.GetValueOrDefault(f.Id));
    }

    /// <summary>Holds everything posted to it, like a UI thread that is busy: work that needs it can't finish.</summary>
    private sealed class BusyUiThread : SynchronizationContext
    {
        public int Posted;

        public override void Post(SendOrPostCallback d, object? state) => Interlocked.Increment(ref Posted);
    }

    [Fact]
    public async Task Reads_run_off_the_calling_thread_and_never_need_it_back()
    {
        await using var t = await TempStore.CreateAsync();
        var before = SynchronizationContext.Current;
        var ui = new BusyUiThread();
        Task<IReadOnlyList<MailAccount>> read;
        SynchronizationContext.SetSynchronizationContext(ui);
        try
        {
            read = t.Store.GetAccountsAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        Assert.Empty(await read.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(0, ui.Posted);
    }

    [Fact]
    public async Task Account_round_trips_and_updates_in_place()
    {
        await using var t = await TempStore.CreateAsync();
        var account = TestAccounts.Create();
        await t.Store.SaveAccountAsync(account);
        await t.Store.SaveAccountAsync(account with { DisplayName = "Renamed", Smtp = new ServerEndpoint("smtp.x.com", 587, ConnectionSecurity.StartTls) });

        var all = await t.Store.GetAccountsAsync();
        var loaded = Assert.Single(all);
        Assert.Equal(account.Id, loaded.Id);
        Assert.Equal("Renamed", loaded.DisplayName);
        Assert.Equal(new ServerEndpoint("smtp.x.com", 587, ConnectionSecurity.StartTls), loaded.Smtp);
        Assert.Equal(account.Imap, loaded.Imap);
        Assert.Equal(account.CreatedUtc.ToUnixTimeMilliseconds(), loaded.CreatedUtc.ToUnixTimeMilliseconds());
    }

    [Fact]
    public async Task Save_rejects_invalid_account()
    {
        await using var t = await TempStore.CreateAsync();
        await Assert.ThrowsAsync<ArgumentException>(() => t.Store.SaveAccountAsync(TestAccounts.Create(email: "not-an-address")));
        await Assert.ThrowsAsync<ArgumentException>(() => t.Store.SaveAccountAsync(TestAccounts.Create(imapPort: 0)));
    }

    [Fact]
    public async Task Deleting_account_cascades_to_folders_messages_and_bodies()
    {
        var (t, account, inbox) = await SeedAsync();
        await using var _ = t;
        await t.Store.UpsertMessagesAsync(inbox.Id, [Msg(1, "a", DateTimeOffset.UtcNow)]);
        var m = (await t.Store.GetMessagesAsync(inbox.Id))[0];
        await t.Store.SaveBodyAsync(new MessageBody { MessageId = m.Id, TextBody = "x" }, "x");

        await t.Store.DeleteAccountAsync(account.Id);

        Assert.Empty(await t.Store.GetAccountsAsync());
        Assert.Empty(await t.Store.GetFoldersAsync(account.Id));
        Assert.Null(await t.Store.GetMessageAsync(m.Id));
        Assert.Null(await t.Store.GetBodyAsync(m.Id));
    }

    [Fact]
    public async Task ReplaceFolders_adds_updates_removes_and_keeps_sync_state()
    {
        var (t, account, inbox) = await SeedAsync();
        await using var _ = t;
        await t.Store.SetFolderSyncStateAsync(inbox.Id, 42, DateTimeOffset.UtcNow);
        await t.Store.ReplaceFoldersAsync(account.Id,
        [
            new MailFolder { FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox },
            new MailFolder { FullName = "Old", DisplayName = "Old" },
        ]);

        var result = await t.Store.ReplaceFoldersAsync(account.Id,
        [
            new MailFolder { FullName = "INBOX", DisplayName = "Inbox", Role = FolderRole.Inbox },
            new MailFolder { FullName = "Archive", DisplayName = "Archive", Role = FolderRole.Archive, Delimiter = '/' },
            new MailFolder { FullName = "Projects", DisplayName = "Projects", CanSelect = false },
        ]);

        Assert.Equal(["INBOX", "Archive", "Projects"], result.Select(f => f.FullName));
        var keptInbox = result[0];
        Assert.Equal(inbox.Id, keptInbox.Id);
        Assert.Equal(42u, keptInbox.UidValidity);
        Assert.Equal('/', result[1].Delimiter);
        Assert.False(result[2].CanSelect);
    }

    [Fact]
    public async Task Messages_are_listed_newest_first_with_paging_and_round_trip_addresses()
    {
        var (t, _, inbox) = await SeedAsync();
        await using var __ = t;
        var day = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        await t.Store.UpsertMessagesAsync(inbox.Id,
            Enumerable.Range(1, 5).Select(i => Msg((uint)i, $"m{i}", day.AddDays(i))));

        var page1 = await t.Store.GetMessagesAsync(inbox.Id, 0, 2);
        var page2 = await t.Store.GetMessagesAsync(inbox.Id, 2, 2);
        Assert.Equal(["m5", "m4"], page1.Select(m => m.Subject));
        Assert.Equal(["m3", "m2"], page2.Select(m => m.Subject));

        var m = page1[0];
        Assert.Equal(day.AddDays(5), m.Date);
        Assert.Equal(new EmailAddress("Alice", "alice@example.com"), m.From);
        Assert.Equal([new EmailAddress("Smith, John \"JJ\"", "john@example.com"), new EmailAddress(null, "jane@example.com")], m.To);
        Assert.Empty(m.Cc);
    }

    [Fact]
    public async Task Upsert_updates_existing_uid_and_keeps_preview()
    {
        var (t, _, inbox) = await SeedAsync();
        await using var __ = t;
        await t.Store.UpsertMessagesAsync(inbox.Id, [Msg(7, "first", DateTimeOffset.UtcNow)]);
        var id = (await t.Store.GetMessagesAsync(inbox.Id))[0].Id;
        await t.Store.SaveBodyAsync(new MessageBody { MessageId = id, TextBody = "body" }, "preview text");

        await t.Store.UpsertMessagesAsync(inbox.Id, [Msg(7, "second", DateTimeOffset.UtcNow, MessageFlags.Seen)]);

        var m = Assert.Single(await t.Store.GetMessagesAsync(inbox.Id));
        Assert.Equal(id, m.Id);
        Assert.Equal("second", m.Subject);
        Assert.True(m.IsRead);
        Assert.Equal("preview text", m.Preview);
    }

    [Fact]
    public async Task Flags_unread_count_and_deletes()
    {
        var (t, _, inbox) = await SeedAsync();
        await using var __ = t;
        var now = DateTimeOffset.UtcNow;
        await t.Store.UpsertMessagesAsync(inbox.Id,
            [Msg(1, "a", now, MessageFlags.Seen), Msg(2, "b", now), Msg(3, "c", now)]);
        Assert.Equal(2, await t.Store.GetUnreadCountAsync(inbox.Id));

        await t.Store.UpdateFlagsAsync(inbox.Id, new Dictionary<uint, MessageFlags> { [2] = MessageFlags.Seen | MessageFlags.Flagged });
        await t.Store.DeleteMessagesAsync(inbox.Id, [3]);

        var flags = await t.Store.GetUidFlagsAsync(inbox.Id);
        Assert.Equal(new Dictionary<uint, MessageFlags> { [1] = MessageFlags.Seen, [2] = MessageFlags.Seen | MessageFlags.Flagged }, flags);
        Assert.Equal(0, await t.Store.GetUnreadCountAsync(inbox.Id));
    }

    [Fact]
    public async Task Search_matches_subject_and_sender_and_escapes_wildcards()
    {
        var (t, account, inbox) = await SeedAsync();
        await using var __ = t;
        var now = DateTimeOffset.UtcNow;
        await t.Store.UpsertMessagesAsync(inbox.Id, [Msg(1, "Quarterly report", now), Msg(2, "100% done", now), Msg(3, "1000 things", now)]);

        Assert.Equal(["Quarterly report"], (await t.Store.SearchAsync(account.Id, "quarterly")).Select(m => m.Subject));
        Assert.Equal(["100% done"], (await t.Store.SearchAsync(account.Id, "100%")).Select(m => m.Subject));
        Assert.Equal(3, (await t.Store.SearchAsync(account.Id, "alice@")).Count);
    }

    [Fact]
    public async Task Mail_with_a_person_matches_sender_and_recipients_newest_first()
    {
        var (t, _, inbox) = await SeedAsync();
        await using var __ = t;
        var now = DateTimeOffset.UtcNow;
        await t.Store.UpsertMessagesAsync(inbox.Id,
        [
            Msg(1, "old", now.AddDays(-1)),
            Msg(2, "new", now) with { From = new EmailAddress("Bob", "bob@example.com") },
            Msg(3, "other", now) with { From = new EmailAddress("Bob", "bob@example.com"), To = [] },
        ]);

        Assert.Equal(["new", "old"], (await t.Store.GetMailWithAsync(["JANE@example.com"])).Select(m => m.Subject));
        Assert.Equal(["old"], (await t.Store.GetMailWithAsync(["alice@example.com"])).Select(m => m.Subject));
        Assert.Empty(await t.Store.GetMailWithAsync(["not-an-address"]));
        Assert.Equal(now.ToUnixTimeMilliseconds(), (await t.Store.GetLastHeardAsync(["x@y.z", "BOB@example.com"]))!.Value.ToUnixTimeMilliseconds());
        Assert.Null(await t.Store.GetLastHeardAsync(["jane@example.com"]));
        Assert.Null(await t.Store.GetLastHeardAsync([]));
    }

    [Fact]
    public async Task Flagged_mail_lists_only_flagged_messages_newest_first()
    {
        var (t, _, inbox) = await SeedAsync();
        await using var __ = t;
        var now = DateTimeOffset.UtcNow;
        await t.Store.UpsertMessagesAsync(inbox.Id,
            [Msg(1, "old", now.AddDays(-1), MessageFlags.Flagged), Msg(2, "new", now, MessageFlags.Flagged | MessageFlags.Seen), Msg(3, "plain", now)]);
        Assert.Equal(["new", "old"], (await t.Store.GetFlaggedAsync()).Select(m => m.Subject));
    }

    [Fact]
    public async Task Search_needs_every_word_and_looks_in_recipients_and_downloaded_text()
    {
        var (t, account, inbox) = await SeedAsync();
        await using var __ = t;
        var now = DateTimeOffset.UtcNow;
        await t.Store.UpsertMessagesAsync(inbox.Id,
            [Msg(1, "Your Amazon order", now), Msg(2, "Amazon delivery update", now.AddMinutes(1)), Msg(3, "Lunch", now)]);
        var lunch = (await t.Store.GetMessagesAsync(inbox.Id)).Single(m => m.Subject == "Lunch");
        await t.Store.SaveBodyAsync(new MessageBody { MessageId = lunch.Id, TextBody = "Meet at the taqueria" }, "Meet");

        Assert.Equal(["Amazon delivery update", "Your Amazon order"],
            (await t.Store.SearchAsync(account.Id, "amazon")).Select(m => m.Subject));
        Assert.Equal(["Your Amazon order"], (await t.Store.SearchAsync(null, "amazon  ORDER")).Select(m => m.Subject));
        Assert.Equal(["Lunch"], (await t.Store.SearchAsync(null, "taqueria")).Select(m => m.Subject));
        Assert.Equal(3, (await t.Store.SearchAsync(null, "jane@example")).Count);
        Assert.Empty(await t.Store.SearchAsync(null, "   "));
        Assert.Empty(await t.Store.SearchAsync(Guid.NewGuid(), "amazon"));
    }

    [Fact]
    public async Task Body_and_attachments_round_trip_and_set_preview()
    {
        var (t, _, inbox) = await SeedAsync();
        await using var __ = t;
        await t.Store.UpsertMessagesAsync(inbox.Id, [Msg(1, "a", DateTimeOffset.UtcNow)]);
        var id = (await t.Store.GetMessagesAsync(inbox.Id))[0].Id;
        Assert.Null(await t.Store.GetBodyAsync(id));

        await t.Store.SaveBodyAsync(new MessageBody
        {
            MessageId = id,
            TextBody = "plain",
            HtmlBody = "<p>html</p>",
            Attachments = [new AttachmentInfo("a.pdf", "application/pdf", 1234), new AttachmentInfo("b.png", "image/png", 5)],
        }, "plain");

        var body = await t.Store.GetBodyAsync(id);
        Assert.NotNull(body);
        Assert.Equal("plain", body.TextBody);
        Assert.Equal("<p>html</p>", body.HtmlBody);
        Assert.Equal(["a.pdf", "b.png"], body.Attachments.Select(a => a.FileName));
        Assert.Equal(1234, body.Attachments[0].Size);

        var m = await t.Store.GetMessageAsync(id);
        Assert.Equal("plain", m!.Preview);
        Assert.True(m.HasAttachments);
    }

    [Fact]
    public async Task ClearFolder_drops_messages_and_uid_validity()
    {
        var (t, _, inbox) = await SeedAsync();
        await using var __ = t;
        await t.Store.SetFolderSyncStateAsync(inbox.Id, 5, DateTimeOffset.UtcNow);
        await t.Store.UpsertMessagesAsync(inbox.Id, [Msg(1, "a", DateTimeOffset.UtcNow)]);

        await t.Store.ClearFolderAsync(inbox.Id);

        Assert.Empty(await t.Store.GetMessagesAsync(inbox.Id));
        Assert.Null((await t.Store.GetFolderAsync(inbox.Id))!.UidValidity);
    }
}
