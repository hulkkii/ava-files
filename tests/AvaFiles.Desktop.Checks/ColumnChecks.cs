using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Desktop;
using ShapePath = Avalonia.Controls.Shapes.Path;

static class ColumnChecks
{
    internal static void Run(string root, string settings, Action<Func<bool>, string?> wait,
        Action<bool, string> check, string? capture)
    {
        string folder = Directory.CreateDirectory(Path.Combine(root, "column-check")).FullName;
        foreach (var (name, bytes, day) in new[] { ("Alpha.MD", 100, 2), ("Bravo.txt", 25, 3), ("Charlie.cs", 50, 1) })
        {
            string path = Path.Combine(folder, name);
            File.WriteAllBytes(path, new byte[bytes]);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 12, day, 12, 0, 0, DateTimeKind.Utc));
        }

        string isolatedSettings = Path.Combine(settings, "columns");
        Directory.CreateDirectory(isolatedSettings);
        File.WriteAllText(Path.Combine(isolatedSettings, "file-column-widths.json"), """{"Size":94,"Modified":132}""");
        var window = new MainWindow(folder, isolatedSettings);
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        var header = Find<Grid>("BrowseHeader");
        var headerScroll = Find<ScrollViewer>("FileHeaderScroller");
        var files = Find<ListBox>("Files");
        var grips = new[] { Find<Border>("NameColumnGrip"), Find<Border>("ModifiedColumnGrip"), Find<Border>("TypeColumnGrip"), Find<Border>("SizeColumnGrip") };
        var sortMarks = new[] { Find<ShapePath>("NameSort"), Find<ShapePath>("ModifiedSort"), Find<ShapePath>("TypeSort"), Find<ShapePath>("SizeSort") };
        var sortButtons = new[] { Find<Button>("NameColumn"), Find<Button>("ModifiedColumn"), Find<Button>("TypeColumn"), Find<Button>("SizeColumn") };
        double Width(int column) => header.ColumnDefinitions[column].ActualWidth;
        bool Ordered(params string[] names) => files.Items.OfType<Entry>().Select(item => item.Name).SequenceEqual(names);
        bool Aligned()
        {
            var row = files.ContainerFromIndex(0)?.GetVisualDescendants().OfType<Grid>()
                .FirstOrDefault(grid => grid.Name == "FileRow");
            return row != null && header.TranslatePoint(default, window)?.X == row.TranslatePoint(default, window)?.X
                && Enumerable.Range(0, 4).All(i => Math.Abs(Width(i) - row.ColumnDefinitions[i].ActualWidth) < 0.1);
        }
        bool Direction(int column, string name, string direction) =>
            sortMarks.Where(mark => mark.IsEffectivelyVisible).SequenceEqual([sortMarks[column]])
                && AutomationProperties.GetName(sortButtons[column]) == $"{name}, {direction}";
        Point Centre(Control control) =>
            control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        bool Moved(Control control, double from, double by) => Math.Abs(Centre(control).X - from - by) <= 1;
        bool WidthNear(int column, double expected) => Math.Abs(Width(column) - expected) <= 1;
        void Click(Control control)
        {
            var point = Centre(control);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
        }
        void Drag(Border grip, double delta)
        {
            var point = Centre(grip);
            var destination = point + new Vector(delta, 0);
            window.MouseDown(point, MouseButton.Left);
            window.MouseMove(destination, RawInputModifiers.LeftMouseButton);
            window.MouseUp(destination, MouseButton.Left);
        }

        double[] resized;
        try
        {
            window.Show();
            wait(() => Ordered("Alpha.MD", "Bravo.txt", "Charlie.cs") && Width(0) > 160 && Aligned(), "initial folder columns and rows align");
            check(WidthNear(2, 88) && WidthNear(3, 94) && WidthNear(1, 132), "old width preferences gain a default Type width");
            check(Direction(0, "Name", "ascending"), "default Name ascending indicator");
            ColumnInkChecks.Check(window, sortButtons[0], sortMarks[0]);
            var ascending = sortMarks[0].Data;
            sortButtons[0].Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => Ordered("Charlie.cs", "Bravo.txt", "Alpha.MD") && Direction(0, "Name", "descending"), "Name descending from the keyboard");
            check(sortMarks[0].Data != ascending, "descending uses a different arrow");

            Click(sortButtons[3]);
            wait(() => Ordered("Bravo.txt", "Charlie.cs", "Alpha.MD") && Direction(3, "Size", "ascending") && Aligned(), "Size ascending from a header click");
            ColumnInkChecks.Check(window, sortButtons[3], sortMarks[3]);
            double name = Width(0), size = Width(3);
            double sizeGripX = Centre(grips[3]).X;
            Drag(grips[3], 32);
            wait(() => WidthNear(3, size + 32) && Moved(grips[3], sizeGripX, 32)
                && Width(0) == name && Aligned(), "Size divider follows the pointer from the default layout");
            double nameGripX = Centre(grips[0]).X;
            Drag(grips[0], 24);
            wait(() => WidthNear(0, name + 24) && Moved(grips[0], nameGripX, 24)
                && Aligned(), "Name can grow past the default width and its divider follows the pointer");
            Drag(grips[0], -140);
            wait(() => WidthNear(0, name - 116) && Aligned(), "Name divider can shrink the column");
            var firstRow = files.ContainerFromIndex(0)!;
            // The preview pane covers the right edge of the list in this window, so the check hides it.
            ViewChecks.SetPreview(window, false);
            var inspector = Find<Border>("Inspector");
            double RowEnd() => firstRow.TranslatePoint(new Point(firstRow.Bounds.Width, 0), window)!.Value.X;
            double VisibleEnd() => inspector.IsEffectivelyVisible ? inspector.TranslatePoint(default, window)!.Value.X
                : files.TranslatePoint(new Point(files.Bounds.Width, 0), window)!.Value.X;
            wait(() => VisibleEnd() - RowEnd() > 30, "a file row ends at its last column");
            var beyond = new Point((RowEnd() + VisibleEnd()) / 2, firstRow.TranslatePoint(new Point(0, firstRow.Bounds.Height / 2), window)!.Value.Y);
            files.SelectedIndex = 0;
            window.MouseDown(beyond, MouseButton.Right);
            window.MouseUp(beyond, MouseButton.Right);
            wait(() => window.PrimaryFolderMenu.IsOpen, "right-click beside a row opens the folder menu");
            check(files.SelectedItems!.Count == 0, "right-click beside a row clears the selection instead of picking the row");
            window.PrimaryFolderMenu.Close();
            double modified = Width(1);
            double modifiedGripX = Centre(grips[1]).X;
            Drag(grips[1], 12);
            wait(() => WidthNear(1, modified + 12) && Moved(grips[1], modifiedGripX, 12)
                && Aligned(), "Modified divider follows the pointer");
            double beforeKeyboardResize = Width(1);
            grips[1].Focus();
            window.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
            wait(() => WidthNear(1, beforeKeyboardResize + 16) && Aligned(), "resize Modified with the keyboard");
            check(Direction(3, "Size", "ascending") && Ordered("Bravo.txt", "Charlie.cs", "Alpha.MD"), "resizing columns leaves the sort alone");

            double typeWidth = Width(2);
            Drag(grips[2], 12);
            wait(() => WidthNear(2, typeWidth + 12) && Aligned(), "resized Type column aligns with rows");
            Click(sortButtons[2]);
            wait(() => Ordered("Charlie.cs", "Alpha.MD", "Bravo.txt") && Direction(2, "Type", "ascending"), "Type ascending");
            check(files.Items.OfType<Entry>().Select(e => e.FileType).SequenceEqual(["C#", "Markdown", "Text"]), "extension labels");
            ColumnInkChecks.Check(window, sortButtons[2], sortMarks[2]);
            if (capture != null) ViewChecks.Save(window, capture, "type-column");
            sortButtons[2].Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => Ordered("Bravo.txt", "Alpha.MD", "Charlie.cs") && Direction(2, "Type", "descending"), "Type descending from keyboard");

            ColumnInkChecks.Check(window, sortButtons[2], sortMarks[2]);
            Click(sortButtons[1]);
            wait(() => Ordered("Charlie.cs", "Alpha.MD", "Bravo.txt") && Direction(1, "Modified", "ascending"), "Modified ascending");
            ColumnInkChecks.Check(window, sortButtons[1], sortMarks[1]);
            if (capture != null) ViewChecks.Save(window, capture, "columns-ascending");
            Click(sortButtons[1]);
            wait(() => Ordered("Bravo.txt", "Alpha.MD", "Charlie.cs") && Direction(1, "Modified", "descending") && Aligned(), "Modified descending");
            ColumnInkChecks.Check(window, sortButtons[1], sortMarks[1]);
            resized = Enumerable.Range(0, 4).Select(Width).ToArray();
            if (capture != null) ViewChecks.Save(window, capture, "columns");

            window.Width = 860;
            Find<Button>("SplitButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var fileScroll = (ScrollViewer)files.Scroll!;
            wait(() => headerScroll.Viewport.Width < resized.Sum() && fileScroll.Extent.Width > fileScroll.Viewport.Width
                && Aligned(), "columns overflow a narrow split pane with a horizontal scrollbar");
            fileScroll.Offset = new(fileScroll.Extent.Width - fileScroll.Viewport.Width, 0);
            wait(() => fileScroll.Offset.X > 0 && Math.Abs(fileScroll.Offset.X - headerScroll.Offset.X) < 0.1 && Aligned(),
                "scrolling the file rows keeps column headers aligned");
            Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            ColumnInkChecks.Check(window, sortButtons[1], sortMarks[1]);
            if (capture != null) ViewChecks.Save(window, capture, "columns-compact-light");
        }
        finally { window.Close(); }

        foreach (var name in new[] { "Photo.png", "Clip.mp4", "Notes.pdf", "Source.zip", "Page.html", "Photo2.PNG" })
            File.WriteAllText(Path.Combine(folder, name), "");
        var restored = new MainWindow(folder, isolatedSettings);
        try
        {
            restored.Show();
            var definitions = restored.FindControl<Grid>("BrowseHeader")!.ColumnDefinitions;
            wait(() => Enumerable.Range(0, 4).All(i => Math.Abs(definitions[i].ActualWidth - resized[i]) <= 1),
                "custom column widths are restored after reopening");
            var list = restored.FindControl<ListBox>("Files")!;
            FileIcon? Icon(string name) => list.GetVisualDescendants().OfType<FileIcon>()
                .FirstOrDefault(icon => icon.IsEffectivelyVisible && icon.DataContext is Entry e && e.Name == name);
            wait(() => Icon("Photo.png")?.Source != null && Icon("Photo2.PNG")?.Source != null, "image file icons rendered");
            if (OperatingSystem.IsWindows())
                wait(() => Icon("Photo.png")?.Source is Avalonia.Media.Imaging.Bitmap, "Windows shell file icon");
            check(ReferenceEquals(Icon("Photo.png")!.Source, Icon("Photo2.PNG")!.Source), "same extension shares an icon");
            if (capture != null) ViewChecks.Save(restored, capture, "file-icons");
        }
        finally { restored.Close(); }
    }
}
