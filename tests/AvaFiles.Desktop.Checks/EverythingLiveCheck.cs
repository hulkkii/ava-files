using AvaFiles.Core;
using AvaFiles.Desktop;

internal static class EverythingLiveCheck
{
    internal static int Run(string[] args)
    {
        if (!OperatingSystem.IsWindows() || args.Length != 3 || !File.Exists(args[1]) || args[2].Length == 0)
        {
            Console.Error.WriteLine("On Windows, pass --everything-live <indexed file> <literal phrase in the file>.");
            return 2;
        }

        var path = Path.GetFullPath(args[1]);
        var options = new SearchOptions(Path.GetDirectoryName(path)!, args[2], Contents: true,
            Glob: Path.GetFileName(path), IncludeHidden: true, IncludeIgnored: true);
        var index = new EverythingIpc();
        var query = EverythingSearch.PickerQuery(Path.GetFileName(path), true);
        if (query == null) throw new ArgumentException("Choose a file with a plain name for this check.");
        var reply = index.Query(query, EverythingSearch.PickerLimit, EverythingSearch.IndexTimeout, default);
        if (!reply.Paths.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine(reply.Error ?? "The file was absent from the first 100 indexed hits. Choose a uniquely named indexed file.");
            return 1;
        }

        var feedback = new EverythingSearch.Coverage();
        var hit = EverythingSearch.Run(options, index, new SearchCoverage(), feedback, default)
            .FirstOrDefault(hit => StringComparer.OrdinalIgnoreCase.Equals(hit.Path, path));
        if (hit == null)
        {
            Console.Error.WriteLine($"Phrase not found. {feedback.Summary}");
            return 1;
        }
        Console.WriteLine(hit.IsDocumentMatch ? $"Document match in {path}" : $"Matched {path} at line {hit.Line}");
        return 0;
    }
}
