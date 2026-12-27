using Bobcat.Engine;
using Bobcat.Runtime;

namespace Bobcat;

/// <summary>Snapshot checks (bobcat#580): a snapshot library's verdict as one cell on the step.</summary>
public static partial class SpecAssert
{
    /// <summary>The cell a snapshot check records, unless the call names it.</summary>
    public const string SnapshotCell = "snapshot";

    /// <summary>
    /// Run a snapshot library's check, such as <c>Verify(invoice)</c>, and record its verdict as one cell on the
    /// step in progress. A mismatch is a wrong like any other: the step fails, and the specification carries on.
    /// Returns whether the snapshot matched.
    /// </summary>
    /// <remarks>
    /// <para>
    /// With Verify (VerifyTests), a mismatch says which approved file it differs from, logs only the lines that
    /// differ under the step, and attaches the received and approved files. Bobcat has no dependency on
    /// Verify: it knows the failure by its name and reads its message, so the version, and its licence, are the
    /// project's own choice. Another library's failure is recorded with its own message, as long as Bobcat takes
    /// it for an assertion (<see cref="SpecFailureRenderers"/>).
    /// </para>
    /// <para>
    /// A snapshot nobody has approved yet is a wrong too, so a first run never passes. Anything else the check
    /// throws is rethrown: it is a broken test, not a snapshot that differs.
    /// </para>
    /// <para>
    /// Outside a scenario there is no step to record on, so the library's own exception is left to fail the test.
    /// </para>
    /// <code>
    /// [Then("the invoice reads as approved")]
    /// public Task TheInvoiceReadsAsApproved() =&gt; SpecAssert.VerifiedAsync(() =&gt; Verify(_invoice));
    /// </code>
    /// </remarks>
    /// <param name="verify">The call to the snapshot library.</param>
    /// <param name="name">The cell's name. Name each one when a step checks more than one snapshot.</param>
    public static async Task<bool> VerifiedAsync(Func<Task> verify, string name = SnapshotCell)
    {
        ArgumentNullException.ThrowIfNull(verify);

        try
        {
            await verify();
        }
        catch (Exception e) when (ScenarioRecorder.Current is not null && ProjectedFailure.IsAssertion(e))
        {
            var failure = SnapshotFailure.Read(e.Message);
            foreach (var file in failure.Files) SpecAttachment.AddFile(file);
            foreach (var line in failure.Details) SpecLog.Write(line);

            return record(new CellResult(name, ResultStatus.failed) { Note = failure.Summary });
        }

        return record(new CellResult(name, ResultStatus.success, "matches what was approved"));
    }
}
