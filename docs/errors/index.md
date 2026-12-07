# Error Reference

These pages explain the exceptions Bobcat throws, and what to do about each one.

Each exception links to its page through `Exception.HelpLink`. Where the message is Bobcat's own account of a problem, its last line links to the page too, so the link survives into a log line or a test failure:

```text
See https://bobcat.jasperfx.net/errors/<name>
```

The exceptions that carry a specification's own failure text set `HelpLink` and leave the message alone. That text is what a failed step or a failed test shows, once per failure, so a link on the end of every red specification would be noise. Those are marked "HelpLink only" below.

## Writing and running specifications

| Exception | Package | Link |
|---|---|---|
| [SpecAssertionException](./spec-assertion-exception) | `Bobcat` | HelpLink only |
| [SpecCriticalException](./spec-critical-exception) | `Bobcat` | HelpLink only |
| [SpecCatastrophicException](./spec-catastrophic-exception) | `Bobcat` | HelpLink only |
| [SpecEnvironmentLostException](./spec-environment-lost-exception) | `Bobcat` | HelpLink and message |
| [BadCellException](./bad-cell-exception) | `Bobcat` | HelpLink only |
| [PendingSpecificationException](./pending-specification-exception) | `Bobcat` | HelpLink and message |
| [BobcatConfigurationException](./bobcat-configuration-exception) | `Bobcat` | HelpLink and message |
| [PreflightException](./preflight-exception) | `Bobcat` | HelpLink and message |

## The supervisor

| Exception | Package | Link |
|---|---|---|
| [WorkerFailureException](./worker-failure-exception) | `Bobcat.Supervisor` | HelpLink only |
| [WorkerProtocolException](./worker-protocol-exception) | `Bobcat.Supervisor` | HelpLink and message |

## Importing an Event Model

| Exception | Package | Link |
|---|---|---|
| [EmlangFormatException](./emlang-format-exception) | `Bobcat.EventModel` | HelpLink and message |

`ProjectionCatchUpTimeoutException` belongs to the Critter Stack vocabulary in `WolverineFx.Bobcat`, so its page is in the [Wolverine error reference](https://wolverinefx.io/errors/projection-catch-up-timeout-exception).

For the `BOBCATnnn` build diagnostics, see [Diagnostics](/diagnostics).

## For library authors

`Bobcat.Runtime.BobcatErrorReference` builds these links. It writes the same line as JasperFx's `ExceptionHelpLink`, because core Bobcat takes no JasperFx dependency. Set `HelpLink` in the exception's constructor, and override `Message` to append the link:

```cs
public class BobcatConfigurationException : Exception
{
    public BobcatConfigurationException(string message) : base(message)
    {
        HelpLink = BobcatErrorReference.For("bobcat-configuration-exception");
    }

    public override string Message => BobcatErrorReference.AppendTo(base.Message, HelpLink);
}
```

`AppendTo()` adds `See <url>` as the last line, and never adds it twice.
