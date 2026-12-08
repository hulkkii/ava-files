using Avalonia.Input.Platform;
using Avalonia.Interactivity;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    internal Func<Uri, Task<bool>> OpenRiverCode { get; set; }

    void UpdatePreviewRiverCode() => PreviewAskRiverCode.IsVisible = riverCode != null && Inspector.IsVisible && PreviewEntry != null;

    void AskAboutPreview(object? sender, RoutedEventArgs e) => AskInRiverCode(PreviewEntry);

    void AskInRiverCode(bool other) => AskInRiverCode((other ? OtherFiles.SelectedItem : Files.SelectedItem) as Entry);

    async void AskInRiverCode(Entry? entry)
    {
        if (entry == null)
        { Status.Text = "Select a file, folder, or search result first."; return; }
        try
        {
            var draft = await RiverCodeDraft.Create(entry);
            bool opened;
            try { opened = draft.Text.Length <= 8000 && await OpenRiverCode(draft.Link); }
            catch (Exception) { opened = false; }
            if (opened) { Status.Text = "Opened a River Code draft."; return; }
            var copy = await Prompt("Ask in River Code", "Could not open the River Code draft. Copy the prompt to use it manually?", draft.Text, "Copy prompt");
            if (copy == null) return;
            if (Clipboard == null) { Status.Text = "Clipboard unavailable."; return; }
            await Clipboard.SetTextAsync(copy);
            Status.Text = "Copied the River Code prompt.";
        }
        catch (Exception ex) { Status.Text = ex.Message; }
    }
}
