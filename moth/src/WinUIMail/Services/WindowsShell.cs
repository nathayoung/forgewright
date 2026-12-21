using Windows.ApplicationModel;
using Windows.UI.Notifications;
using Windows.UI.StartScreen;

namespace WinUIMail.Services;

/// <summary>
/// Moth's place in the Windows shell: the unread count on its taskbar icon, the taskbar right-click menu (jump list)
/// and starting with Windows.
/// </summary>
public static class WindowsShell
{
    /// <summary>Jump list arguments: Moth started (or brought to the front) from the taskbar menu.</summary>
    public const string NewMailArgument = "--new-mail";
    public const string CalendarArgument = "--calendar";
    public const string PackagesArgument = "--packages";
    public const string PeopleArgument = "--people";
    public const string TasksArgument = "--tasks";

    /// <summary>The startup task in Package.appxmanifest.</summary>
    private const string StartupTaskId = "MothStartup";


    private static int _lastBadge = -1;

    /// <summary>Shows <paramref name="unread"/> on the taskbar icon; 0 clears it.</summary>
    public static void SetUnreadBadge(int unread)
    {
        if (unread == _lastBadge) return;
        _lastBadge = unread;
        try
        {
            var updater = BadgeUpdateManager.CreateBadgeUpdaterForApplication();
            if (unread <= 0)
            {
                updater.Clear();
                return;
            }

            var xml = BadgeUpdateManager.GetTemplateContent(BadgeTemplateType.BadgeNumber);
            // Windows shows "99+" for bigger numbers.
            ((Windows.Data.Xml.Dom.XmlElement)xml.SelectSingleNode("/badge")).SetAttribute("value", Math.Min(unread, 99).ToString(System.Globalization.CultureInfo.InvariantCulture));
            updater.Update(new BadgeNotification(xml));
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Taskbar badge");
        }
    }

    // Two changes at once make Windows refuse one of them, and opening Settings asks for the same menu again.
    private static readonly SemaphoreSlim JumpListGate = new(1, 1);
    private static (bool Packages, bool People, bool Tasks)? _jumpListShown;

    /// <summary>Puts New mail, Calendar, People, Tasks and Packages in the taskbar icon's right-click menu.</summary>
    public static async Task SetUpJumpListAsync(bool packages, bool people = false, bool tasks = false)
    {
        await JumpListGate.WaitAsync();
        try
        {
            if (_jumpListShown == (packages, people, tasks) || !JumpList.IsSupported()) return;
            var list = await JumpList.LoadCurrentAsync();
            list.SystemGroupKind = JumpListSystemGroupKind.None;
            list.Items.Clear();
            list.Items.Add(Item(NewMailArgument, "New mail", "Write a new email"));
            list.Items.Add(Item(CalendarArgument, "Calendar", "Open your calendar"));
            if (people) list.Items.Add(Item(PeopleArgument, "People", "Open your contacts"));
            if (tasks) list.Items.Add(Item(TasksArgument, "Tasks", "Open your to-do lists"));
            if (packages) list.Items.Add(Item(PackagesArgument, "Packages", "See your deliveries"));
            await list.SaveAsync();
            _jumpListShown = (packages, people, tasks);
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Taskbar menu");
        }
        finally
        {
            JumpListGate.Release();
        }

        static JumpListItem Item(string argument, string name, string description)
        {
            var item = JumpListItem.CreateWithArguments(argument, name);
            item.Description = description;
            item.Logo = new Uri("ms-appx:///Assets/Square44x44Logo.targetsize-24_altform-unplated.png");
            return item;
        }
    }

    /// <summary>Whether Moth starts (in the background) when you sign in to Windows.</summary>
    public static async Task<StartupState> GetStartWithWindowsAsync()
    {
        try
        {
            var task = await StartupTask.GetAsync(StartupTaskId);
            return task.State switch
            {
                StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy => StartupState.On,
                StartupTaskState.DisabledByUser => StartupState.TurnedOffInWindows,
                StartupTaskState.DisabledByPolicy => StartupState.Blocked,
                _ => StartupState.Off,
            };
        }
        catch (Exception)
        {
            return StartupState.Blocked;
        }
    }

    /// <summary>Turns starting with Windows on or off. Returns the state after the change.</summary>
    public static async Task<StartupState> SetStartWithWindowsAsync(bool on)
    {
        try
        {
            var task = await StartupTask.GetAsync(StartupTaskId);
            if (on) await task.RequestEnableAsync();
            else task.Disable();
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Start with Windows");
        }

        return await GetStartWithWindowsAsync();
    }
}

public enum StartupState
{
    Off,
    On,
    /// <summary>Turned off in Windows Settings > Apps > Startup; only that switch can turn it back on.</summary>
    TurnedOffInWindows,
    /// <summary>An administrator's policy decides.</summary>
    Blocked,
}
