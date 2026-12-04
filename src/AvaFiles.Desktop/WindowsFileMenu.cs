using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Styling;

namespace AvaFiles.Desktop;

// Keep the shell object alive from QueryContextMenu through InvokeCommand. A shell extension
// owns the command offsets and can populate its cascading menu only when Windows opens it.
[SupportedOSPlatform("windows")]
internal sealed class WindowsFileMenu : IDisposable
{
    const int FirstShellId = 1, LastShellId = 0x6fff, FirstAppId = 0x7000;
    readonly IContextMenu shell;
    internal nint Handle { get; }
    readonly string? directory;

    WindowsFileMenu(IContextMenu shell, nint menu, string? directory)
    {
        this.shell = shell;
        Handle = menu;
        this.directory = directory;
    }

    internal static void ApplyTheme(Window window)
    {
        // These undocumented UxTheme ordinals have these signatures starting with Windows 10 1903.
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return;

        var mode = Application.Current?.PlatformSettings?.GetColorValues().ContrastPreference == ColorContrastPreference.High
            ? PreferredAppMode.Default
            : window.ActualThemeVariant == ThemeVariant.Dark ? PreferredAppMode.ForceDark : PreferredAppMode.ForceLight;
        try
        {
            if (SetPreferredAppMode(mode) != mode) FlushMenuThemes();
        }
        catch (EntryPointNotFoundException) { }
        catch (DllNotFoundException) { }
    }

    internal static WindowsFileMenu Create(string[] paths, bool extended)
    {
        var pidls = new nint[paths.Length];
        IShellItemArray? items = null;
        IContextMenu? shell = null;
        nint menu = 0;
        try
        {
            for (var i = 0; i < paths.Length; i++)
                Marshal.ThrowExceptionForHR(SHParseDisplayName(paths[i], 0, out pidls[i], 0, out _));
            Marshal.ThrowExceptionForHR(SHCreateShellItemArrayFromIDLists((uint)pidls.Length, pidls, out items));
            var handler = new Guid("3981E225-F559-11D3-8E3A-00C04F6837D5"); // BHID_SFUIObject
            var iid = typeof(IContextMenu).GUID;
            items.BindToHandler(0, ref handler, ref iid, out shell);
            menu = CreatePopupMenu();
            if (menu == 0) throw new Win32Exception();
            Marshal.ThrowExceptionForHR(shell.QueryContextMenu(menu, 0, FirstShellId, LastShellId,
                0x80u | (extended ? 0x100u : 0))); // CMF_ITEMMENU, CMF_EXTENDEDVERBS
            if (GetMenuItemCount(menu) <= 0) throw new InvalidOperationException("Windows returned an empty file menu.");
            return new WindowsFileMenu(shell, menu, Path.GetDirectoryName(paths[0]));
        }
        catch
        {
            if (menu != 0) DestroyMenu(menu);
            if (shell != null) Marshal.ReleaseComObject(shell);
            throw;
        }
        finally
        {
            if (items != null) Marshal.ReleaseComObject(items);
            foreach (var pidl in pidls) Marshal.FreeCoTaskMem(pidl);
        }
    }

    /// <summary>The folder background menu Explorer shows for a right-click on empty space: New, Paste, Properties and folder extensions.</summary>
    internal static WindowsFileMenu CreateBackground(string folder, nint hwnd, bool extended)
    {
        nint pidl = 0, menu = 0;
        IShellFolder? shellFolder = null;
        IContextMenu? shell = null;
        try
        {
            Marshal.ThrowExceptionForHR(SHParseDisplayName(folder, 0, out pidl, 0, out _));
            var folderIid = typeof(IShellFolder).GUID;
            Marshal.ThrowExceptionForHR(SHBindToObject(0, pidl, 0, ref folderIid, out var bound));
            shellFolder = (IShellFolder)bound;
            var menuIid = typeof(IContextMenu).GUID;
            Marshal.ThrowExceptionForHR(shellFolder.CreateViewObject(hwnd, ref menuIid, out var view));
            shell = (IContextMenu)view;
            menu = CreatePopupMenu();
            if (menu == 0) throw new Win32Exception();
            Marshal.ThrowExceptionForHR(shell.QueryContextMenu(menu, 0, FirstShellId, LastShellId, extended ? 0x100u : 0));
            var result = new WindowsFileMenu(shell, menu, folder);
            // The installer's "Open in Ava Files" verb would reopen the folder already shown.
            for (int i = GetMenuItemCount(menu) - 1; i >= 0; i--)
                if (GetMenuItemID(menu, i) is var id and >= FirstShellId and <= LastShellId &&
                    string.Equals(result.Verb(id), "AvaFiles", StringComparison.OrdinalIgnoreCase))
                    DeleteMenu(menu, (uint)i, 0x400); // MF_BYPOSITION
            return result;
        }
        catch
        {
            if (menu != 0) DestroyMenu(menu);
            if (shell != null) Marshal.ReleaseComObject(shell);
            throw;
        }
        finally
        {
            if (shellFolder != null) Marshal.ReleaseComObject(shellFolder);
            if (pidl != 0) Marshal.FreeCoTaskMem(pidl);
        }
    }

    /// <summary>
    /// Puts the app's commands at the top of the menu, followed by a separator. A command with child items becomes a submenu.
    /// Returns the clickable commands in command-id order, for <see cref="AppCommandIndex"/>.
    /// </summary>
    internal MenuItem[] InsertAppCommands(MenuItem[] commands)
    {
        List<MenuItem> leaves = [];
        for (var i = 0; i < commands.Length; i++)
        {
            var command = commands[i];
            if (command.Items.Count > 0)
            {
                nint submenu = CreatePopupMenu();
                if (submenu == 0) throw new Win32Exception();
                try
                {
                    foreach (var child in command.Items)
                    {
                        if (child is Separator) { if (!AppendMenu(submenu, 0x800, 0, null)) throw new Win32Exception(); continue; }
                        if (child is not MenuItem { IsVisible: true } item) continue;
                        leaves.Add(item);
                        if (!AppendMenu(submenu, Flags(item), (nuint)(FirstAppId + leaves.Count - 1), Label(item))) throw new Win32Exception();
                    }
                    if (!InsertMenu(Handle, (uint)i, 0x400 | 0x10 | Flags(command), (nuint)submenu, Label(command))) throw new Win32Exception();
                }
                catch { DestroyMenu(submenu); throw; }
                // The parent menu now owns the submenu.
                continue;
            }
            leaves.Add(command);
            if (!InsertMenu(Handle, (uint)i, 0x400 | Flags(command), (nuint)(FirstAppId + leaves.Count - 1), Label(command)))
                throw new Win32Exception();
        }
        if (commands.Length > 0 && !InsertMenu(Handle, (uint)commands.Length, 0x400 | 0x800, 0, null))
            throw new Win32Exception();
        return [.. leaves];
    }

    // MF_GRAYED and MF_CHECKED.
    static uint Flags(MenuItem item) => (item.IsEnabled ? 0u : 1u) | (item.IsChecked ? 8u : 0u);
    static string Label(MenuItem item) => item.Header!.ToString()!.Replace("&", "&&").Replace("   ", "	");

    internal void AddAppCommands(MenuItem[] commands)
    {
        nint submenu = CreatePopupMenu();
        if (submenu == 0) throw new Win32Exception();
        try
        {
            for (var i = 0; i < commands.Length; i++)
            {
                string label = commands[i].Header!.ToString()!.Replace("&", "&&").Replace("   ", "\t");
                if (!AppendMenu(submenu, commands[i].IsEnabled ? 0u : 1u, (nuint)(FirstAppId + i), label))
                    throw new Win32Exception();
            }
            if (!AppendMenu(Handle, 0x800, 0, null) || !AppendMenu(Handle, 0x10, (nuint)submenu, "Ava Files"))
                throw new Win32Exception();
        }
        catch { DestroyMenu(submenu); throw; }
        // The parent menu now owns the submenu.
    }

    internal int Choose(Window window, nint hwnd, PixelPoint point)
    {
        var v3 = shell as IContextMenu3;
        var v2 = v3 == null ? shell as IContextMenu2 : null;
        nint Forward(nint handle, uint message, nint wparam, nint lparam, ref bool handled)
        {
            // WM_INITMENUPOPUP, WM_MENUCHAR and owner-drawn menu items.
            if (message is not (0x117 or 0x120) && !(message is 0x2b or 0x2c && wparam == 0)) return 0;
            nint result = 0;
            int hr = v3 != null ? v3.HandleMenuMsg2(message, wparam, lparam, out result)
                : v2?.HandleMenuMsg(message, wparam, lparam) ?? 1;
            if (hr == 0) handled = true;
            return result;
        }
        Win32Properties.AddWndProcHookCallback(window, Forward);
        try { return TrackPopupMenuEx(Handle, 0x102, point.X, point.Y, hwnd, 0); } // TPM_RETURNCMD | TPM_RIGHTBUTTON
        finally { Win32Properties.RemoveWndProcHookCallback(window, Forward); }
    }

    internal static bool ShiftPressed() => GetKeyState(0x10) < 0;

    internal static int AppCommandIndex(int id) => id - FirstAppId;

    internal string? Verb(int id)
    {
        var buffer = new StringBuilder(128);
        return shell.GetCommandString((nuint)(id - FirstShellId), 4, 0, buffer, (uint)buffer.Capacity) >= 0
            ? buffer.ToString() : null; // GCS_VERBW
    }

    internal void Invoke(int id, nint hwnd, PixelPoint point)
    {
        var info = new InvokeInfo
        {
            Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x20004000, Window = hwnd,
            Verb = id - FirstShellId, VerbW = id - FirstShellId, Show = 1,
            Directory = directory, DirectoryW = directory, X = point.X, Y = point.Y
        };
        Marshal.ThrowExceptionForHR(shell.InvokeCommand(ref info));
    }

    public void Dispose()
    {
        DestroyMenu(Handle);
        Marshal.ReleaseComObject(shell);
    }

    enum PreferredAppMode { Default = 0, ForceDark = 2, ForceLight = 3 }

    [StructLayout(LayoutKind.Sequential)]
    struct InvokeInfo
    {
        public int Size;
        public uint Mask;
        public nint Window, Verb, Parameters;
        [MarshalAs(UnmanagedType.LPStr)] public string? Directory;
        public int Show, HotKey;
        public nint Icon, Title, VerbW, ParametersW;
        [MarshalAs(UnmanagedType.LPWStr)] public string? DirectoryW;
        public nint TitleW;
        public int X, Y;
    }

    [ComImport, Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemArray
    {
        void BindToHandler(nint bindContext, ref Guid handler, ref Guid iid, out IContextMenu menu);
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void ParseDisplayNameSlot();
        void EnumObjectsSlot();
        void BindToObjectSlot();
        void BindToStorageSlot();
        void CompareIDsSlot();
        [PreserveSig] int CreateViewObject(nint owner, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object view);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        [PreserveSig] int InvokeCommand(ref InvokeInfo info);
        [PreserveSig] int GetCommandString(nuint offset, uint flags, nint reserved,
            [Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, uint capacity);
    }

    // Classic COM interop requires all inherited vtable slots on each derived interface.
    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2
    {
        void QueryContextMenuSlot();
        void InvokeCommandSlot();
        void GetCommandStringSlot();
        [PreserveSig] int HandleMenuMsg(uint message, nint wparam, nint lparam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        void QueryContextMenuSlot();
        void InvokeCommandSlot();
        void GetCommandStringSlot();
        void HandleMenuMsgSlot();
        [PreserveSig] int HandleMenuMsg2(uint message, nint wparam, nint lparam, out nint result);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int SHParseDisplayName(string name, nint bindContext, out nint pidl, uint attributes, out uint result);
    [DllImport("shell32.dll")]
    static extern int SHBindToObject(nint parent, nint pidl, nint bindContext, ref Guid iid,
        [MarshalAs(UnmanagedType.IUnknown)] out object result);
    [DllImport("shell32.dll")]
    static extern int SHCreateShellItemArrayFromIDLists(uint count, [In] nint[] pidls, out IShellItemArray items);
    [DllImport("user32.dll")]
    static extern short GetKeyState(int key);
    [DllImport("user32.dll", SetLastError = true)]
    static extern nint CreatePopupMenu();
    [DllImport("user32.dll")]
    static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool AppendMenu(nint menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")]
    static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool InsertMenu(nint menu, uint position, uint flags, nuint id, string? text);
    [DllImport("user32.dll")]
    static extern bool DeleteMenu(nint menu, uint position, uint flags);
    [DllImport("user32.dll")]
    static extern int GetMenuItemID(nint menu, int position);
    [DllImport("user32.dll")]
    static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);
    [DllImport("uxtheme.dll", EntryPoint = "#135", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern PreferredAppMode SetPreferredAppMode(PreferredAppMode mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern void FlushMenuThemes();
}
