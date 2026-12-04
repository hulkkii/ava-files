using System.Runtime.InteropServices;

namespace AvaFiles.Desktop;

/// <summary>Folders the system can relocate, which <see cref="Environment.SpecialFolder"/> doesn't cover.</summary>
internal static class SystemFolders
{
    static readonly Lazy<string?> downloads = new(() => OperatingSystem.IsWindows() ? Windows(new("374DE290-123F-4565-9164-39C4925E467B")) : null);

    /// <summary>The Downloads folder where the user keeps it, or nothing when the system doesn't say.</summary>
    internal static string? Downloads => downloads.Value;

    static string? Windows(Guid id)
    {
        if (SHGetKnownFolderPath(id, 0, 0, out nint path) != 0) { Marshal.FreeCoTaskMem(path); return null; }
        try { return Marshal.PtrToStringUni(path); }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, nint token, out nint path);
}
