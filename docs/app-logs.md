# Your Application's Logs <Badge type="tip" text="1.6.0" />

When an integration specification fails, the reason is often in the application's log and not in the
assertion: the endpoint returned a 500, and the exception went to a console nobody kept. Bobcat can put the
application's own `ILogger` output on the specification that caused it, and show it when that
specification fails:

```
✗ When  the order is placed (91ms)
  Logs:
    warn Shop.Orders: stock is low
    fail Shop.Orders: could not place order 42
    System.InvalidOperationException: no stock
       at Shop.Orders.Place(...)
```

## Turn it on in the test harness {#setup}

One call on the host's services. It belongs in your test project, wherever it bootstraps the host, and your
application's own code never mentions Bobcat.

**Alba:**

```csharp
using Bobcat.Runtime;

var host = await AlbaHost.For<Program>(web =>
    web.ConfigureServices(services => services.CaptureLogs()));
```

**`WebApplicationFactory`:**

```csharp
public class AppFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
        => builder.ConfigureTestServices(services => services.CaptureLogs());
}
```

**A plain `IHost`**, such as a Wolverine worker with no web server:

```csharp
builder.ConfigureServices(services => services.CaptureLogs());
```

If every spec class shares one host, build it in a fixture (an xUnit assembly or collection fixture, or your
framework's equivalent), so the call is made before the first specification opens. It sits well beside
`services.ShareClock()`, which gives the application the specification's clock in the same way.

## What you see

- **Lines go on the step that was running**, next to anything the step wrote with
  [`SpecLog.Write`](marker-steps.md#step-logs). An exception brings the first 20 lines of its stack trace.
- **Lines logged while no step was open** go in a table titled **Application log, outside any step**. A
  specification narrated only by comments has no steps to put them on, so all its lines are there.
- **Only for a failed specification**, or in a verbose run (`bobcat run --verbose`, or
  `BOBCAT_VERBOSE_REPORTS=1`), as with everything else a specification reports. That holds on every surface:
  the console, the test output, the results file and `bobcat ui`.
- **At most 100 lines per step**, and 100 in each table. Past that the least severe go first, so an
  error is never pushed out by information lines, and the rest are counted.

## Which specification a line belongs to {#placed}

Specifications run in parallel, and most of an application logs on threads the test never touches. A line
on the wrong specification is worse than no line, so Bobcat doesn't guess:

| The line was logged | It goes |
|---|---|
| in the specification's trace, or on its own flow of execution | on that specification |
| with neither, while only one specification was open | on that one, in a table titled **Application log while this specification ran (not traced to it)** |
| with neither, while several were open | on none of them; each says how many there were |

Each specification runs in a trace of its own (a .NET `Activity`), and most things that carry work also carry
the trace:

| Logged from | Traced? |
|---|---|
| An endpoint, called through Alba, a `TestServer` client or a real `HttpClient` | yes |
| A Wolverine handler, including one on a local queue | yes |
| A `Task.Run` started by either | yes |
| A background service working through a queue or a timer of its own | no |

Read the "not traced" table as what the process logged at the time. It can hold a late line from
the specification before, or one from an ordinary test running beside it.

### "… more line(s) were logged while other specifications were open too" {#not-placed}

Those lines had no trace, and more than one specification was open, so any of them could be the cause. To see
them:

- **Run the failing specification on its own**, with `bobcat run --scenario "<title>"` or from your IDE. With one
  open they are shown.
- **If they come from your endpoints**, the host was probably built without `CaptureLogs()`, or with
  `preserveTestServerContext: false`.
- **If they come from a queue of your own**, carry `Activity.Current?.Context` with each item and start the
  work with `source.StartActivity("work", ActivityKind.Consumer, context)`.

## Good to know

- **Your logging configuration still decides what is logged.** To quieten one source for Bobcat alone:
  `logging.AddFilter<BobcatLoggerProvider>("Microsoft", LogLevel.Warning)`.
- **Serilog replaces the logger factory**, so other providers see nothing unless the application passes
  `writeToProviders: true` to `UseSerilog`. No lines at all usually means this.
- **`TestServer` keeps the test's context.** `CaptureLogs()` turns on `TestServer.PreserveExecutionContext`, so a
  request also sees the test's other `AsyncLocal` values, an ambient `TransactionScope` included. Pass
  `preserveTestServerContext: false` to leave it alone: Alba's requests are still traced, a plain
  `CreateClient()`'s are not.
- **The application sees a parent trace.** Work a specification causes runs under its trace, marked as
  recorded, so OpenTelemetry in the application keeps sampling. Inside it, every `ActivitySource` starts its
  spans, whether or not anything exports them. Without `CaptureLogs()`, none of this happens.
- **A host built inside a specification** (in the test body) misses the trace for that one specification, which was
  already open. Its lines are placed by context only.
- **Don't let parallel specifications start a shared host lazily.** Its background services keep the context of
  the specification that started it, and until that one closes, their untraced lines go to it.
- **Logs end up where results do.** Whatever the application logs, personal data and secrets included, is in
  the results file and the test output of a failed run.
