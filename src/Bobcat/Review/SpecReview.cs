using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Bobcat.Review;

/// <summary>
/// bobcat#967: a spec project's specifications as a reviewer reads them, values and all, read from its
/// built assembly with nothing run. Bobcat's generator writes it; <c>bobcat preview</c>, the
/// Specifications tab of <c>bobcat ui</c> and the Event Model canvas's slice drawer read it.
/// </summary>
public sealed class SpecReviewDocument
{
    public int Version { get; set; }
    public string Assembly { get; set; } = "";

    /// <summary>xunit, tunit, nunit or mstest: the runner that owns the suite.</summary>
    public string Framework { get; set; } = "";

    /// <summary>The spec project's directory when it was built; each spec's <see cref="SpecReviewSpec.File"/> is relative to it.</summary>
    public string? ProjectDirectory { get; set; }

    public List<SpecReviewSpec> Specs { get; set; } = new();

    /// <summary>Where the document was read from: the built assembly. Not part of the document.</summary>
    [JsonIgnore]
    public string? AssemblyPath { get; set; }

    /// <summary>When the assembly was built, as its file's last write. Not part of the document.</summary>
    [JsonIgnore]
    public DateTimeOffset? BuiltAt { get; set; }
}

/// <summary>One specification: where it is, what it is about, and its steps.</summary>
public sealed class SpecReviewSpec
{
    /// <summary>The <c>{Feature}/{Scenario}</c> identity every run, ledger and model joins on.</summary>
    public string Id { get; set; } = "";

    public string Feature { get; set; } = "";
    public string Scenario { get; set; } = "";
    public string Class { get; set; } = "";
    public string Method { get; set; } = "";

    /// <summary>The source file, relative to <see cref="SpecReviewDocument.ProjectDirectory"/>.</summary>
    public string File { get; set; } = "";

    public int Line { get; set; }

    /// <summary>A hash of the method's source; a last run's steps are current only while it matches.</summary>
    public string SourceHash { get; set; } = "";

    public string? Slice { get; set; }
    public string? Chapter { get; set; }
    public string? Domain { get; set; }
    public string? Pattern { get; set; }
    public string? Rule { get; set; }
    public bool Pending { get; set; }

    /// <summary>A theory's constant rows, <c>(amount: 100, tier: Gold)</c>; its parameters read as <c>&lt;amount&gt;</c> in the steps.</summary>
    public List<string> Examples { get; set; } = new();

    /// <summary>
    /// The name of the table each of <see cref="Examples"/> came from, in the same order, null for a row of an
    /// unnamed one (bobcat#1010). Null when no table has a name.
    /// </summary>
    public List<string?>? ExampleTables { get; set; }

    /// <summary>What the specification says about itself, from its doc comment (bobcat#1009).</summary>
    public string? Description { get; set; }

    /// <summary>What its feature says about itself, from the class's doc comment (bobcat#1009).</summary>
    public string? FeatureDescription { get; set; }

    /// <summary>The examples under the name of the table they came from, in the order they were written.</summary>
    public IReadOnlyList<(string? Table, IReadOnlyList<string> Examples)> ExamplesByTable()
    {
        var groups = new List<(string? Table, List<string> Examples)>();
        for (var i = 0; i < Examples.Count; i++)
        {
            var table = ExampleTables is { } tables && i < tables.Count ? tables[i] : null;
            if (groups.Count == 0 || groups[^1].Table != table) groups.Add((table, new List<string>()));
            groups[^1].Examples.Add(Examples[i]);
        }

        return groups.Select(x => (x.Table, (IReadOnlyList<string>)x.Examples)).ToList();
    }

    public List<SpecReviewStep> Steps { get; set; } = new();

    /// <summary>Steps with something the generator could not follow, shown as its source expression.</summary>
    [JsonIgnore]
    public int UnreadableSteps => Steps.Count(x => x.Unreadable.Count > 0);
}

/// <summary>One step as it reads.</summary>
public sealed class SpecReviewStep
{
    /// <summary>The keyword it reads with: <c>And</c> for the second Given in a row.</summary>
    public string Keyword { get; set; } = "";

    /// <summary>The block it belongs to: Given, When or Then, or empty for a step that spells no keyword.</summary>
    public string Kind { get; set; } = "";

    public string Text { get; set; } = "";

    /// <summary>
    /// How the text was made: <c>template</c> (the vocabulary's <c>[StepText]</c>), <c>step</c> (a step
    /// helper's own template), <c>inferred</c> (a vocabulary call with no declared text, read from its name),
    /// <c>marker</c> (a <c>// Given …</c> comment), <c>unreadable</c> (a call that could not be bound), or
    /// <c>recorded</c> (a last run's step).
    /// </summary>
    public string Origin { get; set; } = "";

    public int Line { get; set; }
    public int Depth { get; set; }

    /// <summary>The vocabulary method, <c>Type.Method</c>.</summary>
    public string? Grammar { get; set; }

    /// <summary>Where the values sit in <see cref="Text"/>, each <c>[start, length]</c>.</summary>
    public List<int[]> Values { get; set; } = new();

    /// <summary>Values too long for the sentence, one row each, as the run time shows them.</summary>
    public SpecReviewGrid? Grid { get; set; }

    /// <summary>A constant table the step was handed, as written.</summary>
    public string? Table { get; set; }

    /// <summary>Source expressions the generator could not follow; each is in <see cref="Text"/> as written.</summary>
    public List<string> Unreadable { get; set; } = new();

    /// <summary>
    /// The arguments the step was called with that <see cref="Text"/> never states (bobcat#987). Null when there
    /// are none, or when the build's generator is from before it.
    /// </summary>
    public List<SpecReviewArgument>? Unstated { get; set; }
}

/// <summary>An argument a step's text leaves out. No <see cref="Value"/> means the generator could not follow it.</summary>
public sealed class SpecReviewArgument
{
    public string Name { get; set; } = "";
    public string? Value { get; set; }
}

public sealed class SpecReviewGrid
{
    public List<string> Columns { get; set; } = new();
    public List<List<string>> Rows { get; set; } = new();
}

/// <summary>Reading the review model out of a built spec assembly.</summary>
public static class SpecReviews
{
    /// <summary>The <c>AssemblyMetadata</c> key the generator writes the document under.</summary>
    public const string MetadataKey = "Bobcat.SpecReview";

    /// <summary>How the review and its snapshots are written: web defaults, nulls left out.</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>The document a loaded assembly carries, or null when it carries none.</summary>
    public static SpecReviewDocument? From(Assembly assembly)
    {
        var json = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(x => x.Key == MetadataKey)?.Value;
        return json is null ? null : Parse(json);
    }

    /// <summary>
    /// The document a built assembly carries, read through System.Reflection.Metadata <b>without loading
    /// it</b>: no module initializer, no static constructor, no host. Null when it carries none, or when the
    /// file is not a .NET assembly.
    /// </summary>
    public static SpecReviewDocument? ReadFile(string assemblyPath)
    {
        if (!System.IO.File.Exists(assemblyPath)) return null;

        try
        {
            using var stream = System.IO.File.OpenRead(assemblyPath);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return null;

            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(handle);
                if (!isAssemblyMetadata(reader, attribute)) continue;

                var blob = reader.GetBlobReader(attribute.Value);
                if (blob.ReadUInt16() != 1) continue;

                var key = blob.ReadSerializedString();
                if (key != MetadataKey) continue;

                var document = Parse(blob.ReadSerializedString() ?? "");
                if (document is null) return null;

                document.AssemblyPath = Path.GetFullPath(assemblyPath);
                document.BuiltAt = System.IO.File.GetLastWriteTimeUtc(assemblyPath);
                return document;
            }
        }
        catch (BadImageFormatException)
        {
        }

        return null;
    }

    /// <summary>The document from its JSON; null when it is not one.</summary>
    public static SpecReviewDocument? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<SpecReviewDocument>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string ToJson(SpecReviewDocument document) => JsonSerializer.Serialize(document, JsonOptions);

    internal static string ToJson(SpecReviewGrid grid) => JsonSerializer.Serialize(grid, JsonOptions);

    private static bool isAssemblyMetadata(MetadataReader reader, CustomAttribute attribute)
    {
        if (attribute.Constructor.Kind != HandleKind.MemberReference) return false;

        var constructor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
        if (constructor.Parent.Kind != HandleKind.TypeReference) return false;

        var type = reader.GetTypeReference((TypeReferenceHandle)constructor.Parent);
        return reader.GetString(type.Name) == nameof(AssemblyMetadataAttribute)
               && reader.GetString(type.Namespace) == "System.Reflection";
    }
}
