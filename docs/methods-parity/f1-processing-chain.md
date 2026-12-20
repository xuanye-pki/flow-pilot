# F1 — Processing chain authoring

Tracks #38. Comparison reference: Spectrum UV `95cca4f6bfed288b2c152949bcd5c37f76421658`. The supplemental matrix and real Server replay used Flow Pilot main after #125 (`5e87460945dd36fa4836cf8abcefada4578b213e`). #126 changes only the PTCK copy gate/tests, not this authoring surface.

## Rendered comparison

| Method type | Visible chains, in order |
| --- | --- |
| Scan | Processing |
| Wavelength Program | Processing |
| Scanning Quant | Pre-Processing → Post-Processing |
| Wavelength Quant | Processing |
| Time Drive | Processing → Post-Processing |
| Thermal Denaturation | Processing |

The pinned and target browsers opened each type, read the navigation, and expanded each available Add control. Chain names, relative order, visibility, and available step sets matched. In Scanning Quant the reference groups Equation last under Calculation, while Flow Pilot lists it first. Time Drive places its separate non-chain Rate section between the chains in the reference and before the chains under acquisition in Flow Pilot.

Paired 1280×800 and 1440×900 Pre/Post captures compare the reference's stock DNA Purity method with a disposable Flow Pilot draft of the same processing setup (ordered Smooth and disabled Derivative; same Purity Ratio equation). These are configuration comparisons, not equivalent result plots. The target uses explicit recorded preview rather than the reference's synthetic result rows.

## Authoring and persistence evidence

- #116: actual Scan row-menu Insert Before, Escape leaves the draft untouched, one Undo/Redo, one successful draft PUT and the original processing revision stays readable. #125: real Chromium plus PostgreSQL 17.12 at both viewports; new Peak Table before Interpolate uses acquisition bounds, new Normalize after Interpolate uses exact narrowed bounds. Saved order, values, and acquisition fields survive a fresh Server and browser.
- Supplemental Duplicate: real Chromium against Server and isolated PostgreSQL 17.12; Duplicate produces a fresh UUID, preserves the linked step dependency and original parameters, accepts a local parameter change to exact `1.25000`, and advances the processing revision. A distinct Server process and fresh Chromium reopened all three ordered IDs, the copied dependency, and the exact input.
- The Time Drive Server/browser evidence shows that deleting a referenced step requires confirmation; Cancel leaves the draft clean. Saving after disabling or removing the predecessor returns `InvalidProcessingDependency` with the persisted method unchanged. Backend acceptance also covers invalid forward/revision references.
- Acquisition-only edits do not advance the processing revision; processing-only edits leave the acquisition setup unchanged. The still-published acquisition revision points to its original processing revision after later draft edits.

No physical device, formal execution, or blanket arithmetic preview parity was exercised. Preview operators and external resources retain their own acceptance in #39–43 and #8.
