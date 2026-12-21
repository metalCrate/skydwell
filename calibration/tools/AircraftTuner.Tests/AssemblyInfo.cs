using Xunit;

// Full-flight tests share CPU and filesystem evidence; keep them sequential for stable timings and temp output.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
