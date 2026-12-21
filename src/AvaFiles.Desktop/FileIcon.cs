using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AvaFiles.Desktop;

public sealed class FileIcon : Image
{
    static readonly Geometry FolderIcon = Geometry.Parse("M2,5 L9,5 11,7 22,7 22,10 6,10 3,18 2,18 Z M7,12 L24,12 20,20 4,20 Z");
    static readonly Geometry DocumentIcon = Geometry.Parse("M5,2 L14,2 20,8 20,22 5,22 Z M7,4 L7,20 18,20 18,10 13,10 13,4 Z M15,5 L15,8 18,8 Z");
    static readonly DrawingImage Folder = Draw(FolderIcon, "#E2BC79");
    static readonly DrawingImage Document = Draw(DocumentIcon, "#8EBFC1");
    static readonly DrawingImage Code = Draw(Geometry.Parse("M6,2 0,8 6,14 8,12 4,8 8,4 Z M14,2 20,8 14,14 12,12 16,8 12,4 Z"), "#489BE8");
    static readonly DrawingImage Picture = Draw(Geometry.Parse("M0,1 H18 V15 H0 Z M2,3 V12 L7,7 10,10 12,8 16,12 V3 Z M12,4 H15 V7 H12 Z"), "#30AF91");
    static readonly DrawingImage Video = Draw(Geometry.Parse("M0,1 H18 V15 H0 Z M6,4 V12 L13,8 Z"), "#AA79E7");
    static readonly DrawingImage Archive = Draw(Geometry.Parse("M1,1 H17 V5 H1 Z M2,6 H16 V16 H2 Z M6,8 V10 H12 V8 Z"), "#E5A33B");
    static readonly DrawingImage Pdf = Draw(DocumentIcon, "#F46868");

    static DrawingImage Draw(Geometry shape, string color) =>
        new()
        {
            Drawing = new DrawingGroup
            {
                Children =
                {
                    // Hit-test the hollow center of a vector icon just like a bitmap.
                    new GeometryDrawing { Geometry = new RectangleGeometry(shape.Bounds), Brush = Brushes.Transparent },
                    new GeometryDrawing { Geometry = shape, Brush = Brush.Parse(color) }
                }
            }
        };

    // Only realized rows request icons. Share in-flight lookups on the UI thread.
    static readonly Dictionary<string, Task<Bitmap?>> cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim workers = new(3);

    protected override async void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (DataContext is not Entry entry || entry.IsHeading) { Source = null; return; }
        if (entry.Folder) { Source = Folder; return; }
        string ext = Path.GetExtension(entry.Name).ToLowerInvariant();
        Source = ext switch
        {
            ".cs" or ".js" or ".ts" or ".py" or ".cpp" or ".rs" or ".go" or ".json" or ".xml" or ".axaml" => Code,
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".svg" => Picture,
            ".mp4" or ".mov" or ".mkv" or ".avi" or ".webm" => Video,
            ".zip" or ".rar" or ".7z" or ".gz" => Archive,
            ".pdf" => Pdf,
            _ => Document
        };
        if (!OperatingSystem.IsWindows() || ext.Length is 0 or > 32 || ext.IndexOfAny(['\\', '/', ':']) >= 0) return;
        bool executable = ext == ".exe" && !entry.IsRemote && !entry.IsArchiveMember && !entry.FullPath.StartsWith(@"\\");
        string key = executable ? $"{entry.FullPath}|{entry.WriteTime.Ticks}" : ext;
        if (!cache.TryGetValue(key, out var pending))
        {
            if (cache.Count >= 512) cache.Remove(cache.Keys.First());
            cache[key] = pending = Load(executable ? entry.FullPath : "file" + ext, executable);
        }
        if (await pending is { } icon && ReferenceEquals(DataContext, entry)) Source = icon;
    }

    static async Task<Bitmap?> Load(string path, bool executable)
    {
        await workers.WaitAsync();
        try { return await Task.Run(() => WindowsIcon(path, executable)); }
        catch (Exception ex) when (ex is ExternalException or ArgumentException or InvalidOperationException) { return null; }
        finally { workers.Release(); }
    }

    static Bitmap? WindowsIcon(string path, bool executable)
    {
        const uint icon = 0x100, useFileAttributes = 0x10, normal = 0x80;
        if (SHGetFileInfoW(path, normal, out var info, (uint)Marshal.SizeOf<ShellInfo>(),
            icon | (executable ? 0 : useFileAttributes)) == 0 || info.Icon == 0) return null;
        const int size = 32;
        nint dc = 0, dib = 0, previous = 0;
        try
        {
            dc = CreateCompatibleDC(0);
            if (dc == 0) return null;
            // Top-down 32-bit BITMAPINFOHEADER. DrawIconEx writes premultiplied BGRA.
            int[] header = [40, size, -size, (32 << 16) | 1, 0, 0, 0, 0, 0, 0];
            dib = CreateDIBSection(dc, header, 0, out var pixels, 0, 0);
            if (dib == 0) return null;
            previous = SelectObject(dc, dib);
            if (previous == 0 || !DrawIconEx(dc, 0, 0, info.Icon, size, size, 0, 0, 3)) return null;
            GdiFlush();
            return new Bitmap(PixelFormat.Bgra8888, AlphaFormat.Premul, pixels, new(size, size), new Vector(96, 96), size * 4);
        }
        finally
        {
            if (previous != 0) SelectObject(dc, previous);
            if (dib != 0) DeleteObject(dib);
            if (dc != 0) DeleteDC(dc);
            DestroyIcon(info.Icon);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShellInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint SHGetFileInfoW(string path, uint attributes, out ShellInfo info, uint size, uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);
    [DllImport("user32")] static extern bool DrawIconEx(nint dc, int x, int y, nint icon, int width, int height, uint step, nint brush, uint flags);
    [DllImport("gdi32")] static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32")] static extern nint CreateDIBSection(nint dc, int[] info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32")] static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] static extern bool DeleteDC(nint dc);
    [DllImport("gdi32")] static extern bool GdiFlush();
}
