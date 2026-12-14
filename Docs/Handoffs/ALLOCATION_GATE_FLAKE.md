# Intermittent allocation gate failures

Zero-allocation tests failed at random, a different test each time. `SimTests/Parallelization.cs` now turns off parallel test execution. No assertion or product code changed.

## Evidence

Windows x64, .NET 8.0.25, 2026-12-14, local invariant build.

| Runs | Failed |
| --- | --- |
| `1dc0d68`, parallel | 2 of 40 |
| `1a99f95`, parallel | 1 of 40 |
| Instrumented copy of `06322ad`, parallel | 12 of 100 |
| This change, serial | 0 of 200 |

In the instrumented runs, the byte failures measured at most 8,168 bytes, close to one 8 KB allocation buffer, with no methods compiled on the measuring thread; some coincided with a generation 0 collection. Two more failures were the generation 0 count in `ScaffoldTests`, which is process-wide. A real allocation by the measured code would not depend on other tests running.

The exact runtime behaviour behind the byte counts is inferred: a small program with a second thread forcing collections or allocating did not reproduce it. The evidence for the fix is the failure rate.

Release build, serial: 0 failures in 50 runs. Format clean. The suite takes about two seconds.

## Independent review

[Review #193](review-193-d0e73bd70de94f938ec44bf43bfa6e70.md) approved `b839c39` with no open findings. Its own parallel control failed 1 of 70 runs, a lower rate than the 12 of 100 above; its 30 serial runs had no failures.
