using System.ComponentModel;

namespace AvaFiles.Desktop;

public sealed class MatchGroup : INotifyPropertyChanged
{
    readonly List<Entry> hits = [];
    public IReadOnlyList<Entry> Hits => hits;
    public bool Expanded { get; private set; } = true;
    public bool Multiple => hits.Count > 1;
    public string Label => $"{(Expanded ? "▾" : "▸")} {hits.Count} matches";
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Add(Entry hit) => hits.Add(hit);

    internal void NotifyCountChanged(int previousCount)
    {
        if (previousCount < 2 && hits.Count >= 2) PropertyChanged?.Invoke(this, new(nameof(Multiple)));
        PropertyChanged?.Invoke(this, new(nameof(Label)));
    }

    internal void Toggle()
    {
        Expanded = !Expanded;
        PropertyChanged?.Invoke(this, new(nameof(Expanded)));
        PropertyChanged?.Invoke(this, new(nameof(Label)));
    }
}
