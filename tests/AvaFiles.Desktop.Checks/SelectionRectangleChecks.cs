using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class SelectionRectangleChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-selection-");
        try
        {
            string folder = fixture.CreateSubdirectory("Files").FullName;
            string longFolder = fixture.CreateSubdirectory("Many files").FullName;
            for (int i = 0; i < 80; i++)
            {
                string name = $"File {i:00}.txt";
                File.WriteAllText(Path.Combine(longFolder, name), "Selection fixture.");
                if (i < 8) File.WriteAllText(Path.Combine(folder, name), "Selection fixture.");
            }

            var window = new MainWindow(folder, fixture.CreateSubdirectory("settings").FullName);
            try
            {
                window.Show();
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var other = Find<ListBox>("OtherFiles");
                Border Outline(string name) => Find<Canvas>(name).Children.OfType<Border>().Single();
                var outline = Outline("FilesSelectionOverlay");

                Point At(Control control, double x, double y) => control.TranslatePoint(new Point(x, y), window)!.Value;
                ScrollContentPresenter Viewport(ListBox list) => ((ScrollViewer)list.Scroll!).GetVisualDescendants()
                    .OfType<ScrollContentPresenter>().Single();
                Point Row(ListBox list, int index, double x)
                {
                    var row = list.ContainerFromIndex(index)!;
                    return At(row, x, row.Bounds.Height / 2);
                }
                void Drag(Point from, Point to, RawInputModifiers mods = RawInputModifiers.None)
                {
                    window.MouseDown(from, MouseButton.Left, mods);
                    window.MouseMove(to, mods | RawInputModifiers.LeftMouseButton);
                }
                void Release(Point point, RawInputModifiers mods = RawInputModifiers.None) => window.MouseUp(point, MouseButton.Left, mods);
                void Selected(ListBox list, params int[] indexes) =>
                    check(list.Selection.SelectedIndexes.SequenceEqual(indexes),
                        $"selected rows {string.Join(", ", list.Selection.SelectedIndexes)} match {string.Join(", ", indexes)}");

                Find<ToggleButton>("InspectorToggle").IsChecked = false;
                wait(() => files.ItemCount == 8 && files.ContainerFromIndex(7)?.Bounds.Height > 0, "selection rows arranged");
                var below = At(files, 8, Row(files, 7, 8).Y - At(files, 0, 0).Y + 45);
                var end = Row(files, 2, 185);
                Drag(below, end);
                wait(() => outline.IsVisible && outline.Bounds.Height > 0, "primary rectangle visible during upward drag");
                Selected(files, 2, 3, 4, 5, 6, 7);
                if (capture != null) ViewChecks.Save(window, capture, "selection-rectangle");

                var shorter = Row(files, 5, 185);
                window.MouseMove(shorter, RawInputModifiers.LeftMouseButton);
                Release(shorter);
                Selected(files, 5, 6, 7);
                check(!outline.IsVisible && files.IsKeyboardFocusWithin, "release hides the rectangle and keeps focus in the pane");

                var toggleEnd = Row(files, 6, 60);
                Drag(Row(files, 4, 180), toggleEnd, RawInputModifiers.Control);
                Release(toggleEnd, RawInputModifiers.Control);
                Selected(files, 4, 7);
                var addEnd = Row(files, 2, 180);
                Drag(Row(files, 0, 8), addEnd, RawInputModifiers.Shift);
                Selected(files, 0, 1, 2, 4, 7);
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                Release(addEnd, RawInputModifiers.Shift);
                Selected(files, 4, 7);
                check(!outline.IsVisible, "Escape restores the selection from before the drag");

                window.MouseDown(below, MouseButton.Left);
                Release(below);
                Selected(files);
                var name = files.ContainerFromIndex(3)!.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.IsEffectivelyVisible && t.Text == "File 03.txt");
                var onName = At(name, 10, name.Bounds.Height / 2);
                window.MouseDown(onName, MouseButton.Left);
                Release(onName);
                Selected(files, 3);
                var blank = Row(files, 5, 185);
                window.MouseDown(blank, MouseButton.Left);
                Release(blank);
                Selected(files, 5);
                check(!outline.IsVisible && files.IsKeyboardFocusWithin, "a click on a row's blank space selects that row");
                var blankToggle = Row(files, 6, 185);
                window.MouseDown(blankToggle, MouseButton.Left, RawInputModifiers.Control);
                Release(blankToggle, RawInputModifiers.Control);
                Selected(files, 5, 6);
                window.MouseDown(onName, MouseButton.Left);
                Release(onName);
                Selected(files, 3);

                window.Width = 860;
                Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => window.Bounds.Width == 860 && other.ItemCount == 8 && other.ContainerFromIndex(7)?.Bounds.Height > 0,
                    "secondary pane arranged in compact mode");
                var rightEnd = Row(other, 3, 60);
                Drag(Row(other, 0, 145), rightEnd);
                var rightOutline = Outline("OtherFilesSelectionOverlay");
                wait(() => rightOutline.IsVisible && rightOutline.Bounds.Height > 0, "secondary rectangle visible during downward drag");
                if (capture != null) ViewChecks.Save(window, capture, "selection-rectangle-compact");
                Release(rightEnd);
                Selected(other, 0, 1, 2, 3);
                Selected(files, 3);
                check(other.IsKeyboardFocusWithin, "secondary selection keeps keyboard focus in that pane");

                var address = Find<TextBox>("OtherAddress");
                address.Focus();
                address.Text = longFolder;
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => other.ItemCount == 80 && other.ContainerFromIndex(3)?.Bounds.Height > 0, "scrolling fixture opens in secondary pane");
                var view = Viewport(other);
                int lastVisible = other.GetRealizedContainers().Max(row => other.IndexFromContainer(row));
                var edge = At(view, 145, view.Bounds.Height + 4);
                Drag(Row(other, 3, 180), edge);
                check(rightOutline.IsVisible, "the edge drag starts in the scrolling pane");
                wait(() =>
                {
                    // Executing a dispatcher job also promotes due timers in the headless loop.
                    Dispatcher.UIThread.Post(static () => { });
                    return other.Selection.SelectedIndexes.Any(index => index > lastVisible + 6);
                }, "edge scrolling brings additional rows into selection");
                Release(edge);
                var indexes = other.Selection.SelectedIndexes;
                check(indexes[0] == 3 && indexes.SequenceEqual(Enumerable.Range(3, indexes.Count)),
                    "virtualized rows remain selected when the start of the rectangle scrolls out of view");
                check(!rightOutline.IsVisible, "releasing beyond the viewport hides the outline");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
