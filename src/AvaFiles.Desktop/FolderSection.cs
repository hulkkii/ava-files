using System.ComponentModel;

namespace AvaFiles.Desktop;

/// <summary>A group heading in a folder listing. The heading row stays in the list; its members are removed while it is collapsed.</summary>
public sealed class FolderSection(string name, List<Entry> members, bool expanded) : INotifyPropertyChanged
{
    public string Name { get; } = name;
    internal List<Entry> Members { get; } = members;
    public bool Expanded { get; private set; } = expanded;
    public string Label => $"{(Expanded ? "▾" : "▸")} {Name}";
    public string Count => Members.Count.ToString("N0");
    public string Hint => $"{(Expanded ? "Collapse" : "Expand")} {Name} ({Members.Count:N0} {(Members.Count == 1 ? "item" : "items")})";
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Updates the count after members were added, as search results stream in.</summary>
    internal void Changed() => PropertyChanged?.Invoke(this, new(null));

    internal void Toggle()
    {
        Expanded = !Expanded;
        PropertyChanged?.Invoke(this, new(null));
    }
}
