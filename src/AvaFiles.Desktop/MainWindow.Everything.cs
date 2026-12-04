using Avalonia.Interactivity;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    readonly IEverythingIndex? everythingIndex;
    /// <summary>The index a window uses when none is passed in. Checks replace it so they never reach a real Everything client.</summary>
    internal static Func<IEverythingIndex?> DefaultEverythingIndex { get; set; } = () => OperatingSystem.IsWindows() ? new EverythingIpc() : null;
    string EverythingOptionFile => Path.Combine(Path.GetDirectoryName(settings)!, "everything.txt");

    /// <summary>The saved choice. Without one, Ava Files uses Everything whenever it is running.</summary>
    bool? everythingChoice;

    /// <summary>Whether searches and Go to use the Everything index now. Also updates the menu check mark.</summary>
    bool UseEverything
    {
        get
        {
            bool use = everythingIndex != null && (everythingChoice ?? everythingIndex.IsRunning);
            EverythingOption.IsChecked = use;
            return use;
        }
    }

    void LoadEverythingOption()
    {
        EverythingOption.IsVisible = everythingIndex != null;
        if (everythingIndex == null) return;
        try
        {
            if (File.Exists(EverythingOptionFile))
                everythingChoice = File.ReadAllText(EverythingOptionFile).Trim() == "enabled";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        _ = UseEverything;
        // Everything may have started or stopped since; the check mark follows it until the user chooses.
        if (ViewButton.Flyout is Avalonia.Controls.Primitives.PopupFlyoutBase menu) menu.Opening += (_, _) => _ = UseEverything;
    }

    void ChooseEverything(object? sender, RoutedEventArgs e)
    {
        everythingChoice = EverythingOption.IsChecked;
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
