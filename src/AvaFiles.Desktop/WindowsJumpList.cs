using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace AvaFiles.Desktop;

[SupportedOSPlatform("windows")]
internal sealed class WindowsJumpList(string executable)
{
    const uint FrequentCategory = 1;
    const uint RecentShellLink = 6; // SHARD_LINK
    const int AccessDenied = unchecked((int)0x80070005);

    public void UpdatePins(IEnumerable<string> pins)
    {
        try
        {
            var list = (ICustomDestinationList)new DestinationList();
            try
            {
                var iid = typeof(IObjectArray).GUID;
                list.BeginList(out _, ref iid, out var removed);
                bool committed = false;
                try
                {
                    var omitted = RemovedArguments(removed);
                    var links = (IObjectCollection)new EnumerableObjectCollection();
                    try
                    {
                        foreach (var path in pins.Where(Path.IsPathFullyQualified))
                        {
                            if (!omitted.Add(FolderArguments(path))) continue;
                            var link = CreateLink(path);
                            try { links.AddObject(link); }
                            finally { Marshal.ReleaseComObject(link); }
                        }

                        links.GetCount(out uint count);
                        if (count != 0)
                        {
                            int result = list.AppendCategory("Pinned folders", (IObjectArray)links);
                            if (result != AccessDenied) Marshal.ThrowExceptionForHR(result);
                        }
                        list.AppendKnownCategory(FrequentCategory);
                        list.CommitList();
                        committed = true;
                    }
                    finally { Marshal.ReleaseComObject(links); }
                }
                finally
                {
                    Marshal.ReleaseComObject(removed);
                    if (!committed) list.AbortList();
                }
            }
            finally { Marshal.ReleaseComObject(list); }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException or InvalidCastException)
        { Trace.WriteLine(ex); }
    }

    public void RecordVisit(string path)
    {
        try
        {
            var link = CreateLink(path);
            try { SHAddToRecentDocs(RecentShellLink, link); }
            finally { Marshal.ReleaseComObject(link); }
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or ArgumentException or InvalidCastException)
        { Trace.WriteLine(ex); }
    }

    // Double trailing separators so Windows keeps them inside the quoted argument (e.g. C:\).
    static string FolderArguments(string path) =>
        "\"" + path + new string('\\', path.Length - path.TrimEnd('\\').Length) + "\"";

    static HashSet<string> RemovedArguments(IObjectArray removed)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var iid = typeof(IShellLink).GUID;
        var arguments = new StringBuilder(32768);
        removed.GetCount(out uint count);
        for (uint i = 0; i < count; i++)
        {
            if (removed.GetAt(i, ref iid, out var link) != 0) continue;
            try
            {
                arguments.Clear();
                link.GetArguments(arguments, arguments.Capacity);
                result.Add(arguments.ToString());
            }
            finally { Marshal.ReleaseComObject(link); }
        }
        return result;
    }

    IShellLink CreateLink(string path)
    {
        var link = (IShellLink)new ShellLink();
        try
        {
            link.SetPath(executable);
            link.SetArguments(FolderArguments(path));
            link.SetDescription(path);
            link.SetIconLocation(Path.Combine(Environment.SystemDirectory, "shell32.dll"), 3);
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            var title = new PropertyKey { Format = new("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), Id = 2 };
            var value = new PropVariant { Type = 31, String = Marshal.StringToCoTaskMemUni(name.Length == 0 ? path : name) };
            try
            {
                var properties = (IPropertyStore)link;
                properties.SetValue(ref title, ref value);
                properties.Commit();
            }
            finally { Marshal.FreeCoTaskMem(value.String); }
            return link;
        }
        catch
        {
            Marshal.ReleaseComObject(link);
            throw;
        }
    }

    [ComImport, Guid("77F10CF0-3DB5-4966-B520-B7C54FD35ED6")]
    class DestinationList { }

    [ComImport, Guid("2D3468C1-36A7-43B6-AC24-D3F02FD9607A")]
    class EnumerableObjectCollection { }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, Guid("6332DEBF-87B5-4670-90C0-5E57B408A49E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ICustomDestinationList
    {
        void SetAppIdSlot();
        void BeginList(out uint maxSlots, ref Guid iid, out IObjectArray removed);
        [PreserveSig] int AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string name, IObjectArray items);
        void AppendKnownCategory(uint category);
        void AddUserTasksSlot();
        void CommitList();
        void GetRemovedDestinationsSlot();
        void DeleteListSlot();
        [PreserveSig] int AbortList();
    }

    [ComImport, Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjectArray
    {
        void GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, ref Guid iid, out IShellLink link);
    }

    [ComImport, Guid("5632B1A4-E38A-400A-928A-D4CD63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjectCollection
    {
        void GetCount(out uint count);
        void GetAtSlot();
        void AddObject([MarshalAs(UnmanagedType.IUnknown)] object item);
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLink
    {
        void GetPathSlot();
        void GetIdListSlot();
        void SetIdListSlot();
        void GetDescriptionSlot();
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string description);
        void GetWorkingDirectorySlot();
        void SetWorkingDirectorySlot();
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int length);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkeySlot();
        void SetHotkeySlot();
        void GetShowCmdSlot();
        void SetShowCmdSlot();
        void GetIconLocationSlot();
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string icon, int index);
        void SetRelativePathSlot();
        void ResolveSlot();
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string path);
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PropertyKey
    {
        public Guid Format;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PropVariant
    {
        public ushort Type, Reserved1, Reserved2, Reserved3;
        public nint String, Padding;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCountSlot();
        void GetAtSlot();
        void GetValueSlot();
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    static extern void SHAddToRecentDocs(uint flags, IShellLink link);
}
