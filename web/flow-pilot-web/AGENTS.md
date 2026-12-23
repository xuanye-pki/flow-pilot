## Frontend Design System

Read `DESIGN.md` before creating or modifying any frontend UI.

- Follow the Flow Pilot Precision Scientific Workbench design language.
- Use the defined semantic and component tokens instead of introducing arbitrary visual values.
- Use MUI Material as the primary UI foundation, with the approved professional component adapters.
- Prefer customizing MUI native controls (including `Tabs`/`Tab`) via `src/app/theme.ts`, `styled`, `slotProps`, or thin wrappers rather than building custom controls from scratch.
- Only depart from MUI for a documented technical necessity (such as DOM/accessibility constraints like document tabs with an independently focusable close button, or specialized interaction models); any custom control must consume the shared design tokens and include full ARIA semantics, keyboard navigation, and automated tests.
- For the method library, use the Method library section of `DESIGN.md` for panel geometry, two-line rows, badges and toolbar placement. Keep permissions and version semantics intact.
- Preserve workspace, document session, command routing, and orthogonal status boundaries.
- Maintain scientific integrity and backend authority.
- Do not introduce generic SaaS dashboard patterns or unauthorized design systems.
- Do not promote proposed design values to accepted architecture decisions without explicit approval.

## UI/UX Rules — Minimal Interface Copy

- Prefer self-explanatory controls, clear labels, and logical layouts over explanatory text.
- Do not add subtitles, descriptions, helper text, or instructional content unless necessary.
- Never repeat information already conveyed by labels, controls, values, or visual states.
- Use concise, actionable wording and progressive disclosure for additional information.
- Preserve essential constraints, validation, safety warnings, and accessibility.

**Default principle:** If removing text does not reduce usability, remove it.
