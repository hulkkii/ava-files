using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class GroupingChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-grouping-");
        try
        {
            string downloads = fixture.CreateSubdirectory("Downloads").FullName;
            string projects = fixture.CreateSubdirectory("Projects").FullName;
            var now = DateTime.Now;
            void Write(string folder, string name, DateTime time, int bytes = 10)
            {
                string path = Path.Combine(folder, name);
                File.WriteAllText(path, new string('x', bytes));
                File.SetLastWriteTime(path, time);
            }
            Write(downloads, "today.txt", now.AddMinutes(-5), 30);
            Write(downloads, "notes.md", now.AddMinutes(-10), 20);
            Write(downloads, "yesterday.txt", now.Date.AddDays(-1).AddHours(12));
            Write(downloads, "ancient.md", new DateTime(2019, 5, 1));
            Write(projects, "b.txt", new DateTime(2019, 5, 1));
            Write(projects, "a.txt", now);
            string settings = fixture.CreateSubdirectory("settings").FullName;

            // A second window opened first must not write back its older copy of the folder views.
            var peer = new MainWindow(projects, settings) { Width = 1280, Height = 800 };
            peer.Show();
            var window = new MainWindow(downloads, settings) { Width = 1280, Height = 800 };
            window.Show();
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var list = Find<ListBox>("Files");
                var status = Find<TextBlock>("Status");
                Entry[] Rows(ListBox pane) => pane.Items.OfType<Entry>().ToArray();
                string[] Headings(ListBox pane) => Rows(pane).Where(e => e.IsHeading).Select(e => e.Section!.Name).ToArray();
                void Command(string text)
                {
                    window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
                    Find<TextBox>("PickerQuery").Text = ">" + text;
                    wait(() => Find<ListBox>("PickerList").SelectedItem?.ToString()?.StartsWith(text, StringComparison.OrdinalIgnoreCase) == true, text);
                    window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                }
                wait(() => status.Text == "4 items", "grouping fixture loads");
                list.Focus();

                Command("Group by date modified");
                wait(() => Headings(list).Length == 3, "listing grouped by date");
                check(Headings(list).SequenceEqual(["Today", "Yesterday", "A long time ago"]) && Rows(list)[0].IsHeading,
                    "date groups run newest first");
                check(status.Text == "4 items", "headings are not counted as items");
                check(list.ContainerFromIndex(0) is { Focusable: false }, "heading rows are not keyboard stops");
                if (capture != null) ViewChecks.Save(window, capture, "grouped-by-date");

                list.SelectAll();
                wait(() => list.SelectedItems!.Count == 4, "Select All selects the files");
                check(list.SelectedItems!.OfType<Entry>().All(e => !e.IsHeading), "Select All leaves headings out");
                list.SelectedItems.Clear();

                // Today holds notes.md and today.txt, sorted by name.
                list.SelectedItem = Rows(list).Single(e => e.Name == "today.txt");
                list.ContainerFromItem(list.SelectedItem!)!.Focus();
                window.KeyPressQwerty(PhysicalKey.ArrowDown, RawInputModifiers.None);
                wait(() => list.SelectedItem is Entry { Name: "yesterday.txt" }, "Down skips the next heading");

                var heading = (ListBoxItem)list.ContainerFromIndex(0)!;
                var toggle = heading.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("section-heading"));
                check(Avalonia.Automation.AutomationProperties.GetName(toggle) == "Collapse Today (2 items)", "heading names its action and count");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => !Rows(list).Any(e => e.Name == "today.txt"), "collapsing hides the group's files");
                check(Headings(list).Length == 3 && status.Text == "4 items", "collapsed group keeps its heading");
                window.KeyPressQwerty(PhysicalKey.F5, RawInputModifiers.None);
                wait(() => status.Text == "4 items" && Headings(list).Length == 3, "refresh after collapsing");
                check(!Rows(list).Any(e => e.Name == "today.txt"), "refresh keeps the group collapsed");
                toggle = ((ListBoxItem)list.ContainerFromIndex(0)!).GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("section-heading"));
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => Rows(list).Any(e => e.Name == "today.txt"), "expanding shows the group's files");

                toggle = ((ListBoxItem)list.ContainerFromIndex(0)!).GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("section-heading"));
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => !Rows(list).Any(e => e.Name == "today.txt"), "collapse Today again");
                window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
                Find<TextBox>("PickerQuery").Text = "today.txt";
                wait(() => Find<ListBox>("PickerList").SelectedItem?.ToString()?.Contains("today.txt") == true, "picker finds a file in a collapsed group");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => list.SelectedItem is Entry { Name: "today.txt" }, "picker reveals a file in a collapsed group");
                check(Rows(list).Count(e => !e.IsHeading) == 4, "revealing a file expands its group");

                Command("Sort by size");
                wait(() => Rows(list).Where(e => !e.IsHeading).Select(e => e.Name).Take(2).SequenceEqual(["today.txt", "notes.md"]),
                    "sort by size within groups, largest first");
                var menu = window.PrimaryFolderMenu;
                var groupMenu = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Group by"));
                var sortMenu = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Sort by"));
                var blank = list.TranslatePoint(new Avalonia.Point(120, list.Bounds.Height - 20), window)!.Value;
                window.MouseDown(blank, MouseButton.Right);
                window.MouseUp(blank, MouseButton.Right);
                wait(() => menu.IsOpen, "folder menu opens");
                check(sortMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Size")).IsChecked &&
                    sortMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Descending")).IsChecked,
                    "folder menu marks the current sort");
                menu.Close();
                var sortButton = Find<Button>("SortButton");
                check(Find<TextBlock>("SortLabel").Text == "Sort · Grouped" &&
                    Avalonia.Automation.AutomationProperties.GetName(sortButton) == "Sort and group, sorted by size, descending, grouped by date modified",
                    "toolbar button shows the folder's sort and grouping");
                var sortFlyout = (MenuFlyout)sortButton.Flyout!;
                sortFlyout.ShowAt(sortButton);
                wait(() => sortFlyout.IsOpen, "toolbar sort menu opens");
                var toolbarGroup = sortFlyout.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "Group by"));
                check(toolbarGroup.IsEnabled && toolbarGroup.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Date modified")).IsChecked,
                    "toolbar menu marks the current grouping");
                if (capture != null) ViewChecks.Save(window, capture, "sort-button");
                sortFlyout.Hide();

                // A selection with the widest search mode leaves less room: the toolbar drops text instead of overlapping.
                list.SelectedItem = Rows(list).First(e => !e.IsHeading);
                var preview = Find<Avalonia.Controls.Primitives.ToggleButton>("InspectorToggle");
                double Left(Control c) => c.TranslatePoint(default, window)!.Value.X;
                double Right(Control c) => Left(c) + c.Bounds.Width;
                foreach (int width in new[] { 1280, 1250, 1150, 1060 })
                {
                    window.Width = width;
                    wait(() => Find<StackPanel>("SelectionBar").IsVisible && Math.Abs(window.Bounds.Width - width) < 1, $"window resizes to {width}");
                    Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                    check(Right(sortButton) <= Left(preview) + 0.5 && Right(Find<StackPanel>("SelectionBar")) <= Left(Find<StackPanel>("SearchTools")) + 0.5,
                        $"toolbar commands stay apart at {width} px");
                    if (capture != null && width == 1250) ViewChecks.Save(window, capture, "toolbar-fit");
                }
                check(!Find<TextBlock>("SortLabel").IsVisible || Find<StackPanel>("SelectionActions").IsVisible, "the sort label goes before the selection buttons");
                window.Width = 1280;
                list.SelectedItem = null;
                wait(() => !Find<StackPanel>("SelectionBar").IsVisible && Find<TextBlock>("SortLabel").IsVisible, "the sort label returns with room");

                // Another folder keeps its own view.
                Find<TextBox>("Address").Text = projects;
                Find<TextBox>("Address").Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => status.Text == "2 items", "projects folder loads");
                check(Headings(list).Length == 0 && Rows(list).Select(e => e.Name).SequenceEqual(["a.txt", "b.txt"]),
                    "a folder without a saved view lists by name without groups");
                groupMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Type")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                wait(() => Headings(list).SequenceEqual(["Text"]), "folder menu groups by type");
                groupMenu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, "(None)")).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                wait(() => Headings(list).Length == 0, "folder menu removes grouping");

                list.Focus();
                window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
                wait(() => status.Text == "4 items" && Headings(list).Length == 3, "Downloads keeps its date groups");
                check(window.FindControl<Avalonia.Controls.Shapes.Path>("SizeSort")!.IsVisible, "column header shows the folder's sort");

                // The split pane uses the view saved for the folder it shows.
                window.FindControl<Button>("SplitButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var other = Find<ListBox>("OtherFiles");
                var otherAddress = Find<TextBox>("OtherAddress");
                otherAddress.Focus();
                otherAddress.Text = downloads;
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => Headings(other).Length == 3, "split pane groups a grouped folder");
                otherAddress.Focus();
                otherAddress.Text = projects;
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => Rows(other).Length == 2 && Headings(other).Length == 0, "split pane lists an ungrouped folder");
                if (capture != null) ViewChecks.Save(window, capture, "grouped-split");
            }
            finally { window.Close(); }
            try
            {
                var peerList = peer.FindControl<ListBox>("Files")!;
                wait(() => peerList.ItemCount == 2, "peer window lists Projects");
                peerList.Focus();
                peer.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
                peer.FindControl<TextBox>("PickerQuery")!.Text = ">Sort by size";
                wait(() => peer.FindControl<ListBox>("PickerList")!.SelectedItem?.ToString()?.StartsWith("Sort by size") == true, "peer sort command");
                peer.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => peer.FindControl<Avalonia.Controls.Shapes.Path>("SizeSort")!.IsVisible, "peer window sorts Projects by size");
            }
            finally { peer.Close(); }

            var reopened = new MainWindow(downloads, settings) { Width = 1280, Height = 800 };
            reopened.Show();
            try
            {
                var list = reopened.FindControl<ListBox>("Files")!;
                wait(() => list.Items.OfType<Entry>().Count(e => e.IsHeading) == 3, "a second window's save keeps this window's folder view");
            }
            finally { reopened.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
