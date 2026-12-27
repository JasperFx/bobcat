# Reviewing Specifications Without Running Them

A Bobcat specification is an ordinary test method. Its Given/When/Then is code, and most of it is recorded as the
test runs. A reviewer, though, wants to read the specifications without standing up a database, a broker and a
host. Bobcat reads every specification's steps from source when the spec project builds, values included, and
writes them into the built assembly. Reading them back needs the build and nothing else.

```bash
bobcat preview                       # the spec project found from the current directory
bobcat preview src/ShoppingCart.Specs --rule "A cart holds at most 3 items"
bobcat preview --tree                # specifications sharing a Given, as branches under it
bobcat preview --html specs.html     # also write them as one self-contained page
bobcat preview --docs docs/specs     # also write them as Markdown
bobcat preview --json                # the review document on standard output, for an agent
bobcat ui --specs src/ShoppingCart.Specs   # the Specifications tab of the Bobcat UI
```

Nothing runs. `bobcat preview` builds the project (skip that with `--no-build`) and reads the assembly through
System.Reflection.Metadata, without loading it. No module initializer, static constructor or test fixture runs, so a
suite whose setup needs Postgres previews with Postgres switched off.

## What a review shows

Here is part of the ShoppingCart suite from the Wolverine 7.2 rehearsal, written in WolverineFx.Bobcat's vocabulary
with a shared Given vocabulary (`CartEvents.Created(…)`, `ProductEvents.Stock(…)`), previewed with no database
running:

```
Feature: AddItem (Command)
  ○ an item is added to an existing cart Carts/AddItem.cs:33
      Given context Product #theProduct, InventoryChanged(ProductId: #theProduct, Inventory: 5)
      And   events Cart #theCart, CartCreated(CartId: #theCart), ItemAdded(CartId: #theCart, ItemId: #first, ProductId: #theProduct, Price: 10)
      When  posted AddItem(CartId: #theCart, ItemId: #second, ProductId: #theProduct, Description: "Coffee mug", Price: 10), "/api/add-item"
      Then  events ItemAdded(CartId: #theCart, ItemId: #second, ProductId: #theProduct, Price: 10)
  Rule: A cart holds at most 3 items
  ○ a fourth item is refused Carts/AddItem.cs:46
      Given context Product #theProduct, InventoryChanged(ProductId: #theProduct, Inventory: 5)
      And   events Cart #theCart, CartCreated, ItemAdded, ItemAdded, ItemAdded
            ╭─────────────┬────────────────────────────────────────────────────╮
            │ event       │ values                                             │
            ├─────────────┼────────────────────────────────────────────────────┤
            │ CartCreated │ CartId: #theCart                                   │
            │ ItemAdded   │ CartId: #theCart, ItemId: #Item, ProductId:        │
            │             │ #theProduct, Price: 10                             │
            ...
      When  posted AddItem(CartId: #theCart, ItemId: #Item, ProductId: #theProduct, Description: "Coffee mug", Price: 10), "/api/add-item"
      Then  refused with "The cart already holds 3 items"
      And   no events

44 specification(s), 167 step(s): 166 read from source (99.4%), 1 with an expression shown as written
```

- Specifications are grouped by feature and then by [rule](marker-steps.md), with the file and line of each. A
  pending specification is marked as pending.
- What the class and the test say about themselves, their [`<summary>`](marker-steps.md#description), sits under the
  feature and the specification. A theory's examples are listed under the name of their table when it has one.
- A repeated keyword reads `And`, as at run time. The step is still the kind of block it belongs to.
- Values are shown as the run shows them: `Type(Member: value)` for an object, only the members it names for a
  `Specify<T>().With(…)` partial, `"text"` for a string, and `#theCart` for a field, local or parameter that holds an
  identity. A fresh id that nothing names takes the name of the member holding it (`ItemId: #Item`). A theory's own
  parameters read `<quantity>`, with its constant example rows listed above the steps.
- Dates and times read as a reader writes them, whether the source builds them (`new DateOnly(2026, 8, 1)`) or
  parses them (`DateOnly.Parse("2026-08-01")`). See [Dates, times and parsed literals](#dates-times-and-parsed-literals).
- When a list of values, or one object with several members, reads longer than 120 characters, the sentence names
  their types and the values go in a grid under the step. WolverineFx.Bobcat does the same at run time, so the review
  and the run agree on where the values are. A `values` cell longer than 60 characters reads one member per line.
- In a terminal, values are cyan. Anything the generator could not follow is yellow (see below).

The steps above read `events Cart #theCart, …` because they come from the vocabulary method's name. Once a vocabulary
[declares how it reads](#declaring-how-a-step-reads), the same step reads `Cart #theCart has already recorded …`.

## What is read from source

At build time Bobcat's generator reads each projected specification's body: every `[BobcatSpec]`, `[BobcatTheory]`
and test method in a `[BobcatFeature]` class. A step is any of these:

| A call to | Reads as |
|---|---|
| a vocabulary method with [`[StepText]`](#declaring-how-a-step-reads) | its template, with each placeholder filled from the call's arguments |
| a step helper (`[Given]`, `[When]`, `[Then]`, `[Check]`, `[BobcatStep]`) | its template, filled in the same way |
| a vocabulary method with no declared text: any `Given…`, `When…` or `Then…` method of WolverineFx.Bobcat's spec and scenario classes, a method declaring an Event Model role, or one the test calls on itself | the words of its name, the types it names, then its arguments |
| a method in the project's own source that makes any of those calls | its steps, followed up to three levels deep. If none can be read and its name opens with Given, When or Then, it reads by its name |

Marker comments (`// Given …`) are steps too, with the calls under one nested inside it, as at run time.

Each argument is evaluated from source, following the values a reviewer would follow by hand:

| Source | Reads as |
|---|---|
| a constant, an enum member, `nameof`, `default`, `null` | its value |
| a field, local or parameter that isn't a constant | `#name`, the name the run gives that value |
| `Guid.NewGuid()`, `Guid.CreateVersion7()`, `Guid.Parse("…")` | an id named after the member, field or local holding it. On its own, a parsed Guid reads as its first eight characters |
| `new DateOnly(…)`, `new DateTime(…)`, `new DateTimeOffset(…)`, `new TimeOnly(…)`, `new TimeSpan(…)` with constant arguments | the date, time or duration: `2026-08-01`, `2026-08-01 09:00 UTC`, `09:30`, `8 hours` |
| `X.Parse("…")` and `X.ParseExact("…", "format", …)` for `DateOnly`, `TimeOnly`, `DateTime`, `DateTimeOffset`, `TimeSpan`, `Guid`, `decimal`, `int`, `long` and `double` | the value it parses to |
| `TimeSpan.FromDays(3)` and its kin, `TimeSpan.Zero`, `DateOnly.FromDateTime(…)`, and `.AddDays(2)` (or any `Add…`) on a date already read | the value it makes |
| `new T(a, b)`, `new T { P = v }` | `T(A: a, B: b)` |
| `Specify<T>().With(x => x.P, v)`, `.With("P", v)`, a nested path | `T(P: v)`, only the members it names |
| a method or property in the project's source returning a value: a shared Given vocabulary such as `CartEvents.Added(theCart, item, theProduct)`, or a helper on the spec class | followed with its arguments bound, up to three levels deep. An optional parameter takes its default, `??` and `? :` fold when the condition is known, and a block body may declare locals and return early |
| `.With(…)` on a followed helper's result | the helper's members, plus these |
| `[a, b]`, `new[] { … }`, `params`, `.ToList()`, `.Sum(x => x.Price)` / `.Count()` over a list already read | the list, its total or its count |
| an interpolated string | its parts, each hole read the same way |
| `Expect.Exactly(…)`, `InAnyOrder`, `Containing`, `NoneOf`, `NoItems` | `[a, b]`, `[a, b] in any order`, `containing [a]`, … |

**Anything else is shown as written.** That covers a lambda, a LINQ query over something unknown, a call into another
assembly, or a value computed from the act's result. The source expression goes in the step's text, in yellow, and
is listed as unreadable. A step is never left out and a value is never guessed. The summary line counts the steps
with something shown as written.

## Dates, times and parsed literals

A date or a time reads as a reader writes it, in the same form at review and at run time, on every machine:

| Type | Reads as |
|---|---|
| `DateOnly` | `2026-08-01` |
| `DateTime` | `2026-08-01 09:00`, with ` UTC` when its kind is `Utc` |
| `DateTimeOffset` | `2026-08-01 09:00 UTC` at offset zero, `2026-08-01 09:00 -05:00` elsewhere |
| `TimeOnly` | `09:30` |
| `TimeSpan` | `3 days`, `1 hour 30 minutes` |

Seconds show only when they are not zero (`09:30:15`), and a fraction of a second only when there is one. The form is
culture-invariant, so a review built on one machine reads the same as a run on another.

This is how a value reads in a step and in a table of values. A cell that is compared against an expectation keeps
the ISO round-trip form (`2026-08-01T09:00:00.0000000+00:00`), because that is the form an expected value is written
and parsed in.

Only constant arguments are read. `new DateOnly(year, 8, 1)`, with `year` a parameter, reads as the object it builds.
A `DateTimeOffset.Parse("2026-08-01 09:00")` that does not state its offset reads as written: it would take the
offset of whichever machine runs it, and the review can't know that.

## Declaring how a step reads

A vocabulary method that records its own sentence at run time declares how a call to it reads with `[StepText]`:

<<< ../src/Bobcat.Tests/Review/StepTextSampleTests.cs#step-text-vocabulary{cs}

- Placeholders bind by name to the method's parameters, as a [step attribute](marker-steps.md)'s do. A type
  parameter is a placeholder too, and `{TAggregate}` renders the type argument's name.
- A `params` or collection argument renders its items comma-separated. It moves to a grid under the step once the
  list reads longer than 120 characters.
- The keyword is the one the method's name opens with. Set `Keyword` for a method whose name opens with none.
- `[StepText]` is for **review only**. It opens no step and generates no interceptor, so it cannot record a call
  twice. That is why a vocabulary that records its own steps uses it instead of `[Given]`. Write the template so it
  reads as the sentence the method records when it runs.
- A placeholder naming nothing the method has is [BOBCAT047](diagnostics.md#bobcat047), reported where the vocabulary
  is declared.

### Agreement, counts and optional clauses

A fixed template can't agree with what it's given: a single event would read "X are emitted", and
`ThenAggregate<Appointment>()` would read "there is a Appointment". Three forms cover that:

<<< ../src/Bobcat.Tests/Review/StepTextSampleTests.cs#step-text-forms{cs}

| Form | Reads as |
|---|---|
| `{name:a}` | the value with its indefinite article: `an Appointment`, `a Booking`, `a User`, `an Hour` |
| `{name:plural(is,are)}` | the first word when the argument holds one, the second otherwise |
| `{name:count}` | how many the argument holds |
| `{name:times}` | `once`, or `3 times` |
| `{name?:text}` | `text` when the argument has something to say, nothing otherwise. The text may hold placeholders of its own |
| `{name?:text\|otherwise}` | `text` when the argument has something to say, `otherwise` when it does not |

An argument has nothing to say when it is null, `false`, zero, an empty string or list, or its type's default
(`TimeSpan.Zero`). Without a clause, an optional parameter whose default is `null` would read as `NULL`.

How many an argument holds is a list's length or a whole number's value. Null counts as 0, and any other value
as 1. When the review can't tell, because the argument is a variable, `plural` reads `is/are` and `times` reads
`#count times`.

The same forms work in a [step attribute](marker-steps.md)'s template (`[Given]`, `[Then]`, `[BobcatStep]`), which
renders them at run time from the values the step was called with. Braces that are none of these forms are text, as
they always were.

A library adds to the vocabulary without Bobcat knowing about it: the attribute is read from the referenced
assembly's metadata at the call site.

## When a step can't be read: the last run

Each projected run keeps every scenario's steps as they were recorded, in `obj/bobcat/snapshots` beside the spec
project. Each snapshot is stamped with a hash of the test method's source. When a reviewed specification has a step
shown as written and a snapshot exists, the review shows the last run's steps under it, marked one of two ways:

- **"the source has not changed since"**: the hash still matches, so the run's values describe the code as it is.
- **"stale: the source has changed since"**: the method was edited after that run, so read the last run with care.

A snapshot is written for `dotnet test`, `bobcat run`, a supervised run and a resident runner's run alike, at the
close of each scenario. It is written to a temporary file and moved into place, so parallel lanes never collide. A
snapshot that can't be written is skipped, and the run is never failed for it. `BOBCAT_SNAPSHOTS=0` turns them off.
They need the package's build props (the project directory), which a `PackageReference` to `Bobcat.Generators`
brings.

## Specifications that share a Given {#tree}

Several specifications often start from the same place and differ in what happens next. `bobcat preview --tree`
shows that starting point once, with each specification as a branch:

```
$ bobcat preview --tree
Feature: A paid order
  Given an order with 2 lines
  And   the order is paid
  ├── ○ cancelling it refunds the customer Specs/PaidOrderSpecs.cs:18
  │       When  the customer cancels
  │       Then  the order is refunded
  └── ○ shipping one line ships part of it Specs/PaidOrderSpecs.cs:26
          When  1 line ships
          Then  the order is partially shipped
```

There is nothing to write differently. The tree is read from ordinary specifications: Bobcat compares the Given
steps each one opens with, within a feature and a rule. Specifications that share a further Given branch again
below it. Each branch is still a test of its own, with its own identity, and runs the whole Given itself.

Two Givens are the same when their words, values and tables are. If a step's sentence leaves out an argument
("the cart has these events"), that argument is compared too. A Given with an expression the generator couldn't read
is never shared, because the same expression may be a different value in another test. If you expected a branch and
don't see one, look for a value that differs or is shown in yellow.

`--tree` changes the terminal output only. `--html`, `--docs` and `--json` still give every specification in full.

## In the Bobcat UI, and as one page

The [Specifications tab](bobcat-ui.md#the-specifications-tab) of `bobcat ui` shows the same review, grouped by chapter,
slice and rule, with a search box, editor links and a print layout. It reads the spec projects under the directory
the UI was started in, or the ones `--specs` names, and reads a project again when it is rebuilt. On the Event Model
canvas, a slice's drawer shows each bound specification's steps in the same way.

`bobcat preview --html <file>` writes the tab as one self-contained page (a directory gets `specifications.html`),
with everything inlined. Attach it to a pull request or publish it with your docs; it needs no server.

## Markdown and JSON

`bobcat preview --docs <dir>` also writes `<dir>/specifications.md`: every specification grouped by feature and rule,
with its grids, examples and, where needed, the last run. Commit it beside the code, or publish it with the rest of
your docs. It needs no run, unlike the [living documentation](living-docs.md) a run writes.

`bobcat preview --json` prints the review document itself on standard output, with everything else on standard error.
Its grid cells stay on one line, the compact form a script or an agent reads. Breaking a long `values` cell into one
member per line is done by the terminal, the Markdown (with `<br>`) and the UI as they show it.
The same document is in the assembly as `[assembly: AssemblyMetadata("Bobcat.SpecReview", …)]`. From .NET,
`Bobcat.Review.SpecReviews.ReadFile(path)` reads it without loading the assembly, and `SpecReviews.From(assembly)`
reads it from one that is loaded:

```jsonc
{ "version": 1, "assembly": "ShoppingCart.Specs", "framework": "xunit", "projectDirectory": "/src/ShoppingCart.Specs",
  "specs": [ { "id": "AddItem/a fourth item is refused", "feature": "AddItem", "scenario": "a fourth item is refused",
               "file": "Carts/AddItem.cs", "line": 46, "sourceHash": "…", "slice": "AddItem", "pattern": "Command",
               "rule": "A cart holds at most 3 items", "pending": false, "examples": [],
               "steps": [ { "keyword": "Given", "kind": "Given", "origin": "inferred", "line": 48,
                            "text": "context Product #theProduct, InventoryChanged(ProductId: #theProduct, Inventory: 5)",
                            "values": [[16, 11], [29, 54]] }, … ] } ] }
```

`id` is the specification's [identity](spec-identities.md), the same string every run, results file and Event Model
slice joins on. `origin` says how a step was read: `template`, `step`, `inferred`, `marker`, or `unreadable` for a
call that could not be bound. A step whose text leaves out an argument it was called with has an `unstated` list, each
entry with the argument's `name` and, when it could be read, its `value`.

## What a review is not

A review is what the source says the specification does, not what happened. It carries no verdicts and no timings,
and a value the act computes at run time is shown as the expression that computes it. A run's results are in
[`bobcat run`](bobcat-tool.md#run-preview-pick-watch), [living documentation](living-docs.md) and the
[Bobcat UI](bobcat-ui.md).
