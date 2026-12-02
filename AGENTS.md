# Working on Ava Files

Ava Files is a keyboard-first file explorer for developers. Keep file rows dense and use the existing River theme resources for both light and dark views. Give icon-only commands an accessible name and a tooltip.

- Keep filesystem traversal and matching in `src/AvaFiles.Core`. Avalonia views, OS integrations, and UI state belong in `src/AvaFiles.Desktop`.
- Follow a changed command through its applicable entry points: both panes, menu, picker, and shortcut. Check the selection and destination when switching panes or tabs. ZIP members are read-only.
- Keep long searches cancellable. A stopped search keeps the hits already shown. Use temporary folders and isolated preferences for file operations and desktop checks.
- From the root, run `dotnet msbuild eng/verify.proj` for the Release build, core tests, and executable desktop checks. For a visible change, use the [Avalonia UI review skill](.agents/skills/review-avalonia-ui/SKILL.md) to inspect the affected state.
- For changes to traversal, results rendering, or previews, the [performance benchmark](README.md#run-the-performance-benchmark) supports before-and-after measurements. For the Windows Everything integration, distinguish fake-provider checks from a [live client and IFilter check](README.md#build-and-verify).
