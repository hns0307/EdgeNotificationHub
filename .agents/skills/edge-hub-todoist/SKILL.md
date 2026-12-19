---
name: edge-hub-todoist
description: Work with this repository’s Todoist project and GitHub-linked Hub tasks when explicitly asked to read, add, update, complete, or delete them.
---

Use the same untracked project mapping (`todoist.project.json`, or the file selected with `HUB_TODOIST_CONFIG`) as the Hub. If the mapping is missing, ask for the intended Todoist project rather than selecting an account-wide default. Prefer the enabled Todoist connector; never expose or commit auth secrets or the user's actual project configuration.

- Filter to the configured project ID, then address a specific task by its stable task ID, not by title or list position. Issue-linked tasks put the canonical `https://github.com/OWNER/REPO/issues/123` URL on its own line in the description; check existing open tasks for that URL before adding another.
- Only create or change tasks on explicit request. If the service reports a failed or uncertain write, read and reconcile before trying again. The Hub uses the Todoist incremental cursor and will see approved updates on its next refresh; do not edit the Hub's SQLite cache to force a change.
- Before deleting, re-read the requested task and verify both IDs. Distinguish deletion from completion. For sync acceptance, use a dedicated synthetic task in an authorized test project, check that the same ID disappears from Hub after refresh and restart, and keep all private identifiers and credentials out of test reports.
- Preserve due date/time and timezone; a date-only deadline is not a scheduled instant. This skill does not schedule Dot reminders or claim they are set.
