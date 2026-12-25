# Issue tracker: GitHub

Issues and specs live in GitHub Issues for `xuanye-pki/flow-pilot`.
Use the `gh` CLI from this repository.

## Conventions

- Create: `gh issue create --title "..." --body-file <file>`
- Edit body: `gh issue edit <number> --body-file <file>`
- Read: `gh issue view <number> --comments`
- List: `gh issue list --state open --json number,title,body,labels`
- Comment: `gh issue comment <number> --body-file <file>`
- Apply or remove labels: `gh issue edit <number> --add-label "..." --remove-label "..."`
- Close: `gh issue close <number> --comment "..."`

For multiline bodies, write the exact text to a temporary file and use
`--body-file`.

When a skill says "publish to the issue tracker", create a GitHub issue.
When it says "fetch the relevant ticket", read the issue and its comments.

## Revising specs and tickets

The parent spec and ticket bodies define the current scope and acceptance
criteria. Keep comments for discussion, rationale and history.

When requirements change, incorporate approved decisions into the spec and
each affected ticket before implementation. Replace superseded criteria,
record any interim decisions and link the revision comment. Update GitHub's
native sub-issue and blocking relationships. Remove obsolete dependencies
when work is cancelled. Verify the published bodies and relationships with `gh`.

Before starting a ticket, read it and its parent spec, including comments.
The two bodies should suffice to implement and test the ticket without
reconstructing decisions from comment history. If a newer decision conflicts
with either body, flag it and resolve the conflict before implementing the
affected behaviour.

## Pull requests as a triage surface

**PRs as a request surface: no.**
