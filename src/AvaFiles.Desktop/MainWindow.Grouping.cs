using System.Globalization;
using System.Text.Json;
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
    readonly Dictionary<string, FolderView> folderViews = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    // Collapsed group names per pane. They reset when the pane shows another folder.
    (string Folder, HashSet<string> Names) collapsedPrimary = ("", []), collapsedOther = ("", []);
    string FolderViewsFile => Path.Combine(Path.GetDirectoryName(settings)!, "folder-views.json");

    void LoadFolderViews()
    {
        try
        {
            if (File.Exists(FolderViewsFile) && JsonSerializer.Deserialize<Dictionary<string, FolderView>>(File.ReadAllText(FolderViewsFile)) is { } saved)
                foreach (var (folder, stored) in saved)
                    folderViews[folder] = stored with
                    {
                        Order = Math.Clamp(stored.Order, 0, SortNames.Length - 1),
                        Grouping = Enum.IsDefined(stored.Grouping) ? stored.Grouping : FileGrouping.None
                    };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        Files.ContainerPrepared += (_, e) => PrepareRow(Files, e);
        OtherFiles.ContainerPrepared += (_, e) => PrepareRow(OtherFiles, e);
    }

    // Keyboard navigation skips heading rows.
    static void PrepareRow(ListBox list, ContainerPreparedEventArgs e) =>
        e.Container.Focusable = list.Items.Count <= e.Index || list.Items[e.Index] is not Entry { IsHeading: true };

    static string ViewKey(string folder) => ArchiveLocation.IsArchiveLocation(folder) ? folder
        : Path.TrimEndingDirectorySeparator(folder) is { Length: > 0 } trimmed && !trimmed.EndsWith(':') ? trimmed : folder;

    FolderView ViewFor(string folder) => folderViews.TryGetValue(ViewKey(folder), out var saved) ? saved : DefaultView;

    void SaveFolderViews()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(FolderViewsFile, JsonSerializer.Serialize(folderViews));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    /// <summary>Saves the view for the folder a pane shows and applies it to every pane showing that folder.</summary>
    async void SetView(bool other, FolderView next)
    {
        if ((other ? otherFolder : tab.Folder) is not { } folder) return;
        string key = ViewKey(folder);
        if (next == DefaultView) folderViews.Remove(key); else folderViews[key] = next;
        SaveFolderViews();
        if (OtherReady && ViewKey(otherFolder!) == key) { otherView = next; _ = RefreshOther(); }
        if (ViewKey(tab.Folder) != key) return;
        view = next;
        UpdateFileSortIndicator();
        if (!results) await Browse(tab.Folder);
        else if (!searching) Files.ItemsSource = SortEntries(rows, view);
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

    static bool SameListing(IList<Entry> previous, IList<Entry> next) => previous.Count == next.Count && previous.Zip(next).All(pair =>
        pair.First.Section?.Name == pair.Second.Section?.Name &&
        pair.First.FullPath == pair.Second.FullPath && pair.First.Folder == pair.Second.Folder &&
        pair.First.Bytes == pair.Second.Bytes && pair.First.WriteTime == pair.Second.WriteTime);

    void ToggleSection(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Entry { Section: { } section } heading } button) return;
        e.Handled = true;
        if (button.FindAncestorOfType<ListBox>() is not { ItemsSource: AvaloniaList<Entry> items } list) return;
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
