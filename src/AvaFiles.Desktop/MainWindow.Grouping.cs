using System.Globalization;
using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Core;

namespace AvaFiles.Desktop;

public enum FileGrouping { None, Modified, Type }

public partial class MainWindow
{
    /// <summary>How a folder is sorted and grouped. Each folder keeps its own; folders without one use the default.</summary>
    internal sealed record FolderView(int Order = 0, bool Descending = false, FileGrouping Grouping = FileGrouping.None)
    {
        // Date groups run newest first unless the listing is sorted oldest first.
        public bool NewestGroupFirst => !(Order == 3 && !Descending);
    }

    static readonly FolderView DefaultView = new();
    static readonly string[] SortNames = ["name", "type", "size", "date modified"];
    static readonly (string Label, FileGrouping Value)[] GroupNames =
        [("Date modified", FileGrouping.Modified), ("Type", FileGrouping.Type), ("(None)", FileGrouping.None)];
    FolderView view = DefaultView, otherView = DefaultView;
    readonly Dictionary<string, FolderView> folderViews = new(FolderKeyComparer.Instance);
    // Collapsed group names per pane. They reset when the pane shows another folder.
    (string Folder, HashSet<string> Names) collapsedPrimary = ("", []), collapsedOther = ("", []);
    string FolderViewsFile => Path.Combine(Path.GetDirectoryName(settings)!, "folder-views.json");

    /// <summary>
    /// Compares folder keys with the filesystem's rules: case-insensitive paths on Windows, and ordinal ZIP member paths,
    /// because a ZIP can hold both Docs and docs.
    /// </summary>
    sealed class FolderKeyComparer : IEqualityComparer<string>
    {
        internal static readonly FolderKeyComparer Instance = new();
        static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        static (string Archive, string Member, bool Zip) Split(string key)
        {
            if (Sftp.IsRemote(key)) return ("", key, false);
            if (!ArchiveLocation.IsArchiveLocation(key)) return (key, "", false);
            var location = ArchiveLocation.Parse(key);
            return (location.ArchivePath, location.MemberPath, true);
        }

        public bool Equals(string? x, string? y)
        {
            if (x == null || y == null) return x == y;
            var (a, b) = (Split(x), Split(y));
            return a.Zip == b.Zip && Paths.Equals(a.Archive, b.Archive) && string.Equals(a.Member, b.Member, StringComparison.Ordinal);
        }

        public int GetHashCode(string key)
        {
            var (archive, member, zip) = Split(key);
            return HashCode.Combine(Paths.GetHashCode(archive), member.GetHashCode(StringComparison.Ordinal), zip);
        }
    }

    void LoadFolderViews()
    {
        try { ReadFolderViews(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        // The toolbar button offers the same Sort by and Group by menus as the folder menu.
        var menus = ListViewMenus(false);
        var flyout = (MenuFlyout)SortButton.Flyout!;
        foreach (var menu in menus) flyout.Items.Add(menu);
        flyout.Opening += (_, _) =>
        {
            UpdateListViewMenus(menus);
            // Search results are always grouped by file.
            menus[1].IsEnabled = !results;
        };
        Files.ContainerPrepared += (_, e) => PrepareRow(Files, e);
        OtherFiles.ContainerPrepared += (_, e) => PrepareRow(OtherFiles, e);
    }

    void ReadFolderViews()
    {
        if (!File.Exists(FolderViewsFile)) return;
        if (JsonSerializer.Deserialize<Dictionary<string, FolderView>>(File.ReadAllText(FolderViewsFile)) is not { } saved) return;
        folderViews.Clear();
        // Skip entries a hand edit left empty, so one bad entry can't stop the app from starting.
        foreach (var (folder, stored) in saved.Where(pair => pair.Value is not null))
            folderViews[folder] = stored with
            {
                Order = Math.Clamp(stored.Order, 0, SortNames.Length - 1),
                Grouping = Enum.IsDefined(stored.Grouping) ? stored.Grouping : FileGrouping.None
            };
    }

    static void PrepareRow(ListBox list, ContainerPreparedEventArgs e)
    {
        var entry = list.Items.Count > e.Index ? list.Items[e.Index] as Entry : null;
        // Keyboard navigation skips heading rows.
        e.Container.Focusable = entry is not { IsHeading: true };
        // A folder row ends at its last column, as in Explorer. The space to its right belongs to the folder:
        // a click there starts a selection rectangle and a right-click opens the folder menu.
        if (list.Name == "Files")
            e.Container.HorizontalAlignment = entry is { ShowsFileRow: true } ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Stretch;
    }

    static string ViewKey(string folder) => Sftp.IsRemote(folder) || ArchiveLocation.IsArchiveLocation(folder) ? folder
        : Path.TrimEndingDirectorySeparator(folder) is { Length: > 0 } trimmed && !trimmed.EndsWith(':') ? trimmed : folder;

    FolderView ViewFor(string folder) => folderViews.TryGetValue(ViewKey(folder), out var saved) ? saved : DefaultView;

    static bool SameFolder(string a, string b) => FolderKeyComparer.Instance.Equals(ViewKey(a), ViewKey(b));

    /// <summary>
    /// Saves one folder's view. Other windows write the same file, so the change is merged into what is on disk now,
    /// under a lock file, and the file is replaced in one step.
    /// </summary>
    void SaveFolderView(string key, FolderView next)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FolderViewsFile)!);
            using var gate = LockFile(FolderViewsFile + ".lock");
            try { ReadFolderViews(); }
            catch (JsonException) { }
            Apply();
            string temp = FolderViewsFile + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(folderViews));
            File.Move(temp, FolderViewsFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Apply();
            Status.Text = ex.Message;
        }
        void Apply() { if (next == DefaultView) folderViews.Remove(key); else folderViews[key] = next; }
    }

    static FileStream LockFile(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) when (attempt < 40) { Thread.Sleep(25); }
        }
    }

    /// <summary>Saves the view for the folder a pane shows and applies it to every pane showing that folder.</summary>
    async void SetView(bool other, FolderView next)
    {
        if ((other ? otherFolder : tab.Folder) is not { } folder) return;
        string key = ViewKey(folder);
        SaveFolderView(key, next);
        // A secondary pane that is still loading picks up the newest view when its read completes.
        if (OtherReady && SameFolder(otherFolder!, key)) { otherView = next; _ = RefreshOther(); }
        if (!SameFolder(tab.Folder, key)) return;
        view = next;
        UpdateFileSortIndicator();
        if (!results) await Browse(tab.Folder);
        // Names-and-contents results keep their File names and Contents order.
        else if (!searching && nameResults == null)
        {
            // Keep collapsed matches hidden and the list used by folding and F3 bound to the view.
            var sorted = SortEntries(visibleHits, view);
            visibleHits.Clear();
            visibleHits.AddRange(sorted);
        }
    }

    void SortBy(bool other, int field)
    {
        var current = other ? otherView : view;
        // Size and date start with the largest and newest, the way Explorer does.
        SetView(other, current with { Order = field, Descending = field == current.Order ? current.Descending : field is 2 or 3 });
    }

    HashSet<string> CollapsedSections(bool other, string folder)
    {
        var (owner, names) = other ? collapsedOther : collapsedPrimary;
        return owner == folder ? [.. names] : [];
    }

    /// <summary>Inserts group headings into a sorted listing. Runs off the UI thread with the options read beforehand.</summary>
    static IList<Entry> GroupEntries(List<Entry> sorted, FolderView view, HashSet<string> collapsed)
    {
        if (view.Grouping == FileGrouping.None || sorted.Count == 0) return sorted;
        var now = DateTime.Now;
        var firstDay = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
        var groups = view.Grouping == FileGrouping.Modified
            ? sorted.GroupBy(e => ModifiedPeriod.Of(e.WriteTime, now, firstDay))
                .OrderBy(g => view.NewestGroupFirst ? g.Key : -g.Key).Select(g => (ModifiedPeriod.Names[g.Key], g.ToList()))
            : sorted.GroupBy(e => e.FileType, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.First().Folder ? 0 : 1).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => (g.Key, g.ToList()));
        var listing = new AvaloniaList<Entry>();
        foreach (var (name, members) in groups)
        {
            var section = new FolderSection(name, members, !collapsed.Contains(name));
            listing.Add(new Entry("", false, -1, default) { Section = section });
            if (section.Expanded) listing.AddRange(members);
        }
        return listing;
    }

    /// <summary>The pane's entries without headings, including the members of collapsed groups.</summary>
    static IEnumerable<Entry> ListingEntries(ListBox list) => list.Items.OfType<Entry>()
        .SelectMany(e => e.Section is { } section ? section.Expanded ? [] : section.Members : [e]);

    /// <summary>A grouped listing with every group's members, collapsed or not, copied so a worker can compare it.</summary>
    static Entry[] Snapshot(IList<Entry> listing) => listing.Count > 0 && listing[0].IsHeading
        ? [.. listing.Where(e => e.IsHeading).SelectMany(heading => heading.Section!.Members.Prepend(heading))]
        : [.. listing];

    static bool SameListing(Entry[] previous, Entry[] next) => previous.Length == next.Length && previous.Zip(next).All(pair =>
        pair.First.Section?.Name == pair.Second.Section?.Name &&
        pair.First.FullPath == pair.Second.FullPath && pair.First.Folder == pair.Second.Folder &&
        pair.First.Bytes == pair.Second.Bytes && pair.First.WriteTime == pair.Second.WriteTime);

    void ToggleSection(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Entry { IsHeading: true } heading } button) return;
        e.Handled = true;
        if (button.FindAncestorOfType<ListBox>() is { } list) ToggleSection(list, heading);
    }

    /// <summary>Finds a file's row, expanding its group first when the group is collapsed.</summary>
    Entry? RevealEntry(ListBox list, string path)
    {
        var items = list.Items.OfType<Entry>().ToArray();
        if (items.FirstOrDefault(e => !e.IsHeading && e.FullPath == path) is { } shown) return shown;
        if (items.FirstOrDefault(e => e.Section is { Expanded: false } section && section.Members.Any(m => m.FullPath == path)) is not { } heading)
            return null;
        ToggleSection(list, heading);
        return heading.Section!.Members.First(m => m.FullPath == path);
    }

    /// <summary>The selected file's position and the file count, leaving group headings out.</summary>
    (int Position, int Total) FilePosition()
    {
        if (Files.Items.Count == 0 || Files.Items[0] is not Entry { IsHeading: true }) return (Files.SelectedIndex, Files.ItemCount);
        int headings = 0, before = 0;
        for (var i = 0; i < Files.Items.Count; i++)
            if (Files.Items[i] is Entry { IsHeading: true }) { headings++; if (i < Files.SelectedIndex) before++; }
        return (Files.SelectedIndex < 0 ? -1 : Files.SelectedIndex - before, Files.ItemCount - headings);
    }

    static Entry ResultHeading(string name) => new("", false, -1, default) { Section = new FolderSection(name, [], true) };

    /// <summary>
    /// Lists a name hit under File names. The first one adds the File names heading at the top and a Contents heading
    /// above the line hits already shown.
    /// </summary>
    void AddNameResult(Entry entry)
    {
        if (nameResults == null)
        {
            nameResults = ResultHeading("File names");
            if (contentResults == null && rows.Any(e => !e.IsNameMatch))
            {
                contentResults = ResultHeading("Contents");
                contentResults.Section!.Members.AddRange(rows.Where(e => !e.IsNameMatch && e.GroupStart));
                visibleHits.Insert(0, contentResults);
            }
            visibleHits.Insert(0, nameResults);
        }
        var section = nameResults.Section!;
        section.Members.Add(entry);
        if (section.Expanded) visibleHits.Insert(section.Members.Count, entry);
    }

    /// <summary>Collapses or expands File names or Contents in search results. Contents keeps each file's own collapsed matches.</summary>
    void ToggleResultSection(Entry heading)
    {
        int at = visibleHits.IndexOf(heading) + 1;
        if (at == 0 || heading.Section is not { } section) return;
        section.Toggle();
        bool names = heading == nameResults;
        if (!section.Expanded)
        {
            int end = names && contentResults != null ? visibleHits.IndexOf(contentResults) : visibleHits.Count;
            visibleHits.RemoveRange(at, end - at);
        }
        else if (names) visibleHits.InsertRange(at, section.Members);
        else visibleHits.InsertRange(at, rows.Where(e => !e.IsNameMatch && (e.GroupStart || e.Group?.Expanded != false)));
    }

    void ToggleSection(ListBox list, Entry heading)
    {
        if (list == Files && results) { ToggleResultSection(heading); return; }
        if (list.ItemsSource is not AvaloniaList<Entry> items || heading.Section is not { } section) return;
        int at = items.IndexOf(heading) + 1;
        if (at == 0) return;
        section.Toggle();
        if (section.Expanded) items.InsertRange(at, section.Members);
        else items.RemoveRange(at, section.Members.Count);
        bool other = list == OtherFiles;
        string folder = other ? otherFolder! : tab.Folder;
        var names = CollapsedSections(other, folder);
        if (section.Expanded) names.Remove(section.Name); else names.Add(section.Name);
        if (other) collapsedOther = (folder, names); else collapsedPrimary = (folder, names);
    }

    /// <summary>Removes heading rows that a click, a range selection or Select All added.</summary>
    static bool DropHeadings(ListBox list, SelectionChangedEventArgs e)
    {
        var headings = e.AddedItems.OfType<Entry>().Where(entry => entry.IsHeading).ToArray();
        foreach (var heading in headings) list.SelectedItems?.Remove(heading);
        return headings.Length > 0;
    }

    MenuItem[] ListViewMenus(bool other)
    {
        FolderView Current() => other ? otherView : view;
        MenuItem Choice(string label, Func<bool> current, Action choose, string group)
        {
            var item = new MenuItem { Header = label, ToggleType = MenuItemToggleType.Radio, GroupName = group, Tag = current };
            item.Click += (_, _) => choose();
            return item;
        }
        var sort = new MenuItem { Header = "Sort by" };
        for (var i = 0; i < SortNames.Length; i++)
        {
            int field = i;
            sort.Items.Add(Choice(char.ToUpperInvariant(SortNames[i][0]) + SortNames[i][1..], () => Current().Order == field,
                () => SortBy(other, field), "sort"));
        }
        sort.Items.Add(new Separator());
        sort.Items.Add(Choice("Ascending", () => !Current().Descending, () => SetView(other, Current() with { Descending = false }), "direction"));
        sort.Items.Add(Choice("Descending", () => Current().Descending, () => SetView(other, Current() with { Descending = true }), "direction"));
        var group = new MenuItem { Header = "Group by" };
        foreach (var (label, value) in GroupNames)
            group.Items.Add(Choice(label, () => Current().Grouping == value, () => SetView(other, Current() with { Grouping = value }), "group"));
        return [sort, group];
    }

    /// <summary>Shows the primary pane's sort and grouping on the toolbar button. FitCommandBar hides the label when the toolbar is short of room.</summary>
    void UpdateSortButton()
    {
        string grouped = view.Grouping switch { FileGrouping.Modified => "grouped by date modified", FileGrouping.Type => "grouped by type", _ => "" };
        SortLabel.Text = view.Grouping == FileGrouping.None ? "Sort" : "Sort · Grouped";
        string state = $"sorted by {SortNames[view.Order]}, {(view.Descending ? "descending" : "ascending")}{(grouped.Length > 0 ? ", " + grouped : "")}";
        AutomationProperties.SetName(SortButton, $"Sort and group, {state}");
        ToolTip.SetTip(SortButton, $"Sort and group this folder ({state})");
    }

    /// <summary>Sets the check marks before a menu opens. The native Windows menu reads them when it is built.</summary>
    static void UpdateListViewMenus(IEnumerable<MenuItem> menus)
    {
        foreach (var item in menus.SelectMany(menu => menu.Items.OfType<MenuItem>()))
            if (item.Tag is Func<bool> current) item.IsChecked = current();
    }

    Choice[] ListViewChoices(bool other)
    {
        var current = other ? otherView : view;
        static string Mark(bool selected) => selected ? "  ✓" : "";
        return [
            .. SortNames.Select((name, field) => new Choice($"Sort by {name}{Mark(current.Order == field)}", () => SortBy(other, field))),
            new($"Sort ascending{Mark(!current.Descending)}", () => SetView(other, current with { Descending = false })),
            new($"Sort descending{Mark(current.Descending)}", () => SetView(other, current with { Descending = true })),
            .. GroupNames.Select(g => new Choice(
                (g.Value == FileGrouping.None ? "Don't group" : $"Group by {g.Label.ToLowerInvariant()}") + Mark(current.Grouping == g.Value),
                () => SetView(other, current with { Grouping = g.Value })))
        ];
    }
}
