using System.Runtime.InteropServices;

namespace AvaFiles.Desktop;

/// <summary>
/// A pseudoconsole child inherits this process's standard handles when they are set, so its output bypasses the
/// pseudoconsole. That happens when Ava Files is started with pipes or from a console, as by River Code or the
/// `ava-files` command. Clearing the handles while the shell starts sends its I/O through the pseudoconsole.
/// </summary>
internal static class StandardHandles
{
    const int Input = -10, Output = -11, Error = -12;

    internal static async Task WithoutInheritedAsync(Func<Task> start)
    {
        if (!OperatingSystem.IsWindows()) { await start(); return; }
        nint input = GetStdHandle(Input), output = GetStdHandle(Output), error = GetStdHandle(Error);
        SetStdHandle(Input, 0);
        SetStdHandle(Output, 0);
        SetStdHandle(Error, 0);
        try { await start(); }
        finally
        {
            SetStdHandle(Input, input);
            SetStdHandle(Output, output);
            SetStdHandle(Error, error);
        }
    }

    [DllImport("kernel32.dll")] static extern nint GetStdHandle(int which);
    [DllImport("kernel32.dll")] static extern bool SetStdHandle(int which, nint handle);
}
