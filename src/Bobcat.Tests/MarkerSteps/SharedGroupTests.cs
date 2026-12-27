using System.Text.Json;
using Bobcat.Engine;
using Bobcat.Rendering;
using Shouldly;

namespace Bobcat.Tests.MarkerSteps;

/// <summary>
/// bobcat#988: a specification inherited from a shared base says which group it came from, while its
/// feature stays the subclass's.
/// </summary>
public class SharedGroupTests
{
    [BobcatFeature("Reads/writes")]
    public abstract class SharedSpecs
    {
        public void it_works() { }
    }

    [BobcatFeature("Marten, inline")]
    public class Inline : SharedSpecs
    {
        public void its_own() { }
    }

    private static SpecRender render(string method, IReadOnlyList<object?>? row = null, string? label = null)
    {
        using var recording = MarkerStepRun.BeginScenario(typeof(Inline).GetMethod(method)!, "xunit", row, label);
        return SpecRender.FromRecording(recording);
    }

    [Fact]
    public void an_inherited_specification_carries_the_group_and_keeps_its_own_feature()
    {
        // The group's own title has a slash, which is also what separates an identity's two halves
        var spec = render(nameof(SharedSpecs.it_works));

        spec.FeatureTitle.ShouldBe("Marten, inline");
        spec.SharedGroup.ShouldBe("Reads/writes");
    }

    [Fact]
    public void a_data_row_names_the_group_without_its_row()
        => render(nameof(SharedSpecs.it_works), label: "gold").SharedGroup.ShouldBe("Reads/writes");

    [Fact]
    public void a_specification_the_class_declares_has_no_group()
    {
        var spec = render(nameof(Inline.its_own));

        spec.SharedGroup.ShouldBeNull();
        PlainSpecText.ScenarioLines(spec).ShouldNotContain(x => x.Contains("Shared group"));
        JsonDocument.Parse(JsonRenderer.RenderScenario(spec)).RootElement.TryGetProperty("sharedGroup", out _)
            .ShouldBeFalse();
    }

    [Fact]
    public void every_output_names_it()
    {
        var spec = render(nameof(SharedSpecs.it_works));

        PlainSpecText.ScenarioLines(spec).ShouldContain("    Shared group: Reads/writes");
        MarkdownSpecText.Render(spec).ShouldContain("**Shared group:** Reads/writes");
        JsonDocument.Parse(JsonRenderer.RenderScenario(spec)).RootElement.GetProperty("sharedGroup").GetString()
            .ShouldBe("Reads/writes");
    }
}
