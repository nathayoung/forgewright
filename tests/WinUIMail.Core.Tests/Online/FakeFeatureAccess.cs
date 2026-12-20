using WinUIMail.Core.Accounts;
using WinUIMail.Core.Online;

namespace WinUIMail.Core.Tests.Online;

/// <summary>Contacts/tasks token source for tests: hands out a fixed token, or throws what it's told to.</summary>
public sealed class FakeFeatureAccess(AuthMethod method) : IFeatureAccess
{
    public AuthMethod Method => method;
    public Exception? Throw { get; set; }
    public string? GrantSecret { get; set; } = "new-refresh-token";
    public List<(OnlineFeature Feature, string? Secret)> Asked { get; } = [];
    public List<OnlineFeature> Grants { get; } = [];

    public Task<string> GetFeatureTokenAsync(MailAccount account, OnlineFeature feature, string? storedSecret, CancellationToken ct = default)
    {
        Asked.Add((feature, storedSecret));
        return Throw is null ? Task.FromResult($"token-{feature}-{account.EmailAddress}") : Task.FromException<string>(Throw);
    }

    public Task<string?> GrantFeatureAccessAsync(MailAccount account, OnlineFeature feature, CancellationToken ct = default)
    {
        Grants.Add(feature);
        Throw = null;
        return Task.FromResult(GrantSecret);
    }
}
