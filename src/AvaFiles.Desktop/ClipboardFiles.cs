using System.Runtime.InteropServices;
using Avalonia.Platform.Storage;

namespace AvaFiles.Desktop;

internal static class ClipboardFiles
{
    internal static void CopyStream(IStorageFile file, string target, bool replace, TransferProgress? progress = null)
    {
        // Avalonia can unmarshal an Explorer clipboard stream on the worker that reads it.
        bool windows = OperatingSystem.IsWindows();
        if (windows) Marshal.ThrowExceptionForHR(CoInitializeEx(0, 0)); // COINIT_MULTITHREADED
        try
        {
            FileActions.CopyStream(target, () => file.OpenReadAsync().GetAwaiter().GetResult(), replace, progress);
        }
        finally { if (windows) CoUninitialize(); }
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern void CoUninitialize();
}
