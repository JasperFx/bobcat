using Bobcat.Resilience;
using Shouldly;

namespace Bobcat.Supervisor.Tests.JUnitPlatform;

public class JUnitPlatformTagsTests
{
    [Theory]
    [InlineData("retry-2", "2")]
    [InlineData("retry=3", "3")]
    [InlineData("Retry-4", "4")]
    public void a_retry_tag_is_the_retry_trait(string tag, string attempts)
        => JUnitPlatformTags.TraitsFor([tag])[ResilienceTags.Retry].ShouldBe(attempts);

    [Fact]
    public void the_other_resilience_tags_map_to_their_traits()
    {
        var traits = JUnitPlatformTags.TraitsFor(["isolated", "retry-warm", "recycle-on-retry=rabbit+kafka", "slow"]);

        traits[ResilienceTags.Isolated].ShouldBe("true");
        traits[ResilienceTags.RetryWarm].ShouldBe("true");
        ResilienceTags.ParseResources(traits[ResilienceTags.RecycleOnRetry]).ShouldBe(["rabbit", "kafka"]);
        traits[JUnitPlatformTags.TagsTrait].ShouldBe("isolated,retry-warm,recycle-on-retry=rabbit+kafka,slow");
    }

    [Fact]
    public void a_test_with_no_tags_has_no_traits()
        => JUnitPlatformTags.TraitsFor([]).ShouldBeEmpty();

    [Fact]
    public void a_tag_that_only_looks_like_a_retry_is_not_one()
        => JUnitPlatformTags.TraitsFor(["retry-soon", "retrying-2"]).ShouldNotContainKey(ResilienceTags.Retry);

    [Theory]
    [InlineData("pkg.Outer$Inner", "pkg.Outer")]
    [InlineData("pkg.Outer$Inner$Deeper", "pkg.Outer")]
    [InlineData("pkg.Plain", "pkg.Plain")]
    public void a_nested_class_partitions_with_its_outermost_class(string testClass, string partition)
        => JUnitPlatformWorkerFactory.OutermostClass(new WorkerTest("uid", "name") { TestClass = testClass }).ShouldBe(partition);

    [Fact]
    public void the_argument_file_quotes_every_line_and_escapes_backslashes()
        => JUnitPlatformWorkerClient.QuoteArgument(@"C:\jdk\lib ""x""").ShouldBe(@"""C:\\jdk\\lib \""x\""""");

    [Fact]
    public void the_factory_supplies_its_partition_key_to_a_supervisor()
    {
        IWorkerFactory factory = new JUnitPlatformWorkerFactory(new JvmTestSuite("s", "cp.txt"));
        factory.PartitionKey.ShouldNotBeNull();
        ((IWorkerFactory)new MtpWorkerFactory("host")).PartitionKey.ShouldBeNull();
    }
}
