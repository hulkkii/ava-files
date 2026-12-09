using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Input;
using Avalonia.Input.Platform;

namespace AvaFiles.Desktop;

[SupportedOSPlatform("windows")]
internal static class WindowsClipboardFiles
{
    static readonly DataFormat<byte[]> PreferredDropEffect = DataFormat.CreateBytesPlatformFormat("Preferred DropEffect");

    internal static async Task<bool> IsCutAsync(IAsyncDataTransfer data) =>
        await data.TryGetValueAsync(PreferredDropEffect) is { Length: >= sizeof(uint) } effect &&
        BinaryPrimitives.ReadUInt32LittleEndian(effect) == (uint)DragDropEffects.Move;

    internal static uint SequenceNumber() => GetClipboardSequenceNumber();

    // Check under the clipboard lock so a completed move cannot clear a newer clipboard entry.
    internal static void ClearIfCurrent(uint sequence)
    {
        if (!OpenClipboard(IntPtr.Zero)) return;
        try { if (GetClipboardSequenceNumber() == sequence) EmptyClipboard(); }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] static extern bool EmptyClipboard();
    [DllImport("user32.dll")] static extern bool CloseClipboard();
}
