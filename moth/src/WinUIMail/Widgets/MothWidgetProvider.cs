using System.Text.Json.Nodes;
using Microsoft.Windows.Widgets;
using Microsoft.Windows.Widgets.Providers;
using Windows.ApplicationModel;
using Windows.Storage;
using WinUIMail.Core.Calendar;
using WinUIMail.Core.Shipping;
using WinUIMail.Core.Storage;
using WinUIMail.Core.Widgets;
using PackageStatus = WinUIMail.Core.Shipping.PackageStatus;

namespace WinUIMail.Widgets;

/// <summary>
/// The "Coming up" widget: the next few calendar events, the packages still on the way and unread mail, as picked with
/// the widget's ... > Customize. It reads Moth's own calendar.db, packages.db and mail.db, so it shows what Moth last synced and never signs in by itself.
/// </summary>
public sealed partial class MothWidgetProvider : IWidgetProvider, IWidgetProvider2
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
    private MailStore? _mail;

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
        var verb = actionInvokedArgs.Verb;
        if (verb == "open")
        {
            _ = OpenMothAsync();
            return;
        }

        var choices = WidgetChoices.Load(actionInvokedArgs.CustomState);
        if (verb == "done") choices = choices with { IsChoosing = false };
        else if (verb.StartsWith("toggle-", StringComparison.Ordinal)) choices = choices.Toggle(verb["toggle-".Length..]);
        else return;
        _ = RefreshAsync(actionInvokedArgs.WidgetContext.Id, actionInvokedArgs.WidgetContext.Size, choices);
    }

    /// <summary>... > Customize: the widget shows its choices until Done.</summary>
    public void OnCustomizationRequested(WidgetCustomizationRequestedArgs customizationRequestedArgs)
    {
        var context = customizationRequestedArgs.WidgetContext;
        _ = RefreshAsync(context.Id, context.Size, WidgetChoices.Load(customizationRequestedArgs.CustomState) with { IsChoosing = true });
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
        try
        {
            // Asked anew: the board tells only one process about its widgets, and Moth itself refreshes them too.
            foreach (var info in WidgetManager.GetDefault().GetWidgetInfos() ?? [])
            {
                lock (_gate)
                {
                    if (info.WidgetContext.IsActive) _active[info.WidgetContext.Id] = info.WidgetContext.Size;
                    else _active.Remove(info.WidgetContext.Id);
                }
            }
        }
        catch (Exception ex)
        {
            Services.CrashReporter.Report(ex, "Reading the widgets on the board");
        }

        string[] ids;
        lock (_gate) ids = [.. _active.Keys];
        return Task.WhenAll(ids.Select(RefreshAsync));
    }

    private Task RefreshAsync(string widgetId)
    {
        WidgetSize size;
        lock (_gate)
        {
            if (!_active.TryGetValue(widgetId, out size)) return Task.CompletedTask;
        }
        return RefreshAsync(widgetId, size, null);
    }

    /// <summary>Redraws one widget; <paramref name="changed"/> is what the person just picked, or null for no change.</summary>
    private async Task RefreshAsync(string widgetId, WidgetSize size, WidgetChoices? changed)
    {
        try
        {
            var choices = changed ?? WidgetChoices.Load(WidgetManager.GetDefault().GetWidgetInfo(widgetId)?.CustomState);
            var data = choices.IsChoosing ? ChoicesData(choices) : await BuildDataAsync(size == WidgetSize.Large, choices).ConfigureAwait(false);
            var update = new WidgetUpdateRequestOptions(widgetId)
            {
                Template = choices.IsChoosing ? ChoicesTemplate : Template,
                Data = data.ToJsonString(),
            };
            if (changed is not null) update.CustomState = choices.Save();
            WidgetManager.GetDefault().UpdateWidget(update);
        }
        catch (Exception ex)
        {
            Services.CrashReporter.Report(ex, "Updating the widget");
        }
    }

    private static JsonObject ChoicesData(WidgetChoices choices)
    {
        JsonObject Row(string id, string title, string detail, bool on) => new()
        {
            ["verb"] = "toggle-" + id, ["title"] = title, ["detail"] = detail, ["mark"] = on ? "✅" : "⬜",
            ["action"] = on ? $"Hide {title}" : $"Show {title}",
        };
        return new JsonObject
        {
            ["sections"] = new JsonArray(
                Row("mail", "Unread mail", "Senders and subjects on your screen", choices.Mail),
                Row("calendar", "Calendar", "What's on now and next", choices.Calendar),
                Row("packages", "Packages", "What's on the way", choices.Packages)),
        };
    }

    private async Task<JsonObject> BuildDataAsync(bool large, WidgetChoices choices)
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
        IReadOnlyList<CalendarEvent> events = choices.Calendar
            ? await _calendar.GetEventsAsync(now.ToUniversalTime(), now.AddDays(7).ToUniversalTime()).ConfigureAwait(false)
            : [];
        IReadOnlyList<TrackedPackage> packages = choices.Packages ? await _packages.GetPackagesAsync().ConfigureAwait(false) : [];
        var unreadCount = 0;
        List<UnreadMessage> unread = [];
        if (choices.Mail)
        {
            if (_mail is null)
            {
                var store = new MailStore(Path.Combine(folder, "mail.db"));
                await store.InitializeAsync().ConfigureAwait(false);
                _mail = store;
            }
            var (count, newest) = await _mail.GetUnreadInboxAsync(now, 20).ConfigureAwait(false);
            unreadCount = count;
            unread = [.. newest.Select(m => new UnreadMessage(m.Message, settings.GetAccountColor(m.AccountId) ?? "#0078D4"))];
        }
        var staleAfter = TimeSpan.FromDays(settings.PackageStaleDays);
        var card = ComingUp.Build(events, colors, packages.Where(p => p.IsActive(now, staleAfter)), now, TimeZoneInfo.Local, large,
            unread: unread, unreadCount: unreadCount);
        var nothingPicked = choices is { Mail: false, Calendar: false, Packages: false };

        var first = card.First;
        return new JsonObject
        {
            ["isEmpty"] = card.IsEmpty,
            ["moth"] = card.IsEmpty ? MothPicture() : "",
            ["emptyTitle"] = nothingPicked ? "Nothing to show" : choices.Calendar || choices.Packages ? "Nothing coming up" : "No unread mail",
            ["emptyText"] = nothingPicked ? "Pick what you want here with ... > Customize" : "You're all caught up",
            ["hasMail"] = card.UnreadCount > 0,
            ["mailLabel"] = $"{card.UnreadCount} UNREAD",
            ["mail"] = new JsonArray([.. card.Mail.Select(m => new JsonObject
            {
                ["sender"] = m.Sender, ["subject"] = m.Subject, ["bar"] = ComingUpArt.Bar(m.Color, 18),
            })]),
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

    // Shown while customizing. Rows are tapped on and off; each tap is kept at once.
    private const string ChoicesTemplate = """
        {
          "type": "AdaptiveCard",
          "$schema": "http://adaptivecards.io/schemas/adaptive-card.json",
          "version": "1.5",
          "body": [
            { "type": "TextBlock", "text": "Show in this widget", "weight": "Bolder" },
            {
              "type": "Container",
              "$data": "${sections}",
              "spacing": "Small",
              "selectAction": { "type": "Action.Execute", "title": "${action}", "verb": "${verb}" },
              "items": [
                {
                  "type": "ColumnSet",
                  "columns": [
                    { "type": "Column", "width": "auto", "verticalContentAlignment": "Center", "items": [ { "type": "TextBlock", "text": "${mark}" } ] },
                    {
                      "type": "Column",
                      "width": "stretch",
                      "items": [
                        { "type": "TextBlock", "text": "${title}" },
                        { "type": "TextBlock", "text": "${detail}", "size": "Small", "isSubtle": true, "spacing": "None", "maxLines": 1 }
                      ]
                    }
                  ]
                }
              ]
            },
            { "type": "ActionSet", "actions": [ { "type": "Action.Execute", "title": "Done", "verb": "done" } ] }
          ]
        }
        """;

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
                    { "type": "TextBlock", "text": "${emptyTitle}", "weight": "Bolder", "horizontalAlignment": "Center" },
                    { "type": "TextBlock", "text": "${emptyText}", "isSubtle": true, "size": "Small", "spacing": "None", "wrap": true, "horizontalAlignment": "Center" }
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
                  "$when": "${hasMail}",
                  "spacing": "Small",
                  "items": [
                    { "type": "TextBlock", "text": "${mailLabel}", "size": "Small", "weight": "Bolder", "isSubtle": true },
                    {
                      "type": "ColumnSet",
                      "$data": "${mail}",
                      "spacing": "Small",
                      "columns": [
                        { "type": "Column", "width": "auto", "verticalContentAlignment": "Center", "items": [ { "type": "Image", "url": "${bar}", "width": "4px", "height": "18px", "altText": "" } ] },
                        { "type": "Column", "width": "96px", "spacing": "Small", "items": [ { "type": "TextBlock", "text": "${sender}", "maxLines": 1 } ] },
                        { "type": "Column", "width": "stretch", "spacing": "Small", "items": [ { "type": "TextBlock", "text": "${subject}", "isSubtle": true, "maxLines": 1 } ] }
                      ]
                    }
                  ]
                },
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
