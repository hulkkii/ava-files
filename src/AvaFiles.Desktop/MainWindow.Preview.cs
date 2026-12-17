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
    CancellationTokenSource? previewRequest;
    int previewVersion;
    RegistryOptions? grammarRegistry;
    TextMate.Installation? highlighting;
    string? installedScope;
    Bitmap? image;
    (string Path, long Bytes, DateTime WriteTime)? loadedSource;
    bool sourceTruncated;
    string sourceFormat = "";
    string ThemeFile => Path.Combine(Path.GetDirectoryName(settings)!, "theme.txt");
    string PreviewPreferenceFile => Path.Combine(Path.GetDirectoryName(settings)!, "preview-pane.txt");
    bool previewEnabled;
    bool previewHiddenInSplit, compactPreviewDismissed;
    bool ShowRememberedPreview => previewEnabled && !previewHiddenInSplit && !compactPreviewDismissed;
    string? explicitPreviewPath;

    sealed record DetachedGitPreview(string Root, GitChange Change, ListBox Source, Entry? File);
    DetachedGitPreview? detachedGitPreview;
    GitDiffKind? diffMode;
    string? previewPath;
    bool OtherRemotePreview => Sftp.IsRemote(explicitPreviewPath) && OtherPane.IsVisible && OtherFiles.SelectedItem is Entry e && e.FullPath == explicitPreviewPath;
    bool HasPreviewSelection => OtherRemotePreview || detachedGitPreview != null || Files.SelectedItems?.Count == 1;
    Entry? PreviewEntry => OtherRemotePreview ? OtherFiles.SelectedItem as Entry : detachedGitPreview is { } detached ? detached.File :
        Files.SelectedItems?.Count == 1 ? Files.SelectedItem as Entry : null;
    static Entry? GitDiffEntry(ListBox source) => source.SelectedItems?.Count == 1 &&
        source.SelectedItem is Entry { Folder: false, GitRoot: not null, Git: not null } entry ? entry : null;

    void OpenSelectedGitDiff(bool other)
    {
        var source = other ? OtherFiles : Files;
        if (GitDiffEntry(source) is { GitRoot: { } root, Git: { } change })
            ShowGitDiff(root, change, source);
        else Status.Text = "Select a file with Git changes.";
    }

    void ShowGitDiff(string root, GitChange change, ListBox? source = null, Entry? previewFile = null)
    {
        var file = previewFile ?? (source?.SelectedItems?.Count == 1 && source.SelectedItem is Entry { Folder: false } entry &&
            entry.FullPath == change.Path ? entry : null);
        detachedGitPreview = source == Files && file != null && file.Git == change && file.GitRoot == root ? null :
            new(root, change, source ?? (OtherPane.IsKeyboardFocusWithin ? OtherFiles : Files), file);
        previewPath = change.Path;
        diffMode = DefaultDiffMode(change);
        explicitPreviewPath = change.Path;
        UpdateInspector();
        if (DiffPreviewMode.IsEffectivelyVisible) DiffPreviewMode.Focus();
        else if (GitDiffKinds.IsEffectivelyVisible) (diffMode == GitDiffKind.Staged ? StagedDiffMode : UnstagedDiffMode).Focus();
        else ExpandPreview.Focus();
    }

    void DismissDetachedGitPreview()
    {
        if (detachedGitPreview != null) DismissExplicitPreview();
    }

    void DismissExplicitPreview()
    {
        detachedGitPreview = null;
        diffMode = null;
        explicitPreviewPath = null;
        UpdateInspector();
    }

    void SelectPreviewMode(object? sender, RoutedEventArgs e)
    {
        var change = detachedGitPreview?.Change ?? (Files.SelectedItem as Entry)?.Git;
        if (change == null) return;
        if (sender == FilePreviewMode) diffMode = null;
        else if (sender == StagedDiffMode) diffMode = GitDiffKind.Staged;
        else if (sender == UnstagedDiffMode) diffMode = GitDiffKind.Unstaged;
        else diffMode ??= DefaultDiffMode(change);
        UpdateInspector();
    }

    static GitDiffKind DefaultDiffMode(GitChange change) =>
        GitDiff.HasUnstaged(change) ? GitDiffKind.Unstaged : GitDiffKind.Staged;

    bool expanded;
    void ToggleExpanded(object? sender, RoutedEventArgs e)
    {
        if (!Inspector.IsVisible || !HasPreviewSelection) return;
        expanded = !expanded;
        LayoutPreview();
        if (expanded && HasFolderTree) FocusFolderTree();
        else if (expanded && MarkdownView.IsVisible) MarkdownView.Focus();
        else if (expanded && HtmlHost.IsVisible) htmlView?.Focus();
        else if (expanded && CodeView.IsVisible) CodeView.TextArea.Focus();
        else if (expanded && FileDetails.IsVisible) DetailsType.Focus();
        else if (expanded) ExpandPreview.Focus();
        else FocusSelectedRow();
    }

    void FocusPreviewClick(object? sender, RoutedEventArgs e) => FocusPreview();
    void FocusPreview()
    {
        if (!Inspector.IsVisible || !HasPreviewSelection) return;
        if (CodeView.IsKeyboardFocusWithin || MarkdownView.IsKeyboardFocusWithin || HtmlHost.IsKeyboardFocusWithin ||
            FolderContents.IsKeyboardFocusWithin || FileDetails.IsKeyboardFocusWithin || ExpandPreview.IsFocused) { FocusSelectedRow(); return; }
        if (HasFolderTree) FocusFolderTree();
        else if (MarkdownView.IsVisible) MarkdownView.Focus();
        else if (HtmlHost.IsVisible) htmlView?.Focus();
        else if (CodeView.IsVisible) CodeView.TextArea.Focus();
        else if (FileDetails.IsVisible) DetailsType.Focus();
        else ExpandPreview.Focus();
    }

    void LeavePreview()
    {
        if (CodeView.IsKeyboardFocusWithin && CodeView.SelectionLength > 0) { CodeView.Select(CodeView.CaretOffset,0); return; }
        FocusSelectedRow();
        if (detachedGitPreview != null || !ShowRememberedPreview && explicitPreviewPath != null)
            DismissExplicitPreview();
    }

    void DismissCompactPreview()
    {
        compactPreviewDismissed = true;
        DismissExplicitPreview();
    }

    void FocusSelectedRow(ListBox? source = null)
    {
        source ??= detachedGitPreview?.Source ?? (OtherRemotePreview ? OtherFiles : Files);
        if (source.SelectedIndex >= 0 && source.ContainerFromIndex(source.SelectedIndex) is Control row) row.Focus();
        else source.Focus();
    }

    void PreviousPreview(object? sender, RoutedEventArgs e) => StepPreview(-1);
    void NextPreview(object? sender, RoutedEventArgs e) => StepPreview(1);
    void StepPreview(int direction)
    {
        int index = Files.SelectedIndex;
        // Group headings are not files; step over them.
        for (int next = index + direction; next >= 0 && next < Files.ItemCount; next += direction)
            if (Files.Items[next] is not Entry { IsHeading: true }) { index = next; break; }
        if (index < 0) return;
        Files.SelectedIndex = index;
        Files.ScrollIntoView(index);
        FocusSelectedRow();
    }

    void LayoutPreview()
    {
        if (!Inspector.IsVisible) expanded = false;
        Listing.IsVisible = !expanded;
        Grid.SetColumnSpan(AddressHost, expanded ? 2 : 1);
        Sidebar.IsVisible = !expanded && !(OtherPane.IsVisible && Bounds.Width < 1100);
        bool overlay = (compactLayout || OtherPane.IsVisible) && !expanded;
        DrawerNav.IsVisible = !OtherRemotePreview && compactLayout && Inspector.IsVisible && Files.SelectedItems?.Count == 1 && detachedGitPreview == null;
        var (position, total) = FilePosition();
        DrawerPosition.Text = $"{position + 1:N0} of {total:N0}";
        PrevItem.IsEnabled = position > 0;
        NextItem.IsEnabled = position < total - 1;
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
        if (colon >= 0 && (value[..colon].Equals(PreviewName.Text, StringComparison.OrdinalIgnoreCase) ||
                          value[..colon].Equals(previewPath, StringComparison.OrdinalIgnoreCase))) value = value[(colon + 1)..];
        if (!int.TryParse(value, out int line) || line < 1 || line > CodeView.Document.LineCount)
        { Status.Text = $"Enter a line between 1 and {CodeView.Document.LineCount:N0}."; return; }
        CodeView.Select(CodeView.Document.GetLineByNumber(line).Offset, 0);
        CodeView.ScrollToLine(line);
        CodeView.TextArea.Focus();
    }

    bool wrapCode;
    void OpenExternal(object? sender, RoutedEventArgs e)
    {
        if (detachedGitPreview is { } detached)
        {
            if (detached.File is not { } file) return;
            if (detached.Source != OtherFiles) OpenEntry(file);
            else if ((OtherFiles.SelectedItem as Entry)?.FullPath == file.FullPath) OpenOther();
            return;
        }
        OpenSelected();
    }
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

    void LoadPreviewPreference()
    {
        try { previewEnabled = File.Exists(PreviewPreferenceFile) && File.ReadAllText(PreviewPreferenceFile).Trim() == "open"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        InspectorToggle.IsChecked = previewEnabled;
    }

    void TogglePreview()
    {
        InspectorToggle.IsChecked = !Inspector.IsVisible;
        InspectorToggled(this, new());
    }

    void InspectorToggled(object? sender, RoutedEventArgs e)
    {
        bool returnToSelection = compactLayout || Inspector.IsKeyboardFocusWithin;
        var source = detachedGitPreview?.Source ?? (OtherRemotePreview ? OtherFiles : Files);
        previewEnabled = InspectorToggle.IsChecked == true;
        previewHiddenInSplit = compactPreviewDismissed = false;
        explicitPreviewPath = null;
        if (!previewEnabled && detachedGitPreview != null) DismissDetachedGitPreview();
        else UpdateInspector();
        if (returnToSelection) FocusSelectedRow(source);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(PreviewPreferenceFile, previewEnabled ? "open" : "closed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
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
        ApplyTerminalTheme();
        LightTheme.IsChecked = light;
        DarkTheme.IsChecked = !light;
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
        previewRequest?.Cancel();
        previewRequest = null;
        var detached = detachedGitPreview;
        int selected = Files.SelectedItems?.Count ?? 0;
        var entry = PreviewEntry;
        var change = detached?.Change ?? entry?.Git;
        string? gitRoot = detached?.Root ?? entry?.GitRoot;
        string? path = detached?.Change.Path ?? entry?.FullPath;
        if (explicitPreviewPath != path) explicitPreviewPath = null;
        Inspector.IsVisible = ShowRememberedPreview || explicitPreviewPath != null;
        InspectorToggle.IsChecked = Inspector.IsVisible;
        UpdatePreviewRiverCode();
        ExpandPreview.IsVisible = path != null;
        if (path == null) expanded = false;
        bool zipFile = entry is { Folder: false, IsArchiveMember: false, IsRemote: false } && ArchiveLocation.IsZipFile(entry.FullPath);
        bool keepFolder = detached == null && diffMode == null && Inspector.IsVisible && (entry?.Folder == true || zipFile) &&
            folderPreviewEntry != null && entry?.FullPath == folderPreviewEntry.FullPath;
        if (!keepFolder) ClearFolderTree();
        UpdateSelectionActions();
        FolderPreview.IsVisible = keepFolder;
        LayoutPreview();
        ImageView.Source = null;
        image?.Dispose();
        image = null;
        ImageScroll.IsVisible = CodeView.IsVisible = WrapToggle.IsVisible = false;
        MarkdownView.IsVisible = HtmlHost.IsVisible = RenderToggle.IsVisible = false;
        if (entry == null || !CanPreviewPdf(entry)) ReleasePdf();
        FileDetails.IsVisible = false;
        PreviewText.IsVisible = !keepFolder;
        PreviewText.Text = "";
        PreviewStatus.Text = "";
        if (!Inspector.IsVisible || path == null)
        {
            GitPreviewModes.IsVisible = PreviewFooter.IsVisible = false;
            if (Inspector.IsVisible)
            {
                PreviewName.Text = selected > 1 ? $"{selected:N0} items selected" : results ? "Search results" : ArchiveAwareName(tab.Folder);
                PreviewInfo.Text = "";
                ToolTip.SetTip(PreviewName, null);
                PreviewText.Text = "Select one item to preview.";
            }
            return;
        }

        bool diffAvailable = change != null && gitRoot != null && entry is not ({ Folder: true } or { IsArchiveMember: true });
        if (path != previewPath || !diffAvailable) diffMode = null;
        previewPath = path;
        if (diffMode is { } mode && change != null &&
            (mode == GitDiffKind.Staged ? !GitDiff.HasStaged(change) : !GitDiff.HasUnstaged(change)))
            diffMode = DefaultDiffMode(change);
        AutomationProperties.SetName(CodeView, diffMode == null ? "Read-only file preview" : "Read-only Git diff");
        FilePreviewMode.IsVisible = DiffPreviewMode.IsVisible = entry != null;
        FilePreviewMode.IsChecked = diffMode == null;
        DiffPreviewMode.IsChecked = diffMode != null;
        GitDiffKinds.IsVisible = diffMode != null && change != null && GitDiff.HasStaged(change) && GitDiff.HasUnstaged(change);
        StagedDiffMode.IsChecked = diffMode == GitDiffKind.Staged;
        UnstagedDiffMode.IsChecked = diffMode == GitDiffKind.Unstaged;
        GitPreviewModes.IsVisible = diffAvailable && (entry != null || GitDiffKinds.IsVisible);

        bool openFolder = entry is { Folder: true } && detached == null;
        ExternalOpen.IsVisible = openFolder || entry is { Folder: false, IsArchiveMember: false, IsRemote: false };
        ExternalOpen.Content = openFolder ? "Open folder" : zipFile ? "Browse ZIP" : "Open file";
        ToolTip.SetTip(ExternalOpen, openFolder ? "Open folder (Enter)" : zipFile ? "Browse ZIP contents (Ctrl+Enter)" : "Open in the system-associated application (Ctrl+Enter)");
        WrapToggle.Content = "Wrap";
        WrapToggle.IsChecked = wrapCode;
        PreviewName.Text = entry?.Name ?? Path.GetFileName(path);
        PreviewInfo.Text = entry is { Folder: true } ? "Folder" : entry?.Size ?? "";
        ToolTip.SetTip(PreviewName, entry?.Modified is { Length: > 0 } modified
            ? $"{path}\nModified {modified}" : path);
        RevealButton.IsVisible = detached == null && results;
        PreviewFooter.IsVisible = diffMode != null || entry != null || RevealButton.IsVisible;
        if (diffMode is { } kind && change != null && gitRoot != null)
        {
            await LoadGitPreview(gitRoot, change, kind, version);
            return;
        }
        if (entry == null) return;
        if (entry.IsRemote && entry.Folder) { ShowFileDetails(entry, "Remote folder"); return; }
        if (entry.Folder) { await LoadFolderPreview(entry, version); return; }
        if (zipFile) { await LoadFolderPreview(entry, version); return; }
        if (entry.IsDocumentMatch)
        {
            PreviewStatus.Text = "Document match · Everything";
            PreviewText.Text = "Open the file to read the document. Everything reports file-level matches.";
            return;
        }
        string extension = Path.GetExtension(entry.Name);
        string? detailsType = extension.ToLowerInvariant() switch
        {
            ".exe" => "Application",
            ".dll" => "Dynamic-link library",
            ".msi" or ".msix" or ".msixbundle" => "Windows installer",
            ".7z" => "7-Zip archive",
            ".rar" => "RAR archive",
            ".gz" => "Gzip archive",
            ".pdf" => "PDF document",
            _ => null
        };
        if (!entry.IsRemote && CanPreviewPdf(entry))
        {
            try { ShowPdf(entry); return; }
            catch (PlatformNotSupportedException) { }
        }
        if (detailsType != null) { ShowFileDetails(entry, detailsType); return; }
        PreviewText.Text = "Loading preview…";
        using var request = entry.IsArchiveMember || entry.IsRemote ? new CancellationTokenSource() : null;
        previewRequest = request;
        var token = request?.Token ?? CancellationToken.None;
        try
        {
            if (entry.Bytes == 0) { PreviewText.Text = "Empty file"; return; }
            bool raster = extension.ToLowerInvariant() is ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp";
            if (raster && entry.Bytes <= ImagePreviewLimit)
            {
                var data = entry.IsRemote ? await RemotePrefix(entry, ImagePreviewLimit, token) : null;
                var decoded = await Task.Run(() => data != null ? DecodePreviewImage(() => new MemoryStream(data, false)) : entry.IsArchiveMember ? ReadArchiveImage(entry.FullPath, token) :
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
                var data = entry.IsRemote ? await RemotePrefix(entry, PreviewLimit, token) : null;
                var (text, clipped, format) = await Task.Run(() => data != null ? DecodePreviewText(data, data.Length, entry.Bytes > data.Length) : entry.IsArchiveMember ? ReadArchiveTextPreview(entry.FullPath, token) :
                    ReadPreview(entry.FullPath), token);
                if (version != previewVersion) return;
                if (text == null) { ShowFileDetails(entry, entry.FileType); return; }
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
                int matchStart = entry.SnippetStart + entry.Prefix.Length;
                if (matchStart + entry.MatchLength <= content.Length &&
                    content.AsSpan(entry.SnippetStart).StartsWith(entry.Snippet, StringComparison.Ordinal))
                { start += matchStart; length = entry.MatchLength; }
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
            if (IsRenderable(extension, out _)) ShowRenderablePreview(extension, entry.Line.HasValue);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (version == previewVersion) { CodeView.IsVisible = WrapToggle.IsVisible = false; PreviewText.IsVisible = true; PreviewText.Text = ex.Message; }
        }
        finally { if (previewRequest == request) previewRequest = null; }
    }

    void ShowFileDetails(Entry entry, string type)
    {
        PreviewInfo.Text = "";
        PreviewText.IsVisible = false;
        DetailsType.Text = type;
        DetailsSize.Text = entry.Size;
        DetailsLocation.Text = ArchiveAwareParent(entry.FullPath);
        DetailsModified.Text = entry.Modified.Length > 0 ? entry.Modified : "—";
        FileDetails.IsVisible = true;
    }

    async Task LoadGitPreview(string root, GitChange change, GitDiffKind kind, int version)
    {
        string label = kind == GitDiffKind.Staged ? "Staged" : change.WorkTree == '?' ? "Untracked" : "Unstaged";
        PreviewText.Text = "Loading Git diff…";
        PreviewStatus.Text = label + " · Git diff";
        using var request = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        previewRequest = request;
        try
        {
            string text = await GitDiff.ReadAsync(root, change, kind, request.Token);
            if (version != previewVersion) return;
            if (text.Length == 0) { PreviewText.Text = "No diff for this file."; return; }
            loadedSource = null;
            CodeView.Document = new AvaloniaEdit.Document.TextDocument(text);
            ConfigureGrammar(".diff", text);
            CodeView.Select(0, 0);
            CodeView.ScrollToHome();
            CodeView.IsVisible = WrapToggle.IsVisible = true;
            PreviewText.IsVisible = false;
        }
        catch (OperationCanceledException) { if (version == previewVersion) PreviewText.Text = "Git diff timed out."; }
        catch (IOException ex) { if (version == previewVersion) PreviewText.Text = ex.Message; }
        finally { if (previewRequest == request) previewRequest = null; }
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
