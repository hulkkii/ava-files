using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

static class SkippedRepositoryChecks
{
    /// <summary>Checks that a nested repository Git refuses is skipped with a notice, and that the notice can search it too.</summary>
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-skipped-repo-");
        try
        {
            string root = fixture.CreateSubdirectory("Projects").FullName;
            string good = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
            string blocked = Directory.CreateDirectory(Path.Combine(root, "site")).FullName;
            // A .git file that points nowhere makes Git refuse the repository, like one another account owns.
            File.WriteAllText(Path.Combine(blocked, ".git"), "gitdir: missing\n");
            File.WriteAllText(Path.Combine(good, "notes.txt"), "needle in app");
            File.WriteAllText(Path.Combine(blocked, "page.txt"), "needle in site");

            var window = new MainWindow(root, fixture.CreateSubdirectory("Settings").FullName) { Width = 1280, Height = 720 };
            window.Show();
            try
            {
                T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
                var files = Find<ListBox>("Files");
                var strip = Find<Border>("SkippedRepositories");
                var text = Find<TextBlock>("SkippedRepositoriesText");
                var button = Find<Button>("SearchSkippedRepositories");
                var query = Find<TextBox>("Query");
                string[] Hits() => files.Items.OfType<Entry>().Select(entry => entry.FullPath).Distinct().Select(Path.GetFileName).Order().ToArray()!;
                wait(() => files.ItemCount == 2, "the projects folder opens");

                query.Focus();
                query.Text = "needle";
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => strip.IsVisible && Find<Button>("SearchButton").Content as string == "Search", "the search finishes with a skipped repository");
                check(Hits().SequenceEqual(["notes.txt"]), $"the search keeps the other matches ({string.Join(", ", Hits())})");
                check(text.Text == "Skipped “site” · Git could not read its ignore rules" && ToolTip.GetTip(text)?.ToString()!.StartsWith(blocked) == true,
                    $"the notice names the skipped repository ({text.Text})");
                check(Equals(button.Content, "Search “site” too") && AutomationProperties.GetName(button) == "Search “site” too" &&
                    ToolTip.GetTip(button) != null, "the notice offers to search the repository, with a name and tooltip");
                check(!Find<Button>("RecoverButton").IsVisible, "a skipped repository does not replace the results with an error");
                if (capture != null) ViewChecks.Save(window, capture, "search-skipped-repository");

                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => Hits().SequenceEqual(["notes.txt", "page.txt"]) && Find<Button>("SearchButton").Content as string == "Search",
                    "the notice searches the skipped repository without its ignore rules");
                check(!strip.IsVisible && query.IsKeyboardFocusWithin, "the notice closes and focus returns to the query");

                // Go to lists folders as well as files, and a folder choice opens that folder.
                Find<Button>("ExitSearch").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                wait(() => files.ItemCount == 2 && Find<TextBox>("Address").Text == root, "the search closes");
                files.Focus();
                window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
                var pickerQuery = Find<TextBox>("PickerQuery");
                var choices = Find<ListBox>("PickerList");
                wait(() => Find<Border>("Picker").IsVisible && pickerQuery.IsKeyboardFocusWithin, "Go to opens");
                check(pickerQuery.PlaceholderText == "Find a file or folder, or type > for commands", "Go to says it finds folders");
                pickerQuery.Text = "app";
                string[] Choices() => choices.Items.Select(item => item?.ToString() ?? "").ToArray();
                wait(() => Choices().SequenceEqual([$"app{Path.DirectorySeparatorChar}", Path.Combine("app", "notes.txt")]),
                    "Go to lists the folder before its file");
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => Find<TextBox>("Address").Text == good && files.ItemCount == 1, "choosing a folder opens it");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }
}
