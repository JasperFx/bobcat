# PendingSpecificationException

`Bobcat.Engine.PendingSpecificationException` in the `Bobcat` package.

A specification marked `Pending = true` ran under `BOBCAT_LIFECYCLE=strict`. Strict means nothing unfinished, so a pending specification fails without running instead of being skipped:

```text
pending specification in strict mode: Booking/cancels a confirmed booking
See https://bobcat.jasperfx.net/errors/pending-specification-exception
```

`Identity` holds the specification's `{Feature}/{Scenario}` identity. The body never ran, so there's nothing else to report.

`Pending = true` is a property of `[BobcatSpec]` and `[BobcatTheory]`, so this is xUnit only. On TUnit, NUnit and MSTest a stub uses the runner's own skip.

## What to do

- **Finish the specification**, then delete `Pending = true`. If it runs against behaviour that isn't finished yet, make it `Lifecycle = Lifecycle.Acceptance` instead: it runs every time and its failures don't turn the build red, except under strict.
- **Or don't run strict here.** Strict is for a branch that claims to be done. Unset `BOBCAT_LIFECYCLE` (or don't set it to `strict`) for work in progress.

## Related

- [Stub-first: `Pending = true`](/marker-steps#stub-first-pending-true-issue-404)
- [Not yet passing: `Lifecycle = Lifecycle.Acceptance`](/marker-steps#acceptance)

<AiSkillCallout covers="Bobcat.Engine.PendingSpecificationException" />
