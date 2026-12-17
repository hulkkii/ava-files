using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using AvaFiles.Core;
using RoyalTerminal.Avalonia.Controls;
using RoyalTerminal.Terminal;
using RoyalTerminal.Terminal.Theming;

namespace AvaFiles.Desktop;

/// <summary>
/// The terminal drawer below the panes (Ctrl+J). It runs the default shell (pwsh, Windows PowerShell or cmd on
/// Windows) in a local pseudoconsole that starts in the active pane's folder and keeps running while hidden.
/// </summary>
public partial class MainWindow
{
    const double DefaultTerminalHeight = 240, MinTerminalHeight = 90;
    const double DefaultTerminalFontSize = 12, MinTerminalFontSize = 8, MaxTerminalFontSize = 28;
    double terminalFontSize = DefaultTerminalFontSize;
    string TerminalFontFile => Path.Combine(Path.GetDirectoryName(settings)!, "terminal-font-size.txt");
    TerminalControl? terminal;
    TerminalCommandSpec? terminalCommand;
    double terminalHeight = DefaultTerminalHeight;

    /// <summary>The shell the drawer starts. Checks replace it with a quick shell; null uses the system default.</summary>
    internal static Func<TerminalCommandSpec>? TerminalShell { get; set; }

    internal TerminalControl? Terminal => terminal;

    void InitializeTerminal()
    {
        ActualThemeVariantChanged += (_, _) => ApplyTerminalTheme();
        try
        {
            if (File.Exists(TerminalFontFile) && double.TryParse(File.ReadAllText(TerminalFontFile).Trim(),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double size))
                terminalFontSize = Math.Clamp(size, MinTerminalFontSize, MaxTerminalFontSize);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        Closed += (_, _) => StopTerminal();
    }

    /// <summary>Ctrl+J toggles the drawer. While the terminal has focus every other key belongs to the shell.</summary>
    bool TerminalShortcut(KeyEventArgs e)
    {
        if (terminal?.IsKeyboardFocusWithin == true && AppTerminal.ZoomStep(e.Key, e.KeyModifiers) is { } step)
        {
            e.Handled = true;
            ZoomTerminal(step);
            return true;
        }
        if (AppTerminal.IsToggle(e.Key, e.KeyModifiers))
        {
            e.Handled = true;
            ToggleTerminal();
            return true;
        }
        return terminal?.IsKeyboardFocusWithin == true;
    }

    /// <summary>Shows and focuses the terminal, or hides it when it already has focus.</summary>
    void ToggleTerminal()
    {
        if (TerminalDrawer.IsVisible && terminal?.IsKeyboardFocusWithin == true) HideTerminal();
        else ShowTerminal();
    }

    void TerminalToggleClick(object? sender, RoutedEventArgs e)
    {
        if (TerminalDrawer.IsVisible) HideTerminal(); else ShowTerminal();
    }

    void TerminalHideClick(object? sender, RoutedEventArgs e) => HideTerminal();

    void TerminalRestartClick(object? sender, RoutedEventArgs e)
    {
        StopTerminal();
        ShowTerminal();
    }

    void TerminalCdClick(object? sender, RoutedEventArgs e)
    {
        if (Sftp.IsRemote(ActiveFolder())) { Status.Text = "Choose a local folder for the terminal."; return; }
        if (terminal is not { HasActiveSession: true }) { ShowTerminal(); return; }
        // A folder name that can't be typed safely gets a new shell that starts there instead.
        if (ChangeDirectoryCommand(terminalCommand, TerminalFolder()) is not { } command) { TerminalRestartClick(sender, e); return; }
        // Clear what the user had typed so far, so it doesn't run together with the cd command.
        terminal.SendInput(ClearLineKeys(terminalCommand) + command + "\r");
        terminal.Focus();
    }

    void ShowTerminal()
    {
        if (Sftp.IsRemote(ActiveFolder())) { TerminalToggle.IsChecked = TerminalDrawer.IsVisible; Status.Text = "Choose a local folder for the terminal."; return; }
        bool opening = !TerminalDrawer.IsVisible;
        TerminalDrawer.IsVisible = TerminalSplitter.IsVisible = true;
        TerminalToggle.IsChecked = true;
        var row = WorkArea.RowDefinitions[2];
        row.MinHeight = MinTerminalHeight;
        if (opening) row.Height = new GridLength(terminalHeight);
        if (terminal == null) StartTerminal(TerminalFolder());
        var shown = terminal;
        Dispatcher.UIThread.Post(() => { if (shown != null && shown == terminal && TerminalDrawer.IsVisible) shown.Focus(); }, DispatcherPriority.Loaded);
    }

    void HideTerminal()
    {
        if (!TerminalDrawer.IsVisible) return;
        bool hadFocus = TerminalDrawer.IsKeyboardFocusWithin;
        var row = WorkArea.RowDefinitions[2];
        if (row.ActualHeight >= MinTerminalHeight) terminalHeight = row.ActualHeight;
        row.MinHeight = 0;
        row.Height = new GridLength(0);
        TerminalDrawer.IsVisible = TerminalSplitter.IsVisible = false;
        TerminalToggle.IsChecked = false;
        if (!hadFocus) return;
        if (otherPaneActive && OtherPane.IsVisible) OtherFiles.Focus(); else FocusSelectedRow();
    }

    /// <summary>The folder of the pane that last had focus.</summary>
    string ActiveFolder() => OtherPane.IsVisible && OtherReady && otherPaneActive ? otherFolder! : tab.Folder;

    /// <summary>The active pane's folder. Inside a ZIP the shell starts beside the archive.</summary>
    string TerminalFolder()
    {
        string folder = ActiveFolder();
        if (ArchiveLocation.IsArchiveLocation(folder))
        {
            try { folder = Path.GetDirectoryName(ArchiveLocation.Parse(folder).ArchivePath)!; }
            catch (ArgumentException) { folder = home; }
        }
        return Directory.Exists(folder) ? folder : home;
    }

    void StartTerminal(string folder)
    {
        var command = TerminalShell?.Invoke() ?? new DefaultShellProfileCatalog().GetDefaultProfile().Command;
        var control = new AppTerminal
        {
            VtProcessorPreference = VtProcessorPreference.Auto,
            ScrollbackLimit = 10_000,
            TerminalFontSize = terminalFontSize,
            FontFamilyName = OperatingSystem.IsWindows() ? "Cascadia Mono" : "DejaVu Sans Mono",
            Background = Brushes.Transparent,
        };
        AutomationProperties.SetName(control, "Terminal");
        terminal = control;
        terminalCommand = command;
        ApplyTerminalTheme();
        TerminalShellName.Text = Path.GetFileNameWithoutExtension(command.FileName);
        ToolTip.SetTip(TerminalShellName, $"{command.FileName} · started in {folder}");
        TerminalHost.Content = control;
        control.ProcessExited += (_, code) => Dispatcher.UIThread.Post(() => TerminalExited(control, code));
        Dispatcher.UIThread.Post(async () =>
        {
            if (terminal != control) return;
            try
            {
                int columns = Math.Max(20, (int)(TerminalHost.Bounds.Width / 8)), rows = Math.Max(4, (int)(TerminalHost.Bounds.Height / 17));
                var options = new PtyTransportOptions(command, folder, null,
                    new TerminalSessionDimensions(columns, rows, (int)TerminalHost.Bounds.Width, (int)TerminalHost.Bounds.Height));
                await StandardHandles.WithoutInheritedAsync(() => control.StartSessionAsync(options).AsTask());
                if (control.Pty is { ChildPid: > 0 } pty) WatchShell(control, pty.ChildPid);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (terminal != control) return;
                terminal = null;
                TerminalHost.Content = new TextBlock { Text = $"The terminal could not start {command.FileName}: {ex.Message}", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap };
                Status.Text = $"Terminal: {ex.Message}";
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// RoyalTerminal 0.6.3 doesn't raise ProcessExited when a Windows shell exits, so the drawer watches the shell
    /// process itself.
    /// </summary>
    async void WatchShell(TerminalControl control, int pid)
    {
        int code = 0;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            await process.WaitForExitAsync();
            code = process.ExitCode;
        }
        // The shell already exited, or Windows doesn't let this process read its exit code.
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        TerminalExited(control, code);
    }

    /// <summary>When the shell exits (for example after `exit`), the drawer closes and the next Ctrl+J starts a new shell.</summary>
    void TerminalExited(TerminalControl control, int code)
    {
        if (terminal != control) return;
        StopTerminal();
        Status.Text = code == 0 ? "The terminal closed." : $"The terminal closed with exit code {code}.";
        HideTerminal();
    }

    void StopTerminal()
    {
        if (terminal is not { } control) return;
        terminal = null;
        TerminalHost.Content = null;
        int pid = control.Pty?.ChildPid ?? 0;
        try { control.StopPty(); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Status.Text = $"Terminal: {ex.Message}"; }
        if (pid > 0 && !OperatingSystem.IsWindows()) ReapShell(pid);
    }

    /// <summary>
    /// RoyalTerminal 0.6.3 leaves a stopped Unix shell as a zombie, and an interactive sh ignores SIGTERM. This waits for
    /// the shell and kills it if it is still running after a second. Until it is reaped, the shell is this process's child,
    /// so its PID can't belong to another process.
    /// </summary>
    static void ReapShell(int pid) => _ = Task.Run(async () =>
    {
        const int noHang = 1, sigkill = 9;
        for (var attempt = 0; attempt < 50; attempt++)
        {
            // 0: still running. The PID: reaped now. -1: already reaped, or not this process's child.
            if (WaitPid(pid, out _, noHang) != 0) return;
            if (attempt == 10) Kill(pid, sigkill);
            await Task.Delay(100);
        }
    });

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "waitpid", SetLastError = true)]
    static extern int WaitPid(int pid, out int status, int options);

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "kill", SetLastError = true)]
    static extern int Kill(int pid, int signal);

    /// <summary>Matches the terminal's colors to the River theme.</summary>
    void ApplyTerminalTheme()
    {
        if (terminal == null) return;
        bool light = ActualThemeVariant == ThemeVariant.Light;
        var theme = light
            ? TerminalTheme.Light.WithDefaultBackground(0xFFFAFAF7).WithDefaultForeground(0xFF202830)
                .WithCursorColor(0xFF806600).WithSelectionColors(null, 0xFFF6E8B8)
            : TerminalTheme.Dark.WithDefaultBackground(0xFF11151B).WithDefaultForeground(0xFFF4F3ED)
                .WithCursorColor(0xFFFFCC00).WithSelectionColors(null, 0xFF4A4220);
        terminal.ApplyTheme(theme);
    }

    /// <summary>Changes the terminal font by one point, or resets it (step 0), and remembers the size.</summary>
    void ZoomTerminal(int step)
    {
        double size = step == 0 ? DefaultTerminalFontSize : Math.Clamp(terminalFontSize + step, MinTerminalFontSize, MaxTerminalFontSize);
        Status.Text = $"Terminal font size {size}";
        if (size == terminalFontSize) return;
        terminalFontSize = size;
        if (terminal != null) terminal.TerminalFontSize = size;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
            File.WriteAllText(TerminalFontFile, size.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
    }

    /// <summary>Keys that clear the shell's input line: Escape for PowerShell and cmd, Ctrl+E Ctrl+U for POSIX shells.</summary>
    internal static string ClearLineKeys(TerminalCommandSpec? shell) =>
        ShellName(shell) is "pwsh" or "powershell" or "cmd" ? "\u001b" : "\u0005\u0015";

    /// <summary>The shell's file name without extension. A Windows path is split on backslashes on every OS.</summary>
    static string ShellName(TerminalCommandSpec? shell) =>
        Path.GetFileNameWithoutExtension((shell?.FileName ?? "").Replace('\\', '/').Split('/')[^1]).ToLowerInvariant();

    /// <summary>
    /// The command that changes the shell's folder, quoted for that shell, or null when the folder name holds control
    /// characters. Typed into the shell, those would act as keystrokes such as Enter or Ctrl+C.
    /// </summary>
    internal static string? ChangeDirectoryCommand(TerminalCommandSpec? shell, string folder)
    {
        if (folder.Any(char.IsControl)) return null;
        return ShellName(shell) switch
        {
            // PowerShell also reads the typographic single quotes ‘ ’ ‚ ‛ as quote marks, so each one is doubled too.
            "pwsh" or "powershell" => $"Set-Location -LiteralPath '{System.Text.RegularExpressions.Regex.Replace(folder, "['‘’‚‛]", "$0$0")}'",
            "cmd" => $"cd /d \"{folder}\"",
            _ => $"cd '{folder.Replace("'", "'\\''")}'"
        };
    }
}
