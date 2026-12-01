# Ava Files

Ava Files is an Avalonia desktop file explorer with recursive text search. Open a folder, press **Ctrl+F**, type a phrase, and press **Enter** or click **Search**. While a scan runs the button reads **Stop**. Each result shows the file name, its parent folder relative to the search root (for example `Archive/Meeting notes/`), the line number and the matching text. Select a result to inspect it, or use **Show in folder** to reveal the file.

## Run Ava Files

Extract the Windows x64 release ZIP and run `AvaFiles.Desktop.exe`. The packaged app requires the x64 .NET 10 runtime, version 10.0.4 or later in the 10.0 series.

To build and run from source, install the .NET 10 SDK and run this command from the project root. Append a folder path after `--` to choose the starting location.

```sh
dotnet run --project src/AvaFiles.Desktop
```

## Search a folder

Choose **Contents** for text or **File names** for names of files and folders. Open **Filters** (Ctrl+Shift+F); the button shows how many filters are active, for example **Filters (2)**. Use **File pattern** to narrow either search, for example to `*.cs`. **Match case** applies to both the query and the glob. **Regex** accepts a .NET regular expression. Select **Hidden files** to include hidden folders and their contents.

Content search reads UTF-8 and BOM-marked UTF-16 or UTF-32 text, including extensionless files. This covers source code, logs, configuration files, Markdown and CSV. PDF and Office document text extraction are outside its scope.

Search scans on demand and streams results. Select **Over 16 MiB** to include larger files. The scanner skips unreadable entries, nested symbolic links and lines longer than 32,768 UTF-16 code units. A binary block or invalid encoding ends the scan of that file. Regex evaluation times out after 50 ms per candidate. The results list stops at 10,000 matches. **Stop** keeps matches already displayed.

### Search a repository

Inside a Git worktree, Ava Files uses Git’s ignore rules, including nested `.gitignore` files. **Filters → Repo root** searches the whole worktree from a subfolder. **Include ignored files** lets you search generated output. Hidden files have their own switch. Ignore filtering requires `git` on PATH. Turn on **Include ignored files** to search without it.

Select a match and press **Ctrl+E** to open its line in VS Code. Set `AVAFILES_EDITOR` to an executable path to choose another editor. Rider, IntelliJ IDEA, Sublime Text and editors accepting VS Code’s `--goto path:line` syntax are supported. **Ctrl+Shift+C** copies the repo-relative path and line, or a path relative to the current folder outside Git.

## Quick navigation and split panes

Press **Ctrl+P** and type parts of a filename in order. For example, `mw prev` finds `MainWindow.Preview.cs`. The picker searches the current repo, or the current folder outside Git. Use the arrow keys and **Enter** to reveal a file. Type `>` for commands such as **Open terminal here** and **Split pane**.

Click **Split** to browse a second folder while keeping search results on the left. Both lists use your chosen row height. **Copy here** and **Move here** transfer the left selection to the right folder. Each list also has **Copy to other pane** and **Move to other pane** in its context menu. Use **Ctrl+X**, navigate to a different pane or tab, then press **Ctrl+V** to move local files. A cut takes effect when you paste in Ava Files. Existing destination names stop the transfer.

### Ask in River Code

Right-click a file, folder or search hit in either pane and choose **Ask in River Code**, or press **Ctrl+P** and type `>ask`. Ava Files opens an editable River Code draft through the registered `rivercode://` handler. Search hits include their line number. For a GitHub repository, the draft uses the repo-relative path and identifies the repo (preferring the `origin` remote). Elsewhere it includes the local path. ZIP members include their path inside the archive. You decide when to send the draft. If the handler is unavailable, choose **Copy prompt** to put the draft text on the clipboard.

## Browse a ZIP

Open a ZIP in either pane to browse its folders. In the main pane, use the usual name or content search and select a hit to preview its line. Images and source files use the same inspector as local files. The archive stays read-only and previews read directly from the selected member. **Alt+Up** at the archive root returns to its containing folder.

ZIP content search has a 256 MiB read budget. **Over 16 MiB** raises the per-member limit to 128 MiB. Nested ZIPs appear as files.

## Browse and manage files

Use tabs, the editable address bar, pinned folders and the drive list to navigate. Double-click a file to open it in its associated application. The folder list refreshes when files change. Click a column heading to sort. The file list defaults to 25-pixel rows. Open **View** at the bottom of the sidebar to choose 22, 25 or 28-pixel rows. Content results group matching lines under each file. Click the match count to fold or unfold a group.

Select a source file to open the read-only AvaloniaEdit preview. TextMate highlights supported languages. Select a search hit to scroll to its line and select the matched text. **Wrap** toggles long-line wrapping. The expand button (F4) gives the preview the width of the file list and turns into a restore button. Preview reads the first 256 KiB of text and shows the matching snippet when a hit is beyond that range. **Open file** launches the system-associated app. It also previews PNG, JPEG, WebP and BMP images up to 32 MiB and 24 megapixels, with fit and 1:1 views. At narrow window widths, press **Space** with a file selected to open the preview drawer. **F6** moves focus between code and the selected row. In the editor, **Esc** clears a selection and then returns to the row. At the row, **Esc** closes the drawer. The pin button keeps it open as the window narrows and stays highlighted while pinned.

**View** also switches between River dark and River light. The app remembers both choices.

Refresh, New folder, expand/restore and pin use outline icons. Hover one to see its name and shortcut. Screen readers announce the same name, which follows the current state, such as **Restore preview** or **Unpin preview**.

Use Ctrl or Shift to select multiple items. **Copy** and **Paste** use the system file clipboard. **Move to…** opens a destination picker. Copies refuse name collisions and symbolic links. Directory moves use the operating system's rename operation and require a destination on the same volume. For a cross-volume folder transfer, copy the folder, verify the destination, then delete the source. When a batch encounters an error, items already transferred stay at the destination.

**Delete…** requests confirmation. On Windows it requests the Recycle Bin. Linux and macOS use permanent deletion.

| Shortcut | Action |
| --- | --- |
| Ctrl+F / Ctrl+L | Focus search / address bar |
| Ctrl+Shift+F | Toggle advanced search filters |
| Space / F4 | Toggle preview from the file list / expand or restore preview |
| F3 / Shift+F3 | Next / previous visible match |
| Ctrl+Enter | Open selected item in its associated application |
| Ctrl+G | Go to a line in the open code preview |
| Ctrl+T / Ctrl+W | Open / close a folder tab |
| Alt+Left / Alt+Right / Alt+Up | Back / forward / parent folder |
| Ctrl+Shift+N / F2 | Create a folder / rename the selection |
| Ctrl+C / Ctrl+V | Copy / paste files |
| F5 / Esc | Refresh folder / stop search or leave results |

## Build and verify

```sh
dotnet build AvaFiles.slnx -c Release
dotnet test tests/AvaFiles.Core.Tests -c Release
dotnet run --project tests/AvaFiles.Desktop.Checks -c Release
dotnet publish src/AvaFiles.Desktop -c Release -r win-x64 --self-contained false -o artifacts/windows-x64
```

The desktop project owns the Avalonia views and file actions. AvaFiles.Core contains the search engine and has no GUI dependencies. The desktop checks exercise the window using Avalonia Headless and temporary files. They write theme, row height and pins to a temporary settings folder. Pass a PNG path, for example `-- /tmp/ava.png`, to also save dark, light and compact frames beside it.

## Run the performance benchmark

```sh
dotnet run --project tools/Perf -c Release
```

The benchmark creates temporary files, warms each workload twice, checks the result count, and reports the median and range of seven timed runs. It measures recursive name and content searches, a 1.2-million-line log, refreshing an unchanged 6,000-file folder, displaying 10,000 hits, and switching between two C# previews. Desktop timings use Avalonia Headless. Preview timing ends at the read-only status notification and excludes later highlighting and painting. Run on the same machine and disk for a before-and-after comparison.
