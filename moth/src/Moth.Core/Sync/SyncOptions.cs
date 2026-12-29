namespace Moth.Core.Sync;

public sealed record SyncOptions
{
    /// <summary>
    /// On a folder's first sync, how many of the newest messages to download.
    /// Older mail is not fetched. Settable while running (Settings > Messages to download per folder).
    /// </summary>
    public int InitialMessageWindow { get; set; } = 500;

    /// <summary>How many summaries to request per FETCH.</summary>
    public int FetchBatchSize { get; init; } = 200;

    /// <summary>
    /// A folder that looks unchanged is still checked message by message this often, on servers that don't report every
    /// change in a folder's state (<see cref="RemoteFolderState.ModSeq"/>), and once a day on the others.
    /// </summary>
    public TimeSpan ThoroughCheckEvery { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Clock used for sync timestamps; replaceable in tests.</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;
}

/// <summary>What changed in one folder during a sync.</summary>
public sealed record FolderSyncResult(string FolderFullName, int Added, int Removed, int FlagsChanged, bool UidValidityReset);

/// <summary>What changed in an account during a sync.</summary>
public sealed record AccountSyncResult(IReadOnlyList<FolderSyncResult> Folders)
{
    public int Added => Folders.Sum(f => f.Added);
    public int Removed => Folders.Sum(f => f.Removed);
    public int FlagsChanged => Folders.Sum(f => f.FlagsChanged);
}
