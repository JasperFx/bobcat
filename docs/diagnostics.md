# Diagnostics

Bobcat checks your specifications while they compile. The source generator in `Bobcat.Generators`
reports `BOBCATnnn` diagnostics to the compiler, so they appear in the build output, in the IDE's error
list and as squiggles under the code they are about. One more, BOBCAT033, is an MSBuild warning from
the same package. They catch the mistakes that would otherwise show up only as a spec that silently
records nothing, a stale table column, or a hole in the Event Model.

An **error** stops the build. A **warning** and an **info** don't. Turn a warning into an error in CI
the usual way:

```xml
<WarningsAsErrors>$(WarningsAsErrors);BOBCAT027;BOBCAT028</WarningsAsErrors>
```

| Id | Severity | Meaning |
|---|---|---|
| [BOBCAT023](#bobcat023) | error | `SliceName` and `SliceType` name different slices |
| [BOBCAT024](#bobcat024) | warning | A literal `SliceName` names a type: use `SliceType` |
| [BOBCAT027](#bobcat027) | warning | A step template placeholder names no parameter |
| [BOBCAT028](#bobcat028) | warning | A class binds a slice but nothing opens a recording |
| [BOBCAT029](#bobcat029) | info | An `And`/`But` comment was read as prose, not a step |
| [BOBCAT032](#bobcat032) | error | A table column or member path names no member of its type |
| [BOBCAT033](#bobcat033) | warning (MSBuild) | An xUnit v3 project has no `Microsoft.NET.Test.Sdk` |
| [BOBCAT034](#bobcat034) | error | An Event Model role or trigger names no parameter of its method |
| [BOBCAT036](#bobcat036) | error | Two specifications share one spec identity |
| [BOBCAT037](#bobcat037) | error | Bobcat's interceptors aren't enabled in the project |
| [BOBCAT038](#bobcat038) | info | An HTTP act's route can't be known at compile time |
| [BOBCAT039](#bobcat039) | error | A step helper isn't accessible to the interceptor |
| [BOBCAT040](#bobcat040) | error | An override of an inherited `[BobcatSpec]` carries another test attribute |
| [BOBCAT041](#bobcat041) | info | A specification reaches no Event Model slice |
| [BOBCAT042](#bobcat042) | error | A constant table doesn't fit what reads it (`[BobcatExamples]`, `TableRunner`) |
| [BOBCAT043](#bobcat043) | warning | A Task-returning step is called and never awaited |
| [BOBCAT044](#bobcat044) | error | A member check is not one assertion on one member |
| [BOBCAT045](#bobcat045) | info | A specification's act goes through a helper that declares no Event Model role |
| [BOBCAT046](#bobcat046) | info | A step helper of the project's own is declared and never called |
| [BOBCAT047](#bobcat047) | warning | A `[StepText]` placeholder names no parameter of its vocabulary method |
| [BOBCAT048](#bobcat048) | warning | A step is called from a specification's setup |
| [BOBCAT049](#bobcat049) | warning | A specification class inherits `[BobcatFeature]` without carrying it (new in 1.6.0) |

Ids that are not listed were [retired](#retired).

Every diagnostic's help link, the id in the IDE's error list, opens its section on this page.

## BOBCAT023 — `SliceName` and `SliceType` name different slices {#bobcat023}

**Error.** `SliceName = "X" and SliceType = typeof(Y) name different slices. SliceType means exactly
SliceName = type.Name — set one of them.`

**When:** a `[BobcatSlice]` or `[BobcatSpec]` sets both spellings of the slice and they disagree. This
holds across the two attributes too: a method carrying both is one binding stated twice.

**Why:** one of the two is wrong, and picking a silent winner would make the other slice vanish
without a word. Setting both to the *same* slice is redundant but allowed.

**Fix:** keep one. Prefer `SliceType`:

<<< ../src/Bobcat.Xunit.Samples/Specs/DiscountSpecs.cs#typeof-binding{cs}

See [Two spellings, and why `SliceType` is preferred](marker-steps.md#two-spellings-and-why-slicetype-is-preferred).

<AiSkillCallout covers="BOBCAT023" />

## BOBCAT024 — prefer `SliceType` over a literal `SliceName` {#bobcat024}

**Warning.** `[BobcatSpec(SliceName = "X")] names a slice that IS a type in this compilation. Prefer
SliceType = typeof(X): …`

**When:** `SliceName` is a string literal and a type with exactly that name exists in the compilation.

**Why:** a type is rename-safe and survives to the generator, where a string can't be checked against
the model.

**Fix:** `[BobcatSpec(typeof(X))]` or `SliceType = typeof(X)`. Where no type bears the slice's name
(an Automation slice usually has none) there is no warning, and `SliceName` is the right spelling.

<AiSkillCallout covers="BOBCAT024" />

## BOBCAT027 — step template names no parameter {#bobcat027}

**Warning.** `Step attribute on 'M' has the placeholder '{p}', but the method has no parameter named
'p' (it takes a, b). Nothing can fill it, so the step renders as '{p}'.`

**When:** a `[Given]`/`[When]`/`[Then]`/`[Check]`/`[Step]`/`[BobcatStep]` expression contains a
`{placeholder}` that matches no parameter of the method. Reported once per helper and placeholder,
not once per call.

**Why:** a placeholder binds **by parameter name only**. Cucumber-style type captures (`{int}`,
`{word}`) left with Gherkin and land here too.

**Fix:** rename the placeholder (or the parameter) so they match. Every placeholder in this grammar
names one of its method's parameters:

<<< ../src/Bobcat.Xunit.Samples/Grammars/CalculatorSteps.cs#calculator-steps{cs}

See [A placeholder binds from the value, not from the syntax](marker-steps.md#a-placeholder-binds-from-the-value-not-from-the-syntax-issue-339).

<AiSkillCallout covers="BOBCAT027" />

## BOBCAT028 — a slice is bound but nothing records {#bobcat028}

**Warning.** `'C' binds a slice with [BobcatSlice] but nothing opens a scenario, so none of its steps
are recorded and it reaches the Event Model as no specification at all. …`

**When:** a `[BobcatFeature]` class binds a slice (on the class or a method) but nothing opens a
recording: no `[BobcatScenario]` on the class, no `[BobcatSpec]`/`[BobcatTheory]`/`[BobcatScenario]`
on its methods, and no `[assembly: Bobcat.Xunit.RecordBobcatFeatures]` hook (the `Bobcat.Xunit`
package applies that for you).

**Why:** without an open recording every step records into nothing and the suite passes having
produced no specification. Nothing at run time can tell that apart from a suite with nothing to
record, so the compiler is the only place to catch it.

**Fix:** add the runner's `[BobcatScenario]` to the class (`Bobcat.Xunit`, `Bobcat.TUnit`,
`Bobcat.NUnit` or `Bobcat.MSTest`), or on xUnit replace `[Fact]` + `[BobcatSlice]` with one
`[BobcatSpec(typeof(TheSlice))]` per test, which can't come apart. See
[`[BobcatSpec]`](marker-steps.md#bobcatspec).

<AiSkillCallout covers="BOBCAT028" />

## BOBCAT029 — a comment read as prose, not a step {#bobcat029}

**Info.** `The comment "And …" opens with 'And', but no step has opened the narrative in this test, so
it is read as an ordinary comment rather than a step. …`

**When:** a comment in a test body starts with `And` or `But` before any `Given`/`When`/`Then`
comment has opened the narrative.

**Why:** English sentences start with "And" all the time, and most comments aren't steps. A keyword
that can only *continue* a narrative isn't allowed to start one. Info, because usually the comment
really is prose.

**Fix:** if you meant a step, open with `Given`, `When` or `Then`, or mark it as a keywordless step
with `*`, as the sample corpus's sentence specification does:

<<< ../src/Bobcat.Xunit.Samples/Specs/SentenceSpecs.cs#keywordless-marker{cs}

Inside a test that is already narrating, `And …` is taken as a step. See
[Marker comments](marker-steps.md#marker-comments).

<AiSkillCallout covers="BOBCAT029" />

## BOBCAT032 — table column names no member {#bobcat032}

**Error.** For example: `The table column 'Town' does not match Address: no 'Town' on Address — it
has City, Line1, Zip. Check the spelling, or the member may have been renamed since this spec was
written`. Variants name a `path` or a `key column`, or a `[BobcatExamples]` or `TableRunner` column that
"names no parameter".

**When:** a **constant** table (a literal, a raw string, or a constant interpolated string such as
`$"| {nameof(Order.Total)} |"`) or member path names something the type doesn't have. Checked for:

| Call | Type checked |
|---|---|
| `PropertyCells.Verify(subject, table)` and any `(object, StepTable)` pair | the subject's static type; dotted paths followed |
| `SetVerificationComparer.Verify(actual, table, keyColumns: …)` and any `(IEnumerable, StepTable)` pair | the element type, top-level columns only; constant key columns too |
| `PartialObjects.FromTable(typeof(T), table)` | `T` — members or constructor parameters, dotted |
| `Specify<T>().With("path", value)` | `T` |
| `Expect.Rows(table)` / `Expect.NoRowsLike(table)` inside a `With(…)` | the member's element type |
| `[BobcatExamples("…")]` | the theory's parameters |
| A step handed a constant table, whose body passes it to `TableRunner.Run(this, nameof(row), table)` | the row method's parameters, and the one column its returned value is compared against |
| A step handed a constant table, whose body passes it to `TableRunner.BuildRows<T>(table)` | `T` — members or constructor parameters, dotted |

Columns match by name or by `[Header]` title (a title *replaces* the name). A path that indexes into a
collection (`Items[0].Sku`), a dotted column in a set verification, or a path deeper than 8 levels is
refused with its own message.

**A `TableRunner` column binding to nothing is refused even though a run would not refuse it.** At run
time a column no parameter claims is shown as an unjudged input. That is a claim nobody checks, so the
build reports it: on a row method returning nothing, every such column; on one returning a value, every
such column unless there is exactly one, which is the expected return value. A renamed parameter usually
shows as this plus a [BOBCAT042](#bobcat042) for the column the new name has no value from.

**Why:** a stale column is always a broken spec. Catching it in the build beats finding it on the next
run.

**Fix:** correct the column, or write it with `nameof` so a rename keeps it in step.

**When it doesn't fire:** a table built at run time, a subject typed `object`, an interface, an
abstract type or a type parameter, and — for a property check or a set — an open class that something
derives from (a subclass may carry the column). Those are checked **at run time** instead: the column
becomes an `invalid` cell that lists what the type does have. See
[One object against one row](tutorials/data-intensive-specifications.md#one-object-against-one-row)
and [Expected Objects](expected-objects.md).

<AiSkillCallout covers="BOBCAT032" />

## BOBCAT033 — no `Microsoft.NET.Test.Sdk` in an xUnit v3 project {#bobcat033}

**Warning (MSBuild).** `This xUnit v3 project references no Microsoft.NET.Test.Sdk, so Rider and Visual
Studio will find no tests in it (the command line still runs them). …`

**When:** an executable project references `xunit.v3` (or `xunit.v3.core`) but not
`Microsoft.NET.Test.Sdk`. TUnit projects are not checked.

**Why:** the IDEs discover tests through the VSTest bridge that `Microsoft.NET.Test.Sdk` and
`xunit.runner.visualstudio` provide. Without them the suite runs from `dotnet test` and shows nothing
in the test explorer.

**Fix:** add both package references, or set `<BobcatSuppressTestSdkWarning>true</BobcatSuppressTestSdkWarning>`
if the suite only ever runs from the command line. See [Getting Started](getting-started.md)
and [IDE integration](tutorials/ide-integration.md#specifications-in-the-test-explorer).

<AiSkillCallout covers="BOBCAT033" />

## BOBCAT034 — an Event Model role names no parameter {#bobcat034}

**Error.** `From = "cmd" on 'WhenReceived' names no parameter or type parameter of it, so the role is
never stamped at any call. It has: command, T. Write it with nameof(…) so a rename keeps the two in step.`

**When:** an `[EventModelRole]`'s `From`, or an `[EventModelTrigger]`'s `Route` or `RouteName`, names
no parameter of the vocabulary method it decorates (`From` may also name a type parameter). Reported
where the vocabulary is compiled.

**Why:** at a call site in another assembly the same mistake would just be a role that is never
stamped on the slice, with nothing to say so.

**Fix:** name a real parameter, with `nameof`. This is how WolverineFx.Bobcat's own `WhenPosted`
declares its role and trigger (`WolverineHttpScenario`, in the Wolverine repository):

```csharp
[EventModelRole(SliceRole.Command, nameof(command))]
[EventModelTrigger(ActTrigger.Http, Route = nameof(route))]
public Task WhenPosted(object command, string route, Action<Scenario>? configure = null)
```

See [Binding, not roles](marker-steps.md#event-model-roles).

<AiSkillCallout covers="BOBCAT034" />

## BOBCAT036 — two specifications share one spec identity {#bobcat036}

**Error.** `The spec identity 'Orders/order is placed' is also claimed by …. Identity filtering, the
resident runner, the flake/duration ledger and the Event Model would treat them as one specification. …`

**When:** two projected tests in one compilation resolve to the same `{Feature}/{Scenario}` identity:
same-named methods in two classes bound to one feature, two method names that read as the same sentence
(`order_is_placed` and `order__is_placed`), or two data rows of one method that format alike or share a
label (`1` and `01`). A `Label` on a `[BobcatExamples]` table goes to every row of it, so a table of two rows with one
is reported too: [name the table](marker-steps.md#bobcatexamples) instead. Reported at each claimant, naming the others. Compared exactly, case included.

**Why:** everything keyed on identity would see one spec: running by identity, the resident runner, the
ledger, and the Event Model's spec list.

**Fix:** rename one method, give one an explicit name with `[BobcatSpec(Name = "…")]`, or for rows change
or remove the repeated row, or label it with `[BobcatExample("label", …)]`. Duplicates the compiler can't
see together (two assemblies) are reported when the spec manifest is written, and running by such an
identity is refused.

When the test is inherited from a shared base, renaming the method would rename it for every subclass, so
the message asks for a `[BobcatFeature("…")]` on each subclass instead. It usually means two nested classes
with one name, such as `Marten.Live` and `Polecat.Live`: a nested class is titled by its own name only. See
[One group of specs, several setups](spec-identities.md#spec-groups).

See also [Two specs, one identity](spec-identities.md#two-specs-one-identity) and
[An explicit scenario name](marker-steps.md#explicit-name).

<AiSkillCallout covers="BOBCAT036" />

## BOBCAT037 — interceptors aren't enabled {#bobcat037}

**Error.** `This project has N Bobcat step calls to intercept, but interceptors are not enabled for the
Bobcat.Generated namespace, so no step would record and a SpecAssert inside a step helper would report
to nothing. …`

**When:** the project calls step helpers (or has projected assertions) but `Bobcat.Generated` isn't in
`InterceptorsNamespaces`. Reported once, at the first call site.

**Why:** the `Bobcat.Generators` package adds the opt-in from its `buildTransitive` props. A
`ProjectReference` to the generator takes no build assets, so it gets the generator without the opt-in.
Without it the helpers would run as plain method calls and a failing `SpecAssert` would land nowhere.

**Fix:**

```xml
<InterceptorsNamespaces>$(InterceptorsNamespaces);Bobcat.Generated</InterceptorsNamespaces>
```

or import the generator's `buildTransitive/Bobcat.Generators.props`. See
[Referencing Bobcat by ProjectReference](getting-started.md#referencing-bobcat-by-projectreference).

<AiSkillCallout covers="BOBCAT037" />

## BOBCAT038 — an HTTP act's route can't be known {#bobcat038}

**Info.** `'WhenPosted' is this specification's HTTP act, but its 'route' argument is neither a constant
nor an interpolated string, so the route is only known at run time. The slice keeps its trigger kind with
no route. …`

**When:** the spec's HTTP act (the last act in the test) passes a route the generator can't resolve: a
helper call or a variable, a route name no endpoint attribute declares (a minimal API's `.WithName`), a
route name on several endpoints with different templates, or no route at all. An act that takes only the
command (`WhenPosted(cmd)`) gets it when no endpoint attribute takes that command as its body (a minimal
API's `MapPost`), several do with different templates, or none of the act's verb does.

**Why:** info, because the slice is still right; only the route is missing from the canvas.

**Fix:** pass the endpoint's route template as a constant (`"/api/accounts/{accountId}/deposits"`, values
after it), an interpolated string, or a route name an endpoint attribute declares. Or leave it. See
[The act's route](marker-steps.md#act-route).

<AiSkillCallout covers="BOBCAT038" />

## BOBCAT039 — step helper isn't accessible to the interceptor {#bobcat039}

**Error.** `Step helper 'M' is protected, so Bobcat's generated interceptor cannot call it and its calls
would record no step. Make it public or internal.`

**When:** a step helper is `protected`, `private`, `private protected`, or declared on a type the rest of
the assembly can't reach (a private nested class). Reported once, at the helper.

**Why:** the interceptor is generated code outside the class, so it can only call what the assembly can
see. Left unintercepted, the helper would open no step.

**Fix:** make the helper `public` or `internal` (`protected internal` works too). Marker comments have no
such constraint. See [A decorated helper cannot be `protected`](marker-steps.md#a-decorated-helper-cannot-be-protected).

<AiSkillCallout covers="BOBCAT039" />

## BOBCAT040 — an override of an inherited `[BobcatSpec]` carries another test attribute {#bobcat040}

**Error.** `This override inherits [BobcatSpec] from the method it overrides, so with this test attribute
too xUnit sees two Fact-derived attributes and fails the test at run time …`

**When:** an `override` of a test that inherits `[BobcatSpec]` or `[BobcatTheory]` carries a different
test attribute, usually `[Fact(Skip = "…")]` to skip one subclass's copy.

**Why:** xUnit inherits the base method's attribute, so the override has two and fails ("has multiple
[Fact]-derived attributes") instead of being skipped.

**Fix:** stay in the family. The sample corpus skips one subclass's copy of an inherited specification
this way:

<<< ../src/Bobcat.Xunit.Samples/Specs/InheritedSpecs.cs#inherited-skip{cs}

See [A test inherited from a shared base](spec-identities.md#inherited-specs).

<AiSkillCallout covers="BOBCAT040" />

## BOBCAT041 — a specification reaches no Event Model slice {#bobcat041}

**Info.** `The specification 'Orders/X' is on no Event Model slice: it names no slice and calls no
role-stamped vocabulary, so nothing says which slice it describes. Bind it to the slice it describes with
[BobcatSpec(typeof(TheCommandOrReadModel))] or [BobcatSpec(SliceName = "...")].`

**When:** only in a suite whose generated Event Model has at least one slice, for a projected spec that:

- is a `[BobcatSpec]` with no slice binding and no role-stamped vocabulary,
- states only document types, which no slice carries, or
- is unbound, and its feature's other unbound specs make different acts, while its own act is a query or
  names no command, so it can't be placed without a guess.

**Why:** info, because the test runs and reports as before; only the model is missing it.

**Fix:** bind it: `[BobcatSpec(typeof(PlaceOrder))]` or `[BobcatSpec(SliceName = "…")]`. A spec on no
slice also has no coordinates for `bobcat run --slice`/`--chapter`/`--domain`/`--pattern`. See
[An act that names no command](marker-steps.md#unstamped-act).

<AiSkillCallout covers="BOBCAT041" />

## BOBCAT045 — an act goes through a helper that declares no Event Model role {#bobcat045}

**Info.** `'WhenPosted' declares no Event Model role, but it calls 'WhenActing', which is an act, so this call is
read as the test's act and its command is taken from the slice binding, AddBook, because the call passes one. Its
trigger (an HTTP verb and route) is not read through it. Declare [EventModelRole(SliceRole.Command,
nameof(command))] on 'WhenPosted' …`

**When:** a projected spec's last act is a method of the project's own -- usually an HTTP helper on a spec base
class, `WhenPosted(object command, string url)` -- that carries no `[EventModelRole]`, `[EventModelTrigger]` or
`[EventModelAct]`, but whose body calls one that does, and the command it sends is passed in rather than named in
its body. The second half of the message says either that the command came from `[BobcatSpec(typeof(X))]`
(the call passes an `X`), or that which command it sends can't be known, so the slice has no command type.

**Why:** info, because the slice is already right where it can be: the call is the act, so the slice is never a
View, and it is a Command slice when the binding names the command. Before bobcat#681 the act was silently
lost and such a spec made a View slice. What can't be recovered is the trigger: the inner act's route is the
helper's parameter.

**Fix:** put the attributes on the helper, naming its own parameters:

```csharp
[EventModelRole(SliceRole.Command, nameof(command))]
[EventModelTrigger(ActTrigger.Http, Route = nameof(url), HttpMethod = "POST")]
protected Task WhenPosted(object command, string url) => WhenActing(…);
```

It is *not* reported for a helper whose own body names its command (`OpenTheAccount() =>
WhenReceived(new OpenAccount(…))`): that command and its trigger are read through it. See
[An act that names no command](marker-steps.md#unstamped-act), and the paragraph before it on helpers.

<AiSkillCallout covers="BOBCAT045" />

## BOBCAT042 — a constant table doesn't fit what reads it {#bobcat042}

**Error.** For example: `Row 2 of [BobcatExamples] on 'discount_is_applied': the cell 'ten' in column
'amount' cannot be read as decimal: …`, or `The table passed to TheMembersAre runs its rows through
MembersGrammar.addMember: in row 2, the cell 'Wizard' in column 'tier' cannot be read as Tier: 'Wizard' is
not one of Tier's values (Free, Pro, Enterprise).`

**When:** a constant table the runtime would refuse. For a `[BobcatExamples]` table:

- no header row,
- a parameter with no column and no default value,
- a column given twice,
- a header and no rows,
- a row with the wrong number of cells,
- a cell its parameter's type can't read: a number that doesn't parse, an enum value no member names,
  `NULL` or `EMPTY` for a non-nullable value type.

For a constant table passed to a step that hands it on to `TableRunner.Run(this, nameof(row), table)`
or `TableRunner.BuildRows<T>(table)` (bobcat#554), reported at the step's call site:

- a row-method parameter with no column and no default value,
- a row too short to give a parameter without a default a value,
- an input cell its parameter's type (or, for `BuildRows<T>`, its member's type) can't read, by the same
  rules as above. A blank cell under `BuildRows<T>` means "not specified" and is never refused.

The table is followed from the step into its body, and through methods of the same project that pass the
same `StepTable` parameter on, up to three methods deep. A direct `TableRunner.Run(…, "| … |")` with a
constant table is checked too.

A column that names no parameter is [BOBCAT032](#bobcat032).

**Why:** every one of these fails the specification before the row runs. At run time the same cell is
an `invalid` cell naming the type and the text (see
[A cell that cannot be read](tutorials/data-intensive-specifications.md#a-cell-that-cannot-be-read)).
The build says so first.

**Fix:** correct the table, so every column names a parameter and every cell reads as its parameter's
type. The withdrawals tutorial's theory is the shape:

<<< ../src/Bobcat.Xunit.Samples/Specs/WithdrawalSpecs.cs#withdrawal-examples{cs}

**When it doesn't fire:** only what the runtime would certainly refuse is reported. Left to run time:

- dates, times and relative times (`TODAY+30`), a `Uri`, and any domain type, including one with a
  `CellValues.Register<T>` reader. The build cannot see a registration, so a reader registered *over* a
  built-in type such as `int` or `bool` is not taken into account either (a later release may change
  that);
- output cells (an `out` parameter's or the return value's column), which are compared through
  `CellCheck` and its own expressions;
- a table that isn't a compile-time constant, a step compiled into another assembly, a step whose body
  rebuilds or filters the table before passing it on, a row method named by anything but a constant, and
  a row method on a target other than `this` whose type could be a subclass.

A test that writes an unreadable cell on purpose, to pin what the run does with one, suppresses it
around the call with `#pragma warning disable BOBCAT042`.

<AiSkillCallout covers="BOBCAT042" />

## BOBCAT043 — a Task-returning step is not awaited {#bobcat043}

**Warning.** `'ThenDocument' returns Task and is not awaited, so its step runs unobserved: it may finish
after the scenario has closed, and a failure in it never fails the test. Add 'await' (and make the test
async).`

**When:** a step helper or vocabulary method (`[Given]`…`[Step]`, `[BobcatStep]`, `[StepText]`,
`[EventModelRole]`, `[EventModelTrigger]`, `[EventModelAct]`, `[EventModelOutcome]`) that returns a `Task`
or `ValueTask` is called as a statement, or discarded with `_ =`, and never awaited:
`ThenDocument<Order>(id);` where `await ThenDocument<Order>(id);` was meant. The attribute may be on the
method or on the declaration it overrides, and is read from metadata, so a vocabulary from a package
(WolverineFx.Bobcat's `ThenSendAttempts`) is covered. A Task that is returned, stored, or passed to
`Task.WhenAll` is not reported.

**Why:** the spec passes whatever the step finds. The compiler says only CS4014, and only inside an
`async` method. It is *not* fixed by awaiting every call: some scenario steps are synchronous
(`ThenEvents`), and `await` on one of those is CS4008.

**Fix:** add `await` to the call that was reported, and make the test `async` if it isn't.

<AiSkillCallout covers="BOBCAT043" />

## BOBCAT044 — a member check is not one assertion on one member {#bobcat044}

**Error.** For example: `asserts on 'x.Attendees.ShouldHaveSingleItem().MemberId', which is not a member
of the object. A member check is one assertion on one property or field path, …`

**When:** a member check (`Specify<T>(x => …)`, `.Check(x => …)`) that is not one assertion on one member
path:

- chained Shouldly, such as `x => x.Attendees.ShouldHaveSingleItem().MemberId.ShouldBe(id)`,
- an assertion on the object itself (`x => x.ShouldNotBeNull()`),
- one comparing two members of the same object (`x => x.Total.ShouldBe(x.Subtotal)`).

**Why:** Bobcat reads a check as a member path and a value. Without the generator, the run refuses each
of these with an `ArgumentException` that ends the test.

**Fix:** assert on one member, and specify a collection member's items instead of chaining into them.
The expected-objects page's collection specifications are the shape (these two disagree on purpose,
to show the EXTRA and MISSING rows):

<<< ../src/Bobcat.Xunit.Samples/Specs/ExpectedObjectSpecs.cs#collection-extra-and-missing{cs}

See [member checks](expected-objects.md#member-checks-and-the-c-version-they-need).

<AiSkillCallout covers="BOBCAT044" />

## BOBCAT046 — a step helper is declared and never called {#bobcat046}

**Info.** `Step helper 'DivideBy' (Divide by {operand}) is declared in this project and nothing in it calls it.
Use it or remove it: an unused helper is still read by everyone choosing a step. 'bobcat vocabulary --usage' lists
every helper with its calls.`

**When:** a step helper declared in the spec project itself has no reference anywhere in the project: no call,
no method group, no `nameof`, not even its name in a string. A step helper is a method with a step attribute
(`[Given]`, `[When]`, `[Then]`, `[Check]`, `[Step]`), one that declares something to the Event Model
(`[EventModelRole]`, `[EventModelTrigger]`, `[EventModelAct]`, `[EventModelOutcome]`), or a `Given…`/`When…`/`Then…`
method on a class deriving from WolverineFx.Bobcat's scenario or spec classes.

**Why:** info, because nothing is wrong with the build. A vocabulary grows a helper at a time, and one nobody calls
is still read by whoever chooses a step next, which is how a suite ends up with three spellings of one sentence.

**Fix:** call it or delete it. [`bobcat vocabulary --usage`](bobcat-tool.md#vocabulary-usage) lists every helper with
its calls, the specifications that call it and its p95. To make it a warning or silence it:

```ini
# .editorconfig
dotnet_diagnostic.BOBCAT046.severity = warning   # or none
```

It is *not* reported for:

- **a helper from a referenced assembly.** A shared vocabulary, WolverineFx.Bobcat's included, is there to be chosen
  from, and this project calling only some of it is the expected state.
- **a project with no test methods**, so a vocabulary library does not have every helper reported in its own build.
- **a helper another helper calls.** It is in use; `bobcat vocabulary --usage` shows it with calls and no specs.
- **a test method, an abstract method, an interface implementation, or a helper that also carries another
  library's attribute** (a runner's `[Before(Test)]` or `[SetUp]` hook), which are reached without a reference
  the project's own code makes.
- **a helper called only from another assembly.** That one *is* reported, because the compiler sees one project at
  a time: a public helper in a spec project that only a second spec project calls is the case to silence.

<AiSkillCallout covers="BOBCAT046" />

## BOBCAT047 — a `[StepText]` placeholder names no parameter {#bobcat047}

**Warning.** `[StepText] on 'GivenEvents' has the placeholder '{stream}', but the method has no parameter or type
parameter named 'stream' (it takes id, events, TAggregate). Nothing can fill it, so every specification calling
'GivenEvents' reviews with '{stream}' in its text.`

**When:** a vocabulary method's [`[StepText]`](reviewing-specifications.md#declaring-how-a-step-reads) template has a
`{placeholder}` that is neither one of the method's parameters nor one of its type parameters. Placeholders bind by
name, as a step attribute's do.

**Why:** a warning, because the build and every run are fine. Only the review is wrong: `bobcat preview`, the
Specifications tab of `bobcat ui` and the Event Model canvas show the placeholder as written in every specification
that calls the method. It is reported where the vocabulary is declared, since that is where the fix is.

**Fix:** rename the placeholder to the parameter it means (`{id}`), or the type parameter (`{TAggregate}` renders
the type argument's name).

<AiSkillCallout covers="BOBCAT047" />

## BOBCAT048 — a step is called from a specification's setup {#bobcat048}

**Warning.** `The step 'APaidOrder' is called from the constructor, which runs before the specification starts.
The step is missing from the specification, and a failed SpecAssert in it doesn't fail the test. …`

**When:** a step helper (`[Given]`…`[Step]`, `[BobcatStep]`, `[StepText]`) is called directly from the
constructor, or a field or property initializer, of a class whose tests are specifications, or from xUnit's
`IAsyncLifetime.InitializeAsync`. A shared base class counts when a class in the same project derives from it
and runs specifications.

**Why:** the test runner runs this setup before Bobcat starts recording the specification. The arrangement
happens, but nothing says so: the run's output and `bobcat preview` start at the When. A `SpecAssert` in the
step has no specification to report to, so a failed check passes. An exception still fails the test.

**Fix:** call the step from the test. When several tests share it, make it one helper and call it on the first
line of each. See [Sharing a Given](marker-steps.md#sharing-a-given).

**Not reported:** a class or collection fixture, a call inside a lambda, a step reached through another method,
and setup methods such as `[SetUp]`, `[Before(Test)]` or `[TestInitialize]`. Setup that isn't part of the story,
such as starting a host, belongs in those places. Make it a plain method rather than a step.

<AiSkillCallout covers="BOBCAT048" />

## BOBCAT049 — a specification class inherits `[BobcatFeature]` without carrying it <Badge type="tip" text="1.6.0" /> {#bobcat049}

**Warning.** `'LoanLimit' has tests of its own and inherits [BobcatFeature] from 'LoanSpecs', but the attribute
isn't inherited. Its specifications run, but they are missing from bobcat preview, the spec manifest and the Event
Model. …`

**When:** a class declares test methods that are specifications (`[BobcatSpec]`, `[BobcatTheory]`, or tests of a
class that opens a recording), a base class carries `[BobcatFeature]`, and the class itself carries neither
`[BobcatFeature]` nor `[BobcatRule]`.

**Why:** `[BobcatFeature]` isn't inherited, so that every subclass of a shared test base stays a feature of its own
and no identity moves. A run still records the class's tests, because xUnit's hook asks whether the class is a
feature with inheritance, so they run and pass. But nothing at compile time lists them, and they're missing from
`bobcat preview`, the spec manifest, `bobcat run` by identity and the Event Model.

**Fix:** if the class's tests illustrate one rule of the base class's feature, add
[`[BobcatRule("…")]`](marker-steps.md#rule-groups). The class takes the feature title from the class around it, or
from the base class. Otherwise add `[BobcatFeature("…")]` with the title the message names, or with a title of its
own when the class is a feature of its own.

**Not reported:** a subclass with no tests of its own (its inherited tests are listed under its own name, see
[Inherited specifications](spec-identities.md#inherited-specs)), an abstract class, whose tests run under its subclasses, and plain tests
nothing records.

<AiSkillCallout covers="BOBCAT049" />

## Retired

These ids are no longer reported by anything. **An id is never reused**, so a suppression or a search for
one keeps meaning one thing.

| Ids | Retired with |
|---|---|
| BOBCAT001–022, BOBCAT030, BOBCAT031, BOBCAT035 | the Gherkin lane, removed in 0.50.0 (bobcat#471) |
| BOBCAT025, BOBCAT026 | `*.spec-ownership.yaml` and the curated Event Model format (bobcat#406) |

A `<NoWarn>` or `#pragma` for a retired id is harmless and can be deleted.
