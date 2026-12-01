using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using AvaFiles.Desktop;

static class ViewChecks
{
    /// <summary>Checks icon command names and states, the View menu, and the parent path label on search results.</summary>
    public static void Run(MainWindow window, Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        string Name(Control control) => AutomationProperties.GetName(control) ?? "";
        var list = Find<ListBox>("Files");

        var labels = list.Items.OfType<Entry>().Select(hit => hit.ParentLabel).ToHashSet();
        check(labels.SetEquals(["Meeting notes" + Path.DirectorySeparatorChar,
            Path.Combine("Archive", "Meeting notes") + Path.DirectorySeparatorChar]), "same-named hits expose distinct parent paths");
        check(Name(Find<Button>("RefreshButton")) == "Refresh" && ToolTip.GetTip(Find<Button>("RefreshButton")) as string == "Refresh (F5)", "refresh name and shortcut");
        check(Name(Find<Button>("CreateButton")) == "New folder", "new folder name");
        check(Name(Find<Button>("SearchButton")) == "Search" && !Find<Button>("SearchButton").Classes.Contains("stop"), "idle search button");

        var expand = Find<Button>("ExpandPreview");
        check(Name(expand) == "Expand preview", "expand name");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(Name(expand) == "Restore preview" && (ToolTip.GetTip(expand) as string)!.Contains("F4"), "restore state");
        expand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(Name(expand) == "Expand preview" && Find<Grid>("Listing").IsVisible, "expand state restored");

        var pin = Find<ToggleButton>("PinPreview");
        pin.IsChecked = true;
        check(Name(pin) == "Unpin preview" && (ToolTip.GetTip(pin) as string)!.StartsWith("Pinned"), "pinned state");
        pin.IsChecked = false;
        check(Name(pin) == "Pin preview", "unpinned state");

        // The View menu opens from the keyboard and holds both theme and row height.
        var view = Find<Button>("ViewButton");
        view.Focus();
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        wait(() => view.Flyout!.IsOpen, "View menu opens with Enter");
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        wait(() => !view.Flyout!.IsOpen, "View menu closes with Esc");

        var light = Find<MenuItem>("LightTheme");
        var dark = Find<MenuItem>("DarkTheme");
        bool wasLight = light.IsChecked;
        string originalRows = Find<TextBlock>("ViewSummary").Text!.Split(" · ")[1];
        light.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => window.ActualThemeVariant == ThemeVariant.Light, "light theme applied");
        check(light.IsChecked && !dark.IsChecked && Find<TextBlock>("ViewSummary").Text!.StartsWith("Light"), "theme radio state");
        Find<MenuItem>("Rows22").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        check(window.Resources["FileRowHeight"] is 22d && Find<TextBlock>("ViewSummary").Text == "Light · 22"
            && Find<MenuItem>("Rows22").IsChecked && !Find<MenuItem>("Rows25").IsChecked, "row height radio state");
        if (capture != null) Save(window, capture, "light");
        dark.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        wait(() => window.ActualThemeVariant == ThemeVariant.Dark, "dark theme applied");

        // Reset the fixture for the remaining desktop checks.
        (wasLight ? light : dark).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Find<MenuItem>("Rows" + originalRows).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    }

    public static void Save(MainWindow window, string path, string suffix)
    {
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.CaptureRenderedFrame()!.Save(Path.ChangeExtension(path, null) + "-" + suffix + ".png", Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }

    public static void CheckTabLayout(MainWindow window, Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var tabs = window.FindControl<StackPanel>("Tabs")!;
        var back = window.FindControl<Button>("BackButton")!;
        var add = window.GetVisualDescendants().OfType<Button>().Single(b => AutomationProperties.GetName(b) == "New tab");
        var go = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Go to…"));
        var scroller = tabs.GetVisualAncestors().OfType<ScrollViewer>().First();
        double X(Control c) => c.TranslatePoint(default, window)!.Value.X;
        wait(() => tabs.Children.Count == 1 && tabs.Bounds.Width > 0, "first tab arranged");
        var first = tabs.Children[0];
        check(Math.Abs(X(first) - X(back)) < 1, "tab strip aligns with navigation");
        check(Math.Abs(X(add) - X(first) - first.Bounds.Width - 4) < 1, "new tab follows the last tab");
        for (int count = 2; count <= 12; count++)
        {
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => tabs.Children.Count == count + 1, "added tab and active close button");
        }
        wait(() => scroller.Extent.Width > scroller.Viewport.Width, "tab strip overflows");
        wait(() => scroller.Offset.X > 0 && X(tabs.Children[^1]) + tabs.Children[^1].Bounds.Width <= X(add),
            "newest tab and close button scroll into view");
        check(X(add) >= X(scroller) + scroller.Bounds.Width && X(add) + add.Bounds.Width <= X(go),
            "new tab stays visible between the overflowing tabs and fixed actions");
        if (capture != null) Save(window, capture, "tabs");
    }
}
