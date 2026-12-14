using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    int rowHeight = 25;
    string DensityFile => Path.Combine(Path.GetDirectoryName(settings)!, "row-height.txt");
    void LoadDensity()
    {
        try
        {
            if (File.Exists(DensityFile) && int.TryParse(File.ReadAllText(DensityFile), out int saved) && saved is 22 or 25 or 28)
                rowHeight = saved;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        ApplyDensity();
    }
    void ApplyDensity()
    {
        Resources["FileRowHeight"] = (double)rowHeight;
        Rows22.IsChecked = rowHeight == 22;
        Rows25.IsChecked = rowHeight == 25;
        Rows28.IsChecked = rowHeight == 28;
        UpdateViewSummary();
    }

    void UpdateViewSummary()
    {
        string density = rowHeight switch { 22 => "Compact", 28 => "Comfortable", _ => "Default" };
        ViewSummary.Text = density;
        ToolTip.SetTip(ViewButton, $"View options · River {(LightTheme.IsChecked ? "light" : "dark")} theme{(AppliedMaterial == WindowTransparencyLevel.Mica ? " · Mica" : AppliedMaterial == WindowTransparencyLevel.AcrylicBlur ? " · Acrylic" : "")} · {density} rows ({rowHeight} px)");
    }

    void ChooseDensity(object? sender, RoutedEventArgs e)
    {
        rowHeight = sender == Rows22 ? 22 : sender == Rows28 ? 28 : 25;
        ApplyDensity();
        try { Directory.CreateDirectory(Path.GetDirectoryName(settings)!); File.WriteAllText(DensityFile, rowHeight.ToString()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void FilterToggleClick(object? sender, RoutedEventArgs e) => FilterPanel.IsVisible = FilterToggle.IsChecked == true;

    void InitializeSearchFilters()
    {
        Hidden.IsCheckedChanged += (_, _) => _ = RefreshOther();
        foreach (var filter in new[] { MatchCase, UseRegex, Hidden, LargeFiles, IncludeIgnored })
            filter.IsCheckedChanged += (_, _) => UpdateFilterLabels();
        RepoScope.IsCheckedChanged += (_, _) =>
        {
            if (RepoScope.IsChecked == true) ChangedScope.IsChecked = false;
            UpdateFilterLabels();
        };
        ChangedScope.IsCheckedChanged += (_, _) =>
        {
            if (ChangedScope.IsChecked == true) RepoScope.IsChecked = false;
            UpdateFilterLabels();
        };
        Glob.TextChanged += (_, _) => UpdateFilterLabels();
        // Changing the mode or a filter while results show stops a running search and searches again. Several changes
        // at once (Clear all, or Repo root turning Changed files off) run one search.
        Mode.SelectionChanged += (_, _) => QueueFilterSearch();
        foreach (var filter in new[] { MatchCase, UseRegex, LargeFiles, IncludeIgnored, RepoScope, ChangedScope })
            filter.IsCheckedChanged += (_, _) => QueueFilterSearch();
    }

    bool filterSearchQueued;

    void QueueFilterSearch()
    {
        if (!results || string.IsNullOrEmpty(Query.Text) || filterSearchQueued) return;
        filterSearchQueued = true;
        // A command that changes a filter and then searches, such as a chip, clears the flag so this one doesn't repeat it.
        Avalonia.Threading.Dispatcher.UIThread.Post(async () =>
        {
            if (!filterSearchQueued) return;
            await Search();
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    void UpdateFilterLabels()
    {
        ActiveFilters.Children.Clear();
        if (RepoScope.IsChecked == true) Chip("Repo root", () => RepoScope.IsChecked = false);
        if (ChangedScope.IsChecked == true) Chip("Changed files", () => ChangedScope.IsChecked = false);
        if (IncludeIgnored.IsChecked == true) Chip("Include ignored", () => IncludeIgnored.IsChecked = false);
        if (MatchCase.IsChecked == true) Chip("Case sensitive", () => MatchCase.IsChecked = false);
        if (UseRegex.IsChecked == true) Chip("Regex", () => UseRegex.IsChecked = false);
        if (Hidden.IsChecked == true) Chip("Hidden files", () => Hidden.IsChecked = false);
        if (LargeFiles.IsChecked == true) Chip("Large files", () => LargeFiles.IsChecked = false);
        if (!string.IsNullOrWhiteSpace(Glob.Text) && Glob.Text != "*") Chip(Glob.Text, () => Glob.Text = "");
        string placeholder = ChangedScope.IsChecked == true ? "Search changed files" : "Search this folder";
        Query.PlaceholderText = placeholder + "…";
        ToolTip.SetTip(Query, placeholder + " (Ctrl+F)");
        int count = ActiveFilters.Children.Count;
        FilterLabel.Text = count == 0 ? "Filters" : $"Filters ({count})";
        if (count > 1) Chip("Clear all", () =>
        {
            MatchCase.IsChecked = UseRegex.IsChecked = Hidden.IsChecked = LargeFiles.IsChecked =
                RepoScope.IsChecked = ChangedScope.IsChecked = IncludeIgnored.IsChecked = false;
            Glob.Text = "";
        });
        // While results show, a search inside a Git worktree says that it follows .gitignore. A click turns that off.
        if (results && IncludeIgnored.IsChecked != true && ChangedScope.IsChecked != true && InRepository(tab.Folder))
        {
            Chip("Respects .gitignore", () => IncludeIgnored.IsChecked = true,
                "The search skips files that .gitignore excludes. Click to include them.");
            var info = ActiveFilters.Children[^1];
            ActiveFilters.Children.Remove(info);
            ActiveFilters.Children.Insert(0, info);
        }
    }

    (string Folder, bool Repository) repositoryCheck;

    /// <summary>Whether the folder is in a Git worktree. The answer is kept for the last folder asked.</summary>
    bool InRepository(string folder)
    {
        if (repositoryCheck.Folder != folder)
            repositoryCheck = (folder, !ArchiveLocation.IsArchiveLocation(folder) && RepositoryFiles.FindRoot(folder) != null);
        return repositoryCheck.Repository;
    }

    /// <summary>A filter chip. One with a description is an option to turn on rather than an active filter to remove.</summary>
    void Chip(string label, Action clear, string? turnOn = null)
    {
        var chip = new Button
        {
            Content = turnOn == null ? $"{label}   ×" : label,
            Classes = { turnOn == null ? "active" : "quiet" },
            MinHeight = 22,
            Padding = new Avalonia.Thickness(7, 1),
            Margin = new Avalonia.Thickness(0, 0, 4, 4),
            MaxWidth = 210,
            FontSize = 12
        };
        chip.KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Delete) { e.Handled = true; chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); } };
        string description = turnOn ?? (label == "Clear all" ? "Clear all filters" : $"Remove {label}");
        AutomationProperties.SetName(chip, description);
        ToolTip.SetTip(chip, description);
        chip.Click += async (_, _) =>
        {
            bool focused = chip.IsKeyboardFocusWithin;
            clear();
            if (focused) Query.Focus();
            if (results) await Search();
            else if (label is "Hidden files" or "Clear all") await Browse(tab.Folder);
        };
        ActiveFilters.Children.Add(chip);
    }

    void ResetSearchFeedback()
    {
        ErrorBox.IsVisible = RecoverButton.IsVisible = RecoveryHint.IsVisible = false;
        EmptyMessage.Text = "";
        EverythingCoverageText.IsVisible = false;
        SkippedRepositories.IsVisible = IgnoredNotice.IsVisible = false;
        Query.ClearValue(BorderBrushProperty);
        UpdateFilterLabels();
    }

    /// <summary>Says how many Git-ignored files and folders a search with results left out, and offers to include them.</summary>
    void ShowIgnored(SearchOptions options, SearchCoverage coverage)
    {
        int count = coverage.IgnoredEntries;
        IgnoredNotice.IsVisible = count > 0 && rows.Count > 0 && !options.IncludeIgnored;
        if (!IgnoredNotice.IsVisible) return;
        IgnoredNoticeText.Text = $"Skipped {IgnoredSummary(coverage)} that .gitignore excludes";
        ToolTip.SetTip(IgnoredNoticeText, string.Join("\n", coverage.IgnoredExamples) + (count > coverage.IgnoredExamples.Count ? "\n…" : ""));
    }

    /// <summary>"3 ignored items: bin, obj, release" with up to three names.</summary>
    static string IgnoredSummary(SearchCoverage coverage)
    {
        int count = coverage.IgnoredEntries;
        string names = string.Join(", ", coverage.IgnoredExamples.Select(Path.GetFileName));
        return $"{count:N0} {(count == 1 ? "item" : "items")} ({names}{(count > coverage.IgnoredExamples.Count ? ", …" : "")})";
    }

    async void IncludeIgnoredClick(object? sender, RoutedEventArgs e)
    {
        IncludeIgnored.IsChecked = true;
        Query.Focus();
        await Search();
    }

    void ShowNoMatches(SearchOptions options, SearchCoverage coverage, bool changedOnly)
    {
        EmptyMessage.Text = $"No matches for “{options.Query}”";
        string scope = ArchiveAwareName(options.Root);
        string searched = changedOnly ? $"changed files in {scope}" : $"{scope} and its subfolders";
        bool pattern = options.Glob != "*";
        RecoveryHint.Text = pattern ? $"Searched {searched} for {options.Glob}." :
            $"Searched {searched} by {(options.AlsoNames ? "file name and contents" : options.Contents ? "file contents" : "file name")}.";
        var details = new List<string>();
        if (options.Contents) details.Add($"{coverage.OpenedFiles:N0} files opened");
        if (coverage.LargeFilesSkipped > 0) details.Add($"{coverage.LargeFilesSkipped:N0} over 16 MiB skipped");
        if (coverage.UnreadableEntries > 0) details.Add($"{coverage.UnreadableEntries:N0} inaccessible entries");
        if (coverage.IncompleteFiles > 0) details.Add($"{coverage.IncompleteFiles:N0} binary or unreadable files");
        if (coverage.LongLines > 0) details.Add($"{coverage.LongLines:N0} oversized lines");
        if (coverage.RegexTimeouts > 0) details.Add($"{coverage.RegexTimeouts:N0} regex timeouts");
        bool ignored = coverage.IgnoredEntries > 0 && !options.IncludeIgnored;
        if (ignored) RecoveryHint.Text += $"\nSkipped {IgnoredSummary(coverage)} that .gitignore excludes.";
        if (details.Count > 0) RecoveryHint.Text += "\n" + string.Join("  ·  ", details);
        RecoverButton.Content = ignored ? "Include ignored files" : pattern ? "Search all file types" : coverage.LargeFilesSkipped > 0 ? "Include large files" : options.MatchCase || options.Regex ? "Try a plain text search" : "Edit search";
        RecoveryHint.IsVisible = RecoverButton.IsVisible = true;
    }

    /// <summary>Repositories the user chose to search without ignore rules after Git refused to read them. Kept for this window.</summary>
    readonly HashSet<string> unfilteredRepositories = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    IReadOnlyList<SkippedRepository> skippedRepositories = [];

    /// <summary>Names the nested repositories a search skipped, and offers to search them without their ignore rules.</summary>
    void ShowSkippedRepositories(IReadOnlyList<SkippedRepository> skipped)
    {
        skippedRepositories = skipped;
        SkippedRepositories.IsVisible = skipped.Count > 0;
        if (skipped.Count == 0) return;
        string Name(SkippedRepository repo) => $"“{Path.GetFileName(repo.Path)}”";
        SkippedRepositoriesText.Text = skipped.Count == 1
            ? $"Skipped {Name(skipped[0])} · {skipped[0].Reason.Replace($"Git blocked access to {Name(skipped[0])} because a", "a").Replace($"ignore rules for {Name(skipped[0])}", "its ignore rules").TrimEnd('.')}"
            : $"Skipped {skipped.Count} repositories Git could not read: {string.Join(", ", skipped.Take(3).Select(Name))}{(skipped.Count > 3 ? "…" : "")}";
        ToolTip.SetTip(SkippedRepositoriesText, string.Join("\n", skipped.Select(repo => $"{repo.Path} · {repo.Reason}")));
        string label = skipped.Count == 1 ? $"Search {Name(skipped[0])} too" : "Search them too";
        SearchSkippedRepositories.Content = label;
        AutomationProperties.SetName(SearchSkippedRepositories, label);
        ToolTip.SetTip(SearchSkippedRepositories, "Search these repositories without their Git ignore rules. Ignored folders such as build output are included.");
    }

    async void SearchSkippedRepositoriesClick(object? sender, RoutedEventArgs e)
    {
        foreach (var repo in skippedRepositories) unfilteredRepositories.Add(repo.Path);
        Query.Focus();
        await Search();
    }

    async void Recover(object? sender, RoutedEventArgs e)
    {
        if (RecoverButton.Content as string == "Search all file types") Glob.Text = "";
        else if (RecoverButton.Content as string == "Include large files") LargeFiles.IsChecked = true;
        else if (RecoverButton.Content as string == "Include ignored files")
        {
            IncludeIgnored.IsChecked = true;
            Query.Focus();
        }
        else if (RecoverButton.Content as string == "Try a plain text search") { MatchCase.IsChecked = UseRegex.IsChecked = false; }
        else { Query.Focus(); Query.SelectAll(); return; }
        await Search();
    }

    async void LiteralSearch(object? sender, RoutedEventArgs e)
    {
        UseRegex.IsChecked = false;
        await Search();
    }
}
