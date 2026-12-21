using Microsoft.Identity.Client;
using Microsoft.Identity.Client.Broker;
using Microsoft.Identity.Client.Extensions.Msal;
using WinUIMail.Core.Accounts;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Online;
using WinUIMail.Core.Security;

namespace WinUIMail.Services;

/// <summary>
/// Sign in with Microsoft for Outlook.com, Hotmail, MSN, Live and Microsoft 365 mailboxes.
/// Uses MSAL with the Windows account broker (WAM), so sign-in is the same Windows 11 account
/// picker other apps use, and accounts already on the PC can be picked without typing a password.
/// MSAL keeps the tokens in its own cache, encrypted for the Windows user (DPAPI), in the app's
/// local data folder; nothing goes into the credential store.
/// </summary>
public sealed class MicrosoftOAuthProvider : IOAuthProvider, ICalendarAccess, IFeatureAccess
{
    // IMAP and SMTP access to the user's own mailbox. MSAL adds openid, profile and offline_access itself.
    private static readonly string[] Scopes =
    [
        "https://outlook.office.com/IMAP.AccessAsUser.All",
        "https://outlook.office.com/SMTP.Send",
    ];

    // Read and change the user's calendars through Microsoft Graph. Asked for separately, the first
    // time the calendar is used. (Tokens are per service, so mail and calendar get separate tokens.)
    private static readonly string[] CalendarScopes = ["https://graph.microsoft.com/Calendars.ReadWrite"];

    // Contacts and Microsoft To Do through Microsoft Graph, each asked for the first time it is turned on.
    private static string[] FeatureScopes(OnlineFeature feature) => feature switch
    {
        OnlineFeature.Contacts => ["https://graph.microsoft.com/Contacts.ReadWrite"],
        OnlineFeature.Tasks => ["https://graph.microsoft.com/Tasks.ReadWrite"],
        _ => throw new ArgumentOutOfRangeException(nameof(feature)),
    };

    // Tenant ID that all personal Microsoft accounts (Outlook.com, Hotmail, MSN, Live) belong to.
    private const string PersonalAccountsTenant = "9188040d-6c67-4c5b-b112-36a304b66dad";

    private static readonly ServerEndpoint Imap = new("outlook.office365.com", 993, ConnectionSecurity.SslOnConnect);
    private static readonly ServerEndpoint PersonalSmtp = new("smtp-mail.outlook.com", 587, ConnectionSecurity.StartTls);
    private static readonly ServerEndpoint WorkSmtp = new("smtp.office365.com", 587, ConnectionSecurity.StartTls);

    /// <summary>Made on first use: loading MSAL takes a while, and Moth's window shouldn't wait for it.</summary>
    private readonly Lazy<IPublicClientApplication> _app;
    private readonly Lazy<Task> _cacheReady;

    /// <param name="clientId">The Application (client) ID from the Microsoft Entra portal.</param>
    /// <param name="ownerWindow">The window the sign-in dialog belongs to.</param>
    /// <param name="cacheDirectory">Where the encrypted token cache file lives.</param>
    public MicrosoftOAuthProvider(string clientId, Func<IntPtr> ownerWindow, string cacheDirectory)
    {
        _app = new(() => PublicClientApplicationBuilder.Create(clientId)
            .WithAuthority(AadAuthorityAudience.AzureAdAndPersonalMicrosoftAccount)
            .WithBroker(new BrokerOptions(BrokerOptions.OperatingSystems.Windows) { Title = "Moth" })
            .WithParentActivityOrWindow(ownerWindow)
            .Build());

        _cacheReady = new Lazy<Task>(async () =>
        {
            var storage = new StorageCreationPropertiesBuilder("msal-cache.bin", cacheDirectory).Build();
            var helper = await MsalCacheHelper.CreateAsync(storage).ConfigureAwait(false);
            helper.RegisterCache(_app.Value.UserTokenCache);
        });
    }

    public AuthMethod Method => AuthMethod.Microsoft;

    public async Task<OAuthSignIn> SignInAsync(CancellationToken ct = default)
    {
        await _cacheReady.Value.ConfigureAwait(true);

        AuthenticationResult result;
        try
        {
            result = await _app.Value.AcquireTokenInteractive(Scopes)
                .WithPrompt(Prompt.SelectAccount)
                .ExecuteAsync(ct)
                .ConfigureAwait(false);
        }
        catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            throw new OperationCanceledException("Microsoft sign-in was cancelled.", ex);
        }

        var email = result.Account.Username;
        var name = result.ClaimsPrincipal?.FindFirst("name")?.Value;
        var personal = string.Equals(result.TenantId, PersonalAccountsTenant, StringComparison.OrdinalIgnoreCase);
        return new OAuthSignIn(email, name, result.AccessToken, SecretToStore: null, Imap, personal ? PersonalSmtp : WorkSmtp);
    }

    public async Task<OAuthToken> GetAccessTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default)
    {
        await _cacheReady.Value.ConfigureAwait(false);
        var msalAccount = await FindAsync(account).ConfigureAwait(false);
        try
        {
            var request = msalAccount is not null
                ? _app.Value.AcquireTokenSilent(Scopes, msalAccount)
                : _app.Value.AcquireTokenSilent(Scopes, account.EmailAddress);
            var result = await request.ExecuteAsync(ct).ConfigureAwait(false);
            return new OAuthToken(result.AccessToken);
        }
        catch (MsalUiRequiredException ex)
        {
            throw new SignInRequiredException(
                $"Microsoft needs you to sign in to {account.EmailAddress} again: Settings > Add account > Sign in with Microsoft.", ex);
        }
    }

    public async Task SignOutAsync(MailAccount account, CancellationToken ct = default)
    {
        await _cacheReady.Value.ConfigureAwait(false);
        if (await FindAsync(account).ConfigureAwait(false) is { } msalAccount)
            await _app.Value.RemoveAsync(msalAccount).ConfigureAwait(false);
    }

    public async Task<string> GetCalendarTokenAsync(MailAccount account, string? storedSecret, CancellationToken ct = default)
    {
        await _cacheReady.Value.ConfigureAwait(false);
        var msalAccount = await FindAsync(account).ConfigureAwait(false)
            ?? throw new SignInRequiredException(
                $"Microsoft needs you to sign in to {account.EmailAddress} again: Settings > Add account > Sign in with Microsoft.");
        try
        {
            var result = await _app.Value.AcquireTokenSilent(CalendarScopes, msalAccount).ExecuteAsync(ct).ConfigureAwait(false);
            return result.AccessToken;
        }
        catch (MsalUiRequiredException ex)
        {
            throw new CalendarAccessRequiredException(
                $"Moth doesn't have permission to see the calendar of {account.EmailAddress} yet. Choose Connect calendar to allow it.", ex);
        }
    }

    public async Task<string?> GrantCalendarAccessAsync(MailAccount account, CancellationToken ct = default)
    {
        await _cacheReady.Value.ConfigureAwait(true);
        var msalAccount = await FindAsync(account).ConfigureAwait(true);
        var request = _app.Value.AcquireTokenInteractive(CalendarScopes);
        request = msalAccount is not null ? request.WithAccount(msalAccount) : request.WithLoginHint(account.EmailAddress);
        AuthenticationResult result;
        try
        {
            result = await request.ExecuteAsync(ct).ConfigureAwait(false);
        }
        catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            throw new OperationCanceledException("Microsoft sign-in was cancelled.", ex);
        }

        if (!string.Equals(result.Account.Username, account.EmailAddress, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"You picked {result.Account.Username}, but this calendar belongs to {account.EmailAddress}. " +
                "Choose Connect calendar again and pick that account.");
        return null; // MSAL keeps the tokens in its own cache.
    }

    public async Task<string> GetFeatureTokenAsync(MailAccount account, OnlineFeature feature, string? storedSecret,
        CancellationToken ct = default)
    {
        await _cacheReady.Value.ConfigureAwait(false);
        var msalAccount = await FindAsync(account).ConfigureAwait(false)
            ?? throw new SignInRequiredException(
                $"Microsoft needs you to sign in to {account.EmailAddress} again: Settings > Add account > Sign in with Microsoft.");
        try
        {
            var result = await _app.Value.AcquireTokenSilent(FeatureScopes(feature), msalAccount).ExecuteAsync(ct).ConfigureAwait(false);
            return result.AccessToken;
        }
        catch (MsalUiRequiredException ex)
        {
            throw new FeatureAccessRequiredException(feature,
                $"Moth doesn't have permission to see the {OnlineFeatures.Noun(feature)} of {account.EmailAddress} yet. " +
                $"Choose {OnlineFeatures.ConnectLabel(feature)} to allow it.", ex);
        }
    }

    public async Task<string?> GrantFeatureAccessAsync(MailAccount account, OnlineFeature feature, CancellationToken ct = default)
    {
        await _cacheReady.Value.ConfigureAwait(true);
        var msalAccount = await FindAsync(account).ConfigureAwait(true);
        var request = _app.Value.AcquireTokenInteractive(FeatureScopes(feature));
        request = msalAccount is not null ? request.WithAccount(msalAccount) : request.WithLoginHint(account.EmailAddress);
        AuthenticationResult result;
        try
        {
            result = await request.ExecuteAsync(ct).ConfigureAwait(false);
        }
        catch (MsalClientException ex) when (ex.ErrorCode == MsalError.AuthenticationCanceledError)
        {
            throw new OperationCanceledException("Microsoft sign-in was cancelled.", ex);
        }

        if (!string.Equals(result.Account.Username, account.EmailAddress, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"You picked {result.Account.Username}, but these {OnlineFeatures.Noun(feature)} belong to {account.EmailAddress}. " +
                $"Choose {OnlineFeatures.ConnectLabel(feature)} again and pick that account.");
        return null; // MSAL keeps the tokens in its own cache.
    }

    private async Task<IAccount?> FindAsync(MailAccount account) =>
        (await _app.Value.GetAccountsAsync().ConfigureAwait(false))
            .FirstOrDefault(a => string.Equals(a.Username, account.EmailAddress, StringComparison.OrdinalIgnoreCase));
}
