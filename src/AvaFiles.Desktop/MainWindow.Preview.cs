using System.Text;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using SkiaSharp;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaloniaEdit.TextMate;
using TextMateSharp.Grammars;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    const int PreviewLimit = 256 * 1024;
    const int ImagePreviewLimit = 32 * 1024 * 1024;
    CancellationTokenSource? archivePreview;
    int previewVersion;
    RegistryOptions? grammarRegistry;
    TextMate.Installation? highlighting;
    string? installedScope;
    Bitmap? image;
    (string Path, long Bytes, DateTime WriteTime)? loadedSource;
    bool sourceTruncated;
    string sourceFormat = "";
    string ThemeFile => Path.Combine(Path.GetDirectoryName(settings)!, "theme.txt");

    bool expanded;
    void ToggleExpanded(object? sender, RoutedEventArgs e)
    {
        if (Files.SelectedItems?.Count != 1) return;
        expanded = !expanded;
        if (expanded && !Inspector.IsVisible)
        {
            InspectorToggle.IsChecked = true;
            UpdateInspector();
        }
        LayoutPreview();
        if (expanded && CodeView.IsVisible) CodeView.TextArea.Focus();
        else if (!expanded) Files.Focus();
    }

    void FocusCodeClick(object? sender, RoutedEventArgs e) => FocusPreview();
    void FocusPreview()
    {
        if (CodeView.IsKeyboardFocusWithin) { FocusSelectedRow(); return; }
        if (!Inspector.IsVisible && Files.SelectedItem != null)
        {
            InspectorToggle.IsChecked = true;
            UpdateInspector();
        }
        if (CodeView.IsVisible) CodeView.TextArea.Focus();
        else ExpandPreview.Focus();
    }

    void LeavePreview()
    {
        if (CodeView.IsKeyboardFocusWithin && CodeView.SelectionLength > 0) { CodeView.Select(CodeView.CaretOffset,0); return; }
        FocusSelectedRow();
    }

    void FocusSelectedRow()
    {
        if (Files.SelectedIndex >= 0 && Files.ContainerFromIndex(Files.SelectedIndex) is Control row) row.Focus();
        else Files.Focus();
    }

    void PreviousPreview(object? sender, RoutedEventArgs e) => StepPreview(-1);
    void NextPreview(object? sender, RoutedEventArgs e) => StepPreview(1);
    void StepPreview(int direction)
    {
        if (Files.ItemCount == 0) return;
        Files.SelectedIndex = Math.Clamp(Files.SelectedIndex + direction, 0, Files.ItemCount - 1);
        Files.ScrollIntoView(Files.SelectedIndex);
        FocusSelectedRow();
    }

    void LayoutPreview()
    {
        if (!Inspector.IsVisible) expanded = false;
        Listing.IsVisible = !expanded;
        SelectedMenu.IsVisible = compactLayout;
        SelectionActions.IsVisible = !compactLayout;
        Grid.SetColumnSpan(AddressHost, expanded ? 2 : 1);
        Sidebar.IsVisible = !expanded && !(OtherPane.IsVisible && Bounds.Width < 1100);
        ToolTip.SetTip(InspectorToggle, "F6: focus code or list · Space in list: preview · ↑/↓: next item · Esc: return to row · Pin: keep open on resize · F4: expand");
        bool overlay = (compactLayout || OtherPane.IsVisible) && !expanded;
        DrawerNav.IsVisible = compactLayout && Inspector.IsVisible;
        DrawerPosition.Text = $"{Files.SelectedIndex + 1:N0} of {Files.ItemCount:N0}";
        PrevItem.IsEnabled = Files.SelectedIndex > 0;
        NextItem.IsEnabled = Files.SelectedIndex < Files.ItemCount - 1;
        Inspector.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        Grid.SetColumn(Inspector, (expanded || overlay) ? 0 : 1);
        Grid.SetColumnSpan(Inspector, (expanded || overlay) ? 2 : 1);
        LayoutPaneWidths(overlay);
        ExpandIcon.Data = (Avalonia.Media.Geometry)this.FindResource(expanded ? "IconRestore" : "IconExpand")!;
        AutomationProperties.SetName(ExpandPreview, expanded ? "Restore preview" : "Expand preview");
        ToolTip.SetTip(ExpandPreview, expanded ? "Restore preview (F4 or Esc)" : "Expand preview (F4)");
    }

    async void GoToPreviewLine()
    {
        if (!CodeView.IsVisible) return;
        int version = previewVersion;
        string? value = await Prompt("Go to line", $"Line number (1–{CodeView.Document.LineCount:N0})", CodeView.TextArea.Caret.Line.ToString(), "Go");
        if (version != previewVersion || value == null) return;
        int colon = value.LastIndexOf(':');
        if (colon >= 0 && Files.SelectedItem is Entry current &&
            (value[..colon].Equals(current.Name, StringComparison.OrdinalIgnoreCase) || value[..colon].Equals(current.FullPath, StringComparison.OrdinalIgnoreCase))) value = value[(colon + 1)..];
        if (!int.TryParse(value, out int line) || line < 1 || line > CodeView.Document.LineCount)
        { Status.Text = $"Enter a line between 1 and {CodeView.Document.LineCount:N0}."; return; }
        CodeView.Select(CodeView.Document.GetLineByNumber(line).Offset, 0);
        CodeView.ScrollToLine(line);
        CodeView.TextArea.Focus();
    }

    bool wrapCode;
    void OpenExternal(object? sender, RoutedEventArgs e) => OpenSelected();
    void ToggleWrap(object? sender, RoutedEventArgs e)
    {
        if (ImageScroll.IsVisible && image != null)
        {
            bool actual = WrapToggle.IsChecked == true;
            ImageView.Width = actual ? image.PixelSize.Width : double.NaN;
            ImageView.Height = actual ? image.PixelSize.Height : double.NaN;
            ImageScroll.HorizontalScrollBarVisibility = ImageScroll.VerticalScrollBarVisibility = actual ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
        }
        else CodeView.WordWrap = wrapCode = WrapToggle.IsChecked == true;
    }

    void PinPreviewChanged(object? sender, RoutedEventArgs e)
    {
        bool pinned = PinPreview.IsChecked == true;
        AutomationProperties.SetName(PinPreview, pinned ? "Unpin preview" : "Pin preview");
        ToolTip.SetTip(PinPreview, pinned ? "Pinned: the preview stays open when the window narrows. Click to unpin." : "Pin preview: keep it open when the window narrows");
    }

    void ChooseTheme(object? sender, RoutedEventArgs e)
    {
        bool light = sender == LightTheme;
        if (light == (Application.Current!.RequestedThemeVariant == ThemeVariant.Light)) { LightTheme.IsChecked = light; DarkTheme.IsChecked = !light; return; }
        SetTheme(light);
        UpdateInspector();
        try { Directory.CreateDirectory(Path.GetDirectoryName(settings)!); File.WriteAllText(ThemeFile, light ? "light" : "dark"); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void SetTheme(bool light)
    {
        Application.Current!.RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark;
        LightTheme.IsChecked = light;
        DarkTheme.IsChecked = !light;
        UpdateViewSummary();
        loadedSource = null;
        grammarRegistry = null;
        ReleaseHighlighting();
    }

    void ReleaseHighlighting()
    {
        highlighting?.Dispose();
        highlighting = null;
        installedScope = null;
    }

    void ConfigureGrammar(string extension, string text)
    {
        try
        {
            string? scope = null;
            if (text.Length > 0 && !HasLongLine(text))
            {
                grammarRegistry ??= new RegistryOptions(ActualThemeVariant == ThemeVariant.Light ? ThemeName.LightPlus : ThemeName.DarkPlus);
                var language = grammarRegistry.GetLanguageByExtension(extension.ToLowerInvariant());
                if (language != null) scope = grammarRegistry.GetScopeByLanguageId(language.Id);
            }
            if (scope == installedScope) return;
            ReleaseHighlighting();
            if (scope == null) return;
            highlighting = CodeView.InstallTextMate(grammarRegistry!, exceptionHandler: _ => { });
            highlighting.SetGrammar(scope);
            installedScope = scope;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { ReleaseHighlighting(); }
    }

    static bool HasLongLine(string text)
    {
        foreach (var range in text.AsSpan().Split('\n'))
            if (range.End.Value - range.Start.Value > 16384) return true;
        return false;
    }

    async void UpdateInspector()
    {
        int version = ++previewVersion;
        archivePreview?.Cancel();
        archivePreview = null;
        var entry = Files.SelectedItem as Entry;
        int selected = Files.SelectedItems?.Count ?? 0;
        SelectionBar.IsVisible = selected > 0 && !Selected.Any(item => item.IsArchiveMember);
        SelectionCount.Text = $"{selected} selected";
        SelectedMenu.Content = $"{selected} selected ▾";
        RenameAction.IsEnabled = Selected.Length == 1;
        InspectorToggle.IsEnabled = entry != null && selected == 1;
        Inspector.IsVisible = entry != null && InspectorToggle.IsChecked == true && selected == 1;
        LayoutPreview();
        ImageView.Source = null;
        image?.Dispose();
        image = null;
        ImageScroll.IsVisible = CodeView.IsVisible = WrapToggle.IsVisible = false;
        PreviewText.IsVisible = true;
        PreviewText.Text = "";
        PreviewStatus.Text = "";
        if (!Inspector.IsVisible || entry == null) return;

        bool zipFile = !entry.Folder && !entry.IsArchiveMember && ArchiveLocation.IsZipFile(entry.FullPath);
        ExternalOpen.IsVisible = !entry.Folder && !entry.IsArchiveMember;
        ExternalOpen.Content = zipFile ? "Browse ZIP" : "Open file";
        ToolTip.SetTip(ExternalOpen, zipFile ? "Browse ZIP contents (Ctrl+Enter)" : "Open in the system-associated application (Ctrl+Enter)");
        WrapToggle.Content = "Wrap";
        WrapToggle.IsChecked = wrapCode;
        PreviewName.Text = entry.Name;
        PreviewInfo.Text = entry.Folder && results ? entry.FullPath :
            string.Join("  ·  ", new[] { entry.Folder ? "Folder" : entry.Size, entry.Modified }.Where(value => value.Length > 0));
        ToolTip.SetTip(PreviewName, entry.FullPath);
        RevealButton.IsVisible = results;
        PreviewFooter.IsVisible = !entry.Folder || results;
        if (entry.Folder) { PreviewText.Text = "Open folder to browse its contents."; return; }
        if (zipFile) { PreviewText.Text = "Open ZIP to browse its contents."; return; }
        if (entry.IsDocumentMatch)
        {
            PreviewStatus.Text = "Document match · Everything";
            PreviewText.Text = "Open the file to read the document. Everything reports file-level matches.";
            return;
        }
        PreviewText.Text = "Loading preview…";
        using var request = entry.IsArchiveMember ? new CancellationTokenSource() : null;
        archivePreview = request;
        var token = request?.Token ?? CancellationToken.None;
        try
        {
            if (entry.Bytes == 0) { PreviewText.Text = "Empty file"; return; }
            var extension = Path.GetExtension(entry.Name);
            bool raster = extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp";
            if (raster && entry.Bytes <= ImagePreviewLimit)
            {
                var decoded = await Task.Run(() => entry.IsArchiveMember ? ReadArchiveImage(entry.FullPath, token) :
                    DecodePreviewImage(() => OpenPreview(entry.FullPath)), token);
                if (version != previewVersion) { decoded.Dispose(); return; }
                ImageView.Source = image = decoded;
                ImageScroll.IsVisible = WrapToggle.IsVisible = true;
                WrapToggle.Content = "1:1";
                WrapToggle.IsChecked = false;
                ToggleWrap(this, new());
                PreviewText.IsVisible = false;
                PreviewStatus.Text = $"{decoded.PixelSize.Width} × {decoded.PixelSize.Height} px · {extension.TrimStart('.').ToUpperInvariant()}";
                return;
            }

            var key = (entry.FullPath, entry.Bytes, entry.WriteTime);
            if (loadedSource != key)
            {
                var (text, clipped, format) = await Task.Run(() => entry.IsArchiveMember ? ReadArchiveTextPreview(entry.FullPath, token) :
                    ReadPreview(entry.FullPath), token);
                if (version != previewVersion) return;
                if (text == null) { PreviewText.Text = "Binary file · No text preview"; return; }
                CodeView.Document = new AvaloniaEdit.Document.TextDocument(text);
                ConfigureGrammar(extension, text);
                loadedSource = key;
                sourceTruncated = clipped;
                sourceFormat = format;
            }
            bool truncated = sourceTruncated;
            int line = entry.Line ?? 1;
            if (line > CodeView.Document.LineCount || (truncated && line == CodeView.Document.LineCount && entry.Line.HasValue))
            {
                PreviewText.Text = $"Line {line}\n\n{entry.Snippet}";
                PreviewStatus.Text = "Match beyond the preview limit";
                return;
            }
            CodeView.IsVisible = WrapToggle.IsVisible = true;
            var docLine = CodeView.Document.GetLineByNumber(line);
            int start = docLine.Offset, length = 0;
            if (entry.Line.HasValue)
            {
                string content = CodeView.Document.GetText(docLine);
                int snippetStart = content.IndexOf(entry.Snippet ?? "", StringComparison.Ordinal);
                if (snippetStart >= 0 && entry.Match.Length > 0)
                { start += snippetStart + entry.Prefix.Length; length = entry.Match.Length; }
                else length = docLine.Length;
            }
            CodeView.Select(start, length);
            int column = Math.Max(1, start - docLine.Offset + 1);
            Dispatcher.UIThread.Post(() =>
            {
                if (version != previewVersion || !CodeView.IsVisible) return;
                CodeView.UpdateLayout();
                CodeView.ScrollTo(line, column);
            }, DispatcherPriority.Loaded);
            PreviewText.IsVisible = false;
            PreviewStatus.Text = $"{(entry.Line.HasValue ? $"Line {line}" : $"{CodeView.Document.LineCount:N0} {(CodeView.Document.LineCount == 1 ? "line" : "lines")}")}  ·  {sourceFormat}  ·  read-only{(truncated ? "  ·  first 256 KiB" : "")}";
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version == previewVersion) { CodeView.IsVisible = WrapToggle.IsVisible = false; PreviewText.IsVisible = true; PreviewText.Text = ex.Message; }
        }
        finally { if (archivePreview == request) archivePreview = null; }
    }

    static FileStream OpenPreview(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException("Link · Open the target to preview it.");
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    static Bitmap DecodePreviewImage(Func<Stream> open)
    {
        using var stream = open();
        using var metadata = SKCodec.Create(stream);
        if (metadata == null) throw new IOException("Unsupported image format.");
        var dimensions = metadata.Info;
        if ((long)dimensions.Width * dimensions.Height > 24_000_000) throw new IOException("Image exceeds the 24 megapixel preview limit.");
        using var pixels = open();
        return new Bitmap(pixels);
    }

    static (string? Text, bool Truncated, string Format) ReadPreview(string path)
    {
        using var stream = OpenPreview(path);
        int size = (int)Math.Min(PreviewLimit, stream.Length);
        byte[] bytes = new byte[size];
        int count = stream.ReadAtLeast(bytes, size, false);
        return DecodePreviewText(bytes, count, stream.Length > count);
    }

    static (string? Text, bool Truncated, string Format) DecodePreviewText(byte[] bytes, int count, bool truncated)
    {
        using var reader = new StreamReader(new MemoryStream(bytes, 0, count), Encoding.UTF8, true);
        string text = reader.ReadToEnd();
        if (text.Any(c => char.IsControl(c) && c is not ('\n' or '\t' or '\r' or '\f'))) return (null, truncated, "binary");
        string eol = text.Contains("\r\n") ? "CRLF" : text.Contains('\n') ? "LF" : text.Contains('\r') ? "CR" : "";
        return (text, truncated, (reader.CurrentEncoding.WebName.ToUpperInvariant() + " " + eol).TrimEnd());
    }
}
