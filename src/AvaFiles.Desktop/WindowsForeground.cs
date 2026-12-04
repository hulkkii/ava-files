using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace AvaFiles.Desktop;

/// <summary>
/// Brings the startup window to the front on Windows. A launcher that isn't the foreground process, such as River Code's
/// server behind its window, leaves a new window behind under the foreground lock. The user asked for this window, so it
/// briefly shares the foreground window's input state, which lets it take the foreground.
/// </summary>
internal static class WindowsForeground
{
    internal static bool Bring(Window window)
    {
        if (!OperatingSystem.IsWindows() || window.TryGetPlatformHandle()?.Handle is not { } hwnd || hwnd == 0) return false;
        nint foreground = GetForegroundWindow();
        if (foreground == hwnd) return true;
        uint current = GetCurrentThreadId();
        uint other = foreground == 0 ? 0 : GetWindowThreadProcessId(foreground, out _);
        // Sharing input with a window that doesn't answer messages could hang this thread, so ask it first.
        bool responsive = other != 0 && SendMessageTimeout(foreground, 0 /* WM_NULL */, 0, 0, SmtoAbortIfHung, 200, out _) != 0;
        bool attached = responsive && other != current && AttachThreadInput(current, other, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally { if (attached) AttachThreadInput(current, other, false); }
        return GetForegroundWindow() == hwnd;
    }

    const uint SmtoAbortIfHung = 0x0002;

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", ExactSpelling = true)]
    static extern nint SendMessageTimeout(nint hwnd, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);

    [DllImport("user32.dll", ExactSpelling = true)]
    static extern uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool AttachThreadInput(uint attach, uint attachTo, [MarshalAs(UnmanagedType.Bool)] bool join);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool BringWindowToTop(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetForegroundWindow(nint hwnd);
}
