# Ava Files

![Ava Files searching a repository for a symbol, with matching lines grouped by file and the selected hit open in a syntax-highlighted preview](docs/screenshot.png)

Ava Files is an Avalonia desktop file explorer with recursive text search. Open a folder, press **Ctrl+F** and type a phrase. Search starts after a 350 ms pause, or immediately if you press **Enter** or click **Search**. Editing the query cancels the previous scan. Clear the query with the **×** button or **Esc** to return to the folder. While a scan runs the button reads **Stop**. Each result shows the file name, its parent folder relative to the search root (for example `Archive/Meeting notes/`), the line number and the matching text. Select a result to inspect it, or use **Show in folder** to reveal the file.

## Run Ava Files

On Windows, run `AvaFiles-Setup-<version>-x64.exe`. It installs Ava Files for your account only, without administrator rights, into `%LOCALAPPDATA%\Programs\Ava Files`, and includes the .NET runtime. The installer adds Ava Files to the Start menu and an `ava-files` command to your PATH. It can also add **Open in Ava Files** to Explorer's folder menu. Uninstall it from **Settings → Apps**; your settings and pins in `%LOCALAPPDATA%\AvaFiles` stay.

Alternatively, extract the Windows x64 release ZIP and run `AvaFiles.Desktop.exe`. The ZIP build requires the x64 .NET 11 runtime.

### Open Ava Files from another app

Pass a folder to open it, or a file to open its folder with the file selected:

```sh
ava-files "C:\Projects\site"
ava-files "C:\Projects\site\README.md"
```

An app can check whether Ava Files is installed in any of these ways:

- Look for the `ava-files` command on PATH, the way editors are found by their `code` or `zed` commands. The command is `bin\ava-files.cmd` in the install folder.
- Read the default value of `HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\ava-files.exe`, which is the full path to `AvaFiles.Desktop.exe`.
- Read `InstallLocation` and `DisplayVersion` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\AvaFiles`.

To build and run from source, install the .NET 11 SDK and run this command from the project root. Append a folder path after `--` to choose the starting location.

```sh
dotnet run --project src/AvaFiles.Desktop
```

## Search a folder

By default a search matches both names and text (**Names and contents**): matching files and folders are listed under **File names**, and matching lines under **Contents**, grouped by file. Click either heading to collapse it. Choose **Contents** for text only, or **File names** for names of files and folders only. Open **Filters** (Ctrl+Shift+F); the button shows how many filters are active, for example **Filters (2)**. Use **File pattern** to narrow either search, for example to `*.cs`. **Match case** applies to both the query and the glob. **Regex** accepts a .NET regular expression. Select **Hidden files** to include hidden folders and their contents. As in File Explorer, Windows hides only items with the Hidden attribute, so dot folders such as `.config` show by default; `.git` stays hidden. On other platforms a leading dot also hides an item.

Content search reads UTF-8 and BOM-marked UTF-16 or UTF-32 text, including extensionless files. This covers source code, logs, configuration files, Markdown and CSV.

Search scans on demand and streams results. Select **Over 16 MiB** to include larger files. The scanner skips unreadable entries, nested symbolic links and lines longer than 32,768 UTF-16 code units. A binary block or invalid encoding ends the scan of that file. Regex evaluation times out after 50 ms per candidate. The results list stops at 10,000 matches. **Stop** keeps matches already displayed.

### Search a repository

Inside a Git worktree, Ava Files uses Git’s ignore rules, including nested `.gitignore` files. **Filters → Repo root** searches the whole worktree from a subfolder. **Include ignored files** lets you search generated output. A search started inside an ignored folder, such as `bin` or `release`, searches all of that folder. While results show in a worktree, the **Respects .gitignore** chip says the rules apply, and a click includes ignored files. When the rules leave files out, a notice above the results names them with an **Include ignored files** button, and an empty result offers the same retry. Hidden files have their own switch. Ignore filtering requires `git` on PATH. Turn on **Include ignored files** to search without it.

Select a match and press **Ctrl+E** to open its line in VS Code. Set `AVAFILES_EDITOR` to an executable path to choose another editor. Rider, IntelliJ IDEA, Sublime Text and editors accepting VS Code’s `--goto path:line` syntax are supported. **Ctrl+Shift+C** copies the repo-relative path and line, or a path relative to the current folder outside Git.

### Use Everything on Windows

Start the Everything search client, version 1.4.1 or later, and wait for its index to load. Ava Files uses Everything whenever the client is running, and **Settings → Use Everything** shows whether it does. Turn the option off or on to keep that choice even when the client starts or stops. Ava Files connects to the default Everything instance or the `1.5a` instance through the SDK's Windows IPC. The integration needs the running client and works without an SDK DLL or `es.exe`. [Everything SDK](https://www.voidtools.com/support/everything/sdk/)

- Press **Ctrl+P**, turn on **Indexed drives**, and type words from the filename. The picker shows up to 100 indexed file paths on drive letters, including mapped drives that Everything indexes. **Enter** reveals the selected file. If Everything is unavailable, the picker searches the current repo or folder.
- **Contents** asks Everything for up to 4,096 candidate paths in the selected folder or repo and passes an extension filter when possible. Ava Files reads the files and shows matching lines. A complete, nonempty reply covers indexed files only. If Everything reports more candidates than the reply can hold, Ava Files reads those candidates first and scans the rest of the folder. An empty reply or unavailable client falls back to a folder scan. Turn off **Use Everything** to scan the entire folder for text on every search. In the default **Names and contents** mode, Everything also lists the matching folders, filtered by the same folder, hidden and ignored-file rules.
- For a literal phrase, **Contents** also asks Everything to search PDF, Word, Excel, and PowerPoint files with `content:`. Everything uses the installed IFilters and may miss files absent from its index or text the filters cannot extract. A **Document match · Everything** row identifies the file. Open it in its associated app to read the match. [Everything content search](https://www.voidtools.com/support/everything/searching/#content_searching)

Document search honors the folder, file pattern, hidden and ignored file settings, and the 16 MiB limit unless you turn on **Over 16 MiB**. It checks up to 500 eligible paths and stops waiting after about 12 seconds. The results header reports skipped or partial coverage. Use a narrower folder or file pattern when the document limit is reached. Regex and phrases containing double quotes, wildcards, square brackets, or control characters still run through the Ava Files text scanner. ZIP members use Ava Files search.

## Quick navigation and split panes

Press **Ctrl+P** and type parts of a filename in order. For example, `mw prev` finds `MainWindow.Preview.cs`. The picker searches the current repo, or the current folder outside Git. Use the arrow keys and **Enter** to reveal a file. Type `>` for commands such as **Open terminal here** and **Split pane**, or press **Ctrl+Shift+P** to open the picker with commands listed. In the open picker, **Ctrl+Shift+P** switches to commands and keeps what you typed.

Click **Split** to browse a second folder while keeping search results on the left. Both lists use your chosen row height. **Copy here** and **Move here** transfer the left selection to the right folder. Each list also has **Copy to other pane** and **Move to other pane** in its context menu. Use **Ctrl+X**, navigate to a different pane or tab, then press **Ctrl+V** to move local files. Press **Esc** in the file list to cancel a pending cut.

### Browse SSH and Tailscale hosts

Press **Ctrl+L** in either pane and enter `ssh user@host` for the home directory or `sftp://user@host/home/user/projects` for a specific folder. Remote folders use the regular file list, tabs, breadcrumbs, sorting and preview. To choose a host interactively, click **SSH / SFTP** in the sidebar, press **Ctrl+Alt+S** or type `>ssh` in the command picker. **Open in the right pane** opens split view if needed.

Enter `user@host`, paste `ssh user@host`, or enter an alias from your SSH config. For a custom port or identity file, use an alias. **Tailscale** lists devices with IPv4 addresses from the local `tailscale status --json` command. Type `user@` first to keep that username when choosing a device. You can also enter a LAN address, Tailscale IP or MagicDNS name directly.

The host must offer SFTP over SSH. Verify its host key in a terminal before connecting for the first time. Ava Files uses [Tmds.Ssh](https://github.com/tmds/Tmds.Ssh) with strict host key checking and noninteractive authentication. Use an SSH key or load your key into an SSH agent. The sidebar remembers up to eight recent SSH hosts. Right-click a host to pin it, open it in the right pane or forget it. The pin beside each address bar saves that pane's folder, including SFTP paths and network shares.

The sidebar dot shows the file connection. Green means connected, gray means disconnected or unknown, and red means the last connection attempt failed. Hover over the host for details. When the window is active and has saved SSH hosts, Ava Files checks the local Tailscale device list on activation and once a minute. It does not open SSH connections to check availability. Tailscale online status alone does not guarantee SSH access.

A new SSH connection has five seconds to open. If it fails, both panes keep their current folders and selections. **Retry** opens the same destination in the original pane.

- Double-click or press **Enter** to open a folder or preview a file. **Alt+Up** goes to the parent folder and **F5** refreshes the listing. Remote folders do not support search or automatic refresh.
- Copy files and entire folders between a local folder and an SSH host using **Ctrl+C** and **Ctrl+V** within Ava Files, drag and drop, or **Copy to other pane**. Folder copies include hidden files and empty subfolders. A symbolic link or junction stops the copy. Remote moves, individual file renaming and deletion, and server-to-server copies are unavailable.
- In either SFTP pane, use **Ctrl+Shift+N** to create a folder, **F2** to rename a folder and **Delete** to remove selected folders. **Remote deletion is permanent**, including all contents. Check the host and path before confirming. Cancel is selected by default.
- For longer transfers the status bar shows average speed, percentage and estimated time remaining. Over SFTP these figures refer to the current selected item, including its subfolders. The percentage and time estimate appear once the total size is known and enough data has moved.
- A name conflict stops the batch. Existing folders are never merged. **Esc** cancels the transfer. Each selected file or folder appears under its final name only when complete. Previously completed items stay in place. If cleanup fails, a temporary `.ava-…` file or folder may remain on the host.

### Use the terminal

Press **Ctrl+J**, or click the terminal button at the right end of the toolbar, to open a terminal below the panes. For local folders it runs your default shell (PowerShell 7, Windows PowerShell or Command Prompt on Windows) in the active pane's folder; inside a ZIP it starts beside the archive. While the terminal has focus, every key goes to the shell except **Ctrl+J**, which hides the terminal and returns to the files. A hidden terminal keeps running. Its header buttons change the shell to the pane's current folder, restart the shell in that folder, and hide the terminal. Drag the top edge to resize it. **Ctrl+Plus** and **Ctrl+Minus** in the terminal change its font size, and **Ctrl+0** resets it to 12. Typing `exit` closes it, and the next **Ctrl+J** starts a new shell. **Open terminal here** opens a separate console window for local folders.

In an SFTP pane, **Ctrl+J** or **Open terminal here** opens the integrated terminal using the system OpenSSH client. The server must allow interactive shell access. Each user and host gets a separate shell, independent of the file connection. Focus a pane and press **Ctrl+J** to switch sessions. The terminal header shows the destination. A new session starts in the displayed folder on POSIX shells. Windows drive paths and paths with shell metacharacters such as `&` open the default remote shell instead. Use the **cd** button to change folders in an existing POSIX shell at its prompt.

### Right-click files on Windows

Right-click a file in either pane, or select it and press **Shift+F10**, to open the classic Explorer menu. Right-click empty space, including the space to the right of a row's last column, or press **Shift+F10** with nothing selected, for the folder's menu: **Paste**, **New folder**, **Open terminal here** and **Refresh**, followed by Windows' **New** and **Properties** and your installed folder extensions. A ZIP can offer **Extract All…** and, when the 7-Zip shell extension is enabled, **7-Zip → Extract Here**, **Extract to…**, **Test archive**, and compression commands. Windows and your installed extensions supply the commands for the selection. Select several files or folders in the same directory to archive them together.

The **Ava Files** submenu contains the editor, Git, and split-pane commands. Inside a ZIP, or when selected search results span different folders, the app opens its own menu.

### Work with Git changes

Inside a Git worktree, the status bar shows the focused pane’s branch and changed-file count. Click it for a repo-wide list, including deleted files. Select an entry and press **Enter** to preview its diff. File rows show staged and working-tree status in that order. For example, `M·` means staged, `·M` means modified on disk, and `??` means untracked. A dot beside a folder means it contains changes. Hover over a marker to see staged and working-tree status separately. Status loads in the background on navigation and refreshes when the window regains focus or you press **F5**.

Select a changed file and choose **Diff** in its preview. When it has both staged and unstaged changes, switch between the two patches. Use **File** to return to the ordinary preview. The other pane also offers **Preview Git diff** from the context menu. Diff previews are bounded and run without external diff, text-conversion or clean-filter programs. Files that use a clean filter, such as Git LFS, can appear modified because Ava Files compares their on-disk contents with the index.

For repo-wide search, choose **Filters → Changed files**, or enable **Changed files** in the **Ctrl+P** file picker. This scope uses the files currently on disk, including untracked files. Deleted files remain available in the branch’s change list. To compare checkouts, press **Ctrl+P**, enter `>worktree`, and choose **Open worktree in other pane**.

### Find who is using a file

Right-click a file or folder in either pane and choose **Who is using this?**, or press **Ctrl+P** and type `>who`. Ava Files lists the programs that hold it open, with their process IDs and window titles. **Show window** brings a program's window to the front, for example an installer still waiting behind other windows. When a move, rename, delete or open fails because a file is in use, the same list opens with the error. On Windows the list comes from Restart Manager, as in File Explorer's "File In Use" dialog, and needs no administrator rights. On Linux it comes from `/proc`, which shows only your own processes without root. A folder is checked through its first 2,000 files.

### Ask in River Code or T3 Code

Choose **Settings → Coding assistant**. **Auto** prefers River Code when both apps are installed. Select **River Code** or **T3 Code** to use that app exclusively, or **Disabled** to hide the commands and stop background checks. New windows remember the choice.

Right-click a file, folder or search hit in either pane and choose **Ask in River Code** or **Ask in T3 Code**. You can also use the preview button or press **Ctrl+P** and type `>ask`. Ava Files opens an editable draft through the selected app's `rivercode://` or `t3code://` handler. Search hits include their line number. For a GitHub repository, the draft uses the repo-relative path and identifies the repo (preferring the `origin` remote). Elsewhere it includes the local path. ZIP members include their path inside the archive. You decide when to send the draft. If the handler is unavailable, choose **Copy prompt** to put the draft text on the clipboard.

When the active pane's folder belongs to a project, the middle of the status bar shows its most relevant thread. A thread waiting for your input comes first, then running threads, then threads that stopped in the last day. Settled, snoozed and subagent threads are left out. Click the thread to open it in the chosen app, or choose from the list when there are several. **Ctrl+P** `>thread` lists them too. Hover over or focus the thread to read its latest message.

Threads require a running server and a recent `t3` command with `thread list` and `thread show`. Older desktop apps may only support drafts. Ava Files looks in `T3CODE_HOME/bin`, the app's default folder (`~/.river-code/bin` or `~/.t3/bin`), `PATH` and `~/.local/bin`. It checks in the background at low priority while the window is active, every 15 seconds while a thread works and every 2 minutes otherwise. It caches the project for each folder and reads its threads by project ID.

### Compare files

Select two text files in the same list, or one in each open pane, then choose **Compare files** from the context menu or the command picker. The side-by-side view aligns inserted and removed lines, shows original line numbers, and scrolls both sides together. Press **F3** or **Shift+F3** to move between changes and **Esc** to close. Compare reads local files and ZIP members up to 1 MiB and 12,000 lines each. It compares decoded text, including case and whitespace, with line endings normalized.

## Browse a ZIP

Open a ZIP in either pane to browse its folders. In the main pane, use the usual name or content search and select a hit to preview its line. Images and source files use the same inspector as local files. The archive stays read-only and previews read directly from the selected member. **Alt+Up** at the archive root returns to its containing folder.

ZIP content search has a 256 MiB read budget. **Over 16 MiB** raises the per-member limit to 128 MiB. Nested ZIPs appear as files.

## Browse and manage files

With either file list focused, type the beginning of a file or folder name to select it. Press the same letter again to cycle through matches. After a one-second pause, the next letter starts a new prefix.

To rename a file or folder in either pane, select it, pause, then click its name again or press **F2**. A quick double-click still opens it. The editor selects the name without the last file extension, or the whole name for a folder. Press **Enter** or click elsewhere to save. **Esc** cancels the edit. ZIP members stay read-only.

Drag the sidebar’s right edge or the preview’s left edge to resize it. You can also tab to a divider and press Left or Right. Ava Files remembers the widths and fits them to the available window space, including the compact preview drawer.

On Windows, folder tabs share the title bar with the window buttons. Use a tab’s **×** to close it. Closing the last tab also closes the window. When tabs overflow, the dropdown beside **+** lists all open tabs. The second row contains navigation, the address and the search field. File commands and search options sit directly below.

### Folder navigation in 2.0

Expand a drive, pinned folder or connected SSH host with its sidebar arrow. Expanding leaves the file list in place. Press **Right** to expand or focus the first child and **Left** to collapse or return to the parent. Open a child by name or drop files onto it. **Settings → Expand to current folder** follows the active pane automatically. This setting is off by default.

Press **Ctrl+L** to see recent folders, pins and SSH locations. Type part of a path to filter suggestions or start an absolute local path to complete folder names. Use **↑ / ↓** to select, **Tab** to fill the address, **Enter** to open and **Esc** to cancel. Ava Files stores the last 30 distinct folder paths, including SFTP addresses, in `recent-folders.json` alongside your settings. Use **×** to remove a history entry. Pins and saved SSH hosts are managed separately. Suggestions do not initiate SSH connections.

Click a **›** between folders to list subfolders, or press **Ctrl+Shift+L**, select a segment with **← / →** and press **↓**. Right-click a segment to open it in a new tab, window or the opposite pane, copy its path or name, pin it or open a terminal there. Local Windows folders also offer **Properties**. ZIP paths only offer browsing and copying the path or name.

Click a folder in either address bar to jump to that parent. On long paths, **…** lists the ancestors that do not fit. Click the current folder or press **Ctrl+L** to type a path. As in File Explorer, a typed path can use environment variables such as `%LOCALAPPDATA%\Programs`, `~` for your profile, `shell:` folders such as `shell:Downloads`, and surrounding quotes from a pasted path. **Esc** returns to the listing. Breadcrumbs also work inside ZIP archives. Double-click a file to open it in its associated application. The folder list refreshes when files change.

Click **Name**, **Type**, **Size**, or **Modified** to sort. Type uses the file extension and also works inside ZIPs. The arrow shows the current sort direction. Click the same heading again to reverse it. Drag the divider to the right of a heading to resize the column, or focus the divider and press Left or Right. Ava Files remembers column widths. Scroll the list horizontally when the columns extend past the pane.

Right-click empty space in a folder and choose **Sort by** or **Group by**, or type `>sort` or `>group` in the picker (Ctrl+P). Group by **Date modified** puts files under Today, Yesterday, Earlier this week and older periods; Group by **Type** collects them by file type. Click a group heading to collapse or expand it. Each folder remembers its own sort and grouping, so Downloads can stay grouped by date while a projects folder stays sorted by name. Folders without a saved view are sorted by name without groups. The split pane uses the view saved for the folder it shows.

The file list defaults to 25-pixel rows. Open **Settings** in the bottom-left corner to choose 22, 25 or 28-pixel rows. Content results group matching lines under each file. Click the match count to fold or unfold a group.

Click **Preview** or press **Space** in the file list to toggle the preview pane. It starts closed and remembers your choice across launches. At narrow window widths, the pane becomes a drawer. Opening **Split** hides the preview to leave both file lists visible. For binary files such as installers, the pane shows the file type, size, location, and modified time. Select a value and press **Ctrl+C** to copy it.

Select a source file in the open pane to see a read-only AvaloniaEdit preview with TextMate highlighting for supported languages. Select a search hit to scroll to its line and select the matched text. **Wrap** toggles long-line wrapping. The expand button (**F4**) gives the preview the width of the file list. Preview reads the first 256 KiB of text and shows the matching snippet when a hit is beyond that range. **Open file** launches the system-associated app. The pane also previews PNG, JPEG, WebP, and BMP images up to 32 MiB and 24 megapixels, with fit and 1:1 views. Markdown and HTML files have a render button next to **Wrap**. Rendered HTML runs without scripts or network access, so only inline styles and embedded `data:` images and fonts load. Its web links open in your browser. On Windows and macOS, a PDF opens in the system browser engine's viewer, with paging, zoom and search. **F6** moves focus between the preview and the selected row. In the editor, **Esc** clears a selection and then returns to the row. At the row, **Esc** dismisses the drawer until you widen the window or reopen it.

**Settings** also switches between River dark and River light. The app remembers both choices.

Refresh, New folder, and expand or restore preview use outline icons. Hover one to see its name and shortcut. Screen readers announce the same name, which follows the current state, such as **Restore preview**.

Use Ctrl or Shift to select multiple items. **Copy**, **Cut** and **Paste** use the system clipboard. **Move to…** opens a destination picker. You can move files and folders between drives. Canceling a batch leaves completed transfers in place.

On Windows, Ava Files uses the Windows copy engine for local paths. Windows handles progress, cancellation and name conflicts for paste, drag and drop, **Move to…** and transfers between panes.

On other platforms and for clipboard items without local paths, Ava Files shows progress and **Cancel** in the status bar. For a name conflict, skip the item, replace a regular file or cancel. The built-in copier does not merge folders or copy symbolic links. It stages each copy before replacing an existing file.

When the built-in mover copies across drives, it checks each source file's size and modification time again before deleting it. If either changed, the source stays in place and Ava Files reports the conflict. Compare both versions before retrying.

With a local file list focused, press **Ctrl+Z** to undo and **Ctrl+Y** to redo. Both panes and all tabs in a window share up to 32 actions until the window closes. The folder menu and command picker show the next available action. Text fields and the terminal keep their own shortcuts.

Ava Files tracks local renames, new folders, copies and moves to vacant paths. A multi-item transfer counts as one action. Undoing a copy removes the duplicate after checking the original and copy, including file contents. Keep the original in place. Undoing folder creation requires an empty folder. Delete, replacement, merged folders, links, SSH actions and commands run by shell extensions are outside this history. A new file operation clears redo.

**Delete…** (Delete) requests confirmation. For local items on Windows it requests the Recycle Bin, and Shift+Delete asks to delete permanently, as in Explorer. Linux and macOS use permanent deletion. Both panes support Delete and Shift+Delete.

| Shortcut | Action |
| --- | --- |
| Ctrl+P / Ctrl+Shift+P | Find a file / run a command |
| Ctrl+F / Ctrl+L | Focus search / edit the folder path |
| Ctrl+Shift+L | Focus the nearest parent in the active pane. Use Left/Right to choose a breadcrumb, Enter to open it, or Esc to return to the files |
| Ctrl+Shift+F | Toggle advanced search filters |
| Space / F4 | Toggle preview from the file list / expand or restore preview |
| F3 / Shift+F3 | Next / previous visible match |
| Ctrl+Enter | Open selected item in its associated application |
| Ctrl+G | Go to a line in the open code preview |
| Ctrl+T / Ctrl+W | Open / close a folder tab |
| Ctrl+N | Open the active pane's folder in a new window |
| Alt+Left / Alt+Right / Alt+Up | Back / forward / parent folder |
| Backspace | Back when the file list has focus |
| Mouse back / forward buttons | Back / forward in the pane under the pointer |
| Ctrl+Z / Ctrl+Y | Undo / redo a local file operation |
| Ctrl+Shift+N / F2 | Create a folder / rename the selection |
| Ctrl+C / Ctrl+X / Ctrl+V | Copy / cut / paste files |
| Ctrl+J | Show, focus or hide the terminal |
| F5 / Esc | Refresh folder / stop search or leave results |

## Build and verify

From the repository root with the .NET 11 SDK and Git on PATH, run the same Release build, core tests, and headless desktop checks as Windows and Linux CI.

```sh
dotnet msbuild eng/verify.proj
```

Add `-p:CaptureScreenshots=true` to save the rendered frames under `artifacts/ui-review/`. See the [UI review skill](.agents/skills/review-avalonia-ui/SKILL.md) for the available states.

To build the Windows installer, install [NSIS](https://nsis.sourceforge.io) 3 and run the command below. It publishes a self-contained Windows x64 build and writes `artifacts/installer/AvaFiles-Setup-<version>-x64.exe`. The version defaults to the latest Git tag. Pass `-p:Version=1.4.0` to set it, and `-p:Makensis=<path>` if `makensis` is not in `Program Files (x86)\NSIS` or on PATH.

```sh
dotnet msbuild eng/installer.proj -p:Version=1.4.0
```

To package a framework-dependent Windows x64 build, run

```sh
dotnet publish src/AvaFiles.Desktop -c Release -r win-x64 --self-contained false -o artifacts/windows-x64
```

The desktop project owns the Avalonia views and file actions. AvaFiles.Core contains the search engine and has no GUI dependencies. The desktop checks exercise the window using Avalonia Headless and temporary files. They write theme, row height and pins to a temporary settings folder. Pass a PNG path, for example `-- /tmp/ava.png`, to also save dark, light and compact frames beside it.

On Windows, run the live Everything check against a uniquely named indexed file and a phrase you know it contains. Use a PDF or Office document to exercise the installed document filter.

```powershell
dotnet run --project tests/AvaFiles.Desktop.Checks -c Release -- --everything-live "C:\Projects\release-notes.pdf" "migration guide"
```

The desktop checks use simulated providers and stand-in commands for both assistants. With the corresponding app running, use its live check to read a real project's threads.

```powershell
dotnet run --project tests/AvaFiles.Desktop.Checks -c Release -- --river-code-live "C:\Projects\my-app"
dotnet run --project tests/AvaFiles.Desktop.Checks -c Release -- --t3-code-live "C:\Projects\my-app"
```

## Run the performance benchmark

```sh
dotnet run --project tools/Perf -c Release
```

The benchmark creates temporary files, warms each workload twice, checks the result count, and reports the median and range of seven timed runs. It measures recursive name and content searches, a 1.2-million-line log, refreshing an unchanged 6,000-file folder, displaying 10,000 hits, and switching between two C# previews. Desktop timings use Avalonia Headless. Preview timing ends at the read-only status notification and excludes later highlighting and painting. Run on the same machine and disk for a before-and-after comparison.
