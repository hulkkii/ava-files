using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    internal Func<Uri, Task<bool>> OpenRiverCode { get; set; }
    CodeAssistant? assistant;
    readonly List<MenuItem> askCommands = [];
    string AssistantFile => Path.Combine(Path.GetDirectoryName(settings)!, "coding-assistant.txt");
    string AskLabel => $"Ask in {assistant?.Name}";

    MenuItem AssistantCommand(MenuItem item)
    {
        askCommands.Add(item);
        return item;
    }

    void LoadAssistant()
    {
        string choice = "auto";
        try { if (File.Exists(AssistantFile)) choice = File.ReadAllText(AssistantFile).Trim(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        SetAssistant(choice is "rivercode" or "t3code" or "disabled" ? choice : "auto");
    }

    void ChooseAssistant(object? sender, RoutedEventArgs e)
    {
        string choice = sender == AssistantRiver ? "rivercode" : sender == AssistantT3 ? "t3code" :
            sender == AssistantDisabled ? "disabled" : "auto";
        SetAssistant(choice);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(AssistantFile, choice);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    void SetAssistant(string choice)
    {
        AssistantAuto.IsChecked = choice == "auto";
        AssistantRiver.IsChecked = choice == "rivercode";
        AssistantT3.IsChecked = choice == "t3code";
        AssistantDisabled.IsChecked = choice == "disabled";
        RiverReady = StartRiverThreads(choice);
    }

    void UpdateAssistantCommands()
    {
        AssistantAuto.Header = AssistantAuto.IsChecked && assistant != null ? $"Auto · {assistant.Name}" : "Auto";
        foreach (var item in askCommands)
        {
            item.Header = AskLabel;
            item.IsVisible = assistant != null;
        }
        PreviewAskRiverCode.Content = Inspector.Width < 330 ? "Ask" : AskLabel;
        AutomationProperties.SetName(PreviewAskRiverCode, AskLabel);
        ToolTip.SetTip(PreviewAskRiverCode, $"Open an editable draft about this item in {assistant?.Name}");
        UpdatePreviewRiverCode();
        if (Picker.IsVisible) UpdatePicker();
    }

    void UpdatePreviewRiverCode() => PreviewAskRiverCode.IsVisible = assistant != null && Inspector.IsVisible && PreviewEntry is { IsRemote: false };

    void AskAboutPreview(object? sender, RoutedEventArgs e) => AskInRiverCode(PreviewEntry);

    void AskInRiverCode(bool other) => AskInRiverCode((other ? OtherFiles.SelectedItem : Files.SelectedItem) as Entry);

    async void AskInRiverCode(Entry? entry)
    {
        if (entry?.IsRemote == true) { Status.Text = "Choose a local file for the assistant."; return; }
        if (assistant is not { } app) return;
        if (entry == null)
        { Status.Text = "Select a file, folder, or search result first."; return; }
        try
        {
            var draft = await RiverCodeDraft.Create(entry);
            if (assistant != app) return;
            bool opened;
            try { opened = draft.Text.Length <= 8000 && await OpenRiverCode(draft.Link(app)); }
            catch (Exception) { opened = false; }
            if (assistant != app) return;
            if (opened) { Status.Text = $"Opened a {app.Name} draft."; return; }
            var copy = await Prompt(AskLabel, $"Could not open the {app.Name} draft. Copy the prompt to use it manually?", draft.Text, "Copy prompt");
            if (copy == null) return;
            if (Clipboard == null) { Status.Text = "Clipboard unavailable."; return; }
            await Clipboard.SetTextAsync(copy);
            Status.Text = $"Copied the {app.Name} prompt.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
