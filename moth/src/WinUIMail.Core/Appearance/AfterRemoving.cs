namespace WinUIMail.Core.Appearance;

/// <summary>What opens after the open message is deleted, archived or moved (Settings > Reading).</summary>
public enum AfterRemoving
{
    /// <summary>The message below it, usually the older one. The default.</summary>
    Next = 0,

    /// <summary>The message above it, usually the newer one.</summary>
    Previous = 1,

    /// <summary>None: back to the list.</summary>
    Nothing = 2,
}

public static class AfterRemovingChoices
{
    /// <summary>The row to open once the row at <paramref name="removed"/> is gone and <paramref name="left"/> rows remain; -1 for none.</summary>
    public static int IndexToOpen(this AfterRemoving choice, int removed, int left) =>
        left == 0 || choice == AfterRemoving.Nothing ? -1
        : choice == AfterRemoving.Previous ? Math.Max(0, removed - 1)
        : Math.Min(removed, left - 1);
}
