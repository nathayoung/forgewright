using WinUIMail.Core.Accounts;
using WinUIMail.Core.Security;
using WinUIMail.Core.Sending;
using WinUIMail.Core.Tests.Fakes;

namespace WinUIMail.Core.Tests;

/// <summary>MailService with "Sign in with Microsoft/Google" accounts.</summary>
public class OAuthSignInTests : IAsyncLifetime
{
    private readonly FakeMailServer _server = new() { UserName = "me@gmail.com" };
    private readonly InMemoryCredentialStore _credentials = new();
    private readonly RecordingMailSender _sender = new();
    private readonly FakeOAuthProvider _google = new(AuthMethod.Google);
    private FakeImapSessionFactory _factory = null!;
    private TempStore _temp = null!;
    private MailService _service = null!;

    public async Task InitializeAsync()
    {
        _temp = await TempStore.CreateAsync();
        _factory = new FakeImapSessionFactory(_server);
        _service = new MailService(_temp.Store, _credentials, _factory, _sender, oauthProviders: [_google]);
    }

    public async Task DisposeAsync() => await _temp.DisposeAsync();

    [Fact]
    public async Task SignIn_saves_the_account_and_the_refresh_token()
    {
        var account = await _service.SignInAsync(AuthMethod.Google);

        Assert.Equal("me@gmail.com", account.EmailAddress);
        Assert.Equal("Me Myself", account.DisplayName);
        Assert.Equal(AuthMethod.Google, account.Auth);
        Assert.Equal("imap.gmail.com", account.Imap.Host);
        Assert.Equal("refresh-1", await _credentials.GetPasswordAsync(account.Id));
        Assert.True(Assert.Single(_factory.Sessions).Disposed);
        Assert.True(Assert.Single(_factory.Credentials).IsOAuthToken);

        var saved = Assert.Single(await _service.GetAccountsAsync());
        Assert.Equal(AuthMethod.Google, saved.Auth);
    }

    [Fact]
    public async Task SignIn_uses_a_typed_display_name_over_the_one_from_Google()
    {
        var account = await _service.SignInAsync(AuthMethod.Google, displayName: "  Nate  ");
        Assert.Equal("Nate", account.DisplayName);
    }

    [Fact]
    public async Task SignIn_that_IMAP_rejects_saves_nothing()
    {
        _factory.AccessToken = "something-else";
        await Assert.ThrowsAsync<MailKit.Security.AuthenticationException>(() => _service.SignInAsync(AuthMethod.Google));
        Assert.Empty(await _service.GetAccountsAsync());
    }

    [Fact]
    public async Task Signing_in_again_refreshes_the_existing_account()
    {
        var first = await _service.SignInAsync(AuthMethod.Google);
        _google.RefreshToken = "refresh-2";

        var second = await _service.SignInAsync(AuthMethod.Google);

        Assert.Equal(first.Id, second.Id);
        Assert.Single(await _service.GetAccountsAsync());
        Assert.Equal("refresh-2", await _credentials.GetPasswordAsync(first.Id));
    }

    [Fact]
    public async Task SignIn_for_a_mailbox_added_with_a_password_is_refused()
    {
        _server.Password = "pw";
        await _service.AddAccountAsync(TestAccounts.Create(email: "me@gmail.com"), "pw");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.SignInAsync(AuthMethod.Google));
        Assert.Contains("already added with a password", ex.Message);
    }

    [Fact]
    public async Task Sync_and_send_use_a_fresh_token_from_the_stored_refresh_token()
    {
        var account = await _service.SignInAsync(AuthMethod.Google);
        _google.AccessToken = _factory.AccessToken = "newer-token";

        await _service.SyncAccountAsync(account.Id);
        await _service.SendAsync(account.Id, new OutgoingMessage { To = [new("Bob", "bob@example.com")], TextBody = "hi" });

        Assert.All(_google.SecretsSeen, s => Assert.Equal("refresh-1", s));
        var (_, credential, _) = Assert.Single(_sender.Sent);
        Assert.True(credential.IsOAuthToken);
        Assert.Equal("newer-token", credential.Secret);
    }

    [Fact]
    public async Task A_replacement_refresh_token_is_saved()
    {
        var account = await _service.SignInAsync(AuthMethod.Google);
        _google.RotateTo = "refresh-rotated";

        await _service.SyncAccountAsync(account.Id);

        Assert.Equal("refresh-rotated", await _credentials.GetPasswordAsync(account.Id));
    }

    [Fact]
    public async Task Revoked_access_asks_the_user_to_sign_in_again()
    {
        var account = await _service.SignInAsync(AuthMethod.Google);
        _google.Revoked = true;

        var ex = await Assert.ThrowsAsync<SignInRequiredException>(() => _service.SyncAccountAsync(account.Id));
        Assert.Equal(ex.Message, MailErrorMessages.Describe(ex, account));
    }

    [Fact]
    public async Task Removing_the_account_signs_it_out()
    {
        var account = await _service.SignInAsync(AuthMethod.Google);
        await _service.RemoveAccountAsync(account.Id);

        Assert.Equal([account.Id], _google.SignedOut);
        Assert.Null(await _credentials.GetPasswordAsync(account.Id));
    }

    [Fact]
    public async Task Sign_in_methods_without_a_provider_are_reported()
    {
        Assert.True(_service.CanSignInWith(AuthMethod.Google));
        Assert.False(_service.CanSignInWith(AuthMethod.Microsoft));
        await Assert.ThrowsAsync<SignInRequiredException>(() => _service.SignInAsync(AuthMethod.Microsoft));
    }

    [Fact]
    public async Task Password_accounts_cannot_be_added_as_OAuth_accounts()
    {
        var account = TestAccounts.Create() with { Auth = AuthMethod.Google };
        await Assert.ThrowsAsync<ArgumentException>(() => _service.AddAccountAsync(account, "pw"));
    }
}
