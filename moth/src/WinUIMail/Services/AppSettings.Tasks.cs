using WinUIMail.Core.Todo;

namespace WinUIMail.Services;

// Settings > Tasks.
public sealed partial class AppSettings
{
    public static IReadOnlyList<int> TaskSyncChoices { get; } = [0, 15, 30, 60, 180, 720];

    /// <summary>Raised after any Tasks setting changes.</summary>
    public event EventHandler? TasksSettingsChanged;

    /// <summary>Whether the Tasks page and its button in the folder pane are shown. On unless turned off.</summary>
    public bool TasksEnabled
    {
        get => _values["TasksEnabled"] is not bool b || b;
        set => SetFlag("TasksEnabled", true, value, TasksSettingsChanged);
    }

    /// <summary>Whether Microsoft To Do and Google Tasks lists are downloaded. On unless turned off.</summary>
    public bool TasksSyncOnline
    {
        get => _values["TasksSyncOnline"] is not bool b || b;
        set => SetFlag("TasksSyncOnline", true, value, TasksSettingsChanged);
    }

    /// <summary>Minutes between task checks; 0 = only when Sync is pressed. 30 unless changed.</summary>
    public int TaskSyncMinutes
    {
        get => Choice("TaskSyncMinutes", TaskSyncChoices, 30);
        set { if (SetChoice("TaskSyncMinutes", TaskSyncChoices, 30, value)) TasksSettingsChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Whether flagged messages show on the Tasks page as "Flagged email". On unless turned off.</summary>
    public bool FlaggedMailAsTasks
    {
        get => _values["FlaggedMailAsTasks"] is not bool b || b;
        set => SetFlag("FlaggedMailAsTasks", true, value, TasksSettingsChanged);
    }

    /// <summary>Whether finished tasks stay in the list (under Completed). On unless turned off.</summary>
    public bool ShowCompletedTasks
    {
        get => _values["ShowCompletedTasks"] is not bool b || b;
        set => SetFlag("ShowCompletedTasks", true, value, TasksSettingsChanged);
    }

    /// <summary>How tasks are ordered. Due date unless changed.</summary>
    public TodoSort TaskSort
    {
        get => _values["TaskSort"] is int i && Enum.IsDefined((TodoSort)i) ? (TodoSort)i : TodoSort.DueDate;
        set
        {
            if (value == TaskSort) return;
            _values["TaskSort"] = (int)value;
            TasksSettingsChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The list the Tasks page opened last (its local id), so it opens there again.</summary>
    public long? LastTaskList
    {
        get => _values["LastTaskList"] is long l ? l : null;
        set
        {
            if (value is { } id) _values["LastTaskList"] = id;
            else _values.Remove("LastTaskList");
        }
    }
}
