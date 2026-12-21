using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace WinUIMail.Widgets;

/// <summary>
/// Hands Moth's widget to the Windows widget board. The board asks COM for the class below; COM either finds it
/// registered by the running Moth (<see cref="RegisterInProcess"/>) or starts WinUIMail.exe with
/// <see cref="Argument"/> (<see cref="RunUntilIdle"/>: no window, ends once no Moth widget is left).
/// </summary>
public static partial class WidgetComServer
{
    /// <summary>The argument Package.appxmanifest gives the widget board's start of Moth.</summary>
    public const string Argument = "-RegisterProcessAsComServer";

    /// <summary>Must match the widget CreateInstance ClassId and the com:Class in Package.appxmanifest.</summary>
#if MOTH_DEV
    // "Moth Dev" (Debug builds) has its own class ID so its widget never answers for the installed Moth.
    // WinUIMail.csproj puts this one into the Dev build's manifest.
    private static readonly Guid ProviderClassId = new("3C9A5E71-2B4D-4F86-A1D3-8E6F0B7C2D45");
#else
    private static readonly Guid ProviderClassId = new("B7D3E1A2-5C4F-4A8B-9E21-7F6D3C2B1A90");
#endif

    private const uint CLSCTX_LOCAL_SERVER = 0x4;
    private const uint REGCLS_MULTIPLEUSE = 1;

    private static uint _cookie;

    /// <summary>Lets the running Moth serve the widget, so the board needn't start a second copy.</summary>
    public static void RegisterInProcess()
    {
        try
        {
            Register();
        }
        catch (Exception ex)
        {
            Services.CrashReporter.Report(ex, "Registering the widget");
        }
    }

    /// <summary>Serves the widget from this process until the board has no Moth widget left.</summary>
    public static void RunUntilIdle()
    {
        var idle = CreateEventW(IntPtr.Zero, bManualReset: true, bInitialState: false, null);
        MothWidgetProvider.NoWidgetsLeft += () => SetEvent(idle);
        Register();
        // Pumps COM calls while waiting.
        _ = CoWaitForMultipleObjects(0, 0xFFFFFFFF, 1, [idle], out _);
        if (_cookie != 0) _ = CoRevokeClassObject(_cookie);
        CloseHandle(idle);
    }

    private static void Register()
    {
        if (_cookie != 0) return;
        var wrappers = new StrategyBasedComWrappers();
        var factory = wrappers.GetOrCreateComInterfaceForObject(new ProviderFactory(), CreateComInterfaceFlags.None);
        var clsid = ProviderClassId;
        var hr = CoRegisterClassObject(ref clsid, factory, CLSCTX_LOCAL_SERVER, REGCLS_MULTIPLEUSE, out _cookie);
        Marshal.ThrowExceptionForHR(hr);
    }

    /// <summary>COM's IClassFactory: makes the (single) widget provider on request.</summary>
    [GeneratedComInterface]
    [Guid("00000001-0000-0000-C000-000000000046")]
    internal partial interface IClassFactory
    {
        [PreserveSig]
        int CreateInstance(IntPtr pUnkOuter, IntPtr riid, out IntPtr ppvObject);

        [PreserveSig]
        int LockServer([MarshalAs(UnmanagedType.Bool)] bool fLock);
    }

    [GeneratedComClass]
    internal sealed partial class ProviderFactory : IClassFactory
    {
        private const int CLASS_E_NOAGGREGATION = unchecked((int)0x80040110);
        private const int E_FAIL = unchecked((int)0x80004005);

        public int CreateInstance(IntPtr pUnkOuter, IntPtr riid, out IntPtr ppvObject)
        {
            ppvObject = IntPtr.Zero;
            if (pUnkOuter != IntPtr.Zero) return CLASS_E_NOAGGREGATION;
            try
            {
                var iid = Marshal.PtrToStructure<Guid>(riid);
                var unknown = WinRT.MarshalInspectable<object>.FromManaged(MothWidgetProvider.Instance);
                try
                {
                    return Marshal.QueryInterface(unknown, in iid, out ppvObject);
                }
                finally
                {
                    Marshal.Release(unknown);
                }
            }
            catch (Exception ex)
            {
                Services.CrashReporter.Report(ex, "Starting the widget");
                return E_FAIL;
            }
        }

        public int LockServer(bool fLock) => 0;
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoRegisterClassObject(ref Guid rclsid, IntPtr pUnk, uint dwClsContext, uint flags,
        out uint lpdwRegister);

    [LibraryImport("ole32.dll")]
    private static partial int CoRevokeClassObject(uint dwRegister);

    [LibraryImport("ole32.dll")]
    private static partial uint CoWaitForMultipleObjects(uint dwFlags, uint dwMilliseconds, uint nHandles, IntPtr[] pHandles,
        out uint dwIndex);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial IntPtr CreateEventW(IntPtr lpEventAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset,
        [MarshalAs(UnmanagedType.Bool)] bool bInitialState, string? lpName);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetEvent(IntPtr hEvent);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);
}
