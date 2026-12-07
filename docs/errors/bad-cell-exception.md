# BadCellException

`Bobcat.Engine.BadCellException` in the `Bobcat` package.

A cell written in a table can't be read as the type it binds to. That's a mistake in the specification, which Bobcat finds without running the system:

```text
The cell 'Shortstop' could not be read as Position:
'Shortstop' is not one of Position's values (Pitcher, Outfield, Catcher)
```

Where it shows up:

- **In a grid**, it's reported as an `invalid` cell in its own column, naming the type and the text. That row doesn't run, because there's no value to call it with, and the other rows still run. Every unreadable cell in the row is named, not only the first. The step is `failed`, not `error`.
- **From your own code**, when you call `CellValues.Read` yourself, it's thrown. `Path` names the column when the reader knew it, and `Reason` is what was wrong without the column prefix.
- **In a `[BobcatExamples]` theory**, the message names the row and the column.

It's deliberately not one of the `Spec*` exceptions. A bad cell is one row's problem, not the scenario's.

Its message is the text of the invalid cell, so it carries no `See` line. `HelpLink` points here.

## What to do

- Fix the cell text so it reads as the column's type: one of an enum's names, a number in the invariant culture, a `Guid`, `NULL` or `EMPTY`.
- If Bobcat has no way to read the type at all, the message says so. Register a reader with `CellValues.Register<T>(text => ...)`, or give the type a static `Parse` (`IParsable<T>`), a `TypeConverter`, or a public constructor that takes a string.
- If the type has a reader and it threw, the message carries the reader's own message, and the reader's exception is the `InnerException`.
- A constant table is checked at build time where the build can tell what reads it. See [BOBCAT042](/diagnostics#bobcat042), and [BOBCAT032](/diagnostics#bobcat032) for a column that names nothing.

## Related

- [A cell that cannot be read](/tutorials/data-intensive-specifications#a-cell-that-cannot-be-read)
- [What a written cell may say](/tutorials/data-intensive-specifications#what-a-written-cell-may-say)

<AiSkillCallout covers="Bobcat.Engine.BadCellException" />
