using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AvaFiles.Desktop;

/// <summary>
/// Copies, moves and deletes through the Windows copy engine, which shows Explorer's progress window with pause and
/// cancel, asks about name conflicts, offers elevation, and records the operation for Explorer's undo.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class WindowsFileOperation
{
    // FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOF_NO_CONNECTED_ELEMENTS | FOFX_SHOWELEVATIONPROMPT | FOFX_ADDUNDORECORD.
    // FOF_NO_CONNECTED_ELEMENTS keeps a page's "_files" folder out of a transfer that did not select it.
    const uint Flags = 0x40 | 0x200 | 0x2000 | 0x40000 | 0x20000000;
    // Deletes were confirmed in the app: FOF_NOCONFIRMATION | FOF_NO_CONNECTED_ELEMENTS | FOFX_SHOWELEVATIONPROMPT.
    const uint DeleteFlags = 0x10 | 0x2000 | 0x40000;
    // FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD. FOF_WANTNUKEWARNING overrides FOF_NOCONFIRMATION for
    // items that can't be recycled, such as those on network drives, so Windows asks before deleting them permanently.
    const uint RecycleFlags = DeleteFlags | 0x40 | 0x80000 | 0x20000000 | 0x4000;
    const int UserCanceled = unchecked((int)0x80270000); // COPYENGINE_E_USER_CANCELLED
    const int Canceled = unchecked((int)0x800704C7); // HRESULT_FROM_WIN32(ERROR_CANCELLED)
    static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");

    /// <summary>Runs the operation on its own STA thread. Returns true when the person canceled any part of it.</summary>
    internal static Task<bool> RunAsync(IReadOnlyList<string> sources, string destination, bool move, nint owner) =>
        OnStaThread(() => Run(sources, destination, move, owner));

    /// <summary>Deletes the items, to the Recycle Bin unless <paramref name="permanent"/>. Returns true when the person canceled any part of it.</summary>
    internal static Task<bool> DeleteAsync(IReadOnlyList<string> paths, bool permanent, nint owner) =>
        OnStaThread(() => Delete(paths, permanent, owner));

    static Task<bool> OnStaThread(Func<bool> run)
    {
        var result = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(run()); }
            catch (Exception ex) { result.SetException(ex); }
        }) { Name = "Windows file operation", IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    static bool Run(IReadOnlyList<string> sources, string destination, bool move, nint owner)
    {
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, true)!)!;
        IShellItem? target = null;
        try
        {
            operation.SetOperationFlags(Flags);
            if (owner != 0) operation.SetOwnerWindow(owner);
            target = Item(destination);
            foreach (string source in sources)
            {
                var item = Item(source);
                try
                {
                    if (move) operation.MoveItem(item, target, null, 0);
                    else operation.CopyItem(item, target, null, 0);
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            int hr = operation.PerformOperations();
            if (hr is UserCanceled or Canceled) return true;
            Marshal.ThrowExceptionForHR(hr);
            return operation.GetAnyOperationsAborted();
        }
        finally
        {
            if (target != null) Marshal.ReleaseComObject(target);
            Marshal.ReleaseComObject(operation);
        }
    }

    static bool Delete(IReadOnlyList<string> paths, bool permanent, nint owner)
    {
        var operation = (IFileOperation)Activator.CreateInstance(Type.GetTypeFromCLSID(FileOperationClass, true)!)!;
        try
        {
            operation.SetOperationFlags(permanent ? DeleteFlags : RecycleFlags);
            if (owner != 0) operation.SetOwnerWindow(owner);
            foreach (string path in paths)
            {
                var item = Item(path);
                try { operation.DeleteItem(item, 0); }
                finally { Marshal.ReleaseComObject(item); }
            }
            int hr = operation.PerformOperations();
            if (hr is UserCanceled or Canceled) return true;
            Marshal.ThrowExceptionForHR(hr);
            return operation.GetAnyOperationsAborted();
        }
        finally { Marshal.ReleaseComObject(operation); }
    }

    static IShellItem Item(string path)
    {
        var iid = typeof(IShellItem).GUID;
        SHCreateItemFromParsingName(path, 0, ref iid, out var item);
        return item;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, PreserveSig = false)]
    static extern void SHCreateItemFromParsingName(string path, nint bindContext, ref Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem { }

    // Members are declared in vtable order; only some are called.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(nint sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string message);
        void SetProgressDialog(nint dialog);
        void SetProperties(nint properties);
        void SetOwnerWindow(nint owner);
        void ApplyPropertiesToItem(IShellItem item);
        void ApplyPropertiesToItems(nint items);
        void RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string newName, nint sink);
        void RenameItems(nint items, [MarshalAs(UnmanagedType.LPWStr)] string newName);
        void MoveItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? newName, nint sink);
        void MoveItems(nint items, IShellItem destination);
        void CopyItem(IShellItem item, IShellItem destination, [MarshalAs(UnmanagedType.LPWStr)] string? copyName, nint sink);
        void CopyItems(nint items, IShellItem destination);
        void DeleteItem(IShellItem item, nint sink);
        void DeleteItems(nint items);
        void NewItem(IShellItem destination, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name,
            [MarshalAs(UnmanagedType.LPWStr)] string? template, nint sink);
        [PreserveSig] int PerformOperations();
        [return: MarshalAs(UnmanagedType.Bool)] bool GetAnyOperationsAborted();
    }
}
