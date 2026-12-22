namespace WinUIMail.Services;

// Settings > Packages.
public sealed partial class AppSettings
{
    private const string PackageTrackingKey = "PackageTracking";

    private const string PackageAutoFindKey = "PackageAutoFind";

    private const string PackageNotificationsKey = "PackageNotifications";

    /// <summary>Raised after <see cref="PackageTracking"/> or <see cref="PackageAutoFind"/> changes.</summary>
    public event EventHandler? PackageTrackingChanged;

    /// <summary>Whether package tracking is on: the Packages page and its button in the folder pane. On unless turned off.</summary>
    public bool PackageTracking
    {
        get => _values[PackageTrackingKey] is not bool b || b;
        set
        {
            if (value == PackageTracking) return;
            _values[PackageTrackingKey] = value;
            PackageTrackingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether new shipping emails are searched for tracking numbers after each mail check. On unless turned off.</summary>
    public bool PackageAutoFind
    {
        get => _values[PackageAutoFindKey] is not bool b || b;
        set
        {
            if (value == PackageAutoFind) return;
            _values[PackageAutoFindKey] = value;
            PackageTrackingChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Whether a Windows notification says when a package is out for delivery, delivered, or has a problem. On unless turned off.</summary>
    public bool PackageNotifications
    {
        get => _values[PackageNotificationsKey] is not bool b || b;
        set => _values[PackageNotificationsKey] = value;
    }

    public static IReadOnlyList<int> PackageStaleChoices { get; } = [7, 14, 21, 30, 60];

    /// <summary>Days without news before a package moves from "On the way" to the older list. 21 unless changed.</summary>
    public int PackageStaleDays
    {
        get => Choice("PackageStaleDays", PackageStaleChoices, 21);
        set { if (SetChoice("PackageStaleDays", PackageStaleChoices, 21, value)) PackageTrackingChanged?.Invoke(this, EventArgs.Empty); }
    }

    public static IReadOnlyList<int> PackageLookBackChoices { get; } = [7, 14, 30, 60, 90];

    /// <summary>How many days back the package finder reads shipping emails. 30 unless changed.</summary>
    public int PackageLookBackDays
    {
        get => Choice("PackageLookBackDays", PackageLookBackChoices, 30);
        set { if (SetChoice("PackageLookBackDays", PackageLookBackChoices, 30, value)) ApplyToCore(); }
    }
}
