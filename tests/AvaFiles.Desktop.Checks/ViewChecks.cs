using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class ViewChecks
{
    /// <summary>Checks icon command names and states, the Settings menu, and the parent path label on search results.</summary>
    public static void Run(MainWindow window, Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        string Name(Control control) => AutomationProperties.GetName(control) ?? "";
        var list = Find<ListBox>("Files");

        void CheckSelectionActionBaselines()
        {
            var actions = Find<StackPanel>("SelectionActions").GetVisualDescendants().OfType<TextBlock>()
                .Where(label => label.IsEffectivelyVisible && label.Text is "Copy" or "Move to…" or "Rename" or "Delete…")
                .ToDictionary(label => label.Text!, label =>
                    label.TranslatePoint(default, window)!.Value.Y + label.TextLayout.TextLines[0].Baseline);
            check(actions.Count == 4 && actions.Values.Max() - actions.Values.Min() < 0.1,
                $"selection command baselines: {string.Join(", ", actions)}");
        }
        CheckSelectionActionBaselines();
        double ResultNameX(int index) => list.ContainerFromIndex(index)!.GetVisualDescendants().OfType<TextBlock>()
            .First(block => block.IsEffectivelyVisible && block.Text == "Planning.txt").TranslatePoint(default, window)!.Value.X;
        double firstX = ResultNameX(0), secondX = ResultNameX(1);
        check(Math.Abs(firstX - secondX) < 1, $"selected and unselected result names align ({firstX}, {secondX})");
        var labels = list.Items.OfType<Entry>().Select(hit => hit.ParentLabel).ToHashSet();
        check(labels.SetEquals(["Meeting notes" + Path.DirectorySeparatorChar,
            Path.Combine("Archive", "Meeting notes") + Path.DirectorySeparatorChar]), "same-named hits expose distinct parent paths");
        check(Name(Find<Button>("RefreshButton")) == "Refresh" && ToolTip.GetTip(Find<Button>("RefreshButton")) as string == "Refresh (F5)", "refresh name and shortcut");
        check(Name(Find<Button>("CreateButton")) == "New folder", "new folder name");
        check(Name(Find<Button>("PasteButton")) == "Paste" && Name(Find<ToggleButton>("FilterToggle")) == "Filters" &&
            Name(Find<ToggleButton>("InspectorToggle")) == "Preview" && Name(Find<Button>("GoToButton")) == "Go to" &&
            Name(Find<Button>("SplitButton")) == "Split", "toolbar command names");
        check(Name(Find<Button>("SearchButton")) == "Search" && !Find<Button>("SearchButton").Classes.Contains("stop"), "idle search button");

        var expand = Find<Button>("ExpandPreview");
        check(Name(expand) == "Expand preview", "expand name");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(Name(expand) == "Restore preview" && (ToolTip.GetTip(expand) as string)!.Contains("F4"), "restore state");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(Name(expand) == "Expand preview" && Find<Grid>("Listing").IsVisible, "expand state restored");

        // The Settings menu opens from the keyboard and holds both theme and row height.
        var view = Find<Button>("ViewButton");
        check(AutomationProperties.GetName(view) == "Settings" && Equals(ToolTip.GetTip(view), "Settings")
            && view.Bounds.Width >= 32 && view.Bounds.Height >= 32, "accessible settings button");
        view.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        wait(() => view.Flyout!.IsOpen, "Settings menu opens with Enter");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        wait(() => !view.Flyout!.IsOpen, "Settings menu closes with Esc");

        var light = Find<MenuItem>("LightTheme");
        var dark = Find<MenuItem>("DarkTheme");
        bool wasLight = light.IsChecked;
        string originalRows = new[] { "22", "25", "28" }.Single(rows => Find<MenuItem>("Rows" + rows).IsChecked);
        light.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => window.ActualThemeVariant == ThemeVariant.Light, "light theme applied");
        check(light.IsChecked && !dark.IsChecked, "theme radio state");
        Find<MenuItem>("Rows22").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        check(window.Resources["FileRowHeight"] is 22d
            && Find<MenuItem>("Rows22").IsChecked && !Find<MenuItem>("Rows25").IsChecked, "row height radio state");
        if (capture != null) Save(window, capture, "light");
        CheckSelectionActionBaselines();
        dark.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => window.ActualThemeVariant == ThemeVariant.Dark, "dark theme applied");

        // Mica and Acrylic are offered on Windows 11. Without a granted backdrop, as in a headless
        // render, the choice is kept but the window keeps its solid River background.
        var solid = Find<MenuItem>("MaterialSolid");
        check(solid.IsVisible == OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000), "materials offered only on Windows 11");
        if (solid.IsVisible)
        {
            var solidBackground = window.Background;
            foreach (var (name, level) in new[] { ("MaterialMica", WindowTransparencyLevel.Mica), ("MaterialAcrylic", WindowTransparencyLevel.AcrylicBlur) })
            {
                Find<MenuItem>(name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                check(Find<MenuItem>(name).IsChecked && !solid.IsChecked && window.TransparencyLevelHint.Contains(level), name + " requested");
                check(window.ActualTransparencyLevel != level && window.AppliedMaterial == WindowTransparencyLevel.None
                    && ReferenceEquals(window.Background, solidBackground), name + " refused keeps the solid background");
            }
            solid.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            check(solid.IsChecked && window.TransparencyLevelHint.SequenceEqual([WindowTransparencyLevel.None]), "solid window restored");
        }

        // Reset the fixture for the remaining desktop checks.
        (wasLight ? light : dark).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Find<MenuItem>("Rows" + originalRows).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    public static void SetPreview(Window window, bool open)
    {
        var toggle = window.FindControl<ToggleButton>("InspectorToggle")!;
        toggle.IsChecked = open;
        toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    public static void CheckPreviewPreference(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-preview-preference-");
        try
        {
            string folder = fixture.CreateSubdirectory("Downloads").FullName;
            string profile = fixture.CreateSubdirectory("Settings").FullName;
            string installer = Path.Combine(folder, "AvaFiles-Setup-1.4.0-x64.exe");
            File.WriteAllBytes(installer, [(byte)'M', (byte)'Z', 0, 0]);
            File.WriteAllBytes(Path.Combine(folder, "data.bin"), [0, 1, 2]);
            File.WriteAllText(Path.Combine(folder, "Notes.txt"), "Preview only when enabled.");
            File.WriteAllText(Path.Combine(folder, "example.com"), "server_name example.com;");

            var window = new MainWindow(folder, profile) { Width = 1280, Height = 720 };
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            void Select(string name)
            {
                var files = Find<ListBox>("Files");
                files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == name);
                files.ContainerFromItem(files.SelectedItem!)!.Focus();
            }
            try
            {
                window.Show();
                wait(() => Find<ListBox>("Files").ItemCount == 4 && Find<ToggleButton>("InspectorToggle").Bounds.Width > 0, "preview fixture is ready");
                var inspector = Find<Border>("Inspector");
                var toggle = Find<ToggleButton>("InspectorToggle");
                Select("Notes.txt");
                window.KeyPressQwerty(PhysicalKey.F6, RawInputModifiers.None);
                check(!inspector.IsVisible && toggle.IsChecked != true, "selection and F6 leave the preview closed by default");
                Find<ListBox>("Files").SelectedIndex = -1;

                window.UpdateLayout();
                using var frame = window.CaptureRenderedFrame();
                var center = toggle.TranslatePoint(new Point(toggle.Bounds.Width / 2, toggle.Bounds.Height / 2), window)!.Value;
                window.MouseDown(center, MouseButton.Left);
                window.MouseUp(center, MouseButton.Left);
                wait(() => inspector.IsVisible && Find<TextBlock>("PreviewName").Text == "Downloads", "the toggle opens the pane without a selection");
                if (capture != null) Save(window, capture, "preview-no-selection");
                Select(Path.GetFileName(installer));
                wait(() => Find<ScrollViewer>("FileDetails").IsVisible, "installer opens its file details");
                check(!Find<Button>("PreviewAskRiverCode").IsVisible, "the preview hides Ask when River Code is unavailable");
                check(Find<TextBlock>("DetailsType").Text == "Application" && Find<TextBlock>("DetailsSize").Text == "4 B" &&
                    Find<SelectableTextBlock>("DetailsLocation").Text == folder && !string.IsNullOrEmpty(Find<TextBlock>("DetailsModified").Text),
                    "details show the file type, size, location, and modified time");
                if (capture != null) Save(window, capture, "file-details");
                window.KeyPressQwerty(PhysicalKey.F6, RawInputModifiers.None);
                wait(() => Find<SelectableTextBlock>("DetailsType").IsFocused, "F6 focuses the first file detail");
                foreach (string name in new[] { "DetailsType", "DetailsSize", "DetailsLocation", "DetailsModified" })
                {
                    var value = Find<SelectableTextBlock>(name);
                    wait(() => value.IsFocused, $"{name} is reachable using the keyboard");
                    window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
                    window.KeyPressQwerty(PhysicalKey.C, RawInputModifiers.Control);
                    var copied = window.Clipboard!.TryGetTextAsync();
                    wait(() => copied.IsCompleted, "clipboard text available");
                    check(copied.GetAwaiter().GetResult() == value.Text, $"Ctrl+C copies {name} as text");
                    if (name != "DetailsModified") window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
                }
                window.KeyPressQwerty(PhysicalKey.F6, RawInputModifiers.None);
                wait(() => Find<ListBox>("Files").IsKeyboardFocusWithin, "F6 returns focus from the details to the file list");
                window.Width = 860;
                wait(() => window.Bounds.Width == 860 && Find<ScrollViewer>("FileDetails").IsVisible, "details remain open on resize");
                if (capture != null) Save(window, capture, "file-details-compact");
                var location = Find<SelectableTextBlock>("DetailsLocation");
                window.UpdateLayout();
                using var detailsFrame = window.CaptureRenderedFrame();
                var locationPoint = location.TranslatePoint(new Point(5, 6), window)!.Value;
                window.MouseDown(locationPoint, MouseButton.Left);
                window.MouseUp(locationPoint, MouseButton.Left);
                wait(() => location.IsFocused, "clicking the compact location field focuses the text");
                window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.Control);
                check(location.SelectedText == folder, "the full location can be selected in the compact drawer");
                if (capture != null) Save(window, capture, "file-details-selected");
                Select("data.bin");
                wait(() => Find<ScrollViewer>("FileDetails").IsVisible && Find<TextBlock>("DetailsType").Text == "BIN", "unrecognized binary also shows details");
                Select("Notes.txt");
                wait(() => Find<AvaloniaEdit.TextEditor>("CodeView").IsVisible && !Find<ScrollViewer>("FileDetails").IsVisible, "open pane follows a switch to text");
                Select("example.com");
                var editor = Find<AvaloniaEdit.TextEditor>("CodeView");
                wait(() => editor.IsVisible && editor.Text == "server_name example.com;", "a text file named after a domain previews as text");
                window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
                wait(() => !inspector.IsVisible, "Escape dismisses the compact drawer");
                window.Width = 1280;
                wait(() => inspector.IsVisible && editor.IsVisible, "widening restores the remembered preview after Escape");
            }
            finally { window.Close(); }

            window = new MainWindow(folder, profile);
            try
            {
                window.Show();
                wait(() => Find<Border>("Inspector").IsVisible && Find<ListBox>("Files").ItemCount == 4, "a new window restores the open preference");
                Select("Notes.txt");
                window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None);
                wait(() => !Find<Border>("Inspector").IsVisible && Find<ListBox>("Files").IsKeyboardFocusWithin, "Space closes the pane and preserves focus");
            }
            finally { window.Close(); }

            window = new MainWindow(folder, profile);
            try
            {
                window.Show();
                wait(() => Find<ListBox>("Files").ItemCount == 4, "closed preference window loads");
                Select(Path.GetFileName(installer));
                check(!Find<Border>("Inspector").IsVisible && Find<ToggleButton>("InspectorToggle").IsChecked != true, "a new window restores the closed preference");
            }
            finally { window.Close(); }
        }
        finally { fixture.Delete(true); }
    }

    public static void Save(Window window, string path, string suffix)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()!.Save(Path.ChangeExtension(path, null) + "-" + suffix + ".png", Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    public static void CheckTabLayout(MainWindow window, string folder, Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var tabs = window.FindControl<StackPanel>("Tabs")!;
        var back = window.FindControl<Button>("BackButton")!;
        var files = window.FindControl<ListBox>("Files")!;
        var address = window.FindControl<TextBox>("Address")!;
        var status = window.FindControl<TextBlock>("Status")!;
        var add = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "New tab");
        var captions = window.FindControl<StackPanel>("CaptionButtons")!;
        var scroller = tabs.GetVisualAncestors().OfType<ScrollViewer>().First();
        double X(Control c) => c.TranslatePoint(default, window)!.Value.X;
        IEnumerable<Button> ButtonsIn(Control chip) => chip.GetVisualDescendants().OfType<Button>();
        Button CloseIn(Control chip) => ButtonsIn(chip).Single(b => b.Classes.Contains("tab-close"));
        Button LabelIn(Control chip) => ButtonsIn(chip).Single(b => b.Classes.Contains("tab-label"));
        Border Active() => tabs.Children.OfType<Border>().Single(b => b.Classes.Contains("active"));
        void ClickAt(Button control)
        {
            var centre = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
            window.MouseDown(centre, MouseButton.Left);
            window.MouseUp(centre, MouseButton.Left);
        }
        void OpenSecondTab()
        {
            window.KeyPressQwerty(PhysicalKey.T, RawInputModifiers.Control);
            wait(() => tabs.Children.Count == 2 && CloseIn(Active()).Bounds.Width > 0, "second tab is ready");
        }
        wait(() => tabs.Children.Count == 1 && CloseIn(tabs.Children[0]).Bounds.Width > 0 && files.ItemCount > 0, "first tab arranged");
        var first = tabs.Children[0];
        check(Math.Abs(X(first) - X(back)) < 1, "tab strip aligns with navigation");
        check(Math.Abs(X(add) - X(first) - first.Bounds.Width - 4) < 1, "new tab follows the last tab");
        check(ToolTip.GetTip(CloseIn(first)) as string == "Close tab (Ctrl+W)", "single tab has a close button and shortcut tooltip");

        window.Width = 1230;
        OpenSecondTab();
        string archive = Path.Combine(folder, "Archive");
        address.Focus();
        address.Text = archive;
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        wait(() => LabelIn(Active()).Tag as string == "Archive" && CloseIn(Active()).Bounds.Width > 0
            && files.ItemCount == 1 && back.IsEnabled, "second tab has its own folder and history");
        files.SelectedIndex = 0;
        var selected = files.SelectedItem;
        var listing = files.ItemsSource;
        var firstClose = CloseIn(tabs.Children[0]);
        check(ToolTip.GetTip(firstClose) as string == AutomationProperties.GetName(firstClose), "inactive close identifies its tab");
        if (capture != null) Save(window, capture, "tabs-normal");
        ClickAt(firstClose);
        wait(() => tabs.Children.Count == 1 && files.IsKeyboardFocusWithin, "pointer click closes the inactive first tab and focuses the listing");
        check(address.Text == archive && ReferenceEquals(files.ItemsSource, listing) && files.SelectedItem == selected && back.IsEnabled,
            "closing an inactive tab preserves the active folder, selection and history");
        back.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => address.Text == folder && files.ItemCount > 1, "active tab can still navigate back");

        window.Width = 860;
        wait(() => window.Bounds.Width == 860, "compact window arranged");
        for (int count = 2; count <= 12; count++)
        {
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => tabs.Children.Count == count && tabs.Children[^1].Classes.Contains("active"), "added tab becomes active");
        }
        // Navigation rebuilds the strip, then posts BringIntoView for the new active tab.
        wait(() => status.Text!.EndsWith("items") && scroller.Offset.X > 0 &&
            CloseIn(Active()).Bounds.Width > 0 && X(Active()) + Active().Bounds.Width <= X(add),
            "final tab loaded, arranged and scrolled into view");
        var newest = Active();
        var close = CloseIn(newest);
        var label = LabelIn(newest);
        check(tabs.Children.All(c => CloseIn(c).Bounds.Width > 0), "every tab has a close button");
        check(!close.GetVisualAncestors().OfType<Button>().Any() && !label.GetVisualDescendants().OfType<Button>().Any(),
            "label and close are sibling buttons, not nested");
        check(AutomationProperties.GetName(close) == $"Close tab {label.Tag}" && AutomationProperties.GetName(label) == label.Tag as string,
            "tab buttons have accessible names");
        check(newest.Background != null && label.Background is Avalonia.Media.ISolidColorBrush { Color.A: 0 },
            "active background belongs to the chip shared by label and close");
        check(X(close) > X(label) + label.Bounds.Width - 1 && X(close) + close.Bounds.Width <= X(newest) + newest.Bounds.Width,
            "close sits inside the active chip, right of the label");
        check(X(add) >= X(newest) + newest.Bounds.Width, "new tab button stays outside the chip");
        check(tabs.Children.Take(tabs.Children.Count - 1).All(c => c is Border { Background: null } || c.IsPointerOver), "inactive tabs keep a plain background");
        wait(() => scroller.Extent.Width > scroller.Viewport.Width, "tab strip overflows");
        wait(() => scroller.Offset.X > 0 && X(close) + close.Bounds.Width <= X(add),
            "newest tab and close button scroll into view");
        check(X(add) >= X(scroller) + scroller.Bounds.Width && X(add) + add.Bounds.Width <= X(captions) - 36,
            "new tab stays visible ahead of the title drag area and window buttons");
        if (capture != null) Save(window, capture, "tabs");
        var tabList = window.FindControl<Button>("TabListButton")!;
        check(tabList.IsEffectivelyVisible, "overflow offers the complete tab list");
        tabList.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        var menu = (MenuFlyout)tabList.Flyout!;
        wait(() => menu.IsOpen && menu.Items.Count == tabs.Children.Count, "open tab list using the keyboard");
        var choices = menu.Items.OfType<MenuItem>().ToArray();
        check(choices.Select(item => item.Header).Distinct().Count() == tabs.Children.Count, "same-folder tabs have distinct menu entries");
        choices[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        menu.Hide();
        wait(() => tabs.Children.IndexOf(Active()) == 0, "activate an offscreen tab through the tab list");

        var target = (Border)tabs.Children[2];
        LabelIn(target).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => tabs.Children.Count == 12 && tabs.Children.IndexOf(Active()) == 2
            && status.Text!.EndsWith("items") && CloseIn(Active()).Bounds.Width > 0
            && X(CloseIn(Active())) >= X(scroller) && X(CloseIn(Active())) + CloseIn(Active()).Bounds.Width <= X(scroller) + scroller.Bounds.Width,
            "clicking a tab label selects it and brings its close button into view");

        ClickAt(CloseIn(Active()));
        wait(() => tabs.Children.Count == 11 && tabs.Children.IndexOf(Active()) == 2, "close removes the active tab and selects its neighbour");
        while (tabs.Children.Count > 1)
        {
            int before = tabs.Children.Count;
            CloseIn(Active()).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => tabs.Children.Count == before - 1, "closing tabs one by one");
        }

        OpenSecondTab();
        var split = window.FindControl<Button>("SplitButton")!;
        var other = window.FindControl<ListBox>("OtherFiles")!;
        split.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => other.IsEffectivelyVisible && other.ItemCount > 0, "second pane ready");
        other.SelectedIndex = 0;
        var otherSelection = other.SelectedItem;
        other.Focus();
        window.KeyPressQwerty(PhysicalKey.W, RawInputModifiers.Control);
        wait(() => tabs.Children.Count == 1, "Ctrl+W closes the active tab from the second pane");
        check(other.SelectedItem == otherSelection && other.IsKeyboardFocusWithin, "Ctrl+W preserves secondary-pane selection and focus");
        split.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        var maximize = window.FindControl<Button>("MaximizeButton")!;
        maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => window.WindowState == WindowState.Maximized && AutomationProperties.GetName(maximize) == "Restore window",
            "maximize updates window state and restore command");
        maximize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => window.WindowState == WindowState.Normal && AutomationProperties.GetName(maximize) == "Maximize",
            "restore returns to the normal window");
        var minimize = captions.Children.OfType<Button>().Single(b => AutomationProperties.GetName(b) == "Minimize");
        minimize.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        wait(() => window.WindowState == WindowState.Minimized, "minimize uses the window state");
        window.WindowState = WindowState.Normal;
        var finalClose = CloseIn(Active());
        wait(() => finalClose.Bounds.Width > 0 && scroller.Offset.X == 0, "final tab close button visible");
        ClickAt(finalClose);
        wait(() => !window.IsVisible, "clicking the final tab close button closes the window");
    }
}
