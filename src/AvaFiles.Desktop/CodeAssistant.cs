namespace AvaFiles.Desktop;

internal sealed record CodeAssistant(string Name, string Scheme, string Home)
{
    internal static readonly CodeAssistant River = new("River Code", "rivercode", ".river-code");
    internal static readonly CodeAssistant T3 = new("T3 Code", "t3code", ".t3");

    internal static async Task<(CodeAssistant? App, IRiverCodeThreads? Cli)> Resolve(string choice)
    {
        foreach (var app in new[] { River, T3 })
        {
            if (choice != "auto" && choice != app.Scheme) continue;
            var cli = RiverCodeCli.Find(app);
            // A desktop installation can handle drafts even if its CLI is missing or too old for threads.
            if (choice == app.Scheme || cli != null || await app.HasHandler()) return (app, cli);
        }
        return (null, null);
    }

    async Task<bool> HasHandler()
    {
        if (OperatingSystem.IsWindows())
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey($@"{Scheme}\shell\open\command");
            if (key?.GetValue(null) is not string command) return false;
            var exe = command.StartsWith('"') ? command.Split('"')[1] : command.Split(' ')[0];
            return File.Exists(exe);
        }
        if (OperatingSystem.IsLinux())
            return !string.IsNullOrWhiteSpace(await RiverCodeDraft.Output("xdg-mime", null, "query", "default", "x-scheme-handler/" + Scheme));
        if (OperatingSystem.IsMacOS())
        {
            foreach (string dir in new[] { "/Applications", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications") })
                if (Directory.Exists(dir) && Directory.EnumerateDirectories(dir, Name + "*.app").Any()) return true;
        }
        return false;
    }
}
