# Snapshot checks

A snapshot check compares a whole output with a file somebody approved: an invoice, an email, a JSON response.
Bobcat has no snapshot library of its own. `SpecAssert.VerifiedAsync` runs the one you use and records its verdict
as a check on the step. It is written for [Verify](https://github.com/VerifyTests/Verify):

```csharp
[Then("the invoice reads as approved")]
public Task TheInvoiceReadsAsApproved()
    => SpecAssert.VerifiedAsync(() => Verify(_invoice));
```

A mismatch is a failed check like any other. The specification carries on, so the steps after it still run:

```text
✗ Then  the invoice reads as approved
    ✗ snapshot: 1 line differs from InvoiceSpecs.the_invoice_reads_as_approved.verified.txt
  📎 InvoiceSpecs.the_invoice_reads_as_approved.received.txt (text/plain, 33 B)
  📎 InvoiceSpecs.the_invoice_reads_as_approved.verified.txt (text/plain, 30 B)
  Logs:
    3 -   Total: 25
    3 +   Total: 30
✓ And   the customer is told
```

`-` is the approved line and `+` is the one received. Both files are [attached](marker-steps.md#attachments), and the
difference is in the JSON results too. A picture or other binary file is attached without a list of lines.

**A snapshot nobody has approved yet fails**, so a first run never passes unnoticed. The check says which file to
rename once you have read it.

Give each check a name when one step makes more than one: `SpecAssert.VerifiedAsync(() => Verify(html), "email")`.

Calling `Verify(...)` without `SpecAssert.VerifiedAsync` works too, but a mismatch then ends the specification
there, and shows both files in full instead of the lines that differ.

## Setting up Verify

Add Verify's package for your runner (`Verify.XunitV3`, `Verify.TUnit`, `Verify.NUnit` or `Verify.MSTest`) and follow
its own setup. Bobcat does not reference it, so the version is your choice.

::: warning Verify has a maintenance fee
Releases after 1 September 2026 are covered by a
[maintenance fee](https://github.com/VerifyTests/Verify/blob/main/docs/maintenance-fee.md) for organizations that
earn revenue. From version 33, a project that hasn't declared a sponsorship or an exemption **does not build** (`SC021`).
Read the terms before you add it.
:::

Bobcat recognises Verify's failure by name and reads its message to find the files. If a later version words the
message differently, the check still fails, and shows Verify's own message.

## When not to use one

A snapshot asserts everything in the output, including what the specification isn't about, so it fails for changes
nobody would call wrong. When only a few values matter, name those with a [partial object](expected-objects.md).
A snapshot is for output that a person reads as a whole.

**Accepting a snapshot is a decision.** Renaming the received file turns red into green, whatever changed. Say what
changed and why it is right, in the commit or the pull request, and never accept several at once without reading
them. That goes for coding agents above all: an agent should show the difference and let a person accept it, unless
the change is exactly what it was asked to make.
