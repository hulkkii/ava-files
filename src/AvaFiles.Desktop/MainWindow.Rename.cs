using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AvaFiles.Desktop;

public partial class MainWindow
{
    int renameVersion;
    TextBox? renameEditor;

    // A click on a selected name may still be the first half of a double-click.
    async void QueueRename(ListBox list, Entry entry)
    {
        int version = ++renameVersion;
        var delay = Application.Current?.PlatformSettings?.GetDoubleTapTime(PointerType.Mouse) ?? TimeSpan.FromMilliseconds(500);
        await Task.Delay(delay);
        if (version == renameVersion && list.IsKeyboardFocusWithin && list.Selection.Count == 1)
            StartRename(list, entry);
    }

    bool StartRename(ListBox list, Entry entry)
    {
        // A refresh can replace an entry while Avalonia retains an equivalent selected item.
        if ((entry.IsRemote && !entry.Folder) || renameEditor != null || busy || (list.SelectedItem as Entry)?.FullPath != entry.FullPath) return false;
        list.ScrollIntoView(list.SelectedIndex);
        if (list.ContainerFromIndex(list.SelectedIndex) == null) list.UpdateLayout();
        var label = list.ContainerFromIndex(list.SelectedIndex)?.GetVisualDescendants().OfType<TextBlock>()
            .FirstOrDefault(t => t.Classes.Contains("file-name") && t.IsEffectivelyVisible);
        if (label?.Parent is not Grid cell || (label.DataContext as Entry)?.FullPath != entry.FullPath) return false;

        var editor = new TextBox { Classes = { "rename" }, Text = entry.Name, Margin = label.Margin };
        AutomationProperties.SetName(editor, "New name");
        Grid.SetColumn(editor, Grid.GetColumn(label));
        renameEditor = editor;
        label.IsVisible = false;
        cell.Children.Add(editor);
        editor.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is not (Key.Enter or Key.Escape)) return;
            e.Handled = true;
            Finish(e.Key == Key.Enter, restoreFocus: true);
        }, RoutingStrategies.Tunnel);
        editor.LostFocus += (_, _) => Finish(commit: true);
        editor.DetachedFromVisualTree += (_, _) => Finish(commit: false);
        editor.Focus();
        int dot = entry.Name.LastIndexOf('.');
        editor.SelectionStart = 0;
        editor.SelectionEnd = entry.Folder || dot <= 0 ? entry.Name.Length : dot;
        return true;

        void Finish(bool commit, bool restoreFocus = false)
        {
            if (editor != renameEditor) return;
            renameEditor = null;
            label.IsVisible = true;
            cell.Children.Remove(editor);
            if (restoreFocus) FocusSelectedRow(list);
            if (commit && editor.Text is { } name && name != entry.Name && (label.DataContext as Entry)?.FullPath == entry.FullPath)
                _ = RenameEntry(entry, name, restoreFocus ? list : null);
        }
    }
}
