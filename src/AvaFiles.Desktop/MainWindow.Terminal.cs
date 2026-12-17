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
/// The terminal drawer (Ctrl+J) keeps a local shell and a separate OpenSSH session per user and host.
/// </summary>
public partial class MainWindow
{
    const double DefaultTerminalHeight = 240, MinTerminalHeight = 90;
    const double DefaultTerminalFontSize = 12, MinTerminalFontSize = 8, MaxTerminalFontSize = 28;
    double terminalFontSize = DefaultTerminalFontSize;
    string TerminalFontFile => Path.Combine(Path.GetDirectoryName(settings)!, "terminal-font-size.txt");
    AppTerminal? terminal;
    readonly Dictionary<string, AppTerminal> sessions = new();
    string terminalHost = "";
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
        Closed += (_, _) => { foreach (var shell in sessions.Values.ToArray()) StopTerminal(shell); };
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
        if (TerminalDrawer.IsVisible && terminalHost == HostFor(ActiveFolder())) HideTerminal(); else ShowTerminal();
    }

    void TerminalHideClick(object? sender, RoutedEventArgs e) => HideTerminal();

    void TerminalRestartClick(object? sender, RoutedEventArgs e)
    {
        string folder = TerminalFolder();
        if (terminal is { } shell && HostFor(folder) == terminalHost) StopTerminal(shell);
        ShowTerminal(folder);
    }

    void TerminalCdClick(object? sender, RoutedEventArgs e)
    {
        string folder = TerminalFolder();
        if (terminal is not { HasActiveSession: true } shell || HostFor(folder) != terminalHost)
        {
            ShowTerminal(folder);
            return;
        }
        if (terminalHost.Length > 0)
        {
            folder = Sftp.Parse(folder).Path;
            if (!CanStartInRemoteFolder(folder)) { Status.Text = "Change to this folder from the remote shell."; return; }
        }
        // A folder name that can't be typed safely gets a new shell that starts there instead.
        if (ChangeDirectoryCommand(shell.Command, folder) is not { } command) { TerminalRestartClick(sender, e); return; }
        // Clear what the user had typed so far, so it doesn't run together with the cd command.
        terminal.SendInput(ClearLineKeys(shell.Command) + command + "\r");
        terminal.Focus();
    }

    static string HostFor(string folder) => Sftp.IsRemote(folder) ? Sftp.Parse(folder).Host : "";

    void ShowTerminal(string? folder = null)
    {
        folder ??= TerminalFolder();
        terminalHost = HostFor(folder);
        bool opening = !TerminalDrawer.IsVisible;
        TerminalDrawer.IsVisible = TerminalSplitter.IsVisible = true;
        TerminalToggle.IsChecked = true;
        var row = WorkArea.RowDefinitions[2];
        row.MinHeight = MinTerminalHeight;
        if (opening) row.Height = new GridLength(terminalHeight);
        if (terminal != null && HostFor(terminal.StartFolder) != terminalHost) terminal.IsVisible = false;
        if (!sessions.TryGetValue(terminalHost, out var shown)) shown = StartTerminal(folder);
        terminal = shown;
        shown.IsVisible = true;
        shown.TerminalFontSize = terminalFontSize;
        ApplyTerminalTheme();
        TerminalShellName.Text = terminalHost.Length == 0 ? Path.GetFileNameWithoutExtension(shown.Command.FileName) : $"SSH · {terminalHost}";
        ToolTip.SetTip(TerminalShellName, terminalHost.Length > 0 && !CanStartInRemoteFolder(Sftp.Parse(shown.StartFolder).Path)
            ? $"SSH · {terminalHost} · started in the default folder" : $"{shown.Command.FileName} · started in {shown.StartFolder}");
        Dispatcher.UIThread.Post(() => { if (shown == terminal && TerminalDrawer.IsVisible) shown.Focus(); }, DispatcherPriority.Loaded);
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
        if (Sftp.IsRemote(folder)) return folder;
        if (ArchiveLocation.IsArchiveLocation(folder))
        {
            try { folder = Path.GetDirectoryName(ArchiveLocation.Parse(folder).ArchivePath)!; }
            catch (ArgumentException) { folder = home; }
        }
        return Directory.Exists(folder) ? folder : home;
    }

    // Only send a POSIX cd for absolute Unix paths. A Windows SSH server can run cmd,
    // where single quotes do not protect command separators or environment expansion.
    static bool CanStartInRemoteFolder(string path) => path.StartsWith('/') &&
        !(path.Length >= 3 && path[2] == ':') && path.IndexOfAny(['&', '|', '>', '<', '%', '^', '!', '"']) < 0;

    internal static TerminalCommandSpec SshShell(Sftp remote)
    {
        string ssh = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "OpenSSH", "ssh.exe") : "/usr/bin/ssh";
        List<string> args = ["-tt", "-o", "StrictHostKeyChecking=yes", "-o", "ConnectTimeout=5", "--", remote.Host];
        if (CanStartInRemoteFolder(remote.Path) && ChangeDirectoryCommand(null, remote.Path) is { } cd)
            args.Add(cd + " && exec \"$SHELL\" -l");
        return new(ssh, args);
    }

    AppTerminal StartTerminal(string folder)
    {
        bool remote = Sftp.IsRemote(folder);
        var command = remote ? SshShell(Sftp.Parse(folder)) : TerminalShell?.Invoke() ?? new DefaultShellProfileCatalog().GetDefaultProfile().Command;
        var control = new AppTerminal
        {
            Command = command,
            StartFolder = folder,
            VtProcessorPreference = VtProcessorPreference.Auto,
            ScrollbackLimit = 10_000,
            TerminalFontSize = terminalFontSize,
            FontFamilyName = OperatingSystem.IsWindows() ? "Cascadia Mono" : "DejaVu Sans Mono",
            Background = Brushes.Transparent,
        };
        AutomationProperties.SetName(control, remote ? $"SSH terminal · {terminalHost}" : "Terminal");
        sessions.Add(terminalHost, control);
        TerminalHost.Children.Add(control);
        control.ProcessExited += (_, code) => Dispatcher.UIThread.Post(() => TerminalExited(control, code));
        Dispatcher.UIThread.Post(async () =>
        {
            if (!TerminalHost.Children.Contains(control)) return;
            try
            {
                int columns = Math.Max(20, (int)(TerminalHost.Bounds.Width / 8)), rows = Math.Max(4, (int)(TerminalHost.Bounds.Height / 17));
                var options = new PtyTransportOptions(command, remote ? home : folder, null,
                    new TerminalSessionDimensions(columns, rows, (int)TerminalHost.Bounds.Width, (int)TerminalHost.Bounds.Height));
                await StandardHandles.WithoutInheritedAsync(() => control.StartSessionAsync(options).AsTask());
                if (control.Pty is { ChildPid: > 0 } pty) WatchShell(control, pty.ChildPid);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!TerminalHost.Children.Contains(control)) return;
                bool active = terminal == control;
                StopTerminal(control);
                if (active) HideTerminal();
                Status.Text = $"Could not start {command.FileName}: {ex.Message}";
            }
        }, DispatcherPriority.Loaded);
        return control;
    }

    /// <summary>
    /// RoyalTerminal 0.6.3 doesn't raise ProcessExited when a Windows shell exits, so the drawer watches the shell
    /// process itself.
    /// </summary>
    async void WatchShell(AppTerminal control, int pid)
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
    void TerminalExited(AppTerminal control, int code)
    {
        if (!TerminalHost.Children.Contains(control)) return;
        bool active = terminal == control;
        StopTerminal(control);
        if (!active) return;
        Status.Text = code == 0 ? "The terminal closed." : terminalHost.Length > 0
            ? $"SSH to {terminalHost} exited with code {code}. Check the SSH key and shell access."
            : $"The terminal closed with exit code {code}.";
        HideTerminal();
    }

    void StopTerminal(AppTerminal control)
    {
        sessions.Remove(HostFor(control.StartFolder));
        if (terminal == control) terminal = null;
        TerminalHost.Children.Remove(control);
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
