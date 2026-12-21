using System.Text.Json.Nodes;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using Windows.ApplicationModel;
using Windows.Storage;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Shipping;
using WinUIMail.Core.Widgets;
using PackageStatus = WinUIMail.Core.Shipping.PackageStatus;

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
            var data = await BuildDataAsync(size == WidgetSize.Large).ConfigureAwait(false);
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

    private async Task<JsonObject> BuildDataAsync(bool large)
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
        var settings = new Services.AppSettings();
        var colors = CalendarColors.Assign(await _calendar.GetCalendarsAsync().ConfigureAwait(false),
            settings.GetAccountColor, settings.MatchCalendarColors);
        var events = await _calendar.GetEventsAsync(now.ToUniversalTime(), now.AddDays(7).ToUniversalTime()).ConfigureAwait(false);
        var packages = await _packages.GetPackagesAsync().ConfigureAwait(false);
        var staleAfter = TimeSpan.FromDays(settings.PackageStaleDays);
        var card = ComingUp.Build(events, colors, packages.Where(p => p.IsActive(now, staleAfter)), now, TimeZoneInfo.Local, large);

        var first = card.First;
        return new JsonObject
        {
            ["isEmpty"] = card.IsEmpty,
            ["moth"] = card.IsEmpty ? MothPicture() : "",
            ["hasFirst"] = first is not null,
            ["first"] = new JsonObject
            {
                ["label"] = first?.Label ?? "",
                ["title"] = first?.Title ?? "",
                ["detail"] = first?.Detail ?? "",
                ["tint"] = first is null ? "" : ComingUpArt.Tint(first.Color),
                ["bar"] = first is null ? "" : ComingUpArt.Bar(first.Color, 54),
                ["hasProgress"] = first?.Progress is not null,
                ["progress"] = first?.Progress is { } done ? ComingUpArt.Progress(first.Color, done) : "",
            },
            ["days"] = new JsonArray([.. card.Days.Select(d => new JsonObject
            {
                ["label"] = d.Label,
                ["events"] = new JsonArray([.. d.Events.Select(e => new JsonObject
                {
                    ["time"] = e.Time, ["title"] = e.Title, ["bar"] = ComingUpArt.Bar(e.Color, 18),
                })]),
            })]),
            ["hasMoreEvents"] = card.MoreEvents > 0,
            ["moreEvents"] = $"and {card.MoreEvents} more",
            ["packages"] = new JsonArray([.. card.Packages.Select(p => new JsonObject
            {
                ["title"] = p.Title,
                ["status"] = p.StatusText,
                ["tone"] = p.Status switch
                {
                    PackageStatus.OutForDelivery => "Good",
                    PackageStatus.Problem => "Attention",
                    _ => "Default",
                },
                ["track"] = ComingUpArt.Track(p.Status, p.Steps),
                ["steps"] = $"{p.Steps} of 4 steps done",
            })]),
            ["hasMorePackages"] = card.MorePackages > 0,
            ["morePackages"] = card.MorePackages == 1 ? "and 1 more package" : $"and {card.MorePackages} more packages",
        };
    }

    private static string MothPicture()
    {
        try
        {
            return TinyPng.DataUri(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets",
                "Square44x44Logo.targetsize-96_altform-unplated.png")));
        }
        catch (IOException)
        {
            return ""; // the text still says it
        }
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

    // Adaptive Card template; ${...} values come from BuildDataAsync. Clicking anywhere opens Moth. ComingUp works out
    // how many rows fit from the heights used here: change them together.
    private const string Template = """
        {
          "type": "AdaptiveCard",
          "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
          "version": "1.5",
          "body": [
            {
              "type": "Container",
              "selectAction": { "type": "Action.Execute", "title": "Open Moth", "verb": "open" },
              "items": [
                {
                  "type": "Container",
                  "$when": "${isEmpty}",
                  "spacing": "Large",
                  "items": [
                    { "type": "Image", "url": "${moth}", "width": "56px", "horizontalAlignment": "Center", "altText": "" },
                    { "type": "TextBlock", "text": "Nothing coming up", "weight": "Bolder", "horizontalAlignment": "Center" },
                    { "type": "TextBlock", "text": "No events this week and no packages on the way", "isSubtle": true, "size": "Small", "spacing": "None", "wrap": true, "horizontalAlignment": "Center" }
                  ]
                },
                {
                  "type": "Container",
                  "$when": "${hasFirst}",
                  "style": "emphasis",
                  "backgroundImage": { "url": "${first.tint}", "fillMode": "Cover" },
                  "items": [
                    {
                      "type": "ColumnSet",
                      "columns": [
                        { "type": "Column", "width": "auto", "items": [ { "type": "Image", "url": "${first.bar}", "width": "4px", "height": "54px", "altText": "" } ] },
                        {
                          "type": "Column",
                          "width": "stretch",
                          "items": [
                            { "type": "TextBlock", "text": "${first.label}", "size": "Small", "weight": "Bolder", "isSubtle": true },
                            { "type": "TextBlock", "text": "${first.title}", "weight": "Bolder", "spacing": "None", "maxLines": 1 },
                            { "type": "TextBlock", "text": "${first.detail}", "size": "Small", "spacing": "None", "maxLines": 1 }
                          ]
                        }
                      ]
                    },
                    { "type": "Image", "$when": "${first.hasProgress}", "url": "${first.progress}", "size": "Stretch", "spacing": "Small", "altText": "" }
                  ]
                },
                {
                  "type": "Container",
                  "$data": "${days}",
                  "spacing": "Small",
                  "items": [
                    { "type": "TextBlock", "text": "${label}", "size": "Small", "weight": "Bolder", "isSubtle": true },
                    {
                      "type": "ColumnSet",
                      "$data": "${events}",
                      "spacing": "Small",
                      "columns": [
                        { "type": "Column", "width": "auto", "verticalContentAlignment": "Center", "items": [ { "type": "Image", "url": "${bar}", "width": "4px", "height": "18px", "altText": "" } ] },
                        { "type": "Column", "width": "66px", "spacing": "Small", "items": [ { "type": "TextBlock", "text": "${time}", "isSubtle": true, "maxLines": 1 } ] },
                        { "type": "Column", "width": "stretch", "spacing": "Small", "items": [ { "type": "TextBlock", "text": "${title}", "maxLines": 1 } ] }
                      ]
                    }
                  ]
                },
                { "type": "TextBlock", "$when": "${hasMoreEvents}", "text": "${moreEvents}", "size": "Small", "isSubtle": true, "spacing": "Small" },
                {
                  "type": "Container",
                  "$data": "${packages}",
                  "spacing": "Small",
                  "items": [
                    {
                      "type": "ColumnSet",
                      "columns": [
                        { "type": "Column", "width": "stretch", "items": [ { "type": "TextBlock", "text": "📦 ${title}", "maxLines": 1 } ] },
                        { "type": "Column", "width": "auto", "items": [ { "type": "TextBlock", "text": "${status}", "color": "${tone}", "size": "Small", "maxLines": 1 } ] }
                      ]
                    },
                    { "type": "Image", "url": "${track}", "size": "Stretch", "spacing": "Small", "altText": "${steps}" }
                  ]
                },
                { "type": "TextBlock", "$when": "${hasMorePackages}", "text": "${morePackages}", "size": "Small", "isSubtle": true, "spacing": "Small" }
              ]
            }
          ]
        }
        """;
}
