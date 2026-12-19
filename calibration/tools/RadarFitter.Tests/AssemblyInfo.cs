using Xunit;

// The scenarios are CPU-heavy deterministic simulations that also inspect a shared checkout.
// Running test classes sequentially keeps runs predictable and avoids temp-directory contention.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
