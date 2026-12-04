namespace AvaFiles.Core;

/// <summary>Reads an address typed the way File Explorer accepts it.</summary>
public static class TypedPath
{
    /// <summary>
    /// Expands <c>%VARIABLE%</c>, a leading <c>~</c> and common <c>shell:</c> folders, and drops the quotes of a pasted
    /// path. Unknown variables and shell folders stay as typed, so the folder load reports them.
    /// </summary>
    public static string Expand(string text, string home)
    {
        string path = text.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1].Trim();
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = path[6..];
            int split = rest.IndexOfAny(['\\', '/']);
            string name = split < 0 ? rest : rest[..split];
            if (ShellFolder(name, home) is { Length: > 0 } folder)
                path = split < 0 ? folder : Path.Combine(folder, rest[(split + 1)..]);
        }
        if (path.Contains('%')) path = Environment.ExpandEnvironmentVariables(path);
        if (path == "~") return home;
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            path = Path.Combine(home, path[2..]);
        return path;
    }

    static string? ShellFolder(string name, string home)
    {
        Environment.SpecialFolder? special = name.Replace(" ", "").ToLowerInvariant() switch
        {
            "desktop" => Environment.SpecialFolder.DesktopDirectory,
            "personal" or "documents" or "mydocuments" => Environment.SpecialFolder.MyDocuments,
            "mypictures" or "pictures" => Environment.SpecialFolder.MyPictures,
            "mymusic" or "music" => Environment.SpecialFolder.MyMusic,
            "myvideo" or "videos" => Environment.SpecialFolder.MyVideos,
            "appdata" => Environment.SpecialFolder.ApplicationData,
            "localappdata" => Environment.SpecialFolder.LocalApplicationData,
            "commonappdata" => Environment.SpecialFolder.CommonApplicationData,
            "startup" => Environment.SpecialFolder.Startup,
            "commonstartup" => Environment.SpecialFolder.CommonStartup,
            "programs" => Environment.SpecialFolder.Programs,
            "startmenu" => Environment.SpecialFolder.StartMenu,
            "sendto" => Environment.SpecialFolder.SendTo,
            "recent" => Environment.SpecialFolder.Recent,
            "templates" => Environment.SpecialFolder.Templates,
            "fonts" => Environment.SpecialFolder.Fonts,
            "profile" => Environment.SpecialFolder.UserProfile,
            "programfiles" => Environment.SpecialFolder.ProgramFiles,
            "programfilesx86" => Environment.SpecialFolder.ProgramFilesX86,
            "windows" => Environment.SpecialFolder.Windows,
            "system" => Environment.SpecialFolder.System,
            _ => null,
        };
        if (special is { } known) return Environment.GetFolderPath(known);
        // Downloads has no SpecialFolder value; it sits in the profile unless the user moved it.
        return name.Equals("downloads", StringComparison.OrdinalIgnoreCase) ? Path.Combine(home, "Downloads") : null;
    }
}
