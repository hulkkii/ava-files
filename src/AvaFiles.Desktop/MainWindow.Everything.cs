using Avalonia.Interactivity;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    readonly IEverythingIndex? everythingIndex;
    string EverythingOptionFile => Path.Combine(Path.GetDirectoryName(settings)!, "everything.txt");

    void LoadEverythingOption()
    {
        EverythingOption.IsVisible = everythingIndex != null;
        if (everythingIndex == null) return;
        try
        {
            EverythingOption.IsChecked = File.Exists(EverythingOptionFile) &&
                File.ReadAllText(EverythingOptionFile).Trim() == "enabled";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    void ChooseEverything(object? sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(EverythingOptionFile, EverythingOption.IsChecked ? "enabled" : "disabled");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void IndexedPickerChanged(object? sender, RoutedEventArgs e)
    {
        if (IndexedPicker.IsChecked == true) ChangedPicker.IsChecked = false;
        UpdatePickerPlaceholder();
        if (Picker.IsVisible) UpdatePicker();
    }

    async Task<(Choice[] Choices, string Status, bool Fallback)> FindIndexedChoices(
        string query, bool other, CancellationToken token)
    {
        var index = everythingIndex!;
        bool hidden = Hidden.IsChecked == true;
        if (query.Length == 0) return ([], "Type a file or folder name to search indexed drives.", false);
        if (EverythingSearch.PickerQuery(query, hidden) is not { } expression ||
            EverythingSearch.PickerQuery(query, hidden, folders: true) is not { } folderExpression)
            return ([], "Use plain words from a file or folder name.", false);

        PickerStatus.Text = "Searching indexed drives…";
        await Task.Delay(150, token);
        return await Task.Run(() =>
        {
            var folders = index.Query(folderExpression, EverythingSearch.PickerFolderLimit, EverythingSearch.IndexTimeout, token);
            if (folders.Error != null) return (Array.Empty<Choice>(), folders.Error, true);
            var files = index.Query(expression, EverythingSearch.PickerLimit, EverythingSearch.IndexTimeout, token);
            if (files.Error != null) return (Array.Empty<Choice>(), files.Error, true);

            var choices = new List<Choice>();
            foreach (var path in folders.Paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (EverythingSearch.IsPickerEntry(path, hidden, folder: true))
                {
                    string folder = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
                    choices.Add(new Choice(folder, () => JumpTo(folder, other)));
                }
            }
            foreach (var path in files.Paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (EverythingSearch.IsPickerEntry(path, hidden))
                    choices.Add(new Choice(path, () => JumpToFile(path, other)));
            }
            string status = $"{choices.Count} shown · Indexed drives" +
                (folders.Capped || files.Capped ? " · Refine your search to see more" : "");
            return (choices.ToArray(), status, false);
        }, token);
    }
}
