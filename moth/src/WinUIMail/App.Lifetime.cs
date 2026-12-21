using Microsoft.Extensions.DependencyInjection;
using Microsoft.Windows.AppLifecycle;
using WinUIMail.Services;
using WinUIMail.ViewModels;

namespace WinUIMail;

/// <summary>
/// How Moth starts, runs in the background and stops: the window can close while Moth keeps running (icon by the
/// clock), Windows can start it at sign-in without a window, and a second start (Start menu, taskbar menu, Share,
/// a notification) is handed to the running Moth.
/// </summary>
public partial class App
{
    private static TrayIcon? _tray;

    /// <summary>A start that arrived before the main window existed.</summary>
    private static readonly List<AppActivationArguments> PendingActivations = [];

    /// <summary>True once Quit was chosen: closing the window then really ends Moth.</summary>
    public static bool IsQuitting { get; private set; }

    /// <summary>How this start should look: no window when Windows started Moth at sign-in or for a notification button.</summary>
    private static bool StartsHidden(AppActivationArguments activation, AppSettings settings)
    {
        if (!settings.RunInBackground) return false;
        if (activation.Kind == ExtendedActivationKind.StartupTask) return true;
        if (activation.Kind == ExtendedActivationKind.AppNotification &&
            activation.Data is Microsoft.Windows.AppNotifications.AppNotificationActivatedEventArgs n &&
            n.Arguments.ContainsKey(MailNotifier.ActionArgument)) return true;
        return false;
    }

    /// <summary>Another start, handed over by a second Moth process (arrives on a background thread).</summary>
    public static void OnActivatedAgain(AppActivationArguments activation)
    {
        if (MainWindow is not { } window)
        {
            lock (PendingActivations) PendingActivations.Add(activation);
            return;
        }

        window.DispatcherQueue.TryEnqueue(() => HandleActivation(activation, firstStart: false));
    }

    /// <summary>Does what a start asked for: open the window, a new email, the calendar, a share or a notification's message.</summary>
    private static async void HandleActivation(AppActivationArguments activation, bool firstStart)
    {
        if (MainWindow is not { } window) return;
        if (!await AreStoresReadyAsync())
        {
            ShowMainWindow();
            return;
        }

        try
        {
            switch (activation.Kind)
            {
                case ExtendedActivationKind.Launch:
                    var arguments = (activation.Data as Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs)?.Arguments ?? "";
                    ShowMainWindow();
                    await window.HandleLaunchArgumentsAsync(arguments);
                    break;

                case ExtendedActivationKind.ShareTarget:
                    ShowMainWindow();
                    await window.OpenSharesAsync();
                    break;

                case ExtendedActivationKind.AppNotification:
                    if (activation.Data is Microsoft.Windows.AppNotifications.AppNotificationActivatedEventArgs n)
                        await HandleNotificationAsync(n.Arguments, n.UserInput.TryGetValue(MailNotifier.ReplyInput, out var reply) ? reply : null);
                    break;

                case ExtendedActivationKind.StartupTask when firstStart:
                    break; // started at sign-in: stay in the background

                default:
                    ShowMainWindow();
                    break;
            }
        }
        catch (Exception ex)
        {
            window.ShowError(CrashReporter.Report(ex, "Opening Moth"));
        }
    }

    /// <summary>A click on a notification or one of its buttons, on the UI thread.</summary>
    public static async Task HandleNotificationAsync(IDictionary<string, string> arguments, string? typed = null)
    {
        if (MainWindow is not { } window || !await AreStoresReadyAsync()) return;
        if (arguments.TryGetValue(MailNotifier.MessageArgument, out var idText) && long.TryParse(idText, out var messageId))
        {
            var shell = Services.GetRequiredService<ShellViewModel>();
            if (arguments.TryGetValue(MailNotifier.ActionArgument, out var action))
            {
                if (action != Core.Appearance.NotificationButtons.Reply)
                {
                    await shell.ActOnMessageAsync(messageId, action);
                    return;
                }

                if (!string.IsNullOrWhiteSpace(typed))
                {
                    await NotificationReply.SendAsync(messageId, typed.Trim());
                    return;
                }
                // Send with nothing typed: open the message instead.
            }

            ShowMainWindow();
            await window.OpenMessageAsync(messageId);
            return;
        }

        if (arguments.TryGetValue(ReminderNotifier.ActionArgument, out var reminderAction))
        {
            Services.GetRequiredService<ReminderNotifier>().Act(reminderAction, arguments);
            return;
        }

        if (arguments.ContainsKey(PackageNotifier.Argument))
        {
            ShowMainWindow();
            window.ShowPackages();
            return;
        }

        if (arguments.TryGetValue("calendarDay", out var text) &&
            DateOnly.TryParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var day))
        {
            ShowMainWindow();
            window.ShowCalendar(day);
            return;
        }

        ShowMainWindow();
    }

    /// <summary>Brings the main window back (from the background too) and to the front.</summary>
    public static void ShowMainWindow()
    {
        if (MainWindow is not { } window) return;
        window.EnsureLoaded();
        window.AppWindow.Show();
        if (window.AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } p)
            p.Restore();
        window.Activate();
        ForegroundWindow.Bring(WinRT.Interop.WindowNative.GetWindowHandle(window));
    }

    /// <summary>Ends Moth for real (tray menu > Quit): mail waiting a few seconds for Undo still goes first.</summary>
    public static void Quit()
    {
        IsQuitting = true;
        _tray?.Dispose();
        _tray = null;
        if (MainWindow is { } window) window.Close();
        else Current.Exit();
    }

    /// <summary>The icon by the clock, shown while Moth may run in the background.</summary>
    private static void SetUpTrayIcon(AppSettings settings)
    {
        if (!settings.RunInBackground || _tray is not null) return;
        try
        {
            var png = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Assets", "Square44x44Logo.targetsize-24_altform-unplated.png"));
            _tray = new TrayIcon(png, ShowMainWindow, () =>
            [
                new TrayIcon.MenuItem("Open Moth", ShowMainWindow),
                new TrayIcon.MenuItem("New mail", () =>
                {
                    ShowMainWindow();
                    _ = MainWindow?.HandleLaunchArgumentsAsync(WindowsShell.NewMailArgument);
                }),
                new TrayIcon.MenuItem("Calendar", () =>
                {
                    ShowMainWindow();
                    MainWindow?.ShowCalendar(null);
                }),
                new TrayIcon.MenuItem("Check for new mail", () =>
                {
                    var shell = Services.GetRequiredService<ShellViewModel>();
                    if (shell.SyncAllCommand.CanExecute(null)) shell.SyncAllCommand.Execute(null);
                }),
                new TrayIcon.MenuItem(null, null),
                new TrayIcon.MenuItem("Quit Moth", Quit),
            ]);
            _tray.Show();
        }
        catch (Exception ex)
        {
            CrashReporter.Report(ex, "Tray icon");
        }
    }

    /// <summary>Settings > Keep running in the background changed.</summary>
    public static void RunInBackgroundChanged(bool on)
    {
        if (on) SetUpTrayIcon(Services.GetRequiredService<AppSettings>());
        else
        {
            _tray?.Dispose();
            _tray = null;
        }
    }

    /// <summary>Unread mail in the inboxes changed: the taskbar badge and the tray icon's tooltip follow.</summary>
    private static void OnInboxUnreadChanged(int unread, AppSettings settings)
    {
        WindowsShell.SetUnreadBadge(settings.TaskbarBadge ? unread : 0);
        if (_tray is not null) _tray.Tooltip = unread == 0 ? "Moth" : unread == 1 ? "Moth: 1 unread message" : $"Moth: {unread} unread messages";
    }

    private static void RunPendingActivations()
    {
        List<AppActivationArguments> pending;
        lock (PendingActivations)
        {
            pending = [.. PendingActivations];
            PendingActivations.Clear();
        }

        foreach (var activation in pending) HandleActivation(activation, firstStart: false);
    }
}

/// <summary>Bringing a window to the front, which Windows only allows right after the person did something in Moth.</summary>
internal static partial class ForegroundWindow
{
    public static void Bring(IntPtr hwnd)
    {
        if (IsIconic(hwnd)) ShowWindow(hwnd, 9 /* SW_RESTORE */);
        SetForegroundWindow(hwnd);
    }

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool IsIconic(IntPtr hwnd);

    [System.Runtime.InteropServices.LibraryImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static partial bool ShowWindow(IntPtr hwnd, int command);
}
