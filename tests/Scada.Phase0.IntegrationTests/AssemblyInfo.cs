using Xunit;

// Two-process tests bind real loopback ports and rely on timing; never let test classes race each other.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
