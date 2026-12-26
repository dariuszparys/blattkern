---
name: review
description: Independently review a Blattkern PDF, API, package or tooling diff against its exact base and head.
---

Read AGENTS.md, SECURITY.md and the compatibility section of src/Blattkern/README.md. Resolve both SHAs
and inspect the merge-base diff, including fixtures, generated files and workflow permissions. Label
uncommitted edits separately. Check bounded decoding, shared budgets, stream ownership, prefix retention,
atomic writes, unsupported inputs, stable error codes, public signatures and parameter names. Require
synthetic regressions for changed behavior and independent output checks where reader and writer can
agree incorrectly. Check trimming, determinism and runtime dependencies. Keep application policy outside
the library. Treat the historical handoff as file compatibility only.

For a change in library behavior, name a plausible wrong implementation that would still pass the
checks. Try it in a scratch copy, and ask for a test that rejects it if the checks pass.

Use .agents/skills/verify/SKILL.md for affected paths. Report ordered findings with location,
reproducer, caller impact and missing evidence. Check live branch rules and CI for the exact revision.
Separate a merge simulation from the reviewed head. Recheck after changes. Never publish findings
or approve a merge as part of this review.
