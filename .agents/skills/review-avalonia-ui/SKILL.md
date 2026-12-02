---
name: review-avalonia-ui
description: Verify a visible Ava Files desktop change using Avalonia Headless screenshots and pointer and keyboard interaction. Use for layout, theme, density, focus, selection, and overflow reviews.
---

# Review an Ava Files UI change

From the repository root, render fresh frames with the .NET 10 SDK and Git on PATH.

```sh
dotnet msbuild eng/verify.proj -p:CaptureScreenshots=true
```

Open the relevant PNGs under `artifacts/ui-review/`. The base image shows search and preview. The `-light`, `-compact`, `-tabs`, and `-compare` frames cover light theme, the narrow preview drawer, overflowing tabs, and file comparison. Pick the state that actually shows the change. If it is missing, reproduce it in the desktop checks or open the app on a temporary fixture.

- Inspect at normal and compact widths for clipping and lost controls. Look at the rendered glyphs when checking alignment. Two centered button rectangles can still put a text glyph and a vector icon on different visual centerlines.
- Exercise the affected action with a pointer and its keyboard path. Check which item gets acted on and where focus returns. For compact or overflow layouts, use enough items to trigger the layout.
- Report the state and interaction you verified. Link the relevant frame when it explains a finding. Distinguish a headless render from a native platform check when window chrome, shell integration, or display scaling matters.
