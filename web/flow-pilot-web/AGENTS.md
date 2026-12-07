## Frontend Design System

Read `DESIGN.md` before creating or modifying any frontend UI.

- Follow the Flow Pilot Precision Scientific Workbench design language.
- Use the defined semantic and component tokens instead of introducing arbitrary visual values.
- Use MUI Material as the primary UI foundation, with the approved professional component adapters.
- Prefer customizing MUI native controls (including `Tabs`/`Tab`) via `src/app/theme.ts`, `styled`, `slotProps`, or thin wrappers rather than building custom controls from scratch.
- Only depart from MUI for a documented technical necessity (such as DOM/accessibility constraints like document tabs with an independently focusable close button, or specialized interaction models); any custom control must consume the shared design tokens and include full ARIA semantics, keyboard navigation, and automated tests.
- Preserve workspace, document session, command routing, and orthogonal status boundaries.
- Maintain scientific integrity and backend authority.
- Do not introduce generic SaaS dashboard patterns or unauthorized design systems.
- Do not promote proposed design values to accepted architecture decisions without explicit approval.
