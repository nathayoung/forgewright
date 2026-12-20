using WinUIMail.Core.Accounts;
using WinUIMail.Core.Security;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests.Mail;

public class WatchInboxTests : IAsyncLifetime
{
    private readonly FakeMailServer _server = new();
    private TempStore _temp = null!;
    private MailService _service = null!;
    private MailAccount _account = null!;

    public async Task InitializeAsync()
    {
        MailService.FirstReconnectDelay = TimeSpan.FromMilliseconds(20);
        _temp = await TempStore.CreateAsync();
        _service = new MailService(_temp.Store, new InMemoryCredentialStore(), new FakeImapSessionFactory(_server), new RecordingMailSender());
        _account = await _service.AddAccountAsync(TestAccounts.Create(), _server.Password);
        await _service.SyncAccountAsync(_account.Id);
    }

    public async Task DisposeAsync() => await _temp.DisposeAsync();

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task New_mail_wakes_the_watcher_and_it_reconnects_after_a_drop()
    {
        var calls = 0;
        var problems = new List<Exception?>();
        using var cts = new CancellationTokenSource();
        var watching = _service.WatchInboxAsync(_account.Id, _ =>
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        }, e => { lock (problems) problems.Add(e); }, cts.Token);

        await WaitUntil(() => calls == 1); // checks once on connecting
        _server.Add("INBOX", "Hello");
        await WaitUntil(() => calls == 2);

        _server.Failing = true;
        await WaitUntil(() => { lock (problems) return problems.Any(p => p is not null); });
        _server.Failing = false;
        await WaitUntil(() => calls >= 3); // reconnected and checked again

        cts.Cancel();
        await watching; // ends quietly
    }
}
