using WinUIMail.Core.Model;
using WinUIMail.Core.Shipping;

namespace WinUIMail.Core.Tests.Shipping;

/// <summary>A PackageStore in a fresh temp file, deleted on dispose.</summary>
public sealed class TempPackageStore : IAsyncDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("winuimail-packages-").FullName;
    public PackageStore Store { get; }

    private TempPackageStore() => Store = new PackageStore(Path.Combine(_dir, "packages.db"));

    public static async Task<TempPackageStore> CreateAsync()
    {
        var t = new TempPackageStore();
        await t.Store.InitializeAsync();
        return t;
    }

    public ValueTask DisposeAsync()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }
}

public class PackageTrackerTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-20T12:00:00Z");

    private sealed class FakeClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class FakeMail : IPackageMailSource
    {
        public List<MailCandidate> Messages { get; } = [];
        public Dictionary<long, MessageBody> Bodies { get; } = [];
        public List<long> Downloaded { get; } = [];
        public HashSet<long> Failing { get; } = [];

        public long Add(string subject, string from, string body, DateTimeOffset date, string? messageId = null)
        {
            var id = Messages.Count + 1;
            Messages.Add(new MailCandidate(Account, new MessageSummary
            {
                Id = id, FolderId = 1, Uid = (uint)id, Subject = subject, MessageId = messageId ?? $"m{id}@example.com",
                From = new EmailAddress("Shop", from), Date = date,
            }));
            Bodies[id] = new MessageBody { MessageId = id, TextBody = body };
            return id;
        }

        public Task<IReadOnlyList<MailCandidate>> GetRecentInboxMessagesAsync(DateTimeOffset since, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<MailCandidate>>(Messages.Where(m => m.Message.Date >= since).ToList());

        public Task<MessageBody> GetBodyAsync(long messageId, CancellationToken ct = default)
        {
            if (Failing.Contains(messageId)) throw new IOException("offline");
            Downloaded.Add(messageId);
            return Task.FromResult(Bodies[messageId]);
        }
    }

    [Fact]
    public async Task Finds_a_package_and_follows_it_to_delivered()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var mail = new FakeMail();
        var tracker = new PackageTracker(t.Store, mail, new FakeClock(Now));
        mail.Add("Your order has shipped", "orders@shop.example", "Tracking number: 1Z5R89390357567127", Now.AddDays(-3));
        mail.Add("Lunch?", "friend@example.com", "1Z879E930346834440 is my locker code", Now.AddDays(-2));

        var first = await tracker.ScanAsync();

        Assert.Equal(new PackageScanResult(EmailsRead: 1, PackagesChanged: 1, Failures: 0), first);
        Assert.Equal([1L], mail.Downloaded); // the lunch email isn't downloaded
        var package = Assert.Single(await t.Store.GetPackagesAsync());
        Assert.Equal(("1Z5R89390357567127", Carrier.Ups, PackageStatus.InTransit, "Shop"),
            (package.TrackingNumber, package.Carrier, package.Status, package.Title));

        mail.Add("Delivered: your order", "orders@shop.example", "Your package 1Z5R89390357567127 was delivered.", Now.AddDays(-1));
        await tracker.ScanAsync();

        package = Assert.Single(await t.Store.GetPackagesAsync());
        Assert.Equal(PackageStatus.Delivered, package.Status);
        Assert.Equal(3L, package.MailMessageId);
        Assert.Equal([1L, 3L], mail.Downloaded); // each email is read once
    }

    [Fact]
    public async Task The_newest_email_sets_the_status_whatever_order_they_are_read_in()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var mail = new FakeMail();
        var tracker = new PackageTracker(t.Store, mail, new FakeClock(Now));
        mail.Add("Delivered: your order", "orders@shop.example", "TBA123456789012", Now.AddDays(-1));
        mail.Add("Shipped: your order", "orders@shop.example", "TBA123456789012", Now.AddDays(-4));
        await tracker.ScanAsync();
        Assert.Equal(PackageStatus.Delivered, Assert.Single(await t.Store.GetPackagesAsync()).Status);

        // An older email read later (say it was moved back to the Inbox) doesn't undo it.
        var old = new PackageSighting { Status = PackageStatus.InTransit, Date = Now.AddDays(-10) };
        Assert.False(await t.Store.RecordSightingAsync(new FoundTrackingNumber(Carrier.Amazon, "TBA123456789012"), old, Now));
    }

    [Fact]
    public async Task Emails_that_fail_to_download_are_tried_again()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var mail = new FakeMail();
        var tracker = new PackageTracker(t.Store, mail, new FakeClock(Now));
        var id = mail.Add("Shipped!", "orders@shop.example", "1Z5R89390357567127", Now.AddDays(-1));
        mail.Failing.Add(id);

        Assert.Equal(1, (await tracker.ScanAsync()).Failures);
        mail.Failing.Clear();
        Assert.Equal(1, (await tracker.ScanAsync()).PackagesChanged);
    }

    [Fact]
    public async Task Removed_packages_stay_removed_until_typed_in_again()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var mail = new FakeMail();
        var tracker = new PackageTracker(t.Store, mail, new FakeClock(Now));
        mail.Add("Shipped!", "orders@shop.example", "1Z5R89390357567127", Now.AddDays(-2));
        await tracker.ScanAsync();
        await t.Store.HideAsync(Assert.Single(await t.Store.GetPackagesAsync()).Id);

        mail.Add("Out for delivery", "orders@shop.example", "1Z5R89390357567127", Now.AddDays(-1));
        await tracker.ScanAsync();
        Assert.Empty(await t.Store.GetPackagesAsync());

        var back = await t.Store.AddManualAsync(TrackingNumbers.Identify("1Z5R89390357567127")!, "Headphones", Now);
        Assert.Equal(("Headphones", false), (back.Title, back.IsHidden));
    }

    [Fact]
    public async Task Typed_in_packages_get_news_from_later_emails()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var mail = new FakeMail();
        var tracker = new PackageTracker(t.Store, mail, new FakeClock(Now));
        await t.Store.AddManualAsync(new FoundTrackingNumber(Carrier.Unknown, "TBA123456789012"), "Books", Now.AddDays(-2));
        mail.Add("Out for delivery", "orders@shop.example", "TBA123456789012", Now.AddDays(-1));

        await tracker.ScanAsync();

        var p = Assert.Single(await t.Store.GetPackagesAsync());
        Assert.Equal(("Books", Carrier.Amazon, PackageStatus.OutForDelivery, true), (p.Title, p.Carrier, p.Status, p.IsManual));
    }

    [Fact]
    public async Task The_same_email_in_two_folders_is_read_once()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var mail = new FakeMail();
        var tracker = new PackageTracker(t.Store, mail, new FakeClock(Now));
        mail.Add("Shipped!", "orders@shop.example", "1Z5R89390357567127", Now.AddDays(-1), messageId: "same@x");
        mail.Add("Shipped!", "orders@shop.example", "1Z5R89390357567127", Now.AddDays(-1), messageId: "same@x");

        Assert.Equal(1, (await tracker.ScanAsync()).EmailsRead);
    }

    [Fact]
    public async Task Upgrading_forgets_found_packages_so_mail_is_read_again_but_keeps_typed_in_and_removed_ones()
    {
        var dir = Directory.CreateTempSubdirectory("winuimail-packages-").FullName;
        var path = Path.Combine(dir, "packages.db");
        try
        {
            // A database as the first version left it.
            await using (var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path}"))
            {
                await db.OpenAsync();
                await using var cmd = db.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE packages (id INTEGER PRIMARY KEY AUTOINCREMENT, tracking_number TEXT NOT NULL UNIQUE,
                        carrier INTEGER NOT NULL DEFAULT 0, name TEXT, sender TEXT, subject TEXT, status INTEGER NOT NULL DEFAULT 0,
                        updated_utc INTEGER NOT NULL, added_utc INTEGER NOT NULL, account_id TEXT, mail_message_id INTEGER,
                        is_manual INTEGER NOT NULL DEFAULT 0, is_hidden INTEGER NOT NULL DEFAULT 0);
                    CREATE TABLE scanned_messages (message_key TEXT PRIMARY KEY, scanned_utc INTEGER NOT NULL);
                    INSERT INTO packages (tracking_number, carrier, updated_utc, added_utc) VALUES ('221346946011', 2, 0, 0);
                    INSERT INTO packages (tracking_number, carrier, updated_utc, added_utc, is_manual) VALUES ('TBA123456789012', 5, 0, 0, 1);
                    INSERT INTO packages (tracking_number, carrier, updated_utc, added_utc, is_hidden) VALUES ('1Z5R89390357567127', 1, 0, 0, 1);
                    INSERT INTO scanned_messages VALUES ('id:a@b', 0);
                    PRAGMA user_version = 1;
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var store = new PackageStore(path);
            await store.InitializeAsync();

            Assert.Equal(["1Z5R89390357567127", "TBA123456789012"],
                (await store.GetPackagesAsync(includeHidden: true)).Select(p => p.TrackingNumber).Order());
            Assert.Empty(await store.GetScannedAsync(["id:a@b"]));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public async Task Amazon_emails_without_a_carrier_number_track_the_order()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var mail = new FakeMail();
        var tracker = new PackageTracker(t.Store, mail, new FakeClock(Now));
        const string link = "https://www.amazon.com/progress-tracker/package?orderId=114-8128511-9509858&packageIndex=0";
        mail.Add("Shipped: \"USB Door\" and 3 more items", "shipment-tracking@amazon.com",
            $"Track package\n{link}\nhttps://www.amazon.com/b/?node=221346946011", Now.AddDays(-2));
        mail.Add("Delivered: \"USB Door\" and 3 more items", "shipment-tracking@amazon.com",
            $"Your package was delivered.\n{link}", Now.AddDays(-1));

        await tracker.ScanAsync();

        var p = Assert.Single(await t.Store.GetPackagesAsync());
        Assert.Equal(("114-8128511-9509858", Carrier.Amazon, PackageStatus.Delivered), (p.TrackingNumber, p.Carrier, p.Status));
    }

    [Fact]
    public async Task Rename_and_mark_delivered_by_hand()
    {
        await using var t = await TempPackageStore.CreateAsync();
        var p = await t.Store.AddManualAsync(new FoundTrackingNumber(Carrier.Ups, "1Z5R89390357567127"), null, Now);
        Assert.Equal("UPS package", p.Title);

        await t.Store.RenameAsync(p.Id, "  Lamp ");
        await t.Store.SetStatusAsync(p.Id, PackageStatus.Delivered);

        p = Assert.Single(await t.Store.GetPackagesAsync());
        Assert.Equal(("Lamp", true), (p.Title, p.IsDelivered));
        Assert.False(p.IsActive(Now, TimeSpan.FromDays(30)));
    }
}
