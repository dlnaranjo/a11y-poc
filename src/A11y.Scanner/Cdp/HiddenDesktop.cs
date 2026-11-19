using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace A11y.Scanner.Cdp;

/// <summary>
/// A Windows desktop of its own that nobody is looking at. A browser started on it opens its windows there, so they never exist on the desktop
/// of the person who is working: they are not in Alt+Tab, not in the taskbar, and a screen reader such as JAWS, which follows the windows of the
/// desktop in front of the user, never hears about them. (A screen reader that hooks every new window of the visible desktop can freeze when a
/// scanner opens and closes dozens of them.)
///
/// This is not a way to hide anything from the owner of the machine. It is the same mechanism Windows services and the Chrome sandbox use.
/// The desktop disappears when the last process on it ends, and the browser is always put in a job (see <see cref="WindowsJob"/>) that ends it.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class HiddenDesktop : IDisposable
{
    private const uint GenericAll = 0x10000000;
    private const int UserObjectName = 2;

    private delegate bool WindowCallback(IntPtr window, IntPtr parameter);

    private IntPtr _desktop;

    private HiddenDesktop(IntPtr desktop, string fullName)
    {
        _desktop = desktop;
        FullName = fullName;
    }

    /// <summary>The name that CreateProcess wants in STARTUPINFO.lpDesktop: window station, a backslash, desktop.</summary>
    public string FullName { get; }

    /// <summary>Creates a desktop in the window station of this process. Returns null when Windows does not allow it, so the caller decides what to do.</summary>
    public static HiddenDesktop? TryCreate()
    {
        try
        {
            var station = GetProcessWindowStation();
            var stationName = station == IntPtr.Zero ? null : NameOf(station);
            var name = "a11y-" + Guid.NewGuid().ToString("N");
            var desktop = CreateDesktopW(name, null, null, 0, GenericAll, IntPtr.Zero);
            return desktop == IntPtr.Zero ? null : new HiddenDesktop(desktop, (string.IsNullOrEmpty(stationName) ? "WinSta0" : stationName) + "\\" + name);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The ids of the processes that own a top-level window on this desktop, visible or not.</summary>
    public IReadOnlyList<int> WindowOwnerIds()
    {
        if (_desktop == IntPtr.Zero)
        {
            return Array.Empty<int>();
        }

        var owners = new HashSet<int>();
        EnumDesktopWindows(_desktop, (window, _) =>
        {
            GetWindowThreadProcessId(window, out var process);
            owners.Add((int)process);
            return true;
        }, IntPtr.Zero);
        return owners.ToList();
    }

    /// <summary>The ids of the processes that own a top-level window on the desktop this thread is on (the one the user is looking at), visible or not.</summary>
    public static IReadOnlyList<int> VisibleDesktopWindowOwnerIds()
    {
        var owners = new HashSet<int>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var process);
            owners.Add((int)process);
            return true;
        }, IntPtr.Zero);
        return owners.ToList();
    }

    public void Dispose()
    {
        if (_desktop != IntPtr.Zero)
        {
            CloseDesktop(_desktop);
            _desktop = IntPtr.Zero;
        }
    }

    private static string? NameOf(IntPtr userObject)
    {
        var buffer = new StringBuilder(256);
        return GetUserObjectInformationW(userObject, UserObjectName, buffer, buffer.Capacity * 2, out _) ? buffer.ToString() : null;
    }

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateDesktopW(string name, string? device, string? devMode, uint flags, uint desiredAccess, IntPtr attributes);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(IntPtr desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDesktopWindows(IntPtr desktop, WindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    [DllImport("user32.dll")]
    private static extern IntPtr GetProcessWindowStation();

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetUserObjectInformationW(IntPtr userObject, int index, StringBuilder information, int length, out int lengthNeeded);
}
