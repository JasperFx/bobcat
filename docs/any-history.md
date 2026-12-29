# Rules for any history

Most specifications arrange one history of events that somebody thought of. Some rules are meant to hold for
*every* history: a cart never holds more than three items, a balance is never negative, a total always equals
what was added up. `AnyHistory` checks a rule like that. Bobcat generates many histories, folds each one into
state in memory, and checks the rule after every event. This is property-based testing, written as a
specification.

<<< ../src/Bobcat.Xunit.Samples/Specs/AnyHistorySpecs.cs#any-history{cs}

A passing specification says what was tried:

```text
the total is what its items cost OK
  ✓ Given any history starting with CartCreated
  ✓ And   including any number of ItemAdded
  ✓ And   including any number of ItemRemoved
  ✓ And   including any number of CartSubmitted
  ✓ Then  always the total is the sum of the item prices
      ✓ histories: held for 100 histories of up to 50 events, seed 1
```

It needs no store and no host, so a hundred histories usually take well under a second. It is part of the
`Bobcat` package and works in every runner.

| | |
|---|---|
| `StartingWith<T>()` | The event every history opens with. It happens once |
| `Including<T>()` | An event that can happen any number of times after that, in any order |
| `FoldedBy<TState>(evolve)` | The state so far and an event give the next state. The state is `default` before the first event. Returning null ends the history, as deleting an aggregate does |
| `Allowing((state, e) => …)` | Which events can happen next. See [below](#only-histories-that-can-happen) |
| `Always("rule", state => …)` | The rule, as a condition or as assertions (Shouldly, `SpecAssert`, …). Call it again for a second rule |

An aggregate that changes itself folds the same way. Make a new one when there is none:

```csharp
.FoldedBy<Order>((order, e) =>
{
    order ??= new Order();
    order.Apply(e);
    return order;
})
```

## When a rule is broken

A generated history that breaks a rule is usually long and full of noise, so Bobcat cuts it down first. It
leaves events out and makes values simpler for as long as the rule still breaks in the same way. What is left
is shown as steps:

```text
a cart never holds more than three items FAILED
  ✗ Then  always a cart holds at most 3 items
      ✗ histories: broken by 5 events (after 1 that held; replay it with BOBCAT_HISTORY_SEED=2)
    ✓ Given CartCreated(CartId: #Cart)
    ✓ And   ItemAdded(CartId: #Cart, ItemId: #Item, Description: "alpha", Price: 0)
    ✓ And   ItemAdded(CartId: #Cart, ItemId: #Item, Description: "alpha", Price: 0)
    ✓ And   ItemAdded(CartId: #Cart, ItemId: #Item2, Description: "alpha", Price: 0)
    ✓ When  ItemAdded(CartId: #Cart, ItemId: #Item3, Description: "alpha", Price: 0)
    ✓ Then  the state is Cart(Id: #Cart, Items: [...], Total: 0, IsSubmitted: False)
```

Values that don't matter have become the simplest there are (`0`, `"alpha"`, an enum's first value), so
a value that is anything else is part of the problem. The history is the shortest Bobcat could find by leaving
events out, which is nearly always the shortest there is.

An exception from the fold breaks the rule too, and says which event it came from. Once you understand the
failure, write that history as an ordinary specification: it keeps the case after the generated histories change.

## Only histories that can happen

The first run of a new rule often fails on a history your application would never record, such as an item added
to a submitted cart. `Allowing` says which events can happen next, given the state so far:

<<< ../src/Bobcat.Xunit.Samples/Specs/AnyHistorySpecs.cs#any-history-allowing{cs}

An event it refuses never joins the history, and another is drawn instead. Keep it to the decisions your command
handlers really make, and call those same methods from it if you can. If `Allowing` repeats the rule itself, the
specification can't fail.

When most histories can't get past their first event, the specification **fails** with `proved too little` rather
than passing on almost nothing. An event that never happened in any history is named beside the result
(`CartSubmitted never happened`).

## The values in the events

Events are built the way [partial objects](expected-objects.md) are, with every member given a value:

- **An id belongs to its stream.** A member ending in `Id` that the starting event also has, by the same name and
  type, keeps the value it has there for the whole history. Any other id is one of three, so `ItemRemoved` can
  name an item that `ItemAdded` added. This goes by name: if the starting event calls its id `Id` and the others
  call it `CartId`, they won't match, and `Allowing` can't repair that. Give them the same name.
- **A default you declared wins.** A member with a value in your
  `DeclaredDefaults` always has that value.
- **Everything else varies a little.** Strings are one of five words, numbers run from 0 to 100 (to 1,000 with
  cents for a decimal) and are never negative, dates fall in January 2026, collections hold up to three items,
  and a nullable member is sometimes null.

Where those values are wrong for a member, give your own:

```csharp
AnyHistory.StartingWith<OrderPlaced>()
    .Including<OrderDiscounted>()
    .Each<OrderDiscounted, decimal>(x => x.Percent, random => random.Next(1, 51))
```

Take every random choice from the `Random` you are given, or the same seed won't give the same history. These
values are left as they are when a history is made simpler.

## From the Event Model <Badge type="tip" text="1.7.0" /> {#from-the-event-model}

When an [Event Model](tutorials/event-modeling.md) already says which events an aggregate has,
`AnyHistory.FromEventModel<TAggregate>()` reads them from it instead of a list you keep beside it:

<<< ../src/Bobcat.Xunit.Samples/Specs/AnyHistoryFromEventModelSpecs.cs#any-history-from-model{cs}

with this model:

<<< ../src/Bobcat.Xunit.Samples/Specs/AnyHistoryFromEventModelSpecs.cs#any-history-model{cs}

- **The starting event** is what a slice that starts the stream emits: `StartsStream<Cart>()`. When the model has
  more than one, each history starts with one of them.
- **The events that follow** are what every other slice against the aggregate emits (`ForAggregate<Cart>()`,
  `Against<Cart>()`). A `StartsOrAppendsTo<Cart>()` slice's events can also follow.
- **The model is every `EventModelDefinition`** in the loaded assemblies, the specification's and the
  application's. Pass one, or an `EventModelDescriptor`, to read only that:
  `AnyHistory.FromEventModel<Cart>(new CartEventModel())`.

Field values follow the model first, then your declared defaults, then the values above:

| The model says | The field holds |
|---|---|
| `.Identity()` | the stream's id, the starting event's, for the whole history, whatever the field is called |
| `[Generated]` or `.Generated()` | a value that is never simplified, because the system makes it and the history doesn't choose it |
| `[Pii]` or `.Pii()` | a placeholder (`pii-alpha`) for a string, so nothing in a failure reads like a real person's data |
| `.Optional()` | sometimes nothing |

Bobcat generates the values itself, as above. It uses no Bogus or other faker.

`Including<T>()`, `Each(...)`, `UpTo(...)`, `Histories(...)`, `Seed(...)` and `Allowing(...)` work on top, as they
do for a history you list. `Each` is how one field of one event gets a value of your own.

A model that declares nothing for the aggregate fails the specification and says what's missing, rather than
checking an empty history:

```text
The Event Model 'Carts' declares nothing for Wallet: no slice is against it (ForAggregate<Wallet>(), Against<Wallet>())
or starts its stream (StartsStream<Wallet>()).
```

The same goes for a model that never says which event starts the stream, and for an event the model names only by
a string that no loaded type has.

## Seeds, and checking more

**The same histories are checked on every run**, on every machine, so a build doesn't turn red on a commit that
changed nothing. The other side of that is that running the specification again finds nothing new. Look further
in a nightly job:

```bash
BOBCAT_HISTORIES=5000 BOBCAT_HISTORY_SEED=random dotnet test
```

| | |
|---|---|
| `.Histories(500)` | How many this specification checks. 100 unless you say |
| `.UpTo(20)` | The most events in a history. 50 unless you say |
| `.Seed(42)` | The first history's seed, 1 unless you say. The next history uses the next seed |
| `BOBCAT_HISTORIES` | Raises the number for every specification. It never lowers one that asks for more |
| `BOBCAT_HISTORY_SEED` | Starts every specification from this seed instead, or from a new one each with `random` |

The seed is always in the report. A failure names the seed of the history that broke, so setting
`BOBCAT_HISTORY_SEED` to it makes that history the first one checked. Changing the specification, or the events,
changes what a seed gives.

## Replaying a failure <Badge type="tip" text="1.7.0" /> {#replaying-a-failure}

You don't have to copy the seed by hand. The seed a rule broke on is kept with the failure:

- in the [results file](bobcat-tool.md#results-file), as the scenario's `historySeeds` (one `{ rule, seed }` per rule
  that broke);
- on the monitor, so `bobcat ui` and the HTML results page show it under the failure, with how to replay it;
- in `obj/bobcat/last-run.json`, beside the identities that failed;
- in the [test ledger](parallel-ready-suites.md#durations-from-the-last-run-the-ledger-as-a-ci-artifact), as `historySeed` on the run it failed in, which
  `bobcat flakiness` shows beside the last failure.

`bobcat run --failed` runs each failed specification again, and starts each broken rule from the seed it broke on,
so the history that broke it is the first one checked. `--repeat` does the same for the run it replays:

```text
$ bobcat run --failed
Replaying 1 AnyHistory rule from the seed it broke on:
  Any cart/a cart never holds more than three items: always a cart holds at most 3 items (BOBCAT_HISTORY_SEED=2)
```

One test host runs every failed specification, and each may have broken on a different seed, so the tool writes
the seeds to `obj/bobcat/history-seeds.json` and names that file in `BOBCAT_HISTORY_SEEDS` for the host. A rule
looks its seed up by the specification's identity and its own words. A rule whose words have changed since, and
every rule that didn't break, start from their own seed as usual.

Nothing else changes. A plain run, and CI, still start from the specification's own seed. An explicit
`BOBCAT_HISTORY_SEED` still wins over a replayed seed, so `BOBCAT_HISTORY_SEED=random bobcat run --failed` looks
for a different history.

| | |
|---|---|
| `BOBCAT_HISTORY_SEEDS` | A file of `{ id, rule, seed }` entries: each rule it names starts from that seed. `bobcat run --failed` and `--repeat` write it; `BOBCAT_HISTORY_SEED` wins over it |
| `HistorySeeds.In(message)` | The seed a failure message names, for a host of your own that reads failures out of process (the ledger's feed uses it) |

## What it doesn't do

It checks the fold and nothing else. Your command handlers, the event store, projections running in the
background, and two commands racing each other are not involved. A rule that holds here can still be broken by a
handler that records an event it shouldn't, so keep specifications that send real commands for those.

`bobcat preview` shows the rule and its events when the whole chain is written in the test. When a test starts
from a shared property or method, it shows only the rule.
