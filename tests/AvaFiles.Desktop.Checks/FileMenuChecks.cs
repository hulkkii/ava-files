using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Core;
using AvaFiles.Desktop;

static class FileMenuChecks
{
    internal static void Run(string root, string settings, ArchiveChecks.WaitFor wait, Action<bool, string> check, string? capture)
    {
        var dir = Directory.CreateDirectory(Path.Combine(root, "Archive menu"));
        var zip = Path.Combine(dir.FullName, "sample ü.zip");
        var text = Path.Combine(dir.FullName, "sample.txt");
        File.WriteAllText(text, "plain file");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("marker.txt").Open()))
            writer.Write("extracted by the Windows shell extension");

        var window = new MainWindow(dir.FullName, settings);
        try
        {
            window.Show();
            var files = window.FindControl<ListBox>("Files")!;
            wait(() => files.ItemCount == 2 && files.ContainerFromIndex(1)?.Bounds.Width > 0);
            var zipped = files.Items.OfType<Entry>().Single(e => e.FullPath == zip);
            var plain = files.Items.OfType<Entry>().Single(e => e.FullPath == text);
            var member = zipped with { FullPath = new ArchiveLocation(zip, "marker.txt").ToString() };
            check(MainWindow.ExplorerSelection([zipped, plain, zipped]).SequenceEqual([zip, text]), "distinct sibling paths for shell multiselect");
            check(MainWindow.ExplorerSelection([zipped, member]).Length == 0 &&
                  MainWindow.ExplorerSelection([zipped, plain with { FullPath = Path.Combine(root, "other.txt") }]).Length == 0,
                "ZIP members and cross-folder selections use the app menu");

            files.SelectedItem = plain;
            var row = files.ContainerFromIndex(files.Items.IndexOf(zipped))!;
            var point = row.TranslatePoint(new Point(18, row.Bounds.Height / 2), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            wait(() => files.ContextMenu!.IsOpen && Equals(files.SelectedItem, zipped), "right-click selects the ZIP before opening the menu");
            files.ContextMenu!.Close();
            files.SelectedItems!.Add(plain);
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            wait(() => files.ContextMenu.IsOpen && files.SelectedItems.Count == 2, "right-click retains a selection for compression");
            files.ContextMenu.Close();

            var blank = files.TranslatePoint(new Point(120, files.Bounds.Height - 20), window)!.Value;
            window.MouseDown(blank, MouseButton.Right);
            window.MouseUp(blank, MouseButton.Right);
            var folderMenu = window.PrimaryFolderMenu;
            wait(() => folderMenu.IsOpen, "right-click on empty space opens the folder menu");
            string[] Visible(ContextMenu menu) => menu.Items.OfType<MenuItem>().Where(i => i.IsVisible).Select(i => i.Header!.ToString()!).ToArray();
            check(files.SelectedItems.Count == 0 && !files.ContextMenu.IsOpen &&
                Visible(folderMenu).SequenceEqual(["Paste   Ctrl+V", "New folder   Ctrl+Shift+N", "Open terminal here", "Refresh   F5", "Sort by", "Group by"]),
                "empty-space menu clears the selection and offers folder commands");
            if (capture != null)
            {
                using var frame = TopLevel.GetTopLevel(folderMenu)!.CaptureRenderedFrame();
                frame!.Save(Path.ChangeExtension(capture, null) + "-folder-menu.png", Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            folderMenu.Close();
            files.SelectedItems.Clear();
            files.SelectedItem = zipped;

            window.FindControl<Button>("SplitButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var other = window.FindControl<ListBox>("OtherFiles")!;
            wait(() => other.ItemCount == 2 && other.IsEnabled);
            other.SelectedItem = other.Items.OfType<Entry>().Single(e => e.FullPath == zip);
            void OpenKeyboardMenu()
            {
                other.ContainerFromIndex(other.SelectedIndex)!.Focus();
                window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
                window.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
            }
            OpenKeyboardMenu();
            wait(() => other.ContextMenu!.IsOpen, "keyboard context request in the secondary pane");
            other.ContextMenu!.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Open"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            other.ContextMenu.Close();
            wait(() => other.Items.OfType<Entry>().Any(e => e.IsArchiveMember));
            other.SelectedIndex = 0;
            OpenKeyboardMenu();
            wait(() => other.ContextMenu.IsOpen && TopLevel.GetTopLevel(other.ContextMenu) != null);
            check(other.ContextMenu.Items.OfType<MenuItem>().All(item =>
                item.Header?.ToString() is not ("Cut" or "Move to other pane") || !item.IsVisible), "archive member menu hides write actions");
            if (capture != null)
            {
                using var frame = TopLevel.GetTopLevel(other.ContextMenu)!.CaptureRenderedFrame();
                frame!.Save(Path.ChangeExtension(capture, null) + "-archive-member-menu.png",
                    Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            other.ContextMenu.Close();
            other.SelectedItems!.Clear();
            other.Focus();
            window.KeyPressQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
            window.KeyReleaseQwerty(PhysicalKey.F10, RawInputModifiers.Shift);
            wait(() => window.OtherFolderMenu.IsOpen, "Shift+F10 without a selection opens the folder menu");
            check(Visible(window.OtherFolderMenu).SequenceEqual(["Refresh   F5", "Sort by", "Group by"]), "ZIP folder menu offers no write commands");
            window.OtherFolderMenu.Close();
            check(Equals(files.SelectedItem, zipped), "secondary menu preserves primary selection");

            if (OperatingSystem.IsWindows()) CheckWindowsZipMenu(zip, text);
        }
        finally { window.Close(); dir.Delete(true); }
    }

    [SupportedOSPlatform("windows")]
    static void CheckWindowsZipMenu(string zip, string text)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Marshal.ThrowExceptionForHR(OleInitialize(0));
                try
                {
                    using (var background = WindowsFileMenu.CreateBackground(Path.GetDirectoryName(zip)!, 0, extended: false))
                    {
                        var verbs = Commands(background.Handle).Select(background.Verb).OfType<string>().ToArray();
                        if (!verbs.Contains("properties", StringComparer.OrdinalIgnoreCase))
                            throw new Exception("Windows folder background menu has no Properties command.");
                        if (verbs.Contains("AvaFiles", StringComparer.OrdinalIgnoreCase))
                            throw new Exception("Windows folder background menu still offers Open in Ava Files.");
                    }
                    using var selection = WindowsFileMenu.Create([zip, text], extended: false);
                    using var archive = WindowsFileMenu.Create([zip], extended: false);
                    var ids = Commands(archive.Handle).ToArray();
                    if (ids.Length == 0) throw new Exception("Windows ZIP menu contains no shell commands.");
                    int extract = ids.FirstOrDefault(id => archive.Verb(id) == "SevenZipExtractHere");
                    if (extract == 0)
                    {
                        Console.WriteLine("Windows ZIP menu opened. The installed shell menu does not offer 7-Zip Extract Here.");
                        return;
                    }
                    archive.Invoke(extract, 0, default);
                    string marker = Path.Combine(Path.GetDirectoryName(zip)!, "marker.txt");
                    bool Extracted()
                    {
                        try { return File.ReadAllText(marker) == "extracted by the Windows shell extension"; }
                        catch (IOException) { return false; }
                    }
                    if (!SpinWait.SpinUntil(Extracted, TimeSpan.FromSeconds(20)))
                        throw new Exception("7-Zip Extract Here did not produce the expected file beside the ZIP.");
                    Console.WriteLine("Verified 7-Zip Extract Here through the installed shell extension.");
                }
                finally { OleUninitialize(); }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("Windows shell menu check failed.", failure);
    }

    static IEnumerable<int> Commands(nint menu)
    {
        for (int i = 0; i < GetMenuItemCount(menu); i++)
        {
            nint child = GetSubMenu(menu, i);
            if (child != 0)
            {
                foreach (int id in Commands(child)) yield return id;
            }
            else
            {
                int id = GetMenuItemID(menu, i);
                if (id > 0) yield return id;
            }
        }
    }

    [DllImport("ole32.dll")] static extern int OleInitialize(nint reserved);
    [DllImport("ole32.dll")] static extern void OleUninitialize();
    [DllImport("user32.dll")] static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll")] static extern nint GetSubMenu(nint menu, int position);
    [DllImport("user32.dll")] static extern int GetMenuItemID(nint menu, int position);
}
