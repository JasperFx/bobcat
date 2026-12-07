# EmlangFormatException

`Bobcat.EventModel.Emlang.EmlangFormatException` in the `Bobcat.EventModel` package.

An Event Model file couldn't be read. Every reader in `Bobcat.EventModel` throws it: the eventmodelers.ai board export (emlang YAML or JSON), the dcb.events Playground model and ESDM documents. The message says what was wrong, for example:

- `not parseable as YAML: ...` or `not parseable as JSON: ...`, with the parser's own message.
- `the file was empty`.
- ``an emlang file has a top-level `slices:` map``, or `` `slices:` is not a map of slice names ``.
- `slice '<name>' has a step that is not a map`, or another part of a slice in the wrong shape.
- `not a dcb.events Playground model: expected dcbModelVersion and the model's definitions`.
- `no ESDM document: every document has an apiVersion under schema.esdm.io/`.

`import-event-model` reports it as `Not readable: <message>` and writes nothing.

## What to do

- Check that the file is the kind of export you meant to import. A board export, a Playground model and ESDM documents each have their own shape, and the command picks the reader by what's in the file.
- Re-export the board from its tool rather than editing the export by hand, then import again.
- For ESDM, pass the directory that holds the `.esdm.yaml` files, or one of them, and check each document has an `apiVersion` under `schema.esdm.io/`.

## Related

- [`import-event-model`](/bobcat-tool#import-event-model)
- [A dcb.events Playground model](/bobcat-tool#dcb-playground)
- [An ESDM model, read-only](/bobcat-tool#esdm)

<AiSkillCallout covers="Bobcat.EventModel.Emlang.EmlangFormatException" />
