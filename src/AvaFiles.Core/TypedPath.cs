namespace AvaFiles.Core;

/// <summary>Reads an address typed the way File Explorer accepts it.</summary>
public static class TypedPath
{
    static readonly char[] Separators = ['\\', '/'];

    /// <summary>
    /// Expands <c>%VARIABLE%</c>, a leading <c>~</c> and common <c>shell:</c> folders, and drops the quotes of a pasted
    /// path. Unknown variables and shell folders stay as typed, so the folder load reports them. A <c>zip:</c> address
    /// stays as it is: its member names are literal.
    /// </summary>
    /// <param name="downloads">The Downloads folder when the system knows it, for example after the user moved it.</param>
    public static string Expand(string text, string home, string? downloads = null)
    {
        string path = text.Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1].Trim();
        if (ArchiveLocation.IsArchiveLocation(path)) return path;
        if (path.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
        {
            string rest = path[6..];
            int split = rest.IndexOfAny(Separators);
            string name = split < 0 ? rest : rest[..split];
            if (ShellFolder(name, home, downloads) is { Length: > 0 } folder)
                path = split < 0 ? folder : Path.Combine(folder, rest[split..].TrimStart(Separators));
        }
        if (path.Contains('%')) path = Environment.ExpandEnvironmentVariables(path);
        if (path == "~") return home;
        if (path.StartsWith("~/", StringComparison.Ordinal) || path.StartsWith("~\\", StringComparison.Ordinal))
            path = Path.Combine(home, path[1..].TrimStart(Separators));
        return path;
    }

    static string? ShellFolder(string name, string home, string? downloads)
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
        // Downloads has no SpecialFolder value. Without the system's answer, it is the one in the profile.
        return name.Equals("downloads", StringComparison.OrdinalIgnoreCase) ? downloads ?? Path.Combine(home, "Downloads") : null;
    }
}
