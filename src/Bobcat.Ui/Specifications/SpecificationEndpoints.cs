using Microsoft.AspNetCore.Http;
using Wolverine.Http;

namespace Bobcat.Ui.Specifications;

/// <summary>
/// Where the Specifications tab's documents come from (bobcat#967): the review the Bobcat generator writes
/// into each spec assembly, read with nothing run, and each spec's last recorded steps.
/// </summary>
/// <remarks>
/// <para>
/// <b>A seam, and the payload is JSON.</b> Bobcat.Ui references no Bobcat library (its package dependencies are
/// pinned), so it never reads an assembly itself. The <c>bobcat ui</c> tool supplies an implementation that
/// reads the spec projects it was pointed at; a host composing the console without one serves an empty list.
/// </para>
/// <para>
/// The document is <c>{"suites":[{"review":{…},"assemblyPath":"…","builtAt":"…","snapshots":{"id":{…}}}],"searched":["…"]}</c>:
/// each review exactly as <c>bobcat preview --json</c> prints it, and the places that were looked in, so an empty
/// tab can say where it looked.
/// </para>
/// </remarks>
public interface ISpecificationSource
{
    Task<string> ReadAsync(CancellationToken cancellation);
}

/// <summary>A console composed without a spec project to read.</summary>
public sealed class NoSpecificationSource : ISpecificationSource
{
    public const string Empty = "{\"suites\":[],\"searched\":[]}";

    public Task<string> ReadAsync(CancellationToken cancellation) => Task.FromResult(Empty);
}

public static class SpecificationEndpoints
{
    /// <summary>Every specification the console can see, read from the build, for the Specifications tab and the slice drawer.</summary>
    [WolverineGet("/api/specifications")]
    public static async Task<IResult> Get(ISpecificationSource source, CancellationToken cancellation)
        => Results.Content(await source.ReadAsync(cancellation), "application/json");
}
