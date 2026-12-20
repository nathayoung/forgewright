namespace WinUIMail.Core.Online;

/// <summary>What happened the last time an account's contacts or tasks were synced.</summary>
public enum FeatureSyncOutcome
{
    /// <summary>Not tried yet.</summary>
    NotSynced = 0,
    Synced = 1,
    /// <summary>The user needs to choose Connect contacts (or tasks) and allow access.</summary>
    NeedsAccess = 2,
    /// <summary>The account's whole sign-in expired; sign in again from Add account.</summary>
    NeedsSignIn = 3,
    /// <summary>Something else went wrong (network, server error); see the message.</summary>
    Failed = 4,
    /// <summary>Password (plain IMAP) accounts have no contacts or tasks Moth can reach.</summary>
    NotSupported = 5,
}

/// <summary>An account's sync state for contacts or tasks, for the page's account list.</summary>
public sealed record FeatureAccountStatus(Guid AccountId, string EmailAddress, FeatureSyncOutcome Outcome, string? Message = null)
{
    /// <summary>One line for the page: "Synced", "Needs permission", and so on.</summary>
    public string Summary(OnlineFeature feature) => Outcome switch
    {
        FeatureSyncOutcome.Synced => "Synced",
        FeatureSyncOutcome.NeedsAccess => $"Choose {OnlineFeatures.ConnectLabel(feature)} to allow Moth to see them",
        FeatureSyncOutcome.NeedsSignIn => "Sign in again: Settings > Add account",
        FeatureSyncOutcome.Failed => Message ?? "Couldn't sync",
        FeatureSyncOutcome.NotSupported => $"This account has no {OnlineFeatures.Noun(feature)} Moth can reach",
        _ => "Not synced yet",
    };
}
