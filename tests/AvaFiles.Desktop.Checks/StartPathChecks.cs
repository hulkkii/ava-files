using Avalonia.Controls;
using AvaFiles.Desktop;

static class StartPathChecks
{
    /// <summary>Checks the paths other apps pass on the command line, such as `ava-files &lt;file&gt;` and Explorer's quoted drive root.</summary>
    internal static void Run(Action<Func<bool>, string?> wait, Action<bool, string> check)
    {
        var fixture = Directory.CreateTempSubdirectory("ava-start-");
        try
        {
            string folder = fixture.CreateSubdirectory("Reports").FullName;
            string file = Path.Combine(folder, "summary.txt");
            File.WriteAllText(file, "summary");
            File.WriteAllText(Path.Combine(folder, "other.txt"), "other");
            string settings = fixture.CreateSubdirectory("Settings").FullName;

            var window = new MainWindow(file, settings);
            window.Show();
            try
            {
                var files = window.FindControl<ListBox>("Files")!;
                wait(() => window.FindControl<TextBox>("Address")!.Text == folder && files.ItemCount == 2, "a file path opens its folder");
                check((files.SelectedItem as Entry)?.FullPath == file && files.SelectedItems!.Count == 1, "a file path selects that file");
            }
            finally { window.Close(); }

            if (OperatingSystem.IsWindows())
            {
                // Explorer's "%V" for a drive root arrives as C:" because the backslash escapes the closing quote.
                string drive = Path.GetPathRoot(folder)!;
                var root = new MainWindow(drive.TrimEnd('\\') + "\"", settings);
                root.Show();
                try
                {
                    wait(() => root.FindControl<TextBox>("Address")!.Text == drive, "a quoted drive root opens the drive");
                }
                finally { root.Close(); }
            }
        }
        finally { fixture.Delete(true); }
    }
}
