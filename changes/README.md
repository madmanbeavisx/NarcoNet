# News fragments

Every user-visible change gets a small file in this directory. At release time
[towncrier](https://pypi.org/project/towncrier/) collects them into a new section at the top of
`CHANGELOG.md` and deletes the fragments.

**Why not just edit `CHANGELOG.md`?** Because it is far too easy to add an entry to a section that
has already shipped, silently rewriting the history of a release people already have. Towncrier only
ever inserts at the `<!-- towncrier release notes start -->` marker and never touches anything below
it, so that mistake becomes structurally impossible. It also removes changelog conflicts between
branches: two people adding entries touch two different files instead of the same lines.

## Adding an entry

```bash
mise run changelog                       # prompts for name and content
mise run changelog fix-stale-hashes.bugfix
```

Or write the file yourself — a fragment is just a Markdown file named `<name>.<type>.md`:

```
changes/42.bugfix.md                     # references issue 42
changes/fix-stale-hashes.bugfix.md       # no issue number
```

Its whole content is one changelog entry. Multi-line is fine; keep it to what a **user** would want
to know — what changed for them, and why it matters. Implementation detail belongs in the commit
message.

## Types

| Type | Section | Use for |
|---|---|---|
| `feature` | Features | new capability |
| `bugfix` | Bug Fixes | something that was broken |
| `improvement` | Improvements | existing behaviour made better |
| `removal` | Removals | removed or deprecated |
| `doc` | Documentation | docs only |
| `misc` | Miscellaneous | anything else worth mentioning |

## Previewing and releasing

```bash
mise run changelog-draft                 # show what the pending fragments would produce
towncrier build --version 1.3.0          # write the section and delete the fragments
```

Build the changelog as part of cutting a release, not before — the version number is decided then.
