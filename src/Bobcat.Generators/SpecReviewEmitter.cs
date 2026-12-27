using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace Bobcat.Generators;

/// <summary>
/// bobcat#967: every projected specification's review model (<see cref="ReviewSteps"/>), written into the
/// assembly as <c>[assembly: AssemblyMetadata("Bobcat.SpecReview", json)]</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>An attribute, so nothing has to run to read it.</b> <c>bobcat preview</c> and <c>bobcat ui</c> read
/// it through System.Reflection.Metadata without loading the assembly, so a host whose start-up needs a
/// database previews all the same. A host that is running reads the same attribute by reflection.
/// </para>
/// <para>
/// <b>The file is relative to the project</b> (<c>MSBuildProjectDirectory</c>, made visible to the
/// generator by the package's props), so a link can be made wherever the checkout is.
/// </para>
/// </remarks>
internal static class SpecReviewEmitter
{
    public const string MetadataKey = "Bobcat.SpecReview";
    public const int Version = 1;

    public static bool HasAnything(IEnumerable<MarkerCommentSpecs.MarkedSpec> specs)
        => specs.Any(spec => spec.Scenarios.Any(scenario => included(spec, scenario)));

    private static bool included(MarkerCommentSpecs.MarkedSpec spec, MarkerCommentSpecs.MarkedScenario scenario)
        => scenario.Review is not null && !spec.IsAbstract && (scenario.OpensRecording || scenario.DeclaredAsSpec);

    public static string Json(
        IEnumerable<MarkerCommentSpecs.MarkedSpec> specs,
        string assembly,
        string framework,
        string? projectDirectory,
        IReadOnlyDictionary<string, (string Slice, string? Chapter, string? Domain, string? Pattern)> coordinates)
    {
        var sb = new StringBuilder();
        sb.Append("{\"version\":").Append(Version)
            .Append(",\"assembly\":").Append(json(assembly))
            .Append(",\"framework\":").Append(json(framework))
            .Append(",\"projectDirectory\":").Append(jsonOrNull(projectDirectory))
            .Append(",\"specs\":[");

        var first = true;
        foreach (var spec in specs.OrderBy(x => x.FeatureTitle, StringComparer.Ordinal))
        {
            foreach (var scenario in spec.Scenarios)
            {
                if (!included(spec, scenario)) continue;
                var review = scenario.Review!;
                var identity = MarkerCommentSpecs.IdentityOf(spec, scenario);
                coordinates.TryGetValue(identity, out var at);

                if (!first) sb.Append(',');
                first = false;

                sb.Append("{\"id\":").Append(json(identity))
                    .Append(",\"feature\":").Append(json(spec.FeatureTitle))
                    .Append(",\"scenario\":").Append(json(scenario.Title))
                    .Append(",\"class\":").Append(json(spec.TestClass))
                    .Append(",\"method\":").Append(json(scenario.TestMethod))
                    .Append(",\"file\":").Append(json(relative(review.FilePath, projectDirectory)))
                    .Append(",\"line\":").Append(review.Line.ToString(CultureInfo.InvariantCulture))
                    .Append(",\"sourceHash\":").Append(json(review.SourceHash))
                    .Append(",\"slice\":").Append(jsonOrNull(at.Slice))
                    .Append(",\"chapter\":").Append(jsonOrNull(at.Chapter))
                    .Append(",\"domain\":").Append(jsonOrNull(at.Domain))
                    .Append(",\"pattern\":").Append(jsonOrNull(at.Pattern))
                    .Append(",\"rule\":").Append(jsonOrNull(MarkerCommentSpecs.ClaimedRuleOf(spec, scenario)))
                    .Append(",\"pending\":").Append(scenario.Pending ? "true" : "false")
                    .Append(",\"examples\":[").Append(string.Join(",", scenario.Rows.Select(r => json(r.Part)))).Append(']');

                if (scenario.Rows.Any(r => r.Table is not null))
                    sb.Append(",\"exampleTables\":[").Append(string.Join(",", scenario.Rows.Select(r => jsonOrNull(r.Table)))).Append(']');
                if (scenario.Description is not null) sb.Append(",\"description\":").Append(json(scenario.Description));
                if (spec.Description is not null) sb.Append(",\"featureDescription\":").Append(json(spec.Description));

                sb.Append(",\"steps\":[");

                for (var i = 0; i < review.Steps.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    step(sb, review.Steps[i]);
                }

                sb.Append("]}");
            }
        }

        sb.Append("]}");
        return sb.ToString();
    }

    private static void step(StringBuilder sb, ReviewSteps.Step step)
    {
        sb.Append("{\"keyword\":").Append(json(step.Keyword))
            .Append(",\"kind\":").Append(json(step.Kind))
            .Append(",\"text\":").Append(json(step.Text))
            .Append(",\"origin\":").Append(json(step.Origin))
            .Append(",\"line\":").Append(step.Line.ToString(CultureInfo.InvariantCulture));

        if (step.Depth > 0) sb.Append(",\"depth\":").Append(step.Depth.ToString(CultureInfo.InvariantCulture));
        if (step.Grammar is not null) sb.Append(",\"grammar\":").Append(json(step.Grammar));
        if (step.Values.Count > 0)
            sb.Append(",\"values\":[").Append(string.Join(",", step.Values.Select(v => "[" + v.Start.ToString(CultureInfo.InvariantCulture) + "," + v.Length.ToString(CultureInfo.InvariantCulture) + "]"))).Append(']');

        if (step.GridColumns is not null && step.GridRows is not null)
        {
            sb.Append(",\"grid\":{\"columns\":[").Append(string.Join(",", step.GridColumns.Select(json))).Append("],\"rows\":[")
                .Append(string.Join(",", step.GridRows.Select(r => "[" + string.Join(",", r.Select(json)) + "]")))
                .Append("]}");
        }

        if (step.Table is not null) sb.Append(",\"table\":").Append(json(step.Table));
        if (step.Unreadable.Count > 0) sb.Append(",\"unreadable\":[").Append(string.Join(",", step.Unreadable.Select(json))).Append(']');
        if (step.Unstated.Count > 0)
            sb.Append(",\"unstated\":[").Append(string.Join(",", step.Unstated.Select(a => "{\"name\":" + json(a.Name) + (a.Value is null ? "" : ",\"value\":" + json(a.Value)) + "}"))).Append(']');
        sb.Append('}');
    }

    private static string relative(string path, string? projectDirectory)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(projectDirectory)) return path;

        var root = projectDirectory!.Replace('\\', '/').TrimEnd('/') + "/";
        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? normalized.Substring(root.Length) : normalized;
    }

    /// <summary>The generated source: one assembly attribute holding the model.</summary>
    public static string Emit(string document)
    {
        var sb = new StringBuilder();
        sb.AppendLine("// <auto-generated/> bobcat#967: every specification as a reviewer reads it, for `bobcat preview` and `bobcat ui`");
        sb.Append("[assembly: global::System.Reflection.AssemblyMetadataAttribute(\"").Append(MetadataKey).Append("\", @\"")
            .Append(document.Replace("\"", "\"\""))
            .AppendLine("\")]");
        return sb.ToString();
    }

    private static string jsonOrNull(string? value) => value is null ? "null" : json(value);

    internal static string json(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ' || c == (char)0x85 || c == (char)0x2028 || c == (char)0x2029)
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else sb.Append(c);
                    break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }
}
