using WinUIMail.Core.Accounts;
using WinUIMail.Core.Security;

namespace WinUIMail.Core.Online;

/// <summary>Parts of a Microsoft or Google account, beyond mail and calendar, that Moth can sync.</summary>
public enum OnlineFeature
{
    /// <summary>Outlook contacts (Microsoft Graph) or Google Contacts (People API).</summary>
    Contacts = 0,

    /// <summary>Microsoft To Do (Microsoft Graph) or Google Tasks.</summary>
    Tasks = 1,
}

/// <summary>Words for an <see cref="OnlineFeature"/> in messages and buttons.</summary>
public static class OnlineFeatures
{
    /// <summary>"contacts" or "tasks".</summary>
    public static string Noun(OnlineFeature feature) => feature switch
    {
        OnlineFeature.Contacts => "contacts",
        OnlineFeature.Tasks => "tasks",
        _ => feature.ToString().ToLowerInvariant(),
    };

    /// <summary>The button that asks for permission: "Connect contacts".</summary>
    public static string ConnectLabel(OnlineFeature feature) => "Connect " + Noun(feature);
}

/// <summary>
/// Gets access tokens for an account's contacts or tasks. Like the calendar, each is asked for separately,
/// the first time the user turns it on, so people who only want mail never see an extra permission screen.
/// </summary>
public interface IFeatureAccess
{
    /// <summary>Which sign-in this serves.</summary>
    AuthMethod Method { get; }

    /// <summary>
    /// Returns an access token without asking the user. Throws <see cref="FeatureAccessRequiredException"/>
    /// if the user hasn't allowed this part yet, and <see cref="SignInRequiredException"/> if the whole sign-in
    /// expired. The storedSecret is what the credential store holds for the account (Google: the refresh token).
    /// </summary>
    Task<string> GetFeatureTokenAsync(MailAccount account, OnlineFeature feature, string? storedSecret, CancellationToken ct = default);

    /// <summary>
    /// Shows the provider's permission screen. Returns a replacement secret to store (Google: the new refresh
    /// token), or null. Throws <see cref="OperationCanceledException"/> if the user backs out.
    /// </summary>
    Task<string?> GrantFeatureAccessAsync(MailAccount account, OnlineFeature feature, CancellationToken ct = default);
}

/// <summary>Thrown when the user hasn't yet allowed Moth to see an account's contacts or tasks.</summary>
public sealed class FeatureAccessRequiredException(OnlineFeature feature, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public OnlineFeature Feature { get; } = feature;
}
