using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

static class CompareChecks
{
    internal static void Run(MainWindow window, string folder, Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var before = Path.Combine(folder, "Before.txt");
        var after = Path.Combine(folder, "After.txt");
        File.WriteAllText(before, "header\nold\nanchor\nlast");
        File.WriteAllText(after, "header\nnew\nmore\nanchor\nend");
        var diff = TextComparison.Align(File.ReadAllText(before), File.ReadAllText(after));
        check(diff.Hunks.SequenceEqual([1, 4]) && diff.Rows[2].Left == null && diff.Rows[2].Right == "more" &&
            diff.Rows[3] is { LeftNumber: 3, RightNumber: 4, Changed: false }, "line alignment and separate change groups");
        check(TextComparison.Align("A\r\n B", "A\n B").Hunks.Length == 0 &&
            TextComparison.Align("a", "A").Hunks.Length == 1 && TextComparison.Align("a", "a\n").Hunks.Length == 1,
            "comparison normalizes line endings and preserves case and final newlines");
        string binary = Path.Combine(folder, "data.bin");
        File.WriteAllBytes(binary, [0xCF, 0xFE, 0]);
        try
        {
            TextComparison.Read(Entry.Read(new FileInfo(binary)), Entry.Read(new FileInfo(before)), default);
            throw new Exception("Binary comparison unexpectedly succeeded.");
        }
        catch (IOException) { }
        var address = window.FindControl<TextBox>("Address")!;
        address.Focus();
        address.Text = folder;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var list = window.FindControl<ListBox>("Files")!;
        wait(() => list.Items.OfType<Entry>().Any(e => e.FullPath == after), "browse comparison fixture");
        list.SelectedItems!.Clear();
        list.SelectedItems.Add(list.Items.OfType<Entry>().Single(e => e.FullPath == before));
        list.SelectedItems.Add(list.Items.OfType<Entry>().Single(e => e.FullPath == after));
        list.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Compare files"))
            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => window.OwnedWindows.OfType<CompareWindow>().Any(), "comparison window open");
        var dialog = window.OwnedWindows.OfType<CompareWindow>().Single();
        check(window.Icon != null && dialog.Icon == window.Icon, "main and comparison windows use the shared application icon");
        var summary = dialog.FindControl<TextBlock>("Summary")!;
        wait(() => summary.Text == "Change 1 of 2", "comparison rendering");
        if (capture != null)
            dialog.CaptureRenderedFrame()!.Save(Path.ChangeExtension(capture, null) + "-compare.png", Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        dialog.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
        check(summary.Text == "Change 2 of 2", "next difference");
        dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        wait(() => !dialog.IsVisible, "close comparison");

        if (!window.FindControl<Border>("OtherPane")!.IsVisible)
            window.FindControl<Button>("SplitButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var otherAddress = window.FindControl<TextBox>("OtherAddress")!;
        otherAddress.Focus();
        otherAddress.Text = folder;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var other = window.FindControl<ListBox>("OtherFiles")!;
        wait(() => other.Items.OfType<Entry>().Any(e => e.FullPath == after), "browse comparison folder in other pane");
        list.SelectedItems.Clear();
        list.SelectedItems.Add(list.Items.OfType<Entry>().Single(e => e.FullPath == before));
        other.SelectedItems!.Clear();
        other.SelectedItems.Add(other.Items.OfType<Entry>().Single(e => e.FullPath == after));
        other.Focus();
        window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
        window.FindControl<TextBox>("PickerQuery")!.Text = ">compare";
        wait(() => window.FindControl<ListBox>("PickerList")!.SelectedItem?.ToString() == "Compare files", "compare picker command");
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        wait(() => window.OwnedWindows.OfType<CompareWindow>().Any(), "split comparison");
        dialog = window.OwnedWindows.OfType<CompareWindow>().Single();
        wait(() => dialog.FindControl<TextBlock>("Summary")!.Text == "Change 1 of 2", "split comparison ready");
        check(dialog.FindControl<TextBlock>("LeftHeader")!.Text == before &&
            dialog.FindControl<TextBlock>("RightHeader")!.Text == after, "pane order retained when invoked from right");
        dialog.Close();
    }
}
