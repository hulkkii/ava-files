namespace AvaFiles.Core;

public readonly record struct ArchiveLocation(string ArchivePath, string MemberPath)
{
    private const string Prefix = "zip:";
    private const string Separator = "!/";

    public static bool IsArchiveLocation(string? path) => path?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    public static bool IsZipFile(string path) =>
        string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);

    public static ArchiveLocation Parse(string address)
    {
        int separator = IsArchiveLocation(address) ? address.IndexOf(Separator, Prefix.Length, StringComparison.Ordinal) : -1;
        if (separator <= Prefix.Length)
            throw new ArgumentException("Enter a ZIP address in the form zip:/path/archive.zip!/folder.");
        string archivePath = address[Prefix.Length..separator]
            .Replace("%21", "!", StringComparison.Ordinal)
            .Replace("%25", "%", StringComparison.Ordinal);
        if (!Path.IsPathFullyQualified(archivePath) || !IsZipFile(archivePath))
            throw new ArgumentException("The ZIP address must include an absolute path to a ZIP file.");
        return new ArchiveLocation(Path.GetFullPath(archivePath), address[(separator + Separator.Length)..].TrimEnd('/'));
    }

    public string Name => MemberPath.Length == 0 ? Path.GetFileName(ArchivePath) : MemberPath[(MemberPath.LastIndexOf('/') + 1)..];

    public string? ParentAddress
    {
        get
        {
            if (MemberPath.Length == 0) return Path.GetDirectoryName(ArchivePath);
            int slash = MemberPath.LastIndexOf('/');
            return (this with { MemberPath = slash < 0 ? "" : MemberPath[..slash] }).ToString();
        }
    }

    public override string ToString() =>
        Prefix + ArchivePath.Replace("%", "%25", StringComparison.Ordinal).Replace("!", "%21", StringComparison.Ordinal) +
        Separator + MemberPath;
}
