using System.IO.Compression;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using AvaFiles.Core;
using AvaFiles.Desktop;

static class BreadcrumbChecks
{
    internal static void Run(string root, string settings, ArchiveChecks.WaitFor wait, Action<bool, string> check, string? capture)
    {
        string projects = Directory.CreateDirectory(Path.Combine(root, "projects")).FullName;
        string personal = Directory.CreateDirectory(Path.Combine(projects, "personal")).FullName;
        Directory.CreateDirectory(Path.Combine(personal, "src"));
        Directory.CreateDirectory(Path.Combine(personal, "tests"));
        File.WriteAllText(Path.Combine(personal, "README.md"), "# Personal projects");
        var zip = Path.Combine(personal, "source.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
            archive.CreateEntry("src/lib/file.cs");

        var window = new MainWindow(personal, Path.Combine(settings, "breadcrumb-fixture")) { Width = 1280 };
        window.UseWindowsTitleBar();
        window.Show();
        try
        {
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            var bar = Find<BreadcrumbBar>("Breadcrumbs");
            var address = Find<TextBox>("Address");
            var list = Find<ListBox>("Files");
            Button? Part(BreadcrumbBar host, string name) => ((StackPanel)host.Child!).Children.OfType<Button>()
                .FirstOrDefault(b => AutomationProperties.GetName(b) == name);
            void Click(Control control)
            {
                var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            void Key(PhysicalKey key, RawInputModifiers mods = RawInputModifiers.None) => window.KeyPressQwerty(key, mods);
            wait(() => list.ItemCount == 4 && Part(bar, "Go to projects") is { Bounds.Width: > 0 });
            void CheckHeaderBand()
            {
                var band = Find<Border>("BrowseHeaderBand");
                var listing = Find<Grid>("Listing");
                var origin = band.TranslatePoint(default, listing)!.Value;
                check(origin.X == 0 && band.Bounds.Width == listing.Bounds.Width, "column-header background reaches both pane edges");
                var columns = Find<Grid>("BrowseHeader");
                check(columns.TranslatePoint(default, listing)!.Value.X == 14, "column labels retain the file-row inset");
            }
            void CheckHeader()
            {
                double Y(Control c) => c.TranslatePoint(default, window)!.Value.Y;
                CheckHeaderBand();
                var tabs = Find<StackPanel>("Tabs");
                var captions = Find<StackPanel>("CaptionButtons");
                var query = Find<TextBox>("Query");
                var commands = Find<DockPanel>("CommandBar");
                var sidebar = Find<Border>("Sidebar");
                var labels = commands.GetVisualDescendants().OfType<TextBlock>()
                    .Where(b => b.IsEffectivelyVisible && b.Text is "Paste" or "Contents" or "Filters" or "Preview" or "Go to…" or "Split")
                    .Select(b => Y(b) + b.TextLayout.TextLines[0].Baseline).ToArray();
                check(labels.Length >= 5 && labels.Max() - labels.Min() <= 1, $"command text baselines align ({string.Join(", ", labels)})");
                var activeTab = tabs.Children.Single(c => c.Classes.Contains("active"));
                check(Math.Abs(Y(activeTab) + activeTab.Bounds.Height - Y(captions) - captions.Bounds.Height) <= 1,
                    "the active tab reaches the navigation row below");
                check(Y(query) >= Y(captions) + captions.Bounds.Height && Math.Abs(Y(query) - Y(bar)) <= 1,
                    "address and search share the navigation row");
                check(Y(commands) >= Y(query) + query.Bounds.Height && Y(sidebar) >= Y(commands) + commands.Bounds.Height,
                    "commands and search options span the window above the sidebar and files");
            }
            CheckHeader();
            check(address.Opacity == 0 && !address.IsHitTestVisible, "breadcrumb corners have no editor border behind them");
            if (capture != null) ViewChecks.Save(window, capture, "breadcrumbs");
            list.Focus();
            Key(PhysicalKey.L, RawInputModifiers.Control | RawInputModifiers.Shift);
            wait(() => Part(bar, "Go to projects")!.IsFocused);
            if (capture != null)
            {
                ViewChecks.Save(window, capture, "breadcrumbs-focus");
                Find<MenuItem>("LightTheme").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                ViewChecks.Save(window, capture, "breadcrumbs-focus-light");
                Find<MenuItem>("DarkTheme").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            }
            Click(Part(bar, "Go to projects")!);
            wait(() => address.Text == projects && list.Items.OfType<Entry>().Any(e => e.Name == "personal"));
            Click(Find<Button>("BackButton"));
            wait(() => address.Text == personal);
            Click(Part(bar, "Edit path, personal")!);
            wait(() => address.IsFocused && address.SelectedText == personal && !bar.IsVisible);
            check(address.Opacity == 1 && address.IsHitTestVisible && address.CornerRadius == bar.CornerRadius,
                "path editing restores a single frame with the same corner radius");
            if (capture != null) ViewChecks.Save(window, capture, "address-edit");
            var suggestions = Find<Border>("Suggestions");
            bool Suggested(string path) => suggestions.IsVisible && suggestions.GetVisualDescendants().OfType<Button>().Any(b => Equals(b.Tag, path));
            wait(() => Suggested(projects), "recent parent suggested");
            window.KeyTextInput(Path.Combine(personal, "sr"));
            var source = Path.Combine(personal, "src");
            wait(() => Suggested(source), "local path completion");
            Key(PhysicalKey.ArrowDown);
            Key(PhysicalKey.Tab);
            wait(() => address.Text == source + Path.DirectorySeparatorChar && address.IsFocused, "tab fills the path without navigating");
            address.SelectAll();
            window.KeyTextInput(Path.Combine(personal, "sr"));
            wait(() => Suggested(source), "suggestion after editing the completed path");
            Key(PhysicalKey.ArrowDown);
            Key(PhysicalKey.Enter);
            wait(() => address.Text == source && !suggestions.IsVisible, "enter opens the suggested folder");
            Click(Find<Button>("BackButton"));
            wait(() => address.Text == personal && Part(bar, "Go to projects") is { Bounds.Width: > 0 });
            var segment = Part(bar, "Go to projects")!;
            var point = segment.TranslatePoint(new Point(8, 8), window)!.Value;
            window.MouseDown(point, MouseButton.Right);
            window.MouseUp(point, MouseButton.Right);
            wait(() => segment.ContextMenu!.IsOpen, "breadcrumb context menu");
            check(segment.ContextMenu!.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "Open in other pane")), "breadcrumb offers split navigation");
            segment.ContextMenu.Close();
            var arrow = Part(bar, $"Subfolders of {projects}")!;
            Click(arrow);
            var children = (MenuFlyout)Avalonia.Controls.Primitives.FlyoutBase.GetAttachedFlyout(arrow)!;
            wait(() => children.IsOpen && children.Items.OfType<MenuItem>().Any(item => Equals(item.Header, "personal")),
                "chevron lists the parent folder's children");
            children.Hide();
            list.Focus();
            Key(PhysicalKey.L, RawInputModifiers.Control);
            wait(() => address.IsFocused && address.SelectedText == personal);
            window.KeyTextInput("discard this edit");
            Key(PhysicalKey.Escape);
            wait(() => address.Text == personal && list.IsKeyboardFocusWithin && bar.IsVisible);

            Click(Find<Button>("SplitButton"));
            var other = Find<BreadcrumbBar>("OtherBreadcrumbs");
            var otherAddress = Find<TextBox>("OtherAddress");
            wait(() => Part(other, "Go to projects") is { Bounds.Width: > 0 });
            CheckHeaderBand();
            Find<ListBox>("OtherFiles").Focus();
            Key(PhysicalKey.L, RawInputModifiers.Control | RawInputModifiers.Shift);
            wait(() => Part(other, "Go to projects")!.IsFocused);
            Key(PhysicalKey.ArrowRight);
            wait(() => Part(other, "Edit path, personal")!.IsFocused);
            Key(PhysicalKey.ArrowLeft);
            Key(PhysicalKey.Enter);
            wait(() => otherAddress.Text == projects && address.Text == personal);
            check(Find<ListBox>("OtherFiles").IsKeyboardFocusWithin, "secondary breadcrumb navigation returns focus to its files");
            Key(PhysicalKey.L, RawInputModifiers.Control);
            wait(() => otherAddress.IsFocused && otherAddress.SelectedText == projects);
            wait(() => Suggested(source), "right address uses shared history");
            if (capture != null)
            {
                Find<MenuItem>("LightTheme").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                ViewChecks.Save(window, capture, "address-right-light");
                Find<MenuItem>("DarkTheme").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            }
            var remove = suggestions.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == $"Remove {source} from history");
            Click(remove);
            wait(() => otherAddress.IsFocused && !Suggested(source) && Suggested(personal), "remove just one history entry");
            Key(PhysicalKey.Escape);
            Click(Find<Button>("SplitButton"));

            list.Focus();
            Key(PhysicalKey.L, RawInputModifiers.Control);
            window.KeyTextInput(new ArchiveLocation(zip, "src/lib").ToString());
            Key(PhysicalKey.Enter);
            wait(() => bar.IsVisible && Part(bar, "Go to source.zip") is { Bounds.Width: > 0 });
            Click(Part(bar, "Go to source.zip")!);
            wait(() => address.Text == new ArchiveLocation(zip, "").ToString() && list.Items.OfType<Entry>().Any(e => e.Name == "src"));
            Click(Part(bar, "Go to personal")!);
            wait(() => address.Text == personal);

            string deep = personal;
            for (int i = 0; i < 7; i++) deep = Path.Combine(deep, $"long-directory-name-{i}");
            Directory.CreateDirectory(deep);
            window.Width = 860;
            list.Focus();
            Key(PhysicalKey.L, RawInputModifiers.Control);
            window.KeyTextInput(deep);
            Key(PhysicalKey.Enter);
            wait(() => address.Text == deep && bar.IsVisible && Part(bar, "Show parent folders") is { Bounds.Width: > 0 });
            var leaf = Part(bar, "Edit path, long-directory-name-6")!;
            var end = leaf.TranslatePoint(new Point(leaf.Bounds.Width, 0), bar)!.Value.X;
            check(end <= bar.Bounds.Width && leaf.Bounds.Width > 0, "current folder fits the narrow breadcrumb");
            CheckHeader();
            window.MouseMove(new Point(700, 300));
            if (capture != null) ViewChecks.Save(window, capture, "breadcrumbs-compact");
            var overflow = Part(bar, "Show parent folders")!;
            Click(overflow);
            var menu = (MenuFlyout)overflow.Flyout!;
            wait(() => menu.IsOpen);
            var parent = menu.Items.OfType<MenuItem>().Single(i => ToolTip.GetTip(i) as string == projects);
            parent.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => address.Text == projects);
        }
        finally { window.Close(); }
    }
}
