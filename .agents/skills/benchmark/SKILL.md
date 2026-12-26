---
name: benchmark
description: Measure Blattkern PDF writer or attachment throughput, bytes and allocations against a specified committed baseline.
---

Use separate clean checkouts of the baseline and candidate. Verify correctness first. Record SHAs,
SDK/runtime, CPU, OS, GC, flags, corpus digest and load. Run one at a time on the same quiet
host, at least twice per checkout, and alternate the order: baseline, candidate, candidate, baseline.
A slow drift of the host then affects both.

For the current page writer follow benchmarks/PAGE-WRITING.md to set MUSTANG_JAR to the verified
2.26.0 JAR and prepare Docker. Run in each checkout with a new output directory.

```sh
python3 -m unittest discover -s benchmarks/page-writer
python3 benchmarks/page-writer/run.py artifacts/benchmarks/pages --samples 31 --subset --compression
python3 benchmarks/page-writer/analyze.py artifacts/benchmarks/pages --samples 31
```

The runner exports HEAD. Omitting both flags measures the historical package. A single flag mixes
revisions for a control. Keep the fixed invoice consumer. For attachment work follow
benchmarks/RELEASE-DECISION.md and run `bash benchmarks/run-corpus.sh "$RAITUNG_ROOT"` with the
documented historical commit available. Inspect the summary even on exit zero. Compare raw samples,
medians, allocations, output size and independent verdicts. Reject comparisons with changed inputs,
broken reference behavior or mismatched hosts. The difference between two runs of the same
checkout is the noise. Report a smaller difference as inconclusive.
