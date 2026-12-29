using Microsoft.CodeAnalysis;
using Shouldly;

namespace Bobcat.Generators.Tests;

/// <summary>
/// bobcat#1030: a step argument the specification builds from its own members (a field, a property, a constant, a
/// static) reads with their values in the review, whether the object stays in the sentence or moves to a grid.
/// </summary>
public class MemberArgumentRenderingTests
{
    private const string Vocabulary =
        """
        using System.Threading.Tasks;
        using Bobcat;

        namespace Sensors.Vocabulary
        {
            public abstract class SensorSpec
            {
                [StepText("{message} has already been received")]
                public Task GivenReceived(object message) => Task.CompletedTask;
            }
        }
        """;

    private const string Specs =
        """
        using System;
        using System.Threading.Tasks;
        using Bobcat;
        using Sensors;
        using Sensors.Vocabulary;

        namespace Bobcat.Xunit
        {
            public class BobcatSpecAttribute : global::Xunit.FactAttribute { }
        }

        namespace Sensors
        {
            public record PollSensor(Guid SensorId, int Minutes);
            public record PollSensorEvery(Guid SensorId, int Minutes, bool SkipMissed = false, int Times = 0,
                int JitterSeconds = 0, int DeliverWithinMinutes = 0, DateTimeOffset? Until = null);
        }

        namespace Sensors.Specs
        {
            using Bobcat.Xunit;

            [BobcatFeature("Members")]
            public class member_specs : SensorSpec
            {
                private const int FiveMinutes = 5;
                private static readonly int TenMinutes = 10;
                private readonly Guid theSensor = Guid.NewGuid();
                private Guid TheOtherSensor { get; } = Guid.NewGuid();
                private int Interval { get; } = 15;
                private readonly int _threshold = 20;

                [BobcatSpec]
                public async Task short_objects()
                {
                    await GivenReceived(new PollSensor(theSensor, FiveMinutes));
                    await GivenReceived(new PollSensor(TheOtherSensor, TenMinutes));
                    await GivenReceived(new PollSensor(theSensor, Interval));
                    await GivenReceived(new PollSensor(theSensor, _threshold));
                }

                [BobcatSpec]
                public async Task long_objects()
                {
                    await GivenReceived(new PollSensorEvery(theSensor, FiveMinutes));
                    await GivenReceived(new PollSensorEvery(TheOtherSensor, Interval, SkipMissed: true, Times: TenMinutes));
                }
            }
        }
        """;

    private static readonly Lazy<MetadataReference> vocabulary = new(() =>
        MetadataReference.CreateFromImage(GeneratorHarness.CompileLibrary("Sensors.Vocabulary", Vocabulary)));

    private static string prose(string id)
    {
        var outcome = GeneratorHarness.Run(Specs, null, [vocabulary.Value]);
        outcome.CompilationErrors.ShouldBeEmpty();

        var review = SpecReviewTests.Read(outcome.GeneratedSource("BobcatSpecReview"));
        return SpecReviewTests.Prose(review.GetProperty("specs").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id));
    }

    [Fact]
    public void members_of_the_specification_read_as_their_values_in_the_sentence()
    {
        prose("Members/short objects").ShouldBe(
            """
            Members/short objects
              Given (Given) PollSensor(SensorId: #theSensor, Minutes: 5) has already been received
              And (Given) PollSensor(SensorId: #TheOtherSensor, Minutes: 10) has already been received
              And (Given) PollSensor(SensorId: #theSensor, Minutes: 15) has already been received
              And (Given) PollSensor(SensorId: #theSensor, Minutes: 20) has already been received
            """);
    }

    /// <summary>
    /// An object longer than the inline limit moves to a grid under its step (bobcat#979): its type stays in the
    /// sentence and every member's value, a member of the specification's included, is in the grid's values cell.
    /// </summary>
    [Fact]
    public void members_of_the_specification_read_as_their_values_in_a_grid()
    {
        prose("Members/long objects").ShouldBe(
            """
            Members/long objects
              Given (Given) PollSensorEvery has already been received
                | message | values |
                | PollSensorEvery | SensorId: #theSensor, Minutes: 5, SkipMissed: false, Times: 0, JitterSeconds: 0, DeliverWithinMinutes: 0, Until: null |
              And (Given) PollSensorEvery has already been received
                | message | values |
                | PollSensorEvery | SensorId: #TheOtherSensor, Minutes: 15, SkipMissed: true, Times: 10, JitterSeconds: 0, DeliverWithinMinutes: 0, Until: null |
            """);
    }
}
