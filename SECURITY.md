# Security policy

Blattkern parses PDF files that often come from outside your organization. Treat a flaw that lets such a file cause harm as a security issue, for example:

- memory or CPU use beyond the documented limits, or a hang, caused by a small input;
- reading or writing files or URLs other than the ones the caller passed in;
- an update that changes the original bytes of the input, or that modifies a signed or encrypted PDF the writer should refuse.

A PDF that Blattkern rejects although it is valid, or reads differently from other PDF tools, is a bug, not a vulnerability; report it as an issue. A bounded, repeatable fuzz run checks the reader on every build. It covers the operations listed in its description and cannot show that no such flaw exists. [Fuzz scope and results](fixtures/fuzz/README.md)

## Supported versions

Only the latest published version receives fixes.

## Report a vulnerability

Report vulnerabilities privately through GitHub: [report a vulnerability for Blattkern](https://github.com/dariuszparys/blattkern/security/advisories/new). Don't open a public issue for a vulnerability.

Include:

- the package and version;
- a minimal PDF that shows the problem, with all personal and business data replaced;
- what you expected and what happened.

If you find the problem with the fuzz run, include the run seed and case index, and keep the saved input out of public issues and pull requests.

You get a reply in the advisory. When a fix is published, the advisory is made public and credits you unless you ask otherwise.
