using Xunit;

namespace Bobcat.Xunit.Samples.Specs;

// #region spec-group
/// <summary>What the shared specifications run against: one store, configured one way.</summary>
public sealed record StoreSetup(string Name, bool SupportsTags = true);

[BobcatFeature("Optimistic concurrency")]
public abstract class OptimisticConcurrencySpecs(StoreSetup store)
{
    [BobcatSpec]
    public void a_stale_write_is_refused()
    {
        new StoreSteps(store).AStream(store.Name);
        new StoreSteps(store).SecondWriterIsRefused();
    }

    [BobcatSpec]
    public void a_tag_conflict_is_refused()
    {
        Assert.SkipUnless(store.SupportsTags, $"{store.Name} doesn't support tags");

        new StoreSteps(store).AStream(store.Name);
        new StoreSteps(store).SecondWriterIsRefused();
    }
}
// #endregion spec-group

// #region spec-group-included
public class Marten
{
    [BobcatFeature("Marten, live projections")]
    public class Live() : OptimisticConcurrencySpecs(new StoreSetup("marten live"));

    [BobcatFeature("Marten, inline projections")]
    public class Inline() : OptimisticConcurrencySpecs(new StoreSetup("marten inline"));
}

public class Polecat
{
    [BobcatFeature("Polecat, live projections")]
    public class Live() : OptimisticConcurrencySpecs(new StoreSetup("polecat live", SupportsTags: false));
}
// #endregion spec-group-included

/// <summary>Stand-in steps: the sample is about how the group is included, not about a store.</summary>
public class StoreSteps(StoreSetup store)
{
    [Given("a stream in {name}")]
    internal void AStream(string name) => SpecAssert.Check("store", store.Name, name);

    [Then("the second writer is refused")]
    internal void SecondWriterIsRefused() { }
}
