using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using AvaFiles.Desktop;

/// <summary>River Code threads in the status bar, read through a fake provider and through a stand-in t3 command.</summary>
static class RiverCodeThreadChecks
{
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check, string? capture)
    {
        var now = DateTimeOffset.UtcNow;
        CheckReplies(check, now);
        CheckCommand(check);

        var fixture = Directory.CreateTempSubdirectory("ava-river-");
        var fake = new FakeRiver();
        var previous = MainWindow.ResolveAssistant;
        var t3 = new FakeRiver();
        MainWindow.ResolveAssistant = choice => Task.FromResult<(CodeAssistant?, IRiverCodeThreads?)>(
            choice == "t3code" ? (CodeAssistant.T3, t3) : (CodeAssistant.River, fake));
        MainWindow? window = null;
        try
        {
            string project = fixture.CreateSubdirectory("Project").FullName;
            string nested = Directory.CreateDirectory(Path.Combine(project, "src")).FullName;
            string inner = Directory.CreateDirectory(Path.Combine(project, "tools")).FullName;
            string outside = fixture.CreateSubdirectory("Elsewhere").FullName;
            File.WriteAllText(Path.Combine(project, "readme.md"), "x");
            var threads = new List<RiverThread>
            {
                new("t-done", "Build the release", "completed", "rivercode://threads/env/t-done", now.AddMinutes(-12), "gpt"),
                new("t-run", "Improve the layout", "running", "rivercode://threads/env/t-run", now.AddMinutes(-1), "claude"),
                new("t-wait", "Approve the migration", "waiting", "rivercode://threads/env/t-wait", now.AddMinutes(-30), "claude"),
            };
            var innerThreads = new RiverThread[] { new("t-inner", "Tune the tools", "running", "rivercode://threads/env/t-inner", now, null) };
            // "tools" is a project of its own inside the first one.
            fake.Reply = (folder, id) =>
                id == "outer" || (id == null && (folder == project || folder == nested)) ? new(RiverListOutcome.Threads, threads.ToArray(), "outer")
                : id == "inner" || (id == null && folder == inner) ? new(RiverListOutcome.Threads, innerThreads, "inner")
                : RiverThreadList.NoProject;

            window = new MainWindow(project, fixture.CreateSubdirectory("settings").FullName) { Width = 1280, Height = 800 };
            var opened = new List<Uri>();
            window.OpenRiverCode = uri => { opened.Add(uri); return Task.FromResult(true); };
            window.Show();
            T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
            double Left(Control c) => c.TranslatePoint(default, window)!.Value.X;
            double Right(Control c) => Left(c) + c.Bounds.Width;
            void Open(string folder, string label)
            {
                Find<TextBox>("Address").Text = folder;
                Find<TextBox>("Address").Focus();
                window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
                wait(() => window.FindControl<TextBox>("Address")!.Text == folder && Find<TextBlock>("Status").Text!.EndsWith("items"), label);
            }
            var button = Find<Button>("RiverThreadsButton");
            var status = Find<TextBlock>("Status");
            wait(() => status.Text == "3 items" && window.RiverReady.IsCompleted, "river fixture loads and looks for t3 off the UI thread");

            ViewChecks.SetPreview(window, true);
            var ask = Find<Button>("PreviewAskRiverCode");
            check(!ask.IsVisible, "Ask is hidden without a preview selection");
            var files = Find<ListBox>("Files");
            files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == "readme.md");
            wait(() => ask.IsEffectivelyVisible && ask.Bounds.Width > 0, "Ask appears for the previewed file");
            if (capture != null) ViewChecks.Save(window, capture, "preview-river-code");
            window.UpdateLayout();
            using (window.CaptureRenderedFrame())
            {
                var point = ask.TranslatePoint(new Point(ask.Bounds.Width / 2, ask.Bounds.Height / 2), window)!.Value;
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }
            wait(() => opened.Count == 1, "clicking Ask opens a River Code draft");
            check(opened[0].Host == "new" && Uri.UnescapeDataString(opened[0].Query).Contains(Path.Combine(project, "readme.md")),
                "the draft references the previewed file");
            window.Width = 860;
            wait(() => Equals(ask.Content, "Ask") && ask.IsEffectivelyVisible, "Ask fits the compact preview");
            check(AutomationProperties.GetName(ask) == "Ask in River Code" && ToolTip.GetTip(ask) is string,
                "the compact Ask control names its action and has a tooltip");
            if (capture != null) ViewChecks.Save(window, capture, "preview-river-code-compact");
            ask.Focus(NavigationMethod.Tab);
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => opened.Count == 2 && opened[1] == opened[0], "keyboard Ask opens the same draft");
            ViewChecks.SetPreview(window, false);
            files.SelectedIndex = -1;
            window.Width = 1280;
            wait(() => window.Bounds.Width == 1280, "window returns to normal width");

            _ = window.RefreshRiverThreads(true);
            wait(() => button.IsVisible, "the project's threads appear in the status bar");
            check(Find<TextBlock>("RiverThreadTitle").Text == "Approve the migration" && Find<TextBlock>("RiverThreadStatus").Text == "needs input" &&
                  Find<Ellipse>("RiverThreadDot").Classes.Contains("waiting") && Find<TextBlock>("RiverThreadMore").Text == "+2",
                "a thread waiting for the user comes first, with a count of the others");
            check(AutomationProperties.GetName(button) == "River Code thread: Approve the migration, needs input, and 2 more" &&
                  ToolTip.GetTip(button) is string tip && tip.Contains("Choose from 3 threads"), "the thread button has a name and a tooltip");
            var bar = Find<Grid>("StatusBar");
            double middle = (Left(button) + Right(button)) / 2, center = Left(bar) + bar.Bounds.Width / 2;
            check(Math.Abs(middle - center) < 2, $"the thread sits in the middle of the status bar ({middle:0} vs {center:0})");
            status.Text = new string('w', 200);
            wait(() => status.Bounds.Width > 0 && Right(status) <= Left(button) + 0.5, "a long status stops short of the thread");
            if (capture != null) ViewChecks.Save(window, capture, "river-threads");

            // A message read and a list read never run at the same time.
            fake.Delay = TimeSpan.FromMilliseconds(300);
            _ = window.RefreshRiverThreads(true);
            button.Focus(NavigationMethod.Tab);
            check(ToolTip.GetIsOpen(button), "keyboard focus opens the thread's tooltip");
            wait(() => ToolTip.GetTip(button) is string text && text.Contains("Last words of t-wait"), "focusing the thread reads its latest message");
            wait(() => fake.Running == 0, "River Code reads finish");
            check(fake.MostAtOnce == 1, $"one River Code process at a time ({fake.MostAtOnce})");
            fake.Delay = TimeSpan.Zero;
            int messages = fake.Messages;
            window.FindControl<TextBox>("Query")!.Focus();
            check(!ToolTip.GetIsOpen(button), "leaving the thread closes its tooltip");
            button.Focus(NavigationMethod.Tab);
            check(fake.Messages == messages, "the latest message is read once per thread update");

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => window.RiverMenu is { IsOpen: true }, "clicking with several threads lists them");
            var items = window.RiverMenu!.Items.OfType<MenuItem>().ToArray();
            check(items.Length == 3 && ((string)items[1].Header!).StartsWith("Improve the layout   running"), "the list shows each thread and its state");
            items[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => opened.LastOrDefault()?.ToString() == "rivercode://threads/env/t-run", "choosing a thread opens it in River Code");
            window.RiverMenu.Hide();

            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
            Find<TextBox>("PickerQuery").Text = ">river code thread";
            var picker = Find<ListBox>("PickerList");
            wait(() => picker.Items.OfType<object>().Count(item => item.ToString()!.StartsWith("River Code thread: ")) == 3, "Ctrl+P lists the threads");
            window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);

            // The thread gives way to the status text and to the Git and transfer controls, even when they leave no room.
            window.Width = 860;
            wait(() => Math.Abs(window.Bounds.Width - 860) < 1, "window narrows");
            check(!button.IsVisible || Right(button) <= Left(Find<StackPanel>("StatusRight")) + 0.5, "the thread stays clear of the right side of the status bar");
            Find<StackPanel>("TransferPanel").IsVisible = true;
            Find<Button>("GitSummary").IsVisible = true;
            Find<Button>("GitSummary").Content = new string('x', 80);
            wait(() => !button.IsVisible, "a crowded status bar hides the thread");
            Find<StackPanel>("TransferPanel").IsVisible = false;
            Find<Button>("GitSummary").IsVisible = false;
            window.Width = 1280;
            wait(() => button.IsVisible, "the thread returns with room");

            int calls = fake.Calls;
            _ = window.RefreshRiverThreads(false);
            check(fake.Calls == calls, "a fresh reply is reused without starting River Code");

            // A subfolder shows the project's threads at once, then learns its own project once.
            Open(nested, "subfolder opens");
            check(button.IsVisible, "a subfolder shows its parent's project right away");
            _ = window.RefreshRiverThreads(true);
            wait(() => fake.Asked.Contains((nested, null)) && fake.Running == 0, "the subfolder's own project is looked up by folder");
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            _ = window.RefreshRiverThreads(true);
            wait(() => fake.Asked.Last() == (nested, "outer"), "then its threads are read by project id");

            // A project inside a project shows its own threads, not its parent's.
            Open(inner, "nested project opens");
            _ = window.RefreshRiverThreads(true);
            wait(() => Find<TextBlock>("RiverThreadTitle").Text == "Tune the tools" && !Find<TextBlock>("RiverThreadMore").IsVisible,
                "a nested project shows its own thread");
            Open(project, "project opens again");
            wait(() => Find<TextBlock>("RiverThreadTitle").Text == "Approve the migration", "the outer project's threads come back from the cache");

            // One finished thread opens directly.
            threads.RemoveRange(1, 2);
            _ = window.RefreshRiverThreads(true);
            wait(() => !Find<TextBlock>("RiverThreadMore").IsVisible && Find<TextBlock>("RiverThreadStatus").Text == "done · 12 min ago",
                "a refresh shows the remaining finished thread");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => opened.LastOrDefault()?.ToString() == "rivercode://threads/env/t-done", "one thread opens on click");

            Open(outside, "outside folder opens");
            wait(() => !button.IsVisible, "a folder outside the project hides the threads");
            _ = window.RefreshRiverThreads(true);
            wait(() => fake.Asked.Last() == (outside, null), "the outside folder is asked about");
            check(!button.IsVisible && window.RiverThreadsShown.Count == 0, "no project shows nothing");

            Open(project, "return to the project before switching apps");
            files.SelectedItem = files.Items.OfType<Entry>().Single(entry => entry.Name == "readme.md");
            ViewChecks.SetPreview(window, true);
            t3.Reply = (_, _) => RiverThreadList.Parse($$"""
                [{"threadId":"t3-1","title":"Review release notes","status":"running","waitingForInput":true,
                  "link":"https://app.t3.codes/threads/local%3A1/t3-1","updatedAt":"{{now:O}}"}]
                """, CodeAssistant.T3);
            var view = Find<Button>("ViewButton");
            var menu = Find<MenuItem>("AssistantMenu");
            view.Focus();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => view.Flyout!.IsOpen && menu.Bounds.Width > 0, "View contains the coding assistant submenu");
            menu.IsSubMenuOpen = true;
            var chooseT3 = Find<MenuItem>("AssistantT3");
            wait(() => chooseT3.Bounds.Width > 0 && chooseT3.IsEffectivelyVisible, "assistant choices are visible");
            window.UpdateLayout();
            if (capture != null) ViewChecks.Save(window, capture, "assistant-menu");
            check(Find<MenuItem>("AssistantAuto").IsChecked, "the default is Auto");
            var target = chooseT3.TranslatePoint(new Point(chooseT3.Bounds.Width / 2, chooseT3.Bounds.Height / 2), window)!.Value;
            window.MouseMove(target);
            window.MouseDown(target, MouseButton.Left);
            window.MouseUp(target, MouseButton.Left);
            wait(() => window.RiverReady.IsCompleted && Equals(ask.Content, "Ask in T3 Code"), "T3 Code replaces River Code in the preview");
            check(!window.RiverThreadsShown.Any(t => t.Id == "t-done"), "switching clears the other app's cached threads");
            _ = window.RefreshRiverThreads(true);
            wait(() => button.IsVisible && Find<TextBlock>("RiverThreadStatus").Text == "needs input", "T3 flags a running thread that needs input");
            if (capture != null) ViewChecks.Save(window, capture, "preview-t3-code");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            wait(() => opened.Last().AbsoluteUri == "t3code://threads/local%3A1/t3-1", "T3 hosted thread URLs open in its desktop app");
            foreach (var list in new[] { files, Find<ListBox>("OtherFiles") })
                check(list.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.IsVisible && Equals(item.Header, "Ask in T3 Code")),
                    "both file menus follow the chosen assistant");
            Find<MenuItem>("LightTheme").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            window.Width = 860;
            wait(() => Equals(ask.Content, "Ask") && AutomationProperties.GetName(ask) == "Ask in T3 Code", "compact preview names T3 Code");
            if (capture != null) ViewChecks.Save(window, capture, "preview-t3-code-compact");
            files.Focus();
            window.KeyPressQwerty(PhysicalKey.P, RawInputModifiers.Control);
            Find<TextBox>("PickerQuery").Text = ">ask";
            wait(() => picker.SelectedItem?.ToString() == "Ask in T3 Code", "the picker offers T3 Code");
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            wait(() => opened.Last().Scheme == "t3code" && opened.Last().Query == opened[0].Query, "the T3 draft keeps the same file reference");

            var reopened = new MainWindow(project, Path.Combine(fixture.FullName, "settings"));
            reopened.Show();
            try
            {
                wait(() => reopened.RiverReady.IsCompleted, "saved assistant loaded");
                check(reopened.FindControl<MenuItem>("AssistantT3")!.IsChecked, "a new window remembers T3 Code");
            }
            finally { reopened.Close(); }
            t3.Delay = TimeSpan.FromMilliseconds(150);
            var oldRefresh = window.RefreshRiverThreads(true);
            wait(() => t3.Running > 0, "T3 Code is refreshing");
            Find<MenuItem>("AssistantDisabled").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => oldRefresh.IsCompleted, "the previous refresh finishes");
            check(!ask.IsVisible && !button.IsVisible && window.RiverThreadsShown.Count == 0, "Disabled removes preview and status actions");
            int before = t3.Calls;
            _ = window.RefreshRiverThreads(true);
            check(t3.Calls == before && !files.ContextMenu!.Items.OfType<MenuItem>().Any(i => i.IsVisible && i.Header?.ToString()?.StartsWith("Ask in ") == true),
                "Disabled makes no CLI calls and hides the file command");
            Find<MenuItem>("AssistantRiver").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            wait(() => window.RiverReady.IsCompleted && AutomationProperties.GetName(ask) == "Ask in River Code", "switch back to River Code");
        }
        finally
        {
            window?.Close();
            MainWindow.ResolveAssistant = previous;
            fixture.Delete(true);
        }
    }

    static void CheckReplies(Action<bool, string> check, DateTimeOffset now)
    {
        string Stamp(TimeSpan age) => (now - age).ToString("O");
        string json = $$"""
            [
              {"threadId":"a","title":"Working","status":"running","link":"rivercode://threads/e/a","updatedAt":"{{Stamp(TimeSpan.FromHours(30))}}"},
              {"threadId":"b","title":"Asking","status":"waiting","link":"rivercode://threads/e/b","updatedAt":"{{Stamp(TimeSpan.FromHours(40))}}"},
              {"threadId":"c","title":"Done","status":"completed","link":"rivercode://threads/e/c","updatedAt":"{{Stamp(TimeSpan.FromMinutes(5))}}"},
              {"threadId":"d","title":"Old","status":"completed","link":"rivercode://threads/e/d","updatedAt":"{{Stamp(TimeSpan.FromDays(3))}}"},
              {"threadId":"e","title":"Broke","status":"failed","link":"https://example.com","updatedAt":"{{Stamp(TimeSpan.FromHours(2))}}"},
              {"threadId":"f","title":"Settled","status":"completed","settled":true,"updatedAt":"{{Stamp(TimeSpan.FromMinutes(1))}}"},
              {"threadId":"g","title":"Snoozed","status":"running","snoozed":true,"updatedAt":"{{Stamp(TimeSpan.FromMinutes(1))}}"},
              {"threadId":"h","title":"Child","status":"running","parentThreadId":"a","relationshipToParent":"subagent","updatedAt":"{{Stamp(TimeSpan.FromMinutes(1))}}"},
              {"threadId":"i","title":"Resting","status":"idle","updatedAt":"{{Stamp(TimeSpan.FromMinutes(1))}}"},
              {"threadId":"j","title":"","status":"brand_new","updatedAt":"{{Stamp(TimeSpan.FromMinutes(3))}}"},
              {"threadId":"k","projectId":"p1","title":"Forked","status":"waiting","parentThreadId":"a","relationshipToParent":"fork","updatedAt":"{{Stamp(TimeSpan.FromMinutes(2))}}"}
            ]
            """;
        var list = RiverThreadList.Parse(json, CodeAssistant.River);
        check(list.Outcome == RiverListOutcome.Threads && list.Threads.Select(t => t.Id).SequenceEqual(["a", "b", "c", "d", "e", "i", "j", "k"]) &&
              list.ProjectId == "p1", "settled, snoozed and subagent threads are skipped, forks stay, and the project id is read");
        var relevant = list.Relevant(now);
        check(relevant.Select(t => t.Id).SequenceEqual(["k", "b", "a", "j", "c", "e"]),
            $"waiting, working, then recently stopped threads ({string.Join(",", relevant.Select(t => t.Id))})");
        check(relevant[0].Describe(now) == "needs input" && relevant[2].Describe(now) == "running" && relevant[4].Describe(now) == "done · 5 min ago" &&
              relevant[5].Describe(now) == "failed · 2 h ago" && relevant[3].Describe(now) == "brand new · 3 min ago" && relevant[3].Title == "Untitled thread",
            "thread states read as words");
        check(relevant[5].Link == null, "only rivercode links are kept");
        var foreign = RiverThreadList.Parse(json, CodeAssistant.T3);
        check(foreign.Threads.All(thread => thread.Link == null), "T3 cannot open links for a different application");
        check(MainWindow.RiverMaxAge(list) == TimeSpan.FromSeconds(15) && MainWindow.RiverMaxAge(new(RiverListOutcome.Threads, [list.Threads[2]])) == TimeSpan.FromMinutes(2) &&
              MainWindow.RiverMaxAge(RiverThreadList.NoProject) == TimeSpan.FromMinutes(10), "working threads are checked more often");
        check(RiverThreadList.Parse("{\"error\":\"x\"}", CodeAssistant.River).Outcome == RiverListOutcome.Unavailable, "an unexpected reply reads as unavailable");
    }

    /// <summary>Runs a stand-in t3 from T3CODE_HOME: the folder goes in as the working folder, so cmd.exe never parses it.</summary>
    static void CheckCommand(Action<bool, string> check)
    {
        var home = Directory.CreateTempSubdirectory("ava-t3-");
        string? previous = Environment.GetEnvironmentVariable("T3CODE_HOME");
        try
        {
            string bin = Directory.CreateDirectory(Path.Combine(home.FullName, "bin")).FullName;
            if (OperatingSystem.IsWindows())
                File.WriteAllText(Path.Combine(bin, "t3.cmd"), string.Join("\r\n",
                    "@echo off",
                    "cd > \"%~dp0cwd.txt\"",
                    "echo %*> \"%~dp0args.txt\"",
                    "if \"%2\"==\"show\" (type \"%~dp0show.json\" & exit /b 0)",
                    "if not exist \"%~dp0list.json\" (echo No River Code project matches '.'. 1>&2 & exit /b 1)",
                    "type \"%~dp0list.json\"", ""));
            else
            {
                string script = Path.Combine(bin, "t3");
                File.WriteAllText(script, string.Join("\n",
                    "#!/bin/sh",
                    "d=$(dirname \"$0\")",
                    "pwd > \"$d/cwd.txt\"",
                    "echo \"$@\" > \"$d/args.txt\"",
                    "if [ \"$2\" = show ]; then cat \"$d/show.json\"; exit 0; fi",
                    "if [ ! -f \"$d/list.json\" ]; then echo \"No River Code project matches '.'.\" >&2; exit 1; fi",
                    "cat \"$d/list.json\"", ""));
                File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
            Environment.SetEnvironmentVariable("T3CODE_HOME", home.FullName);
            var auto = Task.Run(() => CodeAssistant.Resolve("auto")).GetAwaiter().GetResult();
            check(auto.App == CodeAssistant.River && auto.Cli is RiverCodeCli, "Auto prefers the River Code launcher");
            var cli = RiverCodeCli.Find(CodeAssistant.River) ?? throw new Exception("The test t3 command was not found.");
            check(cli.Command.StartsWith(bin, StringComparison.OrdinalIgnoreCase), "the t3 command is found in T3CODE_HOME");

            string folder = Directory.CreateDirectory(Path.Combine(home.FullName, "R&D 100% (x)")).FullName;
            var none = Task.Run(() => cli.List(folder, null, default)).GetAwaiter().GetResult();
            string cwd = File.ReadAllText(Path.Combine(bin, "cwd.txt")).Trim();
            check(none.Outcome == RiverListOutcome.NoProject && cwd.EndsWith("R&D 100% (x)", StringComparison.Ordinal),
                $"the folder reaches t3 as its working folder ({cwd})");
            File.WriteAllText(Path.Combine(bin, "list.json"),
                "[{\"threadId\":\"x1\",\"title\":\"From t3\",\"status\":\"running\",\"link\":\"rivercode://threads/e/x1\",\"updatedAt\":\"2026-12-04T10:00:00Z\"}]");
            var some = Task.Run(() => cli.List(folder, null, default)).GetAwaiter().GetResult();
            check(some.Outcome == RiverListOutcome.Threads && some.Threads.Single().Title == "From t3", "t3's JSON becomes the thread list");
            string Args() => File.ReadAllText(Path.Combine(bin, "args.txt")).Trim();
            Task.Run(() => cli.List(folder, "p-1", default)).GetAwaiter().GetResult();
            check(Args() == "thread list --project p-1 --json" && !File.ReadAllText(Path.Combine(bin, "cwd.txt")).Contains("R&D"),
                $"a known project is read by its id ({Args()})");
            Task.Run(() => cli.List(folder, "p-1 & calc", default)).GetAwaiter().GetResult();
            check(Args() == "thread list --json" && File.ReadAllText(Path.Combine(bin, "cwd.txt")).Contains("R&D"),
                "a project id outside the id pattern falls back to the working folder");
            File.WriteAllText(Path.Combine(bin, "show.json"), "{\"thread\":{},\"messages\":[{\"role\":\"assistant\",\"text\":\"Valmis – kaikki läpi.\"}],\"error\":null}",
                new System.Text.UTF8Encoding(false));
            check(Task.Run(() => cli.LastMessage("x1", default)).GetAwaiter().GetResult() == "Valmis – kaikki läpi.", "the latest message is read as UTF-8");
            check(Task.Run(() => cli.LastMessage("x1 & calc", default)).GetAwaiter().GetResult() == null, "a thread id outside the id pattern isn't passed to t3");

            string launcher = cli.Command;
            File.WriteAllText(launcher, File.ReadAllText(launcher).Replace("River Code", "T3 Code"));
            File.Delete(Path.Combine(bin, "list.json"));
            var t3 = RiverCodeCli.Find(CodeAssistant.T3) ?? throw new Exception("T3 Code launcher not found");
            check(t3.Command == launcher && Task.Run(() => t3.List(folder, null, default)).GetAwaiter().GetResult().Outcome == RiverListOutcome.NoProject,
                "T3 Code resolves its own launcher and missing-project message");
            string threadId = $"thread:project:{Guid.NewGuid()}:{Guid.NewGuid()}";
            string link = "t3code://threads/e/" + Uri.EscapeDataString(threadId);
            File.WriteAllText(Path.Combine(bin, "list.json"), $$"""
                [{"threadId":"{{threadId}}","title":"T3","status":"running","link":"{{link}}","updatedAt":"2026-12-04T10:00:00Z"}]
                """);
            check(Task.Run(() => t3.List(folder, null, default)).GetAwaiter().GetResult().Threads.Single().Link == link &&
                Task.Run(() => t3.LastMessage(threadId, default)).GetAwaiter().GetResult() == "Valmis – kaikki läpi." &&
                Args() == $"thread show {threadId} --messages 1 --json", "T3 reads messages for a project thread with a compound id");
        }
        finally
        {
            Environment.SetEnvironmentVariable("T3CODE_HOME", previous);
            home.Delete(true);
        }
    }

    sealed class FakeRiver : IRiverCodeThreads
    {
        public Func<string, string?, RiverThreadList> Reply = (_, _) => RiverThreadList.NoProject;
        public TimeSpan Delay = TimeSpan.Zero;
        readonly List<(string, string?)> asked = [];
        int calls, messages, running, mostAtOnce;
        public int Calls => Volatile.Read(ref calls);
        public int Messages => Volatile.Read(ref messages);
        public int Running => Volatile.Read(ref running);
        public int MostAtOnce => Volatile.Read(ref mostAtOnce);
        public (string Folder, string? ProjectId)[] Asked { get { lock (asked) return asked.ToArray(); } }

        async Task<T> Track<T>(Func<T> reply)
        {
            int now = Interlocked.Increment(ref running);
            for (int most = mostAtOnce; now > most; most = mostAtOnce) Interlocked.CompareExchange(ref mostAtOnce, now, most);
            try
            {
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay);
                return reply();
            }
            finally { Interlocked.Decrement(ref running); }
        }

        public Task<RiverThreadList> List(string folder, string? projectId, CancellationToken token)
        {
            Interlocked.Increment(ref calls);
            lock (asked) asked.Add((folder, projectId));
            return Track(() => Reply(folder, projectId));
        }

        public Task<string?> LastMessage(string threadId, CancellationToken token)
        {
            Interlocked.Increment(ref messages);
            return Track<string?>(() => $"Last words of {threadId}");
        }
    }
}
