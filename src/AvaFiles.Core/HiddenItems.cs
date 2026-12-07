namespace AvaFiles.Core;

/// <summary>Decides which items the Hidden files setting leaves out.</summary>
public static class HiddenItems
{
    /// <summary>
    /// On Windows, only the Hidden attribute hides an item, as in File Explorer, so folders such as <c>.aws</c> stay
    /// visible. Elsewhere a leading dot also hides it. A <c>.git</c> folder or file is always hidden, as Git for
    /// Windows marks it by default, even when the attribute was lost (for example in a copied tree).
    /// </summary>
    public static bool IsHidden(string name, FileAttributes attributes) =>
        (attributes & FileAttributes.Hidden) != 0 || name == ".git" || (DotNamesHidden && name.StartsWith('.'));

    /// <summary>Whether a leading dot alone hides an item on this platform.</summary>
    public static bool DotNamesHidden { get; } = !OperatingSystem.IsWindows();
}
