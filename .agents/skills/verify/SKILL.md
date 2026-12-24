---
name: verify
description: Verify a Blattkern change from the Blattkern.slnx root, including public PDF behavior, corpus results and resource limits.
---

Read AGENTS.md and docs/DEVELOPMENT.md. Record HEAD and local changes. Run the "Check the library" block,
including the fixed ReaderFuzz run. Match its Seeds line against fixtures/fuzz/README.md. Follow SECURITY.md
for failures. The Release build enforces warnings. Run the CLI smoke and bounds commands in
.github/workflows/ci.yml, using the Release executable for this OS.

For src/ changes also follow .claude/skills/verify/SKILL.md in this checkout. Exercise the observable
case and add a synthetic regression. For pages, text or repairs use the matching independent qpdf, Poppler
and veraPDF commands in CI. For packaging use the local checks in .agents/skills/release-readiness/SKILL.md.
For tooling run the relevant Python unit tests from CI. Report exact commands, counts, expected refusals,
unexpected differences and missing host checks. Leave downstream pins and historical consumers alone.
