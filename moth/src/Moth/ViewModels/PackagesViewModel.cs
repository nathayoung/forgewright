using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Moth.Core.Shipping;
using Moth.Models;
using Moth.Services;

namespace Moth.ViewModels;

/// <summary>
/// The Packages page: packages found in shipping emails, pasted or typed in, split into "On the way" and
/// "Delivered and older". After each mail check the new shipping emails are read (when turned on in
/// Settings), and a notification says when a package is out for delivery, delivered, or has a problem.
/// Status comes from the emails only; Moth doesn't contact the carriers. "Track on ..." opens their page.
/// </summary>
public sealed partial class PackagesViewModel : ObservableObject
{
    /// <summary>Only news this fresh gets a notification, so the first look through older mail stays quiet.</summary>
    private static readonly TimeSpan NotifyWithin = TimeSpan.FromHours(24);

    private readonly PackageTracker _tracker;
    private readonly AppSettings _settings;

    public PackagesViewModel(PackageTracker tracker, AppSettings settings)
    {
        _tracker = tracker;
        _settings = settings;
        IsEnabled = settings.PackageTracking;
        settings.PackageTrackingChanged += (_, _) =>
        {
            IsEnabled = settings.PackageTracking;
            if (IsEnabled && settings.PackageAutoFind) _ = ScanAsync(userAsked: false);
        };
    }

    /// <summary>A package with no news for this long moves to "Delivered and older" (Settings > Packages).</summary>
    private TimeSpan StaleAfter => TimeSpan.FromDays(_settings.PackageStaleDays);

    public ObservableCollection<PackageItem> Active { get; } = [];

    public ObservableCollection<PackageItem> Older { get; } = [];

    /// <summary>Package tracking is turned on in Settings.</summary>
    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotScanning))]
    public partial bool IsScanning { get; set; }

    public bool IsNotScanning => !IsScanning;

    /// <summary>How many packages are on the way (the badge on the Packages button).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveCount))]
    public partial int ActiveCount { get; set; }

    public bool HasActiveCount => ActiveCount > 0;

    /// <summary>"Last looked through your mail at 3:12 PM", or a problem.</summary>
    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    public bool HasActive => Active.Count > 0;

    public bool HasOlder => Older.Count > 0;

    public bool IsEmpty => Active.Count == 0 && Older.Count == 0;

    /// <summary>Re-reads the list from packages.db.</summary>
    public async Task LoadAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var all = await _tracker.Store.GetPackagesAsync();
        Active.Clear();
        Older.Clear();
        foreach (var p in all)
        {
            (p.IsActive(now, StaleAfter) ? Active : Older).Add(new PackageItem(p));
        }

        ActiveCount = Active.Count;
        OnPropertyChanged(nameof(HasActive));
        OnPropertyChanged(nameof(HasOlder));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>
    /// Reads new shipping emails. After a mail check (<paramref name="userAsked"/> false) this runs only
    /// if tracking and "find packages automatically" are on; the "Look through mail" button always runs it.
    /// </summary>
    public async Task ScanAsync(bool userAsked)
    {
        if (!_settings.PackageTracking || (!userAsked && !_settings.PackageAutoFind) || IsScanning) return;
        IsScanning = true;
        try
        {
            var before = (await _tracker.Store.GetPackagesAsync(includeHidden: true)).ToDictionary(p => p.Id, p => p.Status);
            var result = await _tracker.ScanAsync();
            await LoadAsync();
            StatusText = result.Failures == 0
                ? $"Last looked through your mail at {DateTime.Now:t}"
                : $"Looked through your mail at {DateTime.Now:t}. {result.Failures} email(s) couldn't be downloaded; they'll be tried next time.";
            if (result.PackagesChanged > 0) NotifyChanges(before);
        }
        catch (Exception ex)
        {
            StatusText = $"Couldn't look through your mail: {ex.Message}";
            CrashReporter.Report(ex, "Finding packages");
        }
        finally
        {
            IsScanning = false;
        }
    }

    private void NotifyChanges(Dictionary<long, PackageStatus> before)
    {
        if (!_settings.PackageNotifications || _settings.IsQuietNow) return;
        var now = DateTimeOffset.UtcNow;
        foreach (var item in Active.Concat(Older))
        {
            var p = item.Package;
            var changed = !before.TryGetValue(p.Id, out var old) || old != p.Status;
            if (changed && now - p.UpdatedAt < NotifyWithin &&
                p.Status is PackageStatus.OutForDelivery or PackageStatus.Delivered or PackageStatus.Problem)
            {
                PackageNotifier.Show(item);
            }
        }
    }

    /// <summary>
    /// Adds the packages in what the person typed or pasted. Returns a problem to show, or null when they were added.
    /// </summary>
    public async Task<string?> AddAsync(PastedPackages pasted, string? name)
    {
        if (pasted.Numbers.Count == 0)
        {
            return "No tracking number found. Paste the whole shipping email, or just the number: 8 to 40 letters and digits, or an Amazon order number such as 114-1234567-1234567.";
        }

        foreach (var number in pasted.Numbers)
            await _tracker.Store.AddManualAsync(number, name, DateTimeOffset.UtcNow, pasted.Status);
        await LoadAsync();
        return null;
    }

    public async Task RenameAsync(PackageItem item, string? name)
    {
        await _tracker.Store.RenameAsync(item.Id, name);
        await LoadAsync();
    }

    public async Task ToggleDeliveredAsync(PackageItem item)
    {
        await _tracker.Store.SetStatusAsync(item.Id, item.Package.IsDelivered ? PackageStatus.InTransit : PackageStatus.Delivered);
        await LoadAsync();
    }

    public async Task RemoveAsync(PackageItem item)
    {
        await _tracker.Store.HideAsync(item.Id);
        await LoadAsync();
    }
}
