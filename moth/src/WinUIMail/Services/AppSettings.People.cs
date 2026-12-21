namespace WinUIMail.Services;

// Settings > People (contacts).
public sealed partial class AppSettings
{
    public static IReadOnlyList<int> ContactSyncChoices { get; } = [0, 15, 30, 60, 180, 720];

    /// <summary>Raised after any People setting changes.</summary>
    public event EventHandler? ContactsSettingsChanged;

    /// <summary>Whether the People page and its button in the folder pane are shown. On unless turned off.</summary>
    public bool ContactsEnabled
    {
        get => _values["ContactsEnabled"] is not bool b || b;
        set => SetFlag("ContactsEnabled", true, value, ContactsSettingsChanged);
    }

    /// <summary>Whether contacts of Microsoft and Google accounts are downloaded. On unless turned off.</summary>
    public bool ContactsSyncOnline
    {
        get => _values["ContactsSyncOnline"] is not bool b || b;
        set => SetFlag("ContactsSyncOnline", true, value, ContactsSettingsChanged);
    }

    /// <summary>Minutes between contact checks; 0 = only when Sync is pressed. 30 unless changed.</summary>
    public int ContactSyncMinutes
    {
        get => Choice("ContactSyncMinutes", ContactSyncChoices, 30);
        set { if (SetChoice("ContactSyncMinutes", ContactSyncChoices, 30, value)) ContactsSettingsChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>Whether saved contacts are suggested in To, Cc and Bcc. On unless turned off.</summary>
    public bool ContactsInSuggestions
    {
        get => _values["ContactsInSuggestions"] is not bool b || b;
        set => SetFlag("ContactsInSuggestions", true, value, ContactsSettingsChanged);
    }

    /// <summary>Whether the People list is sorted by last name (true) or first name (false). First name unless changed.</summary>
    public bool ContactsByLastName
    {
        get => _values["ContactsByLastName"] is true;
        set => SetFlag("ContactsByLastName", false, value, ContactsSettingsChanged);
    }

    /// <summary>Whether the People list shows unsaved people you email often. On unless turned off.</summary>
    public bool ContactsFrequent
    {
        get => _values["ContactsFrequent"] is not bool b || b;
        set => SetFlag("ContactsFrequent", true, value, ContactsSettingsChanged);
    }

    /// <summary>Whether birthdays coming up show above the People list. On unless turned off.</summary>
    public bool ContactBirthdays
    {
        get => _values["ContactBirthdays"] is not bool b || b;
        set => SetFlag("ContactBirthdays", true, value, ContactsSettingsChanged);
    }

    /// <summary>How many recent messages a contact's page lists. 10 unless changed.</summary>
    public int ContactRecentMailCount
    {
        get => Choice("ContactRecentMailCount", ContactRecentMailChoices, 10);
        set { if (SetChoice("ContactRecentMailCount", ContactRecentMailChoices, 10, value)) ContactsSettingsChanged?.Invoke(this, EventArgs.Empty); }
    }

    public static IReadOnlyList<int> ContactRecentMailChoices { get; } = [0, 5, 10, 20, 50];

    /// <summary>The address book new contacts go to: an account id, or empty for On this PC. Null = the first account that syncs contacts.</summary>
    public string? NewContactBook
    {
        get => _values["NewContactBook"] as string;
        set => _values["NewContactBook"] = value;
    }

    /// <summary>Saves an on/off setting and raises <paramref name="changed"/> if it really changed.</summary>
    private void SetFlag(string key, bool fallback, bool value, EventHandler? changed)
    {
        var current = _values[key] is bool b ? b : fallback;
        if (current == value) return;
        _values[key] = value;
        changed?.Invoke(this, EventArgs.Empty);
    }
}
