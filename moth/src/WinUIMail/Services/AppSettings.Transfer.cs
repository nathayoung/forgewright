using WinUIMail.Core;

namespace WinUIMail.Services;

// Settings > Import and export.
public sealed partial class AppSettings
{
    /// <summary>Whether folders' right-click menus have Import mail and Export folder. On unless turned off.</summary>
    public bool ImportExportEnabled
    {
        get => _values["ImportExportEnabled"] is not bool b || b;
        set => SetFlag("ImportExportEnabled", true, value, null);
    }

    /// <summary>The format Export folder starts on. One .mbox file unless changed.</summary>
    public ExportFormat DefaultExportFormat
    {
        get => _values["DefaultExportFormat"] is int i && Enum.IsDefined((ExportFormat)i) ? (ExportFormat)i : ExportFormat.Mbox;
        set => _values["DefaultExportFormat"] = (int)value;
    }

    /// <summary>
    /// Whether imported mail comes in marked read. Off: each message keeps the read state its file records
    /// (mbox files from Thunderbird and others do), else comes in unread.
    /// </summary>
    public bool ImportMarkRead
    {
        get => _values["ImportMarkRead"] is true;
        set => SetFlag("ImportMarkRead", false, value, null);
    }
}
