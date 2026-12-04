using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AvaFiles.Desktop;

/// <summary>A process that holds a file open.</summary>
/// <param name="Window">Its main window, or 0 when it has none to show.</param>
internal sealed record FileLocker(int ProcessId, string Name, string? WindowTitle, nint Window);

internal interface IFileLockFinder
{
    /// <summary>Whether <see cref="ShowWindow"/> can bring a process's window forward on this system.</summary>
    bool CanShowWindows { get; }

    /// <summary>The processes that hold any of these files open, each listed once.</summary>
    IReadOnlyList<FileLocker> Find(IReadOnlyList<string> files, CancellationToken token);

    bool ShowWindow(FileLocker locker);
}

internal static partial class FileLocks
{
    /// <summary>How many files of a folder are checked: a large tree must not stall the check.</summary>
    internal const int FolderFileLimit = 2000;

    internal static IFileLockFinder? Create() =>
        OperatingSystem.IsWindows() ? new RestartManagerLocks() : OperatingSystem.IsLinux() ? new ProcLocks() : null;

    /// <summary>Whether a failure means another process has the file open.</summary>
    internal static bool IsInUse(Exception ex) => ex switch
    {
        // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION.
        IOException io => (io.HResult & 0xFFFF) is 32 or 33,
        Win32Exception win32 => win32.NativeErrorCode is 32 or 33,
        _ => false,
    };

    /// <summary>The quoted full path in a sharing violation's message. It reads only the text: the caller checks the disk off the UI thread.</summary>
    internal static string? PathIn(Exception ex) =>
        QuotedPath().Match(ex.Message) is { Success: true } match && Path.IsPathFullyQualified(match.Groups[1].Value) ? match.Groups[1].Value : null;

    [GeneratedRegex("['\"“‘]([^'\"”’]+)['\"”’]")]
    private static partial Regex QuotedPath();

    /// <summary>The files to check: files as they are, folders by the files inside them, up to <see cref="FolderFileLimit"/>.</summary>
    internal static (List<string> Files, bool Truncated) Expand(IEnumerable<string> paths, CancellationToken token)
    {
        var files = new List<string>();
        // Walks folders one at a time, so a cancel also comes through a tree of empty folders.
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (string path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (File.Exists(path)) { files.Add(path); continue; }
            if (!Directory.Exists(path)) continue;
            var folders = new Stack<string>([path]);
            while (folders.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
                    {
                        token.ThrowIfCancellationRequested();
                        if (entry is DirectoryInfo) { folders.Push(entry.FullName); continue; }
                        if (files.Count >= FolderFileLimit) return (files, true);
                        files.Add(entry.FullName);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        return (files, false);
    }

    /// <summary>The window to show for a process and its title, or nothing for a process without one.</summary>
    internal static (string? Title, nint Window) MainWindow(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return process.MainWindowHandle == 0 ? (null, 0) : (process.MainWindowTitle is { Length: > 0 } title ? title : null, process.MainWindowHandle);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException) { return (null, 0); }
    }
}

/// <summary>
/// Asks Windows' Restart Manager, as File Explorer's "File In Use" dialog does. It needs no administrator rights and also
/// names processes of other sessions and services.
/// </summary>
internal sealed class RestartManagerLocks : IFileLockFinder
{
    public bool CanShowWindows => true;

    public IReadOnlyList<FileLocker> Find(IReadOnlyList<string> files, CancellationToken token)
    {
        var found = new Dictionary<int, FileLocker>();
        // Each session takes a batch, so a cancel comes through between batches.
        foreach (var batch in files.Chunk(500))
        {
            token.ThrowIfCancellationRequested();
            int started = RmStartSession(out uint session, 0, new StringBuilder(SessionKeyLength + 1));
            if (started != 0) throw new Win32Exception(started, "Windows could not start a Restart Manager session.");
            try
            {
                int registered = RmRegisterResources(session, (uint)batch.Length, batch, 0, null, 0, null);
                if (registered != 0) throw new Win32Exception(registered);
                // A process can open the file between the size query and the read, so ask again with the new size.
                var list = Array.Empty<ProcessInfo>();
                uint count;
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    count = (uint)list.Length;
                    uint reasons = 0;
                    int result = RmGetList(session, out uint needed, ref count, list.Length == 0 ? null : list, ref reasons);
                    if (result == 0) break;
                    if (result != ErrorMoreData) throw new Win32Exception(result);
                    list = new ProcessInfo[Math.Max(needed, (uint)list.Length + 1)];
                }
                foreach (var item in list.Take((int)count))
                {
                    int id = item.Process.ProcessId;
                    if (found.ContainsKey(id)) continue;
                    var (title, window) = FileLocks.MainWindow(id);
                    string name = item.AppName is { Length: > 0 } app ? app : item.ServiceName is { Length: > 0 } service ? service : $"Process {id}";
                    found[id] = new(id, name, title, window);
                }
            }
            finally { RmEndSession(session); }
        }
        return found.Values.OrderBy(locker => locker.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public bool ShowWindow(FileLocker locker)
    {
        nint window = locker.Window != 0 ? locker.Window : FileLocks.MainWindow(locker.ProcessId).Window;
        if (window == 0) return false;
        if (IsIconic(window)) ShowWindowNative(window, SwRestore);
        // The user just clicked in this app, so it may hand the foreground to the other window.
        return SetForegroundWindow(window);
    }

    const int ErrorMoreData = 234, SwRestore = 9, SessionKeyLength = 32;

    [StructLayout(LayoutKind.Sequential)]
    struct UniqueProcess { public int ProcessId; public System.Runtime.InteropServices.ComTypes.FILETIME StartTime; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ProcessInfo
    {
        public UniqueProcess Process;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string AppName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string ServiceName;
        public int ApplicationType, AppStatus, TerminalSessionId;
        [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }

    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")]
    static extern int RmEndSession(uint session);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)]
    static extern int RmRegisterResources(uint session, uint files, string[] fileNames, uint applications, UniqueProcess[]? processes, uint services, string[]? serviceNames);
    [DllImport("rstrtmgr.dll")]
    static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] ProcessInfo[]? list, ref uint rebootReasons);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsIconic(nint window);
    [DllImport("user32.dll", EntryPoint = "ShowWindow", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool ShowWindowNative(nint window, int command);
    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool SetForegroundWindow(nint window);
}

/// <summary>Reads each process's open files from /proc. Processes of other users stay unreadable without root.</summary>
internal sealed class ProcLocks : IFileLockFinder
{
    public bool CanShowWindows => false;

    public IReadOnlyList<FileLocker> Find(IReadOnlyList<string> files, CancellationToken token)
    {
        // A process that opened the file through a link holds the resolved target, so look for both.
        var wanted = files.Select(Path.GetFullPath).ToHashSet(StringComparer.Ordinal);
        foreach (string file in wanted.ToArray())
        {
            try { if (new FileInfo(file).ResolveLinkTarget(true)?.FullName is { } target) wanted.Add(target); }
            catch (IOException) { }
        }
        var found = new List<FileLocker>();
        foreach (string folder in Directory.EnumerateDirectories("/proc"))
        {
            token.ThrowIfCancellationRequested();
            if (!int.TryParse(Path.GetFileName(folder), out int id)) continue;
            try
            {
                foreach (string descriptor in Directory.EnumerateFileSystemEntries(Path.Combine(folder, "fd")))
                {
                    token.ThrowIfCancellationRequested();
                    if (new FileInfo(descriptor).LinkTarget is not { } target || !wanted.Contains(target)) continue;
                    string name = File.ReadAllText(Path.Combine(folder, "comm")).Trim();
                    found.Add(new(id, name.Length > 0 ? name : $"Process {id}", null, 0));
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return found.OrderBy(locker => locker.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public bool ShowWindow(FileLocker locker) => false;
}
