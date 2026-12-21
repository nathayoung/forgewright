using System.Text.Json.Nodes;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using Windows.ApplicationModel;
using Windows.Storage;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Shipping;

namespace WinUIMail.Widgets;

/// <summary>
/// The "Coming up" widget: the next few calendar events and the packages still on the way. It reads Moth's own
/// calendar.db and packages.db, so it shows what Moth last synced and never signs in by itself.
/// </summary>
public sealed partial class MothWidgetProvider : IWidgetProvider
{
    /// <summary>Must match the widget Definition Id in Package.appxmanifest.</summary>
    public const string UpcomingDefinition = "Moth_Upcoming";

    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(5);

    public static MothWidgetProvider Instance { get; } = new();

    /// <summary>Raised when the board has removed the last Moth widget.</summary>
    public static event Action? NoWidgetsLeft;

    private readonly object _gate = new();
    // Widget id -> shown size, for the widgets that are on the board and visible right now.
    private readonly Dictionary<string, WidgetSize> _active = [];
    private readonly HashSet<string> _known = [];
    private readonly Timer _timer;
    private CalendarStore? _calendar;
    private PackageStore? _packages;

    private MothWidgetProvider()
    {
        _timer = new Timer(_ => _ = RefreshAllAsync(), null, RefreshEvery, RefreshEvery);
        // Widgets that were already on the board before this process started.
        try
        {
            foreach (var info in WidgetManager.GetDefault().GetWidgetInfos() ?? []) // null when there are none
            {
                lock (_gate) _known.Add(info.WidgetContext.Id);
                if (info.WidgetContext.IsActive) Activate(info.WidgetContext);
            }
        }
        catch (Exception ex)
        {
            Services.CrashReporter.Report(ex, "Reading the widgets on the board");
        }
    }

    public void CreateWidget(WidgetContext widgetContext)
    {
        lock (_gate) _known.Add(widgetContext.Id);
        Activate(widgetContext);
    }

    public void DeleteWidget(string widgetId, string customState)
    {
        bool none;
        lock (_gate)
        {
            _known.Remove(widgetId);
            _active.Remove(widgetId);
            none = _known.Count == 0;
        }
        if (none) NoWidgetsLeft?.Invoke();
    }

    public void OnActionInvoked(WidgetActionInvokedArgs actionInvokedArgs)
    {
        if (actionInvokedArgs.Verb == "open") _ = OpenMothAsync();
        else if (actionInvokedArgs.Verb == "refresh") _ = RefreshAsync(actionInvokedArgs.WidgetContext.Id);
    }

    public void OnWidgetContextChanged(WidgetContextChangedArgs contextChangedArgs) =>
        Activate(contextChangedArgs.WidgetContext);

    public void Activate(WidgetContext widgetContext)
    {
        lock (_gate) _active[widgetContext.Id] = widgetContext.Size;
        _ = RefreshAsync(widgetContext.Id);
    }

    public void Deactivate(string widgetId)
    {
        lock (_gate) _active.Remove(widgetId);
    }

    /// <summary>Redraws every visible Moth widget, such as after a sync.</summary>
    public Task RefreshAllAsync()
    {
        string[] ids;
        lock (_gate) ids = [.. _active.Keys];
        return Task.WhenAll(ids.Select(RefreshAsync));
    }

    private async Task RefreshAsync(string widgetId)
    {
        WidgetSize size;
        lock (_gate)
        {
            if (!_active.TryGetValue(widgetId, out size)) return;
        }
        try
        {
            var data = await BuildDataAsync(size == WidgetSize.Large ? 6 : 3).ConfigureAwait(false);
            var update = new WidgetUpdateRequestOptions(widgetId)
            {
                Template = Template,
                Data = data.ToJsonString(),
            };
            WidgetManager.GetDefault().UpdateWidget(update);
        }
        catch (Exception ex)
        {
            Services.CrashReporter.Report(ex, "Updating the widget");
        }
    }

    private async Task<JsonObject> BuildDataAsync(int perSection)
    {
        var folder = ApplicationData.Current.LocalFolder.Path;
        if (_calendar is null)
        {
            var store = new CalendarStore(Path.Combine(folder, "calendar.db"));
            await store.InitializeAsync().ConfigureAwait(false);
            _calendar = store;
        }
        if (_packages is null)
        {
            var store = new PackageStore(Path.Combine(folder, "packages.db"));
            await store.InitializeAsync().ConfigureAwait(false);
            _packages = store;
        }

        var now = DateTimeOffset.Now;
        var events = new JsonArray();
        var upcoming = await _calendar.GetEventsAsync(now.ToUniversalTime(), now.AddDays(7).ToUniversalTime())
            .ConfigureAwait(false);
        var today = DateOnly.FromDateTime(now.DateTime);
        foreach (var e in upcoming
                     .Where(e => !e.IsAllDay ? e.EndUtc > now : e.LastDate >= today)
                     .OrderBy(e => e.IsAllDay ? e.StartDate.ToDateTime(TimeOnly.MinValue) : e.StartUtc.ToLocalTime().DateTime)
                     .Take(perSection))
        {
            events.Add(new JsonObject { ["title"] = e.Title.Length == 0 ? "(No title)" : e.Title, ["when"] = When(e, now) });
        }

        var packages = new JsonArray();
        foreach (var p in (await _packages.GetPackagesAsync().ConfigureAwait(false))
                     .Where(p => p.IsActive(now, ViewModels.PackagesViewModel.StaleAfter))
                     .OrderByDescending(p => p.UpdatedAt)
                     .Take(perSection))
        {
            packages.Add(new JsonObject { ["title"] = p.Title, ["status"] = ShippingEmails.Describe(p.Status) });
        }

        return new JsonObject
        {
            ["events"] = events,
            ["packages"] = packages,
            ["noEvents"] = events.Count == 0,
            ["noPackages"] = packages.Count == 0,
        };
    }

    private static string When(CalendarEvent e, DateTimeOffset now)
    {
        var start = e.IsAllDay ? e.StartDate.ToDateTime(TimeOnly.MinValue) : e.StartUtc.ToLocalTime().DateTime;
        var day = DateOnly.FromDateTime(start);
        var today = DateOnly.FromDateTime(now.DateTime);
        var dayText = day <= today ? "Today" : day == today.AddDays(1) ? "Tomorrow" : start.ToString("dddd");
        if (e.IsAllDay) return $"{dayText}, all day";
        if (e.StartUtc <= now) return $"Now, until {e.EndUtc.ToLocalTime():t}";
        return $"{dayText}, {start:t}";
    }

    private static async Task OpenMothAsync()
    {
        try
        {
            var entries = await Package.Current.GetAppListEntriesAsync();
            if (entries.Count > 0) await entries[0].LaunchAsync();
        }
        catch (Exception ex)
        {
            Services.CrashReporter.Report(ex, "Opening Moth from the widget");
        }
    }

    // Adaptive Card template; ${...} values come from BuildDataAsync.
    private const string Template = """
        {
          "type": "AdaptiveCard",
          "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
          "version": "1.5",
          "body": [
            { "type": "TextBlock", "text": "Coming up", "weight": "Bolder", "size": "Medium" },
            { "type": "TextBlock", "text": "Nothing in the next 7 days", "isSubtle": true, "$when": "${noEvents}", "wrap": true },
            {
              "type": "Container",
              "$data": "${events}",
              "spacing": "Small",
              "items": [
                { "type": "TextBlock", "text": "${title}", "weight": "Bolder", "maxLines": 1 },
                { "type": "TextBlock", "text": "${when}", "isSubtle": true, "spacing": "None", "maxLines": 1 }
              ]
            },
            { "type": "TextBlock", "text": "On the way", "weight": "Bolder", "size": "Medium", "separator": true, "spacing": "Medium" },
            { "type": "TextBlock", "text": "No packages on the way", "isSubtle": true, "$when": "${noPackages}", "wrap": true },
            {
              "type": "Container",
              "$data": "${packages}",
              "spacing": "Small",
              "items": [
                { "type": "TextBlock", "text": "${title}", "weight": "Bolder", "maxLines": 1 },
                { "type": "TextBlock", "text": "${status}", "isSubtle": true, "spacing": "None", "maxLines": 1 }
              ]
            }
          ],
          "actions": [
            { "type": "Action.Execute", "title": "Open Moth", "verb": "open" },
            { "type": "Action.Execute", "title": "Refresh", "verb": "refresh" }
          ]
        }
        """;
}
