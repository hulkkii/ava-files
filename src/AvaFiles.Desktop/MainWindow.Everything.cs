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
        PickerQuery.PlaceholderText = IndexedPicker.IsChecked == true
            ? "Type words from a file name" : "Find a file, or type > for commands";
        if (Picker.IsVisible) UpdatePicker();
    }

    async Task<(Choice[] Choices, string Status, bool Fallback)> FindIndexedChoices(
        string query, bool other, CancellationToken token)
    {
        var index = everythingIndex!;
        bool hidden = Hidden.IsChecked == true;
        if (query.Length == 0) return ([], "Type a file name to search indexed drives.", false);
        if (EverythingSearch.PickerQuery(query, hidden) is not { } expression)
            return ([], "Use plain words from a file name.", false);

        PickerStatus.Text = "Searching indexed drives…";
        await Task.Delay(150, token);
        return await Task.Run(() =>
        {
            var reply = index.Query(expression, EverythingSearch.PickerLimit, EverythingSearch.IndexTimeout, token);
            if (reply.Error != null) return (Array.Empty<Choice>(), reply.Error, true);

            var choices = new List<Choice>();
            foreach (var path in reply.Paths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (EverythingSearch.IsPickerFile(path, hidden))
                    choices.Add(new Choice(path, () => JumpToFile(path, other)));
            }
            string status = $"{choices.Count} shown · Indexed drives" +
                (reply.Capped ? " · Refine your search to see more" : "");
            return (choices.ToArray(), status, false);
        }, token);
    }
}
