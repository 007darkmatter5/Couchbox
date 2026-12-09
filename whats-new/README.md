# What's new notes

When Check for updates says "Version X is ready", Settings > Updates (on the TV) and the /updates web page
show a short "What's new" list. The list comes from the release text or from a file in this folder.

Write plain, friendly sentences a family member would understand. No jargon, no issue numbers.

## Where the notes come from (first match wins)

1. **The GitHub release text.** Add a heading line `## What's new` (`### What's new` also works, in any
   capitals, and the curly apostrophe is fine). Under it write bullet lines starting with `- ` or `* `.
   The list ends at the next heading or the end of the text. A line indented under a bullet continues
   that bullet.
2. **This folder.** If the release text has no such list, the file `whats-new/X.Y.Z.md` is used (the version
   without the `v`, for example `whats-new/0.6.23.md`). It is a plain list of `- ` bullets. Blank lines and
   lines starting with `#` are ignored.

The update-list workflow reads these files from the checkout, so commit the file before the release is
published (or run the workflow again afterwards).

## How each bullet is cleaned

- Markdown is removed (`**bold**`, `*italic*`, `_italic_`, backticks, and `[text](url)` becomes `text`).
- Spaces are collapsed and empty bullets are dropped.
- A bullet longer than 200 characters is cut with an ellipsis.
- At most 12 bullets are kept for a version.

A version with no bullets shows nothing extra.

## Limit

Notes only appear on boxes already running 0.6.23 or later. The 0.6.22 to 0.6.23 update itself shows none.
