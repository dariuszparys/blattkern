# Instructions for coding agents

Blattkern is a standalone .NET PDF library. Its [technical specification](docs/TECHNICAL-SPEC.md)
and [supported inputs](src/Blattkern/README.md) describe the PDF operations and limits.

## Working agreements

- Start with the outcome, constraints and a reproducible acceptance case. Check the revision,
  working changes and applicable nested instructions. For multi-step work use a goal or persistent
  task when available, with explicit pass and stop conditions. Delegate independent investigation,
  test analysis and review. Use separate worktrees for parallel edits. The lead integrates and reruns
  the checks. Resolve ordinary failures locally. Escalate missing access, conflicting requirements,
  consequential design or scope changes and irreversible actions.
- Follow [the PDF contract](src/Blattkern/README.md#compatibility-across-releases). Keep callers'
  data intact and failures explicit. Add a synthetic regression for an observable bug. Measure time
  and allocations before optimizing and preserve reference results.
- Use this root's [verify](.agents/skills/verify/SKILL.md), [benchmark](.agents/skills/benchmark/SKILL.md),
  [review](.agents/skills/review/SKILL.md) and [release-readiness](.agents/skills/release-readiness/SKILL.md)
  instructions. Open the file directly if the session resolves a different skill with the same name.
  Report the tested SHA, local edits, commands, results and any missing evidence.
  The skills live in `.agents/skills/`. `.claude/skills/` holds one symbolic link per skill, so that Claude Code finds
  them too. When you add a skill, add its link.

## Release independence

- Finish Blattkern work against its own PDF contract. A new version alone is no reason to
  propose a Raitung update, run downstream tests, change another repository or coordinate releases.
- Mention downstream work only for a concrete impact on a supported workflow, a security fix,
  a capability a consumer needs or an explicit request. Explain the affected case. The consumer
  decides whether and when to adopt a release.
- Reproduce PDF failures with a small synthetic document and a Blattkern operation. Keep invoice
  selection, Factur-X metadata policy, business rules and layout in the application. When the PDF
  operation returns the expected evidence, leave the invoice decision to the caller.
- The [Raitung handoff](docs/PAGE-WRITING.md#verify-the-released-raitung-handoff) checks whether
  an older consumer can read a new file. Keep its historical pins for comparison. It does not
  test replacing the engine inside Raitung.
- For an authorized joint task read both roots' AGENTS.md files. Each governs its own tree.
  Verify Blattkern first. Raitung owns the optional package comparison under
  `.agents/skills/verify-integration/` in its checkout. Keep review, merge and release decisions separate.

## Project README

- Keep the [root README](README.md) focused on what Blattkern does, how to install it
  and how to use it. Keep examples runnable and update them when usage changes.
- A release alone does not call for a README edit. Link to [GitHub Releases](https://github.com/dariuszparys/blattkern/releases)
  for version history. Do not add release announcements, changelog entries or per-version summaries.
- Keep instructions for maintainers in the [development guide](docs/DEVELOPMENT.md).

## Roadmap

- Use [ROADMAP.md](ROADMAP.md) to describe what people should be able to do with Blattkern
  and why it matters. Use examples that make sense without any particular consumer.
- Revisit it when priorities change, a major goal is reached or a standards change affects
  the direction of the library. Routine issue changes, pull request merges and releases
  do not call for a roadmap edit.
- Keep tasks in GitHub issues, release scope in milestones and shipped changes in release
  notes. Link to the milestones and releases pages. Leave individual issue links, version
  plans and release summaries out of the roadmap.
- Keep the current PDF contract and limits in the technical specification and package
  README. A roadmap goal describes an intention and does not establish support.

## Verification

Keep the library dependency-free, deterministic and compatible with Native AOT. Use synthetic
or redistributable fixtures. Follow [SECURITY.md](SECURITY.md) for private reports.

Before you commit a change to `src/`, follow the verify skill in
[.agents/skills/verify/SKILL.md](.agents/skills/verify/SKILL.md). Read that file directly if the
skill named `verify` in your session belongs to another repository.

Build with `dotnet build Blattkern.slnx -c Release`. Run the relevant reader, writer and corpus
checks from [package verification](.github/workflows/ci.yml). Keep the independent PDF/A,
rendering, resource limit and packed consumer checks in the release workflow.

## Pull requests

- Before you open a pull request that changes code in `src/`, `tests/`, `benchmarks/`, `examples/` or
  `.github/workflows/`, review it: commit the change, run `git fetch origin main`, then
  `/code-review medium --include-nits origin/main...HEAD` in this repository. Without the flag, broken
  rules from this file can be left out. If you don't have that command, follow the
  [review skill](.agents/skills/review/SKILL.md) on the same diff.
- Skip the review if the pull request only changes documentation, the roadmap, agent instructions,
  images, version numbers, release notes or the compatibility baseline.
- Fix each confirmed finding and rerun the checks it affects. Review again after later commits that
  change behavior. In the description, say what the review found, what you fixed and why you left
  anything open. If a required review didn't run, say so. Approving and merging stay with the maintainer.
- Keep a vulnerability in a published version out of pull requests, commit messages and issues. Tell
  the maintainer privately and follow [SECURITY.md](SECURITY.md).
