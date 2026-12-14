using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

/// <summary>The default search mode lists name matches under File names and line matches under Contents.</summary>
static class CombinedSearchChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-combined-");
        try
        {
            string root = fixture.CreateSubdirectory("Project").FullName;
            string parser = Path.Combine(root, "parser.cs");
            File.WriteAllText(parser, "namespace Demo;\nclass Parser { }\n");
            string notes = Path.Combine(root, "notes.txt");
            File.WriteAllText(notes, "the parser runs first\nunrelated\nparser again\n");
            string tools = Directory.CreateDirectory(Path.Combine(root, "parser-tools")).FullName;
            File.WriteAllText(Path.Combine(root, "readme.md"), "nothing to see");

            var window = new MainWindow(root, fixture.CreateSubdirectory("settings").FullName) { Width = 1280, Height = 800 };
            window.Show();
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var status = Find<TextBlock>("Status");
                var query = Find<TextBox>("Query");
                var mode = Find<ComboBox>("Mode");
                Entry[] Items() => files.Items.OfType<Entry>().ToArray();
                string[] Headings() => Items().Where(e => e.IsHeading).Select(e => e.Section!.Name).ToArray();
                wait(() => status.Text == "4 items", "combined search fixture loads");
                check(mode.SelectedIndex == 0 && Equals(((ComboBoxItem)mode.SelectedItem!).Content, "Names and contents"),
                    "searches match names and contents by default");

                query.Text = "parser";
                query.Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => status.Text!.StartsWith("2 matching names  ·  3 matching lines"), "names and contents search finishes");
                var items = Items();
                check(Headings().SequenceEqual(["File names", "Contents"]) && items[0].Section?.Name == "File names",
                    "File names comes first, then Contents");
                int contents = Array.FindIndex(items, e => e.Section?.Name == "Contents");
                check(items[1..contents].Select(e => e.FullPath).ToHashSet().SetEquals([parser, tools]) &&
                    items[1..contents].All(e => e.IsNameMatch && e.Line == null),
                    "File names lists the matching file and folder");
                var lines = items[(contents + 1)..];
                check(lines.Where(e => e.GroupStart).Select(e => e.FullPath).ToHashSet().SetEquals([parser, notes]) &&
                    lines.Single(e => e.FullPath == parser).Line == 2 && lines.Count(e => e.FullPath == notes) == 2,
                    "Contents groups the matching lines by file, including a file that also matched by name");
                check(status.Text!.EndsWith("2 files"), "the summary counts names, lines and files");
                check(files.ContainerFromIndex(0) is { Focusable: false }, "result headings are not keyboard stops");
                if (capture != null) ViewChecks.Save(window, capture, "search-names-and-contents");

                Button Toggle(int index) => ((ListBoxItem)files.ContainerFromIndex(index)!).GetVisualDescendants().OfType<Button>()
                    .First(b => b.Classes.Contains("section-heading"));
                Toggle(0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => Items().Length == lines.Length + 2 && Items()[1].Section?.Name == "Contents", "collapsing File names hides name matches");
                Toggle(0).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => Items().Length == items.Length && Items()[1].IsNameMatch, "expanding File names shows them again");
                Toggle(contents).Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => Items().Length == contents + 1, "Enter on the Contents heading hides line matches");
                Toggle(contents).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => Items().Length == items.Length, "expanding Contents shows them again");
                files.SelectedItems!.Clear();
                files.Focus();
                window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.Shift);
                wait(() => files.SelectedItem is Entry { IsHeading: false }, "Shift+F3 selects a match in a list that starts with a heading");

                files.SelectedItem = items[1];
                files.ContainerFromIndex(1)!.Focus();
                window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
                window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
                wait(() => files.SelectedItem is Entry { IsHeading: false, IsNameMatch: false }, "next match steps over the Contents heading");

                mode.SelectedIndex = 1;
                wait(() => status.Text!.StartsWith("3 matching lines"), "Contents searches only the file contents");
                check(Headings().Length == 0 && !Items().Any(e => e.IsNameMatch), "a contents search has no headings");

                var sort = ((MenuFlyout)Find<Button>("SortButton").Flyout!).Items.OfType<MenuItem>().Single(i => Equals(i.Header, "Sort by"));
                void Sort(string label) => sort.Items.OfType<MenuItem>().Single(i => Equals(i.Header, label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Sort("Size");
                wait(() => Items().Select(e => e.FullPath).SequenceEqual([notes, notes, parser]), "sort line matches by size");
                Button Fold() => files.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible && b.DataContext is Entry { Group.Multiple: true });
                Fold().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(files.ItemCount == 2, "collapse a file after sorting line matches");
                Sort("Ascending");
                wait(() => Items().Select(e => e.FullPath).SequenceEqual([parser, notes]), "sorting keeps folded matches hidden");
                files.SelectedIndex = 0;
                files.Focus();
                window.KeyPressQwerty(PhysicalKey.F3, RawInputModifiers.None);
                check(files.SelectedItem is Entry { Name: "notes.txt", Line: 1 }, "F3 follows the visible sort order");
                Fold().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                check(Items().Select(e => e.Line).SequenceEqual([2, 1, 3]), "expand a sorted file in line order");

                mode.SelectedIndex = 2;
                wait(() => status.Text!.StartsWith("2 matching items"), "File names searches only the names");

                query.Text = "readme";
                mode.SelectedIndex = 0;
                wait(() => status.Text == "1 matching name", "a name-only match in the default mode");
                check(Headings().SequenceEqual(["File names"]), "File names shows without an empty Contents heading");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
