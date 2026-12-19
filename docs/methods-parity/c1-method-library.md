# C1: Method Library workbench (#13)

Reference: Spectrum UV `95cca4f6bfed288b2c152949bcd5c37f76421658`, A1 library-initial, library-selected, library-row-menu and library-filter-empty captures. Flow Pilot's workbench shell, tokens, palette, and document IDs are unchanged.

- The folders, method list, and inspector are independently usable top-aligned panes. The existing splitters resize both side panes; closing and reopening a pane retains its width and the current selection.
- All Methods and Favorites are virtual views. The physical tree shows recursive folder counts from the unfiltered library, while the center counts visible methods. Opening a folder synchronizes its breadcrumb and inspector selection without letting search change the favorite/folder counts. “Go to folder” uses the selected method's real destination.
- The inspector only describes the active scope and uses the current persisted method configuration, not the connected instrument’s capability profile, for model and acquisition details. Click, keyboard focus, and Space select; double-click or Enter opens. Opening by menu, existing explicit name buttons, or inspector uses the same existing document ID, so repeat opens activate the existing tab. More actions are available by button, right-click, and Shift+F10; context actions select their row before opening.
- Empty library, empty folder, empty favorites, and no filter results are different states. Failed method/folder requests have scoped retries.

## Verification

Run in `web/flow-pilot-web`:

```sh
pnpm check
pnpm test src/features/methods/MethodLibraryWorkspace.test.tsx src/features/methods/MethodsWorkspace.test.tsx --maxWorkers=1
```

The independent Chromium worktree evidence is in ignored `artifacts/c1/` (scripts, screenshots, accessibility snapshots, geometry, and logs). The harness brings up an empty PostgreSQL 17.12 over loopback, runs the exact prebuilt B4 Server from the same source revision, and creates 13 folders and seven methods through real HTTP APIs. Tests use the pinned reference names, folder hierarchy, and supported acquisition values. No device, shared database, published-policy simulation, or remote write is used. The screenshot baseline and comparison are both 1280×800 and 1440×900, standard density, browser zoom and DPR 1.

C2 (#14) owns the AG Grid migration, filtering refinements, and durable personal favorites; C3–C5 own expanded folder/method commands and creation. Review/lock metadata and analysis preview fields visible in Spectrum UV aren't injected into these fixtures: the target UI shows its actual draft status and data. C1 does not assert color/typography pixel equality across different shells, locale, or future features.
