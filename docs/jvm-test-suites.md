# Supervising JVM test suites (JUnit Platform)

Bobcat's supervisor runs JUnit Platform suites on the JVM (JUnit Jupiter, or any engine on the
platform) with the same rules it applies to a .NET suite
([bobcat#982](https://github.com/JasperFx/bobcat/issues/982)):

- lanes balanced by test class from the previous run's ledger, each lane with its own database;
- opt-in retries per test, each retry alone in a fresh JVM;
- a pass on retry reported as flaky, never folded into a clean pass;
- a crashed worker's tests indeterminate, never failed, and exit code 2;
- stall reports and the heartbeat.

A JVM suite can be a unit of a [local gate](local-gates.md) beside .NET units, under one worker budget.

Nothing on the JVM combines those rules. Gradle's test-retry plugin retries by class after the whole
suite and leaves a flaky build green, and Gradle deals test classes to forks round-robin, so lanes
cannot be balanced by duration. The supervisor never runs Gradle's `test` task. It launches its own
worker JVMs on the suite's test runtime classpath.

The trade-off: whoever runs a supervised JVM suite needs the .NET SDK for the supervisor, as well as a
JDK.

**The JVM part is optional for everyone else.** The `Bobcat.Supervisor` NuGet package always carries
the worker jar. Building Bobcat from source needs a JDK only for the JVM part:

- **Without a JDK**, `./build.sh` warns and skips building the worker, and the JVM tests are skipped
  with the reason.
- **What it builds then does not carry the worker.** A gate with a JVM unit aborts with exit code 2
  before anything runs, naming the unit and the missing `bobcat-junit-worker.jar`. A bare supervisor's
  launch throws the same message. Neither ever runs nothing and passes.
- **`BOBCAT_REQUIRE_JVM=1`** turns both skips into failures. The `tests` and `publish` workflows set it,
  so CI always builds the worker and runs its tests.

## How it works

`JUnitPlatformWorkerFactory` launches **`bobcat-junit-worker.jar`**, a small Kotlin program that
`Bobcat.Supervisor` carries, on the suite's classpath. It speaks to `JUnitPlatformWorkerClient` over
JSON lines on stdin and stdout, and drives JUnit Platform's Launcher API:

- **Discovery** lists every test with its unique id, a display name, its class, its method and its
  tags.
- **A run** selects exactly the unique ids the supervisor asked for and streams each test's start and
  verdict. The client checks that the run reported nothing it did not ask for, as it does for a .NET
  worker.
- The worker JVM's process id and resident memory are reported like a .NET worker's, so memory
  sampling, the before-kill hook and stall kills work unchanged.

The worker and the client are versioned together in this repository (`jvm/worker`,
`src/Bobcat.Supervisor/JUnitPlatform`).

## The classpath, without changing the build

A JVM suite is described by a `JvmTestSuite`: a file holding its test runtime classpath, the
directories its test classes are in, the JDK and the build command that writes them.
`JvmTestSuite.Gradle(root, ":project")` gets all of that from a Gradle build **with no change to the
build**. Bobcat passes an init script with `-I`:

```bash
./gradlew -q -I <Bobcat's init script> :core:bobcatTestClasspath
```

That adds a `bobcatTestClasspath` task to every project with a `test` source set. The task compiles
the tests and writes `build/bobcat/test-classpath.txt` and `build/bobcat/test-roots.txt`. It is
configuration-cache safe. A gate runs this build itself; a host program calls `suite.RunBuild()`.

What the suite needs on its classpath:

- **`junit-platform-launcher`**, which Gradle 9 no longer adds by itself:
  `testRuntimeOnly("org.junit.platform:junit-platform-launcher")`. Without it the worker refuses to
  start and says so.
- **JDK 17 or later**, JUnit 6's own floor. `JvmTestSuite.JavaHome` names the JDK; otherwise
  `JAVA_HOME`, then `java` on the path.

What does **not** carry over from Gradle's `test` task: `tasks.test { jvmArgs(...) }`,
`systemProperty(...)` and `environment(...)`. Put them on `JvmArguments`, `SystemProperties` and the
factory's environment. `junit-platform.properties` on the classpath is read as usual.

## In a gate

<<< ../src/Bobcat.Supervisor.Tests/JUnitPlatform/JvmGateTests.cs#jvm-gate{cs}

- `gate.Gradle(root, project, workers)` declares the suite. `gate.Jvm(suite, workers)` takes any
  `JvmTestSuite`, such as one whose classpath file another tool writes.
- The unit is named `{project}.jvm`, or `{project}.jvm25` with `.Targeting("jvm25")`, and publishes
  under `{RunTagPrefix}/{unit}` like any unit. `critterstack gate exec <plan>/<node> -- …` therefore
  correlates it with the node.
- The gate runs each JVM suite's build after the .NET build, whether that is the default build or a
  custom `Build`. Then it checks that every classpath file exists, the way it checks for a .NET host.
- Before anything launches, the gate checks each JVM unit's worker jar. A Bobcat built without a JDK
  carries none, so the gate aborts with exit code 2, naming the unit and what is missing.
- A JVM unit runs under a `JUnitPlatformWorkerFactory` by default. `LaunchingWith` replaces it, to
  hand each lane its database or add a kill hook.
- Lane databases: `LaneDatabases` provisions them as it does for .NET. A JVM suite reads a JDBC URL
  or a database name rather than an ADO.NET connection string, so hand over what its harness reads:
  `lanes.DatabaseFor(worker.Lane)` is the bare name.

## A host program without a gate

<<< ../src/Bobcat.Supervisor.Tests/JUnitPlatform/JvmGateTests.cs#jvm-supervisor-host{cs}

## Retries: `@Tag("retry-N")`

JUnit tags carry the supervisor's traits. A tag is a name with no value, so the value rides in the
name:

| Tag | Trait | Means |
|---|---|---|
| `@Tag("retry-2")` or `@Tag("retry=2")` | `Retry=2` | up to two attempts; the retry runs alone in a fresh JVM |
| `@Tag("retry-warm")` | `RetryWarm=true` | retry in the same JVM instead |
| `@Tag("isolated")` | `Isolated=true` | run alone in a JVM of its own |
| `@Tag("recycle-on-retry=rabbit+kafka")` | `RecycleOnRetry=rabbit,kafka` | recycle those resources before the retry |

<<< ../jvm/sample-suite/src/test/kotlin/bobcat/sample/Samples.kt#retry-tag{kotlin}

- **The supervisor still owns the ceiling.** `RetryBudget.MaxAttemptsPerTest` caps whatever a tag
  asks for, and a run with no budget retries nothing.
- **A tag on the class applies to every test in it**, as JUnit reports it.
- **Every tag also travels whole** in the `Tags` trait (`retry-2,slow`), so `Supervisor.TestFilter`
  can select on any of them.
- **A failure with no retry tag is never retried.**

## What a test is, to the supervisor

- **A test method** is one test. Its display name is `package.Class.method(ParamTypes)`, because
  Jupiter's own display name (`test()`) is shared by every class that has one, and the ledger keys
  durations by display name.
- **A `@ParameterizedTest`, `@RepeatedTest` or `@TestFactory` method is one test**: its invocations
  exist only once it runs. It is retried whole, and its verdict is the worst of its invocations, with
  the failing invocation named in the message (`[[2] 2] row 2 ==> expected …`). The test-retry plugin
  does the same.
- **A `@Nested` class runs with the class it is nested in.** The factory partitions by the outermost
  class, because a nested class shares its enclosing instance and fixtures. A `Supervisor.PartitionKey`
  of your own still wins.
- **A container that fails** (a `@BeforeAll` that throws, a class that cannot be built) makes each of
  its tests an error that names the container's failure. JUnit itself reports nothing for those tests.
- **An assumption that fails, or `@Disabled`**, is skipped.
- **`AssertionError` and its subclasses** (opentest4j, Kotest) are failures; any other exception is an
  error; Jupiter's `@Timeout` is a timeout.
- **A unique id that no longer resolves** is indeterminate, said by name. JUnit 6 treats an
  unresolvable selector as a critical discovery issue that fails the whole engine, so the worker
  resolves the selection first and runs only what resolved.

**Kotest's JUnit Platform engine** (`kotest-runner-junit5`) discovers specs only. A spec's tests
register while it runs, and a single Kotest test cannot be selected by unique id. Under the supervisor
**a Kotest spec is one test**: retried whole, verdict the worst of its tests, keyed in the ledger by the
spec's class name. Kotest used only for assertions on JUnit Jupiter, which is CritterStackOnTheJVM's
setup, is unaffected.

## What it costs

Measured on an Apple M-series laptop, JDK 25, JUnit 6.0.3, median of five launches:

| | sample suite (16 tests) | CritterStackOnTheJVM spike suite (95 tests) |
|---|---|---|
| launch to ready | 66 ms | 75 ms |
| discovery | 137 ms | 159 ms |
| first test run | 29 ms | 143 ms |

A fresh JVM per retry costs about 0.3 s before the test's own fixtures start, well under the 0.5–2 s
estimated in the issue. What dominates a retry is what the test sets up (a store, a schema), the same
cost a fresh .NET process pays. `JUnitPlatformWorkerClient.StartupTime` reports the launch on every
worker. JDK 25's AOT cache (JEP 514) is the lever if the launch ever matters; it is not used yet.

## The ledger

Tests are keyed by display name, as for .NET. A JUnit unique id
(`[engine:junit-jupiter]/[class:…]/[method:…]`) carries no path, unlike xUnit v3's uid, so it would be
stable across machines too. The display name is used so that one ledger format and one
`KnownDurations` join serve every front-end. Where two tests share a display name, the uid keys both,
as before.

## Protocol

For anyone writing another client or worker. Version 1.

- **Requests**, one JSON object a line on the worker's stdin:
  - `{"id":1,"command":"discover"}`
  - `{"id":2,"command":"run","uids":[…]}`, where an absent `uids` runs everything
  - `{"command":"exit"}`
- **Events**, one a line on stdout, each line prefixed `@@bobcat-junit `:
  - `ready` (protocol, pid, JDK, JUnit Platform version, engines)
  - `discovered` (tests: `uid`, `displayName`, `testClass`, `testMethod`, `tags`, `kind`)
  - `started` and `finished` (`state` is `passed`, `failed`, `error`, `skipped` or `timeout`, with
    `durationMs`, `errorType`, `message` and `stackTrace`)
  - `runFinished` (the `unknown` uids)
  - `error`
- **Stdout belongs to the protocol.** The worker points `System.out` at stderr before a test class
  loads, and the client finds the prefix anywhere in a line, so bytes written straight to file
  descriptor 1 are kept as diagnostics rather than breaking the stream.
- **Closing stdin ends the worker.** If the supervisor dies, its worker JVMs halt rather than outlive
  it.
