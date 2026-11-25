# Domain docs

## Before exploring

This repository uses a single-context layout:

- `CONTEXT.md` at the repository root: domain terminology and context.
- `docs/adr/`: architectural decisions.

Read `CONTEXT.md` and ADRs relevant to the work.

If these files do not exist, proceed silently. Create them lazily through
domain-modeling when terminology or decisions are actually resolved.

The existing architecture baseline is documented under `docs/architecture/`;
use the entry points in `README.md` when architecture context is needed.

## Vocabulary

Use the terminology defined in `CONTEXT.md` in issues, proposals and tests.
If a required concept is missing, reconsider the term or note the gap for
domain-modeling.

## ADR conflicts

Explicitly identify any proposal that contradicts an existing ADR,
including the decision and the reason to revisit it.
