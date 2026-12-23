namespace XRay.Pdf.Rendering.Tests;

/// <summary>
/// Tests that run on their own, one at a time, after the parallel tests: the allocation tests, which count the bytes their own
/// thread allocates through <see cref="XRay.Pdf.TestSupport.Allocations.Measure"/> and are disturbed by the collections and
/// compilation that parallel tests cause.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class HeavyTestCollection
{
    public const string Name = "Heavy";
}
