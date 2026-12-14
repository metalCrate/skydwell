// The allocation gates read per-thread and per-process GC counters around warmed ticks. Running other test
// collections at the same time makes those counters move for reasons that are not the code under test.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
